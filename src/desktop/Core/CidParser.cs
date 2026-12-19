using System.Text.RegularExpressions;

namespace CidDock.Core;

public sealed record ParsedCidItem(string Cid, string? SubPath, string? SuggestedName, bool IsIpns = false);

public static class CidParser
{
    // CIDv0: Qm + 44 Base58btc chars (total 46)
    private static readonly Regex CidV0Regex = new(
        @"^Qm[1-9A-HJ-NP-Za-km-z]{44}$",
        RegexOptions.Compiled);

    // CIDv1 (base32 / base36 / base58 multibase): e.g. bafy..., bafk..., k51..., z...
    private static readonly Regex CidV1Regex = new(
        @"^(b[a-z2-7]{50,120}|k[0-9a-z]{50,120}|z[1-9A-HJ-NP-Za-km-z]{46,120})$",
        RegexOptions.Compiled);

    // IPNS Key (Ed25519 libp2p-key base36, e.g. k51qzi5uqu5...)
    private static readonly Regex IpnsKeyRegex = new(
        @"^k[0-9a-z]{50,120}$",
        RegexOptions.Compiled);

    private static readonly Regex IpfsPathRegex = new(
        @"(?:https?://[^/\s]+)?/ipfs/([A-Za-z0-9]+)(/[^?#\s]*)?(?:\?([^#\s]*))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IpfsSchemeRegex = new(
        @"ipfs://([A-Za-z0-9]+)(/[^?#\s]*)?(?:\?([^#\s]*))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IpnsPathRegex = new(
        @"(?:https?://[^/\s]+)?/ipns/([A-Za-z0-9.-]+)(/[^?#\s]*)?(?:\?([^#\s]*))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IpnsSchemeRegex = new(
        @"ipns://([A-Za-z0-9.-]+)(/[^?#\s]*)?(?:\?([^#\s]*))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SubdomainGatewayRegex = new(
        @"https?://([a-z0-9]{46,120})\.(ipfs|ipns)\.[^/\s]+(/[^?#\s]*)?(?:\?([^#\s]*))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BareCidOrIpnsRegex = new(
        @"(?<![A-Za-z0-9])(Qm[1-9A-HJ-NP-Za-km-z]{44}|b[a-z2-7]{50,120}|k[0-9a-z]{50,120})(?![A-Za-z0-9])",
        RegexOptions.Compiled);

    public static bool IsValidCid(string? cid)
    {
        if (string.IsNullOrWhiteSpace(cid)) return false;
        var trimmed = cid.Trim();
        return CidV0Regex.IsMatch(trimmed) || CidV1Regex.IsMatch(trimmed);
    }

    public static bool IsValidIpnsKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return IpnsKeyRegex.IsMatch(key.Trim());
    }

    public static List<ParsedCidItem> ParseMany(string? input)
    {
        var results = new List<ParsedCidItem>();
        if (string.IsNullOrWhiteSpace(input)) return results;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var matchedAnyInLine = false;

            foreach (Match m in IpfsPathRegex.Matches(line))
            {
                AddIfValid(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, false, seen, results);
                matchedAnyInLine = true;
            }

            foreach (Match m in IpfsSchemeRegex.Matches(line))
            {
                AddIfValid(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, false, seen, results);
                matchedAnyInLine = true;
            }

            foreach (Match m in IpnsPathRegex.Matches(line))
            {
                AddIfValid(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, true, seen, results);
                matchedAnyInLine = true;
            }

            foreach (Match m in IpnsSchemeRegex.Matches(line))
            {
                AddIfValid(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, true, seen, results);
                matchedAnyInLine = true;
            }

            foreach (Match m in SubdomainGatewayRegex.Matches(line))
            {
                var isIpns = m.Groups[2].Value.Equals("ipns", StringComparison.OrdinalIgnoreCase);
                AddIfValid(m.Groups[1].Value, m.Groups[3].Value, m.Groups[4].Value, isIpns, seen, results);
                matchedAnyInLine = true;
            }

            if (!matchedAnyInLine)
            {
                foreach (Match m in BareCidOrIpnsRegex.Matches(line))
                {
                    var tok = m.Groups[1].Value;
                    AddIfValid(tok, null, null, IsValidIpnsKey(tok), seen, results);
                }
            }
        }

        return results;
    }

    private static void AddIfValid(
        string idRaw,
        string? subPathRaw,
        string? queryRaw,
        bool isIpns,
        HashSet<string> seen,
        List<ParsedCidItem> results)
    {
        var id = idRaw.Trim();
        // Respect explicit /ipfs/ vs /ipns/: do NOT misclassify /ipfs/k51... base36 CIDs as IPNS.
        if (isIpns)
        {
            if (!IsValidIpnsKey(id)) return;
        }
        else
        {
            if (!IsValidCid(id)) return;
        }

        var subPath = string.IsNullOrWhiteSpace(subPathRaw) || subPathRaw == "/"
            ? null
            : subPathRaw.TrimEnd('/');

        if (!string.IsNullOrEmpty(subPath) && !TryNormalizeAndEncodeSubPath(subPath, out _))
            return;

        var key = (isIpns ? "ipns:" : "ipfs:") + id + (subPath ?? "");
        if (!seen.Add(key)) return;

        string? suggested = ExtractFilenameFromQuery(queryRaw);
        if (string.IsNullOrWhiteSpace(suggested) && !string.IsNullOrWhiteSpace(subPath))
        {
            var seg = subPath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (!string.IsNullOrWhiteSpace(seg))
                suggested = SanitizeFileName(DecodeUriRepeated(seg));
        }

        results.Add(new ParsedCidItem(id, subPath, suggested, isIpns));
    }

    private static string? ExtractFilenameFromQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            var k = DecodeUriRepeated(pair[..idx]).Trim();
            if (k.Equals("filename", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("name", StringComparison.OrdinalIgnoreCase))
            {
                var v = DecodeUriRepeated(pair[(idx + 1)..]).Trim();
                var clean = SanitizeFileName(v);
                if (!string.IsNullOrEmpty(clean)) return clean;
            }
        }
        return null;
    }

    /// <summary>
    /// Handles double-encoded filenames commonly emitted by Kubo IPFS directory listings (e.g. %25EF%25BC%2588).
    /// </summary>
    public static string DecodeUriRepeated(string? raw, int maxRounds = 3)
    {
        var current = raw ?? string.Empty;
        for (int i = 0; i < maxRounds; i++)
        {
            if (!current.Contains('%')) break;
            try
            {
                var next = Uri.UnescapeDataString(current);
                if (next == current) break;
                current = next;
            }
            catch
            {
                break;
            }
        }
        return current;
    }

    /// <summary>
    /// Validates an IPFS/IPNS subPath segment-by-segment, rejecting path traversal ("..", ".", backslashes,
    /// control chars, or percent-encoded equivalents), and returns a clean per-segment URI-encoded path.
    /// </summary>
    public static string NormalizeAndEncodeSubPath(string? subPath)
    {
        if (!TryNormalizeAndEncodeSubPath(subPath, out var encoded))
            throw new InvalidOperationException("非法的子路径：检测到路径穿越（..）或非法字符，已拒绝请求");
        return encoded;
    }

    public static bool TryNormalizeAndEncodeSubPath(string? subPath, out string encodedPath)
    {
        encodedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(subPath))
            return true;

        if (subPath.Contains('\\') || subPath.Any(c => c < 0x20 || c == 0x7f))
            return false;

        var rawSegments = subPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Length == 0)
            return true;

        var encodedSegments = new List<string>(rawSegments.Length);
        foreach (var rawSeg in rawSegments)
        {
            var decodedRepeated = DecodeUriRepeated(rawSeg);
            if (IsUnsafePathSegment(rawSeg) || IsUnsafePathSegment(decodedRepeated))
                return false;

            string logicalSeg;
            if (rawSeg.Contains('%'))
            {
                try
                {
                    var singleDecoded = Uri.UnescapeDataString(rawSeg);
                    if (IsUnsafePathSegment(singleDecoded))
                        return false;
                    logicalSeg = singleDecoded;
                }
                catch
                {
                    logicalSeg = rawSeg;
                }
            }
            else
            {
                logicalSeg = rawSeg;
            }

            encodedSegments.Add(Uri.EscapeDataString(logicalSeg));
        }

        encodedPath = "/" + string.Join("/", encodedSegments);
        return true;
    }

    private static bool IsUnsafePathSegment(string seg)
    {
        if (seg is "." or "..") return true;
        if (seg.Contains('/') || seg.Contains('\\') || seg.Contains('\0')) return true;
        if (seg.Any(c => c < 0x20 || c == 0x7f)) return true;
        return false;
    }

    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var clean = Regex.Replace(name.Trim(), @"\.\.+", ".");
        clean = Regex.Replace(clean, @"[\\/:*?""<>|\x00-\x1f\x7f]", "_").Trim(' ', '.');
        // Windows 保留设备名（CON、NUL、COM1…）无法作为文件名创建
        if (Regex.IsMatch(clean, @"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)", RegexOptions.IgnoreCase))
            clean = "_" + clean;
        const int maxLen = 180;
        if (clean.Length <= maxLen) return clean;
        var lastDot = clean.LastIndexOf('.');
        if (lastDot > 0 && clean.Length - lastDot <= 16)
        {
            var ext = clean[lastDot..];
            var stemMax = maxLen - ext.Length;
            if (stemMax > 0)
                return clean[..stemMax].TrimEnd(' ', '.') + ext;
        }
        return clean[..maxLen];
    }
}
