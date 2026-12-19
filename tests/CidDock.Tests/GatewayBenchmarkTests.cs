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
            Assert.Equal("None", active!.AuthMode);
            Assert.StartsWith("https://", active.BaseUrl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(cfg.Gateways, g => g.AuthMode == "PinataHeader");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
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
