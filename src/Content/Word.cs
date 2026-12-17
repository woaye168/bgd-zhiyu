using System.Text;
using System.Xml.Linq;

namespace Zhiyu;

internal sealed partial class OfficePackage
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private Dictionary<string, Link> _links = [];
    private Dictionary<string, XElement> _styles = [];
    private readonly Dictionary<(string, int), string> _numbering = [];
    private readonly Dictionary<string, string> _imagePaths = [];
    public Dictionary<string, (byte[] Data, string Mime)> Pictures { get; } = [];

    private static string? Val(XElement? node) => (string?)node?.Attribute(W + "val");
    private static bool Enabled(XElement? node) => node != null && (Val(node) is null || On(Val(node)));
    private static bool Hidden(XElement? rpr) => Enabled(rpr?.Element(W + "vanish")) ||
        Enabled(rpr?.Element(W + "webHidden")) || Enabled(rpr?.Element(W + "specVanish"));

    internal string Word()
    {
        var body = OptionalXml("word/document.xml")?.Element(W + "body") ?? throw new InvalidDataException();
        _links = Relations("word/_rels/document.xml.rels");
        var styles = OptionalXml("word/styles.xml");
        if (Hidden(styles?.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr"))) return "";
        _styles = styles?.Elements(W + "style").ToDictionary(
            e => (string?)e.Attribute(W + "styleId") ?? "") ?? [];
        ReadNumbering();
        var result = new StringBuilder();
        foreach (var item in Blocks(body))
        {
            _ct.ThrowIfCancellationRequested();
            string markdown = item.Name == W + "tbl" ? Table(item) : Paragraph(item);
            if (markdown.Length > 0) result.Append(markdown).Append("\n\n");
            if (result.Length > 16 * MiB) throw new OfficeLimitException("文档生成的阅读文本过长。");
        }
        return result.ToString();
    }

    // 仅展开正文控件与插入修订，不遍历删除修订、批注、域指令及外部嵌入对象。
    private static IEnumerable<XElement> Blocks(XElement body, int depth = 0)
    {
        if (depth > 16) throw new InvalidDataException();
        foreach (var block in body.Elements())
        {
            if (block.Name == W + "tbl" || block.Name == W + "p") yield return block;
            else if (block.Name == W + "sdt" || block.Name == W + "sdtContent" || block.Name == W + "ins")
                foreach (var child in Blocks(block, depth + 1)) yield return child;
        }
    }

    private void ReadNumbering()
    {
        var numbering = OptionalXml("word/numbering.xml");
        if (numbering is null) return;
        var definitions = numbering.Elements(W + "abstractNum").ToDictionary(n => (string?)n.Attribute(W + "abstractNumId") ?? "");
        foreach (var instance in numbering.Elements(W + "num"))
        {
            string? id = (string?)instance.Attribute(W + "numId");
            if (id is null || !definitions.TryGetValue(Val(instance.Element(W + "abstractNumId")) ?? "", out var definition)) continue;
            foreach (var level in definition.Elements(W + "lvl"))
                _numbering[(id, (int?)level.Attribute(W + "ilvl") ?? 0)] = Val(level.Element(W + "numFmt")) ?? "bullet";
        }
    }

    private IEnumerable<XElement> Styles(string? id)
    {
        for (int depth = 0; depth < 16 && id != null && _styles.TryGetValue(id, out var style); depth++)
        {
            yield return style;
            id = Val(style.Element(W + "basedOn"));
        }
    }

    private string Paragraph(XElement paragraph)
    {
        var props = paragraph.Element(W + "pPr");
        var styleId = Val(props?.Element(W + "pStyle"));
        var styles = Styles(styleId).ToArray();
        if (styles.Any(s => Hidden(s.Element(W + "rPr")))) return "";
        var text = Inlines(paragraph).Trim();
        if (text.Length == 0) return "";
        var styleName = (Val(styles.FirstOrDefault()?.Element(W + "name")) ?? styleId ?? "").Replace(" ", "").ToLowerInvariant();
        var outline = Val(props?.Element(W + "outlineLvl")) ?? styles.Select(s => Val(s.Element(W + "pPr")?.Element(W + "outlineLvl"))).FirstOrDefault(v => v != null);
        if (int.TryParse(outline, out int level) && level is >= 0 and <= 8) return new string('#', Math.Min(6, level + 1)) + " " + text;
        if (styleName is "title" or "标题") return "# " + text;
        if ((styleName.StartsWith("heading") || styleName.StartsWith("标题")) && styleName[^1] is >= '1' and <= '9')
            return new string('#', Math.Min(6, styleName[^1] - '0')) + " " + text;
        var list = props?.Element(W + "numPr") ?? styles.Select(s => s.Element(W + "pPr")?.Element(W + "numPr")).FirstOrDefault(s => s != null);
        if (Val(list?.Element(W + "numId")) is { } id && id != "0")
        {
            int indent = Math.Clamp((int?)list?.Element(W + "ilvl")?.Attribute(W + "val") ?? 0, 0, 8);
            string kind = _numbering.GetValueOrDefault((id, indent), "bullet");
            return new string(' ', indent * 4) + (kind == "bullet" ? "- " : "1. ") + text;
        }
        return text;
    }

    private string Inlines(XElement parent, int depth = 0)
    {
        if (depth > 16) throw new InvalidDataException();
        var result = new StringBuilder();
        foreach (var node in parent.Elements())
        {
            if (node.Name == W + "r")
            {
                var props = node.Element(W + "rPr");
                if (Hidden(props) || Styles(Val(props?.Element(W + "rStyle"))).Any(s => Hidden(s.Element(W + "rPr")))) continue;
                var marks = (Enabled(props?.Element(W + "strike")) || Enabled(props?.Element(W + "dstrike")) ? "~~" : "") +
                    (Enabled(props?.Element(W + "b")) ? "**" : "") + (Enabled(props?.Element(W + "i")) ? "*" : "");
                foreach (var part in node.Elements())
                {
                    if (part.Name == W + "t")
                    {
                        result.Append(marks).Append(Escape(part.Value));
                        if (marks.Length > 0) result.Append(new string(marks.Reverse().ToArray()));
                    }
                    else if (part.Name == W + "tab") result.Append("    ");
                    else if (part.Name == W + "br" || part.Name == W + "cr") result.Append("  \n");
                    else if (part.Name == W + "drawing")
                        foreach (var blip in part.Descendants(A + "blip"))
                            if ((string?)blip.Attribute(R + "embed") is { } imageId && ImagePath(imageId) is { } path)
                                result.Append("![图片](").Append(path).Append(')');
                }
            }
            else if (node.Name == W + "hyperlink")
            {
                string text = Inlines(node, depth + 1);
                if ((string?)node.Attribute(R + "id") is { } id && _links.TryGetValue(id, out var link) &&
                    link is { Kind: "hyperlink", External: true } && link.Target.Length < 2048 &&
                    Uri.TryCreate(link.Target, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.UserInfo.Length == 0)
                    result.Append('[').Append(text).Append("](").Append(url.AbsoluteUri.Replace("(", "%28").Replace(")", "%29")).Append(')');
                else result.Append(text);
            }
            else if (node.Name == W + "ins" || node.Name == W + "moveTo" || node.Name == W + "sdt" || node.Name == W + "sdtContent")
                result.Append(Inlines(node, depth + 1));
        }
        return result.ToString();
    }

    private static string Escape(string text)
    {
        var result = new StringBuilder();
        for (int i = 0; i < text.Length; ++i)
        {
            char ch = text[i];
            // 常见配置标识符中的下划线不触发 Markdown 强调，保留其原文方便精确检索。
            bool identifier = ch == '_' && i > 0 && i + 1 < text.Length &&
                char.IsLetterOrDigit(text[i - 1]) && char.IsLetterOrDigit(text[i + 1]);
            if (!identifier && "\\`*_{}[]<>|!~#".Contains(ch)) result.Append('\\');
            result.Append(ch is '\r' or '\n' ? ' ' : ch);
        }
        return result.ToString();
    }

    private string Table(XElement table)
    {
        List<string[]> rows = [];
        int width = 0;
        foreach (var row in table.Elements(W + "tr"))
        {
            var props = row.Element(W + "trPr");
            if (props?.Element(W + "del") != null || Enabled(props?.Element(W + "hidden"))) continue;
            var cells = row.Elements(W + "tc").Select(cell => cell.Element(W + "tcPr")?.Element(W + "cellDel") != null
                ? "" : string.Join(" ", cell.Elements(W + "p").Select(p => Paragraph(p).Replace('\n', ' ')))).ToArray();
            if (cells.Length == 0) continue;
            width = Math.Max(cells.Length, width);
            rows.Add(cells);
        }
        if (rows.Count == 0) return "";
        if ((long)rows.Count * width > 500_000) throw new OfficeLimitException("Word 表格过大。");
        var result = new StringBuilder();
        foreach (var row in rows)
        {
            result.Append("| ").AppendJoin(" | ", row).Append(" |").Append('|', width - row.Length).Append('\n');
            if (row == rows[0]) result.Append('|').AppendJoin('|', Enumerable.Repeat(" --- ", width)).Append("|\n");
        }
        return result.ToString();
    }

    private string? ImagePath(string id)
    {
        if (!_links.TryGetValue(id, out var link) || link is not { Kind: "image", External: false }) return null;
        if (_imagePaths.TryGetValue(id, out string? known)) return known;
        string part;
        try { part = InternalPath(link, "word", "media"); }
        catch (InvalidDataException) { return null; }
        if (_archive.GetEntry(part) is not { Length: <= 12 * MiB }) return null;
        var data = Part(part, 12);
        string? type = null;
        if (data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) type = "png";
        else if (data.AsSpan().StartsWith(new byte[] { 255, 216, 255 })) type = "jpeg";
        else if (data.AsSpan().StartsWith("GIF8"u8)) type = "gif";
        else if (data.AsSpan().StartsWith("BM"u8)) type = "bmp";
        if (type is null) return null;
        string path = $"media/{Pictures.Count + 1}.{type}";
        Pictures[path] = (data, "image/" + type);
        _imagePaths[id] = path;
        return path;
    }
}
