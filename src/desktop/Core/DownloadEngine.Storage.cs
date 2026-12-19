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
    // ---- 断点续传元数据原子写 ----
    internal static string GetMetaPath(string targetPath) => targetPath + ".part.json";

    private static void SavePartMetadata(PartMetadata meta)
    {
        var metaPath = GetMetaPath(meta.TargetPath);
        var tempPath = $"{metaPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(meta, MetaJsonOptions);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, metaPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    // ---- 目标文件路径预留 ----
    private static readonly object PathLock = new();
    private static readonly HashSet<string> ReservedPaths = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsPathTaken(string p) =>
        ReservedPaths.Contains(p) || File.Exists(p) || Directory.Exists(p) || File.Exists(p + ".part");

    private static string NextFreePathLocked(string desired)
    {
        var dir = Path.GetDirectoryName(desired) ?? "";
        var name = Path.GetFileNameWithoutExtension(desired);
        var ext = Path.GetExtension(desired);
        var candidate = desired;
        for (var i = 1; IsPathTaken(candidate); i++)
            candidate = Path.Combine(dir, $"{name} ({i}){ext}");
        return candidate;
    }

    internal static string ReservePath(string desired)
    {
        lock (PathLock)
        {
            var path = NextFreePathLocked(desired);
            EnsureParentDirectory(path);
            ReservedPaths.Add(path);
            return path;
        }
    }

    internal static string ReserveExactOrNewPath(string existingTargetPath)
    {
        lock (PathLock)
        {
            if (!ReservedPaths.Contains(existingTargetPath) && !File.Exists(existingTargetPath) && !Directory.Exists(existingTargetPath))
            {
                EnsureParentDirectory(existingTargetPath);
                ReservedPaths.Add(existingTargetPath);
                return existingTargetPath;
            }
            var path = NextFreePathLocked(existingTargetPath);
            EnsureParentDirectory(path);
            ReservedPaths.Add(path);
            return path;
        }
    }

    // 目录下载会把任务落到子目录，父目录可能还不存在
    private static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir) || Directory.Exists(dir))
            return;
        try { Directory.CreateDirectory(dir); } catch { }
    }

    internal static void ReleasePath(string path)
    {
        lock (PathLock) ReservedPaths.Remove(path);
    }
    /// <summary>
    /// For single raw-codec CIDv1 blocks (0x55), cryptographically verifies the completed .part
    /// file against the CID multihash before atomic commit. Deletes tainted .part files on mismatch.
    /// </summary>
    internal bool VerifyRawBlockIfApplicable(string cid, string? subPath, string partPath, string targetPath)
    {
        if (!CidBlockVerifier.IsRawSingleBlockVerifiable(cid, subPath))
            return false;

        if (!CidBlockVerifier.VerifyFile(cid, partPath))
        {
            TryDelete(partPath);
            TryDelete(GetMetaPath(targetPath));
            _logger?.Error("Verify", $"CID 完整性校验失败（疑似网关篡改或传输损坏）cid={cid}");
            throw new IntegrityVerificationException(
                $"内容完整性校验失败：下载数据与 CID ({cid}) 的哈希值不匹配，已拦截并删除临时文件。");
        }

        _logger?.Info("Verify", $"CID raw 块哈希校验通过 cid={cid}");
        return true;
    }

    internal static string CommitPartAndEnsureExtension(string partPath, string reservedTarget, string? contentTypeHint)
    {
        var desiredFinal = reservedTarget;
        if (string.IsNullOrEmpty(Path.GetExtension(desiredFinal)))
        {
            var ext = FileSniffer.SniffExtensionFromFile(partPath);
            if (string.IsNullOrEmpty(ext))
                ext = FileSniffer.ExtensionFromContentType(contentTypeHint);
            if (!string.IsNullOrEmpty(ext))
                desiredFinal = desiredFinal + ext;
        }

        lock (PathLock)
        {
            var final = desiredFinal;
            if (!string.Equals(final, reservedTarget, StringComparison.OrdinalIgnoreCase))
            {
                if (IsPathTaken(final))
                    final = NextFreePathLocked(final);
            }
            else if (File.Exists(final) || Directory.Exists(final))
            {
                ReservedPaths.Remove(reservedTarget);
                final = NextFreePathLocked(reservedTarget);
                ReservedPaths.Add(reservedTarget);
            }

            File.Move(partPath, final, overwrite: false);
            return final;
        }
    }
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}
