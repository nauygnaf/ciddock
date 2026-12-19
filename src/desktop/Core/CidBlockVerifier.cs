using System.IO;
using System.Security.Cryptography;

namespace CidDock.Core;

public sealed record DecodedCid(
    int Version,
    ulong Codec,
    ulong HashCode,
    byte[] Digest);

/// <summary>
/// Proof-of-concept zero-dependency CIDv0 / CIDv1 block integrity verifier (RFC-TRUSTLESS-V1).
/// Supports Base58btc CIDv0 (dag-pb + sha2-256) and Base32 CIDv1 (sha2-256 and identity multihashes).
/// </summary>
public static class CidBlockVerifier
{
    public const ulong CodecRaw = 0x55;
    public const ulong CodecDagPb = 0x70;
    public const ulong HashIdentity = 0x00;
    public const ulong HashSha256 = 0x12;

    private const string Base58Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    private const string Base32Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    private static readonly sbyte[] Base58Map = BuildLookup(Base58Alphabet);
    private static readonly sbyte[] Base32Map = BuildLookup(Base32Alphabet);

    public static bool TryDecodeCid(string? cid, out DecodedCid? decoded)
    {
        decoded = null;
        if (string.IsNullOrWhiteSpace(cid)) return false;
        var s = cid.Trim();

        // CIDv0: Base58btc multihash (34 bytes: 0x12 0x20 + 32-byte sha2-256 digest)
        if (s.Length == 46 && s.StartsWith("Qm", StringComparison.Ordinal))
        {
            if (!TryDecodeBase58(s, out var raw) || raw.Length != 34)
                return false;
            if (raw[0] != HashSha256 || raw[1] != 32)
                return false;
            var digest = new byte[32];
            Buffer.BlockCopy(raw, 2, digest, 0, 32);
            decoded = new DecodedCid(0, CodecDagPb, HashSha256, digest);
            return true;
        }

        // CIDv1 (multibase 'b' = RFC 4648 lowercase base32 without padding)
        if (s.Length > 10 && s[0] == 'b')
        {
            if (!TryDecodeBase32(s.AsSpan(1), out var raw))
                return false;

            var offset = 0;
            if (!TryReadUVarint(raw, ref offset, out var version) || version != 1)
                return false;
            if (!TryReadUVarint(raw, ref offset, out var codec))
                return false;
            if (!TryReadUVarint(raw, ref offset, out var hashCode))
                return false;
            if (!TryReadUVarint(raw, ref offset, out var digestLen))
                return false;
            if (digestLen > (ulong)(raw.Length - offset) || offset + (int)digestLen != raw.Length)
                return false;

            var digest = new byte[(int)digestLen];
            Buffer.BlockCopy(raw, offset, digest, 0, digest.Length);
            decoded = new DecodedCid(1, codec, hashCode, digest);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Verifies that <paramref name="blockBytes"/> cryptographically matches <paramref name="cid"/>.
    /// Returns false on invalid CID, unsupported multihash, or digest mismatch.
    /// </summary>
    public static bool VerifyBlock(string cid, ReadOnlySpan<byte> blockBytes)
    {
        if (!TryDecodeCid(cid, out var decoded) || decoded is null)
            return false;

        if (decoded.HashCode == HashSha256)
        {
            if (decoded.Digest.Length != 32) return false;
            Span<byte> actual = stackalloc byte[32];
            SHA256.HashData(blockBytes, actual);
            return CryptographicOperations.FixedTimeEquals(actual, decoded.Digest);
        }

        if (decoded.HashCode == HashIdentity)
        {
            return CryptographicOperations.FixedTimeEquals(blockBytes, decoded.Digest);
        }

        return false;
    }

    /// <summary>
    /// Returns true when the target is a single raw-codec CIDv1 block with no sub-path
    /// and a supported multihash (sha2-256 or identity), meaning the entire downloaded file
    /// can be cryptographically verified directly against the CID without needing a CAR/UnixFS DAG.
    /// </summary>
    public static bool IsRawSingleBlockVerifiable(string? cid, string? subPath)
    {
        if (!string.IsNullOrWhiteSpace(subPath)) return false;
        if (!TryDecodeCid(cid, out var decoded) || decoded is null) return false;
        return decoded.Version == 1 &&
               decoded.Codec == CodecRaw &&
               decoded.HashCode is HashSha256 or HashIdentity;
    }

    /// <summary>
    /// Streaming file verification against a raw-codec CIDv1 (constant memory for SHA-256).
    /// </summary>
    public static bool VerifyFile(string cid, string filePath)
    {
        if (!TryDecodeCid(cid, out var decoded) || decoded is null)
            return false;
        if (decoded.Version != 1 || decoded.Codec != CodecRaw)
            return false;
        if (!File.Exists(filePath))
            return false;

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (decoded.HashCode == HashSha256)
        {
            if (decoded.Digest.Length != 32) return false;
            var actual = SHA256.HashData(fs);
            return CryptographicOperations.FixedTimeEquals(actual, decoded.Digest);
        }

        if (decoded.HashCode == HashIdentity)
        {
            if (fs.Length != decoded.Digest.Length) return false;
            var actual = new byte[decoded.Digest.Length];
            var read = 0;
            while (read < actual.Length)
            {
                var n = fs.Read(actual, read, actual.Length - read);
                if (n <= 0) return false;
                read += n;
            }
            return CryptographicOperations.FixedTimeEquals(actual, decoded.Digest);
        }

        return false;
    }

    /// <summary>
    /// Encodes raw block bytes into a canonical Base32 CIDv1 (raw codec 0x55 + sha2-256).
    /// </summary>
    public static string EncodeCidV1RawSha256(ReadOnlySpan<byte> blockBytes)
    {
        Span<byte> cidBytes = stackalloc byte[36];
        cidBytes[0] = 0x01; // CIDv1
        cidBytes[1] = (byte)CodecRaw;
        cidBytes[2] = (byte)HashSha256;
        cidBytes[3] = 32;   // 32-byte SHA-256 digest
        SHA256.HashData(blockBytes, cidBytes.Slice(4, 32));
        return "b" + EncodeBase32Lower(cidBytes);
    }

    private static sbyte[] BuildLookup(string alphabet)
    {
        var map = new sbyte[128];
        Array.Fill(map, (sbyte)-1);
        for (var i = 0; i < alphabet.Length; i++)
            map[alphabet[i]] = (sbyte)i;
        return map;
    }

    private static bool TryReadUVarint(byte[] data, ref int offset, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (offset < data.Length && shift < 64)
        {
            var b = data[offset++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return true;
            shift += 7;
        }
        return false;
    }

    private static bool TryDecodeBase32(ReadOnlySpan<char> input, out byte[] output)
    {
        output = Array.Empty<byte>();
        if (input.IsEmpty) return false;

        var buf = new byte[(input.Length * 5) / 8];
        var bitBuffer = 0;
        var bitsLeft = 0;
        var outIdx = 0;

        foreach (var ch in input)
        {
            if (ch >= 128) return false;
            var val = Base32Map[ch];
            if (val < 0) return false;

            bitBuffer = (bitBuffer << 5) | (byte)val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                buf[outIdx++] = (byte)((bitBuffer >> bitsLeft) & 0xFF);
            }
        }

        // Canonical base32 must have zero trailing padding bits.
        if (bitsLeft > 0 && (bitBuffer & ((1 << bitsLeft) - 1)) != 0)
            return false;

        if (outIdx != buf.Length)
            Array.Resize(ref buf, outIdx);

        output = buf;
        return true;
    }

    private static string EncodeBase32Lower(ReadOnlySpan<byte> bytes)
    {
        var charCount = (bytes.Length * 8 + 4) / 5;
        var chars = new char[charCount];
        var bitBuffer = 0;
        var bitsLeft = 0;
        var idx = 0;

        foreach (var b in bytes)
        {
            bitBuffer = (bitBuffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                chars[idx++] = Base32Alphabet[(bitBuffer >> bitsLeft) & 0x1F];
            }
        }

        if (bitsLeft > 0)
        {
            chars[idx++] = Base32Alphabet[(bitBuffer << (5 - bitsLeft)) & 0x1F];
        }

        return new string(chars, 0, idx);
    }

    private static bool TryDecodeBase58(string input, out byte[] output)
    {
        output = Array.Empty<byte>();
        if (string.IsNullOrEmpty(input)) return false;

        var zeros = 0;
        while (zeros < input.Length && input[zeros] == '1')
            zeros++;

        var size = (input.Length - zeros) * 733 / 1000 + 1;
        var b256 = new byte[size];
        var length = 0;

        for (var i = zeros; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch >= 128) return false;
            int carry = Base58Map[ch];
            if (carry < 0) return false;

            var j = 0;
            for (var k = size - 1; (carry != 0 || j < length) && k >= 0; k--, j++)
            {
                carry += 58 * b256[k];
                b256[k] = (byte)(carry % 256);
                carry /= 256;
            }
            length = j;
        }

        var start = size - length;
        while (start < size && b256[start] == 0)
            start++;

        var result = new byte[zeros + (size - start)];
        Buffer.BlockCopy(b256, start, result, zeros, size - start);
        output = result;
        return true;
    }
}
