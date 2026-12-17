using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zhiyu;

public sealed partial class AiService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip
    };

    private sealed record Config
    {
        public string BaseUrl { get; init; } = "";
        public string ApiKey { get; init; } = "";
        public string[] Models { get; init; } = [];
        public string DefaultModel { get; init; } = "";
        public string EmbeddingDir { get; init; } = @"D:\local_models\bge-m3\onnx";
        public string RerankerDir { get; init; } = @"D:\local_models\bge-reranker-v2-m3";
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
    }

    private static string EnvKey => Environment.GetEnvironmentVariable("ZHIYU_API_KEY")?.Trim() ?? "";
    private static string EffectiveKey(Config config) => EnvKey is { Length: > 0 } key ? key : config.ApiKey;
    private static string CleanUrl(string? value) => value?.Trim().TrimEnd('/') ?? "";
    private static string[] NormalizeModels(IEnumerable<string?> values) => values
        .Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m!.Trim()).Distinct(StringComparer.Ordinal).ToArray();

    private static Config LoadConfig(string path)
    {
        EnsureConfig(path);
        var cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(path), Json) ?? throw new JsonException();
        var models = NormalizeModels((cfg.Models ?? []).Prepend(cfg.DefaultModel));
        return cfg with {
            BaseUrl = CleanUrl(cfg.BaseUrl), ApiKey = cfg.ApiKey?.Trim() ?? "",
            Models = models, DefaultModel = models.FirstOrDefault() ?? "",
            EmbeddingDir = cfg.EmbeddingDir?.Trim() ?? "", RerankerDir = cfg.RerankerDir?.Trim() ?? ""
        };
    }

    private const string BadUrl = "请填写 HTTPS 或本机回环 HTTP 服务地址，地址中不要包含凭据、查询参数或片段";
    private const string BadFile = "AI 配置格式有误，请先修复原文件。已保留原配置。";
    private static Uri? BaseUri(string address) => Uri.TryCreate(address, UriKind.Absolute, out var url) &&
        (url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback) &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        !address.Any(char.IsControl) && !address.Contains('\\') ? url : null;

    private static string ChatIssue(Config cfg, string key)
    {
        if (cfg.BaseUrl.Length == 0) return "未配置问答服务地址，可继续使用本地检索";
        if (cfg.Models.Length == 0) return "未设置问答模型，请添加或拉取模型";
        if (BaseUri(cfg.BaseUrl) is not { } url) return BadUrl;
        if (key.Length == 0 && !url.IsLoopback) return "未配置问答服务 API Key";
        if (key.Any(char.IsControl)) return "API Key 格式有误";
        return "";
    }

    private static bool ModelPresent(string path) => Path.IsPathFullyQualified(path) &&
        File.Exists(Path.Combine(path, "model.onnx")) && File.Exists(Path.Combine(path, "tokenizer.json")) &&
        (new FileInfo(Path.Combine(path,"model.onnx")).Length > 100_000_000 ||
         File.Exists(Path.Combine(path,"model.onnx_data")) || File.Exists(Path.Combine(path,"model.onnx.data")));

    public static void SetModelDirectory(string configPath, string kind, string path)
    {
        if (!ModelPresent(path)) throw new InvalidDataException("下载的模型目录不完整");
        var config = ReadForEdit(configPath);
        WriteConfig(configPath, kind switch {
            "embedding" => config with { EmbeddingDir = path },
            "reranker" => config with { RerankerDir = path },
            _ => throw new ArgumentException("未知模型类型")
        });
    }

    public static object ReadSettings(string configPath)
    {
        Config cfg;
        string warning;
        try {
            cfg = LoadConfig(configPath);
            warning = ChatIssue(cfg, EffectiveKey(cfg));
        } catch (JsonException) {
            cfg = new Config();
            warning = BadFile;
        }
        return new {
            baseUrl = BaseUri(cfg.BaseUrl) == null ? "" : cfg.BaseUrl,
            hasKey = EffectiveKey(cfg).Length != 0, envKey = EnvKey.Length != 0,
            models = cfg.Models, defaultModel = cfg.DefaultModel,
            embeddingDir = cfg.EmbeddingDir, rerankerDir = cfg.RerankerDir,
            embeddingReady = ModelPresent(cfg.EmbeddingDir), rerankerReady = ModelPresent(cfg.RerankerDir), warning
        };
    }

    private static Config ReadForEdit(string path)
    {
        try { return LoadConfig(path); }
        catch (JsonException) { throw new InvalidDataException(BadFile); }
    }

    public static void SaveSettings(string configPath, JsonElement data)
    {
        var cfg = ReadForEdit(configPath);
        var address = CleanUrl(Field(data, "baseUrl"));
        var key = Field(data, "apiKey").Trim();
        var clear = data.TryGetProperty("clearKey", out var reset) && reset.ValueKind == JsonValueKind.True;
        if (!data.TryGetProperty("models", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("请提供模型列表，若仅需本地检索可使用空列表");
        var models = NormalizeModels(list.EnumerateArray().Select(m => m.GetString()).Prepend(Field(data, "defaultModel")));
        if ((address.Length > 0 || models.Length > 0) && BaseUri(address) == null) throw new ArgumentException(BadUrl);
        if (key.Any(char.IsControl)) throw new ArgumentException("API Key 格式有误");
        if (address != cfg.BaseUrl) {
            if (EnvKey.Length > 0) throw new InvalidOperationException("切换服务地址前，请先移除环境变量 ZHIYU_API_KEY 并重启应用");
            if (cfg.ApiKey.Length > 0 && key.Length == 0 && !clear)
                throw new InvalidOperationException("服务地址已更改，请重新填写 API Key 或显式清除原密钥");
        }
        var updated = cfg with {
            BaseUrl = address, ApiKey = clear ? "" : key.Length > 0 ? key : cfg.ApiKey,
            Models = models, DefaultModel = models.FirstOrDefault() ?? "",
            EmbeddingDir = Field(data, "embeddingDir").Trim(), RerankerDir = Field(data, "rerankerDir").Trim()
        };
        WriteConfig(configPath,updated);
    }

    private static void WriteConfig(string configPath, Config updated)
    {
        var tmp = configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(tmp, JsonSerializer.Serialize(updated, Json));
            File.Move(tmp, configPath, true);
        } finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static async Task<string[]> FetchModelsAsync(string configPath, JsonElement data, CancellationToken ct)
    {
        var cfg = ReadForEdit(configPath);
        var address = CleanUrl(Field(data, "baseUrl"));
        if (BaseUri(address) == null) throw new ArgumentException(BadUrl);
        var key = Field(data, "apiKey").Trim();
        // Never forward an existing credential to a newly entered endpoint, even on the same host.
        if (key.Length == 0 && address == cfg.BaseUrl && !(data.TryGetProperty("clearKey", out var clear) && clear.ValueKind == JsonValueKind.True)) key = EffectiveKey(cfg);
        using var request = new HttpRequestMessage(HttpMethod.Get, address + "/models");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            if (key.Length > 0) request.Headers.Authorization = new("Bearer", key);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"拉取模型失败（HTTP {(int)response.StatusCode}），请检查接口和密钥，或手动输入模型名");
            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, timeout.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var dataList)) root = dataList;
            if (root.ValueKind != JsonValueKind.Array) throw new JsonException();
            var models = NormalizeModels(root.EnumerateArray().Select(m => m.ValueKind == JsonValueKind.String
                ? m.GetString() : Field(m, "id")));
            if (models.Length == 0) throw new InvalidOperationException("未找到可用模型，请手动输入模型名");
            return models;
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
            throw new InvalidOperationException("拉取模型超时，请稍后重试或手动输入模型名");
        } catch (Exception e) when (e is HttpRequestException or JsonException or IOException or FormatException) {
            throw new InvalidOperationException("无法获取模型列表，请检查地址、密钥和服务状态，或手动输入模型名");
        }
    }
}
