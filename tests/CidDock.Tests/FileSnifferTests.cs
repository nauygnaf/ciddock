using System.IO;
using System.Text;
using CidDock.Core;
using Xunit;

namespace CidDock.Tests;

public sealed class FileSnifferTests
{
    [Fact]
    public void SniffExtension_RecognizesCommonMagicBytes()
    {
        Assert.Equal(".png", FileSniffer.SniffExtension(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.Equal(".jpg", FileSniffer.SniffExtension(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
        Assert.Equal(".pdf", FileSniffer.SniffExtension(Encoding.ASCII.GetBytes("%PDF-1.7")));
        Assert.Equal(".zip", FileSniffer.SniffExtension(new byte[] { 0x50, 0x4B, 0x03, 0x04 }));
        Assert.Equal(".7z", FileSniffer.SniffExtension(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }));
        Assert.Equal(".gz", FileSniffer.SniffExtension(new byte[] { 0x1F, 0x8B, 0x08, 0x00 }));
        Assert.Equal(".mp4", FileSniffer.SniffExtension(new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m' }));
        Assert.Equal(".mov", FileSniffer.SniffExtension(new byte[] { 0, 0, 0, 0x14, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'q', (byte)'t', (byte)' ', (byte)' ' }));
        Assert.Equal(".webp", FileSniffer.SniffExtension(Encoding.ASCII.GetBytes("RIFF\x00\x00\x00\x00WEBP")));
        Assert.Equal(".webm", FileSniffer.SniffExtension(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, (byte)'w', (byte)'e', (byte)'b', (byte)'m' }));
        Assert.Equal(".mkv", FileSniffer.SniffExtension(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x01, 0x02, 0x03, 0x04 }));
        Assert.Equal(string.Empty, FileSniffer.SniffExtension(new byte[] { 0x01, 0x02 }));
    }

    [Theory]
    [InlineData("video/mp4; charset=utf-8", ".mp4")]
    [InlineData("application/pdf", ".pdf")]
    [InlineData("image/webp", ".webp")]
    [InlineData("application/octet-stream", "")]
    [InlineData(null, "")]
    public void ExtensionFromContentType_MapsExpectedExtensions(string? ct, string expected)
    {
        Assert.Equal(expected, FileSniffer.ExtensionFromContentType(ct));
    }

    [Fact]
    public void EnsureExtension_AppendsSniffedExtensionAndAvoidsCollision()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ciddock-sniffer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var rawPath = Path.Combine(dir, "sample");
            File.WriteAllBytes(rawPath, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            File.WriteAllBytes(rawPath + ".png", new byte[] { 1, 2, 3 });

            var moved = FileSniffer.EnsureExtension(rawPath);
            Assert.EndsWith("sample (1).png", moved, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(moved));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
