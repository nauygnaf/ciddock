using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class CidBlockVerifierTests
{
    // Canonical IPFS empty raw block CIDv1 (codec=raw 0x55, multihash=sha2-256 of 0 bytes)
    private const string EmptyRawCidV1 = "bafkreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku";

    [Fact]
    public void VerifyBlock_CanonicalEmptyRawCidV1_MatchesEmptyBytesAndRejectsTamper()
    {
        Assert.True(CidBlockVerifier.TryDecodeCid(EmptyRawCidV1, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(1, decoded!.Version);
        Assert.Equal(CidBlockVerifier.CodecRaw, decoded.Codec);
        Assert.Equal(CidBlockVerifier.HashSha256, decoded.HashCode);
        Assert.Equal(32, decoded.Digest.Length);

        Assert.True(CidBlockVerifier.VerifyBlock(EmptyRawCidV1, Array.Empty<byte>()));
        Assert.False(CidBlockVerifier.VerifyBlock(EmptyRawCidV1, new byte[] { 0x00 }));
    }

    [Fact]
    public void EncodeAndVerify_RawPayload_DetectsSingleBitCorruption()
    {
        var payload = Encoding.UTF8.GetBytes("CidDock trustless verification proof-of-concept block.");
        var cid = CidBlockVerifier.EncodeCidV1RawSha256(payload);

        Assert.StartsWith("bafkrei", cid, StringComparison.Ordinal);
        Assert.True(CidBlockVerifier.VerifyBlock(cid, payload));

        // Flip a single bit to simulate a malicious or corrupted gateway response.
        var tampered = (byte[])payload.Clone();
        tampered[12] ^= 0x01;
        Assert.False(CidBlockVerifier.VerifyBlock(cid, tampered));
    }

    [Fact]
    public void VerifyBlock_CidV0Base58_DecodesAndVerifiesSha256()
    {
        // Known IPFS empty UnixFS directory DAG-PB bytes (0x08 0x01) -> QmUNLLsPACCz1vLxQVkXqqLX5R1X345qqfHbsf67hvA3Nn
        const string emptyUnixFsDirCidV0 = "QmUNLLsPACCz1vLxQVkXqqLX5R1X345qqfHbsf67hvA3Nn";
        var dagPbBytes = new byte[] { 0x0a, 0x02, 0x08, 0x01 };

        Assert.True(CidBlockVerifier.TryDecodeCid(emptyUnixFsDirCidV0, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(0, decoded!.Version);
        Assert.Equal(CidBlockVerifier.CodecDagPb, decoded.Codec);
        Assert.True(CidBlockVerifier.VerifyBlock(emptyUnixFsDirCidV0, dagPbBytes));
        Assert.False(CidBlockVerifier.VerifyBlock(emptyUnixFsDirCidV0, new byte[] { 0x0a, 0x02, 0x08, 0x02 }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-cid")]
    [InlineData("QmInvalidLength")]
    [InlineData("bafkrei!!!invalid!!!")]
    public void VerifyBlock_MalformedCid_ReturnsFalseSafely(string badCid)
    {
        Assert.False(CidBlockVerifier.TryDecodeCid(badCid, out _));
        Assert.False(CidBlockVerifier.VerifyBlock(badCid, new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public void VerifyFile_RawCidV1_StreamingHashMatchesAndRejectsTamper()
    {
        var payload = Encoding.UTF8.GetBytes("CidDock v0.2.1 production raw block verification test payload!");
        var cid = CidBlockVerifier.EncodeCidV1RawSha256(payload);

        Assert.True(CidBlockVerifier.IsRawSingleBlockVerifiable(cid, null));
        Assert.False(CidBlockVerifier.IsRawSingleBlockVerifiable(cid, "/sub/file.txt"));
        Assert.False(CidBlockVerifier.IsRawSingleBlockVerifiable("QmUNLLsPACCz1vLxQVkXqqLX5R1X345qqfHbsf67hvA3Nn", null));

        var tmp = Path.Combine(Path.GetTempPath(), $"ciddock-verify-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(tmp, payload);
            Assert.True(CidBlockVerifier.VerifyFile(cid, tmp));

            payload[5] ^= 0xFF;
            File.WriteAllBytes(tmp, payload);
            Assert.False(CidBlockVerifier.VerifyFile(cid, tmp));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public async Task DownloadEngine_RawCidV1_VerifiesValidAndBlocksTamperedResponse()
    {
        var validPayload = Encoding.UTF8.GetBytes("Authentic raw IPFS block content verified by CidDock.");
        var cid = CidBlockVerifier.EncodeCidV1RawSha256(validPayload);
        var tamperedPayload = (byte[])validPayload.Clone();
        tamperedPayload[0] ^= 0x42;

        var rootDir = Path.Combine(Path.GetTempPath(), $"ciddock-raw-int-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootDir);
        try
        {
            var store = new SecretStore(Path.Combine(rootDir, "vault.json"));
            var dlDir = Path.Combine(rootDir, "dl");
            store.UpdatePreferences(dlDir, 4, "ikb");
            store.SaveGateway(new SaveGatewayRequest
            {
                Id = store.GetSafeConfig().ActiveGatewayId,
                Name = "Test GW",
                BaseUrl = "https://gw.example.test",
                AuthMode = "None"
            });

            // 1. Authentic response -> Completed + Verified = true
            var validDone = new TaskCompletionSource<DownloadTaskSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var engineOk = new DownloadEngine(
                store,
                s => { if (s.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed) validDone.TrySetResult(s); },
                customHandler: new StaticBytesHandler(validPayload),
                retryDelayScale: 0))
            {
                var item = CidParser.ParseMany(cid)[0];
                engineOk.Enqueue(item, "good.txt");
                var snap = await validDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(DownloadTaskStatus.Completed, snap.Status);
                Assert.True(snap.Verified);
                Assert.True(File.Exists(snap.FilePath!));
            }

            // 2. Tampered response -> Failed + ERR_HASH_MISMATCH + no committed file
            var tamperDone = new TaskCompletionSource<DownloadTaskSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var engineBad = new DownloadEngine(
                store,
                s => { if (s.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed) tamperDone.TrySetResult(s); },
                customHandler: new StaticBytesHandler(tamperedPayload),
                retryDelayScale: 0))
            {
                var item = CidParser.ParseMany(cid)[0];
                engineBad.Enqueue(item, "bad.txt");
                var snap = await tamperDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(DownloadTaskStatus.Failed, snap.Status);
                Assert.False(snap.Verified);
                Assert.Equal("ERR_HASH_MISMATCH", snap.ErrorCode);
                Assert.False(File.Exists(Path.Combine(dlDir, "bad.txt")));
                Assert.False(File.Exists(Path.Combine(dlDir, "bad.txt.part")));
            }
        }
        finally
        {
            try { Directory.Delete(rootDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DownloadEngine_RecordGatewayRateLimit_DebouncesBurstAndStepsDownGradually()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), $"ciddock-rl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootDir);
        try
        {
            var store = new SecretStore(Path.Combine(rootDir, "vault.json"));
            using var engine = new DownloadEngine(store, _ => { }, customHandler: new StaticBytesHandler(Array.Empty<byte>()));

            var t0 = DateTimeOffset.UtcNow.UtcTicks;
            Assert.Equal(8, engine.GetEffectiveMaxWorkers("gw1", 8));
            // First 429 halves 8 -> 4
            Assert.Equal(4, engine.RecordGatewayRateLimit("gw1", 8, t0));
            // Sibling segments hitting 429 within the same 5s burst window must NOT collapse to 2 -> 1
            Assert.Equal(4, engine.RecordGatewayRateLimit("gw1", 8, t0 + TimeSpan.FromSeconds(1).Ticks));
            Assert.Equal(4, engine.RecordGatewayRateLimit("gw1", 8, t0 + TimeSpan.FromSeconds(3).Ticks));
            Assert.Equal(4, engine.GetEffectiveMaxWorkers("gw1", 8));
            // Another 429 after the 5s debounce window steps down 4 -> 2
            Assert.Equal(2, engine.RecordGatewayRateLimit("gw1", 4, t0 + TimeSpan.FromSeconds(6).Ticks));
            Assert.Equal(2, engine.GetEffectiveMaxWorkers("gw1", 8));
            // Another 429 after another 5s steps down 2 -> 1
            Assert.Equal(1, engine.RecordGatewayRateLimit("gw1", 2, t0 + TimeSpan.FromSeconds(12).Ticks));
            Assert.Equal(1, engine.RecordGatewayRateLimit("gw1", 1, t0 + TimeSpan.FromSeconds(18).Ticks));
            // Independent gateway unaffected
            Assert.Equal(8, engine.GetEffectiveMaxWorkers("gw2", 8));
        }
        finally
        {
            try { Directory.Delete(rootDir, recursive: true); } catch { }
        }
    }

    private sealed class StaticBytesHandler : HttpMessageHandler
    {
        private readonly byte[] _data;
        public StaticBytesHandler(byte[] data) => _data = data;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK);
            resp.Content = request.Method == HttpMethod.Head
                ? new ByteArrayContent(Array.Empty<byte>())
                : new ByteArrayContent(_data);
            resp.Content.Headers.ContentLength = _data.Length;
            return Task.FromResult(resp);
        }
    }
}
