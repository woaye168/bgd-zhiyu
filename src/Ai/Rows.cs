using System.Text;
using System.Text.Json;

namespace Zhiyu;

public sealed partial class AiService
{
    private readonly record struct RowMarker(int Offset, string Anchor);

    private static IEnumerable<(int Number, string Value)> TextRows(string text)
    {
        using var reader = new StringReader(text);
        int row = 0;
        while (reader.ReadLine() is { } line) yield return (++row, line);
    }

    // Preserve sparse spreadsheet row numbers. The flattened display text is not a
    // reliable map back to source rows, particularly when cells contain newlines.
    private static IEnumerable<Passage> SplitRows(AiDoc doc, CancellationToken ct)
    {
        if (doc.Format == "txt")
        {
            foreach (var p in Pack(TextRows(doc.Text), doc.Title, "t-")) yield return p;
            yield break;
        }
        var sheets = doc.Sheets ?? [];
        for (int i = 0; i < sheets.Length; i++)
        {
            var sheet = sheets[i];
            var rows = sheet.Rows.Select(r => (r.Number, $"{r.Number}\t" + string.Join('\t', r.Cells)
                .Replace('\r', ' ').Replace('\n', ' ')));
            foreach (var p in Pack(rows, $"{doc.Title} / {sheet.Name}", $"x-{i}-")) yield return p;
        }

        IEnumerable<Passage> Pack(IEnumerable<(int Number, string Value)> rows, string title, string prefix)
        {
            var text = new StringBuilder();
            List<RowMarker> markers = [];
            Passage Chunk() => new(doc.Id, title, markers[0].Anchor, text.ToString()) { Rows = markers.ToArray() };
            foreach (var (number, line) in rows)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line)) continue;
                int start = 0;
                while (start < line.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = Math.Min(480, line.Length - start);
                    if (start + count < line.Length && char.IsHighSurrogate(line[start + count - 1])) count--;
                    if (text.Length > 0 && (text.Length + count + 1 > 480 || markers.Count >= 24))
                    {
                        yield return Chunk();
                        text.Clear();
                        markers.Clear();
                    }
                    if (text.Length > 0) text.Append('\n');
                    markers.Add(new(text.Length, prefix + number));
                    text.Append(line, start, count);
                    start += count;
                    if (start < line.Length) start -= 40;
                }
            }
            if (markers.Count > 0) yield return Chunk();
        }
    }

    private static string Locate(Passage p, string query)
    {
        if (p.Rows is not { Length: > 1 } rows) return p.Anchor;
        query = query.Trim();
        int position = p.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (position >= 0) return rows.Last(r => r.Offset <= position).Anchor;
        // The neural ranker selects the block. Prefer a matching identifier or phrase
        // inside that block; if all row scores tie, retain its actual first row.
        query = query[..Math.Min(256, query.Length)];
        var terms = System.Text.RegularExpressions.Regex.Matches(query, @"[a-zA-Z0-9_.-]{2,}|(?=([\u3400-\u9fff]{2}))")
            .Select(m => m.Length == 0 ? m.Groups[1].Value : m.Value).Distinct().ToArray();
        int best = 0;
        string anchor = p.Anchor;
        for (int i = 0; i < rows.Length; i++)
        {
            var line = p.Text[rows[i].Offset..(i + 1 < rows.Length ? rows[i + 1].Offset : p.Text.Length)];
            int score = terms.Sum(t => line.Contains(t, StringComparison.OrdinalIgnoreCase) ? t.Length : 0);
            if (score <= best) continue;
            best = score;
            anchor = rows[i].Anchor;
        }
        return anchor;
    }

    private sealed partial class ToolContext
    {
        private static bool RowRange(JsonElement args, int offset, out int first, out int last)
        {
            static int Row(JsonElement args, string name, int fallback)
            {
                if (!args.TryGetProperty(name, out var v)) return fallback;
                return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1;
            }
            int start = Row(args, "startRow", 1);
            last = Row(args, "endRow", int.MaxValue);
            first = Math.Max(offset + 1, start);
            return start > 0 && last >= first;
        }

        private ToolResult PlainText(AiDoc doc, int first, int last, int limit)
        {
            var text = new StringBuilder();
            var lines = new List<object>();
            int? nextOffset = null;
            foreach (var (row, line) in TextRows(doc.Text))
            {
                token.ThrowIfCancellationRequested();
                if (row < first) continue;
                if (row > last) break;
                if (lines.Count >= limit || lines.Count > 0 && text.Length + line.Length > 6000)
                { nextOffset = row - 1; break; }
                var anchor = $"t-{row}";
                int number = Cite(doc.Id, $"{doc.Title} / 第 {row} 行", anchor);
                lines.Add(new { row, anchor, number });
                if (lines.Count > 1) text.Append('\n');
                text.Append(line.AsSpan(0, Math.Min(line.Length, 6000)));
                if (line.Length > 6000) text.Append("…（长行已截断，可调用 search_docs 定位其余内容）");
            }
            return new(new { text = text.ToString(), lines, nextOffset }, $"{doc.Title} · 已读取 {lines.Count} 行");
        }

        private ToolResult Workbook(AiDoc doc, int offset, int limit)
        {
            var book = doc.Sheets ?? [];
            var sheets = book.Skip(offset).Take(limit).Select((sheet, i) => new
            {
                sheetIndex = i + offset, name = sheet.Name, count = sheet.Rows.Length,
                firstRow = sheet.Rows.FirstOrDefault()?.Number, lastRow = sheet.Rows.LastOrDefault()?.Number
            }).ToArray();
            return new(new { sheets, count = book.Length, number = Cite(doc.Id, doc.Title, ""),
                nextOffset = offset + sheets.Length < book.Length ? (int?)(offset + sheets.Length) : null },
                $"{doc.Title} · 共 {book.Length} 张可见工作表");
        }

        private ToolResult Worksheet(AiDoc doc, JsonElement args, int first, int last, int limit, string query)
        {
            var book = doc.Sheets ?? [];
            if (book.Length == 0) return Error("此文档没有可读取的工作表");
            var name = Field(args, "sheet");
            int index = name.Length == 0 ? (book.Length == 1 ? 0 : -1) :
                Array.FindIndex(book, s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (args.TryGetProperty("sheetIndex", out var sheetIndex))
            {
                if (sheetIndex.ValueKind != JsonValueKind.Number || !sheetIndex.TryGetInt32(out var n) ||
                    name.Length > 0 && n != index) return Error("工作表名称和序号无效或不一致，请用 get_outline 确认");
                index = n;
            }
            if (index < 0 || index >= book.Length) return Error("请用 get_outline 确认工作表名 sheet 或从零开始的 sheetIndex");
            var sheet = book[index];
            List<object> rows = [];
            int? nextOffset = null;
            int chars = 0;
            foreach (var row in sheet.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (row.Number < first) continue;
                if (row.Number > last) break;
                if (query.Length > 0 && !row.Cells.Any(c => c.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                int length = row.Cells.Sum(c => c.Length + 3);
                if (rows.Count >= limit || rows.Count > 0 && chars + length > 10000)
                { nextOffset = row.Number - 1; break; }
                if (length > 10000) return Error($"第 {row.Number} 行过长，请在工作表中查看");
                string anchor = $"x-{index}-{row.Number}";
                int number = Cite(doc.Id, $"{doc.Title} / {sheet.Name} / 第 {row.Number} 行", anchor);
                rows.Add(new { row = row.Number, cells = row.Cells, anchor, number });
                chars += length;
            }
            return new(new { sheet = sheet.Name, sheetIndex = index, rows, nextOffset }, $"{doc.Title} / {sheet.Name} · 返回 {rows.Count} 行");
        }
    }
}
