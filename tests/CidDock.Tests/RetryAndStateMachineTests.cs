using System.Net;
using System.Net.Http.Headers;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class RetryAndStateMachineTests
{
    [Theory]
    [InlineData(DownloadTaskStatus.Queued, DownloadTaskStatus.Probing, true)]
    [InlineData(DownloadTaskStatus.Probing, DownloadTaskStatus.Downloading, true)]
    [InlineData(DownloadTaskStatus.Downloading, DownloadTaskStatus.Committing, true)]
    [InlineData(DownloadTaskStatus.Committing, DownloadTaskStatus.Completed, true)]
    [InlineData(DownloadTaskStatus.Failed, DownloadTaskStatus.Queued, true)]
    [InlineData(DownloadTaskStatus.Cancelled, DownloadTaskStatus.Queued, true)]
    [InlineData(DownloadTaskStatus.Downloading, DownloadTaskStatus.Paused, true)]
    [InlineData(DownloadTaskStatus.Paused, DownloadTaskStatus.Queued, true)]
    [InlineData(DownloadTaskStatus.Paused, DownloadTaskStatus.Completed, false)]
    [InlineData(DownloadTaskStatus.Completed, DownloadTaskStatus.Downloading, false)]
    [InlineData(DownloadTaskStatus.Completed, DownloadTaskStatus.Failed, false)]
    [InlineData(DownloadTaskStatus.Queued, DownloadTaskStatus.Completed, false)]
    [InlineData(DownloadTaskStatus.Probing, DownloadTaskStatus.Completed, false)]
    public void StateMachine_EnforcesValidTransitions(DownloadTaskStatus from, DownloadTaskStatus to, bool expected)
    {
        Assert.Equal(expected, DownloadStateMachine.IsValidTransition(from, to));
        if (!expected)
            Assert.Throws<InvalidOperationException>(() => DownloadStateMachine.EnsureValidTransition(from, to));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public void RetryPolicy_NeverRetriesAuthOrNotFound(HttpStatusCode code)
    {
        var d = RetryPolicy.ClassifyHttpStatus(code, null, attempt: 0, new Random(1));
        Assert.False(d.ShouldRetry);
    }

    [Fact]
    public void RetryPolicy_429RespectsRetryAfterDeltaAndDate()
    {
        var deltaHeader = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
        var d1 = RetryPolicy.ClassifyHttpStatus(HttpStatusCode.TooManyRequests, deltaHeader, 0, new Random(42));
        Assert.True(d1.ShouldRetry);
        Assert.Equal(ErrorCategory.RateLimited, d1.Category);
        Assert.InRange(d1.Delay.TotalSeconds, 7.0, 8.5);

        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var dateHeader = new RetryConditionHeaderValue(now.AddSeconds(12));
        var delay = RetryPolicy.ParseRetryAfter(dateHeader, 0, new Random(42), now);
        Assert.InRange(delay.TotalSeconds, 12.0, 14.5);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public void RetryPolicy_Retries5xxWithExponentialBackoff(HttpStatusCode code)
    {
        var rng = new Random(7);
        var d0 = RetryPolicy.ClassifyHttpStatus(code, null, 0, rng);
        var d3 = RetryPolicy.ClassifyHttpStatus(code, null, 3, rng);
        Assert.True(d0.ShouldRetry);
        Assert.True(d3.ShouldRetry);
        Assert.True(d3.Delay > d0.Delay);
    }

    [Fact]
    public void RetryPolicy_NeverRetriesCrossOriginSecurityBlock()
    {
        var ex = new DownloadEngine.CrossOriginRedirectException("blocked");
        var d = RetryPolicy.ClassifyException(ex, userCancelled: false, attempt: 0);
        Assert.False(d.ShouldRetry);
        Assert.Equal(ErrorCategory.NonRetryableSecurity, d.Category);
    }
}
