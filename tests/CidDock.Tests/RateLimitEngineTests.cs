using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

/// <summary>
/// 端到端验证：设置里的全局限速真的作用到 DownloadEngine 的下载路径上。
/// </summary>
public sealed class RateLimitEngineTests
{
    private const string SampleCid = "bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi";

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        public StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) => _handler = handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    private sealed class TestWorkspace : IDisposable
    {
        public string Root { get; }
        public string DownloadDir { get; }
        public SecretStore Store { get; }
        public AppLogger Logger { get; }

        public TestWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "ciddock-rate-" + Guid.NewGuid().ToString("N"));
            DownloadDir = Path.Combine(Root, "downloads");
            var logDir = Path.Combine(Root, "logs");
            Directory.CreateDirectory(DownloadDir);
            Directory.CreateDirectory(logDir);

            Store = new SecretStore(Path.Combine(Root, "vault.json"));
            Store.SaveGateway(new SaveGatewayRequest
            {
                Id = "gw-primary",
                Name = "Primary",
                BaseUrl = "https://gw1.example.com",
                AuthMode = "PinataHeader",
                Token = "gw1-secret-token-xyz"
            });
            Store.SetActiveGateway("gw-primary");
            Store.UpdatePreferences(DownloadDir, parallelWorkers: 4, theme: null);
            Logger = new AppLogger(s => Store.Scrub(s), logDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static async Task<DownloadTaskSnapshot> WaitForFinalAsync(
        DownloadEngine engine,
        string taskId,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var snap = engine.GetAllTasks().FirstOrDefault(t => t.Id == taskId);
            if (snap is not null && snap.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed or DownloadTaskStatus.Cancelled)
                return snap;
            await Task.Delay(25);
        }
        throw new TimeoutException($"Task {taskId} did not finish in time.");
    }

    [Fact]
    public async Task ThrottledDownload_TakesExpectedTime_UnlimitedIsFaster()
    {
        using var ws = new TestWorkspace();
        var payload = new byte[512 * 1024];
        new Random(7).NextBytes(payload);

        using var handler = new StubHttpHandler((req, _) =>
        {
            var content = req.Method == HttpMethod.Head
                ? new ByteArrayContent(Array.Empty<byte>())
                : new ByteArrayContent(payload);
            content.Headers.ContentLength = payload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        using var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: handler, logger: ws.Logger);

        // 1) 限速 200 KB/s：512KB 至少需要约 2.56s。
        ws.Store.UpdatePreferences(null, null, null, 200 * 1024);
        var sw = Stopwatch.StartNew();
        var throttled = engine.Enqueue(new ParsedCidItem(SampleCid, null, "throttled.bin"));
        var throttledFinal = await WaitForFinalAsync(engine, throttled.Id, TimeSpan.FromSeconds(30));
        sw.Stop();

        Assert.Equal(DownloadTaskStatus.Completed, throttledFinal.Status);
        Assert.Equal(payload.Length, throttledFinal.ReceivedBytes);
        Assert.True(sw.Elapsed >= TimeSpan.FromSeconds(1.8),
            $"限速 200KB/s 下 512KB 下载应 ≥ 1.8s，实际 {sw.Elapsed.TotalSeconds:F2}s");

        // 2) 解除限速：同样的 512KB 应远快于限速时。
        ws.Store.UpdatePreferences(null, null, null, 0);
        var sw2 = Stopwatch.StartNew();
        var unthrottled = engine.Enqueue(new ParsedCidItem(SampleCid, null, "unthrottled.bin"));
        var unthrottledFinal = await WaitForFinalAsync(engine, unthrottled.Id, TimeSpan.FromSeconds(30));
        sw2.Stop();

        Assert.Equal(DownloadTaskStatus.Completed, unthrottledFinal.Status);
        Assert.Equal(payload.Length, unthrottledFinal.ReceivedBytes);
        Assert.True(sw2.Elapsed < sw.Elapsed,
            $"不限速下载应快于限速下载，限速 {sw.Elapsed.TotalSeconds:F2}s vs 不限速 {sw2.Elapsed.TotalSeconds:F2}s");
    }
}
