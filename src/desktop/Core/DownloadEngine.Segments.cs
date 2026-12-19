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
    private async Task<(string Path, long Bytes)> DownloadRangesAsync(
        ManagedTask managed,
        GatewaySnapshot gw,
        string token,
        string outDir,
        string fileName,
        ProbeResult probe,
        int maxWorkers,
        CancellationToken ct)
    {
        var totalSize = probe.ContentLength;
        string cid;
        lock (managed.StateLock) { cid = managed.Snapshot.Cid; }

        // Check if we can resume existing multi-segment .part + .part.json
        string targetPath;
        List<SegmentProgress> segments;
        var resuming = false;
        var existingMeta = managed.ResumeMetadata;
        if (existingMeta is { IsMultiSegment: true } &&
            !string.IsNullOrWhiteSpace(managed.ResumeTargetPath) &&
            existingMeta.TotalBytes == totalSize &&
            existingMeta.Segments.Count > 0 &&
            File.Exists(managed.ResumeTargetPath + ".part") &&
            new FileInfo(managed.ResumeTargetPath + ".part").Length == totalSize &&
            IsETagCompatible(existingMeta.ETag, probe.ETag))
        {
            targetPath = ReserveExactOrNewPath(managed.ResumeTargetPath);
            segments = existingMeta.Segments.Select(s => new SegmentProgress
            {
                Start = s.Start,
                Current = Math.Clamp(s.Current, s.Start, s.End + 1),
                End = s.End
            }).ToList();
            resuming = true;
            _logger?.Info("Resume", $"分段断点续传命中 id={managed.Snapshot.Id} 已完成 {segments.Sum(s => s.Current - s.Start)}/{totalSize} 字节");
        }
        else
        {
            targetPath = ReservePath(Path.Combine(outDir, fileName));
            var workers = (int)Math.Max(2, Math.Min(maxWorkers, Math.Max(2, totalSize / (2L * 1024 * 1024))));
            var step = (totalSize + workers - 1) / workers;
            segments = new List<SegmentProgress>();
            for (long start = 0; start < totalSize; start += step)
            {
                var end = Math.Min(totalSize - 1, start + step - 1);
                segments.Add(new SegmentProgress { Start = start, Current = start, End = end });
            }
        }

        var partPath = targetPath + ".part";
        managed.ResumeTargetPath = targetPath;

        var meta = new PartMetadata
        {
            TaskId = managed.Snapshot.Id,
            Cid = cid,
            Source = managed.Snapshot.Source,
            IsIpns = managed.IsIpns,
            SubPath = managed.SubPath,
            FileName = Path.GetFileName(targetPath),
            TargetPath = targetPath,
            TotalBytes = totalSize,
            ReceivedBytes = segments.Sum(s => Math.Max(0, s.Current - s.Start)),
            ETag = probe.ETag ?? existingMeta?.ETag,
            LastModified = probe.LastModified ?? existingMeta?.LastModified,
            ContentType = probe.ContentType,
            GatewayId = gw.Id,
            IsMultiSegment = true,
            Segments = segments,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        managed.ResumeMetadata = meta;

        long received = meta.ReceivedBytes;
        long lastSavedReceived = received;
        var lastFlushTick = Environment.TickCount64;
        var metaLock = new object();
        var flushing = 0;

        void PersistProgress(SafeFileHandle? handleToFlush, bool force = false)
        {
            if (!File.Exists(partPath)) return;

            var cur = Interlocked.Read(ref received);
            var elapsedMs = Environment.TickCount64 - Interlocked.Read(ref lastFlushTick);
            if (!force)
            {
                var bytesDue = (cur - Interlocked.Read(ref lastSavedReceived)) >= MetadataFlushStepBytes;
                var timeDue = cur > Interlocked.Read(ref lastSavedReceived) && elapsedMs >= (long)MetadataFlushInterval.TotalMilliseconds;
                if (!bytesDue && !timeDue) return;
                // Only one worker flushes at a time; sibling workers keep writing without stalling on lock.
                if (Interlocked.CompareExchange(ref flushing, 1, 0) != 0) return;
            }
            else
            {
                Interlocked.Exchange(ref flushing, 1);
            }

            try
            {
                if (handleToFlush is { IsInvalid: false, IsClosed: false })
                {
                    try { RandomAccess.FlushToDisk(handleToFlush); } catch { }
                }

                lock (metaLock)
                {
                    if (!File.Exists(partPath)) return;
                    var latest = Interlocked.Read(ref received);
                    Interlocked.Exchange(ref lastSavedReceived, latest);
                    Interlocked.Exchange(ref lastFlushTick, Environment.TickCount64);
                    meta.ReceivedBytes = latest;
                    meta.UpdatedAt = DateTimeOffset.UtcNow;
                    SavePartMetadata(meta);
                }
            }
            finally
            {
                Interlocked.Exchange(ref flushing, 0);
            }
        }

        lock (managed.StateLock)
        {
            managed.Snapshot.ActiveWorkers = segments.Count;
            managed.Snapshot.TotalBytes = totalSize;
            managed.Snapshot.ReceivedBytes = received;
            managed.Snapshot.ProgressPercent = totalSize > 0 ? Math.Min(100.0, received * 100.0 / totalSize) : 0;
        }
        Emit(managed);

        var tracker = new SpeedTracker(received);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lct = linkedCts.Token;
        var committed = false;

        try
        {
            // Ensure exact file length before opening the single shared SafeFileHandle.
            if (!resuming || !File.Exists(partPath) || new FileInfo(partPath).Length != totalSize)
            {
                using var pre = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                pre.SetLength(totalSize);
            }

            var gate = new DynamicConcurrencyGate(() =>
            {
                var baseCap = gw.AuthMode == AuthMode.None ? Math.Min(maxWorkers, 2) : maxWorkers;
                return Math.Min(segments.Count, GetEffectiveMaxWorkers(gw.Id, baseCap));
            });

            // Single SafeFileHandle shared across all workers via thread-safe RandomAccess.WriteAsync.
            using (var fileHandle = File.OpenHandle(
                partPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.Read,
                FileOptions.Asynchronous))
            {
                PersistProgress(fileHandle, force: true);

                var tasks = segments.Select(async seg =>
                {
                    try
                    {
                        await DownloadSegmentAsync(
                            gw, token, cid, managed.SubPath, fileHandle, seg, totalSize,
                            segments.Count, gate, meta.ETag, meta.LastModified,
                            bytesRead =>
                            {
                                var nowTotal = Interlocked.Add(ref received, bytesRead);
                                PersistProgress(fileHandle, force: false);
                                if (tracker.ShouldEmit(nowTotal, out var speed))
                                {
                                    UpdateProgress(managed, nowTotal, totalSize, speed, segments.Count);
                                }
                            },
                            lct);
                        PersistProgress(fileHandle, force: true);
                    }
                    catch
                    {
                        linkedCts.Cancel();
                        throw;
                    }
                }).ToList();

                await Task.WhenAll(tasks);
                PersistProgress(fileHandle, force: true);
            }

            Transition(managed, DownloadTaskStatus.Committing);
            var verified = VerifyRawBlockIfApplicable(cid, managed.SubPath, partPath, targetPath);
            var finalPath = CommitPartAndEnsureExtension(partPath, targetPath, probe.ContentType);
            lock (managed.StateLock) { managed.Snapshot.Verified = verified; }
            committed = true;
            TryDelete(GetMetaPath(targetPath));
            return (finalPath, totalSize);
        }
        catch (IntegrityVerificationException)
        {
            // VerifyRawBlockIfApplicable already deleted the tainted .part and .part.json;
            // NEVER re-write an orphaned .part.json checkpoint here.
            linkedCts.Cancel();
            throw;
        }
        catch
        {
            linkedCts.Cancel();
            // Persist latest segment offsets so the user can resume cleanly after failure/cancel/crash.
            try { PersistProgress(null, force: true); } catch { }
            throw;
        }
        finally
        {
            if (committed)
            {
                TryDelete(partPath);
                TryDelete(GetMetaPath(targetPath));
            }
            ReleasePath(targetPath);
        }
    }

    private async Task DownloadSegmentAsync(
        GatewaySnapshot gw,
        string token,
        string cid,
        string? subPath,
        SafeFileHandle fileHandle,
        SegmentProgress seg,
        long totalSize,
        int activeSegmentCount,
        DynamicConcurrencyGate gate,
        string? etag,
        string? lastModified,
        Action<int> onBytes,
        CancellationToken ct)
    {
        var attempts = 0;
        var initialUri = BuildCleanUri(gw, cid, subPath);

        while (seg.Current <= seg.End)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan? retryDelay = null;
            await gate.AcquireAsync(ct);
            try
            {
                var rangeStart = seg.Current;
                using var resp = await SendWithSameOriginRedirectsAsync(
                    uri =>
                    {
                        var req = BuildRequest(HttpMethod.Get, uri, gw, token);
                        req.Headers.Range = new RangeHeaderValue(rangeStart, seg.End);
                        TryAttachIfRange(req, etag, lastModified);
                        return req;
                    },
                    initialUri,
                    ct,
                    allowAnonymousCrossOrigin: gw.AuthMode == AuthMode.None);

                if (resp.StatusCode != HttpStatusCode.PartialContent)
                {
                    if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        RecordGatewayRateLimit(gw.Id, activeSegmentCount);
                    }

                    var decision = RetryPolicy.ClassifyHttpStatus(resp.StatusCode, resp.Headers.RetryAfter, attempts);
                    if (!decision.ShouldRetry)
                    {
                        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
                        throw new InvalidOperationException($"网关未返回 HTTP 206 Partial Content（实际 HTTP {(int)resp.StatusCode}）");
                    }

                    if (attempts < MaxSegmentRetries)
                    {
                        attempts++;
                        retryDelay = decision.Delay;
                    }
                    else
                    {
                        throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
                    }
                }
                else
                {
                    var actualEnd = ValidateContentRange(resp.Content.Headers.ContentRange, rangeStart, seg.End, totalSize);

                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                    var buffer = new byte[ChunkBufferBytes];

                    while (seg.Current <= actualEnd)
                    {
                        ct.ThrowIfCancellationRequested();
                        var chunkCap = ComputeReadChunkSize(buffer.Length);
                        var remaining = (int)Math.Min(chunkCap, actualEnd - seg.Current + 1);
                        var read = await ReadWithStallTimeoutAsync(netStream, buffer.AsMemory(0, remaining), ct);
                        if (read == 0)
                            throw new IOException("Premature EOF during range segment");

                        // 全局限速：所有分段 worker 共用同一个令牌桶实例。
                        await _limiter.AcquireAsync(read, ct);

                        // Thread-safe positioned write using single shared SafeFileHandle.
                        await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, read), seg.Current, ct);
                        seg.Current += read;
                        onBytes(read);
                    }
                }
            }
            catch (CrossOriginRedirectException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempts < MaxSegmentRetries)
            {
                var decision = RetryPolicy.ClassifyException(ex, ct.IsCancellationRequested, attempts);
                if (!decision.ShouldRetry && ex is HttpRequestException)
                    throw;
                // Content-Range mismatch or transient segment error -> retry with backoff, then fallback to single stream.
                attempts++;
                retryDelay = decision.ShouldRetry ? decision.Delay : RetryPolicy.ComputeBackoffWithJitter(attempts);
            }
            finally
            {
                gate.Release();
            }

            if (retryDelay.HasValue)
            {
                await DelayScaledAsync(retryDelay.Value, ct);
            }
        }
    }
    private static void TryAttachIfRange(HttpRequestMessage req, string? etag, string? lastModified)
    {
        if (!string.IsNullOrWhiteSpace(etag) && EntityTagHeaderValue.TryParse(etag, out var parsedTag) && !parsedTag.IsWeak)
        {
            req.Headers.IfRange = new RangeConditionHeaderValue(parsedTag);
        }
        else if (!string.IsNullOrWhiteSpace(lastModified) && DateTimeOffset.TryParse(lastModified, out var dt))
        {
            req.Headers.IfRange = new RangeConditionHeaderValue(dt);
        }
    }

    private static bool IsETagCompatible(string? savedETag, string? remoteETag)
    {
        if (string.IsNullOrWhiteSpace(savedETag) || string.IsNullOrWhiteSpace(remoteETag))
            return true;
        return string.Equals(savedETag.Trim(), remoteETag.Trim(), StringComparison.Ordinal);
    }
    internal static long ValidateContentRange(
        ContentRangeHeaderValue? contentRange,
        long expectedStart,
        long requestedEnd,
        long? expectedTotalSize)
    {
        if (contentRange is null)
            throw new InvalidOperationException("HTTP 206 响应缺少 Content-Range 响应头");
        if (!string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"不支持的 Content-Range 单位：{contentRange.Unit}");
        if (!contentRange.HasRange || !contentRange.From.HasValue || !contentRange.To.HasValue)
            throw new InvalidOperationException("HTTP 206 响应的 Content-Range 范围无效");
        if (contentRange.From.Value != expectedStart)
            throw new InvalidOperationException(
                $"Content-Range 起点不匹配：期望 {expectedStart}，实际 {contentRange.From.Value}");
        if (contentRange.To.Value < expectedStart || contentRange.To.Value > requestedEnd)
            throw new InvalidOperationException(
                $"Content-Range 终点越界：实际 {contentRange.To.Value}，请求区间 [{expectedStart}, {requestedEnd}]");
        if (expectedTotalSize.HasValue && contentRange.HasLength && contentRange.Length!.Value != expectedTotalSize.Value)
            throw new InvalidOperationException(
                $"Content-Range 总大小不一致：期望 {expectedTotalSize.Value}，实际 {contentRange.Length.Value}");

        return contentRange.To.Value;
    }
}
