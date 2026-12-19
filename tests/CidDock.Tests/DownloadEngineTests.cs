using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class DownloadEngineTests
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
        public string VaultPath { get; }
        public string LogDir { get; }
        public SecretStore Store { get; }
        public AppLogger Logger { get; }

        public TestWorkspace(string baseUrl = "https://gw1.example.com", string token = "gw1-secret-token-xyz")
        {
            Root = Path.Combine(Path.GetTempPath(), "ciddock-e2e-" + Guid.NewGuid().ToString("N"));
            DownloadDir = Path.Combine(Root, "downloads");
            LogDir = Path.Combine(Root, "logs");
            VaultPath = Path.Combine(Root, "vault.json");
            Directory.CreateDirectory(DownloadDir);
            Directory.CreateDirectory(LogDir);

            Store = new SecretStore(VaultPath);
            Store.SaveGateway(new SaveGatewayRequest
            {
                Id = "gw-primary",
                Name = "Primary",
                BaseUrl = baseUrl,
                AuthMode = "PinataHeader",
                Token = token
            });
            Store.SetActiveGateway("gw-primary");
            Store.UpdatePreferences(DownloadDir, parallelWorkers: 4, theme: null);
            Logger = new AppLogger(s => Store.Scrub(s), LogDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static async Task<DownloadTaskSnapshot> WaitForFinalAsync(
        DownloadEngine engine,
        string taskId,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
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
    public async Task Enqueue_FreezesGatewaySnapshot_AgainstMidFlightSwitchAndEdit()
    {
        using var ws = new TestWorkspace("https://gw-original.example", "orig-token-001");
        var seenHosts = new ConcurrentBag<string>();
        var seenTokens = new ConcurrentBag<string>();
        var headStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowProceed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var payload = Encoding.UTF8.GetBytes("snapshot-isolation-payload");

        using var handler = new StubHttpHandler(async (req, ct) =>
        {
            seenHosts.Add(req.RequestUri!.Host);
            if (req.Headers.TryGetValues("x-pinata-gateway-token", out var vals))
                seenTokens.Add(vals.First());

            if (req.Method == HttpMethod.Head)
            {
                headStarted.TrySetResult(true);
                await allowProceed.Task.WaitAsync(ct);
                var h = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                h.Content.Headers.ContentLength = payload.Length;
                return h;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });

        using var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: handler, logger: ws.Logger, retryDelayScale: 0.01);
        var task = engine.Enqueue(new ParsedCidItem(SampleCid, null, "snap.txt"));

        await headStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Mutate and switch active gateway while task is in-flight!
        ws.Store.SaveGateway(new SaveGatewayRequest
        {
            Id = "gw-primary",
            Name = "Mutated",
            BaseUrl = "https://gw-mutated.example",
            AuthMode = "PinataHeader",
            Token = "mutated-token-999"
        });
        ws.Store.SaveGateway(new SaveGatewayRequest
        {
            Id = "gw-other",
            Name = "Other",
            BaseUrl = "https://gw-other.example",
            AuthMode = "PinataHeader",
            Token = "other-token-888"
        });
        ws.Store.SetActiveGateway("gw-other");

        allowProceed.TrySetResult(true);
        var final = await WaitForFinalAsync(engine, task.Id);

        Assert.Equal(DownloadTaskStatus.Completed, final.Status);
        Assert.All(seenHosts, h => Assert.Equal("gw-original.example", h));
        Assert.All(seenTokens, t => Assert.Equal("orig-token-001", t));
    }

    [Fact]
    public async Task Redirect_BlocksCrossOriginAndPreventsTokenLeak_WhileAllowingSameOrigin()
    {
        using var ws = new TestWorkspace("https://gw1.example.com", "super-secret-token");
        var evilHitCount = 0;

        using var crossHandler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "evil.attacker.com")
            {
                Interlocked.Increment(ref evilHitCount);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.attacker.com/steal");
            return Task.FromResult(redirect);
        });

        using (var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: crossHandler, logger: ws.Logger, retryDelayScale: 0.01))
        {
            var t = engine.Enqueue(new ParsedCidItem(SampleCid, null, "leak-test.bin"));
            var final = await WaitForFinalAsync(engine, t.Id);
            Assert.Equal(DownloadTaskStatus.Failed, final.Status);
            Assert.Contains("不同源", final.ErrorMessage ?? "");
            Assert.Equal(0, evilHitCount);
        }

        // Same-origin redirect should succeed cleanly
        var body = Encoding.UTF8.GetBytes("same-origin-ok");
        using var sameHandler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.StartsWith("/ipfs/", StringComparison.Ordinal))
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("/cached/content", UriKind.Relative);
                return Task.FromResult(r);
            }
            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = req.Method == HttpMethod.Head ? new ByteArrayContent(Array.Empty<byte>()) : new ByteArrayContent(body)
            };
            ok.Content.Headers.ContentLength = body.Length;
            return Task.FromResult(ok);
        });

        using (var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: sameHandler, logger: ws.Logger, retryDelayScale: 0.01))
        {
            var t = engine.Enqueue(new ParsedCidItem(SampleCid, null, "ok.txt"));
            var final = await WaitForFinalAsync(engine, t.Id);
            Assert.Equal(DownloadTaskStatus.Completed, final.Status);
            Assert.Equal(body, await File.ReadAllBytesAsync(final.FilePath!));
        }
    }

    [Fact]
    public void ValidateContentRange_DetectsOffsetAndLengthMismatches()
    {
        Assert.Equal(99, DownloadEngine.ValidateContentRange(new ContentRangeHeaderValue(50, 99, 200), 50, 99, 200));
        Assert.Throws<InvalidOperationException>(() => DownloadEngine.ValidateContentRange(null, 50, 99, 200));
        Assert.Throws<InvalidOperationException>(() => DownloadEngine.ValidateContentRange(new ContentRangeHeaderValue(0, 99, 200), 50, 99, 200));
        Assert.Throws<InvalidOperationException>(() => DownloadEngine.ValidateContentRange(new ContentRangeHeaderValue(50, 120, 200), 50, 99, 200));
        Assert.Throws<InvalidOperationException>(() => DownloadEngine.ValidateContentRange(new ContentRangeHeaderValue(50, 99, 999), 50, 99, 200));
    }

    [Fact]
    public async Task ParallelDownload_CorruptContentRange_FallsBackToSingleStreamSafely()
    {
        using var ws = new TestWorkspace();
        var data = new byte[128 * 1024];
        new Random(123).NextBytes(data);

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var h = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                h.Headers.AcceptRanges.Add("bytes");
                h.Content.Headers.ContentLength = data.Length;
                return Task.FromResult(h);
            }

            if (req.Headers.Range is not null)
            {
                // Malicious/buggy gateway always lies with Content-Range starting at 0 regardless of requested offset!
                var bad = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(data[..1024])
                };
                bad.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 1023, data.Length);
                return Task.FromResult(bad);
            }

            var full = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(data)
            };
            full.Content.Headers.ContentLength = data.Length;
            return Task.FromResult(full);
        });

        using var engine = new DownloadEngine(
            ws.Store, _ => { }, customHandler: handler, logger: ws.Logger,
            parallelMinBytes: 32 * 1024, retryDelayScale: 0.005);

        var t = engine.Enqueue(new ParsedCidItem(SampleCid, null, "fallback.bin"));
        var final = await WaitForFinalAsync(engine, t.Id);

        Assert.Equal(DownloadTaskStatus.Completed, final.Status);
        Assert.Equal(data, await File.ReadAllBytesAsync(final.FilePath!));
    }

    [Fact]
    public async Task ParallelDownload_SingleSafeFileHandle_AndResumableAfterFailureWithIfRange()
    {
        using var ws = new TestWorkspace();
        var data = new byte[256 * 1024];
        new Random(999).NextBytes(data);
        const string etag = "\"cid-etag-v1\"";
        var failSecondHalf = true;
        var sawIfRangeOnResume = false;
        var sawNonZeroResumeOffset = false;

        using var handler = new StubHttpHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var h = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                h.Headers.AcceptRanges.Add("bytes");
                h.Headers.ETag = new EntityTagHeaderValue(etag);
                h.Content.Headers.ContentLength = data.Length;
                return Task.FromResult(h);
            }

            var range = req.Headers.Range!.Ranges.First();
            var start = range.From!.Value;
            var end = range.To ?? (data.Length - 1);

            if (!failSecondHalf)
            {
                if (req.Headers.IfRange?.EntityTag?.Tag == etag)
                    sawIfRangeOnResume = true;
                if (start > 0)
                    sawNonZeroResumeOffset = true;
            }

            // Simulate transient network failure on the upper segment during first run
            if (failSecondHalf && start >= data.Length / 2)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            var slice = data[(int)start..((int)end + 1)];
            var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(slice)
            };
            resp.Headers.ETag = new EntityTagHeaderValue(etag);
            resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);
            return Task.FromResult(resp);
        });

        string failedTaskId;
        // Phase 1: first run fails mid-way -> .part and .part.json must be preserved!
        using (var engine1 = new DownloadEngine(
            ws.Store, _ => { }, customHandler: handler, logger: ws.Logger,
            parallelMinBytes: 64 * 1024, retryDelayScale: 0.002))
        {
            var t = engine1.Enqueue(new ParsedCidItem(SampleCid, null, "resume-target.bin"));
            var firstResult = await WaitForFinalAsync(engine1, t.Id);
            Assert.Equal(DownloadTaskStatus.Failed, firstResult.Status);
            Assert.True(firstResult.CanResume);
            failedTaskId = firstResult.Id;
        }

        Assert.Single(Directory.GetFiles(ws.DownloadDir, "*.part"));
        Assert.Single(Directory.GetFiles(ws.DownloadDir, "*.part.json"));

        // Phase 2: simulate app restart -> LoadResumableTasks discovers .part.json -> Resume completes with Range + If-Range
        failSecondHalf = false;
        using (var engine2 = new DownloadEngine(
            ws.Store, _ => { }, customHandler: handler, logger: ws.Logger,
            parallelMinBytes: 64 * 1024, retryDelayScale: 0.002))
        {
            var restoredCount = engine2.LoadResumableTasks();
            Assert.Equal(1, restoredCount);
            var restored = engine2.GetAllTasks().Single();
            Assert.Equal(failedTaskId, restored.Id);
            Assert.True(restored.CanResume);

            engine2.Resume(restored.Id);
            var final = await WaitForFinalAsync(engine2, restored.Id);
            Assert.Equal(DownloadTaskStatus.Completed, final.Status);
            Assert.False(final.CanResume);
            Assert.Equal(data, await File.ReadAllBytesAsync(final.FilePath!));
        }

        Assert.True(sawIfRangeOnResume);
        Assert.True(sawNonZeroResumeOffset);
        // After commit, .part and .part.json must be cleaned up.
        Assert.Empty(Directory.GetFiles(ws.DownloadDir, "*.part"));
        Assert.Empty(Directory.GetFiles(ws.DownloadDir, "*.part.json"));
    }

    [Fact]
    public async Task GlobalConcurrencyLimit_NeverExceedsConfiguredCap()
    {
        using var ws = new TestWorkspace();
        var active = 0;
        var peak = 0;
        var payload = Encoding.UTF8.GetBytes("concurrency-check");

        using var handler = new StubHttpHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                var cur = Interlocked.Increment(ref active);
                int prev;
                do
                {
                    prev = Volatile.Read(ref peak);
                    if (cur <= prev) break;
                } while (Interlocked.CompareExchange(ref peak, cur, prev) != prev);

                try
                {
                    await Task.Delay(80, ct);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            }

            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = req.Method == HttpMethod.Head ? new ByteArrayContent(Array.Empty<byte>()) : new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return resp;
        });

        using var engine = new DownloadEngine(
            ws.Store, _ => { }, customHandler: handler, logger: ws.Logger,
            maxConcurrentTasks: 2, retryDelayScale: 0.01);

        var ids = Enumerable.Range(0, 6)
            .Select(i => engine.Enqueue(new ParsedCidItem(SampleCid, null, $"item-{i}.txt")).Id)
            .ToList();

        var results = await Task.WhenAll(ids.Select(id => WaitForFinalAsync(engine, id)));
        Assert.All(results, r => Assert.Equal(DownloadTaskStatus.Completed, r.Status));
        Assert.InRange(peak, 1, 2);
    }

    [Fact]
    public async Task RetryBehavior_401DoesNotRetry_429RetriesAndSucceeds()
    {
        using var ws = new TestWorkspace();
        var count401 = 0;
        using (var h401 = new StubHttpHandler((_, _) =>
        {
            Interlocked.Increment(ref count401);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }))
        using (var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: h401, retryDelayScale: 0.001))
        {
            var t = engine.Enqueue(new ParsedCidItem(SampleCid, null, "auth-fail.bin"));
            var final = await WaitForFinalAsync(engine, t.Id);
            Assert.Equal(DownloadTaskStatus.Failed, final.Status);
            Assert.Equal(1, count401);
        }

        var attempts429 = 0;
        var body = Encoding.UTF8.GetBytes("after-429-ok");
        using (var h429 = new StubHttpHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var h = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                h.Content.Headers.ContentLength = body.Length;
                return Task.FromResult(h);
            }
            if (Interlocked.Increment(ref attempts429) <= 2)
            {
                var r429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                r429.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return Task.FromResult(r429);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }))
        using (var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: h429, retryDelayScale: 0.005))
        {
            var t = engine.Enqueue(new ParsedCidItem(SampleCid, null, "rate-limit.txt"));
            var final = await WaitForFinalAsync(engine, t.Id);
            Assert.Equal(DownloadTaskStatus.Completed, final.Status);
            Assert.Equal(3, attempts429);
        }
    }

    [Fact]
    public void DiagnosticsZipAndRollingLogs_NeverLeakToken()
    {
        const string secret = "live+secret/token=98765";
        using var ws = new TestWorkspace("https://gw.example", secret);
        ws.Logger.Error("Test", $"Simulated failure with plain={secret} and encoded={Uri.EscapeDataString(secret)}");

        var zipPath = Path.Combine(ws.Root, "diag.zip");
        ws.Logger.ExportDiagnosticsZip(zipPath, ws.Store, "0.2.0", "130.0.0.0");

        Assert.True(File.Exists(zipPath));
        using var archive = ZipFile.OpenRead(zipPath);
        Assert.Contains(archive.Entries, e => e.FullName == "environment.json");
        Assert.Contains(archive.Entries, e => e.FullName == "config-safe.json");
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("logs/ciddock-", StringComparison.Ordinal));

        foreach (var entry in archive.Entries)
        {
            using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
            var text = sr.ReadToEnd();
            Assert.DoesNotContain(secret, text);
            Assert.DoesNotContain(Uri.EscapeDataString(secret), text);
        }
    }

    [Fact]
    public void Enqueue_BlocksLegacyInsecureHttpGatewayInjectedIntoVault()
    {
        var root = Path.Combine(Path.GetTempPath(), "ciddock-http-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var vaultPath = Path.Combine(root, "vault.json");
            var encrypted = SecretStore.EncryptToken("legacy-http-secret");
            var legacyVaultJson = $@"{{
  ""schemaVersion"": 1,
  ""activeGatewayId"": ""legacy-http"",
  ""downloadDir"": ""{root.Replace("\\", "\\\\")}"",
  ""parallelWorkers"": 4,
  ""theme"": ""ikb"",
  ""gateways"": [
    {{
      ""id"": ""legacy-http"",
      ""name"": ""Legacy HTTP"",
      ""baseUrl"": ""http://remote-gw.example.com"",
      ""authMode"": 0,
      ""customHeaderName"": ""x-pinata-gateway-token"",
      ""encryptedToken"": ""{encrypted}""
    }}
  ],
  ""history"": []
}}";
            File.WriteAllText(vaultPath, legacyVaultJson, Encoding.UTF8);

            var store = new SecretStore(vaultPath);
            var loadedGw = Assert.Single(store.GetSafeConfig().Gateways);
            Assert.False(loadedGw.HasToken);

            var snapEx = Assert.Throws<InvalidOperationException>(() => store.GetActiveGatewaySnapshot());
            Assert.Contains("安全拦截", snapEx.Message);
            var byIdEx = Assert.Throws<InvalidOperationException>(() => store.GetGatewaySnapshotById("legacy-http"));
            Assert.Contains("安全拦截", byIdEx.Message);

            var requestCount = 0;
            using var handler = new StubHttpHandler((_, _) =>
            {
                Interlocked.Increment(ref requestCount);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            using var engine = new DownloadEngine(store, _ => { }, customHandler: handler);

            var enqueueEx = Assert.Throws<InvalidOperationException>(() =>
                engine.Enqueue(new ParsedCidItem(SampleCid, null, "blocked.bin")));
            Assert.Contains("安全拦截", enqueueEx.Message);
            Assert.Empty(engine.GetAllTasks());
            Assert.Equal(0, requestCount);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TestGateway_404WithAnonymous401_ConfirmsAuthIsEnforced()
    {
        using var ws = new TestWorkspace();
        var seenTokens = new ConcurrentQueue<bool>();
        using var handler = new StubHttpHandler((req, _) =>
        {
            var hasToken = req.Headers.Contains("x-pinata-gateway-token");
            seenTokens.Enqueue(hasToken);
            return Task.FromResult(new HttpResponseMessage(hasToken ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized));
        });
        using var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: handler, logger: ws.Logger);

        var result = await engine.TestGatewayAsync(null);

        Assert.True(result.Success);
        Assert.Contains("鉴权已生效", result.Message);
        Assert.Equal(new[] { true, false }, seenTokens.ToArray());
    }

    [Fact]
    public async Task TestGateway_404WithAnonymousAlso404_IsInconclusiveAndFails()
    {
        using var ws = new TestWorkspace();
        using var handler = new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: handler, logger: ws.Logger);

        var result = await engine.TestGatewayAsync(null);

        Assert.False(result.Success);
        Assert.Contains("无法确认密钥", result.Message);
    }

    [Fact]
    public async Task TestGateway_404WithAnonymous200_ReportsMissingAuth()
    {
        using var ws = new TestWorkspace();
        using var handler = new StubHttpHandler((req, _) =>
        {
            var hasToken = req.Headers.Contains("x-pinata-gateway-token");
            return Task.FromResult(new HttpResponseMessage(hasToken ? HttpStatusCode.NotFound : HttpStatusCode.OK));
        });
        using var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: handler, logger: ws.Logger);

        var result = await engine.TestGatewayAsync(null);

        Assert.False(result.Success);
        Assert.Contains("未启用鉴权", result.Message);
    }

    [Fact]
    public async Task TestGateway_404InAnonymousMode_StillSucceeds()
    {
        using var ws = new TestWorkspace();
        using var handler = new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var engine = new DownloadEngine(ws.Store, _ => { }, customHandler: handler, logger: ws.Logger);

        var result = await engine.TestGatewayAsync(new TestGatewayRequest
        {
            BaseUrl = "https://gw-anon.example",
            AuthMode = "None"
        });

        Assert.True(result.Success);
        Assert.Contains("匿名", result.Message);
    }
}
