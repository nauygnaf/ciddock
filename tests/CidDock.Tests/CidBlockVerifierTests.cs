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
}
