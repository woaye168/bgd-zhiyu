using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Zhiyu;

var fixture = Directory.CreateTempSubdirectory("ZhiyuContent-");
string PathFor(string name) => Path.Combine(fixture.FullName, name);
static void Check(bool ok, string test)
{
    if (!ok) throw new InvalidOperationException(test);
    Console.WriteLine("OK " + test);
}

try
{
    foreach (string file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Samples")))
        File.Copy(file, PathFor(Path.GetFileName(file)));
    File.WriteAllText(PathFor("~$guide.docx"), "unreadable");
    File.WriteAllText(PathFor("corrupt.docx"), "unreadable");
    File.WriteAllBytes(PathFor("encrypted.xlsx"), [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1]);
    File.WriteAllText(PathFor("raw.txt"), "# 标题\r\n第二行\r\n匹配文本 <tag>", Encoding.Unicode);
    File.WriteAllText(PathFor("old.csv"), "id,name\n1,法师", CodePagesEncodingProvider.Instance.GetEncoding(936)!);
    File.WriteAllText(PathFor("readme.md"), "# 标题\n## 配置\n游戏数据");
    using (var archive = ZipFile.Open(PathFor("oversize.docx"), ZipArchiveMode.Create))
    using (var body = archive.CreateEntry("word/document.xml").Open())
    {
        byte[] buffer = new byte[1024 * 1024];
        for (int i = 0; i < 13; ++i) body.Write(buffer);
    }
    using var catalog = new Catalog([new Source("one", "资料", fixture.FullName)], "", [], false);
    using (var writer = File.Open(PathFor("guide.docx"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        await catalog.RefreshAsync(false, default);
    using (File.Open(PathFor("guide.docx"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

    Doc Get(string name) => catalog.Docs.Single(d => d.Path == name);
    string? Anchor(string query) => JsonSerializer.SerializeToElement(catalog.Search(query))[0].GetProperty("anchor").GetString();
    Check(catalog.Docs.Count == 9 && catalog.Docs.Count(d => d.Error != "") == 3,
        "skip temporary files, share read access, isolate invalid documents: " + catalog.Status);
    Check(Get("corrupt.docx").Error != "" && Get("encrypted.xlsx").Error.Contains("加密") && Get("oversize.docx").Error.Contains("上限"), "corrupt, encrypted and oversized");
    var doc = Get("guide.docx");
    Check(doc.Title == "技能手册" && doc.Text.Contains("**粗体**") && doc.Text.Contains("*斜体*") && doc.Text.Contains("~~作废~~"), "Word styles");
    Check(doc.Text.Contains("- 被动效果") && doc.Text.Contains("1. 战斗流程") && doc.Text.Contains("| 见习术士 | 123 |"), "lists and table");
    Check(doc.Text.Contains("[品牌资料](https://example.org/manual)") && !doc.Text.Contains("file://") && !doc.Text.Contains("![文字]"), "safe links");
    Check(doc.Text.Contains("![图片](media/1.png)") && catalog.Image(doc.Id, "media/1.png") is { Mime: "image/png" } &&
        catalog.Image(doc.Id, "../media/1.png") == null && catalog.Image(doc.Id, "readme.md") == null, "embedded image isolation");
    var workbook = Get("skills.xlsx");
    var sheets = workbook.Sheets!;
    Check(sheets is [{ Name: "技能", Rows.Length: 2 }, { Name: "怪物", Rows.Length: 1 }], "visible Excel sheets and rows only");
    Check(sheets[0].Rows[1].Cells.SequenceEqual(["00010", "", "疾风", "15.0%", "2024-02-29", "[公式无缓存值]"]), "numbers, hidden column, dates, no cache");
    Check(sheets[1].Rows[0].Number == 821 && sheets[1].Rows[0].Cells[26] == "山谷精灵", "sparse rows and columns");
    Check(Get("cache.xlsx").Text.Contains("共享字符串") && Get("cache.xlsx").Text.Contains("123.45"), "shared strings and cached formula");
    Check(Get("cache.xlsx").Text.Contains("5.60 USD") && Get("cache.xlsx").Text.Contains("12:00"), "Excel units and time format");
    Check(!catalog.Docs.Any(d => d.Text.Contains("仅限内部")) && JsonSerializer.SerializeToElement(catalog.Search("仅限内部")).GetArrayLength() == 0, "no hidden data, comments or deleted revisions");
    Check(Anchor("山谷精灵") == "x-1-821" && Anchor("匹配文本") == "t-3" && Anchor("见习术士") == "h-2", "Word, XLSX and TXT anchors");
    Check(Anchor("SKILL_1024") == "h-2", "exact game identifier in Word");
    Check(Anchor("法师") == "" && Anchor("游戏数据") == "h-2", "CSV and Markdown regression");
    Check(Catalog.IsIgnored("a/.git/test.txt", []) && Catalog.IsIgnored("abc\\~$test.xlsx", []) &&
        Catalog.IsIgnored("a/private/data.csv", ["private/"]) && !Catalog.IsIgnored("a/data.csv", ["private/"]), "shared ignore rules");
    var revision = catalog.Revision;
    await catalog.RefreshAsync(false, default);
    Check(revision == catalog.Revision && ReferenceEquals(Get("skills.xlsx"), workbook), "unchanged snapshot is reused");
    File.Copy(PathFor("guide.docx"), PathFor("corrupt.docx"), overwrite: true);
    await catalog.RefreshAsync(false, default);
    Check(Get("corrupt.docx").Error == "" && Get("corrupt.docx").Text == doc.Text, "recovered external save");
    using (File.Open(PathFor("skills.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await catalog.RefreshAsync(true, default);
        Check(Get("skills.xlsx").Error.Contains("独占") && Get("skills.xlsx").Sheets == null, "temporary exclusive lock");
        string locked = catalog.Revision;
        await catalog.RefreshAsync(false, default);
        Check(catalog.Revision == locked, "unchanged lock does not keep rebuilding");
    }
    await catalog.RefreshAsync(false, default);
    Check(Get("skills.xlsx").Text == workbook.Text, "unlock retries without timestamp change");

    File.WriteAllLines(PathFor("many.txt"), Enumerable.Repeat("数值预览", 400));
    File.WriteAllLines(PathFor("more.txt"), Enumerable.Repeat("数值预览", 400));
    await catalog.RefreshAsync(false, default);
    Check(JsonSerializer.SerializeToElement(catalog.Search("数值预览")).GetArrayLength() == 100, "bounded search");
    File.Copy(PathFor("cache.xlsx"), PathFor("large.xlsx"));
    using (var book = ZipFile.Open(PathFor("large.xlsx"), ZipArchiveMode.Update))
    {
        using var part = book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        part.SetLength(0);
        using var writer = new StreamWriter(part);
        writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (int number = 1; number <= 20_000; ++number)
            writer.Write($"<row r=\"{number}\"><c r=\"A{number}\"><v>{number}</v></c><c r=\"D{number}\" t=\"inlineStr\"><is><t>ITEM_{number}</t></is></c></row>");
        writer.Write("</sheetData></worksheet>");
    }
    await catalog.RefreshAsync(false, default);
    Check(Get("large.xlsx").Sheets![0].Rows.Length == 20_000 && Anchor("ITEM_20000") == "x-0-20000", "20,000-row workbook and last-row search");

    var local = new Source("local", "本地", PathFor("readme.md"));
    var missing = new Source("late", "稍后连接", PathFor("late.md"));
    var folder = new Source("folder", "首页目录", PathFor("folder"));
    Directory.CreateDirectory(folder.Path);
    var page = Path.Combine(folder.Path, "index.md");
    File.WriteAllText(page, "# 目录首页");
    int reads = 0;
    using (var grouped = new Catalog([folder], Path.Combine(folder.Path, ".", "index.md"), [], false) {
        Attributes = path => { reads++; return File.GetAttributes(path); }
    })
    {
        await grouped.RefreshAsync(false, default);
        Check(reads == 1 && grouped.Docs.Single().Id == grouped.HomeId && grouped.Docs.Single().SourceId == folder.Id,
            "directory home reuses its source entry");
    }
    using (var separate = new Catalog([folder], page, ["index.md"], false))
    {
        await separate.RefreshAsync(false, default);
        Check(separate.Docs.Single().SourceId == "__home" && separate.Docs.Single().Id == separate.HomeId,
            "explicit home outside the indexed files remains a single-file binding");
    }
    using (var partial = new Catalog([missing, local], local.Path, [], false) { PollInterval = TimeSpan.FromMilliseconds(20) })
    {
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        partial.Changed += () => recovered.TrySetResult();
        await partial.RefreshAsync(false, default);
        var available = partial.Docs.Single();
        Check(available.SourceId == local.Id && available.Id == partial.HomeId && partial.Status.Contains("无法读取"),
            "missing source leaves local docs and home available");
        File.AppendAllText(local.Path, "\n不应自动刷新此文件");
        File.WriteAllText(missing.Path, "# 重新连接");
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(partial.Docs is [{ Title: "重新连接" }, var retained] && ReferenceEquals(retained, available) &&
            !partial.Status.Contains("无法读取"), "delayed retry restores only the missing source while auto refresh is off");
    }

    int attempts = 0;
    var exhausted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using (var offline = new Catalog([missing], missing.Path, [], false) {
        PollInterval = TimeSpan.FromMilliseconds(2),
        Attributes = path => {
            int count = Interlocked.Increment(ref attempts);
            if (count == 6) exhausted.TrySetResult();
            if (count <= 6) throw new DirectoryNotFoundException();
            return File.GetAttributes(path);
        }
    })
    {
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        offline.Changed += () => restored.TrySetResult();
        await offline.RefreshAsync(false, default);
        await exhausted.Task.WaitAsync(TimeSpan.FromSeconds(6));
        await Task.Delay(200);
        Check(attempts == 6 && offline.Docs.Count == 0, "offline source stops after five retries and does not probe the home twice");
        offline.AutoRefresh = true;
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(offline.Docs.Single().Id == offline.HomeId, "normal refresh can recover after the limited retries");
    }

    // 模拟阻塞的共享盘：只在测试回调内等待，永不访问真实网络。
    using var release = new ManualResetEventSlim();
    var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var rebuilt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var slow = new Source("slow", "共享盘", "//test.invalid/share/slow.md");
    int probes = 0;
    using (var mixed = new Catalog([slow, local], slow.Path, [], false) {
        PollInterval = TimeSpan.FromMilliseconds(10),
        Attributes = path => {
            if (path == local.Path) return File.GetAttributes(path);
            if (Interlocked.Increment(ref probes) == 1) {
                blocked.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(5));
            } else { rebuilt.TrySetResult(); return FileAttributes.ReparsePoint; }
            throw new IOException("offline");
        }
    })
    {
        try
        {
            await mixed.RefreshAsync(false, default).WaitAsync(TimeSpan.FromSeconds(2));
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await mixed.RefreshAsync(true, default).WaitAsync(TimeSpan.FromSeconds(2));
            Check(!release.IsSet && probes == 1 && mixed.Docs.Single().SourceId == local.Id,
                "blocked network probe does not block local docs or spawn duplicate reads");
        }
        finally { release.Set(); }
        await rebuilt.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(probes == 2, "force rebuild runs after an in-flight network scan");
    }
    int stopped = 0;
    using (var leaving = new Catalog([missing], "", [], false) {
        PollInterval = TimeSpan.FromMilliseconds(20),
        Attributes = path => { Interlocked.Increment(ref stopped); throw new IOException("offline"); }
    }) await leaving.RefreshAsync(false, default);
    await Task.Delay(200);
    Check(stopped == 1, "disposing the catalog cancels delayed retries");
    Console.WriteLine("PASS Content");
}
finally
{
    if (fixture.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) && fixture.Name.StartsWith("ZhiyuContent-"))
        fixture.Delete(recursive: true);
}
