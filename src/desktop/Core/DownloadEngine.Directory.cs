using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CidDock.Core;

public sealed partial class DownloadEngine
{
    internal const int MaxDirectoryFiles = 2000;
    internal const int MaxDirectoryDepth = 16;
    private const int MaxDirectoryListingBytes = 8 * 1024 * 1024;

    /// <summary>目录中的单个文件：RelativePath 相对根目录（用于落盘），SubPath 为 /ipfs/{cid} 之后的完整子路径。</summary>
    public sealed record DirectoryFileEntry(string RelativePath, string SubPath, long Size);

    /// <summary>目录列举结果；Truncated 表示条目数量超过上限被截断。</summary>
    public sealed record DirectoryListing(
        string RootName,
        int FileCount,
        long TotalBytes,
        bool Truncated,
        IReadOnlyList<DirectoryFileEntry> Files);

    internal sealed record RawDirectoryEntry(string Name, bool IsDirectory, long Size);

    /// <summary>
    /// 探测 CID（或子路径）是否为 UnixFS 目录，是则递归列出全部文件。
    /// 返回 null 表示不是目录（按普通文件下载处理），或网关不支持/不可达时保持旧行为。
    /// </summary>
    public async Task<DirectoryListing?> TryGetDirectoryListingAsync(
        ParsedCidItem item,
        string? overrideName,
        CancellationToken ct = default)
    {
        var gw = _store.GetActiveGatewaySnapshot();
        if (gw is null || string.IsNullOrWhiteSpace(gw.BaseUrl))
            return null;

        var token = _store.DecryptToken(gw);
        if (gw.AuthMode != AuthMode.None && string.IsNullOrWhiteSpace(token))
            return null;

        var cid = item.Cid;
        if (item.IsIpns && CidParser.IsValidIpnsKey(cid))
        {
            try
            {
                cid = await GetIpnsResolver().ResolveToCidAsync(cid, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
        }

        var rootSubPath = item.SubPath ?? string.Empty;
        var rootPrefix = rootSubPath.Trim('/');
        var rootEntries = await ListDirectoryAsync(gw, token, cid, rootSubPath, ct);
        if (rootEntries is null)
            return null;

        var rootName = CidParser.SanitizeFileName(overrideName ?? item.SuggestedName);
        if (string.IsNullOrWhiteSpace(rootName))
            rootName = cid;

        var files = new List<DirectoryFileEntry>();
        var truncated = false;
        var queue = new Queue<(string SubPath, int Depth)>();
        queue.Enqueue((rootSubPath, 0));
        var first = true;

        while (queue.Count > 0 && !truncated)
        {
            var (dirSubPath, depth) = queue.Dequeue();
            var entries = first
                ? rootEntries
                : await ListDirectoryAsync(gw, token, cid, dirSubPath, ct);
            first = false;
            if (entries is null) continue;

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var childSubPath = dirSubPath.TrimEnd('/') + "/" + entry.Name;

                if (entry.IsDirectory)
                {
                    if (depth + 1 <= MaxDirectoryDepth)
                        queue.Enqueue((childSubPath, depth + 1));
                    else
                        truncated = true;
                    continue;
                }

                var fullRel = childSubPath.Trim('/');
                var relativePath = !string.IsNullOrEmpty(rootPrefix) &&
                                   fullRel.StartsWith(rootPrefix + "/", StringComparison.Ordinal)
                    ? fullRel[(rootPrefix.Length + 1)..]
                    : fullRel;
                files.Add(new DirectoryFileEntry(relativePath, childSubPath, entry.Size));
                if (files.Count >= MaxDirectoryFiles)
                {
                    truncated = true;
                    break;
                }
            }
        }

        if (files.Count == 0 && !truncated)
            return null;

        return new DirectoryListing(
            rootName,
            files.Count,
            files.Sum(f => f.Size),
            truncated,
            files);
    }

    /// <summary>把目录列举结果展开为多个独立下载任务，保留相对目录结构。</summary>
    public List<DownloadTaskSnapshot> EnqueueDirectory(
        ParsedCidItem root,
        DirectoryListing listing,
        string? overrideName = null)
    {
        var created = new List<DownloadTaskSnapshot>(Math.Min(listing.FileCount, MaxDirectoryFiles));
        var rootName = CidParser.SanitizeFileName(overrideName ?? listing.RootName);
        if (string.IsNullOrWhiteSpace(rootName)) rootName = root.Cid;

        foreach (var file in listing.Files)
        {
            var fileName = CidParser.SanitizeFileName(Path.GetFileName(file.RelativePath));
            if (string.IsNullOrWhiteSpace(fileName)) continue;

            var relativeDir = Path.GetDirectoryName(file.RelativePath) ?? string.Empty;
            if (!IsSafeRelativeDirectory(relativeDir)) continue;

            var sub = new ParsedCidItem(root.Cid, file.SubPath, fileName, root.IsIpns);
            var relativeRoot = string.IsNullOrEmpty(relativeDir)
                ? rootName
                : Path.Combine(rootName, relativeDir);

            created.Add(Enqueue(sub, fileName, relativeRoot));
        }

        return created;
    }

    /// <summary>拒绝 "." / ".." / 绝对路径等不安全目录片段，防止网关返回的名字导致路径穿越。</summary>
    internal static bool IsSafeRelativeDirectory(string? relativeDir)
    {
        if (string.IsNullOrWhiteSpace(relativeDir)) return true;
        if (Path.IsPathRooted(relativeDir)) return false;
        foreach (var seg in relativeDir.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg is "." or "..") return false;
            if (seg.Any(c => c < 0x20 || c == 0x7f)) return false;
        }
        return true;
    }

    private async Task<List<RawDirectoryEntry>?> ListDirectoryAsync(
        GatewaySnapshot gw,
        string token,
        string cid,
        string? subPath,
        CancellationToken ct)
    {
        var clean = BuildCleanUri(gw, cid, subPath);
        var raw = clean.AbsoluteUri;
        var uri = new Uri(raw + (raw.Contains('?') ? "&" : "?") + "format=json");

        using var resp = await SendWithSameOriginRedirectsAsync(
            u =>
            {
                var req = BuildRequest(HttpMethod.Get, u, gw, token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return req;
            },
            uri,
            ct,
            allowAnonymousCrossOrigin: gw.AuthMode == AuthMode.None);

        if (!resp.IsSuccessStatusCode)
            return null;

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
        var isJson = mediaType.Contains("json", StringComparison.OrdinalIgnoreCase);
        var isHtml = mediaType.Contains("html", StringComparison.OrdinalIgnoreCase);
        if (!isJson && !isHtml)
            return null;

        var body = await ReadListingBodyAsync(resp, ct);
        if (body is null)
            return null;

        var trimmed = body.TrimStart();
        if (isJson || trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            var fromJson = ParseDirectoryJson(body);
            if (fromJson is not null)
                return fromJson;
        }

        return isHtml ? ParseDirectoryHtml(body, cid, subPath) : null;
    }

    private static async Task<string?> ReadListingBodyAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (buffer.Length < MaxDirectoryListingBytes)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read <= 0) break;
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// 解析 Kubo / boxo 网关的 <c>?format=json</c> 目录列表：
    /// <c>{"Entries":[{"Name":"a.txt","Type":0,"Size":123,"Hash":"..."}]}</c>，Type 0=文件 1=目录。
    /// </summary>
    internal static List<RawDirectoryEntry>? ParseDirectoryJson(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Entries", out var entriesEl) ||
                entriesEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var list = new List<RawDirectoryEntry>();
            foreach (var e in entriesEl.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var name = e.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var type = e.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.Number
                    ? t.GetInt32()
                    : 0;
                var size = e.TryGetProperty("Size", out var s) && s.ValueKind == JsonValueKind.Number
                    ? s.GetInt64()
                    : 0;

                list.Add(new RawDirectoryEntry(name, type == 1, size));
            }
            return list;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly Regex HtmlAnchorRegex = new(
        @"<a\s[^>]*href=""([^""]*)""[^>]*>(.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    /// <summary>
    /// 解析网关返回的 HTML 目录页（Kubo 默认 /ipfs/&lt;cid&gt;/ 的 HTML 列表）。
    /// 只取当前层的 /ipfs/&lt;cid&gt;/ 链接，按结尾斜杠区分目录。
    /// </summary>
    internal static List<RawDirectoryEntry>? ParseDirectoryHtml(string body, string cid, string? subPath)
    {
        if (string.IsNullOrWhiteSpace(body) || string.IsNullOrWhiteSpace(cid)) return null;

        var normalizedSub = (subPath ?? string.Empty).Trim('/');
        var prefix = string.IsNullOrEmpty(normalizedSub)
            ? "/ipfs/" + cid
            : "/ipfs/" + cid + "/" + normalizedSub;
        var prefixWithSlash = prefix + "/";
        var list = new List<RawDirectoryEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match m in HtmlAnchorRegex.Matches(body))
        {
            var rawHref = m.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(rawHref) || rawHref.StartsWith('#')) continue;

            // Strip query string and fragment before inspecting path segments.
            var qIdx = rawHref.IndexOfAny(new[] { '?', '#' });
            if (qIdx >= 0) rawHref = rawHref[..qIdx];
            if (string.IsNullOrEmpty(rawHref)) continue;

            var href = CidParser.DecodeUriRepeated(rawHref);
            if (string.IsNullOrEmpty(href)) continue;

            if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var idx = href.IndexOf(prefixWithSlash, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                href = href[idx..];
            }
            else if (!href.StartsWith('/'))
            {
                if (href is "." or ".." or "./" or "../") continue;
                href = prefixWithSlash + href.TrimStart('/');
            }

            if (!href.StartsWith(prefixWithSlash, StringComparison.OrdinalIgnoreCase)) continue;

            var rest = href[prefixWithSlash.Length..];
            if (string.IsNullOrEmpty(rest)) continue;

            var isDirectory = rest.EndsWith('/');
            var name = CidParser.DecodeUriRepeated(rest.Trim('/'));
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('/')) continue;
            if (!seen.Add(name)) continue;

            list.Add(new RawDirectoryEntry(name, isDirectory, 0));
        }

        return list.Count > 0 ? list : null;
    }
}
