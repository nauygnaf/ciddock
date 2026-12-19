using System.Text.Json;
using System.Text.Json.Serialization;

namespace CidDock.Core;

public enum AuthMode
{
    PinataHeader,
    BearerHeader,
    CustomHeader,
    None,
    PinataQueryLegacy
}

[JsonConverter(typeof(DownloadTaskStatusJsonConverter))]
public enum DownloadTaskStatus
{
    Queued,
    Probing,
    Downloading,
    Committing,
    Completed,
    Failed,
    Cancelled,
    // 用户主动暂停：保留 .part 与元数据，可随时继续（不视为失败）。
    Paused
}

public sealed class DownloadTaskStatusJsonConverter : JsonConverter<DownloadTaskStatus>
{
    public override DownloadTaskStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        if (Enum.TryParse<DownloadTaskStatus>(raw, ignoreCase: true, out var status))
            return status;
        throw new JsonException($"Invalid DownloadTaskStatus: {raw}");
    }

    public override void Write(Utf8JsonWriter writer, DownloadTaskStatus value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString().ToLowerInvariant());
    }
}

public static class DownloadStateMachine
{
    public static bool IsTerminal(DownloadTaskStatus status) =>
        status is DownloadTaskStatus.Completed or DownloadTaskStatus.Cancelled;

    public static bool IsValidTransition(DownloadTaskStatus from, DownloadTaskStatus to)
    {
        if (from == to) return true;
        return from switch
        {
            DownloadTaskStatus.Queued => to is DownloadTaskStatus.Probing or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled or DownloadTaskStatus.Paused,
            DownloadTaskStatus.Probing => to is DownloadTaskStatus.Downloading or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled or DownloadTaskStatus.Paused,
            DownloadTaskStatus.Downloading => to is DownloadTaskStatus.Committing or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled or DownloadTaskStatus.Paused,
            DownloadTaskStatus.Committing => to is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled or DownloadTaskStatus.Paused,
            // Failed / Cancelled / Paused tasks with preserved .part metadata may re-enter Queued on explicit user resume.
            DownloadTaskStatus.Failed => to is DownloadTaskStatus.Queued,
            DownloadTaskStatus.Cancelled => to is DownloadTaskStatus.Queued,
            DownloadTaskStatus.Paused => to is DownloadTaskStatus.Queued,
            DownloadTaskStatus.Completed => false,
            _ => false
        };
    }

    public static void EnsureValidTransition(DownloadTaskStatus from, DownloadTaskStatus to)
    {
        if (!IsValidTransition(from, to))
            throw new InvalidOperationException($"非法的下载任务状态迁移：{from} -> {to}");
    }
}

public sealed class GatewayProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Pinata 专属网关";
    public string BaseUrl { get; set; } = "";
    public AuthMode AuthMode { get; set; } = AuthMode.PinataHeader;
    public string CustomHeaderName { get; set; } = "x-pinata-gateway-token";

    // Encrypted with Windows DPAPI (CurrentUser), never stored in plaintext.
    public string EncryptedToken { get; set; } = "";

    public GatewayProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        BaseUrl = BaseUrl,
        AuthMode = AuthMode,
        CustomHeaderName = CustomHeaderName,
        EncryptedToken = EncryptedToken
    };
}

/// <summary>
/// Immutable gateway configuration snapshot captured at enqueue time so editing or switching
/// gateways mid-download never mutates or leaks into in-flight requests.
/// </summary>
public sealed record GatewaySnapshot(
    string Id,
    string Name,
    string BaseUrl,
    AuthMode AuthMode,
    string CustomHeaderName,
    string EncryptedToken)
{
    public static GatewaySnapshot? FromProfile(GatewayProfile? profile) =>
        profile is null
            ? null
            : new GatewaySnapshot(
                profile.Id,
                profile.Name,
                profile.BaseUrl,
                profile.AuthMode,
                profile.CustomHeaderName,
                profile.EncryptedToken);
}

public sealed class HistoryItem
{
    public string Id { get; set; } = "";
    public string Cid { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Extension { get; set; } = "";
    public bool Verified { get; set; }
    public DateTimeOffset CompletedAt { get; set; } = DateTimeOffset.Now;

    public HistoryItem Clone() => new()
    {
        Id = Id,
        Cid = Cid,
        FileName = FileName,
        FilePath = FilePath,
        SizeBytes = SizeBytes,
        Extension = Extension,
        Verified = Verified,
        CompletedAt = CompletedAt
    };
}

public sealed class VaultConfig
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string ActiveGatewayId { get; set; } = "";
    public string DownloadDir { get; set; } = "";
    public int ParallelWorkers { get; set; } = 8;
    // 全局下载限速（字节/秒），0 = 不限速；旧配置缺省即 0，向后兼容。
    public long MaxSpeedBytesPerSec { get; set; }
    public string Theme { get; set; } = "ikb";
    // UI language: "" = follow system/browser, "zh" = Simplified Chinese, "en" = English.
    public string Language { get; set; } = "";
    public List<GatewayProfile> Gateways { get; set; } = new();
    public List<HistoryItem> History { get; set; } = new();
}

public sealed class SafeGatewayDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string AuthMode { get; set; } = "PinataHeader";
    public string CustomHeaderName { get; set; } = "x-pinata-gateway-token";
    public bool HasToken { get; set; }
    public string TokenStatusText { get; set; } = "未配置密钥";
}

public sealed class SafeConfigDto
{
    public string ActiveGatewayId { get; set; } = "";
    public string DownloadDir { get; set; } = "";
    public int ParallelWorkers { get; set; } = 8;
    // 0 = 不限速；前端滑块以 MB/s 展示。
    public long MaxSpeedBytesPerSec { get; set; }
    public string Theme { get; set; } = "ikb";
    public string Language { get; set; } = "";
    public string VaultStorageMode { get; set; } = "Windows DPAPI (当前用户加密)";
    public List<SafeGatewayDto> Gateways { get; set; } = new();
    public List<HistoryItem> History { get; set; } = new();
}

public sealed class SaveGatewayRequest
{
    public string? Id { get; set; }
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string AuthMode { get; set; } = "PinataHeader";
    public string CustomHeaderName { get; set; } = "x-pinata-gateway-token";
    // Optional: null/empty means keep existing encrypted token unless ClearToken is true.
    public string? Token { get; set; }
    public bool ClearToken { get; set; }
}

public sealed class TestGatewayRequest
{
    public string? Id { get; set; }
    public string? BaseUrl { get; set; }
    public string? AuthMode { get; set; }
    public string? CustomHeaderName { get; set; }
    public string? Token { get; set; }
}

public sealed class DownloadTaskSnapshot
{
    public string Id { get; set; } = "";
    public string Cid { get; set; } = "";
    // 原始来源（/ipfs/<cid>/sub/path 或 /ipns/<key>/...），用于「重试」时完整还原子路径
    public string Source { get; set; } = "";
    public string FileName { get; set; } = "";
    // 目录下载时相对下载根目录的路径（含根目录名），如 "myfolder/sub/a.bin"；单文件任务为 null
    public string? RelativePath { get; set; }
    public DownloadTaskStatus Status { get; set; } = DownloadTaskStatus.Queued;
    public bool CanResume { get; set; }
    public long ReceivedBytes { get; set; }
    public long TotalBytes { get; set; }
    public double ProgressPercent { get; set; }
    public double SpeedBytesPerSec { get; set; }
    public double EtaSeconds { get; set; }
    public int ActiveWorkers { get; set; }
    public string? FilePath { get; set; }
    public string? ErrorMessage { get; set; }
    public string? ErrorCode { get; set; }
    public bool Verified { get; set; }
    public string Extension { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class SegmentProgress
{
    private long _current;
    public long Start { get; set; }
    public long Current
    {
        get => Volatile.Read(ref _current);
        set => Volatile.Write(ref _current, value);
    }
    public long End { get; set; }
}

public sealed class PartMetadata
{
    public int SchemaVersion { get; set; } = 1;
    public string TaskId { get; set; } = "";
    public string Cid { get; set; } = "";
    public string Source { get; set; } = "";
    public bool IsIpns { get; set; }
    public string? SubPath { get; set; }
    public string FileName { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public long TotalBytes { get; set; }
    public long ReceivedBytes { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ContentType { get; set; }
    public string GatewayId { get; set; } = "";
    public bool IsMultiSegment { get; set; }
    public List<SegmentProgress> Segments { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
