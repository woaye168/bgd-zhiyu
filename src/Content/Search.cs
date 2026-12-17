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
            var sections = snapshot.Entries[doc.Id].Sections;
            bool inName = doc.Path.Contains(query, comparison);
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
                if (group.Count == limit) continue;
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
