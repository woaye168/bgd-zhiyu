using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace Zhiyu;

public record Source(string Id, string Name, string Path, bool Enabled = true);
public record Doc(string Id, string SourceId, string Path, string Title, string Text,
    string Error = "", Sheet[]? Sheets = null);
public record Sheet(string Name, SheetRow[] Rows);
public record SheetRow(int Number, string[] Cells);

/// <summary>每个站点持有自己的快照。读者只看到一次完整扫描的结果。</summary>
public sealed partial class Catalog : IDisposable
{
    private sealed record Entry(Doc Document, string FullPath, string? SourceRoot,
        long Size, DateTime Modified, Section[] Sections,
        Dictionary<string, (byte[] Data, string Mime)>? Pictures = null);

    private sealed record Snapshot(Dictionary<string, Entry> Entries, IReadOnlyList<Doc> Docs,
        string HomeId, string Revision, string Status);

    private volatile Snapshot _snapshot = new([], [], "", "", "等待扫描");
    private readonly Source[] _sources;
    private readonly string _home;
    private readonly string[] _ignore;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _lifetime;
    private volatile bool _autoRefresh;
    private int _started;
    private int _disposed;

    /// <summary>仅在后台检测到变更时通知，主动刷新由调用者自行处理。</summary>
    public event Action? Changed;
    public string Status => _snapshot.Status;
    public string Revision => _snapshot.Revision;
    public string HomeId => _snapshot.HomeId;
    public IReadOnlyList<Doc> Docs => _snapshot.Docs;

    public Catalog(IReadOnlyList<Source> sources, string home, string[] ignore, bool autoRefresh)
    {
        _sources = sources.Where(s => s.Enabled).ToArray();
        _home = home;
        _ignore = NormalizePatterns(ignore);
        _autoRefresh = autoRefresh;
        _lifetime = _stop.Token;
    }

    public async Task RefreshAsync(bool force, CancellationToken ct)
    {
        await RefreshCoreAsync(force, ct).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _started, 1) == 0) _ = PollAsync();
    }

    public bool AutoRefresh { get => _autoRefresh; set => _autoRefresh = value; }

    private async Task<bool> RefreshCoreAsync(bool force, CancellationToken ct)
    {
        using var link = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime);
        await _gate.WaitAsync(link.Token).ConfigureAwait(false);
        try
        {
            var before = _snapshot;
            var after = await Task.Run(() => Scan(before, force, link.Token), link.Token).ConfigureAwait(false);
            link.Token.ThrowIfCancellationRequested();
            _snapshot = after;
            return before.Revision != after.Revision;
        }
        finally { _gate.Release(); }
    }

    private async Task PollAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), _lifetime).ConfigureAwait(false);
                if (!_autoRefresh) continue;
                if (await RefreshCoreAsync(false, _lifetime).ConfigureAwait(false) && !_lifetime.IsCancellationRequested)
                    Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _stop.Dispose();
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Encoding Gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!;

    private static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Gbk.GetString(bytes); }
    }

    private static string[] NormalizePatterns(string[] rules) => rules
        .Select(p => p.Trim().Replace('\\', '/').Trim('/')).Where(p => p.Length > 0).ToArray();

    public static bool IsIgnored(string relative, string[] patterns)
    {
        var rules = NormalizePatterns(patterns);
        string path = "";
        foreach (var name in relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = path.Length == 0 ? name : $"{path}/{name}";
            if (Ignored(path, name, rules)) return true;
        }
        return false;
    }

    private static bool Ignored(string relative, string name, string[] rules)
    {
        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) || name.StartsWith("~$", StringComparison.Ordinal)) return true;
        foreach (var pattern in rules)
        {
            var value = pattern.Contains('/') ? relative : name;
            if (FileSystemName.MatchesSimpleExpression(pattern, value, true)) return true;
            if (pattern.StartsWith("**/", StringComparison.Ordinal) &&
                FileSystemName.MatchesSimpleExpression(pattern.AsSpan(3), relative, true)) return true;
        }
        return false;
    }

    private Snapshot Scan(Snapshot before, bool force, CancellationToken ct)
    {
        Dictionary<string, Entry> next = [];
        int errors = 0;

        void AddFile(string sourceId, string? root, FileInfo file, string relative)
        {
            ct.ThrowIfCancellationRequested();
            var extension = file.Extension.ToLowerInvariant();
            if (extension is not (".md" or ".csv" or ".txt" or ".xlsx" or ".docx") ||
                file.Name.StartsWith("~$", StringComparison.Ordinal) ||
                root == null && sourceId != "__home" && Ignored(relative, file.Name, _ignore)) return;
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sourceId + "\0" + relative)))[..32];
            try
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return;
                var size = file.Length;
                var modified = file.LastWriteTimeUtc;
                if (!force && before.Entries.TryGetValue(id, out var cached) && cached.Size == size &&
                    cached.Modified == modified && cached.FullPath == file.FullName)
                {
                    next[id] = cached;
                    return;
                }
                var doc = new Doc(id, sourceId, relative, Path.GetFileNameWithoutExtension(file.Name), "");
                Dictionary<string, (byte[] Data, string Mime)>? pictures = null;
                try
                {
                    var bytes = ReadSnapshot(file.FullName, extension is ".docx" or ".xlsx");
                    if (extension is ".docx" or ".xlsx")
                    {
                        using var office = new OfficePackage(bytes, ct);
                        if (extension == ".docx")
                        {
                            doc = doc with { Text = office.Word() };
                            pictures = office.Pictures;
                        }
                        else
                        {
                            var sheets = office.Workbook();
                            doc = doc with { Sheets = sheets, Text = OfficePackage.IndexText(sheets) };
                        }
                    }
                    else doc = doc with { Text = Decode(bytes) };
                }
                catch (OfficeLimitException ex) { doc = doc with { Error = ex.Message }; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 文件被外部程序独占时保留可见入口。时间戳可能不变，下一轮仍要重试。
                    const string error = "暂时无法读取，文件可能被独占或无访问权限。关闭占用程序后请刷新。";
                    if (before.Entries.TryGetValue(id, out var failed) && failed.Document.Error == error)
                    {
                        next[id] = failed;
                        return;
                    }
                    doc = doc with { Error = error };
                    size = -1;
                }
                catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or
                    ArgumentException or FormatException or OverflowException or NotSupportedException or InvalidOperationException)
                {
                    doc = doc with { Error = "文件损坏、已加密或格式不受支持。请在 Office 中打开后另存为未加密文件。" };
                }
                var sections = extension is ".md" or ".docx" ? SectionsOf(doc.Text) : [];
                if (sections.FirstOrDefault()?.Heading is { Length: > 0 } title) doc = doc with { Title = title };
                next[id] = new(doc, file.FullName, root, size, modified, sections, pictures);
            }
            catch (Exception ex) when (IsFileError(ex)) { errors++; }
        }

        void AddSource(string id, string path)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path)) { errors++; return; }
                var full = Path.GetFullPath(path);
                var attr = File.GetAttributes(full);
                if ((attr & FileAttributes.ReparsePoint) != 0) { errors++; return; }
                if ((attr & FileAttributes.Directory) == 0)
                {
                    AddFile(id, null, new FileInfo(full), Path.GetFileName(full));
                    return;
                }

                Stack<DirectoryInfo> pending = new();
                pending.Push(new DirectoryInfo(full));
                while (pending.TryPop(out var dir))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        foreach (var item in dir.EnumerateFileSystemInfos())
                        {
                            ct.ThrowIfCancellationRequested();
                            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            var relative = Path.GetRelativePath(full, item.FullName).Replace('\\', '/');
                            if (Ignored(relative, item.Name, _ignore)) continue;
                            if (item is DirectoryInfo child) pending.Push(child);
                            else if (item is FileInfo file) AddFile(id, full, file, relative);
                        }
                    }
                    catch (Exception ex) when (IsFileError(ex)) { errors++; }
                }
            }
            catch (Exception ex) when (IsFileError(ex)) { errors++; }
        }

        foreach (var source in _sources) AddSource(source.Id, source.Path);
        string homeId = "";
        if (!string.IsNullOrWhiteSpace(_home))
        {
            try
            {
                if (Path.IsPathFullyQualified(_home) && _home.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && File.Exists(_home))
                {
                    var full = Path.GetFullPath(_home);
                    var entry = next.Values.FirstOrDefault(e => e.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase));
                    if (entry is null)
                    {
                        AddFile("__home", null, new FileInfo(full), Path.GetFileName(full));
                        entry = next.Values.FirstOrDefault(e => e.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase));
                    }
                    homeId = entry?.Document.Id ?? "";
                }
                if (homeId.Length == 0) errors++;
            }
            catch (Exception ex) when (IsFileError(ex)) { errors++; }
        }

        int failed = next.Values.Count(e => e.Document.Error.Length > 0);
        errors += failed;
        var status = $"已索引 {next.Count - failed} 篇文档" + (errors > 0 ? $"，{errors} 项无法读取" : "");
        if (!force && before.Status == status && before.HomeId == homeId && next.Count == before.Entries.Count &&
            next.All(pair => ReferenceEquals(pair.Value, before.Entries.GetValueOrDefault(pair.Key)))) return before;

        var docs = next.Values.Select(entry => entry.Document).OrderBy(d => Array.FindIndex(_sources, s => s.Id == d.SourceId))
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(next, Array.AsReadOnly(docs), homeId, Guid.NewGuid().ToString("N"), status);
    }

    // 只在复制快照时持有文件句柄，允许 Excel、Word 保存和替换源文件。
    private static byte[] ReadSnapshot(string path, bool office)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long size = stream.Length;
        if (office && size > 64L * 1024 * 1024) throw new OfficeLimitException("Office 文件超过 64 MB 读取上限。");
        if (size > 256L * 1024 * 1024) throw new OfficeLimitException("文本文件超过 256 MB 读取上限。");
        var bytes = new byte[checked((int)size)];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
