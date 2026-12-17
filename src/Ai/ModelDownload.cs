using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

[assembly: InternalsVisibleTo("Zhiyu.DownloadTests")]

namespace Zhiyu;

/// <summary>One model per job. Shards are resumable; final files are published only after verification.</summary>
public sealed class ModelDownload : IDisposable
{
    private const string Release = "https://github.com/woaye168/bgd-zhiyu-models/releases/download/models-v1/";
    private const int ChunkSize = 512 * 1024 * 1024;
    internal sealed record Asset(string Name, long Size, string Sha256);
    private sealed record Model(string Directory, Asset[] Files);
    private sealed record Manifest(int Version, ManifestModel[] Models);
    private sealed record ManifestModel(string Kind, ManifestFile[] Files);
    private sealed record ManifestFile(string Name, long Size, string Sha256, Asset[] Parts);
    private sealed record Download(Asset File, Asset[] Parts);

    // The release manifest describes the split. It cannot change the allowed filenames or file digests.
    private static readonly Model Embedding = new(Path.Combine("bge-m3", "onnx"), [
        new("model.onnx", 724923, "f84251230831afb359ab26d9fd37d5936d4d9bb5d1d5410e66442f630f24435b"),
        new("tokenizer.json", 17082821, "6710678b12670bc442b99edc952c4d996ae309a7020c1fa0096dd245c2faf790"),
        new("model.onnx_data", 2266820608, "1eebfb28493f67bba03ce0ef64bfdc7fc5a3bd9d7493f818bb1d78cd798416b4")
    ]);
    private static readonly Model Reranker = new("bge-reranker-v2-m3", [
        new("model.onnx", 108479, "3af844cd2de818a95d2b5de5893a336836312c8ade03f53b286ac6beae080321"),
        new("tokenizer.json", 17082900, "8bf8afbfd11306bd872018c53bfdf2e160a56f8edbcf49933324404791c148d3"),
        new("model.onnx.data", 2271088656, "84b66c787b9b98977a16d5c993a3959210a214c98fc3466da263c949c2068945")
    ]);
    private static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 128 * 1024
    };
    private readonly string _root;
    private readonly HttpClient _http;
    private readonly Model _embedding;
    private readonly int _chunkSize;
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
    private bool _disposed;
    private string _kind = "", _status = "", _path = "";
    private long _total, _downloaded, _speed, _sampleBytes, _sampleStart;

    public event Action<string, string>? Completed;

    public ModelDownload(string modelsRoot) : this(modelsRoot, Http, Embedding.Files, ChunkSize) { }

    internal ModelDownload(string modelsRoot, HttpClient http, Asset[] embedding, int chunkSize)
    {
        _root = Path.GetFullPath(modelsRoot);
        _http = http;
        _embedding = new Model(Embedding.Directory, embedding);
        _chunkSize = chunkSize;
    }

    public object Progress
    {
        get
        {
            lock (_gate)
            {
                bool busy = _active != null;
                double percent = _total == 0 ? 0 : Math.Min(_path.Length == 0 ? 99.9 : 100, Math.Round(100d * _downloaded / _total, 1));
                long speed = busy && Stopwatch.GetElapsedTime(_sampleStart).TotalSeconds < 2 ? _speed : 0;
                return new { busy, kind = _kind, status = _status, percent, path = _path, downloaded = _downloaded, total = _total, speed };
            }
        }
    }

    public void Start(string kind)
    {
        var model = kind switch {
            "embedding" => _embedding,
            "reranker" => Reranker,
            _ => throw new ArgumentException("请选择向量模型或重排模型。", nameof(kind))
        };
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active != null) throw new InvalidOperationException("已有模型正在下载，请先取消或等待完成。");
            _kind = kind;
            _path = "";
            _status = "正在检查本地文件";
            _total = model.Files.Sum(f => f.Size);
            _downloaded = _speed = _sampleBytes = 0;
            _sampleStart = Stopwatch.GetTimestamp();
            var source = _active = new CancellationTokenSource();
            _ = Task.Run(() => RunAsync(model, source));
        }
    }

    public void Cancel() { lock (_gate) _active?.Cancel(); }
    public void Dispose() { lock (_gate) { _disposed = true; _active?.Cancel(); } }

    private void Report(string status) { lock (_gate) _status = status; }

    private void Count(long delta, bool received = false)
    {
        lock (_gate)
        {
            _downloaded += delta;
            if (!received) return;
            _sampleBytes += delta;
            double seconds = Stopwatch.GetElapsedTime(_sampleStart).TotalSeconds;
            if (seconds < 0.5) return;
            _speed = (long)(_sampleBytes / seconds);
            _sampleStart = Stopwatch.GetTimestamp();
            _sampleBytes = 0;
        }
    }

    private async Task RunAsync(Model model, CancellationTokenSource source)
    {
        var ct = source.Token;
        string status, path = "";
        try
        {
            string dir = Directory.CreateDirectory(Path.Combine(_root, model.Directory)).FullName;
            List<Asset> missing = [];
            foreach (var file in model.Files)
            {
                ct.ThrowIfCancellationRequested();
                string target = Path.Combine(dir, file.Name);
                if (!File.Exists(target)) { missing.Add(file); continue; }
                Report($"正在校验已有文件 {file.Name}");
                await using var existing = File.OpenRead(target);
                if (!await MatchesAsync(existing, file, ct))
                    throw new InvalidDataException($"已有文件与目标版本不符，已保留原文件。请先移走 {target} 再重试。");
                Count(file.Size);
            }
            if (missing.Count > 0)
            {
                Report("正在获取 GitHub 模型清单");
                var plan = await PlanAsync(model, missing, ct);
                await DownloadAsync(dir, plan, ct);
            }
            ct.ThrowIfCancellationRequested();
            path = dir;
            status = missing.Count == 0 ? "现有模型校验通过" : "模型下载并校验完成";
            try { Completed?.Invoke(_kind, dir); }
            catch (Exception e) { status = "模型已校验，自动配置失败：" + e.Message; }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { status = "已取消，下次下载可继续"; }
        catch (OperationCanceledException) { status = "下载超时，请检查网络后继续下载"; }
        catch (HttpRequestException e) { status = $"GitHub 模型下载失败（{e.StatusCode?.ToString() ?? "网络异常"}），请检查网络后重试"; }
        catch (JsonException) { status = "GitHub 模型清单格式错误，请稍后重试"; }
        catch (Exception e) { status = "下载失败：" + e.Message; }
        lock (_gate)
        {
            _active = null;
            _status = status;
            _path = path;
        }
        source.Dispose();
    }

    private async Task<List<Download>> PlanAsync(Model model, List<Asset> missing, CancellationToken ct)
    {
        byte[] data = [];
        await RetryAsync(async () => data = await _http.GetByteArrayAsync(Release + "manifest.json", ct), ct);
        var manifest = JsonSerializer.Deserialize<Manifest>(data, JsonSerializerOptions.Web);
        var entry = manifest?.Models?.SingleOrDefault(m => m?.Kind == _kind);
        const string error = "模型清单与当前版本不匹配。";
        if (manifest?.Version != 1 || entry?.Files?.Length != model.Files.Length) throw new InvalidDataException(error);
        List<Download> result = [];
        foreach (var file in model.Files)
        {
            var asset = entry.Files.SingleOrDefault(a => a?.Name == file.Name);
            if (asset?.Size != file.Size || !string.Equals(asset.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase) ||
                asset.Parts?.Length != (file.Size + _chunkSize - 1) / _chunkSize) throw new InvalidDataException(error);
            for (int i = 0; i < asset.Parts.Length; i++)
            {
                var part = asset.Parts[i];
                if (part?.Name != $"{_kind}-{file.Name}.part{i + 1:000}" ||
                    part.Size != Math.Min(_chunkSize, file.Size - (long)i * _chunkSize) ||
                    part.Sha256?.Length != 64 || !part.Sha256.All(char.IsAsciiHexDigit)) throw new InvalidDataException(error);
            }
            if (missing.Contains(file)) result.Add(new Download(file, asset.Parts));
        }
        return result;
    }

    private async Task DownloadAsync(string dir, List<Download> plan, CancellationToken ct)
    {
        var cache = Directory.CreateDirectory(Path.Combine(dir, ".zhiyu-parts-v1"));
        if (cache.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("下载缓存不能是目录链接。");
        string Local(Asset part) => Path.Combine(cache.FullName, part.Name);
        var parts = plan.SelectMany(d => d.Parts).ToArray();
        int done = 0;
        Report($"正在下载分片 0/{parts.Length}");
        await Parallel.ForEachAsync(parts, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
            async (part, token) => {
                await GetPartAsync(Local(part), part, token);
                lock (_gate) _status = $"正在下载分片 {++done}/{parts.Length}";
            });
        lock (_gate) _speed = 0;

        var staged = new List<(string Temp, string Target)>();
        try
        {
            foreach (var item in plan)
            {
                ct.ThrowIfCancellationRequested();
                Report($"正在合并校验 {item.File.Name}");
                string temp = Path.Combine(cache.FullName, $"{Guid.NewGuid():N}.tmp");
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                staged.Add((temp, Path.Combine(dir, item.File.Name)));
                foreach (var part in item.Parts)
                {
                    await using var input = File.OpenRead(Local(part));
                    await input.CopyToAsync(output, ct);
                }
                if (!await MatchesAsync(output, item.File, ct))
                    throw new InvalidDataException($"{item.File.Name} 整体 SHA-256 校验失败，已保留原文件。");
            }
            ct.ThrowIfCancellationRequested();
            // Publish the external weights first and the ONNX graph last, without replacing user files.
            foreach (var item in staged.AsEnumerable().Reverse()) File.Move(item.Temp, item.Target, overwrite: false);
            foreach (var part in parts) ClearFile(Local(part));
        }
        finally { foreach (var item in staged) ClearFile(item.Temp); }
    }

    private static void ClearFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task GetPartAsync(string path, Asset part, CancellationToken ct)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("模型分片不能是符号链接。");
        await using var staging = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (staging.Length > part.Size) staging.SetLength(0);
        Count(staging.Length);
        await RetryAsync(async () => {
            if (staging.Length < part.Size) await TransferAsync(staging, part, ct);
            if (await MatchesAsync(staging, part, ct)) return;
            Count(-staging.Length);
            staging.SetLength(0);
            throw new InvalidDataException($"分片 {part.Name} SHA-256 校验失败。");
        }, ct);
    }

    private async Task RetryAsync(Func<Task> action, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { await action(); return; }
            catch (Exception e) when (attempt < 3 && !ct.IsCancellationRequested &&
                e is HttpRequestException or OperationCanceledException or InvalidDataException or HttpIOException or EndOfStreamException)
            {
                Report($"正在重试下载（{attempt + 1}/3）");
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
        }
    }

    private static async Task<bool> MatchesAsync(FileStream stream, Asset file, CancellationToken ct)
    {
        if (stream.Length != file.Size) return false;
        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexStringLower(hash).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private async Task TransferAsync(FileStream staging, Asset part, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Release + part.Name);
        long offset = staging.Length;
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            if (headers.ContentRange is not { Unit: "bytes" } range || range.From != offset ||
                range.To != part.Size - 1 || range.Length != part.Size) throw new InvalidDataException("服务器返回了不匹配的分片范围。");
        }
        else if (response.StatusCode == HttpStatusCode.OK) offset = 0;
        else throw new InvalidDataException("服务器没有返回模型文件。");
        if (headers.ContentLength is long length && length != part.Size - offset)
            throw new InvalidDataException("服务器返回的分片大小与固定版本不一致。");

        Count(offset - staging.Length);
        staging.SetLength(offset);
        staging.Position = offset;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[128 * 1024];
        while (staging.Position < part.Size)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            int count = await input.ReadAsync(buffer, timeout.Token);
            if (count == 0) throw new EndOfStreamException("连接意外中断，可继续下载。");
            if (count > part.Size - staging.Position) throw new InvalidDataException("下载内容超过预期大小。");
            await staging.WriteAsync(buffer.AsMemory(0, count), ct);
            Count(count, received: true);
        }
    }
}
