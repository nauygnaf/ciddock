using System.IO;
using System.Text;

namespace CidDock.Core;

/// <summary>
/// Detects real file extensions from magic bytes or MIME types when IPFS gateways omit filenames.
/// </summary>
public static class FileSniffer
{
    public static string SniffExtensionFromFile(string path)
    {
        try
        {
            var buffer = new byte[256];
            using var fs = File.OpenRead(path);
            var read = fs.Read(buffer, 0, buffer.Length);
            return SniffExtension(buffer.AsSpan(0, read));
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string SniffExtension(ReadOnlySpan<byte> head)
    {
        if (head.Length < 4) return string.Empty;

        // MP4 / MOV / 3GP / M4V (ISO Base Media)
        if (head.Length >= 12 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p')
        {
            var brand = Encoding.ASCII.GetString(head.Slice(8, 4));
            if (brand.Equals("qt  ", StringComparison.OrdinalIgnoreCase)) return ".mov";
            if (brand.StartsWith("3gp", StringComparison.OrdinalIgnoreCase)) return ".3gp";
            if (brand.StartsWith("M4V", StringComparison.OrdinalIgnoreCase)) return ".m4v";
            if (brand.StartsWith("M4A", StringComparison.OrdinalIgnoreCase)) return ".m4a";
            if (brand.StartsWith("avif", StringComparison.OrdinalIgnoreCase)) return ".avif";
            return ".mp4";
        }

        // EBML: WebM / MKV
        if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3)
        {
            var text = Encoding.ASCII.GetString(head);
            return text.Contains("webm", StringComparison.OrdinalIgnoreCase) ? ".webm" : ".mkv";
        }

        // RIFF: AVI / WAV / WEBP
        if (head.Length >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F')
        {
            var kind = Encoding.ASCII.GetString(head.Slice(8, 4));
            if (kind == "AVI ") return ".avi";
            if (kind == "WAVE") return ".wav";
            if (kind == "WEBP") return ".webp";
        }

        // FLV
        if (head[0] == 'F' && head[1] == 'L' && head[2] == 'V') return ".flv";

        // MPEG-TS
        if (head.Length >= 189 && head[0] == 0x47 && head[188] == 0x47) return ".ts";

        // Audio: FLAC / OGG / MP3
        if (head[0] == 'f' && head[1] == 'L' && head[2] == 'a' && head[3] == 'C') return ".flac";
        if (head[0] == 'O' && head[1] == 'g' && head[2] == 'g' && head[3] == 'S') return ".ogg";
        if ((head[0] == 'I' && head[1] == 'D' && head[2] == '3') || (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0))
            return ".mp3";

        // Documents & Images
        if (head.Length >= 5 && head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F' && head[4] == '-')
            return ".pdf";
        if (head.Length >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
            return ".png";
        if (head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
            return ".jpg";
        if (head.Length >= 6 && head[0] == 'G' && head[1] == 'I' && head[2] == 'F' && head[3] == '8')
            return ".gif";

        // Archives
        if (head.Length >= 6 && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C)
            return ".7z";
        if (head[0] == 'R' && head[1] == 'a' && head[2] == 'r' && head[3] == '!')
            return ".rar";
        if (head[0] == 0x1F && head[1] == 0x8B)
            return ".gz";
        if (head[0] == 'P' && head[1] == 'K' && (head[2] == 0x03 || head[2] == 0x05 || head[2] == 0x07))
            return ".zip";
        if (head[0] == 0x00 && head[1] == 0x61 && head[2] == 0x73 && head[3] == 0x6D)
            return ".wasm";

        return string.Empty;
    }

    public static string ExtensionFromContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return string.Empty;
        var mime = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return mime switch
        {
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            "video/x-matroska" => ".mkv",
            "video/quicktime" => ".mov",
            "video/x-msvideo" => ".avi",
            "audio/mpeg" => ".mp3",
            "audio/flac" => ".flac",
            "audio/wav" => ".wav",
            "audio/ogg" => ".ogg",
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/svg+xml" => ".svg",
            "application/pdf" => ".pdf",
            "application/zip" => ".zip",
            "application/x-7z-compressed" => ".7z",
            "application/vnd.rar" => ".rar",
            "application/gzip" => ".gz",
            "application/json" => ".json",
            "text/plain" => ".txt",
            "text/markdown" => ".md",
            _ => string.Empty
        };
    }

    public static string EnsureExtension(string filePath, string? contentTypeHint = null)
    {
        if (!string.IsNullOrEmpty(Path.GetExtension(filePath)))
            return filePath;

        var ext = SniffExtensionFromFile(filePath);
        if (string.IsNullOrEmpty(ext))
            ext = ExtensionFromContentType(contentTypeHint);
        if (string.IsNullOrEmpty(ext))
            return filePath;

        try
        {
            var newPath = UniquePath(filePath + ext);
            File.Move(filePath, newPath);
            return newPath;
        }
        catch
        {
            return filePath;
        }
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var idx = 1;
        while (true)
        {
            var candidate = Path.Combine(dir, $"{name} ({idx}){ext}");
            if (!File.Exists(candidate)) return candidate;
            idx++;
        }
    }
}
