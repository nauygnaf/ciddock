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

public sealed partial class DownloadEngine
{
    private async Task<(string Path, long Bytes)> DownloadSingleAsync(
        ManagedTask managed,
        GatewaySnapshot gw,
        string token,
        string outDir,
        string initialName,
        ProbeResult probe,
        CancellationToken ct)
    {
        string cid;
        lock (managed.StateLock) { cid = managed.Snapshot.Cid; }

        var initialUri = BuildCleanUri(gw, cid, managed.SubPath);
        string? reservedTarget = null;
        var committed = false;

        // Reuse existing targetPath if resuming a single-stream part
        if (!string.IsNullOrWhiteSpace(managed.ResumeTargetPath) && File.Exists(managed.ResumeTargetPath + ".part"))
        {
            reservedTarget = ReserveExactOrNewPath(managed.ResumeTargetPath);
        }

        try
        {
            var tracker = new SpeedTracker();
            var attempt = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                long existingLen = 0;
                string? resumeETag = managed.ResumeMetadata?.ETag ?? probe.ETag;
                if (reservedTarget is not null && File.Exists(reservedTarget + ".part"))
                {
                    existingLen = new FileInfo(reservedTarget + ".part").Length;
                }

                try
                {
                    using var resp = await SendWithSameOriginRedirectsAsync(
                        uri =>
                        {
                            var req = BuildRequest(HttpMethod.Get, uri, gw, token);
                            if (existingLen > 0)
                            {
                                req.Headers.Range = new RangeHeaderValue(existingLen, null);
                                TryAttachIfRange(req, resumeETag, managed.ResumeMetadata?.LastModified ?? probe.LastModified);
                            }
                            return req;
                        },
                        initialUri,
                        ct,
                        allowAnonymousCrossOrigin: gw.AuthMode == AuthMode.None);

                    if (!resp.IsSuccessStatusCode)
                    {
                        // 416 when local .part offset exceeds remote length -> discard stale .part and restart from 0.
                        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingLen > 0 && reservedTarget is not null)
                        {
                            TryDelete(reservedTarget + ".part");
                            TryDelete(GetMetaPath(reservedTarget));
                            managed.ResumeMetadata = null;
                            attempt++;
                            continue;
                        }

                        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                        {
                            RecordGatewayRateLimit(gw.Id, Math.Max(1, managed.ParallelWorkers));
                        }

                        var decision = RetryPolicy.ClassifyHttpStatus(resp.StatusCode, resp.Headers.RetryAfter, attempt);
                        if (decision.ShouldRetry && attempt < MaxSingleStreamRetries)
                        {
                            attempt++;
                            _logger?.Warn("Download", $"单流下载遇到 {decision.Reason}，第 {attempt} 次退避重试");
                            await DelayScaledAsync(decision.Delay, ct);
                            continue;
                        }
                        EnsureSuccess(resp);
                    }

                    var isPartialResume = existingLen > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                    long total;
                    if (isPartialResume)
                    {
                        var cr = resp.Content.Headers.ContentRange;
                        if (cr is null || !string.Equals(cr.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                            !cr.HasRange || !cr.From.HasValue || cr.From.Value != existingLen)
                        {
                            throw new InvalidOperationException("单流续传 Content-Range 起点校验失败");
                        }
                        total = cr.Length ?? (existingLen + (resp.Content.Headers.ContentLength ?? 0));
                    }
                    else
                    {
                        // Server ignored Range or If-Range mismatched -> restart from 0 cleanly.
                        existingLen = 0;
                        total = resp.Content.Headers.ContentLength ?? probe.ContentLength;
                    }

                    var dispName = ExtractDispositionFilename(resp.Content.Headers.ContentDisposition);
                    var effectiveName = !string.IsNullOrWhiteSpace(managed.PreferredName)
                        ? managed.PreferredName
                        : (!string.IsNullOrWhiteSpace(dispName) ? dispName : initialName);
                    var effectiveContentType = resp.Content.Headers.ContentType?.MediaType ?? probe.ContentType;
                    var effectiveETag = resp.Headers.ETag?.ToString() ?? resumeETag;
                    var effectiveLastMod = resp.Content.Headers.LastModified?.ToString("R") ?? probe.LastModified;

                    if (reservedTarget is null)
                    {
                        reservedTarget = ReservePath(Path.Combine(outDir, effectiveName));
                    }

                    var partPath = reservedTarget + ".part";
                    managed.ResumeTargetPath = reservedTarget;

                    var meta = new PartMetadata
                    {
                        TaskId = managed.Snapshot.Id,
                        Cid = cid,
                        Source = managed.Snapshot.Source,
                        IsIpns = managed.IsIpns,
                        SubPath = managed.SubPath,
                        FileName = Path.GetFileName(reservedTarget),
                        TargetPath = reservedTarget,
                        TotalBytes = total,
                        ReceivedBytes = existingLen,
                        ETag = effectiveETag,
                        LastModified = effectiveLastMod,
                        ContentType = effectiveContentType,
                        GatewayId = gw.Id,
                        IsMultiSegment = false,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    managed.ResumeMetadata = meta;
                    SavePartMetadata(meta);

                    lock (managed.StateLock)
                    {
                        managed.Snapshot.TotalBytes = total;
                        managed.Snapshot.FileName = Path.GetFileName(reservedTarget);
                        managed.Snapshot.ActiveWorkers = 1;
                    }

                    long received = existingLen;
                    long lastSavedBytes = existingLen;
                    var lastFlushSw = Stopwatch.StartNew();
                    tracker.Reset(existingLen);

                    await using (var netStream = await resp.Content.ReadAsStreamAsync(ct))
                    await using (var fs = new FileStream(
                        partPath,
                        isPartialResume ? FileMode.Open : FileMode.Create,
                        FileAccess.Write,
                        FileShare.Read,
                        ChunkBufferBytes,
                        useAsync: true))
                    {
                        if (isPartialResume)
                            fs.Seek(existingLen, SeekOrigin.Begin);

                        var buffer = new byte[ChunkBufferBytes];
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            var readLen = ComputeReadChunkSize(buffer.Length);
                            var read = await ReadWithStallTimeoutAsync(netStream, buffer.AsMemory(0, readLen), ct);
                            if (read == 0) break;
                            // 按实际读到的字节向全局令牌桶申请配额，限速时在这里异步等待。
                            await _limiter.AcquireAsync(read, ct);
                            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                            received += read;

                            if (received - lastSavedBytes >= MetadataFlushStepBytes ||
                                (received > lastSavedBytes && lastFlushSw.Elapsed >= MetadataFlushInterval))
                            {
                                // Throttled disk flush (every >=16 MB or >=3s) before persisting checkpoint
                                // avoids HDD/USB stalls while preventing metadata from running ahead of disk.
                                await fs.FlushAsync(ct);
                                fs.Flush(flushToDisk: true);
                                lastSavedBytes = received;
                                lastFlushSw.Restart();
                                meta.ReceivedBytes = received;
                                meta.UpdatedAt = DateTimeOffset.UtcNow;
                                SavePartMetadata(meta);
                            }

                            if (tracker.ShouldEmit(received, out var speed))
                            {
                                UpdateProgress(managed, received, total, speed, 1);
                            }
                        }

                        await fs.FlushAsync(ct);
                        fs.Flush(flushToDisk: true);
                    }

                    if (total > 0 && received < total)
                    {
                        meta.ReceivedBytes = received;
                        meta.UpdatedAt = DateTimeOffset.UtcNow;
                        SavePartMetadata(meta);
                        throw new IOException($"流提前结束（已接收 {received}/{total} 字节）");
                    }

                    Transition(managed, DownloadTaskStatus.Committing);
                    var verified = VerifyRawBlockIfApplicable(cid, managed.SubPath, partPath, reservedTarget);
                    var finalPath = CommitPartAndEnsureExtension(partPath, reservedTarget, effectiveContentType);
                    lock (managed.StateLock) { managed.Snapshot.Verified = verified; }
                    committed = true;
                    TryDelete(GetMetaPath(reservedTarget));
                    return (finalPath, received);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (CrossOriginRedirectException)
                {
                    throw;
                }
                catch (IntegrityVerificationException)
                {
                    throw;
                }
                catch (Exception ex) when (attempt < MaxSingleStreamRetries)
                {
                    var decision = RetryPolicy.ClassifyException(ex, ct.IsCancellationRequested, attempt);
                    if (!decision.ShouldRetry)
                        throw;
                    attempt++;
                    _logger?.Warn("Download", $"单流下载异常（{decision.Reason}），第 {attempt} 次退避重试");
                    await DelayScaledAsync(decision.Delay, ct);
                }
            }
        }
        finally
        {
            if (reservedTarget is not null)
            {
                if (committed)
                {
                    TryDelete(reservedTarget + ".part");
                    TryDelete(GetMetaPath(reservedTarget));
                }
                ReleasePath(reservedTarget);
            }
        }
    }
    private async ValueTask<int> ReadWithStallTimeoutAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stallCts.CancelAfter(_readStallTimeout);
        try
        {
            return await stream.ReadAsync(buffer, stallCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"数据流停滞超时（超过 {(int)_readStallTimeout.TotalSeconds} 秒未收到新数据）");
        }
    }
    internal sealed class SpeedTracker
    {
        private readonly object _lock = new();
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private long _lastMs;
        private long _lastBytes;
        private double _emaSpeed;

        public SpeedTracker(long initialBytes = 0)
        {
            _lastBytes = Math.Max(0, initialBytes);
        }

        public void Reset(long initialBytes)
        {
            lock (_lock)
            {
                _lastBytes = Math.Max(0, initialBytes);
                _lastMs = _sw.ElapsedMilliseconds;
                _emaSpeed = 0;
            }
        }

        public bool ShouldEmit(long totalBytes, out double speedBytesPerSec)
        {
            lock (_lock)
            {
                var nowMs = _sw.ElapsedMilliseconds;
                var deltaMs = nowMs - _lastMs;
                if (deltaMs < 140)
                {
                    speedBytesPerSec = _emaSpeed;
                    return false;
                }

                var deltaBytes = Math.Max(0, totalBytes - _lastBytes);
                var instant = deltaBytes * 1000.0 / Math.Max(1, deltaMs);
                _emaSpeed = _emaSpeed <= 0 ? instant : (_emaSpeed * 0.78 + instant * 0.22);
                _lastMs = nowMs;
                _lastBytes = totalBytes;
                speedBytesPerSec = _emaSpeed;
                return true;
            }
        }
    }
}
