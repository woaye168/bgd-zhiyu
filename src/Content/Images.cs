namespace Zhiyu;

public sealed partial class Catalog
{
    // 仅授权源目录内的普通图片。单文件和独立首页不能授予其父目录的读取权限。
    public (byte[] Data, string Mime)? Image(string docId, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(docId) || !_snapshot.Entries.TryGetValue(docId, out var entry) ||
            string.IsNullOrWhiteSpace(relativePath) ||
            Path.IsPathRooted(relativePath) || relativePath.Contains(':')) return null;
        if (entry.Document.Path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            return entry.Pictures?.TryGetValue(relativePath, out var image) == true ? image : null;
        if (entry.SourceRoot is not { } root) return null;
        try
        {
            var full = Path.GetFullPath(relativePath, Path.GetDirectoryName(entry.FullPath)!);
            string? mime = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".avif" => "image/avif",
                ".bmp" => "image/bmp",
                ".ico" => "image/x-icon",
                _ => null
            };
            if (mime is null) return null;
            var relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal)) return null;
            if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return null;
            var current = root;
            foreach (var part in relative.Split('/'))
            {
                if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.')) return null;
                current = Path.Combine(current, part);
                if (Ignored(Path.GetRelativePath(root, current).Replace('\\', '/'), part, _ignore) ||
                    File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return null;
            }
            return (File.ReadAllBytes(current), mime);
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }
}
