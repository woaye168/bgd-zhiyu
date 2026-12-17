using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace Zhiyu;

public record Source(string Id, string Name, string Path, bool Enabled = true);
public record Doc(string Id, string SourceId, string Path, string Title, string Text);

/// <summary>每个站点持有自己的快照。读者只看到一次完整扫描的结果。</summary>
public sealed partial class Catalog : IDisposable
{
    private sealed record Entry(Doc Document, string FullPath, string? SourceRoot,
        long Size, DateTime Modified, Section[] Sections);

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
        _ignore = ignore.Select(p => p.Trim().Replace('\\', '/').Trim('/'))
            .Where(p => p.Length > 0).ToArray();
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
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Gbk.GetString(bytes); }
    }

    private bool Ignored(string relative, string name)
    {
        if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var pattern in _ignore)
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
            if (extension is not (".md" or ".csv")) return;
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
                var text = Decode(File.ReadAllBytes(file.FullName));
                var sections = extension == ".md" ? SectionsOf(text) : [];
                var title = sections.FirstOrDefault()?.Heading;
                if (string.IsNullOrEmpty(title)) title = Path.GetFileNameWithoutExtension(file.Name);
                var doc = new Doc(id, sourceId, relative, title, text);
                next[id] = new(doc, file.FullName, root, size, modified, sections);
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
                            if (Ignored(relative, item.Name)) continue;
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

        var status = $"已索引 {next.Count} 篇文档" + (errors > 0 ? $"，{errors} 项无法读取" : "");
        if (!force && before.Status == status && before.HomeId == homeId && next.Count == before.Entries.Count &&
            next.All(pair => ReferenceEquals(pair.Value, before.Entries.GetValueOrDefault(pair.Key)))) return before;

        var docs = next.Values.Select(entry => entry.Document).OrderBy(d => Array.FindIndex(_sources, s => s.Id == d.SourceId))
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(next, Array.AsReadOnly(docs), homeId, Guid.NewGuid().ToString("N"), status);
    }
}
