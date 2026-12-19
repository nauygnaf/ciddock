using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace CidDock.Core;

/// <summary>
/// Resolves IPNS keys (e.g. k51...) to their underlying /ipfs/<CID> via IPFS Delegated Routing V1.
/// Security: Never sends any user gateway token to delegated-ipfs.dev.
/// </summary>
public sealed class IpnsResolver
{
    private const int MaxRedirects = 5;
    private const int MaxRecordBytes = 64 * 1024;
    private static readonly Regex ResolvedIpfsRegex = new(
        @"/ipfs/(Qm[1-9A-HJ-NP-Za-km-z]{44}|b[a-z2-7]{50,120}|z[1-9A-HJ-NP-Za-km-z]{46,120})",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (string Cid, DateTimeOffset ExpiresAt)> _cache = new();

    public IpnsResolver(HttpClient sharedClient)
    {
        _http = sharedClient;
    }

    public async Task<string> ResolveToCidAsync(string ipnsKey, CancellationToken ct = default)
    {
        var key = (ipnsKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("IPNS 名称为空");

        if (_cache.TryGetValue(key, out var hit) && hit.ExpiresAt > DateTimeOffset.UtcNow)
            return hit.Cid;

        var currentUri = new Uri($"https://delegated-ipfs.dev/routing/v1/ipns/{Uri.EscapeDataString(key)}");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        HttpResponseMessage? resp = null;
        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
                req.Headers.TryAddWithoutValidation("Accept", "application/vnd.ipfs.ipns-record");
                resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

                if (IsRedirect(resp.StatusCode))
                {
                    var location = resp.Headers.Location;
                    resp.Dispose();
                    resp = null;

                    if (location is null || hop == MaxRedirects)
                        throw new InvalidOperationException("IPNS 路由解析失败：重定向无效或次数过多");

                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    if (!DownloadEngine.IsSameOrigin(currentUri, nextUri))
                        throw new InvalidOperationException("IPNS 路由解析已拦截跨源重定向");

                    currentUri = nextUri;
                    continue;
                }

                break;
            }

            if (resp is null || !resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"IPNS 路由解析失败（HTTP {(int?)resp?.StatusCode ?? 0}），记录可能已过期或网络受限");

            var bytes = await ReadBoundedBytesAsync(resp.Content, MaxRecordBytes, timeoutCts.Token);
            var ascii = Encoding.ASCII.GetString(bytes);
            var match = ResolvedIpfsRegex.Match(ascii);
            if (!match.Success)
                throw new InvalidOperationException("已获取 IPNS 记录，但未能从中解析出有效的 /ipfs/ 目标 CID");

            var cid = match.Groups[1].Value;
            _cache[key] = (cid, DateTimeOffset.UtcNow.AddMinutes(5));
            return cid;
        }
        finally
        {
            resp?.Dispose();
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new System.IO.MemoryStream();
        var buf = new byte[4096];
        var total = 0;
        while (total < maxBytes)
        {
            var toRead = Math.Min(buf.Length, maxBytes - total);
            var n = await stream.ReadAsync(buf.AsMemory(0, toRead), ct);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
            total += n;
        }
        return ms.ToArray();
    }

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;
}
