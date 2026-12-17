using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zhiyu;

public record AiDoc(string Id, string Title, string Text, string Path = "", string SourceId = "", string SourceName = "")
{
    public bool IsCsv => Path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
}

public sealed partial class AiService : IDisposable
{
    private sealed record Passage(string Id, string Title, string Anchor, string Text)
    {
        public float[]? Vector;
        public string Input => Title + "\n" + Text;
    }

    private readonly string _cacheDir;
    private readonly BgeModel? _embedding, _reranker;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _indexing;
    private volatile Passage[] _passages = [];
    private volatile AiDoc[] _docs = [];
    private bool _indexComplete;
    private volatile string _status = "等待索引";
    private readonly bool _invalidConfig;
    private readonly string? _key;
    private readonly Uri? _endpoint;
    public string[] Models { get; } = [];
    public bool Enabled => _chatIssue.Length == 0;
    private readonly string _chatIssue = "AI 配置无法读取，请检查文件格式和权限";
    public string ChatStatus => Enabled ? $"问答已配置 · {Models[0]}" : _chatIssue;
    public string Status => _invalidConfig ? "请检查 ai.json · " + _status : _status;

    public static void EnsureConfig(string configPath)
    {
        if (File.Exists(configPath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(configPath))!);
        using var stream = File.Open(configPath, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, new Config(), Json);
    }

    public AiService(string configPath, string cacheDir)
    {
        _cacheDir = cacheDir;
        try
        {
            var config = LoadConfig(configPath);
            _key = EffectiveKey(config);
            Models = config.Models;
            _chatIssue = ChatIssue(config, _key);
            if (Enabled) _endpoint = new Uri(config.BaseUrl + "/chat/completions");
            _embedding = BgeModel.Acquire(config.EmbeddingDir);
            _reranker = BgeModel.Acquire(config.RerankerDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _invalidConfig = true;
        }
    }

    public bool AdoptIndex(AiService previous)
    {
        if (!string.Equals(Path.GetFullPath(_cacheDir), Path.GetFullPath(previous._cacheDir), StringComparison.OrdinalIgnoreCase)
            || _embedding?.Version != previous._embedding?.Version) return false;
        AiDoc[] docs;
        Passage[] passages;
        lock (previous._gate)
        {
            if (!previous._indexComplete) return false;
            docs = previous._docs;
            passages = previous._passages;
        }
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested || _indexing != null || _indexComplete) return false;
            _docs = docs;
            _passages = passages;
            _status = _embedding == null ? "本地向量模型不可用，使用关键词检索" :
                $"语义索引就绪 · 复用 {passages.Length} 段" + (_reranker == null ? " · 未重排" : "");
            _indexComplete = true;
            return true;
        }
    }

    public void Update(IReadOnlyList<AiDoc> docs, bool force)
    {
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested) return;
            _indexing?.Cancel();
            _indexing?.Dispose();
            _indexing = new();
            var ct = _indexing.Token;
            var snapshot = docs.ToArray();
            _indexComplete = false;
            _docs = snapshot;
            _passages = [];
            _status = "正在分块";
            _ = Task.Run(() => Index(snapshot, force, ct), ct);
        }
    }

    private static IEnumerable<Passage> Split(AiDoc doc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sections = doc.IsCsv ? [] : Catalog.SectionsOf(doc.Text);
        for (int i = 0; i <= sections.Length; i++)
        {
            var start = i == 0 ? 0 : sections[i - 1].Start;
            var end = i == sections.Length ? doc.Text.Length : sections[i].Start;
            var heading = i == 0 ? "" : sections[i - 1].Heading;
            var title = heading.Length == 0 || heading == doc.Title ? doc.Title : $"{doc.Title} / {heading}";
            while (start < end)
            {
                ct.ThrowIfCancellationRequested();
                int stop = Math.Min(start + 480, end);
                if (stop < end)
                {
                    var newline = doc.Text.LastIndexOf('\n', stop - 1, 240);
                    if (newline >= 0) stop = newline + 1;
                    if (char.IsHighSurrogate(doc.Text[stop - 1])) stop--;
                }
                var text = doc.Text[start..stop].Trim();
                if (text.Length > 0) yield return new(doc.Id, title, i == 0 ? "" : $"h-{i}", text);
                if (stop == end) break;
                start = doc.Text[stop - 1] == '\n' ? stop : stop - 40;
                if (char.IsLowSurrogate(doc.Text[start])) start++;
            }
        }
    }

    private void Index(IReadOnlyList<AiDoc> docs, bool force, CancellationToken ct)
    {
        void Report(string status, bool complete = false)
        {
            lock (_gate)
            {
                if (ct.IsCancellationRequested) return;
                _indexComplete = complete;
                _status = status;
            }
        }
        try
        {
            var all = docs.SelectMany(doc => Split(doc, ct)).ToArray();
            lock (_gate)
            {
                if (ct.IsCancellationRequested) return;
                _passages = all;
            }
            if (_embedding == null) { Report("本地向量模型不可用，使用关键词检索", true); return; }
            Directory.CreateDirectory(_cacheDir);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int hits = 0;
            for (int i = 0; i < all.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                Report($"向量索引 {i}/{all.Length}");
                var passage = all[i];
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(_embedding.Version + "\n" + passage.Input));
                var file = Path.Combine(_cacheDir, Convert.ToHexString(hash) + ".bge");
                used.Add(file);
                var vector = force ? null : ReadVector(file);
                if (vector == null)
                {
                    vector = _embedding.Embed(passage.Input, ct);
                    ct.ThrowIfCancellationRequested();
                    var temp = file + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(temp, MemoryMarshal.AsBytes(vector.AsSpan()));
                    File.Move(temp, file, true);
                }
                else hits++;
                Volatile.Write(ref passage.Vector, vector);
            }
            // Only prune known cache filenames after the whole snapshot succeeded.
            foreach (string file in Directory.EnumerateFiles(_cacheDir, "*.bge"))
            {
                ct.ThrowIfCancellationRequested();
                if (!used.Contains(file) && Regex.IsMatch(Path.GetFileName(file), @"^[0-9A-F]{64}\.bge$"))
                {
                    try { File.Delete(file); }
                    catch (IOException) { /* Retry during the next update. */ }
                    catch (UnauthorizedAccessException) { }
                }
            }
            Report($"语义索引就绪 · {all.Length} 段，复用 {hits} 段" + (_reranker == null ? " · 未重排" : ""), true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Report($"向量索引失败（{e.GetType().Name}），可用关键词检索"); }
    }

    private static float[]? ReadVector(string file)
    {
        try
        {
            // BGE-M3 emits normalized, 1024-dimensional float32 vectors.
            if (new FileInfo(file) is not { Exists: true, Length: 1024 * sizeof(float) }) return null;
            var vector = MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(file)).ToArray();
            return MathF.Abs(vector.Sum(x => x * x) - 1) < 0.001f ? vector : null;
        }
        catch (IOException) { return null; }
    }

    private Passage[] Rank(string query, CancellationToken ct, Passage[]? snapshot = null, bool keywordOnly = false)
    {
        var all = snapshot ?? _passages;
        query = query.Trim();
        if (query.Length == 0 || all.Length == 0) return [];
        query = query[..Math.Min(256, query.Length)];
        var terms = Regex.Matches(query, @"[\u3400-\u9fff]|[\w.-]+", RegexOptions.CultureInvariant)
            .Select(m => m.Value).Distinct().Take(40).ToArray();
        float[]? q = null;
        if (!keywordOnly && _embedding != null && Volatile.Read(ref all[0].Vector) != null)
        {
            try { q = _embedding.Embed(query, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { _status = "向量查询失败，使用关键词检索"; }
        }
        double Score(Passage p)
        {
            ct.ThrowIfCancellationRequested();
            var input = p.Input;
            var score = input.Contains(query, StringComparison.OrdinalIgnoreCase) ? 1.0 :
                0.25 * terms.Count(t => input.Contains(t, StringComparison.OrdinalIgnoreCase)) / Math.Max(1, terms.Length);
            if (q != null && Volatile.Read(ref p.Vector) is { } vector && vector.Length == q.Length)
                for (int i = 0; i < q.Length; i++) score += vector[i] * q[i];
            return score;
        }
        var top = all.Select(p => (p, score: Score(p))).Where(x => x.score > 0)
            .OrderByDescending(x => x.score).Take(8).Select(x => x.p).ToArray();
        if (q != null && _reranker != null && top.Length > 1)
        {
            try { return top.OrderByDescending(p => _reranker.Score(query, p.Input, ct)).ToArray(); }
            catch (Exception e) when (e is not OperationCanceledException) { _status = "重排不可用，使用混合检索"; }
        }
        return top;
    }

    public async Task<object> SearchAsync(string query, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        var hits = await Task.Run(() => Rank(query, linked.Token), linked.Token);
        return hits.Select(p => new { id = p.Id, title = p.Title, anchor = p.Anchor, snippet = p.Text }).ToArray();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_lifetime.IsCancellationRequested) return;
            _lifetime.Cancel();
            _indexing?.Cancel();
            _indexing?.Dispose();
            _embedding?.Release();
            _reranker?.Release();
        }
    }
}
