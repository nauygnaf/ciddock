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
    private const string CanonicalProbeCid = "bafkreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku";

    /// <summary>
    /// Concurrently benchmarks built-in and user-configured public (AuthMode.None) gateways
    /// using an anonymous HEAD probe against the canonical empty raw block CID.
    /// Optionally activates the fastest reachable gateway so users without a private gateway
    /// get an out-of-the-box optimal experience.
    /// </summary>
    public async Task<PublicGatewayBenchmarkResult> BenchmarkPublicGatewaysAsync(
        bool autoSelectFastest = true,
        CancellationToken ct = default)
    {
        var candidates = new List<(string Id, string Name, string BaseUrl)>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var gw in _store.GetSafeConfig().Gateways)
        {
            if (string.Equals(gw.AuthMode, nameof(AuthMode.None), StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(gw.BaseUrl))
            {
                var norm = SecretStore.NormalizeGatewayUrl(gw.BaseUrl);
                if (seenUrls.Add(norm))
                    candidates.Add((gw.Id, gw.Name, norm));
            }
        }

        foreach (var builtIn in SecretStore.BuiltInPublicGateways)
        {
            var norm = SecretStore.NormalizeGatewayUrl(builtIn.BaseUrl);
            if (seenUrls.Add(norm))
                candidates.Add((builtIn.Id, builtIn.Name, norm));
        }

        var probeTasks = candidates.Select(async c =>
        {
            var snap = new GatewaySnapshot(c.Id, c.Name, c.BaseUrl, AuthMode.None, "", "");
            var sw = Stopwatch.StartNew();
            try
            {
                var probeUri = BuildCleanUri(snap, CanonicalProbeCid, null);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

                using var resp = await SendWithSameOriginRedirectsAsync(
                    uri => BuildRequest(HttpMethod.Head, uri, snap, null),
                    probeUri,
                    timeoutCts.Token,
                    allowAnonymousCrossOrigin: true);
                sw.Stop();
                var code = (int)resp.StatusCode;
                var ok = code is >= 200 and < 400;
                return new PublicGatewayProbeResult(c.Id, c.Name, c.BaseUrl, ok, code, sw.ElapsedMilliseconds);
            }
            catch
            {
                sw.Stop();
                return new PublicGatewayProbeResult(c.Id, c.Name, c.BaseUrl, false, 0, sw.ElapsedMilliseconds);
            }
        }).ToArray();

        var results = (await Task.WhenAll(probeTasks))
            .OrderByDescending(r => r.Ok)
            .ThenBy(r => r.LatencyMs)
            .ToList();

        var fastest = results.FirstOrDefault(r => r.Ok);
        SafeConfigDto? updatedCfg = null;
        if (autoSelectFastest && fastest is not null)
        {
            updatedCfg = _store.EnsurePublicGatewayAndActivate(fastest.Id, fastest.Name, fastest.BaseUrl);
            _logger?.Info("Benchmark", $"公共网关测速完成，已自动选用最快网关 {fastest.Name} ({fastest.LatencyMs} ms)");
        }

        return new PublicGatewayBenchmarkResult(
            results,
            fastest?.Id,
            fastest?.Name,
            fastest?.LatencyMs ?? 0,
            updatedCfg);
    }

    public async Task<GatewayTestResult> TestGatewayAsync(TestGatewayRequest? reqInput, CancellationToken ct = default)
    {
        GatewayProfile? saved = !string.IsNullOrWhiteSpace(reqInput?.Id)
            ? _store.GetGatewayById(reqInput.Id)
            : (string.IsNullOrWhiteSpace(reqInput?.BaseUrl) ? _store.GetActiveGateway() : null);

        var baseUrl = !string.IsNullOrWhiteSpace(reqInput?.BaseUrl)
            ? SecretStore.NormalizeGatewayUrl(reqInput.BaseUrl)
            : (saved?.BaseUrl ?? string.Empty);

        if (string.IsNullOrWhiteSpace(baseUrl))
            return new GatewayTestResult(false, 0, "请先填写专属网关域名", 0);

        AuthMode mode;
        if (!string.IsNullOrWhiteSpace(reqInput?.AuthMode) &&
            Enum.TryParse<AuthMode>(reqInput.AuthMode, ignoreCase: true, out var parsedMode))
        {
            mode = parsedMode;
        }
        else
        {
            mode = saved?.AuthMode ?? AuthMode.PinataHeader;
        }

        var customHeader = !string.IsNullOrWhiteSpace(reqInput?.CustomHeaderName)
            ? reqInput.CustomHeaderName.Trim()
            : (saved?.CustomHeaderName ?? "x-pinata-gateway-token");

        var token = !string.IsNullOrWhiteSpace(reqInput?.Token)
            ? reqInput.Token.Trim()
            : _store.DecryptToken(saved);

        if (mode != AuthMode.None && string.IsNullOrWhiteSpace(token))
            return new GatewayTestResult(false, 0, "当前认证模式需要填写 Gateway Token", 0);

        var probeSnapshot = new GatewaySnapshot(
            saved?.Id ?? "",
            saved?.Name ?? "",
            baseUrl,
            mode,
            customHeader,
            "");

        var sw = Stopwatch.StartNew();
        try
        {
            var probeUri = BuildCleanUri(probeSnapshot, "bafkreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku", null);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

            using var resp = await SendWithSameOriginRedirectsAsync(
                uri => BuildRequest(HttpMethod.Head, uri, probeSnapshot, token),
                probeUri,
                timeoutCts.Token,
                allowAnonymousCrossOrigin: mode == AuthMode.None);
            sw.Stop();
            var code = (int)resp.StatusCode;

            if (code is >= 200 and < 400)
                return new GatewayTestResult(true, code, $"连接成功，认证已通过（{sw.ElapsedMilliseconds} ms）", sw.ElapsedMilliseconds);
            if (code is 401 or 403)
                return new GatewayTestResult(false, code, $"网关可达，但密钥被拒绝（HTTP {code}），请核对 Token 与鉴权模式", sw.ElapsedMilliseconds);
            if (code == 404)
                return await ExplainGatewayProbe404Async(probeSnapshot, probeUri, mode, token, timeoutCts, sw);

            return new GatewayTestResult(false, code, $"网关返回异常状态 HTTP {code}", sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new GatewayTestResult(false, 0, "连接超时（15 秒），请检查网关地址与网络", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var msg = _store.Scrub(ex.Message, token);
            return new GatewayTestResult(false, 0, "网络错误：" + msg, sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// HTTP 404 不能证明鉴权生效：部分网关对未授权请求或探测路径同样返回 404。
    /// 认证模式下追加一次不带凭据的 HEAD 探针，只有匿名请求被 401/403 拒绝时才确认 Header 鉴权已生效。
    /// </summary>
    private async Task<GatewayTestResult> ExplainGatewayProbe404Async(
        GatewaySnapshot probeSnapshot,
        Uri probeUri,
        AuthMode mode,
        string? token,
        CancellationTokenSource timeoutCts,
        Stopwatch sw)
    {
        if (mode == AuthMode.None)
            return new GatewayTestResult(true, 404, $"网关连通且允许匿名访问（HTTP 404 探针，{sw.ElapsedMilliseconds} ms）", sw.ElapsedMilliseconds);

        try
        {
            using var anonResp = await SendWithSameOriginRedirectsAsync(
                uri => BuildRequest(HttpMethod.Head, uri, probeSnapshot, null),
                probeUri,
                timeoutCts.Token);
            var anonCode = (int)anonResp.StatusCode;
            if (anonCode is 401 or 403)
                return new GatewayTestResult(true, 404, $"网关连通，鉴权已生效（匿名请求被拒绝 HTTP {anonCode}；{sw.ElapsedMilliseconds} ms）", sw.ElapsedMilliseconds);
            if (anonCode is >= 200 and < 400)
                return new GatewayTestResult(false, anonCode, $"网关未启用鉴权：未携带 Token 的请求也返回 HTTP {anonCode}，无法确认密钥已生效", sw.ElapsedMilliseconds);
            return new GatewayTestResult(false, anonCode, $"网关可达，但未携带 Token 的探针返回 HTTP {anonCode}，无法确认密钥是否生效", sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return new GatewayTestResult(false, 0, "连接超时（15 秒），请检查网关地址与网络", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new GatewayTestResult(false, 0, "网络错误：" + _store.Scrub(ex.Message, token), sw.ElapsedMilliseconds);
        }
    }
    private sealed record ProbeResult(
        long ContentLength,
        bool AcceptsRanges,
        string? FileName,
        string? ContentType,
        string? ETag,
        string? LastModified);

    private async Task<ProbeResult> ProbeWithRetryAsync(
        GatewaySnapshot gw,
        string token,
        string cid,
        string? subPath,
        CancellationToken ct)
    {
        var targetUri = BuildCleanUri(gw, cid, subPath);

        for (var attempt = 0; attempt <= 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var resp = await SendWithSameOriginRedirectsAsync(
                    uri => BuildRequest(HttpMethod.Head, uri, gw, token),
                    targetUri,
                    ct,
                    allowAnonymousCrossOrigin: gw.AuthMode == AuthMode.None);

                if (!resp.IsSuccessStatusCode)
                {
                    var decision = RetryPolicy.ClassifyHttpStatus(resp.StatusCode, resp.Headers.RetryAfter, attempt);
                    if (!decision.ShouldRetry)
                    {
                        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
                        // Some gateways reject HEAD with 405; proceed gracefully to GET.
                        return new ProbeResult(0, false, null, null, null, null);
                    }

                    if (attempt < 2)
                    {
                        await DelayScaledAsync(decision.Delay, ct);
                        continue;
                    }
                    if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                        throw new HttpRequestException("HTTP 429", null, resp.StatusCode);
                    return new ProbeResult(0, false, null, null, null, null);
                }

                var len = resp.Content.Headers.ContentLength ?? 0;
                var acceptsRanges = resp.Headers.AcceptRanges.Any(r => r.Equals("bytes", StringComparison.OrdinalIgnoreCase));
                var dispName = ExtractDispositionFilename(resp.Content.Headers.ContentDisposition);
                var contentType = resp.Content.Headers.ContentType?.MediaType;
                var etag = resp.Headers.ETag?.ToString();
                var lastMod = resp.Content.Headers.LastModified?.ToString("R");
                return new ProbeResult(len, acceptsRanges, dispName, contentType, etag, lastMod);
            }
            catch (CrossOriginRedirectException)
            {
                throw;
            }
            catch (HttpRequestException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < 2)
            {
                var decision = RetryPolicy.ClassifyException(ex, ct.IsCancellationRequested, attempt);
                if (!decision.ShouldRetry)
                    return new ProbeResult(0, false, null, null, null, null);
                await DelayScaledAsync(decision.Delay, ct);
            }
            catch
            {
                return new ProbeResult(0, false, null, null, null, null);
            }
        }

        return new ProbeResult(0, false, null, null, null, null);
    }
    internal static bool IsSameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;
    internal static Uri BuildCleanUri(GatewaySnapshot gw, string cid, string? subPath)
    {
        var baseUrl = SecretStore.NormalizeGatewayUrl(gw.BaseUrl);
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException("专属网关地址为空");
        SecretStore.EnsureSecureGatewayTransport(baseUrl, gw.AuthMode);
        var pathSuffix = CidParser.NormalizeAndEncodeSubPath(subPath);
        var cleanUrl = $"{baseUrl}/ipfs/{Uri.EscapeDataString(cid)}{pathSuffix}";
        if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException("专属网关地址格式无效");
        }
        return uri;
    }

    internal static bool IsSafeAnonymousRedirect(Uri from, Uri to)
    {
        if (IsSameOrigin(from, to)) return true;
        // Never allow HTTPS -> HTTP downgrade even for anonymous public gateways.
        if (string.Equals(from.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(to.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return to.Scheme == Uri.UriSchemeHttps || to.Scheme == Uri.UriSchemeHttp;
    }

    private async Task<HttpResponseMessage> SendWithSameOriginRedirectsAsync(
        Func<Uri, HttpRequestMessage> requestFactory,
        Uri initialUri,
        CancellationToken ct,
        bool allowAnonymousCrossOrigin = false)
    {
        var currentUri = initialUri;
        var client = GetHttpClient();

        for (var hop = 0; hop <= MaxSameOriginRedirects; hop++)
        {
            using var req = requestFactory(currentUri);
            var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!IsRedirectStatus(resp.StatusCode))
                return resp;

            var location = resp.Headers.Location;
            resp.Dispose();

            if (location is null)
                throw new InvalidOperationException("网关返回重定向但缺少 Location 响应头");
            if (hop == MaxSameOriginRedirects)
                throw new InvalidOperationException($"同源重定向次数超过上限（{MaxSameOriginRedirects} 次）");

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            var allowed = allowAnonymousCrossOrigin
                ? IsSafeAnonymousRedirect(currentUri, nextUri)
                : IsSameOrigin(currentUri, nextUri);
            if (!allowed)
            {
                _logger?.Warn("Security", $"拦截跨源重定向：{currentUri.GetLeftPart(UriPartial.Authority)} -> {nextUri.GetLeftPart(UriPartial.Authority)}");
                throw new CrossOriginRedirectException(
                    "安全拦截：网关尝试将请求重定向至不同源地址，已拒绝跟随以防密钥泄露");
            }

            currentUri = nextUri;
        }

        throw new InvalidOperationException("重定向处理异常终止");
    }

    private static bool IsRedirectStatus(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static HttpRequestMessage BuildRequest(
        HttpMethod method,
        Uri cleanUri,
        GatewaySnapshot gw,
        string? token)
    {
        var finalUri = cleanUri;
        if (gw.AuthMode == AuthMode.PinataQueryLegacy && !string.IsNullOrWhiteSpace(token))
        {
            var raw = cleanUri.AbsoluteUri;
            var withQuery = raw + (raw.Contains('?') ? "&" : "?") + "pinataGatewayToken=" + Uri.EscapeDataString(token);
            finalUri = new Uri(withQuery);
        }

        var req = new HttpRequestMessage(method, finalUri);
        if (!string.IsNullOrWhiteSpace(token))
        {
            switch (gw.AuthMode)
            {
                case AuthMode.PinataHeader:
                    req.Headers.TryAddWithoutValidation("x-pinata-gateway-token", token);
                    break;
                case AuthMode.BearerHeader:
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    break;
                case AuthMode.CustomHeader:
                    var headerName = string.IsNullOrWhiteSpace(gw.CustomHeaderName)
                        ? "x-pinata-gateway-token"
                        : gw.CustomHeaderName;
                    req.Headers.TryAddWithoutValidation(headerName, token);
                    break;
            }
        }
        return req;
    }

    private static void EnsureSuccess(HttpResponseMessage resp)
    {
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
    }

    private string FriendlyHttpError(HttpRequestException ex, string? extraToken = null)
    {
        return ex.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "密钥无效或已过期（HTTP 401）",
            HttpStatusCode.Forbidden => "访问被拒绝（HTTP 403）：请检查密钥权限或鉴权方式",
            HttpStatusCode.NotFound => "未找到该 CID（HTTP 404）：请确认内容已上传并同步",
            HttpStatusCode.TooManyRequests => "请求过于频繁（HTTP 429），已多次退避仍被限流，请稍后重试",
            _ => "请求失败：" + _store.Scrub(ex.Message, extraToken)
        };
    }

    private static string? ExtractDispositionFilename(ContentDispositionHeaderValue? disp)
    {
        if (disp is null) return null;
        var raw = disp.FileNameStar ?? disp.FileName;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim().Trim('"');
        try
        {
            trimmed = Uri.UnescapeDataString(trimmed);
        }
        catch { }
        return CidParser.SanitizeFileName(trimmed);
    }
}
