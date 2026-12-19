using System.Text;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class CidParserTests
{
    private const string ValidCidV0 = "QmR7GSQM93Cx5eAg6a6yRzNde1FQv7uL6X1o4k7zrJa3LX";
    private const string ValidCidV1 = "bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi";
    private const string ValidIpnsKey = "k51qzi5uqu5dlvj2baxnqndepeb86cbk3ng7n3i46uzyxzyqj2xjonzllnv0v8";

    [Theory]
    [InlineData(ValidCidV0, true)]
    [InlineData(ValidCidV1, true)]
    [InlineData(ValidIpnsKey, true)]
    [InlineData("QmShort", false)]
    [InlineData("not-a-cid", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidCid_ValidatesFormats(string? input, bool expected)
    {
        Assert.Equal(expected, CidParser.IsValidCid(input));
    }

    [Fact]
    public void ParseMany_SupportsMultipleFormatsAndDeduplicates()
    {
        var text = string.Join("\n", new[]
        {
            ValidCidV0,
            $"https://ipfs.io/ipfs/{ValidCidV1}/video/sample%20clip.mp4",
            $"ipfs://{ValidCidV1}?filename=custom%2520name.zip",
            $"/ipns/{ValidIpnsKey}/docs/readme.md",
            $"https://{ValidCidV1}.ipfs.dweb.link/folder/pic.png",
            ValidCidV0
        });

        var items = CidParser.ParseMany(text);
        Assert.Equal(5, items.Count);
        Assert.Contains(items, i => i.Cid == ValidCidV0 && !i.IsIpns);
        Assert.Contains(items, i => i.Cid == ValidCidV1 && i.SubPath == "/video/sample%20clip.mp4" && i.SuggestedName == "sample clip.mp4");
        Assert.Contains(items, i => i.Cid == ValidCidV1 && i.SuggestedName == "custom name.zip");
        Assert.Contains(items, i => i.Cid == ValidIpnsKey && i.IsIpns && i.SuggestedName == "readme.md");
        Assert.Contains(items, i => i.Cid == ValidCidV1 && i.SubPath == "/folder/pic.png");
    }

    [Theory]
    [InlineData("/dir/file name.mp4", "/dir/file%20name.mp4")]
    [InlineData("/中文目录/归档 #1.zip", "/%E4%B8%AD%E6%96%87%E7%9B%AE%E5%BD%95/%E5%BD%92%E6%A1%A3%20%231.zip")]
    [InlineData("/already%20encoded/a+b.txt", "/already%20encoded/a%2Bb.txt")]
    [InlineData("", "")]
    [InlineData("/", "")]
    public void NormalizeAndEncodeSubPath_EncodesEachSegment(string raw, string expected)
    {
        Assert.Equal(expected, CidParser.NormalizeAndEncodeSubPath(raw));
    }

    [Theory]
    [InlineData("/../secret")]
    [InlineData("/a/../../etc/passwd")]
    [InlineData("/%2e%2e/secret")]
    [InlineData("/%252e%252e/secret")]
    [InlineData("/./current")]
    [InlineData("/foo\\bar")]
    [InlineData("/bad%5csegment")]
    [InlineData("/null%00byte")]
    [InlineData("/a/b\x01c")]
    public void NormalizeAndEncodeSubPath_RejectsTraversalAndIllegalChars(string malicious)
    {
        Assert.False(CidParser.TryNormalizeAndEncodeSubPath(malicious, out _));
        Assert.Throws<InvalidOperationException>(() => CidParser.NormalizeAndEncodeSubPath(malicious));
    }

    [Fact]
    public void ParseMany_RejectsTraversalInSubPath()
    {
        var items = CidParser.ParseMany($"https://gw.example/ipfs/{ValidCidV1}/a/../../etc/passwd");
        Assert.Empty(items);
    }

    [Theory]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("nul", "_nul")]
    [InlineData("a/b:c*d?e\"f<g>h|i", "a_b_c_d_e_f_g_h_i")]
    [InlineData("...foo..bar...", "foo.bar")]
    public void SanitizeFileName_NeutralizesWindowsReservedAndUnsafeChars(string raw, string expected)
    {
        Assert.Equal(expected, CidParser.SanitizeFileName(raw));
    }

    [Fact]
    public void SanitizeFileName_LongName_PreservesExtension()
    {
        var longName = new string('a', 210) + ".mp4";
        var cleaned = CidParser.SanitizeFileName(longName);
        Assert.True(cleaned.Length <= 180);
        Assert.EndsWith(".mp4", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void Fuzz_ParseManyAndSubPath_NeverThrowsUnhandledExceptions()
    {
        var rng = new Random(20261121);
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789/:.?&#%\\ \r\n\t_-[]()@!+=\0\x07";

        for (var i = 0; i < 300; i++)
        {
            var len = rng.Next(0, 260);
            var sb = new StringBuilder(len);
            for (var j = 0; j < len; j++)
                sb.Append(alphabet[rng.Next(alphabet.Length)]);

            if (i % 5 == 0)
                sb.Append("/ipfs/").Append(ValidCidV1).Append('/').Append(alphabet[rng.Next(alphabet.Length)]);

            var input = sb.ToString();
            var parsed = CidParser.ParseMany(input);
            Assert.NotNull(parsed);
            foreach (var item in parsed)
            {
                Assert.True(CidParser.IsValidCid(item.Cid) || CidParser.IsValidIpnsKey(item.Cid));
                if (!string.IsNullOrEmpty(item.SubPath))
                    Assert.True(CidParser.TryNormalizeAndEncodeSubPath(item.SubPath, out _));
            }

            _ = CidParser.SanitizeFileName(input);
            _ = CidParser.DecodeUriRepeated(input);
        }
    }
}
