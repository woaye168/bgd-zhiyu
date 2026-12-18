using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Zhiyu;

internal sealed record Library
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int Port { get; init; }
    public bool AutoPort { get; init; }
    public bool Lan { get; init; }
    public bool LanAi { get; init; } = true;
    public bool Ai { get; init; } = true;
    public string PreferredAdapter { get; init; } = "";
    public bool AutoRefresh { get; init; } = true;
    public string Home { get; init; } = "";
    public string[] Ignore { get; init; } = [];
    public Source[] Sources { get; init; } = [];

    private static string Identifier(string? value) => Guid.TryParseExact(value, "N", out var id)
        ? id.ToString("N") : Guid.NewGuid().ToString("N");

    public Library Normalize(IEnumerable<Library> others)
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("请填写知识库名称");
        if (!string.IsNullOrEmpty(Home) && (!Path.IsPathFullyQualified(Home) ||
            !Home.EndsWith(".md", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("请选择本地 Markdown 首页");
        var sources = Sources.Select(s => {
            if (string.IsNullOrWhiteSpace(s.Name) || !Path.IsPathFullyQualified(s.Path))
                throw new ArgumentException("请检查文档源名称和路径");
            return new Source(Identifier(s.Id), s.Name.Trim(), Path.GetFullPath(s.Path), s.Enabled);
        }).ToArray();
        if (sources.DistinctBy(s => s.Id).Count() != sources.Length) throw new ArgumentException("文档源标识重复");
        var reserved = others.Select(x => x.Port).ToHashSet();
        int port = Port == 0 ? AvailablePort(reserved) : Port;
        if (port is < 1024 or > 65535 || reserved.Contains(port))
            throw new ArgumentException("端口须为 1024–65535，且不能与其他知识库重复");
        return this with { Id = Identifier(Id), AutoPort = AutoPort || Port == 0, Port = port, Name = Name.Trim(), Sources = sources };
    }

    public int AvailablePort(HashSet<int> reserved)
    {
        // Prefer a nearby port on collision, then use the normal automatic allocation range.
        var nearby = Port == 0 ? 0 : Math.Min(32, 65535 - Port);
        foreach (int p in Enumerable.Range(Port + 1, nearby).Concat(Enumerable.Range(31001, 49000 - 31001))) {
            if (reserved.Contains(p)) continue;
            using var probe = new TcpListener(Lan && !Adapter.TestLoopback ? IPAddress.Any : IPAddress.Loopback, p);
            try { probe.Start(); return p; } catch (SocketException) { }
        }
        throw new IOException("未找到可用的站点端口");
    }
}

internal sealed class Store
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public readonly string Root;
    public string AiPath => Path.Combine(Root, "ai.json");
    public string LogPath => Path.Combine(Root, "zhiyu.log");
    private string FileName => Path.Combine(Root, "libraries.json");
    public List<Library> Items { get; private set; }

    public Store(string root)
    {
        Root = Directory.CreateDirectory(root).FullName;
        Items = File.Exists(FileName) ? Read(FileName) : [];
        AiService.EnsureConfig(AiPath);
        Log("启动知屿");
    }

    public void Log(string message)
    {
        try { File.AppendAllText(LogPath, $"{DateTime.Now:s} {message}\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static List<Library> Read(string path)
    {
        List<Library> result = [];
        foreach (var item in JsonSerializer.Deserialize<Library[]>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("无效的知识库配置"))
        {
            var lib = item.Normalize(result);
            if (result.Any(x => x.Id == lib.Id)) throw new InvalidDataException("知识库标识重复");
            result.Add(lib);
        }
        return result;
    }

    public static void Write<T>(string path, T value)
    {
        var tmp = path + ".new";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, new JsonSerializerOptions(Json) { WriteIndented = true }));
        File.Move(tmp, path, true);
    }

    public void Commit(List<Library> items)
    {
        Write(FileName, items);
        Items = items;
    }
}
