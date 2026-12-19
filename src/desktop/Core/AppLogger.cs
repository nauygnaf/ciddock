using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CidDock.Core;

/// <summary>
/// Rolling, token-scrubbed file logger stored under %LocalAppData%\CidDock\logs\.
/// Every log line and diagnostics export entry passes through SecretStore.Scrub.
/// </summary>
public sealed class AppLogger
{
    private const long MaxFileSizeBytes = 5L * 1024 * 1024; // 5 MB per file
    private const int MaxRetainedFiles = 7;

    private readonly object _sync = new();
    private readonly string _logDir;
    private readonly Func<string?, string> _scrubber;

    public AppLogger(Func<string?, string> scrubber, string? customLogDir = null)
    {
        _scrubber = scrubber ?? (s => s ?? string.Empty);
        _logDir = customLogDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CidDock",
            "logs");
    }

    public string LogDirectory => _logDir;

    public void Info(string category, string message) => Write("INFO", category, message, null);
    public void Warn(string category, string message) => Write("WARN", category, message, null);
    public void Error(string category, string message, Exception? ex = null) => Write("ERROR", category, message, ex);

    private void Write(string level, string category, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"));
            sb.Append(" [").Append(level).Append("] [").Append(category).Append("] ");
            sb.Append(_scrubber(message));
            if (ex is not null)
            {
                sb.AppendLine();
                sb.Append("  Exception: ").Append(ex.GetType().FullName).Append(": ").Append(_scrubber(ex.Message));
                if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                {
                    sb.AppendLine();
                    sb.Append(_scrubber(ex.StackTrace));
                }
            }
            sb.AppendLine();

            var line = sb.ToString();

            lock (_sync)
            {
                Directory.CreateDirectory(_logDir);
                var activePath = GetActiveLogPathLocked();
                File.AppendAllText(activePath, line, Encoding.UTF8);
                PruneOldLogsLocked();
            }
        }
        catch
        {
            // Logging must never crash the application.
        }
    }

    private string GetActiveLogPathLocked()
    {
        var basePath = Path.Combine(_logDir, $"ciddock-{DateTime.Now:yyyyMMdd}.log");
        if (File.Exists(basePath))
        {
            var info = new FileInfo(basePath);
            if (info.Length >= MaxFileSizeBytes)
            {
                var rolled = Path.Combine(_logDir, $"ciddock-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}.log");
                try
                {
                    File.Move(basePath, rolled, overwrite: false);
                }
                catch
                {
                    return rolled;
                }
            }
        }
        return basePath;
    }

    private void PruneOldLogsLocked()
    {
        try
        {
            var files = new DirectoryInfo(_logDir)
                .GetFiles("ciddock-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            for (var i = MaxRetainedFiles; i < files.Count; i++)
            {
                try { files[i].Delete(); } catch { }
            }
        }
        catch { }
    }

    public string ExportDiagnosticsZip(
        string outputZipPath,
        SecretStore store,
        string appVersion,
        string? webView2Version)
    {
        var dir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempZip = $"{outputZipPath}.{Guid.NewGuid():N}.tmp";
        var jsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        try
        {
            using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                // 1. Environment metadata
                var envInfo = new
                {
                    exportedAtUtc = DateTimeOffset.UtcNow,
                    appVersion,
                    webView2Version = string.IsNullOrWhiteSpace(webView2Version) ? "unavailable" : webView2Version,
                    osDescription = RuntimeInformation.OSDescription,
                    osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
                    processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    frameworkDescription = RuntimeInformation.FrameworkDescription
                };
                WriteTextEntry(archive, "environment.json", store.Scrub(JsonSerializer.Serialize(envInfo, jsonOpts)));

                // 2. Scrubbed safe configuration (never contains plaintext or ciphertext tokens)
                var safeCfg = store.GetSafeConfig();
                WriteTextEntry(archive, "config-safe.json", store.Scrub(JsonSerializer.Serialize(safeCfg, jsonOpts)));

                // 3. Rolling log files (double-scrubbed before archiving)
                List<FileInfo> logFiles;
                lock (_sync)
                {
                    logFiles = Directory.Exists(_logDir)
                        ? new DirectoryInfo(_logDir)
                            .GetFiles("ciddock-*.log")
                            .OrderByDescending(f => f.LastWriteTimeUtc)
                            .Take(MaxRetainedFiles)
                            .ToList()
                        : new List<FileInfo>();
                }

                foreach (var lf in logFiles)
                {
                    try
                    {
                        string content;
                        using (var reader = new FileStream(lf.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var sr = new StreamReader(reader, Encoding.UTF8))
                        {
                            content = sr.ReadToEnd();
                        }
                        WriteTextEntry(archive, $"logs/{lf.Name}", store.Scrub(content));
                    }
                    catch { }
                }
            }

            File.Move(tempZip, outputZipPath, overwrite: true);
            Info("Diagnostics", $"已导出脱敏诊断包：{Path.GetFileName(outputZipPath)}");
            return outputZipPath;
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            throw;
        }
    }

    private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }
}
