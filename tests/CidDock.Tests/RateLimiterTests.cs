using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class RateLimiterTests
{
    [Fact]
    public async Task UnlimitedFastPath_DoesNotWait()
    {
        var limiter = new RateLimiter(() => 0L);
        var sw = Stopwatch.StartNew();
        await limiter.AcquireAsync(4 * 1024 * 1024).WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(300),
            $"不限速时应立即通过，实际耗时 {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task ThrottlesToConfiguredRate()
    {
        long rate = 1024 * 1024; // 1 MB/s
        var limiter = new RateLimiter(() => rate);

        var sw = Stopwatch.StartNew();
        await limiter.AcquireAsync(512 * 1024).WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        // 令牌桶从 0 开始，512KB / 1MB/s ≈ 0.5s；下限放宽到 400ms 避免抖动误判。
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(400),
            $"限速 1MB/s 下 512KB 不应快于 400ms，实际 {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.Elapsed <= TimeSpan.FromSeconds(3),
            $"限速 1MB/s 下 512KB 耗时过长：{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task SharedBudget_ConcurrentCallersDoNotExceedGlobalRate()
    {
        long rate = 1024 * 1024; // 1 MB/s
        var limiter = new RateLimiter(() => rate);

        var sw = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => limiter.AcquireAsync(256 * 1024)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        // 4 × 256KB = 1MB，全局 1MB/s：并发申请共享同一份预算，总耗时不应低于 0.6s。
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(600),
            $"并发申请共享全局预算，总耗时应 ≥ 0.6s，实际 {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task RaisingRateToUnlimited_ReleasesWaiterWithinOneSlice()
    {
        long rate = 512 * 1024; // 0.5 MB/s，2MB 理论上要 4s
        var limiter = new RateLimiter(() => rate);

        var sw = Stopwatch.StartNew();
        var acquire = limiter.AcquireAsync(2 * 1024 * 1024);
        await Task.Delay(300);
        rate = 0; // 用户在设置页解除限速

        await acquire.WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2),
            $"解除限速后应在一个等待片内返回，实际 {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task LoweringRate_AppliesToSubsequentAcquires()
    {
        long rate = 0;
        var limiter = new RateLimiter(() => rate);

        // 不限速时立即通过。
        await limiter.AcquireAsync(256 * 1024).WaitAsync(TimeSpan.FromSeconds(5));

        rate = 512 * 1024; // 0.5 MB/s
        var sw = Stopwatch.StartNew();
        await limiter.AcquireAsync(256 * 1024).WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(300),
            $"调低速率后下一次申请应被限速，实际 {sw.ElapsedMilliseconds} ms");
    }
}
