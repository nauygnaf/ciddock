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
    public List<DownloadTaskSnapshot> GetAllTasks()
    {
        return _tasks.Values
            .Select(CloneSnapshotLocked)
            .OrderByDescending(t => t.CreatedAt)
            .ToList();
    }

    public int GetActiveTaskCount()
    {
        var count = 0;
        foreach (var managed in _tasks.Values)
        {
            lock (managed.StateLock)
            {
                if (managed.Snapshot.Status is DownloadTaskStatus.Queued
                    or DownloadTaskStatus.Probing
                    or DownloadTaskStatus.Downloading
                    or DownloadTaskStatus.Committing)
                {
                    count++;
                }
            }
        }
        return count;
    }

    /// <summary>
    /// Scans the configured download directory for unfinished .part + .part.json pairs left over
    /// from previous failures or crashes and registers them as resumable tasks.
    /// </summary>
    public int LoadResumableTasks(string? directoryOverride = null)
    {
        var dir = string.IsNullOrWhiteSpace(directoryOverride)
            ? _store.GetSafeConfig().DownloadDir
            : directoryOverride;

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return 0;

        var loaded = 0;
        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = MaxDirectoryDepth + 2
        };
        var rootFull = Path.GetFullPath(dir);
        foreach (var metaPath in Directory.EnumerateFiles(dir, "*.part.json", enumOpts))
        {
            try
            {
                var json = File.ReadAllText(metaPath, Encoding.UTF8);
                var meta = JsonSerializer.Deserialize<PartMetadata>(json, MetaJsonOptions);
                if (meta is null || string.IsNullOrWhiteSpace(meta.Cid) || string.IsNullOrWhiteSpace(meta.TargetPath))
                    continue;

                var partPath = meta.TargetPath + ".part";
                if (!File.Exists(partPath))
                {
                    TryDelete(metaPath);
                    continue;
                }

                // Avoid duplicates if already tracked
                if (_tasks.Values.Any(t => string.Equals(t.ResumeTargetPath, meta.TargetPath, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var id = string.IsNullOrWhiteSpace(meta.TaskId) ? Guid.NewGuid().ToString("N")[..12] : meta.TaskId;
                if (_tasks.ContainsKey(id))
                    id = Guid.NewGuid().ToString("N")[..12];

                long received = meta.IsMultiSegment && meta.Segments.Count > 0
                    ? meta.Segments.Sum(s => Math.Max(0, Math.Min(s.End + 1, s.Current) - s.Start))
                    : new FileInfo(partPath).Length;

                var pct = meta.TotalBytes > 0 ? Math.Min(99.9, received * 100.0 / meta.TotalBytes) : 0;
                var fileName = !string.IsNullOrWhiteSpace(meta.FileName) ? meta.FileName : Path.GetFileName(meta.TargetPath);
                string? relPath = null;
                try
                {
                    var targetFull = Path.GetFullPath(meta.TargetPath);
                    var rel = Path.GetRelativePath(rootFull, targetFull).Replace('\\', '/');
                    if (!rel.StartsWith("../", StringComparison.Ordinal) && rel != ".." && rel.Contains('/'))
                        relPath = rel;
                }
                catch { }

                var snap = new DownloadTaskSnapshot
                {
                    Id = id,
                    Cid = meta.Cid,
                    Source = string.IsNullOrWhiteSpace(meta.Source)
                        ? (meta.IsIpns ? "/ipns/" : "/ipfs/") + meta.Cid + (meta.SubPath ?? "")
                        : meta.Source,
                    FileName = fileName,
                    RelativePath = relPath,
                    Status = DownloadTaskStatus.Failed,
                    CanResume = true,
                    ReceivedBytes = received,
                    TotalBytes = meta.TotalBytes,
                    ProgressPercent = pct,
                    Extension = Path.GetExtension(fileName).ToLowerInvariant(),
                    ErrorMessage = "检测到未完成的断点数据，点击「继续下载」即可断点续传",
                    CreatedAt = meta.UpdatedAt == default ? DateTimeOffset.Now : meta.UpdatedAt.ToLocalTime()
                };

                var managed = new ManagedTask(snap)
                {
                    SubPath = meta.SubPath,
                    PreferredName = fileName,
                    IsIpns = meta.IsIpns,
                    Gateway = _store.GetGatewaySnapshotById(meta.GatewayId),
                    DownloadDir = Path.GetDirectoryName(meta.TargetPath) ?? dir,
                    ParallelWorkers = Math.Clamp(_store.GetSafeConfig().ParallelWorkers, 1, 16),
                    ResumeTargetPath = meta.TargetPath,
                    ResumeMetadata = meta
                };

                if (_tasks.TryAdd(id, managed))
                {
                    loaded++;
                    Emit(managed);
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("Resume", $"跳过损坏的续传元数据 {Path.GetFileName(metaPath)}: {ex.Message}");
            }
        }

        if (loaded > 0)
            _logger?.Info("Resume", $"启动时恢复了 {loaded} 个可断点续传任务");
        return loaded;
    }

    public DownloadTaskSnapshot Enqueue(ParsedCidItem item, string? overrideName = null, string? relativeDir = null)
    {
        if (!string.IsNullOrEmpty(item.SubPath))
            CidParser.NormalizeAndEncodeSubPath(item.SubPath);

        var id = Guid.NewGuid().ToString("N")[..12];
        var displayName = CidParser.SanitizeFileName(overrideName ?? item.SuggestedName);
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = item.Cid;

        // Freeze immutable gateway + preference snapshot at enqueue time.
        var gwSnapshot = _store.GetActiveGatewaySnapshot();
        var cfg = _store.GetSafeConfig();

        // 目录下载：把任务落到 {下载根}/{相对目录}/ 下，保留网关的目录结构
        var downloadDir = cfg.DownloadDir;
        string? relativePath = null;
        if (!string.IsNullOrWhiteSpace(relativeDir))
        {
            var safeDir = relativeDir.Trim().Replace('\\', '/').Trim('/');
            if (!string.IsNullOrEmpty(safeDir) && IsSafeRelativeDirectory(safeDir))
            {
                relativePath = safeDir + "/" + displayName;
                downloadDir = Path.Combine(cfg.DownloadDir, safeDir.Replace('/', Path.DirectorySeparatorChar));
            }
        }

        var snap = new DownloadTaskSnapshot
        {
            Id = id,
            Cid = item.Cid,
            Source = (item.IsIpns ? "/ipns/" : "/ipfs/") + item.Cid + (item.SubPath ?? ""),
            FileName = displayName,
            RelativePath = relativePath,
            Status = DownloadTaskStatus.Queued,
            CanResume = false,
            Extension = Path.GetExtension(displayName).ToLowerInvariant(),
            CreatedAt = DateTimeOffset.Now
        };

        var managed = new ManagedTask(snap)
        {
            SubPath = item.SubPath,
            PreferredName = CidParser.SanitizeFileName(overrideName ?? item.SuggestedName),
            IsIpns = item.IsIpns,
            Gateway = gwSnapshot,
            DownloadDir = downloadDir,
            ParallelWorkers = Math.Clamp(cfg.ParallelWorkers, 1, 16)
        };
        _tasks[id] = managed;
        Emit(managed);

        _logger?.Info("Download", $"任务入队 id={id} source={snap.Source} gw={gwSnapshot?.Id ?? "none"}");
        CancellationTokenSource runCts;
        lock (managed.StateLock)
        {
            runCts = managed.Cts;
            managed.ActiveRun = Task.Run(() => RunTaskAsync(managed, runCts, previousRun: null));
        }
        return CloneSnapshotLocked(managed);
    }

    public DownloadTaskSnapshot? Resume(string taskId)
    {
        if (!_tasks.TryGetValue(taskId, out var managed))
            return null;

        lock (managed.StateLock)
        {
            if (managed.Snapshot.Status is not (DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled or DownloadTaskStatus.Paused))
                return CloneSnapshotLocked(managed);

            var partPath = string.IsNullOrWhiteSpace(managed.ResumeTargetPath)
                ? null
                : managed.ResumeTargetPath + ".part";
            var metaPath = string.IsNullOrWhiteSpace(managed.ResumeTargetPath)
                ? null
                : GetMetaPath(managed.ResumeTargetPath);

            if (partPath is not null && metaPath is not null && File.Exists(partPath) && File.Exists(metaPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<PartMetadata>(File.ReadAllText(metaPath, Encoding.UTF8), MetaJsonOptions);
                    if (loaded is not null)
                        managed.ResumeMetadata = loaded;
                }
                catch { }
            }

            // Refresh immutable gateway snapshot (preferring original gateway if still configured).
            var origGwId = managed.ResumeMetadata?.GatewayId ?? managed.Gateway?.Id;
            managed.Gateway = _store.GetGatewaySnapshotById(origGwId) ?? _store.GetActiveGatewaySnapshot();
            managed.ParallelWorkers = Math.Clamp(_store.GetSafeConfig().ParallelWorkers, 1, 16);

            var prevRun = managed.ActiveRun;
            var newCts = new CancellationTokenSource();
            managed.Cts = newCts;
            managed.PauseRequested = false;
            managed.Removed = false;
            TransitionLocked(managed, DownloadTaskStatus.Queued);
            managed.Snapshot.ErrorMessage = null;
            managed.Snapshot.ErrorCode = null;
            managed.Snapshot.Verified = false;
            managed.Snapshot.SpeedBytesPerSec = 0;
            managed.Snapshot.EtaSeconds = 0;
            managed.ActiveRun = Task.Run(() => RunTaskAsync(managed, newCts, prevRun));
        }

        Emit(managed);
        _logger?.Info("Resume", $"开始断点续传任务 id={taskId}");
        return CloneSnapshotLocked(managed);
    }

    public bool Cancel(string taskId)
    {
        if (_tasks.TryGetValue(taskId, out var managed))
        {
            lock (managed.StateLock)
            {
                try { managed.Cts.Cancel(); } catch { }
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// 暂停任务：中止当前传输但保留 .part 与元数据，状态转为 Paused，之后可由 Resume 继续。
    /// </summary>
    public bool Pause(string taskId)
    {
        if (!_tasks.TryGetValue(taskId, out var managed))
            return false;

        lock (managed.StateLock)
        {
            if (DownloadStateMachine.IsTerminal(managed.Snapshot.Status) ||
                managed.Snapshot.Status == DownloadTaskStatus.Paused)
                return false;

            managed.PauseRequested = true;
            try { managed.Cts.Cancel(); } catch { }
        }
        return true;
    }

    public bool Remove(string taskId)
    {
        if (_tasks.TryRemove(taskId, out var managed))
        {
            string? targetToClean;
            lock (managed.StateLock)
            {
                managed.Removed = true;
                try { managed.Cts.Cancel(); } catch { }
                targetToClean = managed.ResumeTargetPath;
            }
            if (!string.IsNullOrWhiteSpace(targetToClean))
            {
                TryDelete(targetToClean + ".part");
                TryDelete(GetMetaPath(targetToClean));
            }
            return true;
        }
        return false;
    }
    private async Task RunTaskAsync(ManagedTask managed, CancellationTokenSource runCts, Task? previousRun)
    {
        if (previousRun is not null)
        {
            try { await previousRun.ConfigureAwait(false); } catch { }
        }

        var ct = runCts.Token;
        string taskToken = string.Empty;
        var slotAcquired = false;

        try
        {
            // Enforce global concurrent task limit (2~3 tasks) so pasting 10 CIDs won't flood the gateway.
            await _taskSlots.WaitAsync(ct);
            slotAcquired = true;

            var gw = managed.Gateway;
            if (gw is null || string.IsNullOrWhiteSpace(gw.BaseUrl))
                throw new EngineErrorException("ERR_GATEWAY_UNCONFIGURED", "请先在「网关设置」中配置专属网关地址");

            var token = _store.DecryptToken(gw);
            taskToken = token;
            if (gw.AuthMode != AuthMode.None && string.IsNullOrWhiteSpace(token))
                throw new EngineErrorException("ERR_TOKEN_MISSING", "当前网关尚未配置密钥，请先在「网关设置」中填写");

            var outDir = string.IsNullOrWhiteSpace(managed.DownloadDir)
                ? SecretStore.GetDefaultDownloadDir()
                : managed.DownloadDir;
            Directory.CreateDirectory(outDir);

            Transition(managed, DownloadTaskStatus.Probing);

            string activeCid;
            lock (managed.StateLock) { activeCid = managed.Snapshot.Cid; }

            // Auto-resolve IPNS dynamic keys (k51...) to concrete /ipfs/<CID> via official Delegated Routing
            if (managed.IsIpns && CidParser.IsValidIpnsKey(activeCid))
            {
                var resolvedCid = await GetIpnsResolver().ResolveToCidAsync(activeCid, ct);
                lock (managed.StateLock)
                {
                    if (managed.Snapshot.FileName == managed.Snapshot.Cid)
                        managed.Snapshot.FileName = resolvedCid;
                    managed.Snapshot.Cid = resolvedCid;
                }
                activeCid = resolvedCid;
                Emit(managed);
            }

            var probe = await ProbeWithRetryAsync(gw, token, activeCid, managed.SubPath, ct);

            var chosenName = !string.IsNullOrWhiteSpace(managed.PreferredName)
                ? managed.PreferredName
                : (!string.IsNullOrWhiteSpace(probe.FileName) ? probe.FileName : activeCid);

            if (string.IsNullOrEmpty(Path.GetExtension(chosenName)) && !string.IsNullOrEmpty(probe.ContentType))
            {
                var extHint = FileSniffer.ExtensionFromContentType(probe.ContentType);
                if (!string.IsNullOrEmpty(extHint))
                    chosenName += extHint;
            }

            lock (managed.StateLock)
            {
                managed.Snapshot.FileName = chosenName;
                managed.Snapshot.Extension = Path.GetExtension(chosenName).ToLowerInvariant();
                managed.Snapshot.TotalBytes = probe.ContentLength;
                TransitionLocked(managed, DownloadTaskStatus.Downloading);
            }
            Emit(managed);

            string finalPath;
            long finalSize;

            // Public gateways enforce aggressive rate limits: cap default concurrency to 2 segments.
            var requestedWorkers = gw.AuthMode == AuthMode.None
                ? Math.Min(managed.ParallelWorkers, 2)
                : managed.ParallelWorkers;
            var maxWorkers = GetEffectiveMaxWorkers(gw.Id, requestedWorkers);
            var canParallel = probe.AcceptsRanges && probe.ContentLength >= _parallelMinBytes && maxWorkers > 1;

            if (canParallel)
            {
                try
                {
                    (finalPath, finalSize) = await DownloadRangesAsync(
                        managed, gw, token, outDir, chosenName, probe, maxWorkers, ct);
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
                catch (HttpRequestException hex) when (hex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    throw;
                }
                catch (InvalidOperationException segEx)
                {
                    // Protocol incompatibility (non-206 or invalid Content-Range): clean multi-segment part and fallback to single stream.
                    _logger?.Warn("Download", $"分段协议不兼容，回退单流下载 id={managed.Snapshot.Id}: {_store.Scrub(segEx.Message, taskToken)}");
                    if (managed.ResumeMetadata is { IsMultiSegment: true } && !string.IsNullOrWhiteSpace(managed.ResumeTargetPath))
                    {
                        TryDelete(managed.ResumeTargetPath + ".part");
                        TryDelete(GetMetaPath(managed.ResumeTargetPath));
                        managed.ResumeMetadata = null;
                    }
                    lock (managed.StateLock)
                    {
                        managed.Snapshot.ReceivedBytes = 0;
                        managed.Snapshot.ProgressPercent = 0;
                        managed.Snapshot.ActiveWorkers = 1;
                    }
                    Emit(managed);

                    (finalPath, finalSize) = await DownloadSingleAsync(
                        managed, gw, token, outDir, chosenName, probe, ct);
                }
            }
            else
            {
                lock (managed.StateLock) { managed.Snapshot.ActiveWorkers = 1; }
                (finalPath, finalSize) = await DownloadSingleAsync(
                    managed, gw, token, outDir, chosenName, probe, ct);
            }

            string finalFileName;
            string finalExt;
            string snapId;
            string snapCid;
            bool snapVerified;
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Completed);
                managed.Snapshot.CanResume = false;
                managed.Snapshot.FilePath = finalPath;
                managed.Snapshot.FileName = Path.GetFileName(finalPath);
                managed.Snapshot.Extension = Path.GetExtension(finalPath).ToLowerInvariant();
                managed.Snapshot.ReceivedBytes = finalSize;
                managed.Snapshot.TotalBytes = finalSize;
                managed.Snapshot.ProgressPercent = 100;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorMessage = null;
                managed.Snapshot.ErrorCode = null;
                managed.ResumeTargetPath = null;
                managed.ResumeMetadata = null;
                finalFileName = managed.Snapshot.FileName;
                finalExt = managed.Snapshot.Extension;
                snapId = managed.Snapshot.Id;
                snapCid = managed.Snapshot.Cid;
                snapVerified = managed.Snapshot.Verified;
            }
            Emit(managed);

            _logger?.Info("Download", $"任务完成 id={snapId} file={finalFileName} size={finalSize} verified={snapVerified}");

            _store.AddHistory(new HistoryItem
            {
                Id = snapId,
                Cid = snapCid,
                FileName = finalFileName,
                FilePath = finalPath,
                SizeBytes = finalSize,
                Extension = finalExt,
                Verified = snapVerified,
                CompletedAt = DateTimeOffset.Now
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var canResume = HasResumableArtifacts(managed);
            bool paused;
            bool terminal;
            lock (managed.StateLock)
            {
                paused = managed.PauseRequested;
                terminal = DownloadStateMachine.IsTerminal(managed.Snapshot.Status);
                if (!terminal)
                {
                    TransitionLocked(managed, paused ? DownloadTaskStatus.Paused : DownloadTaskStatus.Cancelled);
                    managed.Snapshot.CanResume = canResume || paused;
                    managed.Snapshot.SpeedBytesPerSec = 0;
                    managed.Snapshot.EtaSeconds = 0;
                    managed.Snapshot.ActiveWorkers = 0;
                    managed.Snapshot.ErrorCode = paused ? "ERR_PAUSED" : "ERR_CANCELLED";
                    managed.Snapshot.ErrorMessage = paused
                        ? "已暂停（已保留断点，可继续）"
                        : (canResume ? "已取消下载（已保留断点，可继续）" : "已取消下载");
                }
            }
            Emit(managed);
            if (!terminal)
                _logger?.Info("Download", $"任务{(paused ? "暂停" : "取消")} id={managed.Snapshot.Id} canResume={canResume}");
        }
        catch (OperationCanceledException)
        {
            var canResume = HasResumableArtifacts(managed);
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Failed);
                managed.Snapshot.CanResume = canResume;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorCode = "ERR_TIMEOUT";
                managed.Snapshot.ErrorMessage = "请求超时：网关长时间无响应，请检查网络后重试";
            }
            Emit(managed);
            _logger?.Warn("Download", $"任务超时失败 id={managed.Snapshot.Id} canResume={canResume}");
        }
        catch (HttpRequestException ex)
        {
            var canResume = HasResumableArtifacts(managed);
            var friendly = FriendlyHttpError(ex, taskToken);
            var errCode = ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "ERR_GATEWAY_AUTH",
                HttpStatusCode.NotFound => "ERR_NOT_FOUND",
                HttpStatusCode.TooManyRequests => "ERR_RATE_LIMITED",
                _ => "ERR_HTTP_FAILED"
            };
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Failed);
                managed.Snapshot.CanResume = canResume;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorCode = errCode;
                managed.Snapshot.ErrorMessage = friendly;
            }
            Emit(managed);
            _logger?.Error("Download", $"任务 HTTP 失败 id={managed.Snapshot.Id}: {friendly}");
        }
        catch (IntegrityVerificationException ex)
        {
            var scrubbed = _store.Scrub(ex.Message, taskToken);
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Failed);
                managed.Snapshot.CanResume = false;
                managed.Snapshot.Verified = false;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorCode = "ERR_HASH_MISMATCH";
                managed.Snapshot.ErrorMessage = scrubbed;
            }
            Emit(managed);
            _logger?.Error("Verify", $"任务完整性校验失败 id={managed.Snapshot.Id}: {scrubbed}");
        }
        catch (CrossOriginRedirectException ex)
        {
            var scrubbed = _store.Scrub(ex.Message, taskToken);
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Failed);
                managed.Snapshot.CanResume = false;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorCode = "ERR_CROSS_ORIGIN_REDIRECT";
                managed.Snapshot.ErrorMessage = scrubbed;
            }
            Emit(managed);
            _logger?.Error("Security", $"跨源重定向拦截 id={managed.Snapshot.Id}: {scrubbed}");
        }
        catch (EngineErrorException ex)
        {
            var canResume = HasResumableArtifacts(managed);
            var scrubbed = _store.Scrub(ex.Message, taskToken);
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Failed);
                managed.Snapshot.CanResume = canResume;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorCode = ex.Code;
                managed.Snapshot.ErrorMessage = scrubbed;
            }
            Emit(managed);
            _logger?.Error("Download", $"任务失败 ({ex.Code}) id={managed.Snapshot.Id}: {scrubbed}");
        }
        catch (Exception ex)
        {
            var canResume = HasResumableArtifacts(managed);
            var scrubbed = _store.Scrub(ex.Message, taskToken);
            lock (managed.StateLock)
            {
                TransitionLocked(managed, DownloadTaskStatus.Failed);
                managed.Snapshot.CanResume = canResume;
                managed.Snapshot.SpeedBytesPerSec = 0;
                managed.Snapshot.EtaSeconds = 0;
                managed.Snapshot.ActiveWorkers = 0;
                managed.Snapshot.ErrorCode = "ERR_UNKNOWN";
                managed.Snapshot.ErrorMessage = scrubbed;
            }
            Emit(managed);
            _logger?.Error("Download", $"任务异常失败 id={managed.Snapshot.Id}: {scrubbed}");
        }
        finally
        {
            if (slotAcquired)
                _taskSlots.Release();

            string? removedTarget = null;
            lock (managed.StateLock)
            {
                if (managed.Removed)
                    removedTarget = managed.ResumeTargetPath;
            }
            if (!string.IsNullOrWhiteSpace(removedTarget))
            {
                TryDelete(removedTarget + ".part");
                TryDelete(GetMetaPath(removedTarget));
            }
            try { runCts.Dispose(); } catch { }
        }
    }
    private static bool HasResumableArtifacts(ManagedTask managed)
    {
        var target = managed.ResumeTargetPath;
        if (string.IsNullOrWhiteSpace(target)) return false;
        var partPath = target + ".part";
        var metaPath = GetMetaPath(target);
        return File.Exists(partPath) && File.Exists(metaPath);
    }
}
