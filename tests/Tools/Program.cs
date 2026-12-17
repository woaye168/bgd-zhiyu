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
var models = new[] { "normal", "ignored", "unknown", "rejected", "malformed", "cancel", "truncated", "failed", "incomplete", "noUsage", "completed", "k3.1-pro", "formats" };
static void Check(bool ok, string title)
{
    if (!ok) throw new InvalidOperationException(title);
    Console.WriteLine($"PASS {title}");
}

app.MapPost("/{version}/responses", async (HttpContext context) =>
{
    var body = await context.Request.ReadFromJsonAsync<JsonElement>();
    requests.Add((body, context.Request.Headers.Authorization.ToString()));
    var model = body.GetProperty("model").GetString();
    int round = requests.Count(r => r.Body.GetProperty("model").GetString() == model) - 1;
    var response = context.Response;
    if (model == "rejected") { response.StatusCode = 400; return; }
    if (model == "cancel")
    {
        stalled.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
        return;
    }
    response.ContentType = "text/event-stream";
    var output = new List<object>();
    async Task Send(object evt)
    {
        var chunk = JsonSerializer.Serialize(evt);
        await response.WriteAsync($"event: {JsonSerializer.SerializeToElement(evt).GetProperty("type").GetString()}\ndata: {chunk}\n\n");
        await response.Body.FlushAsync();
    }
    async Task Calls(params (string Name, object Args)[] calls)
    {
        // A reasoning item can occupy output index 0. Tool events then arrive interleaved.
        output.Add(new { type = "reasoning", summary = Array.Empty<string>() });
        for (int i = 0; i < calls.Length; i++)
        {
            string args = JsonSerializer.Serialize(calls[i].Args);
            var name = calls[i].Name;
            var call_id = $"call_{round}_{i}";
            output.Add(new { type = "function_call", call_id, name, arguments = args });
            await Send(new { type = "response.output_item.added", output_index = i + 1,
                item = new { type = "function_call", id = $"fc_{i}", call_id, name, arguments = "" } });
            await Send(new { type = "response.function_call_arguments.delta", output_index = i + 1, delta = args[..1] });
        }
        for (int i = calls.Length - 1; i >= 0; i--)
        {
            string args = JsonSerializer.Serialize(calls[i].Args);
            await Send(new { type = "response.function_call_arguments.delta", output_index = i + 1, delta = args[1..] });
            if (round == 0) continue; // The first round must work from deltas alone.
            await Send(new { type = "response.function_call_arguments.done", output_index = i + 1, arguments = args });
            await Send(new { type = "response.output_item.done", output_index = i + 1, item = output[i + 1] });
        }
        if (round == 0) output.Clear();
    }
    Task Text(string delta) => Send(new { type = "response.output_text.delta", output_index = 0, content_index = 0, delta });
    await Send(new { type = "response.reasoning_text.delta", delta = "private-reasoning" });
    if (model == "malformed") { await response.WriteAsync("data: {invalid}\n\n"); return; }
    if (model is "failed" or "incomplete") { await Send(new { type = "response." + model }); return; }
    if (model == "formats")
    {
        if (round % 2 == 0) await Calls(
            ("get_outline", new { id = "xlsx" }),
            ("read_csv", new { id = "xlsx", sheet = "药剂", startRow = 4, endRow = 99, limit = 1 }),
            ("read_csv", new { id = "xlsx", sheetIndex = 1, offset = 41, endRow = 42 }),
            ("search_csv", new { id = "xlsx", sheetIndex = 1, query = "海风", startRow = 10, endRow = 95 }),
            ("get_section", new { id = "docx", anchor = "h-2" }),
            ("get_doc", new { id = "txt", startRow = 3, endRow = 3 }),
            ("read_csv", new { id = "xlsx", sheet = "未授权" }),
            ("get_outline", new { id = "txt" }),
            ("search_docs", new { query = "ELIXIR_981", mode = "hybrid" }),
            ("search_docs", new { query = "TXT_711", mode = "keyword" }),
            ("read_csv", new { id = "xlsx", sheetIndex = 2, startRow = 9, endRow = 4 }),
            ("list_sources", new { }));
        else await Text($"第 {round} 轮已查询");
    }
    else if (model == "k3.1-pro")
    {
        if (round == 0) await Text("unverified-answer");
        else if (round is 1 or 3) await Calls(("read_csv", new { id = "b", limit = 2 }));
        else await Text("火,球 [1]");
    }
    else if (model is "completed" or "hybrid")
    {
        if (round == 0) output.Add(new { type = "function_call", call_id = "completed_1", name = "search_docs",
            arguments = JsonSerializer.Serialize(new { query = model == "completed" ? "分段验证" : "炮弹消耗多少法力值？" }) });
        else output.Add(new { type = "message", content = new[] { new { type = "output_text", text = "已核对。[1]" } } });
    }
    else if (model == "unknown") await Calls(("delete_file", new { }));
    else if (model == "ignored") await Text("unverified-answer");
    else if (body.GetProperty("tools").GetArrayLength() == 1) await Calls(("list_sources", new { }));
    else if (round == 0) await Calls(("list_sources", new { }), ("search_docs", new { query = "消耗", mode = "keyword" }),
        ("search_docs", new { mode = "keyword", query = "消耗" }));
    else if (round == 1) await Calls(("get_doc", new { id = "a" }), ("get_outline", new { id = "a" }),
        ("get_section", new { id = "a", anchor = "h-2" }), ("get_doc", new { id = "../outside" }));
    else if (round == 2) await Calls(("read_csv", new { id = "b", limit = 2 }),
        ("search_csv", new { id = "b", query = "白银", offset = 10000 }), ("read_csv", new { id = "b", offset = 2, limit = 1 }));
    else
    {
        await Text("<thi");
        await Text("nk>private-thought</thi");
        await Text("nk>技能");
        await Text("消耗 12 点。[1]");
        await Send(new { type = "response.output_text.done", output_index = 0, content_index = 0, text = "技能消耗 12 点。[1]" });
        output.Add(new { type = "message", content = new[] { new { type = "output_text", text = "技能消耗 12 点。[1]" } } });
    }
    object? usage = (model, round) switch
    {
        ("formats", 0) => new { input_tokens = 120, output_tokens = 32, input_tokens_details = new { cached_tokens = 0 } },
        ("formats", 1) => new { input_tokens = 280, output_tokens = 12, input_tokens_details = new { cached_tokens = 200 } },
        ("formats", 2) => new { input_tokens = 60, output_tokens = 5 },
        ("noUsage", 2) => null,
        _ => new { input_tokens = 51, output_tokens = 13, input_tokens_details = new { cached_tokens = 7 } }
    };
    if (model != "truncated") await Send(new { type = "response.completed", response = new {
        id = "unused", status = "completed", output,
        usage
    } });
    await response.WriteAsync("data: [DONE]\n\n");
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
        new("b", "道具", csv, "items.csv", "s1", "游戏"),
        new("c", "分页测试", "# 分段验证\n" + new string('字', 450) + "只应出现一次" + new string('页', 180) + "分段验证", "long.md")], false);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (service.Status == "正在分块") await Task.Delay(10, timeout.Token);
    using var adopted = new AiService(config, cache);
    using var other = new AiService(config, Path.Combine(fixture.FullName, "other"));
    Check(adopted.AdoptIndex(service) && !other.AdoptIndex(service), "completed index only moves inside one library");
    service.Dispose();
    async Task<JsonElement[]> Chat(string model, CancellationToken token = default, bool shortCsv = false)
    {
        var req = JsonSerializer.SerializeToElement(new { model, docId = shortCsv ? "b" : "a",
            messages = shortCsv ? new[] { new { role = "user", content = "CSV 第一条道具叫什么？" } } : new[] {
            new { role = "user", content = "此前的问题" }, new { role = "assistant", content = "此前的回答" },
            new { role = "user", content = "这个技能的消耗是多少？" } } });
        using var output = new MemoryStream();
        await adopted.ChatAsync(req, output, token == default ? timeout.Token : token);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
    }
    var events = await Chat("normal");
    Check(requests.Count == 4 && requests[0].Body.GetProperty("tools").GetArrayLength() == 7 &&
        requests.All(r => r.Body.GetProperty("tools").EnumerateArray().All(t => t.TryGetProperty("name", out _)) &&
            r.Body.GetProperty("tool_choice").GetString() == "auto" && !r.Body.GetProperty("store").GetBoolean() &&
            !r.Body.TryGetProperty("parallel_tool_calls", out _) && !r.Body.TryGetProperty("previous_response_id", out _)),
        "stateless Responses API with seven flat tools");
    var initial = requests[0].Body.GetProperty("input");
    Check(initial.GetArrayLength() == 4 && initial[3].GetProperty("content").GetString()!.StartsWith("当前文档：{\"id\":\"a\"") &&
        initial[0].GetProperty("content").GetString()!.Contains("星澜 Astra") && initial[0].GetProperty("content").GetString()!.Contains("道具") &&
        !initial[0].GetProperty("content").GetString()!.Contains("12 点"), "conversation and current page metadata without preloaded answers");
    var input = requests[3].Body.GetProperty("input").EnumerateArray().Where(m => m.TryGetProperty("type", out _)).ToArray();
    var results = input.Where(m => m.GetProperty("type").GetString() == "function_call_output")
        .ToDictionary(m => m.GetProperty("call_id").GetString()!, m => JsonSerializer.Deserialize<JsonElement>(m.GetProperty("output").GetString()!));
    Check(input.Length == 20 && input.Where(x => x.GetProperty("type").GetString() == "function_call")
        .All(x => results.ContainsKey(x.GetProperty("call_id").GetString()!)) && results["call_0_2"].GetProperty("sameResultAs").GetString() == "call_0_1",
        "interleaved calls replay by call_id with repeated tool context removed");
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
    Check(status.Length == 18 && status.Take(2).All(x => x.GetProperty("status").GetString() == "running") &&
        status.GroupBy(x => x.GetProperty("id").GetString()).All(g => g.Count() == 2 && g.Last().GetProperty("status").GetString() == "done" &&
        g.Last().GetProperty("elapsedMs").GetDouble() >= 0), "parallel tool lifecycle and elapsed time");
    var sources = events.Last(e => e.TryGetProperty("sources", out _)).GetProperty("sources");
    Check(sources.EnumerateArray().Count(s => s.GetProperty("anchor").GetString() == "h-2") == 1 && sources[0].GetProperty("anchor").GetString() == "h-2" &&
        sources.EnumerateArray().Select((s, i) => s.GetProperty("number").GetInt32() == i + 1).All(x => x), "real ordered deduplicated citations");
    Check(string.Concat(events.Where(e => e.TryGetProperty("text", out _)).Select(e => e.GetProperty("text").GetString())) == "技能消耗 12 点。[1]" &&
        !JsonSerializer.Serialize(events).Contains("private-"), "streamed answer without reasoning");
    var metrics = events[^1].GetProperty("metrics");
    Check(metrics.GetProperty("requests").GetInt32() == 4 && metrics.GetProperty("tools").GetInt32() == 9 &&
        metrics.GetProperty("inputTokens").GetInt32() == 204 && metrics.GetProperty("outputTokens").GetInt32() == 52 &&
        metrics.GetProperty("cachedTokens").GetInt32() == 28 && metrics.GetProperty("firstTextMs").GetDouble() <= metrics.GetProperty("totalMs").GetDouble(),
        "actual request counts, timing and usage summed over completed responses");
    var noUsage = (await Chat("noUsage"))[^1].GetProperty("metrics");
    Check(noUsage.GetProperty("inputTokens").ValueKind == JsonValueKind.Null && noUsage.GetProperty("cachedTokens").ValueKind == JsonValueKind.Null,
        "missing usage does not become an estimated total");
    var completed = await Chat("completed");
    Check(completed.Single(x => x.TryGetProperty("text", out _)).GetProperty("text").GetString() == "已核对。[1]",
        "completed event can supply tool calls and text without deltas");
    var completedResult = requests[^1].Body.GetProperty("input").EnumerateArray().Last().GetProperty("output").GetString()!;
    var hits = JsonSerializer.Deserialize<JsonElement>(completedResult).GetProperty("hits");
    Check(hits.GetArrayLength() == 1 && hits[0].GetProperty("text").GetString()!.Split("只应出现一次").Length == 2,
        "adjacent results merge without duplicate overlap");
    var retried = await Chat("k3.1-pro", shortCsv: true);
    var retryMetrics = retried[^1].GetProperty("metrics");
    Check(retryMetrics.GetProperty("requests").GetInt32() == 3 && retryMetrics.GetProperty("inputTokens").GetInt32() == 153 &&
        retried.Single(e => e.TryGetProperty("text", out _)).GetProperty("text").GetString() == "火,球 [1]" &&
        !requests[^2].Body.GetRawText().Contains("unverified-answer") && requests[^2].Body.GetProperty("input")[0].GetProperty("content").GetString()!.Contains("刚才没有收到函数调用"),
        "retry first missing CSV tool once, discard ungrounded answer, count actual usage");
    Check(requests[^3].Body.GetProperty("reasoning").GetProperty("effort").GetString() == "low" &&
        requests[^2].Body.GetProperty("reasoning").GetProperty("effort").GetString() == "low" && !requests[^1].Body.TryGetProperty("reasoning", out _),
        "k3.1-pro short first tool selection only uses low effort");
    await Chat("k3.1-pro");
    Check(requests.TakeLast(2).All(r => !r.Body.TryGetProperty("reasoning", out _)), "follow-ups use normal reasoning");
    foreach (var model in models.Except(["normal", "cancel", "noUsage", "completed", "k3.1-pro", "formats"]))
    {
        int before = requests.Count;
        var failure = await Chat(model);
        Check(failure[^1].TryGetProperty("error", out _) && failure.All(e => !e.TryGetProperty("text", out _)) &&
            requests.Count - before == (model == "ignored" ? 2 : 1), "refuse " + model);
    }
    JsonElement Probe(string url, string model) => JsonSerializer.SerializeToElement(new { baseUrl = url, apiKey = "", defaultModel = model });
    await AiService.ProbeAsync(config, Probe(address, "normal"), timeout.Token);
    Check(requests[^1].Key == "Bearer fixture-only" && requests[^1].Body.GetProperty("input").GetArrayLength() == 1, "probe uses no library data");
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

    AiDoc[] mixed = [
        new("txt", "日志", "# 原样文本\r\n\r\n# TXT_711 原文\r\n末行", "log.TXT"),
        new("xlsx", "配方", "", "recipe.XLSX", Sheets: [
            new Sheet("武器", [new SheetRow(1, ["武器名"]), new SheetRow(42, ["另一张表"])]),
            new Sheet("药剂", [new SheetRow(2, ["编号", "名称"]), new SheetRow(7, ["2", "海风一号"]),
                new SheetRow(42, ["ELIXIR_981", "海风二号"]), new SheetRow(100, ["3", "海风三号"])])]),
        new("docx", "说明", "# 道具说明\n## 限制\nDOCX_993 仅可使用一次", "info.docx")
    ];
    async Task<JsonElement[]> AskFormats(string page, AiDoc[] documents)
    {
        adopted.Update(documents, false);
        while (adopted.Status == "正在分块") await Task.Delay(10, timeout.Token);
        using var output = new MemoryStream();
        var data = JsonSerializer.SerializeToElement(new { model = "formats", docId = page,
            messages = new[] { new { role = "user", content = "列出配方" } } });
        await adopted.ChatAsync(data, output, timeout.Token);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
    }
    var first = await AskFormats("xlsx", mixed);
    var formatOutput = requests[^1].Body.GetProperty("input").EnumerateArray().Where(x => x.TryGetProperty("output", out _))
        .Select(x => JsonSerializer.Deserialize<JsonElement>(x.GetProperty("output").GetString()!)).ToArray();
    var formatSources = first[^2].GetProperty("sources");
    string Target(JsonElement item) => formatSources[item.GetProperty("number").GetInt32() - 1].GetProperty("anchor").GetString()!;
    Check(formatOutput[0].GetProperty("sheets")[1].GetProperty("name").GetString() == "药剂" &&
        formatOutput[0].GetProperty("sheets")[1].GetProperty("firstRow").GetInt32() == 2 &&
        formatOutput[0].GetProperty("sheets")[1].GetProperty("lastRow").GetInt32() == 100, "enumerate visible workbook sheets with original ranges");
    Check(formatOutput[1].GetProperty("nextOffset").GetInt32() == 41 && Target(formatOutput[1].GetProperty("rows")[0]) == "x-1-7" &&
        Target(formatOutput[2].GetProperty("rows")[0]) == "x-1-42" && formatOutput[2].GetProperty("rows").GetArrayLength() == 1 &&
        formatOutput[3].GetProperty("sameResultAs").GetString() == "call_0_2", "name/index, sparse-row pages and original-row range filters");
    Check(Target(formatOutput[4]) == "h-2" && formatOutput[4].GetProperty("text").GetString()!.Contains("DOCX_993") &&
        Target(formatOutput[5].GetProperty("lines")[0]) == "t-3" && formatOutput[5].GetProperty("text").GetString() == "# TXT_711 原文",
        "DOCX markdown headings and TXT plain lines preserve original positions");
    Check(formatOutput[6].TryGetProperty("error", out _) && formatOutput[7].TryGetProperty("error", out _) && formatOutput[10].TryGetProperty("error", out _),
        "refuse unavailable sheets, invalid ranges and markdown outline on plain text");
    Check(Target(formatOutput[8].GetProperty("hits")[0]) == "x-1-42" && Target(formatOutput[9].GetProperty("hits")[0]) == "t-3" &&
        formatSources.EnumerateArray().Count(x => x.GetProperty("anchor").GetString() == "x-1-42") == 1,
        "hybrid and keyword tools reference matching rows once");
    foreach (var (query, anchor) in new[] { ("ELIXIR_981", "x-1-42"), ("TXT_711", "t-3"), ("DOCX_993", "h-2") })
    {
        var found = JsonSerializer.SerializeToElement(await adopted.SearchAsync(query, timeout.Token));
        Check(found[0].GetProperty("anchor").GetString() == anchor, "search location " + anchor);
    }
    var totals = first[^1].GetProperty("metrics");
    Check(totals.GetProperty("cacheHitRate").GetDouble() == 0.5 && totals.GetProperty("inputTokens").GetInt32() == 400 &&
        totals.GetProperty("cachedTokens").GetInt32() == 200 && totals.GetProperty("requests").GetInt32() == 2,
        "weighted prefix-cache hit rate includes uncached initial request");
    string originalPrefix = requests[^2].Body.GetRawText().Split("当前文档：")[0];
    var second = await AskFormats("txt", mixed.Reverse().ToArray());
    Check(requests[^2].Body.GetRawText().Split("当前文档：")[0] == originalPrefix && originalPrefix.Contains("本库目录") && originalPrefix.Contains("search_csv"),
        "stable tool and catalog prefix across page and document ordering changes");
    var unknown = second[^1].GetProperty("metrics");
    Check(unknown.GetProperty("inputTokens").GetInt32() == 111 && unknown.GetProperty("cachedTokens").ValueKind == JsonValueKind.Null &&
        unknown.GetProperty("cacheHitRate").ValueKind == JsonValueKind.Null, "missing cache accounting preserves total input count");
    var third = await AskFormats("txt", mixed);
    Check(third.Single(e => e.TryGetProperty("text", out _)).GetProperty("text").GetString() == "第 5 轮已查询", "repeat question still obtains a fresh answer");

    // Optional offline test against a local ONNX pair. Uses synthetic documents only.
    if (args is ["--models", var directory])
    {
        File.WriteAllText(config, JsonSerializer.Serialize(new {
            baseUrl = address, models = new[] { "hybrid" },
            embeddingDir = Path.Combine(directory, "bge-m3", "onnx"),
            rerankerDir = Path.Combine(directory, "bge-reranker-v2-m3")
        }));
        using var ready = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var vectors = new AiService(config, cache);
        Check(!vectors.AdoptIndex(adopted), "changed embedding model forces fresh index");
        // Four or fewer passages bypass the query embedding and go straight to reranking.
        vectors.Update([new("skill", "技能", "# 火炮\n发射一枚炮弹需要12点魔力。"), new("shop", "商店", "# 杂货铺\n购买蔬菜需要5金币。"),
            new("travel", "旅行", "# 路线\n南门通往港口。"), new("zones", "城镇", "# 区域\n港口有三个码头。"),
            new("fishing", "钓鱼", "# 垂钓\n鱼竿可以在东门领取。"), .. mixed], false);
        while (vectors.Status == "正在分块" || vectors.Status.StartsWith("向量索引 ")) await Task.Delay(50, ready.Token);
        Check(vectors.Status.StartsWith("语义索引就绪") && !vectors.Status.Contains("未重排"), "local BGE models indexed");
        using var next = new AiService(config, cache);
        Check(next.AdoptIndex(vectors), "same model inherits completed vectors");
        vectors.Dispose();
        var result = JsonSerializer.SerializeToElement(await next.SearchAsync("开一枪需要消耗多少法力值？", ready.Token));
        Check(result[0].GetProperty("id").GetString() == "skill" && next.Status.StartsWith("语义索引就绪"),
            "inherited semantic search and reranking after previous instance disposed");
        using var stream = new MemoryStream();
        await next.ChatAsync(JsonSerializer.SerializeToElement(new { messages = new[] { new { role = "user", content = "发射消耗多少？" } } }), stream, ready.Token);
        var last = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)[^1];
        var timed = JsonSerializer.Deserialize<JsonElement>(last).GetProperty("metrics");
        Check(timed.GetProperty("embeddingMs").GetDouble() > 0 && timed.GetProperty("rerankMs").GetDouble() > 0,
            "real embedding and reranking measurements reach the final metrics event");
        var bookHits = JsonSerializer.SerializeToElement(await next.SearchAsync("药剂 ELIXIR_981 的名称是什么？", ready.Token));
        Check(bookHits[0].GetProperty("anchor").GetString() == "x-1-42" && bookHits[0].GetProperty("id").GetString() == "xlsx",
            "local hybrid retrieval and ranking preserve exact workbook sheet and row");
    }
}
finally
{
    await app.StopAsync();
    fixture.Delete(true);
}
