namespace Zhiyu;

public sealed partial class Catalog
{
    public sealed record Section(int Start, string Heading);

    // 标题编号与阅读页保持一致，代码围栏里的 # 不参与编号。
    public static Section[] SectionsOf(string text)
    {
        List<Section> result = [];
        int fenceSize = 0, previousStart = -1;
        char fence = '\0';
        for (int offset = 0; offset < text.Length;)
        {
            var start = offset;
            var newline = text.IndexOf('\n', start);
            offset = newline < 0 ? text.Length : newline + 1;
            var raw = text.AsSpan(start, offset - start).TrimEnd();
            var line = raw.TrimStart(' ');
            if (line.IsEmpty || raw.Length - line.Length > 3)
            {
                previousStart = -1;
                continue;
            }
            if (line[0] is '`' or '~')
            {
                int count = line.Length - line.TrimStart(line[0]).Length;
                if (fenceSize == 0 && count >= 3)
                {
                    fence = line[0];
                    fenceSize = count;
                    previousStart = -1;
                    continue;
                }
                if (fenceSize != 0 && fence == line[0] && count >= fenceSize && count == line.Length)
                {
                    fenceSize = 0;
                    continue;
                }
            }
            if (fenceSize != 0) continue;
            int level = line.Length - line.TrimStart('#').Length;
            if (level is >= 1 and <= 6 && (level == line.Length || line[level] is ' ' or '\t'))
            {
                var title = line[level..].Trim().ToString();
                result.Add(new(start, title));
                previousStart = -1;
            }
            else if (previousStart >= 0 && line[0] is '=' or '-' && line.TrimStart(line[0]).IsEmpty)
            {
                result.Add(new(previousStart, text[previousStart..start].Trim()));
                previousStart = -1;
            }
            else previousStart = start;
        }
        return result.ToArray();
    }

    public object Search(string query)
    {
        var snapshot = _snapshot;
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<object>();
        query = query.Trim();
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        const int limit = 100;
        List<object> headings = [], contents = [];
        foreach (var doc in snapshot.Docs)
        {
            if (doc.Error.Length > 0) continue;
            var sections = snapshot.Entries[doc.Id].Sections;
            bool inName = doc.Path.Contains(query, comparison);
            if (doc.Sheets is { } sheets)
            {
                for (int s = 0; s < sheets.Length; ++s)
                {
                    var sheet = sheets[s];
                    var label = $"{doc.Title} · {sheet.Name}";
                    if (inName || sheet.Name.Contains(query, comparison))
                    {
                        int number = sheet.Rows.FirstOrDefault()?.Number ?? 1;
                        headings.Add(new { id = doc.Id, title = label, anchor = $"x-{s}-{number}", snippet = doc.Path });
                        if (headings.Count == limit) return headings.ToArray();
                        inName = false;
                    }
                    if (contents.Count >= limit) continue;
                    foreach (var row in sheet.Rows)
                    {
                        int match = Array.FindIndex(row.Cells, value => value.Contains(query, comparison));
                        if (match < 0) continue;
                        string value = row.Cells[match];
                        int start = Math.Max(0, value.IndexOf(query, comparison) - 38);
                        string snippet = value[start..Math.Min(value.Length, start + 145)];
                        contents.Add(new { id = doc.Id, title = $"{label} · 第 {row.Number} 行", anchor = $"x-{s}-{row.Number}", snippet });
                        if (contents.Count >= limit) break;
                    }
                }
                continue;
            }
            if (doc.Path.EndsWith(".txt", comparison))
            {
                int number = 0;
                foreach (var line in doc.Text.AsSpan().EnumerateLines())
                {
                    if (!inName && contents.Count >= limit) break;
                    number++;
                    int match = line.IndexOf(query, comparison);
                    if (!inName && match < 0) continue;
                    int start = Math.Max(match - 38, 0);
                    var snippet = line[start..Math.Min(line.Length, start + 145)].ToString();
                    var group = inName ? headings : contents;
                    group.Add(new { id = doc.Id, title = $"{doc.Title} · 第 {number} 行", anchor = $"t-{number}", snippet });
                    inName = false;
                    if (headings.Count == limit) return headings.ToArray();
                    if (contents.Count >= limit) break;
                }
                continue;
            }
            for (var i = 0; i <= sections.Length; i++)
            {
                int start = i == 0 ? 0 : sections[i - 1].Start;
                int end = i == sections.Length ? doc.Text.Length : sections[i].Start;
                if (end == start && sections.Length > 0) continue;
                int found = doc.Text.IndexOf(query, start, end - start, comparison);
                if (found < 0 && !inName) continue;
                var heading = i == 0 ? "" : sections[i - 1].Heading;
                var group = heading.Contains(query, comparison) || inName ? headings : contents;
                inName = false;
                if (group.Count >= limit) continue;
                var title = heading.Length == 0 || heading == doc.Title ? doc.Title : $"{doc.Title} · {heading}";
                int left = Math.Max(found - 38, start);
                var snippet = doc.Text[left..Math.Min(end, left + 145)].Trim().Replace('\n', ' ').Replace('\r', ' ');
                group.Add(new { id = doc.Id, title, anchor = i == 0 ? "" : $"h-{i}", snippet });
                if (headings.Count == limit) return headings.ToArray();
            }
        }
        return headings.Concat(contents).Take(limit).ToArray();
    }
}
