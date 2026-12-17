using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Zhiyu;

// Offline by default. Pass --models D:\local_models for the ONNX benchmark.
Environment.SetEnvironmentVariable("ZHIYU_API_KEY", null);
string? root = args is ["--models", var path] ? path : null;
var fixture = Directory.CreateTempSubdirectory("ZhiyuSearch-");
var cfg = Path.Combine(fixture.FullName, "test.json");
var cache = Path.Combine(fixture.FullName, "first");
var embedding = root == null ? "" : Path.Combine(root, "bge-m3", "onnx");
var reranker = root == null ? "" : Path.Combine(root, "bge-reranker-v2-m3");
File.WriteAllText(cfg, JsonSerializer.Serialize(new { embeddingDir = embedding, rerankerDir = reranker }));
AiDoc[] docs = [
    new("cannon", "火炮", "# 火炮\n火炮发射一枚炮弹要消耗十二点法力值。技能编号 SKILL_1024。"),
    new("mage", "魔法师", "# 魔法师\n升级时法力上限提升，施放技能前必须满足最低法力值。"),
    new("gold", "交易", "# 交易\n拍卖行每笔交易需缴纳百分之三的手续费。"),
    new("horse", "坐骑", "# 坐骑\n动物饲料能增加好感，驯服后可骑乘。"),
    new("tree", "采集", "# 采集\n每次采集花费五点体力，获得三份木材。"),
    new("team", "公会", "# 公会\n公会每周组织一次多人活动。"),
    new("pet", "宠物", "# 宠物\n宠物孵化需要两小时，消耗一枚孵化石。"),
    new("pack", "背包", "# 背包\n扩展背包容量需要消耗金币。")
];

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

async Task Index(AiService service, AiDoc[] documents, bool force = false)
{
    var watch = Stopwatch.StartNew();
    service.Update(documents, force);
    string ready = root == null ? "本地向量模型不可用" : "语义索引就绪";
    while (!service.Status.StartsWith(ready))
    {
        Check(watch.Elapsed.TotalSeconds < 60 && !service.Status.Contains("失败"), service.Status);
        await Task.Delay(10);
    }
    Console.WriteLine($"{service.Status} ({watch.ElapsedMilliseconds} ms)");
}

static async Task<string[]> Search(AiService service, string query)
{
    var watch = Stopwatch.StartNew();
    var result = await service.SearchAsync(query, default);
    var ms = watch.Elapsed.TotalMilliseconds;
    var ids = JsonSerializer.SerializeToElement(result).EnumerateArray().Select(x => x.GetProperty("id").GetString()!).ToArray();
    Console.WriteLine($"{query} {ms:F1} ms [{string.Join(",", ids)}]");
    return ids;
}

// Exercise the same private ranking hook used by the AI tools, including the timing callback.
static (double Embedding, double Reranking, Array Hits) Timed(AiService service, string query, bool keyword = false, object? snapshot = null)
{
    double embedding = -1, reranking = -1;
    Action<double, double> measured = (e, r) => (embedding, reranking) = (e, r);
    var method = typeof(AiService).GetMethod("Rank", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var hits = (Array)method.Invoke(service, [query, CancellationToken.None, snapshot, keyword, measured])!;
    Check(embedding >= 0 && reranking >= 0, "missing timing callback");
    return (embedding, reranking, hits);
}

try
{
    using var service = new AiService(cfg, cache);
    await Index(service, docs);
    var first = await Search(service, "发射一枚炮弹会消耗多少法力值？");
    var repeated = await Search(service, "发射一枚炮弹会消耗多少法力值？");
    Check(first.SequenceEqual(repeated) && first[0] == "cannon", "bad repeated answer");
    Check((await Search(service, "拍卖行要交多少手续费？"))[0] == "gold", "wrong auction answer");
    Check((await Search(service, "如何获得木材？"))[0] == "tree", "wrong gathering answer");
    Check((await Search(service, "SKILL_1024"))[0] == "cannon", "wrong exact identifier");
    Check((await Search(service, "火炮"))[0] == "cannon", "wrong exact title");
    const string measuredQuery = "驯服坐骑需要什么？";
    var timed = Timed(service, measuredQuery);
    var cached = Timed(service, measuredQuery);
    Console.WriteLine($"Embedding {timed.Embedding:F1} ms, reranking {timed.Reranking:F1} ms");
    Check(cached.Embedding == 0 && cached.Reranking == 0 && ReferenceEquals(timed.Hits, cached.Hits), "result cache missed");
    if (root != null) Check(timed.Embedding > 0 && timed.Reranking > 0, "native timings missing");
    var lexical = Timed(service, measuredQuery, true);
    Check(lexical.Embedding == 0 && lexical.Reranking == 0 && !ReferenceEquals(lexical.Hits, cached.Hits), "lexical cache mixed");
    for (int i = 0; i < 32; ++i) Timed(service, $"驯服坐骑 {i}", true);
    var evicted = Timed(service, measuredQuery);
    Check(!ReferenceEquals(evicted.Hits, cached.Hits) && evicted.Embedding == 0, "bounded results or retained vector broken");
    var previous = typeof(AiService).GetField("_passages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service);

    using var other = new AiService(cfg, Path.Combine(fixture.FullName, "second"));
    Check(!other.AdoptIndex(service), "adopted another library's index");
    await Index(other, [new AiDoc("other", "火炮", "# 火炮\n另一资料库的记录 SKILL_1024")]);
    Check((await Search(other, "SKILL_1024")).Single() == "other", "library content leaked");
    using var adopted = new AiService(cfg, cache);
    Check(adopted.AdoptIndex(service), "failed to reuse completed index");
    Check(!ReferenceEquals(Timed(adopted, measuredQuery).Hits, evicted.Hits), "result cache leaked across service reload");
    await Index(service, docs[..2]);
    Check((await Search(service, "发射一枚炮弹会消耗多少法力值？"))[0] == "cannon", "wrong small-corpus answer");
    Check((await Search(service, "法力上限怎么提升？"))[0] == "mage", "wrong small-corpus answer");
    var old = Timed(service, "拍卖行", true, previous);
    var current = Timed(service, "拍卖行", true);
    Check(old.Hits.Length > 0 && current.Hits.Length == 0, "old snapshot polluted current cache");
    var beforeRebuild = Timed(service, "火炮", true);
    await Index(service, docs[..2], true);
    Check(!ReferenceEquals(Timed(service, "火炮", true).Hits, beforeRebuild.Hits), "forced rebuild kept previous hits");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try { await service.SearchAsync("火炮", cancelled.Token); throw new Exception("cancel ignored"); }
    catch (OperationCanceledException) { }
    await Index(service, []);
    Check((await Search(service, "火炮")).Length == 0, "empty index kept stale results");
    Console.WriteLine("PASS: ranking, timings, bounded reuse, library isolation, invalidation and cancellation");
}
finally { fixture.Delete(recursive: true); }
