using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Zhiyu;

internal sealed class OfficeLimitException(string message) : Exception(message);

// 仅从内存中的 OOXML 包读取选定部件。关系永不作为本地路径或远程资源打开。
internal sealed partial class OfficePackage : IDisposable
{
    private const int MiB = 1024 * 1024;
    private readonly CancellationToken _ct;
    private readonly ZipArchive _archive;
    private long _budget = 128L * MiB;
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private sealed record Link(string Kind, string Target, bool External);

    internal OfficePackage(byte[] bytes, CancellationToken ct)
    {
        _ct = ct;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
            throw new OfficeLimitException("文件已加密或属于旧版 Office 格式，请另存为未加密的新格式。");
        _archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (_archive.Entries.Count > 8192 || _archive.Entries.Sum(e => e.Length) > 256L * MiB)
            throw new OfficeLimitException("Office 压缩包部件过多或解压体积超过 256 MB。");
    }

    public void Dispose() => _archive.Dispose();

    private byte[] Part(string name, int maxMiB)
    {
        _ct.ThrowIfCancellationRequested();
        var entry = _archive.GetEntry(name) ?? throw new InvalidDataException();
        if (entry.Length > maxMiB * MiB || (_budget -= entry.Length) < 0)
            throw new OfficeLimitException("Office 单个部件或累计读取量超过安全上限。");
        using var stream = entry.Open();
        byte[] buffer = new byte[entry.Length];
        stream.ReadExactly(buffer);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return buffer;
    }

    private XmlReader Reader(string name, int maxMiB = 12)
    {
        var bytes = Part(name, maxMiB);
        return XmlReader.Create(new MemoryStream(bytes, writable: false), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = maxMiB * MiB,
            IgnoreComments = true,
            CloseInput = true
        });
    }

    private XElement? OptionalXml(string path)
    {
        if (_archive.GetEntry(path) is null) return null;
        using var reader = Reader(path);
        return XElement.Load(reader);
    }

    private Dictionary<string, Link> Relations(string path)
    {
        var result = new Dictionary<string, Link>(StringComparer.Ordinal);
        var root = OptionalXml(path);
        if (root is null) return result;
        foreach (var item in root.Elements(Rel + "Relationship"))
        {
            string? id = (string?)item.Attribute("Id"), target = (string?)item.Attribute("Target");
            var kind = ((string?)item.Attribute("Type"))?.Split('/').Last();
            if (id is null || target is null || kind is null) continue;
            result[id] = new(kind, target, (string?)item.Attribute("TargetMode") == "External");
        }
        return result;
    }

    private static string InternalPath(Link link, string root, string folder)
    {
        if (link.External || link.Target.Contains(':') || link.Target.Contains('\\')) throw new InvalidDataException();
        var path = link.Target.StartsWith('/') ? link.Target[1..] : $"{root}/{link.Target}";
        if (!path.StartsWith($"{root}/{folder}/", StringComparison.Ordinal) || path.Split('/').Any(s => s is ".." or "." or ""))
            throw new InvalidDataException();
        return path;
    }

    private static bool On(string? value) => value is "1" or "true" or "on";
}
