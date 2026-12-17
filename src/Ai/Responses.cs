using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Zhiyu;

public sealed partial class AiService
{
    private sealed class Metrics
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        public int Requests, Tools;
        private int _completed;
        private long? _input = 0, _output = 0, _cached = 0;
        private double? _embedding, _rerank, _firstText;

        public void FirstText() => _firstText ??= _clock.Elapsed.TotalMilliseconds;
        public void Search(double embeddingMs, double rerankMs)
        {
            lock (this)
            {
                _embedding = (_embedding ?? 0) + embeddingMs;
                _rerank = (_rerank ?? 0) + rerankMs;
            }
        }

        public void Complete(JsonElement response)
        {
            static long? Count(JsonElement obj, string key) => obj.ValueKind == JsonValueKind.Object &&
                obj.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var count) && count >= 0
                ? count : null;
            _completed++;
            response.TryGetProperty("usage", out var usage);
            _input += Count(usage, "input_tokens");
            _output += Count(usage, "output_tokens");
            _cached += usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("input_tokens_details", out var details)
                ? Count(details, "cached_tokens") : null;
        }

        // The provider may omit usage on any round. Never report a partial sum as the total.
        public object Snapshot() => new
        {
            totalMs = _clock.Elapsed.TotalMilliseconds, firstTextMs = _firstText, requests = Requests, tools = Tools,
            embeddingMs = _embedding, rerankMs = _rerank,
            inputTokens = Requests == _completed ? _input : null, outputTokens = Requests == _completed ? _output : null,
            cachedTokens = Requests == _completed ? _cached : null,
            cacheHitRate = Requests == _completed && _input > 0 && _cached.HasValue ? (double?)_cached / _input : null
        };
    }

    private sealed class ToolCall
    {
        public string Id = "", Name = "";
        public readonly StringBuilder Args = new();
        public object Input => new { type = "function_call", call_id = Id, name = Name, arguments = Args.ToString() };
        public void Merge(JsonElement item)
        {
            if (Field(item, "call_id") is { Length: > 0 } id) Id = id;
            if (Field(item, "name") is { Length: > 0 } name) Name = name;
            if (Field(item, "arguments") is { Length: > 0 } args) Args.Clear().Append(args);
        }
    }

    // Some adapters send <think> inside output_text. Keep a partial tag across SSE chunks.
    private sealed class VisibleText
    {
        private bool _hidden;
        private string _pending = "";
        public string Push(string delta)
        {
            string text = _pending + delta;
            _pending = "";
            var result = new StringBuilder();
            int start = 0;
            while (start < text.Length)
            {
                string tag = _hidden ? "</think>" : "<think>";
                int next = text.IndexOf(tag, start, StringComparison.OrdinalIgnoreCase);
                if (next < 0)
                {
                    int keep = Math.Min(tag.Length - 1, text.Length - start);
                    while (keep > 0 && !tag.StartsWith(text[^keep..], StringComparison.OrdinalIgnoreCase)) keep--;
                    if (keep > 0) _pending = text[^keep..];
                    if (!_hidden) result.Append(text, start, text.Length - start - keep);
                    break;
                }
                if (!_hidden) result.Append(text, start, next - start);
                _hidden = !_hidden;
                start = next + tag.Length;
            }
            return result.ToString();
        }
        public string Tail => _hidden ? "" : _pending;
    }

    private static async Task<ToolCall[]> RoundAsync(Uri endpoint, string? key, string model, List<object> input,
        bool requireCall, bool probe, Metrics metrics, Func<string, Task> emit, CancellationToken token,
        bool shortQuestion = false, bool allowMiss = false)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = model, ["stream"] = true, ["store"] = false,
            ["tool_choice"] = "auto", ["tools"] = probe ? ToolDefinitions[..1] : ToolDefinitions
        };
        if (shortQuestion && model == "k3.1-pro") payload["reasoning"] = new { effort = "low" };
        payload["input"] = input;
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload, options: ContextJson)
        };
        if (!string.IsNullOrEmpty(key)) message.Headers.Authorization = new("Bearer", key);
        metrics.Requests++;
        using var response = await Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
        {
            int code = (int)response.StatusCode;
            throw new ChatError(code is 400 or 404 or 422
                ? $"服务拒绝了 Responses 请求（HTTP {code}），请检查地址及模型的工具调用支持。"
                : $"模型服务返回 HTTP {code}，请检查地址、模型和凭据。");
        }
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
        var calls = new SortedDictionary<int, ToolCall>();
        var visible = new VisibleText();
        var textParts = new HashSet<(int, int)>();
        bool answered = false, finished = false;
        int received = 0;
        async Task Emit(string text)
        {
            if (text.Length == 0 || requireCall || calls.Count != 0) return;
            if (!string.IsNullOrWhiteSpace(text)) { metrics.FirstText(); answered = true; }
            await emit(text);
        }
        ToolCall Get(int index)
        {
            if (index < 0 || calls.Count >= 12 && !calls.ContainsKey(index)) throw new ChatError("同轮工具调用过多。");
            if (!calls.TryGetValue(index, out var call)) calls[index] = call = new();
            return call;
        }
        async Task Item(JsonElement item, int index)
        {
            if (Field(item, "type") == "function_call")
            {
                string id = Field(item, "call_id");
                var call = id.Length == 0 ? null : calls.Values.FirstOrDefault(c => c.Id == id);
                (call ?? Get(index)).Merge(item);
            }
            if (Field(item, "type") != "message" || !item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return;
            int part = 0;
            foreach (var block in content.EnumerateArray())
            {
                if (Field(block, "type") == "output_text" && textParts.Add((index, part))) await Emit(visible.Push(Field(block, "text")));
                part++;
            }
        }

        while (!finished && await reader.ReadLineAsync(token) is { } line)
        {
            if ((received += line.Length) > 4_000_000) throw new ChatError("模型响应过长，已停止接收。");
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            if (data.Length == 0) continue;
            using var json = JsonDocument.Parse(data);
            var e = json.RootElement;
            var type = Field(e, "type");
            int index = e.TryGetProperty("output_index", out var outputIndex) ? outputIndex.GetInt32() : 0;
            int part = e.TryGetProperty("content_index", out var contentIndex) ? contentIndex.GetInt32() : 0;
            switch (type)
            {
                case "response.output_item.added":
                case "response.output_item.done":
                    await Item(e.GetProperty("item"), index);
                    break;
                case "response.function_call_arguments.delta":
                    Get(index).Args.Append(Field(e, "delta"));
                    break;
                case "response.function_call_arguments.done":
                    Get(index).Merge(e);
                    break;
                case "response.output_text.delta":
                    textParts.Add((index, part));
                    await Emit(visible.Push(Field(e, "delta")));
                    break;
                case "response.output_text.done":
                    if (textParts.Add((index, part))) await Emit(visible.Push(Field(e, "text")));
                    break;
                case "response.completed":
                    var result = e.GetProperty("response");
                    if (Field(result, "status") is not ("" or "completed")) throw new ChatError("模型未完成这次回答，请重试。");
                    metrics.Complete(result);
                    if (result.TryGetProperty("output", out var output))
                    {
                        int i = 0;
                        foreach (var item in output.EnumerateArray()) await Item(item, i++);
                    }
                    finished = true;
                    break;
                case "response.incomplete": throw new ChatError("模型输出被截断或过滤，请缩小问题范围。");
                case "response.failed": case "error": case "response.cancelled":
                    throw new ChatError("Responses 服务返回失败或取消事件，请检查模型与工具调用设置。");
            }
        }
        if (!finished) throw new ChatError("Responses 响应意外中断，请重试。");
        if (requireCall && calls.Count == 0)
        {
            if (allowMiss) return [];
            throw new ChatError(Unsupported);
        }
        await Emit(visible.Tail);
        if (calls.Count == 0 && !answered) throw new ChatError("模型未返回可显示的回答。");
        var ids = new HashSet<string>();
        foreach (var call in calls.Values)
        {
            if (string.IsNullOrWhiteSpace(call.Id) || !ids.Add(call.Id) || !ToolNames.Contains(call.Name) || probe && call.Name != "list_sources")
                throw new ChatError(Unsupported);
            if (call.Id.Length > 512 || call.Args.Length > 16384) throw new ChatError("模型返回的工具参数过长。");
            if (call.Args.Length == 0) call.Args.Append("{}");
        }
        return calls.Values.ToArray();
    }
}
