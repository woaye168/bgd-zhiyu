using System.Net;
using System.Text;
using System.Text.Json;
using Zhiyu;

// Run with dotnet run --project tests/Tools -c Release. No network or real model credentials needed.
Environment.SetEnvironmentVariable("ZHIYU_API_KEY", null);
var fixture = Directory.CreateTempSubdirectory("zhiyu-tools-");
var config = Path.Combine(fixture.FullName, "ai.json");
var cache = Path.Combine(fixture.FullName, "index");
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
var requests = new List<(JsonElement Body, string Key)>();
var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var models = new[] { "normal", "ignored", "unknown", "rejected", "malformed", "cancel", "truncated" };
static void Check(bool ok, string title)
{
    if (!ok) throw new InvalidOperationException(title);
    Console.WriteLine($"PASS {title}");
}

app.MapPost("/{version}/chat/completions", async (HttpContext context) =>
{
    var body = await context.Request.ReadFromJsonAsync<JsonElement>();
    requests.Add((body, context.Request.Headers.Authorization.ToString()));
    var model = body.GetProperty("model").GetString();
    var messages = body.GetProperty("messages");
    int round = messages.EnumerateArray().Count(m => m.TryGetProperty("tool_calls", out _));
    var response = context.Response;
    if (model == "rejected") { response.StatusCode = 400; return; }
    if (model == "cancel")
    {
        stalled.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
        return;
    }
    response.ContentType = "text/event-stream";
    async Task Send(object delta, string? finish_reason = null)
    {
        var chunk = JsonSerializer.Serialize(new { choices = new[] { new { delta, finish_reason } } });
        await response.WriteAsync($"data: {chunk}\n\n");
        await response.Body.FlushAsync();
    }
    async Task Calls(params (string Name, object Args)[] calls)
    {
        // Interleave multiple tools and split IDs, function names and argument strings.
        for (int i = 0; i < calls.Length; i++)
        {
            string args = JsonSerializer.Serialize(calls[i].Args);
            await Send(new { tool_calls = new[] { new { index = i, id = $"call_{round}_", type = "function",
                function = new { name = calls[i].Name[..2], arguments = args[..1] } } } });
        }
        for (int i = calls.Length - 1; i >= 0; i--)
        {
            string args = JsonSerializer.Serialize(calls[i].Args);
            await Send(new { tool_calls = new[] { new { index = i, id = $"{i}",
                function = new { name = calls[i].Name[2..], arguments = args[1..] } } } });
        }
        if (model != "truncated") await Send(new { }, "tool_calls");
    }
    await Send(new { reasoning_content = "private-reasoning" });
    if (model == "malformed") { await response.WriteAsync("data: {invalid}\n\n"); return; }
    if (model == "unknown") await Calls(("delete_file", new { }));
    else if (model == "ignored") await Send(new { content = "unverified-answer" }, "stop");
    else if (body.GetProperty("tools").GetArrayLength() == 1) await Calls(("list_sources", new { }));
    else if (round == 0) await Calls(("list_sources", new { }), ("search_docs", new { query = "消耗", mode = "keyword" }));
    else if (round == 1) await Calls(("get_doc", new { id = "a" }), ("get_outline", new { id = "a" }),
        ("get_section", new { id = "a", anchor = "h-2" }), ("get_doc", new { id = "../outside" }));
    else if (round == 2) await Calls(("read_csv", new { id = "b", limit = 2 }),
        ("search_csv", new { id = "b", query = "白银", offset = 10000 }), ("read_csv", new { id = "b", offset = 2, limit = 1 }));
    else
    {
        await Send(new { content = "<thi" });
        await Send(new { content = "nk>private-thought</thi" });
        await Send(new { content = "nk>技能" });
        await Send(new { content = "消耗 12 点。" }, "stop");
    }
    if (model != "truncated") await response.WriteAsync("data: [DONE]\n\n");
});

await app.StartAsync();
try
{
    var address = app.Urls.Single() + "/v1";
    File.WriteAllText(config, JsonSerializer.Serialize(new { baseUrl = address, apiKey = "fixture-only", models,
        embeddingDir = "", rerankerDir = "" }));
    using var service = new AiService(config, cache);
    var csv = "id,name,notes\r\n1,\"火,球\",\"第一行\n第二行\"\"标记\"\"\"\r\n" +
        string.Concat(Enumerable.Range(2, 10000).Select(n => $"{n},道具,normal\r\n")) + "10002,白银,rare";
    service.Update([new("a", "技能", "# 技能\n```\n# 代码\n```\n## 火球\n消耗 12 点。", "skill.md", "s1", "游戏"),
        new("b", "道具", csv, "items.csv", "s1", "游戏")], false);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (service.Status == "正在分块") await Task.Delay(10, timeout.Token);
    using var adopted = new AiService(config, cache);
    using var other = new AiService(config, Path.Combine(fixture.FullName, "other"));
    Check(adopted.AdoptIndex(service) && !other.AdoptIndex(service), "completed index only moves inside one library");
    service.Dispose();
    async Task<JsonElement[]> Chat(string model, CancellationToken token = default)
    {
        var req = JsonSerializer.SerializeToElement(new { model, docId = "a", messages = new[] {
            new { role = "user", content = "此前的问题" }, new { role = "assistant", content = "此前的回答" },
            new { role = "user", content = "这个技能的消耗是多少？" } } });
        using var output = new MemoryStream();
        await adopted.ChatAsync(req, output, token == default ? timeout.Token : token);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
    }
    var events = await Chat("normal");
    Check(requests.Count == 4 && requests[0].Body.GetProperty("tools").GetArrayLength() == 7 &&
        requests[0].Body.GetProperty("tool_choice").GetString() == "required" &&
        requests.Skip(1).All(r => r.Body.GetProperty("tool_choice").GetString() == "auto"), "seven tools, required then auto");
    var initial = requests[0].Body.GetProperty("messages");
    Check(initial.GetArrayLength() == 4 && initial[0].GetProperty("content").GetString()!.Contains("\"id\":\"a\"") &&
        !initial[0].GetProperty("content").GetString()!.Contains("12 点"), "conversation and current page metadata without preloaded answers");
    var results = requests[3].Body.GetProperty("messages").EnumerateArray().Where(m => m.GetProperty("role").GetString() == "tool")
        .ToDictionary(m => m.GetProperty("tool_call_id").GetString()!, m => JsonSerializer.Deserialize<JsonElement>(m.GetProperty("content").GetString()!));
    Check(results["call_0_0"].GetProperty("files")[0].GetProperty("source").GetString() == "游戏" &&
        results["call_0_1"].GetProperty("hits")[0].GetProperty("anchor").GetString() == "h-2", "source names, keyword retrieval and heading numbers");
    Check(results["call_1_0"].GetProperty("text").GetString()!.Contains("技能") &&
        results["call_1_1"].GetProperty("headings").GetArrayLength() == 2 &&
        results["call_1_2"].GetProperty("text").GetString()!.StartsWith("## 火球") && results["call_1_3"].TryGetProperty("error", out _),
        "read, outline, section, reject out-of-library id");
    var row = results["call_2_0"].GetProperty("rows")[1].GetProperty("cells");
    Check(row[1].GetString() == "火,球" && row[2].GetString() == "第一行\n第二行\"标记\"" &&
        results["call_2_0"].GetProperty("nextOffset").GetInt32() == 2 && results["call_2_2"].GetProperty("rows")[0].GetProperty("row").GetInt32() == 3 &&
        results["call_2_1"].GetProperty("rows")[0].GetProperty("row").GetInt32() == 10003, "quoted CSV, embedded newline, paging and large-table search");
    var status = events.Where(e => e.TryGetProperty("tool", out _)).Select(e => e.GetProperty("tool")).ToArray();
    Check(status.Length == 18 && status.Chunk(2).All(pair => pair[0].GetProperty("status").GetString() == "running" &&
        pair[1].GetProperty("status").GetString() == "done" && pair[1].GetProperty("summary").GetString()!.Length > 0), "tool lifecycle");
    var sources = events.Last(e => e.TryGetProperty("sources", out _)).GetProperty("sources");
    Check(sources.EnumerateArray().Count(s => s.GetProperty("anchor").GetString() == "h-2") == 1, "real, deduplicated citations");
    Check(string.Concat(events.Where(e => e.TryGetProperty("text", out _)).Select(e => e.GetProperty("text").GetString())) == "技能消耗 12 点。" &&
        !JsonSerializer.Serialize(events).Contains("private-"), "streamed answer without reasoning");
    foreach (var model in models.Except(["normal", "cancel"]))
    {
        var failure = await Chat(model);
        Check(failure[^1].TryGetProperty("error", out _) && failure.All(e => !e.TryGetProperty("text", out _)), "refuse " + model);
    }
    JsonElement Probe(string url, string model) => JsonSerializer.SerializeToElement(new { baseUrl = url, apiKey = "", defaultModel = model });
    await AiService.ProbeAsync(config, Probe(address, "normal"), timeout.Token);
    Check(requests[^1].Key == "Bearer fixture-only" && requests[^1].Body.GetProperty("messages").GetArrayLength() == 1, "probe uses no library data");
    await AiService.ProbeAsync(config, Probe(app.Urls.Single() + "/v2", "normal"), timeout.Token);
    Check(requests[^1].Key == "", "changed probe path never receives stored API key");
    bool refused = false;
    try { await AiService.ProbeAsync(config, Probe(address, "ignored"), timeout.Token); }
    catch (InvalidOperationException e) { refused = e.Message.Contains("Tool Calling"); }
    Check(refused, "probe rejects incompatible model");
    using var stop = new CancellationTokenSource();
    var pending = Chat("cancel", stop.Token);
    await stalled.Task.WaitAsync(timeout.Token);
    stop.Cancel();
    await pending.WaitAsync(timeout.Token);
    Console.WriteLine("PASS cancellation");

    // Optional offline test against a local ONNX pair. Uses synthetic documents only.
    if (args is ["--models", var directory])
    {
        File.WriteAllText(config, JsonSerializer.Serialize(new {
            embeddingDir = Path.Combine(directory, "bge-m3", "onnx"),
            rerankerDir = Path.Combine(directory, "bge-reranker-v2-m3")
        }));
        using var ready = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var vectors = new AiService(config, cache);
        Check(!vectors.AdoptIndex(adopted), "changed embedding model forces fresh index");
        vectors.Update([new("skill", "技能", "# 火炮\n发射一枚炮弹需要12点魔力。"), new("shop", "商店", "# 杂货铺\n购买蔬菜需要5金币。")], false);
        while (vectors.Status == "正在分块" || vectors.Status.StartsWith("向量索引 ")) await Task.Delay(50, ready.Token);
        Check(vectors.Status.StartsWith("语义索引就绪") && !vectors.Status.Contains("未重排"), "local BGE models indexed");
        using var next = new AiService(config, cache);
        Check(next.AdoptIndex(vectors), "same model inherits completed vectors");
        vectors.Dispose();
        var result = JsonSerializer.SerializeToElement(await next.SearchAsync("开一枪需要消耗多少法力值？", ready.Token));
        Check(result[0].GetProperty("id").GetString() == "skill" && next.Status.StartsWith("语义索引就绪"),
            "inherited semantic search and reranking after previous instance disposed");
    }
}
finally
{
    await app.StopAsync();
    fixture.Delete(true);
}
