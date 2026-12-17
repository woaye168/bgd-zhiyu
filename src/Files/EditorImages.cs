using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Zhiyu;

/// <summary>Loads a relative Markdown image from a bound local folder. No file system URLs reach the editor.</summary>
public static class EditorImages
{
    private const int Limit = 10 * 1024 * 1024;
    private static UnauthorizedAccessException Denied() => new("图片必须位于当前 Markdown 所属的已启用本地文档源目录内，且不能是链接或被忽略的文件。");

    public static string Read(Source source, string[] ignore, string markdownPath, string relative)
    {
        try
        {
            if (!source.Enabled || string.IsNullOrWhiteSpace(relative) || string.IsNullOrWhiteSpace(markdownPath) ||
                source.Path.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal) ||
                !Path.IsPathFullyQualified(source.Path)) throw Denied();
            if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(source.Path)!).DriveType == DriveType.Network)
                throw Denied();

            var root = LocalFiles.DirectoryPath(source, ignore, "");
            if (Path.IsPathFullyQualified(markdownPath)) markdownPath = Path.GetRelativePath(root, markdownPath);
            if (!Path.GetExtension(markdownPath).Equals(".md", StringComparison.OrdinalIgnoreCase)) throw Denied();
            var document = LocalFiles.Resolve(source, ignore, markdownPath);
            var path = ResolveImage(root, ignore, document, relative);

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            // Check the opened object as well as each path component in case a directory was swapped.
            if (OperatingSystem.IsWindows()) VerifyOpenedPath(stream.SafeFileHandle, path);
            if (stream.Length > Limit) throw new InvalidDataException("图片超过 10 MiB，无法预览。");
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            string mime = Mime(Path.GetExtension(path).ToLowerInvariant(), bytes);
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (Exception e) when (e is ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Denied();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException("找不到图片或原始文档，请检查相对路径。");
        }
        catch (IOException) { throw new IOException("无法读取图片，请检查文件是否被占用。"); }
    }

    private static string ResolveImage(string root, string[] ignore, string document, string relative)
    {
        // Strip the URL suffix before decoding so escaped '#' in a file name is retained.
        int suffix = relative.AsSpan().IndexOfAny('?', '#');
        var link = Uri.UnescapeDataString(suffix < 0 ? relative : relative[..suffix]).Replace('\\', '/');
        if (link.StartsWith('/') || link.Contains(':') || link.Any(char.IsControl)) throw Denied();
        var parent = Path.GetDirectoryName(document)!;
        foreach (var part in link.Split('/'))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parent == root || !LocalFiles.CheckAbsolute(parent).HasFlag(FileAttributes.Directory)) throw Denied();
                parent = Path.GetDirectoryName(parent) ?? throw Denied();
                continue;
            }
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw Denied();
            parent = Path.Combine(parent, part);
            if (Catalog.IsIgnored(Path.GetRelativePath(root, parent), ignore)) throw Denied();
        }
        if (Path.GetExtension(parent).ToLowerInvariant() is not (".png" or ".jpeg" or ".jpg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".avif"))
            throw new InvalidDataException("仅可预览 PNG、JPEG、GIF、BMP、WebP、ICO 和 AVIF 图片。");
        if (LocalFiles.CheckAbsolute(parent).HasFlag(FileAttributes.Directory)) throw Denied();
        return parent;
    }

    private static string Mime(string ext, ReadOnlySpan<byte> data) => ext switch
    {
        ".png" when data.StartsWith<byte>([0x89, 80, 78, 71, 13, 10, 26, 10]) => "image/png",
        ".jpg" or ".jpeg" when data.StartsWith<byte>([0xff, 0xd8, 0xff]) => "image/jpeg",
        ".gif" when data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8) => "image/gif",
        ".bmp" when data.Length >= 26 && data.StartsWith("BM"u8) => "image/bmp",
        ".webp" when data.Length >= 16 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBPVP8"u8) => "image/webp",
        ".ico" when data.Length >= 22 && data.StartsWith<byte>([0, 0, 1, 0]) => "image/x-icon",
        ".avif" when data.Length >= 16 && (data[4..].StartsWith("ftypavif"u8) || data[4..].StartsWith("ftypavis"u8)) => "image/avif",
        _ => throw new InvalidDataException("图片签名与文件扩展名不匹配，无法预览。")
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    private static void VerifyOpenedPath(SafeFileHandle handle, string path)
    {
        var actual = new StringBuilder(path.Length + 5);
        var length = GetFinalPathNameByHandleW(handle, actual, (uint)actual.Capacity, 0);
        if (length == 0 || length >= actual.Capacity || !actual.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase))
            throw Denied();
    }
}
