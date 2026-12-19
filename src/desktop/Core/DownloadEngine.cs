using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CidDock.Core;

public sealed record GatewayTestResult(bool Success, int StatusCode, string Message, long LatencyMs);

public sealed record PublicGatewayProbeResult(
    string Id,
    string Name,
    string BaseUrl,
    bool Ok,
    int StatusCode,
    long LatencyMs);

public sealed record PublicGatewayBenchmarkResult(
    IReadOnlyList<PublicGatewayProbeResult> Results,
    string? FastestId,
    string? FastestName,
    long FastestLatencyMs,
    SafeConfigDto? Config);

public sealed partial class DownloadEngine : IDisposable
{
    internal const long DefaultParallelMinBytes = 4L * 1024 * 1024; // 4 MB
    private const int ChunkBufferBytes = 256 * 1024;                // 256 KB (within 128-256 KB target)
    private const int MaxSameOriginRedirects = 5;
    private const int MaxSegmentRetries = 4;
    private const int MaxSingleStreamRetries = 4;
    private const long MetadataFlushStepBytes = 16L * 1024 * 1024;  // Flush & persist checkpoint every 16 MB or 3s
    private static readonly TimeSpan MetadataFlushInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RotateDebounceInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetiredClientDisposeDelay = TimeSpan.FromMinutes(2);

    internal static readonly string AppVersionString =
        typeof(DownloadEngine).Assembly.GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.2.0";

    private static readonly JsonSerializerOptions MetaJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SecretStore _store;
    private readonly Action<DownloadTaskSnapshot> _onUpdate;
    private readonly AppLogger? _logger;
    private readonly TimeSpan _readStallTimeout;
    private readonly long _parallelMinBytes;
    private readonly double _retryDelayScale;
    private readonly SemaphoreSlim _taskSlots;
    // 全局唯一限速器：单流与所有分段 worker 共享，保证合计带宽不超过设置值。
    private readonly RateLimiter _limiter;
    private readonly HttpMessageHandler? _customHandler;
    private readonly object _httpLock = new();
    private readonly List<HttpClient> _retiredClients = new();
    private readonly ConcurrentDictionary<string, ManagedTask> _tasks = new();
    // 网关级 429 自适应并发缩容表：gatewayId -> (当前并发上限, 冷却截止时间戳, 上次减半时间戳)
    private readonly ConcurrentDictionary<string, (int Cap, long ExpiresAtTicks, long LastReducedAtTicks)> _gatewayWorkerCaps = new();
    private static readonly TimeSpan RateLimitCooldown = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RateLimitReduceDebounce = TimeSpan.FromSeconds(5);

    private HttpClient _http;
    private IpnsResolver _ipnsResolver;
    private long _lastRotateTicks;
    private bool _networkSubscribed;
    private bool _disposed;

    private sealed class ManagedTask
    {
        public object StateLock { get; } = new();
        public DownloadTaskSnapshot Snapshot { get; }
        public CancellationTokenSource Cts { get; set; } = new();
        public Task? ActiveRun { get; set; }
        public string? SubPath { get; init; }
        public string? PreferredName { get; set; }
        public bool IsIpns { get; init; }
        public GatewaySnapshot? Gateway { get; set; }
        public string DownloadDir { get; set; } = "";
        public int ParallelWorkers { get; set; } = 8;
        public string? ResumeTargetPath { get; set; }
        public PartMetadata? ResumeMetadata { get; set; }
        // 用户暂停请求：取消当前传输但保留断点，最终状态为 Paused 而非 Cancelled。
        public bool PauseRequested { get; set; }
        // 用户移除任务：在后台传输完全关闭文件句柄后确保清理 .part 与 .part.json。
        public bool Removed { get; set; }
        public ManagedTask(DownloadTaskSnapshot snapshot) => Snapshot = snapshot;
    }

    public sealed class CrossOriginRedirectException : InvalidOperationException
    {
        public CrossOriginRedirectException(string message) : base(message) { }
    }

    public sealed class IntegrityVerificationException : InvalidOperationException
    {
        public IntegrityVerificationException(string message) : base(message) { }
    }

    public sealed class EngineErrorException : InvalidOperationException
    {
        public string Code { get; }
        public EngineErrorException(string code, string message) : base(message) => Code = code;
    }

    internal int GetEffectiveMaxWorkers(string? gatewayId, int configuredWorkers)
    {
        var clamped = Math.Clamp(configuredWorkers, 1, 16);
        if (string.IsNullOrWhiteSpace(gatewayId)) return clamped;
        if (_gatewayWorkerCaps.TryGetValue(gatewayId, out var entry))
        {
            if (DateTimeOffset.UtcNow.UtcTicks < entry.ExpiresAtTicks)
                return Math.Min(clamped, Math.Max(1, entry.Cap));
            _gatewayWorkerCaps.TryRemove(gatewayId, out _);
        }
        return clamped;
    }

    internal int RecordGatewayRateLimit(string? gatewayId, int currentWorkers, long? nowTicksOverride = null)
    {
        if (string.IsNullOrWhiteSpace(gatewayId)) return Math.Max(1, currentWorkers / 2);
        var now = nowTicksOverride ?? DateTimeOffset.UtcNow.UtcTicks;
        var expires = now + RateLimitCooldown.Ticks;
        var reduced = false;
        var updated = _gatewayWorkerCaps.AddOrUpdate(
            gatewayId,
            _ =>
            {
                reduced = true;
                return (Math.Max(1, Math.Max(1, currentWorkers) / 2), expires, now);
            },
            (_, existing) =>
            {
                var withinCooldown = now < existing.ExpiresAtTicks;
                // Debounce concurrent 429 bursts from sibling segments: halve at most once per 5s window.
                if (withinCooldown && (now - existing.LastReducedAtTicks) < RateLimitReduceDebounce.Ticks)
                {
                    return (existing.Cap, expires, existing.LastReducedAtTicks);
                }
                reduced = true;
                var baseCap = withinCooldown
                    ? Math.Min(existing.Cap, Math.Max(1, currentWorkers))
                    : Math.Max(1, currentWorkers);
                return (Math.Max(1, baseCap / 2), expires, now);
            });
        if (reduced)
            _logger?.Warn("RateLimit", $"网关 {gatewayId} 返回 HTTP 429，自动将并发分段上限降至 {updated.Cap}（冷却 120s）");
        return updated.Cap;
    }

    /// <summary>
    /// Lightweight dynamic concurrency gate so an adaptive HTTP 429 cap reduction
    /// immediately throttles in-flight segment retries within the same active task.
    /// </summary>
    internal sealed class DynamicConcurrencyGate
    {
        private readonly Func<int> _getLimit;
        private readonly object _lock = new();
        private readonly Queue<TaskCompletionSource> _waiters = new();
        private int _inFlight;

        public DynamicConcurrencyGate(Func<int> getLimit) => _getLimit = getLimit;

        public async Task AcquireAsync(CancellationToken ct)
        {
            while (true)
            {
                TaskCompletionSource? waiter = null;
                lock (_lock)
                {
                    var limit = Math.Max(1, _getLimit());
                    if (_inFlight < limit)
                    {
                        _inFlight++;
                        return;
                    }
                    waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Enqueue(waiter);
                }

                using var reg = ct.Register(() => waiter.TrySetCanceled(ct));
                await waiter.Task.ConfigureAwait(false);
            }
        }

        public void Release()
        {
            List<TaskCompletionSource>? toWake = null;
            lock (_lock)
            {
                if (_inFlight > 0) _inFlight--;
                var limit = Math.Max(1, _getLimit());
                while (_inFlight < limit && _waiters.Count > 0)
                {
                    toWake ??= new List<TaskCompletionSource>();
                    toWake.Add(_waiters.Dequeue());
                }
            }
            if (toWake is not null)
            {
                foreach (var w in toWake) w.TrySetResult();
            }
        }
    }

    public DownloadEngine(
        SecretStore store,
        Action<DownloadTaskSnapshot> onUpdate,
        TimeSpan? readStallTimeout = null,
        HttpMessageHandler? customHandler = null,
        AppLogger? logger = null,
        int maxConcurrentTasks = 3,
        long? parallelMinBytes = null,
        double retryDelayScale = 1.0)
    {
        _store = store;
        _onUpdate = onUpdate;
        _logger = logger;
        _readStallTimeout = readStallTimeout ?? TimeSpan.FromSeconds(45);
        _customHandler = customHandler;
        _parallelMinBytes = parallelMinBytes ?? DefaultParallelMinBytes;
        _retryDelayScale = Math.Clamp(retryDelayScale, 0.0, 2.0);
        _taskSlots = new SemaphoreSlim(Math.Clamp(maxConcurrentTasks, 1, 6));
        _limiter = new RateLimiter(() => _store.GetMaxSpeedBytesPerSec());

        _http = CreateHttpClient(_customHandler);
        _ipnsResolver = new IpnsResolver(_http);

        if (_customHandler is null)
        {
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            _networkSubscribed = true;
        }
    }
    private static HttpClient CreateHttpClient(HttpMessageHandler? customHandler)
    {
        HttpMessageHandler handler = customHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 32
        };

        var client = new HttpClient(handler, disposeHandler: customHandler is null)
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"CidDock/{AppVersionString}");
        return client;
    }

    private HttpClient GetHttpClient()
    {
        lock (_httpLock)
        {
            return _http;
        }
    }

    private IpnsResolver GetIpnsResolver()
    {
        lock (_httpLock)
        {
            return _ipnsResolver;
        }
    }

    private void RotateHttpClient(string reason)
    {
        if (_customHandler is not null || _disposed) return;

        HttpClient? retired = null;
        lock (_httpLock)
        {
            if (_disposed) return;
            var nowTicks = Stopwatch.GetTimestamp();
            if (_lastRotateTicks != 0 &&
                Stopwatch.GetElapsedTime(_lastRotateTicks, nowTicks) < RotateDebounceInterval)
            {
                return;
            }
            _lastRotateTicks = nowTicks;

            retired = _http;
            _retiredClients.Add(retired);
            _http = CreateHttpClient(null);
            _ipnsResolver = new IpnsResolver(_http);
        }

        _logger?.Info("Network", $"检测到网络变化（{reason}），已刷新 HttpClient 连接池");

        if (retired is not null)
        {
            var clientToDispose = retired;
            _ = Task.Delay(RetiredClientDisposeDelay).ContinueWith(_ =>
            {
                bool removed;
                lock (_httpLock)
                {
                    removed = _retiredClients.Remove(clientToDispose);
                }
                if (removed)
                {
                    try { clientToDispose.Dispose(); } catch { }
                }
            }, TaskScheduler.Default);
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => RotateHttpClient("NetworkAddressChanged");

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
            RotateHttpClient("NetworkAvailabilityChanged");
    }
    private int ComputeReadChunkSize(int maxChunkBytes)
    {
        var rate = _limiter.CurrentRateBytesPerSec;
        if (rate <= 0) return maxChunkBytes;
        // 限速开启时按约 1/16 秒的流量切分单次读写，显著降低低带宽下的瞬时速率锯齿跳动。
        var adaptive = rate / 16;
        return (int)Math.Clamp(adaptive, 16 * 1024, maxChunkBytes);
    }

    private Task DelayScaledAsync(TimeSpan delay, CancellationToken ct)
    {
        var scaledMs = delay.TotalMilliseconds * _retryDelayScale;
        if (scaledMs <= 1) return Task.CompletedTask;
        return Task.Delay(TimeSpan.FromMilliseconds(scaledMs), ct);
    }
    private static void TransitionLocked(ManagedTask managed, DownloadTaskStatus next)
    {
        DownloadStateMachine.EnsureValidTransition(managed.Snapshot.Status, next);
        managed.Snapshot.Status = next;
    }

    private void Transition(ManagedTask managed, DownloadTaskStatus next)
    {
        lock (managed.StateLock)
        {
            TransitionLocked(managed, next);
        }
        Emit(managed);
    }

    private void UpdateProgress(ManagedTask managed, long received, long total, double speed, int workers)
    {
        lock (managed.StateLock)
        {
            if (managed.Snapshot.Status != DownloadTaskStatus.Downloading) return;
            managed.Snapshot.ReceivedBytes = received;
            managed.Snapshot.TotalBytes = total;
            managed.Snapshot.ProgressPercent = total > 0 ? Math.Min(100.0, received * 100.0 / total) : 0;
            managed.Snapshot.SpeedBytesPerSec = speed;
            managed.Snapshot.EtaSeconds = (total > received && speed > 1) ? (total - received) / speed : 0;
            managed.Snapshot.ActiveWorkers = workers;
        }
        Emit(managed);
    }

    private void Emit(ManagedTask managed)
    {
        DownloadTaskSnapshot clone;
        lock (managed.StateLock)
        {
            if (!_tasks.ContainsKey(managed.Snapshot.Id)) return;
            clone = CloneSnapshot(managed.Snapshot);
        }
        _onUpdate(clone);
    }

    private static DownloadTaskSnapshot CloneSnapshotLocked(ManagedTask managed)
    {
        lock (managed.StateLock)
        {
            return CloneSnapshot(managed.Snapshot);
        }
    }
    private static DownloadTaskSnapshot CloneSnapshot(DownloadTaskSnapshot s) => new()
    {
        Id = s.Id,
        Cid = s.Cid,
        Source = s.Source,
        FileName = s.FileName,
        RelativePath = s.RelativePath,
        Status = s.Status,
        CanResume = s.CanResume,
        ReceivedBytes = s.ReceivedBytes,
        TotalBytes = s.TotalBytes,
        ProgressPercent = s.ProgressPercent,
        SpeedBytesPerSec = s.SpeedBytesPerSec,
        EtaSeconds = s.EtaSeconds,
        ActiveWorkers = s.ActiveWorkers,
        FilePath = s.FilePath,
        ErrorMessage = s.ErrorMessage,
        ErrorCode = s.ErrorCode,
        Verified = s.Verified,
        Extension = s.Extension,
        CreatedAt = s.CreatedAt
    };
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_networkSubscribed)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            _networkSubscribed = false;
        }

        foreach (var t in _tasks.Values)
        {
            lock (t.StateLock)
            {
                try { t.Cts.Cancel(); } catch { }
            }
        }

        lock (_httpLock)
        {
            _http.Dispose();
            foreach (var old in _retiredClients)
            {
                try { old.Dispose(); } catch { }
            }
            _retiredClients.Clear();
        }

        _taskSlots.Dispose();
    }
}