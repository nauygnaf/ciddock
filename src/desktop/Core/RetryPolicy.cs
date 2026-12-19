using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace CidDock.Core;

public enum ErrorCategory
{
    NonRetryableAuth,
    NonRetryableNotFound,
    NonRetryableSecurity,
    NonRetryableClient,
    RateLimited,
    TransientNetwork,
    Timeout,
    ServerError
}

public sealed record RetryDecision(
    bool ShouldRetry,
    ErrorCategory Category,
    TimeSpan Delay,
    string Reason);

/// <summary>
/// Classifies HTTP/network errors and computes exponential backoff + jitter delays.
/// - 401/403/404 and security blocks (cross-origin redirects, path traversal): never retry.
/// - 429: respects Retry-After (delta seconds or HTTP date) with jitter and bounded cap.
/// - 5xx / timeout / connection reset / premature EOF: exponential backoff with jitter.
/// </summary>
public static class RetryPolicy
{
    private static readonly TimeSpan MinDelay = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan MaxBackoffDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryAfterDelay = TimeSpan.FromSeconds(60);

    public static RetryDecision ClassifyHttpStatus(
        HttpStatusCode statusCode,
        RetryConditionHeaderValue? retryAfter,
        int attempt,
        Random? rng = null)
    {
        var code = (int)statusCode;
        var random = rng ?? Random.Shared;

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new RetryDecision(false, ErrorCategory.NonRetryableAuth, TimeSpan.Zero, $"HTTP {code} 鉴权失败");
        }

        if (statusCode == HttpStatusCode.NotFound)
        {
            return new RetryDecision(false, ErrorCategory.NonRetryableNotFound, TimeSpan.Zero, "HTTP 404 内容不存在");
        }

        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            var delay = ParseRetryAfter(retryAfter, attempt, random);
            return new RetryDecision(true, ErrorCategory.RateLimited, delay, $"HTTP 429 网关限流，等待 {delay.TotalSeconds:F1}s");
        }

        if (code is >= 400 and < 500)
        {
            // 408 Request Timeout is transient; other 4xx are permanent client errors.
            if (statusCode == HttpStatusCode.RequestTimeout)
            {
                var delay = ComputeBackoffWithJitter(attempt, random);
                return new RetryDecision(true, ErrorCategory.Timeout, delay, "HTTP 408 请求超时");
            }
            return new RetryDecision(false, ErrorCategory.NonRetryableClient, TimeSpan.Zero, $"HTTP {code} 客户端请求错误");
        }

        if (code >= 500)
        {
            var delay = ComputeBackoffWithJitter(attempt, random);
            return new RetryDecision(true, ErrorCategory.ServerError, delay, $"HTTP {code} 网关服务端错误");
        }

        return new RetryDecision(false, ErrorCategory.NonRetryableClient, TimeSpan.Zero, $"HTTP {code}");
    }

    public static RetryDecision ClassifyException(
        Exception ex,
        bool userCancelled,
        int attempt,
        Random? rng = null)
    {
        var random = rng ?? Random.Shared;

        if (userCancelled)
        {
            return new RetryDecision(false, ErrorCategory.NonRetryableClient, TimeSpan.Zero, "用户取消");
        }

        if (ex is DownloadEngine.CrossOriginRedirectException)
        {
            return new RetryDecision(false, ErrorCategory.NonRetryableSecurity, TimeSpan.Zero, "跨源重定向已拦截");
        }

        if (ex is HttpRequestException httpEx)
        {
            if (httpEx.StatusCode.HasValue)
            {
                return ClassifyHttpStatus(httpEx.StatusCode.Value, null, attempt, random);
            }
            var delay = ComputeBackoffWithJitter(attempt, random);
            return new RetryDecision(true, ErrorCategory.TransientNetwork, delay, "网络连接异常");
        }

        if (ex is TimeoutException or OperationCanceledException)
        {
            var delay = ComputeBackoffWithJitter(attempt, random);
            return new RetryDecision(true, ErrorCategory.Timeout, delay, "网络读写超时");
        }

        if (ex is IOException or SocketException)
        {
            var delay = ComputeBackoffWithJitter(attempt, random);
            return new RetryDecision(true, ErrorCategory.TransientNetwork, delay, "连接重置或流提前中断");
        }

        return new RetryDecision(false, ErrorCategory.NonRetryableClient, TimeSpan.Zero, ex.Message);
    }

    public static TimeSpan ParseRetryAfter(
        RetryConditionHeaderValue? retryAfter,
        int attempt,
        Random? rng = null,
        DateTimeOffset? nowOverride = null)
    {
        var random = rng ?? Random.Shared;
        var now = nowOverride ?? DateTimeOffset.UtcNow;
        TimeSpan? baseDelay = null;

        if (retryAfter is not null)
        {
            if (retryAfter.Delta.HasValue && retryAfter.Delta.Value > TimeSpan.Zero)
            {
                baseDelay = retryAfter.Delta.Value;
            }
            else if (retryAfter.Date.HasValue)
            {
                var diff = retryAfter.Date.Value - now;
                if (diff > TimeSpan.Zero)
                    baseDelay = diff;
            }
        }

        if (baseDelay is null)
        {
            // Default rate-limit backoff starts higher than generic 5xx backoff.
            var fallbackMs = Math.Min(MaxRetryAfterDelay.TotalMilliseconds, 1500.0 * Math.Pow(2, Math.Clamp(attempt, 0, 6)));
            baseDelay = TimeSpan.FromMilliseconds(fallbackMs);
        }

        var clampedMs = Math.Clamp(baseDelay.Value.TotalMilliseconds, MinDelay.TotalMilliseconds, MaxRetryAfterDelay.TotalMilliseconds);
        // Add 0~20% positive jitter to avoid synchronized thundering herd retries.
        var jitterMs = clampedMs * (0.20 * random.NextDouble());
        var totalMs = Math.Min(MaxRetryAfterDelay.TotalMilliseconds, clampedMs + jitterMs);
        return TimeSpan.FromMilliseconds(totalMs);
    }

    public static TimeSpan ComputeBackoffWithJitter(int attempt, Random? rng = null)
    {
        var random = rng ?? Random.Shared;
        var exp = Math.Clamp(attempt, 0, 6);
        var capMs = Math.Min(MaxBackoffDelay.TotalMilliseconds, 500.0 * Math.Pow(2, exp));
        // Equal jitter: [cap/2, cap]
        var jitteredMs = (capMs * 0.5) + (capMs * 0.5 * random.NextDouble());
        return TimeSpan.FromMilliseconds(Math.Max(MinDelay.TotalMilliseconds, jitteredMs));
    }
}
