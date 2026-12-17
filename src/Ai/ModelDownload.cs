using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Zhiyu;

/// <summary>One cancellable, resumable download at a time. Only verified files become visible to BgeModel.</summary>
public sealed class ModelDownload(string modelsRoot) : IDisposable
{
    private sealed record Asset(string Name, long Size, string Sha256);
    private sealed record Model(string Directory, string Remote, Asset[] Files);

    // Pinned HF revisions. These graphs expose sentence_embedding and logits respectively.
    private static readonly Model Embedding = new(Path.Combine("bge-m3", "onnx"),
        "BAAI/bge-m3/resolve/5617a9f61b028005a4858fdac845db406aefb181/onnx", [
            new("model.onnx", 724923, "f84251230831afb359ab26d9fd37d5936d4d9bb5d1d5410e66442f630f24435b"),
            new("tokenizer.json", 17082821, "6710678b12670bc442b99edc952c4d996ae309a7020c1fa0096dd245c2faf790"),
            new("model.onnx_data", 2266820608, "1eebfb28493f67bba03ce0ef64bfdc7fc5a3bd9d7493f818bb1d78cd798416b4")
        ]);
    private static readonly Model Reranker = new("bge-reranker-v2-m3",
        "rozgo/bge-reranker-v2-m3/resolve/fbd57b17b4db111a9d16813bb08b4c804fac18e9", [
            new("model.onnx", 108479, "3af844cd2de818a95d2b5de5893a336836312c8ade03f53b286ac6beae080321"),
            new("tokenizer.json", 17082900, "8bf8afbfd11306bd872018c53bfdf2e160a56f8edbcf49933324404791c148d3"),
            new("model.onnx.data", 2271088656, "84b66c787b9b98977a16d5c993a3959210a214c98fc3466da263c949c2068945")
        ]);

    private static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(35)
    };
    private readonly string _root = Path.GetFullPath(modelsRoot);
    private readonly object _gate = new();
    private CancellationTokenSource? _active;
    private bool _disposed;
    private string _kind = "", _status = "", _path = "";
    private double _percent;

    public object Progress
    {
        get
        {
            lock (_gate) return new { busy = _active != null, kind = _kind, status = _status, percent = _percent, path = _path };
        }
    }

    public void Start(string kind)
    {
        var model = kind switch {
            "embedding" => Embedding,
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
            _percent = 0;
            var source = _active = new CancellationTokenSource();
            _ = Task.Run(() => RunAsync(model, source));
        }
    }

    public void Cancel() { lock (_gate) _active?.Cancel(); }
    public void Dispose() { lock (_gate) { _disposed = true; _active?.Cancel(); } }

    private async Task RunAsync(Model model, CancellationTokenSource source)
    {
        var ct = source.Token;
        string status, path = "";
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(_root, model.Directory)).FullName;
            long total = model.Files.Sum(file => file.Size), done = 0;
            void Report(string text, long partial = 0)
            {
                lock (_gate)
                {
                    _status = text;
                    _percent = Math.Min(99.9, Math.Round((done + partial) * 100d / total, 1));
                }
            }

            List<Asset> missing = [];
            foreach (var file in model.Files)
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(dir, file.Name);
                if (!File.Exists(target)) { missing.Add(file); continue; }
                Report($"正在校验已有文件 {file.Name}");
                await using var existing = File.OpenRead(target);
                if (!await MatchesAsync(existing, file, ct))
                    throw new InvalidDataException($"已有文件与目标版本不符，已保留原文件。请先移走 {target} 再重试。");
                done += file.Size;
            }

            string Partial(Asset file) => Path.Combine(dir, $".zhiyu-{file.Sha256}.part");
            foreach (var file in missing)
            {
                ct.ThrowIfCancellationRequested();
                var partial = Partial(file);
                if (File.Exists(partial) && File.GetAttributes(partial).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("下载临时文件不能是符号链接。");
                await using var staging = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (staging.Length > file.Size) staging.SetLength(0);
                foreach (var host in new[] { "huggingface.co", "hf-mirror.com" })
                {
                    try
                    {
                        if (staging.Length < file.Size)
                        {
                            string label = $"正在下载 {file.Name} · {host}";
                            Report(label, staging.Length);
                            await TransferAsync($"https://{host}/{model.Remote}/{file.Name}", staging, file.Size,
                                bytes => Report(label, bytes), ct);
                        }
                        Report($"正在校验 {file.Name}", staging.Length);
                        if (await MatchesAsync(staging, file, ct)) break;
                        staging.SetLength(0);
                        throw new InvalidDataException($"{file.Name} 的 SHA-256 校验失败，请重新下载。");
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && host == "huggingface.co" &&
                        ex is HttpRequestException or OperationCanceledException or InvalidDataException or EndOfStreamException)
                    {
                        // Keep any partial bytes and resume on the mirror using the identical revision and digest.
                    }
                }
                done += file.Size;
            }

            ct.ThrowIfCancellationRequested();
            // Publish the large external weights first and the ONNX graph last. Never replace a user file.
            foreach (var file in missing.AsEnumerable().Reverse())
                File.Move(Partial(file), Path.Combine(dir, file.Name), overwrite: false);
            path = dir;
            status = missing.Count == 0 ? "现有模型校验通过" : "模型下载并校验完成";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { status = "已取消，下次下载可继续"; }
        catch (OperationCanceledException) { status = "下载超时，请检查网络后继续下载"; }
        catch (HttpRequestException e) { status = $"无法下载模型（{e.StatusCode?.ToString() ?? "网络异常"}），请检查网络后重试"; }
        catch (Exception e) { status = "下载失败：" + e.Message; }
        lock (_gate)
        {
            _active = null;
            _status = status;
            _path = path;
            if (path.Length != 0) _percent = 100;
        }
        source.Dispose();
    }

    private static async Task<bool> MatchesAsync(FileStream stream, Asset file, CancellationToken ct)
    {
        if (stream.Length != file.Size) return false;
        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexStringLower(hash) == file.Sha256;
    }

    private static async Task TransferAsync(string url, FileStream staging, long size, Action<long> progress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        long offset = staging.Length;
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            if (headers.ContentRange is not { Unit: "bytes" } range || range.From != offset ||
                range.To != size - 1 || range.Length != size) throw new InvalidDataException("服务器返回了不匹配的文件分段。");
        }
        else if (response.StatusCode == HttpStatusCode.OK) offset = 0;
        else throw new InvalidDataException("服务器没有返回模型文件。");
        if (headers.ContentLength is long length && length != size - offset)
            throw new InvalidDataException("服务器返回的文件大小与固定版本不一致。");

        staging.SetLength(offset);
        staging.Position = offset;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[128 * 1024];
        while (staging.Position < size)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            int count = await input.ReadAsync(buffer, timeout.Token);
            if (count == 0) throw new EndOfStreamException("连接意外中断，可继续下载。");
            if (count > size - staging.Position) throw new InvalidDataException("下载内容超过预期大小。");
            await staging.WriteAsync(buffer.AsMemory(0, count), ct);
            progress(staging.Position);
        }
    }
}
