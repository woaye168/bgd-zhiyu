using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Zhiyu;

internal sealed partial class OfficePackage
{
    private static readonly XNamespace X = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private int _cellsLeft = 2_000_000;
    private int _charsLeft = 16 * MiB;

    internal Sheet[] Workbook()
    {
        var book = OptionalXml("xl/workbook.xml");
        var sheets = book?.Element(X + "sheets") ?? throw new InvalidDataException();
        var links = Relations("xl/_rels/workbook.xml.rels");
        bool date1904 = On((string?)book?.Element(X + "workbookPr")?.Attribute("date1904"));
        var strings = OptionalXml("xl/sharedStrings.xml")?.Elements(X + "si").Select(CellText).ToArray() ?? [];
        var formats = Formats(OptionalXml("xl/styles.xml"));
        List<Sheet> result = [];
        foreach (var sheet in sheets.Elements(X + "sheet"))
        {
            if ((string?)sheet.Attribute("state") is "hidden" or "veryHidden") continue;
            string id = (string?)sheet.Attribute(R + "id") ?? throw new InvalidDataException();
            if (!links.TryGetValue(id, out var link)) throw new InvalidDataException();
            if (link.Kind != "worksheet" || link.External) continue;
            string name = (string?)sheet.Attribute("name") ?? throw new InvalidDataException();
            if (name.Length > 128 || result.Count >= 256) throw new OfficeLimitException("工作表名称过长或数量超过 256 张。");
            var rows = ReadRows(InternalPath(link, "xl", "worksheets"), strings, formats, date1904);
            result.Add(new(name, rows));
        }
        return result.ToArray();
    }

    // 只处理可见的普通/富文本节点，忽略注音、批注及其他扩展元数据。
    private static string CellText(XElement value) => string.Concat(value.Elements()
        .Where(e => e.Name == X + "t" || e.Name == X + "r")
        .Select(e => e.Name == X + "t" ? e.Value : e.Element(X + "t")?.Value));

    private SheetRow[] ReadRows(string part, string[] strings, string[] formats, bool date1904)
    {
        using var reader = Reader(part, 64);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "worksheet" || reader.NamespaceURI != X.NamespaceName)
            throw new InvalidDataException();
        bool[] hidden = new bool[16384];
        bool defaultHidden = false;
        List<SheetRow> rows = [];
        int number = 0;
        // 每次只保留一个行节点，避免将超大的 sheet XML 整体建树。
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != X.NamespaceName) continue;
            if (reader.LocalName == "sheetFormatPr") defaultHidden = On(reader.GetAttribute("zeroHeight"));
            if (reader.LocalName == "col" && (On(reader.GetAttribute("hidden")) ||
                double.TryParse(reader.GetAttribute("width"), NumberStyles.Float, CultureInfo.InvariantCulture, out double width) && width == 0))
            {
                int first = int.Parse(reader.GetAttribute("min") ?? "0");
                int last = int.Parse(reader.GetAttribute("max") ?? "0");
                if (first < 1 || last < first || last > hidden.Length) throw new InvalidDataException();
                Array.Fill(hidden, true, first - 1, last - first + 1);
            }
            if (reader.LocalName != "row" || reader.Depth != 2) continue;
            _ct.ThrowIfCancellationRequested();
            string? reference = reader.GetAttribute("r");
            number = reference is null ? number + 1 : int.Parse(reference);
            if (number is < 1 or > 1_048_576) throw new InvalidDataException();
            using var subtree = reader.ReadSubtree();
            var row = XElement.Load(subtree);
            if (On((string?)row.Attribute("hidden")) || (double?)row.Attribute("ht") == 0 ||
                (defaultHidden && row.Attribute("hidden") == null && row.Attribute("ht") == null)) continue;
            List<string> cells = [];
            int col = 0;
            foreach (var cell in row.Elements(X + "c"))
            {
                col = cell.Attribute("r") is { } address ? Column(address.Value) : col + 1;
                if (col is < 1 or > 16384) throw new InvalidDataException();
                if (hidden[col - 1]) continue;
                var value = ReadCell(cell, strings, formats, date1904);
                if (value.Length == 0) continue;
                if (col > _cellsLeft || (_charsLeft -= value.Length) < 0)
                    throw new OfficeLimitException("表格超过 200 万个单元格或文本过多。");
                while (cells.Count < col) cells.Add("");
                cells[col - 1] = value;
            }
            if (cells.Count == 0) continue;
            _cellsLeft -= cells.Count;
            rows.Add(new(number, cells.ToArray()));
        }
        return rows.ToArray();
    }

    private static int Column(string reference)
    {
        int col = 0;
        foreach (var ch in reference)
        {
            if (ch is < 'A' or > 'Z') break;
            col = checked(col * 26 + ch - 'A' + 1);
        }
        return col;
    }

    private static string ReadCell(XElement cell, string[] shared, string[] formats, bool date1904)
    {
        var raw = (string?)cell.Element(X + "v") ?? "";
        int style = (int?)cell.Attribute("s") ?? 0;
        string format = (uint)style < formats.Length ? formats[style] : "";
        if (format == ";;;") return "";
        if (raw.Length == 0 && cell.Element(X + "f") != null) return "[公式无缓存值]";
        switch ((string?)cell.Attribute("t"))
        {
            case "inlineStr": return cell.Element(X + "is") is { } inline ? CellText(inline) : "";
            case "s": return int.TryParse(raw, out int i) && (uint)i < shared.Length ? shared[i] : throw new InvalidDataException();
            case "b": return On(raw) ? "TRUE" : "FALSE";
            case "n": case null: return DisplayNumber(raw, format, date1904);
            default: return raw;
        }
    }

    private static string[] Formats(XElement? styles)
    {
        var custom = styles?.Element(X + "numFmts")?.Elements(X + "numFmt").ToDictionary(
            element => (int?)element.Attribute("numFmtId") ?? 0,
            element => (string?)element.Attribute("formatCode") ?? "") ?? [];
        return styles?.Element(X + "cellXfs")?.Elements(X + "xf").Select(element =>
        {
            int id = (int?)element.Attribute("numFmtId") ?? 0;
            if (custom.TryGetValue(id, out var code)) return code;
            return id switch
            {
                1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00", 9 => "0%", 10 => "0.00%",
                11 => "0.00E+00", >= 14 and <= 17 or >= 27 and <= 36 or >= 50 and <= 58 => "yyyy-mm-dd",
                18 or 20 => "hh:mm", 19 or 21 => "hh:mm:ss", 22 => "yyyy-mm-dd hh:mm", 45 => "mm:ss", 46 => "[h]:mm:ss",
                _ => ""
            };
        }).ToArray() ?? [];
    }

    private static string DisplayNumber(string raw, string format, bool date1904)
    {
        if (format.Length is 0 or > 128 || format is "General" or "@" || raw.Length > 128 ||
            !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n)) return raw;
        try
        {
            string code = FormatTokens(format);
            if (code == "[h]:mm:ss") return $"{(long)(n * 24)}:{TimeSpan.FromDays(n):mm\\:ss}";
            bool date = code.Contains('y') || code.Contains('d');
            bool time = code.Contains('h') || code.Contains(":ss");
            if (date || time)
            {
                var stamp = DateTime.FromOADate(n + (date1904 ? 1462 : n is > 0 and < 60 ? 1 : 0));
                string display = date ? "yyyy-MM-dd" : "";
                if (time) display += (date ? " " : "") + (!code.Contains('h') ? "mm:ss" : code.Contains('s') ? "HH:mm:ss" : "HH:mm");
                return stamp.ToString(display, CultureInfo.InvariantCulture);
            }
            if (format.Contains('[') || format.Contains('?') || !format.Contains('0') || format.Contains('_') || format.Contains('*')) return raw;
            return n.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException) { return raw; }
    }

    // 仅识别格式控制符，[Red]、"USD" 等颜色或单位中的 d 不代表日期。
    private static string FormatTokens(string format)
    {
        if (format.Equals("[h]:mm:ss", StringComparison.OrdinalIgnoreCase)) return "[h]:mm:ss";
        var result = new StringBuilder();
        for (int i = 0; i < format.Length; ++i)
        {
            char ch = format[i];
            if (ch == ';') break;
            if (ch is '\\' or '_' or '*') { i++; continue; }
            if (ch is '[' or '"')
            {
                i = format.IndexOf(ch == '[' ? ']' : '"', i + 1);
                if (i < 0) break;
                continue;
            }
            result.Append(char.ToLowerInvariant(ch));
        }
        return result.ToString();
    }

    internal static string IndexText(Sheet[] sheets)
    {
        static string Flat(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        var result = new StringBuilder();
        foreach (var sheet in sheets)
        {
            result.Append("# ").Append(Flat(sheet.Name)).Append('\n');
            foreach (var row in sheet.Rows)
            {
                result.Append(row.Number);
                foreach (var cell in row.Cells) result.Append('\t').Append(Flat(cell));
                result.Append('\n');
            }
        }
        return result.ToString();
    }
}
