using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

[assembly: InternalsVisibleTo("ContentTests")]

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

    private sealed record Part(Dictionary<string, Entry> Entries, int Errors, bool Offline);

    // 一个来源最多保留一次进行中的网络读取。系统的同步文件调用可能等到 SMB 超时才返回。
    private sealed class Slot(Source source)
    {
        public Source Source { get; } = source;
        public Part? Result;
        public Task<Part>? Pending;
        public int Failures, RetryIn;

        public bool Retrying => Failures > 0 && Failures <= RetryTicks.Length;
        public bool Due(bool autoRefresh) => Retrying ? --RetryIn <= 0 : autoRefresh;
    }

    // 每轮 3 秒，连续失败后约在第 15、30、60、120、300 秒重试。显式刷新可随时重新开始。
    private static readonly int[] RetryTicks = [5, 5, 10, 20, 60];
    private static readonly SemaphoreSlim NetworkScans = new(4);
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(3);
    internal Func<string, FileAttributes> Attributes { get; init; } = File.GetAttributes;

    private volatile Snapshot _snapshot = new([], [], "", "", "等待扫描");
    private readonly Source[] _sources;
    private readonly Slot[] _slots;
    private readonly string _home;
    private readonly string[] _ignore;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _lifetime;
    private volatile bool _autoRefresh;
    private volatile bool _recovering;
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
        _home = CanonicalPath(home);
        _ignore = NormalizePatterns(ignore);
        var slots = _sources.Select(s => new Slot(s)).ToList();
        // 普通来源已覆盖的首页沿用原文档的 ID 和图片权限，不再单独读取（尤其是网络盘）。
        if (!string.IsNullOrWhiteSpace(_home) && !_sources.Any(s => CoversHome(s.Path)))
            slots.Add(new(new("__home", "首页", _home)));
        _slots = slots.ToArray();
        _autoRefresh = autoRefresh;
        _lifetime = _stop.Token;
    }

    // Compare both paths using the same separators and dot-segment rules as FileInfo.FullName.
    private static string CanonicalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return path;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (IsFileError(ex)) { return path; }
    }

    private bool CoversHome(string path)
    {
        path = CanonicalPath(path);
        if (_home.Equals(path, StringComparison.OrdinalIgnoreCase)) return !IsIgnored(Path.GetFileName(path), _ignore);
        var root = Path.TrimEndingDirectorySeparator(path);
        if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
        return _home.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !IsIgnored(_home[root.Length..], _ignore);
    }

    public async Task RefreshAsync(bool force, CancellationToken ct)
    {
        await RefreshCoreAsync(force, ct).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _started, 1) == 0) _ = PollAsync();
    }

    public bool AutoRefresh { get => _autoRefresh; set => _autoRefresh = value; }

    private async Task<bool> RefreshCoreAsync(bool force, CancellationToken ct, bool background = false)
    {
        using var link = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime);
        await _gate.WaitAsync(link.Token).ConfigureAwait(false);
        try
        {
            var before = _snapshot;
            var after = await Task.Run(() => ScanAsync(before, force, background, link.Token), link.Token).ConfigureAwait(false);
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
                await Task.Delay(PollInterval, _lifetime).ConfigureAwait(false);
                if (!_autoRefresh && !_recovering) continue;
                if (await RefreshCoreAsync(false, _lifetime, background: true).ConfigureAwait(false) && !_lifetime.IsCancellationRequested)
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

    private static bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return true;
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path)) return false;
        try { return new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown; }
        catch (Exception ex) when (IsFileError(ex)) { return true; }
    }

    private async Task<Part> ScanNetworkAsync(Source source, Part? previous, bool force, Task<Part>? superseded)
    {
        // 强制重建不接收上次尚未完成的结果，也不对同一共享路径发起重叠读取。
        if (superseded != null) await superseded.WaitAsync(_lifetime).ConfigureAwait(false);
        await NetworkScans.WaitAsync(_lifetime).ConfigureAwait(false);
        try { return await Task.Run(() => ScanSource(source, previous, force, _lifetime), _lifetime).ConfigureAwait(false); }
        finally { NetworkScans.Release(); }
    }

    private async Task<Snapshot> ScanAsync(Snapshot before, bool force, bool background, CancellationToken ct)
    {
        bool changed = false;
        void Take(Slot slot, Part result)
        {
            slot.Result = result;
            slot.Failures = result.Offline ? slot.Failures + 1 : 0;
            if (slot.Retrying) slot.RetryIn = RetryTicks[slot.Failures - 1];
            changed = true;
        }

        List<Task<Part>> started = [];
        foreach (var slot in _slots)
        {
            ct.ThrowIfCancellationRequested();
            if (slot.Pending != null && !force) continue;
            if (!background) slot.Failures = 0;
            else if (!slot.Due(_autoRefresh)) continue;

            if (slot.Pending != null || IsNetworkPath(slot.Source.Path))
                started.Add(slot.Pending = ScanNetworkAsync(slot.Source, slot.Result, force, slot.Pending));
            else Take(slot, ScanSource(slot.Source, slot.Result, force, ct));
        }
        // 共享一次很短的等待预算，不逐个等待断线盘。未完成的结果由后续轮询接收。
        if (started.Count > 0)
        {
            try { await Task.WhenAll(started).WaitAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        foreach (var slot in _slots)
        {
            if (slot.Pending is not { IsCompleted: true } completed) continue;
            slot.Pending = null;
            Take(slot, await completed.ConfigureAwait(false));
        }
        _recovering = _slots.Any(s => s.Pending != null || s.Retrying);
        return changed || !background ? Merge(before, force) : before;
    }

    private Part ScanSource(Source source, Part? previous, bool force, CancellationToken ct)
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
                if (!force && previous?.Entries.TryGetValue(id, out var cached) == true && cached.Size == size &&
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
                    if (previous?.Entries.TryGetValue(id, out var failed) == true && failed.Document.Error == error)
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

        bool offline = false;
        void AddSource(string id, string path)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path)) { errors++; return; }
                var full = Path.GetFullPath(path);
                var attr = Attributes(full);
                ct.ThrowIfCancellationRequested();
                if ((attr & FileAttributes.ReparsePoint) != 0) { errors++; return; }
                if (id == "__home" && ((attr & FileAttributes.Directory) != 0 || !full.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
                { errors++; return; }
                if ((attr & FileAttributes.Directory) == 0)
                {
                    AddFile(id, null, new FileInfo(full), Path.GetFileName(full));
                    offline = errors > 0 || next.Values.Any(entry => entry.Size == -1);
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
                    catch (Exception ex) when (IsFileError(ex))
                    {
                        errors++;
                        if (Path.TrimEndingDirectorySeparator(dir.FullName) == Path.TrimEndingDirectorySeparator(full)) offline = true;
                    }
                }
            }
            catch (Exception ex) when (IsFileError(ex)) { errors++; offline = true; }
        }

        AddSource(source.Id, source.Path);
        return new(next, errors, offline);
    }

    private Snapshot Merge(Snapshot before, bool force)
    {
        Dictionary<string, Entry> next = [];
        int errors = 0;
        foreach (var slot in _slots)
        {
            if (slot.Result is not { } part) { errors++; continue; }
            errors += part.Errors;
            foreach (var pair in part.Entries) next[pair.Key] = pair.Value;
        }
        string homeId = "";
        if (!string.IsNullOrWhiteSpace(_home))
        {
            homeId = next.Values.FirstOrDefault(e => e.FullPath.Equals(_home, StringComparison.OrdinalIgnoreCase))?.Document.Id ?? "";
            if (homeId.Length == 0 && errors == 0) errors++;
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
