using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Zhiyu;

// dotnet run --project tests/Downloads                  (offline fixtures)
// dotnet run --project tests/Downloads -- live embedding <directory>  (downloads ~2.3 GB)
static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

static async Task<State> Finish(ModelDownload download, bool verbose = false)
{
    var until = DateTime.UtcNow.AddMinutes(verbose ? 90 : 1);
    string last = "";
    while (DateTime.UtcNow < until)
    {
        var progress = JsonSerializer.SerializeToElement(download.Progress).Deserialize<State>(JsonSerializerOptions.Web)!;
        Check(progress.Percent is >= 0 and <= 100 && progress.Downloaded >= 0 &&
            progress.Downloaded <= progress.Total && progress.Speed >= 0, "inconsistent progress counters");
        Check(!progress.Busy || progress.Path == "", "path published too early");
        if (verbose && (last != progress.Status || !progress.Busy))
        {
            last = progress.Status;
            Console.WriteLine($"{DateTime.Now:T} {last} {progress.Percent}% {progress.Downloaded}/{progress.Total}, {progress.Speed} B/s");
        }
        if (!progress.Busy) return progress;
        await Task.Delay(verbose ? 1000 : 20);
    }
    throw new TimeoutException();
}

if (args is ["live", var kind, var root])
{
    using var download = new ModelDownload(root);
    (string Kind, string Path) callback = default;
    download.Completed += (k, path) => callback = (k, path);
    download.Start(kind);
    var state = await Finish(download, true);
    Check(state.Percent == 100 && state.Downloaded == state.Total && callback == (kind, state.Path), state.Status);
    var model = BgeModel.Acquire(state.Path) ?? throw new Exception("Model missing");
    try
    {
        if (kind == "embedding")
        {
            var vector = model.Embed("角色的基础攻击力是多少？", CancellationToken.None);
            var norm = vector.Sum(x => x * x);
            Check(vector.Length == 1024 && Math.Abs(norm - 1) < 0.001, "embedding shape or norm invalid");
            Console.WriteLine($"Embedding inference passed. Length {vector.Length}, squared norm {norm}");
        }
        else
        {
            var score = model.Score("角色攻击力", "角色的基础攻击力为 50。", CancellationToken.None);
            Check(float.IsFinite(score), "reranker score invalid");
            Console.WriteLine($"Reranker inference passed. Score {score}");
        }
    }
    finally { model.Release(); }
    return;
}

Check(args.Length == 0, "Expected no arguments or live <embedding|reranker> <model root>");
var temp = Directory.CreateTempSubdirectory("zhiyu-download-");
try
{
    using var server = new Fixture();
    using var http = new HttpClient(server);
    string dir = Path.Combine(temp.FullName, "bge-m3", "onnx");
    string final = Path.Combine(dir, server.File.Name);
    string cache = Directory.CreateDirectory(Path.Combine(dir, ".zhiyu-parts-v1")).FullName;
    using var client = new ModelDownload(temp.FullName, http, [server.File], Fixture.Size);
    var completed = new List<(string Kind, string Path)>();
    client.Completed += (k, path) => completed.Add((k, path));

    server.InvalidManifest = true;
    client.Start("embedding");
    var invalid = await Finish(client);
    Check(invalid.Path == "" && server.Requests.IsEmpty && completed.Count == 0, "accepted unpinned manifest");
    server.InvalidManifest = false;

    await File.WriteAllBytesAsync(Path.Combine(cache, server.Name(0)), server.Parts[0]);
    await File.WriteAllBytesAsync(Path.Combine(cache, server.Name(1)), server.Parts[1][..8192]);
    await File.WriteAllBytesAsync(Path.Combine(cache, server.Name(4)), server.Parts[4][..4096]);
    server.Block = true;
    client.Start("embedding");
    await server.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    try { client.Start("reranker"); throw new Exception("concurrent jobs accepted"); }
    catch (InvalidOperationException) { }
    client.Cancel();
    var cancelled = await Finish(client);
    Check(cancelled.Path == "" && cancelled.Status.Contains("取消") && !File.Exists(final), "cancel published data");
    server.Block = false;
    client.Start("embedding");
    var success = await Finish(client);
    Check(success.Percent == 100 && success.Downloaded == server.File.Size && success.Total == server.File.Size, success.Status);
    Check(success.Path == dir && completed.SequenceEqual([("embedding", dir)]), "incorrect completion event");
    Check(!server.Requests.ContainsKey(0) && server.HasRange, "cached shard or partial offset ignored");
    Check(server.FullResponse, "server ignoring Range was not exercised");
    Check(server.Requests[2] == 2 && server.Requests[3] == 2, "retry or corruption recovery failed");
    Check(server.Parallel && server.Peak <= 4, "shard concurrency incorrect");
    Check(File.ReadAllBytes(final).SequenceEqual(server.Data), "merged bytes incorrect");
    Check(Directory.GetFiles(cache).Length == 0, "cache left after publication");
    var calls = server.Calls;
    client.Start("embedding");
    Check((await Finish(client)).Percent == 100 && server.Calls == calls && completed.Count == 2, "unnecessary network call");

    var custom = new byte[server.File.Size];
    await File.WriteAllBytesAsync(final, custom);
    client.Start("embedding");
    Check((await Finish(client)).Path == "" && completed.Count == 2 && File.ReadAllBytes(final).SequenceEqual(custom), "overwrote user data");

    server.Parts[0][0] ^= 1; // The manifest and shards agree, but the pinned digest of the merged file must win.
    using var bad = new ModelDownload(Path.Combine(temp.FullName, "mismatch"), http, [server.File], Fixture.Size);
    bad.Start("embedding");
    var rejected = await Finish(bad);
    Check(rejected.Path == "" && rejected.Status.Contains("整体 SHA-256"), "accepted unpinned merged bytes");
    Console.WriteLine("PASS manifest pin, cancellation, concurrency, resume, retries, corrupt shard, merge, cache, completion and existing-file protection");
}
finally { temp.Delete(recursive: true); }

record State(bool Busy, string Status, string Path, double Percent, long Downloaded, long Total, long Speed);

sealed class Fixture : HttpMessageHandler
{
    public const int Size = 64 * 1024;
    public readonly byte[] Data = new byte[Size * 5 + 31];
    public readonly byte[][] Parts;
    public readonly ModelDownload.Asset File;
    public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly ConcurrentDictionary<int,int> Requests = new();
    public bool Block, HasRange, InvalidManifest, Parallel, FullResponse;
    public int Calls, Peak;
    private int _active;
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public string Name(int i) => $"embedding-{File.Name}.part{i + 1:000}";
    public Fixture()
    {
        new Random(123).NextBytes(Data);
        Parts = Data.Chunk(Size).ToArray();
        File = new("model.onnx_data", Data.Length, Digest(Data));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        if (!request.RequestUri!.AbsoluteUri.StartsWith("https://github.com/woaye168/bgd-zhiyu-models/releases/download/models-v1/"))
            throw new Exception("unexpected download URL");
        string name = request.RequestUri.Segments[^1];
        if (name == "manifest.json")
        {
            var file = new {
                name = File.Name, size = File.Size, sha256 = InvalidManifest ? new string('f',64) : File.Sha256,
                parts = Parts.Select((p,i) => new {name = Name(i), size = p.Length, sha256 = Digest(p)})
            };
            var json = new {version = 1, models = new[] {new {kind = "embedding", files = new[] {file}}}};
            return new HttpResponseMessage { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(json)) };
        }
        var index = int.Parse(name[^3..]) - 1;
        if (Block) { Entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
        int n = Interlocked.Increment(ref _active);
        if (n > 1) Parallel = true;
        lock (this) Peak = Math.Max(Peak, n);
        try
        {
            var attempt = Requests.AddOrUpdate(index, 1, (_, count) => count + 1);
            await Task.Delay(40, ct);
            if (index == 2 && attempt == 1) return new HttpResponseMessage(HttpStatusCode.BadGateway);
            int start = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            if (index == 1 && start == 8192) HasRange = true;
            if (index == 4 && start == 4096) { FullResponse = true; start = 0; }
            var bytes = Parts[index][start..];
            if (index == 3 && attempt == 1) bytes[0] ^= 1;
            var content = new ByteArrayContent(bytes);
            if (start > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(start, Parts[index].Length - 1, Parts[index].Length);
            return new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        }
        finally { Interlocked.Decrement(ref _active); }
    }
}
