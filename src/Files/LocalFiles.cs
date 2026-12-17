namespace Zhiyu;

public record FileEntry(string Name, string Path, bool Folder, long Size, DateTime Modified);

/// <summary>Local desktop operations only. The caller supplies a configured source, never a client-supplied root.</summary>
public static class LocalFiles
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    private static UnauthorizedAccessException Denied() => new("路径不在已启用的文档源范围内，或文件类型不受支持。");

    private static bool Supported(string name) => Path.GetExtension(name).ToLowerInvariant()
        is ".md" or ".csv" or ".txt" or ".docx" or ".xlsx";

    private static bool Valid(string name) => name.Length != 0 && !name.EndsWith(' ') && !name.EndsWith('.') &&
        !name.StartsWith("~$", StringComparison.Ordinal) && !name.StartsWith(".~lock.", StringComparison.OrdinalIgnoreCase) &&
        name.IndexOfAny(Invalid) < 0 && !name.Contains(':');

    // Verify every existing ancestor from the volume root, including ancestors of the selected source.
    // Short names containing '~' are accepted only when they are the actual enumerated name.
    internal static FileAttributes CheckAbsolute(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\")) throw Denied();
        var root = Path.GetPathRoot(path)!;
        var current = root;
        var attributes = File.GetAttributes(root);
        foreach (var segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Valid(segment)) throw Denied();
            if (segment.Contains('~') && OperatingSystem.IsWindows() &&
                !Directory.EnumerateFileSystemEntries(current, segment).Any(entry =>
                    Path.GetFileName(entry).Equals(segment, StringComparison.OrdinalIgnoreCase))) throw Denied();
            current = Path.Combine(current, segment);
            attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw Denied();
        }
        return attributes;
    }

    private static string Root(Source source, out bool directory)
    {
        if (!source.Enabled || !Path.IsPathFullyQualified(source.Path)) throw Denied();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Path));
        directory = CheckAbsolute(root).HasFlag(FileAttributes.Directory);
        return root;
    }

    private static string Child(string root, string[] ignore, string relative, bool directory)
    {
        if (relative.Length == 0 && directory) return root;
        var result = root;
        var path = "";
        foreach (var part in relative.Replace('\\', '/').Split('/'))
        {
            if (!Valid(part)) throw Denied();
            path = path.Length == 0 ? part : path + "/" + part;
            if (Catalog.IsIgnored(path, ignore)) throw Denied();
            result = Path.Combine(result, part);
        }
        if (!directory && !Supported(result)) throw Denied();
        if (CheckAbsolute(result).HasFlag(FileAttributes.Directory) != directory) throw Denied();
        return result;
    }

    public static string DirectoryPath(Source source, string[] ignore, string relative)
    {
        string root = Root(source, out bool folder);
        if (!folder) throw Denied();
        return Child(root, ignore, relative, true);
    }

    public static string Resolve(Source source, string[] ignore, string relative)
    {
        var root = Root(source, out bool folder);
        if (folder) return Child(root, ignore, relative, false);
        var name = Path.GetFileName(root);
        if (!Supported(name) || Catalog.IsIgnored(name, ignore) ||
            (relative.Length != 0 && !name.Equals(relative, StringComparison.OrdinalIgnoreCase))) throw Denied();
        return root;
    }

    public static IReadOnlyList<FileEntry> List(Source source, string[] ignore, string relative, string query,
        CancellationToken cancellation = default, bool sorted = true)
    {
        cancellation.ThrowIfCancellationRequested();
        string root = Root(source, out bool folder);
        query = query.Trim();
        bool Matches(string name) => name.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (!folder)
        {
            var file = new FileInfo(Resolve(source, ignore, relative));
            return Matches(file.Name) ? [new(file.Name, file.Name, false, file.Length, file.LastWriteTime)] : [];
        }

        var results = new List<FileEntry>();
        var pending = new Stack<string>();
        var start = Child(root, ignore, relative, true);
        pending.Push(start);
        while (pending.TryPop(out string? current))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                CheckAbsolute(current);
                foreach (var item in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!Valid(item.Name) || item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    string path = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
                    if (Catalog.IsIgnored(path, ignore)) continue;
                    if (item is DirectoryInfo)
                    {
                        if (query.Length == 0) results.Add(new(item.Name, path, true, 0, item.LastWriteTime));
                        else pending.Push(item.FullName);
                    }
                    else if (item is FileInfo file && Supported(file.Name) && Matches(file.Name))
                        results.Add(new(file.Name, path, false, file.Length, file.LastWriteTime));
                }
            }
            catch (Exception e) when (current != start && e is IOException or UnauthorizedAccessException)
            {
                // Inaccessible or removed subtrees must not hide results from sibling directories.
            }
        }
        if (!sorted) return results;
        return results.OrderByDescending(item => item.Folder)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
