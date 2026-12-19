using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace CidDock.Core;

/// <summary>
/// Encrypts and persists gateway secrets using Windows DPAPI (CurrentUser scope).
/// Secrets are never written in plaintext and are never sent back to the WebView UI.
/// </summary>
public sealed class SecretStore
{
    public const int MaxHistoryCount = 100;
    public const long MaxSpeedLimitBytesPerSec = 1024L * 1024 * 1024; // 1 GB/s 上限，防止异常配置
    private const string Prefix = "dpapi:v1:";
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("CidDock.Vault.Entropy.v1");
    private static readonly Regex LegacyQueryTokenRegex = new(
        @"(pinataGatewayToken=)([^&\s""']+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BearerHeaderLeakRegex = new(
        @"(Authorization\s*:\s*Bearer\s+)([^\s""']+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex PinataHeaderLeakRegex = new(
        @"(x-pinata-gateway-token\s*:\s*)([^\s""']+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _sync = new();
    private readonly string _vaultPath;
    private readonly string _crossProcessMutexName;
    private readonly ConcurrentDictionary<string, string> _scrubDecryptCache = new(StringComparer.Ordinal);
    private VaultConfig _config;

    public SecretStore(string? customVaultPath = null)
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CidDock");
        _vaultPath = Path.GetFullPath(customVaultPath ?? Path.Combine(baseDir, "vault.json"));
        _crossProcessMutexName = BuildVaultMutexName(_vaultPath);
        _config = LoadOrCreate();
    }

    private static string BuildVaultMutexName(string fullPath)
    {
        var normalized = fullPath.Trim().ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return @"Local\CidDock.Vault." + Convert.ToHexString(hash)[..16];
    }

    private T WithCrossProcessLock<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, _crossProcessMutexName);
        var acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(10));
            }
            catch (AbandonedMutexException)
            {
                // Previous process crashed while holding lock; safe to take ownership.
                acquired = true;
            }

            if (!acquired)
                throw new TimeoutException("等待 vault.json 跨进程锁超时");

            return action();
        }
        finally
        {
            if (acquired)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private void WithCrossProcessLock(Action action)
    {
        WithCrossProcessLock(() =>
        {
            action();
            return true;
        });
    }

    public string VaultPath => _vaultPath;

    public VaultConfig SnapshotRaw()
    {
        lock (_sync)
        {
            return new VaultConfig
            {
                SchemaVersion = _config.SchemaVersion,
                ActiveGatewayId = _config.ActiveGatewayId,
                DownloadDir = _config.DownloadDir,
                ParallelWorkers = _config.ParallelWorkers,
                MaxSpeedBytesPerSec = _config.MaxSpeedBytesPerSec,
                Theme = _config.Theme,
                Language = _config.Language,
                Gateways = _config.Gateways.Select(g => g.Clone()).ToList(),
                History = _config.History.Select(h => h.Clone()).ToList()
            };
        }
    }

    public SafeConfigDto GetSafeConfig()
    {
        lock (_sync)
        {
            return new SafeConfigDto
            {
                ActiveGatewayId = _config.ActiveGatewayId,
                DownloadDir = string.IsNullOrWhiteSpace(_config.DownloadDir)
                    ? GetDefaultDownloadDir()
                    : _config.DownloadDir,
                ParallelWorkers = Math.Clamp(_config.ParallelWorkers, 1, 16),
                MaxSpeedBytesPerSec = Math.Clamp(_config.MaxSpeedBytesPerSec, 0, MaxSpeedLimitBytesPerSec),
                Theme = _config.Theme,
                Language = _config.Language,
                Gateways = _config.Gateways.Select(g => new SafeGatewayDto
                {
                    Id = g.Id,
                    Name = g.Name,
                    BaseUrl = g.BaseUrl,
                    AuthMode = g.AuthMode.ToString(),
                    CustomHeaderName = g.CustomHeaderName,
                    HasToken = !string.IsNullOrWhiteSpace(g.EncryptedToken),
                    TokenStatusText = string.IsNullOrWhiteSpace(g.EncryptedToken)
                        ? "未配置密钥"
                        : "已通过 DPAPI 加密保存"
                }).ToList(),
                History = _config.History.Take(MaxHistoryCount).Select(h => h.Clone()).ToList()
            };
        }
    }

    public GatewayProfile? GetActiveGateway()
    {
        lock (_sync)
        {
            var gw = _config.Gateways.FirstOrDefault(g => g.Id == _config.ActiveGatewayId)
                     ?? _config.Gateways.FirstOrDefault();
            return gw?.Clone();
        }
    }

    public GatewaySnapshot? GetActiveGatewaySnapshot()
    {
        lock (_sync)
        {
            var gw = _config.Gateways.FirstOrDefault(g => g.Id == _config.ActiveGatewayId)
                     ?? _config.Gateways.FirstOrDefault();
            if (gw is null) return null;
            EnsureSecureGatewayTransport(gw.BaseUrl.Trim(), gw.AuthMode);
            return GatewaySnapshot.FromProfile(gw);
        }
    }

    public GatewayProfile? GetGatewayById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return GetActiveGateway();
        lock (_sync)
        {
            var gw = _config.Gateways.FirstOrDefault(g => g.Id == id)
                     ?? _config.Gateways.FirstOrDefault(g => g.Id == _config.ActiveGatewayId)
                     ?? _config.Gateways.FirstOrDefault();
            return gw?.Clone();
        }
    }

    public GatewaySnapshot? GetGatewaySnapshotById(string? id)
    {
        var gw = GetGatewayById(id);
        if (gw is null) return null;
        EnsureSecureGatewayTransport(gw.BaseUrl.Trim(), gw.AuthMode);
        return GatewaySnapshot.FromProfile(gw);
    }

    public string DecryptToken(GatewayProfile? profile) =>
        DecryptEncryptedToken(profile?.EncryptedToken);

    public string DecryptToken(GatewaySnapshot? snapshot) =>
        DecryptEncryptedToken(snapshot?.EncryptedToken);

    private static string DecryptEncryptedToken(string? encryptedToken)
    {
        if (string.IsNullOrWhiteSpace(encryptedToken))
            return string.Empty;

        try
        {
            var raw = encryptedToken.Trim();
            if (!raw.StartsWith(Prefix, StringComparison.Ordinal))
                return string.Empty;

            var cipher = Convert.FromBase64String(raw[Prefix.Length..]);
            var plain = ProtectedData.Unprotect(cipher, AppEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string EncryptToken(string plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
            return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(plaintext.Trim());
        var cipher = ProtectedData.Protect(bytes, AppEntropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(cipher);
    }

    public SafeConfigDto SaveGateway(SaveGatewayRequest req)
    {
        var normalizedUrl = NormalizeGatewayUrl(req.BaseUrl);
        if (!Enum.TryParse<AuthMode>(req.AuthMode, ignoreCase: true, out var mode))
            mode = AuthMode.PinataHeader;

        EnsureSecureGatewayTransport(normalizedUrl, mode);

        var encryptedNewToken = !req.ClearToken && !string.IsNullOrWhiteSpace(req.Token)
            ? EncryptToken(req.Token)
            : null;
        var requestedId = string.IsNullOrWhiteSpace(req.Id) ? null : req.Id.Trim();
        var fallbackNewId = Guid.NewGuid().ToString("N")[..10];

        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                GatewayProfile? target = null;
                if (!string.IsNullOrWhiteSpace(requestedId))
                    target = cfg.Gateways.FirstOrDefault(g => g.Id == requestedId);

                if (target is null)
                {
                    target = new GatewayProfile
                    {
                        Id = !string.IsNullOrWhiteSpace(requestedId) && cfg.Gateways.All(g => g.Id != requestedId)
                            ? requestedId
                            : fallbackNewId
                    };
                    cfg.Gateways.Add(target);
                }

                target.Name = string.IsNullOrWhiteSpace(req.Name) ? "专属 IPFS 网关" : req.Name.Trim();
                target.BaseUrl = normalizedUrl;
                target.AuthMode = mode;
                target.CustomHeaderName = string.IsNullOrWhiteSpace(req.CustomHeaderName)
                    ? "x-pinata-gateway-token"
                    : req.CustomHeaderName.Trim();

                if (req.ClearToken)
                {
                    target.EncryptedToken = string.Empty;
                }
                else if (encryptedNewToken is not null)
                {
                    target.EncryptedToken = encryptedNewToken;
                }

                if (string.IsNullOrWhiteSpace(cfg.ActiveGatewayId) ||
                    cfg.Gateways.All(g => g.Id != cfg.ActiveGatewayId))
                {
                    cfg.ActiveGatewayId = target.Id;
                }

                return true;
            });
            return GetSafeConfig();
        }
    }

    public SafeConfigDto SetActiveGateway(string id)
    {
        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                if (!cfg.Gateways.Any(g => g.Id == id))
                    return false;
                cfg.ActiveGatewayId = id;
                return true;
            });
            return GetSafeConfig();
        }
    }

    public SafeConfigDto DeleteGateway(string id)
    {
        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                if (cfg.Gateways.Count <= 1)
                    return false;
                var removed = cfg.Gateways.RemoveAll(g => g.Id == id);
                if (removed == 0)
                    return false;
                if (cfg.ActiveGatewayId == id)
                    cfg.ActiveGatewayId = cfg.Gateways.FirstOrDefault()?.Id ?? "";
                return true;
            });
            return GetSafeConfig();
        }
    }

    public SafeConfigDto UpdatePreferences(
        string? downloadDir,
        int? parallelWorkers,
        string? theme,
        long? maxSpeedBytesPerSec = null,
        string? language = null)
    {
        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                if (!string.IsNullOrWhiteSpace(downloadDir))
                    cfg.DownloadDir = downloadDir.Trim();
                if (parallelWorkers.HasValue)
                    cfg.ParallelWorkers = Math.Clamp(parallelWorkers.Value, 1, 16);
                if (maxSpeedBytesPerSec.HasValue)
                    cfg.MaxSpeedBytesPerSec = Math.Clamp(maxSpeedBytesPerSec.Value, 0, MaxSpeedLimitBytesPerSec);
                if (theme is "ikb" or "midnight-ink" or "ink-classic" or "safety-orange")
                    cfg.Theme = theme;
                if (language is "zh" or "en")
                    cfg.Language = language;
                return true;
            });
            return GetSafeConfig();
        }
    }

    /// <summary>
    /// 限速器热路径读取：不复制整份配置，避免每个数据块都分配一次 SafeConfigDto。
    /// </summary>
    public long GetMaxSpeedBytesPerSec()
    {
        lock (_sync)
        {
            return Math.Clamp(_config.MaxSpeedBytesPerSec, 0, MaxSpeedLimitBytesPerSec);
        }
    }

    public void AddHistory(HistoryItem item)
    {
        var copy = item.Clone();
        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                cfg.History.Insert(0, copy.Clone());
                if (cfg.History.Count > MaxHistoryCount)
                    cfg.History.RemoveRange(MaxHistoryCount, cfg.History.Count - MaxHistoryCount);
                return true;
            });
        }
    }

    public SafeConfigDto ClearHistory()
    {
        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                cfg.History.Clear();
                return true;
            });
            return GetSafeConfig();
        }
    }

    public string Scrub(string? input) => Scrub(input, Array.Empty<string?>());

    public string Scrub(string? input, params string?[] extraTokens)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var output = input;
        var tokens = new List<string>();
        List<string> encryptedTokens;
        lock (_sync)
        {
            encryptedTokens = _config.Gateways
                .Select(g => g.EncryptedToken)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();
        }
        foreach (var enc in encryptedTokens)
        {
            var token = DecryptForScrubCached(enc);
            if (!string.IsNullOrEmpty(token))
                tokens.Add(token);
        }
        if (extraTokens is not null)
        {
            foreach (var extra in extraTokens)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                    tokens.Add(extra.Trim());
            }
        }
        foreach (var token in tokens)
        {
            output = output.Replace(token, "***", StringComparison.Ordinal);
            var escaped = Uri.EscapeDataString(token);
            if (!string.Equals(escaped, token, StringComparison.Ordinal))
                output = output.Replace(escaped, "***", StringComparison.Ordinal);
        }

        // Fallback structural scrubbing so rotated/deleted tokens still never leak in logs or errors.
        output = LegacyQueryTokenRegex.Replace(output, "$1***");
        output = BearerHeaderLeakRegex.Replace(output, "$1***");
        output = PinataHeaderLeakRegex.Replace(output, "$1***");
        return output;
    }

    private static string ComputeTokenHash(string trimmedEncryptedToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(trimmedEncryptedToken));
        return Convert.ToHexString(hash);
    }

    private string DecryptForScrubCached(string encryptedToken)
    {
        var raw = encryptedToken.Trim();
        var hashKey = ComputeTokenHash(raw);
        if (_scrubDecryptCache.TryGetValue(hashKey, out var cached))
            return cached;

        var plain = DecryptEncryptedToken(raw);
        if (_scrubDecryptCache.Count >= 64)
            _scrubDecryptCache.Clear();
        _scrubDecryptCache[hashKey] = plain;
        return plain;
    }

    private void PruneScrubCache(VaultConfig config)
    {
        if (_scrubDecryptCache.IsEmpty) return;
        var activeHashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var gw in config.Gateways)
        {
            if (!string.IsNullOrWhiteSpace(gw.EncryptedToken))
                activeHashes.Add(ComputeTokenHash(gw.EncryptedToken.Trim()));
        }
        foreach (var key in _scrubDecryptCache.Keys)
        {
            if (!activeHashes.Contains(key))
                _scrubDecryptCache.TryRemove(key, out _);
        }
    }

    private static bool IsInsecureRemoteHttp(string? baseUrl, AuthMode mode)
    {
        if (mode == AuthMode.None || string.IsNullOrWhiteSpace(baseUrl))
            return false;
        return Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)
               && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
               && !IsLoopbackHost(uri);
    }

    public static bool IsLoopbackHost(Uri uri)
    {
        if (uri.IsLoopback) return true;
        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || uri.Host.Equals("127.0.0.1", StringComparison.Ordinal)
               || uri.Host.Equals("::1", StringComparison.Ordinal);
    }

    public static void EnsureSecureGatewayTransport(string normalizedBaseUrl, AuthMode mode)
    {
        if (string.IsNullOrWhiteSpace(normalizedBaseUrl)) return;
        if (!Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException("专属网关地址格式无效，请填写合法的 https:// 域名");
        }
        if (mode != AuthMode.None &&
            uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !IsLoopbackHost(uri))
        {
            throw new InvalidOperationException(
                "安全拦截：带密钥鉴权的专属网关必须使用 HTTPS（仅 localhost / 127.0.0.1 允许 HTTP 本地调试）");
        }
    }

    public static string NormalizeGatewayUrl(string raw)
    {
        var url = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(url)) return string.Empty;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }
        url = url.TrimEnd('/');
        if (url.EndsWith("/ipfs", StringComparison.OrdinalIgnoreCase))
            url = url[..^5];
        return url;
    }

    public static string GetDefaultDownloadDir()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(profile, "Downloads");
        return Directory.Exists(downloads) ? downloads : profile;
    }

    private VaultConfig LoadOrCreate()
    {
        return WithCrossProcessLock(() => LoadFromDiskNoLock() ?? CreateDefaultConfig());
    }

    private VaultConfig? LoadFromDiskNoLock()
    {
        if (!File.Exists(_vaultPath))
            return null;

        try
        {
            var json = File.ReadAllText(_vaultPath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<VaultConfig>(json, JsonOptions);
            if (loaded is not null)
            {
                NormalizeConfigInPlace(loaded);
                return loaded;
            }
        }
        catch
        {
            // Fall through to backup corrupt file below.
        }

        // 文件损坏时回退到默认配置，但先把原文件改名备份，
        // 否则下一次保存就会静默覆盖，用户已有的网关配置与历史将无法找回。
        try
        {
            if (File.Exists(_vaultPath))
                File.Copy(_vaultPath, $"{_vaultPath}.corrupt-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
        }
        catch { }

        return null;
    }

    public static IReadOnlyList<(string Id, string Name, string BaseUrl)> BuiltInPublicGateways { get; } = new[]
    {
        ("public-ipfs-io", "ipfs.io (Public)", "https://ipfs.io"),
        ("public-dweb", "dweb.link (Public)", "https://dweb.link"),
        ("public-w3s", "w3s.link (Public)", "https://w3s.link"),
        ("public-4everland", "4everland.io (Public)", "https://4everland.io")
    };

    public SafeConfigDto EnsurePublicGatewayAndActivate(string id, string name, string baseUrl)
    {
        var normalized = NormalizeGatewayUrl(baseUrl);
        lock (_sync)
        {
            PersistLocked(cfg =>
            {
                var existing = cfg.Gateways.FirstOrDefault(g =>
                    string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase) ||
                    (g.AuthMode == AuthMode.None && string.Equals(g.BaseUrl, normalized, StringComparison.OrdinalIgnoreCase)));
                if (existing is null)
                {
                    existing = new GatewayProfile
                    {
                        Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N")[..10] : id,
                        Name = name,
                        BaseUrl = normalized,
                        AuthMode = AuthMode.None,
                        CustomHeaderName = "",
                        EncryptedToken = ""
                    };
                    cfg.Gateways.Add(existing);
                }
                else
                {
                    existing.BaseUrl = normalized;
                    if (string.IsNullOrWhiteSpace(existing.Name)) existing.Name = name;
                }
                cfg.ActiveGatewayId = existing.Id;
                return true;
            });
            return GetSafeConfig();
        }
    }

    private static VaultConfig CreateDefaultConfig()
    {
        var fresh = new VaultConfig
        {
            SchemaVersion = VaultConfig.CurrentSchemaVersion,
            DownloadDir = GetDefaultDownloadDir(),
            ParallelWorkers = 8,
            Theme = "ikb",
            Gateways = new List<GatewayProfile>
            {
                CreateDefaultPublicGateway(),
                new()
                {
                    Id = "public-dweb",
                    Name = "dweb.link (Public)",
                    BaseUrl = "https://dweb.link",
                    AuthMode = AuthMode.None,
                    CustomHeaderName = "",
                    EncryptedToken = ""
                },
                CreateDefaultPrivateGatewayTemplate()
            }
        };
        fresh.ActiveGatewayId = fresh.Gateways[0].Id;
        return fresh;
    }

    private static VaultConfig CloneConfig(VaultConfig src) => new()
    {
        SchemaVersion = src.SchemaVersion,
        ActiveGatewayId = src.ActiveGatewayId,
        DownloadDir = src.DownloadDir,
        ParallelWorkers = src.ParallelWorkers,
        MaxSpeedBytesPerSec = src.MaxSpeedBytesPerSec,
        Theme = src.Theme,
        Language = src.Language,
        Gateways = src.Gateways.Select(g => g.Clone()).ToList(),
        History = src.History.Select(h => h.Clone()).ToList()
    };

    private static void NormalizeConfigInPlace(VaultConfig cfg)
    {
        if (cfg.SchemaVersion <= 0)
            cfg.SchemaVersion = VaultConfig.CurrentSchemaVersion;
        cfg.Gateways ??= new List<GatewayProfile>();
        if (cfg.Gateways.Count == 0)
            cfg.Gateways.Add(CreateDefaultGateway());
        foreach (var gw in cfg.Gateways)
        {
            // 旧配置若含明文 HTTP 非 loopback 鉴权网关，清空其 EncryptedToken 置为不可用（保留 BaseUrl/AuthMode 以触发 Enqueue 二次安全拦截）。
            if (IsInsecureRemoteHttp(gw.BaseUrl, gw.AuthMode))
                gw.EncryptedToken = string.Empty;
        }
        if (string.IsNullOrWhiteSpace(cfg.ActiveGatewayId) ||
            cfg.Gateways.All(g => g.Id != cfg.ActiveGatewayId))
        {
            cfg.ActiveGatewayId = cfg.Gateways[0].Id;
        }
        if (string.IsNullOrWhiteSpace(cfg.DownloadDir))
            cfg.DownloadDir = GetDefaultDownloadDir();
        cfg.MaxSpeedBytesPerSec = Math.Clamp(cfg.MaxSpeedBytesPerSec, 0, MaxSpeedLimitBytesPerSec);
        cfg.History ??= new List<HistoryItem>();
        if (cfg.History.Count > MaxHistoryCount)
            cfg.History.RemoveRange(MaxHistoryCount, cfg.History.Count - MaxHistoryCount);
    }

    private static GatewayProfile CreateDefaultGateway() => CreateDefaultPublicGateway();

    private static GatewayProfile CreateDefaultPublicGateway() => new()
    {
        Id = "public-ipfs-io",
        Name = "ipfs.io (Public)",
        BaseUrl = "https://ipfs.io",
        AuthMode = AuthMode.None,
        CustomHeaderName = "",
        EncryptedToken = ""
    };

    private static GatewayProfile CreateDefaultPrivateGatewayTemplate() => new()
    {
        Id = "default-pinata",
        Name = "Pinata Dedicated",
        BaseUrl = "",
        AuthMode = AuthMode.PinataHeader,
        CustomHeaderName = "x-pinata-gateway-token",
        EncryptedToken = ""
    };

    private static void ReplaceFileWithRetry(string tempPath, string targetPath)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (File.Exists(targetPath))
                    File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                else
                    File.Move(tempPath, targetPath);
                return;
            }
            catch (IOException) when (attempt == 0)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt == 0)
            {
                Thread.Sleep(50);
            }
        }
    }

    private void PersistLocked(Func<VaultConfig, bool> applyMutation)
    {
        WithCrossProcessLock(() =>
        {
            var baseConfig = LoadFromDiskNoLock() ?? CloneConfig(_config);
            NormalizeConfigInPlace(baseConfig);

            if (!applyMutation(baseConfig))
            {
                _config = baseConfig;
                PruneScrubCache(_config);
                return;
            }

            NormalizeConfigInPlace(baseConfig);

            var dir = Path.GetDirectoryName(_vaultPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tempPath = $"{_vaultPath}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.Serialize(baseConfig, JsonOptions);
            try
            {
                File.WriteAllText(tempPath, json, Encoding.UTF8);
                ReplaceFileWithRetry(tempPath, _vaultPath);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }

            _config = baseConfig;
            PruneScrubCache(_config);
        });
    }
}
