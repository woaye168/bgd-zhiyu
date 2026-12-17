using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Zhiyu;

public sealed partial class AiService
{
    private static readonly object[] ToolDefinitions = BuildDefinitions();
    private static readonly HashSet<string> ToolNames = ToolDefinitions.Select(tool =>
        JsonSerializer.SerializeToElement(tool).GetProperty("name").GetString()!).ToHashSet();

    private static object[] BuildDefinitions()
    {
        object Tool(string name, string description, object properties, params string[] required) => new
        {
            type = "function", name, description, strict = false,
            parameters = new { type = "object", properties, required, additionalProperties = false }
        };
        var id = new { type = "string", description = "当前库的文档 id，不是文件路径" };
        var offset = new { type = "integer", minimum = 0, description = "从 0 开始，翻页时传上次结果的 nextOffset" };
        var limit = new { type = "integer", minimum = 1, description = "本页最多返回条数" };
        var query = new { type = "string", description = "要查找的内容" };
        var sheet = new { type = "string", description = "XLSX 工作表名，可用 sheetIndex 代替" };
        var sheetIndex = new { type = "integer", minimum = 0, description = "get_outline 返回的可见表序号" };
        var startRow = new { type = "integer", minimum = 1, description = "原始起始行号，含该行" };
        var endRow = new { type = "integer", minimum = 1, description = "原始结束行号，含该行" };
        return [
            Tool("list_sources", "分页列出本库文件、文档源名称与文档 id", new { offset, limit }),
            Tool("search_docs", "在本库混合检索正文或仅按关键词搜索，最多 8 段", new { query,
                mode = new { type = "string", @enum = new[] { "hybrid", "keyword" } }, top_k = limit }, "query"),
            Tool("get_doc", "Markdown / DOCX 按字符偏移分页读取。TXT 按原行号读取，offset 是零基行偏移", new { id, offset, limit, startRow, endRow }, "id"),
            Tool("get_outline", "列出 Markdown / DOCX 标题锚点或 XLSX 可见工作表与原始行范围", new { id, offset, limit }, "id"),
            Tool("get_section", "读取指定标题下的正文，offset 为段内字符偏移", new { id, anchor = new { type = "string", description = "get_outline 中的 h-N" }, offset, limit }, "id", "anchor"),
            Tool("read_csv", "分页读取 CSV 逻辑行（含表头）或 XLSX 指定工作表的可见行，单页最多 50 行", new { id, sheet, sheetIndex, startRow, endRow, offset, limit }, "id"),
            Tool("search_csv", "检索 CSV 或指定 XLSX 工作表，offset 是原表零基行偏移，结果保留原始行号", new { id, query, sheet, sheetIndex, startRow, endRow, offset, limit }, "id", "query")
        ];
    }

    private sealed record Citation(string id, string title, string anchor, int number);
    private sealed record ToolResult(object Body, string Summary, bool Ok = true);

    // One immutable view per question. No tool accepts a filesystem path, including CSV tools.
    private sealed partial class ToolContext(AiService service, AiDoc[] docs, Passage[] passages, Metrics metrics, CancellationToken token)
    {
        public List<Citation> Sources { get; } = [];
        public AiDoc? Find(string id) => docs.FirstOrDefault(d => d.Id == id);

        public static object Describe(AiDoc d) => new { id = d.Id, title = d.Title[..Math.Min(90, d.Title.Length)], format = d.Format };

        public string Prompt()
        {
            string prompt = Instructions;
            if (docs.Length is > 0 and <= 24)
            {
                var catalog = JsonSerializer.Serialize(docs.Select(Describe), ContextJson);
                if (catalog.Length <= 3200) prompt += "\n本库目录：" + catalog;
            }
            return prompt;
        }

        private int Cite(string id, string title, string anchor)
        {
            lock (Sources)
            {
                int index = Sources.FindIndex(s => s.id == id && s.anchor == anchor);
                if (index >= 0) return index + 1;
                Sources.Add(new(id, title, anchor, Sources.Count + 1));
                return Sources.Count;
            }
        }

        // Keep the highest-ranked occurrence. Merge consecutive chunks only when
        // they share a section and really are neighbours in the index snapshot.
        private static IEnumerable<Passage> Consolidate(Passage[] indexed, Passage[] hits)
        {
            var seen = new HashSet<(string, string, string)>();
            var selected = new HashSet<Passage>(hits, ReferenceEqualityComparer.Instance);
            foreach (var hit in hits)
            {
                if (!selected.Remove(hit) || !seen.Add((hit.Id, hit.Anchor, hit.Text))) continue;
                int index = Array.FindIndex(indexed, item => ReferenceEquals(item, hit));
                var text = hit.Text;
                for (int i = index - 1; i >= 0 && text.Length < 1150; i--)
                {
                    var prior = indexed[i];
                    if (prior.Id != hit.Id || prior.Anchor != hit.Anchor || !selected.Remove(prior)) break;
                    if (seen.Add((prior.Id, prior.Anchor, prior.Text))) text = Join(prior.Text, text);
                }
                for (int i = index + 1; index >= 0 && i < indexed.Length && text.Length < 1150; i++)
                {
                    var next = indexed[i];
                    if (next.Id != hit.Id || next.Anchor != hit.Anchor || !selected.Remove(next)) break;
                    if (seen.Add((next.Id, next.Anchor, next.Text))) text = Join(text, next.Text);
                }
                yield return hit with { Text = text };
            }

            static string Join(string left, string right)
            {
                int overlap = Math.Min(40, Math.Min(left.Length, right.Length));
                while (overlap > 0 && !left.AsSpan(^overlap).SequenceEqual(right.AsSpan(0, overlap))) overlap--;
                return left + (overlap >= 8 ? right[overlap..] : "\n" + right);
            }
        }

        private static ToolResult Error(string message) => new(new { error = message }, message, false);
        private static int Number(JsonElement args, string name, int fallback, int min, int max) =>
            args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n)
                ? Math.Clamp(n, min, max) : fallback;

        public ToolResult Execute(string name, string arguments)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var json = JsonDocument.Parse(arguments);
                var args = json.RootElement;
                if (args.ValueKind != JsonValueKind.Object) return Error("请传入 JSON 对象");
                int offset = Number(args, "offset", 0, 0, int.MaxValue);
                int Limit(int fallback, int max) => Number(args, "limit", fallback, 1, max);
                string query = Field(args, "query").Trim();
                if (name == "list_sources")
                {
                    var files = docs.Skip(offset).Take(Limit(30, 60)).Select(d => new
                    {
                        id = d.Id, title = d.Title, sourceId = d.SourceId, source = d.SourceName,
                        path = Path.IsPathRooted(d.Path) ? Path.GetFileName(d.Path) : d.Path,
                        format = d.Format
                    }).ToArray();
                    int? nextOffset = offset + files.Length < docs.Length ? offset + files.Length : null;
                    return new(new { files, count = docs.Length, nextOffset }, $"列出 {files.Length} 个文件，共 {docs.Length} 个");
                }
                if ((name is "search_docs" or "search_csv") && query.Length == 0) return Error("缺少检索内容 query");
                if (name == "search_docs")
                {
                    var indexed = passages.Length > 0 ? passages : docs.SelectMany(d => Split(d, token)).ToArray();
                    var ranked = service.Rank(query, token, indexed, Field(args, "mode") == "keyword", metrics.Search);
                    var hits = Consolidate(indexed, ranked)
                        .Take(Number(args, "top_k", 5, 1, 8)).Select(p =>
                        {
                            var anchor = Locate(p, query);
                            return new { id = p.Id, title = p.Title, anchor, text = p.Text, format = Find(p.Id)?.Format,
                                number = Cite(p.Id, p.Title, anchor) };
                        }).ToArray();
                    return new(new { hits }, $"找到 {hits.Length} 段相关内容");
                }
                if (Find(Field(args, "id")) is not { } doc) return Error("文档不在当前知识库，请先用 list_sources 查询有效 id");
                if (doc.Format == "xlsx" && name == "get_outline") return Workbook(doc, offset, Limit(40, 80));
                bool plain = doc.Format == "txt";
                if (plain && name != "get_doc") return Error("TXT 纯文本请使用 get_doc 按行读取");
                if (plain || name is "read_csv" or "search_csv")
                {
                    if (offset == int.MaxValue || !RowRange(args, offset, out int first, out int last)) return Error("行范围无效，请使用从 1 开始的原始行号");
                    int limit = Limit(plain ? 30 : 15, 50);
                    if (plain) return PlainText(doc, first, last, limit);
                    string filter = name == "search_csv" ? query : "";
                    if (doc.Format == "xlsx") return Worksheet(doc, args, first, last, limit, filter);
                    if (!doc.IsCsv) return Error("请提供 CSV 或 XLSX 文档的 id");
                    return Csv(doc, filter, first - 1, last, limit);
                }
                if (doc.IsCsv || doc.Format == "xlsx") return Error("请使用 read_csv 或 search_csv 按行读取此表格");
                var sections = Catalog.SectionsOf(doc.Text);
                if (name == "get_outline")
                {
                    var headings = sections.Skip(offset).Take(Limit(40, 80)).Select((section, i) => new
                    {
                        anchor = $"h-{offset + i + 1}", title = section.Heading
                    }).ToArray();
                    int? nextOffset = offset + headings.Length < sections.Length ? offset + headings.Length : null;
                    return new(new { number = Cite(doc.Id, doc.Title, ""), headings, nextOffset }, $"{doc.Title} · {headings.Length} 个标题");
                }
                int start = 0, end = doc.Text.Length;
                if (name == "get_section")
                {
                    string anchor = Field(args, "anchor").TrimStart('#');
                    if (!anchor.StartsWith("h-", StringComparison.Ordinal) || !int.TryParse(anchor.AsSpan(2), out var n)
                        || n < 1 || n > sections.Length) return Error("章节不存在，请先用 get_outline 查询锚点");
                    start = sections[n - 1].Start;
                    if (n < sections.Length) end = sections[n].Start;
                }
                if (offset >= end - start) return Error("已到文档末尾或偏移超出范围");
                int pos = start + offset, stop = Math.Min(end, pos + Limit(4000, 6000));
                if (stop < end && char.IsHighSurrogate(doc.Text[stop - 1])) stop++;
                int heading = Array.FindLastIndex(sections, s => s.Start <= pos);
                string target = heading < 0 ? "" : $"h-{heading + 1}";
                string title = heading < 0 || sections[heading].Heading == doc.Title ? doc.Title : $"{doc.Title} / {sections[heading].Heading}";
                int number = Cite(doc.Id, title, target);
                // A page can span several headings. Assign each a real reference so the model can cite it precisely.
                var headingsOnPage = sections.Select((s, i) => (s, i)).Where(x => x.s.Start > pos && x.s.Start < stop)
                    .Take(24).Select(x => new { title = x.s.Heading, anchor = $"h-{x.i + 1}",
                        number = Cite(doc.Id, $"{doc.Title} / {x.s.Heading}", $"h-{x.i + 1}") }).ToArray();
                return new(new { number, title, anchor = target, headingsOnPage, text = doc.Text[pos..stop],
                    nextOffset = stop < end ? (int?)(stop - start) : null }, $"{title} · 已读取 {stop - pos} 字符");
            }
            catch (JsonException) { return Error("工具参数不是有效 JSON，请修正后重试"); }
            catch (MalformedLineException) { return Error("CSV 引号或分隔符格式异常，无法可靠读取"); }
        }

        private ToolResult Csv(AiDoc doc, string query, int offset, int last, int limit)
        {
            using var parser = new TextFieldParser(new StringReader(doc.Text))
            {
                HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false
            };
            parser.SetDelimiters(",");
            List<object> rows = [];
            int row = 0, chars = 0;
            int? nextOffset = null;
            while (row < last && !parser.EndOfData)
            {
                token.ThrowIfCancellationRequested();
                if (rows.Count == limit || chars >= 8000) { nextOffset = row; break; }
                if (parser.ReadFields() is not { } cells) break;
                if (++row <= offset || query.Length != 0 && !cells.Any(c => c.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                int length = cells.Sum(c => c.Length + 3);
                if (rows.Count > 0 && chars + length > 10000) { nextOffset = row - 1; break; }
                if (length > 10000) return Error($"第 {row} 行过长，请在原表中查看这一行");
                rows.Add(new { row, cells });
                chars += length;
            }
            return new(new { number = Cite(doc.Id, doc.Title, ""), rows, nextOffset }, $"{doc.Title} · 返回 {rows.Count} 行");
        }
    }
}
