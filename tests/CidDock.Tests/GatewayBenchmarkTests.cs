using System.IO;
using System.Net;
using System.Net.Http;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class GatewayBenchmarkTests
{
    [Fact]
    public void FreshSecretStore_DefaultsToReadyPublicGatewayOutOfTheBox()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ciddock-pub-def-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SecretStore(Path.Combine(dir, "vault.json"));
            var cfg = store.GetSafeConfig();
            var active = cfg.Gateways.FirstOrDefault(g => g.Id == cfg.ActiveGatewayId);

            Assert.NotNull(active);
            Assert.Equal("public-ipfs-io", active!.Id);
            Assert.Equal("None", active.AuthMode);
            Assert.StartsWith("https://", active.BaseUrl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(cfg.Gateways, g => g.AuthMode == "PinataHeader");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SubdomainGatewayRedirect_AllowedForPublicNone_BlockedForAuthenticatedAndHttpDowngrade()
    {
        var payload = System.Text.Encoding.UTF8.GetBytes("Subdomain gateway payload from dweb.link");
        var cid = CidBlockVerifier.EncodeCidV1RawSha256(payload);

        // HTTPS -> HTTP downgrade must always be rejected even for anonymous gateways
        Assert.False(DownloadEngine.IsSafeAnonymousRedirect(
            new Uri("https://dweb.link/ipfs/abc"),
            new Uri("http://abc.ipfs.dweb.link/")));
        Assert.True(DownloadEngine.IsSafeAnonymousRedirect(
            new Uri("https://dweb.link/ipfs/abc"),
            new Uri("https://abc.ipfs.dweb.link/")));

        var dir = Path.Combine(Path.GetTempPath(), $"ciddock-subdom-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SecretStore(Path.Combine(dir, "vault.json"));
            store.UpdatePreferences(Path.Combine(dir, "dl"), 4, "ikb");

            // 1. Public subdomain gateway (AuthMode.None): 301 dweb.link/ipfs/<cid> -> <cid>.ipfs.dweb.link MUST succeed
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "pub-sub",
                Name = "dweb.link",
                BaseUrl = "https://dweb.link",
                AuthMode = "None"
            });
            store.SetActiveGateway("pub-sub");

            var pubDone = new TaskCompletionSource<DownloadTaskSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var enginePub = new DownloadEngine(
                store,
                s => { if (s.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed) pubDone.TrySetResult(s); },
                customHandler: new SubdomainRedirectHandler(cid, payload),
                retryDelayScale: 0))
            {
                enginePub.Enqueue(CidParser.ParseMany(cid)[0], "sub.txt");
                var snap = await pubDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(DownloadTaskStatus.Completed, snap.Status);
                Assert.True(snap.Verified);
            }

            // 2. Private authenticated gateway: cross-origin redirect MUST still be blocked to protect token
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = "priv-sub",
                Name = "Private GW",
                BaseUrl = "https://dweb.link",
                AuthMode = "PinataHeader",
                Token = "secret-demo-token"
            });
            store.SetActiveGateway("priv-sub");

            var privDone = new TaskCompletionSource<DownloadTaskSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var enginePriv = new DownloadEngine(
                store,
                s => { if (s.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed) privDone.TrySetResult(s); },
                customHandler: new SubdomainRedirectHandler(cid, payload),
                retryDelayScale: 0))
            {
                enginePriv.Enqueue(CidParser.ParseMany(cid)[0], "priv.txt");
                var snap = await privDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(DownloadTaskStatus.Failed, snap.Status);
                Assert.Equal("ERR_CROSS_ORIGIN_REDIRECT", snap.ErrorCode);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class SubdomainRedirectHandler : HttpMessageHandler
    {
        private readonly string _cid;
        private readonly byte[] _data;
        public SubdomainRedirectHandler(string cid, byte[] data) { _cid = cid; _data = data; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri?.Host ?? "";
            if (string.Equals(host, "dweb.link", StringComparison.OrdinalIgnoreCase))
            {
                var redir = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redir.Headers.Location = new Uri($"https://{_cid}.ipfs.dweb.link/");
                return Task.FromResult(redir);
            }

            if (host.EndsWith(".ipfs.dweb.link", StringComparison.OrdinalIgnoreCase))
            {
                // Assert no auth token ever leaked onto redirected subdomain
                Assert.False(request.Headers.Contains("x-pinata-gateway-token"));
                var ok = new HttpResponseMessage(HttpStatusCode.OK);
                ok.Content = request.Method == HttpMethod.Head
                    ? new ByteArrayContent(Array.Empty<byte>())
                    : new ByteArrayContent(_data);
                ok.Content.Headers.ContentLength = _data.Length;
                return Task.FromResult(ok);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public async Task BenchmarkPublicGateways_PicksFastestReachableAndActivatesIt()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ciddock-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SecretStore(Path.Combine(dir, "vault.json"));
            var handler = new LatencyMockHandler(new Dictionary<string, (HttpStatusCode Status, int DelayMs)>(StringComparer.OrdinalIgnoreCase)
            {
                ["dweb.link"] = (HttpStatusCode.ServiceUnavailable, 10),
                ["ipfs.io"] = (HttpStatusCode.OK, 120),
                ["w3s.link"] = (HttpStatusCode.OK, 15),
                ["4everland.io"] = (HttpStatusCode.OK, 90)
            });

            using var engine = new DownloadEngine(store, _ => { }, customHandler: handler);
            var res = await engine.BenchmarkPublicGatewaysAsync(autoSelectFastest: true);

            Assert.Equal(4, res.Results.Count);
            Assert.Equal("public-w3s", res.FastestId);
            Assert.Equal("w3s.link (Public)", res.FastestName);
            Assert.NotNull(res.Config);
            Assert.Equal("public-w3s", res.Config!.ActiveGatewayId);
            Assert.Equal("public-w3s", store.GetSafeConfig().ActiveGatewayId);
            Assert.Contains(res.Results, r => r.Id == "public-dweb" && !r.Ok);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class LatencyMockHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, int DelayMs)> _map;
        public LatencyMockHandler(Dictionary<string, (HttpStatusCode Status, int DelayMs)> map) => _map = map;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri?.Host ?? "";
            if (_map.TryGetValue(host, out var cfg))
            {
                if (cfg.DelayMs > 0) await Task.Delay(cfg.DelayMs, cancellationToken);
                return new HttpResponseMessage(cfg.Status);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
