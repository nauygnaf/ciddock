namespace CidDock.Core;

/// <summary>
/// 全局下载限速器（令牌桶）。同一个实例被所有下载任务与分段 worker 共享，
/// 因此所有并发传输合计不会超过速率上限；速率通过 <see cref="Func{TResult}"/> 实时读取，
/// 设置页修改后无需重启或重建实例，下一次分配令牌即生效。
/// 速率 <= 0 表示不限速（快速路径，不加锁）。
/// </summary>
public sealed class RateLimiter
{
    /// <summary>空闲时最少可累积的突发字节数（一个读取缓冲区大小）。</summary>
    public const int DefaultCapacityBytes = 256 * 1024;

    // 桶容量同时按速率放大（允许 100ms 的流量）：高带宽下把定时器抖动摊薄，
    // 否则 50MB/s 时每块 256KB 只该等 5ms，而 Windows 定时器精度约 15ms，会把速率压到三分之一。
    private const double BurstWindowSeconds = 0.1;

    // 等待被切成小片，既能在等待中感知速率热更新（如改成不限速），又避免高频空转。
    private static readonly TimeSpan WaitSlice = TimeSpan.FromMilliseconds(100);

    private readonly Func<long> _rateProvider;
    private readonly TimeProvider _time;
    private readonly int _minCapacity;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly object _sync = new();

    private double _tokens;
    private long _lastTimestamp;
    private bool _initialized;

    public RateLimiter(
        Func<long> rateProvider,
        TimeProvider? timeProvider = null,
        int capacityBytes = DefaultCapacityBytes)
    {
        _rateProvider = rateProvider ?? throw new ArgumentNullException(nameof(rateProvider));
        _time = timeProvider ?? TimeProvider.System;
        _minCapacity = Math.Max(1, capacityBytes);
    }

    /// <summary>当前生效的速率（字节/秒），0 表示不限速。</summary>
    public long CurrentRateBytesPerSec => Math.Max(0, _rateProvider());

    /// <summary>当前可用的令牌数（仅用于诊断与测试）。</summary>
    public double AvailableTokens
    {
        get
        {
            lock (_sync)
            {
                return _tokens;
            }
        }
    }

    /// <summary>
    /// 申请 <paramref name="bytes"/> 字节的发送配额；配额不足时异步等待。
    /// 请求量超过桶容量时自动拆成多块，避免「永远凑不满」导致无限等待。
    /// 等待期间若速率改为 0（不限速）会立即返回。
    /// </summary>
    public async Task AcquireAsync(int bytes, CancellationToken ct = default)
    {
        if (bytes <= 0) return;

        var remaining = bytes;
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();

            // 不限速是常见配置：命中直接返回，避开信号量排队。
            var rate = _rateProvider();
            if (rate <= 0)
            {
                // 清空历史配额：解除限速的这段时间不攒额度，重新限速时不会突发。
                lock (_sync)
                {
                    _tokens = 0;
                    _initialized = false;
                }
                return;
            }

            var chunk = (int)Math.Min(remaining, CapacityFor(rate));
            await AcquireChunkAsync(chunk, ct).ConfigureAwait(false);
            remaining -= chunk;
        }
    }

    private async Task AcquireChunkAsync(int bytes, CancellationToken ct)
    {
        // 串行分配令牌：等待配额时持有信号量，其他 worker 排队，
        // 从而保证并发情况下也不会超出全局速率（不会各自独立超发）。
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var rate = _rateProvider();
                if (rate <= 0)
                {
                    lock (_sync)
                    {
                        _tokens = 0;
                        _initialized = false;
                    }
                    return;
                }

                double waitSeconds;
                lock (_sync)
                {
                    RefillLocked(_time.GetTimestamp(), rate);
                    if (_tokens >= bytes)
                    {
                        _tokens -= bytes;
                        return;
                    }

                    waitSeconds = (bytes - _tokens) / rate;
                }

                var slice = waitSeconds > WaitSlice.TotalSeconds
                    ? WaitSlice
                    : TimeSpan.FromSeconds(Math.Max(waitSeconds, 0.001));
                await Task.Delay(slice, _time, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _mutex.Release();
        }
    }

    private long CapacityFor(long rate)
        => Math.Max(_minCapacity, (long)(rate * BurstWindowSeconds));

    private void RefillLocked(long nowTimestamp, long rate)
    {
        if (!_initialized)
        {
            _initialized = true;
            _lastTimestamp = nowTimestamp;
            return;
        }

        var elapsed = _time.GetElapsedTime(_lastTimestamp, nowTimestamp);
        _lastTimestamp = nowTimestamp;
        if (elapsed <= TimeSpan.Zero) return;

        _tokens = Math.Min(CapacityFor(rate), _tokens + elapsed.TotalSeconds * rate);
    }
}
