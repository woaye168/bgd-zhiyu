using System.Diagnostics;
using System.Text;
using Zhiyu;

var fixture = Directory.CreateTempSubdirectory("ZhiyuFiles-");
int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception("Failed: " + label);
    checks++;
}
void Reject<T>(Action attempt, string label) where T : Exception
{
    try { attempt(); }
    catch (T) { checks++; return; }
    throw new Exception("Expected " + typeof(T).Name + ": " + label);
}
try
{
    var root = fixture.CreateSubdirectory("文档源").FullName;
    string InRoot(string path) => Path.GetFullPath(Path.Combine(root, path));
    string Write(string file, string text = "example")
    {
        var full = InRoot(file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }
    var source = new Source("a", "项目", root);
    string[] ignore = ["ignored", "*.tmp.md", "sub/secret/*"];
    string Resolve(string path) => LocalFiles.Resolve(source, ignore, path);
    var doc = Write("sub/角色.MD");
    Write("sub/secret/角色.md"); Write("ignored/角色.md"); Write(".git/角色.md");
    Write("sub/角色.tmp.md"); Write("~$角色.docx"); Write("角色.exe");
    Write("角色.txt"); Write("参数.csv"); Write("需求.docx"); Write("装备.xlsx");
    var entries = LocalFiles.List(source, ignore, "", "");
    Check(entries.Count == 5 && entries.First().Folder && entries.First().Name == "sub", "folders first, five supported types");
    var search = LocalFiles.List(source, ignore, "", "角色");
    Check(search.Count == 2 && search.Any(e => e.Path == "sub/角色.MD" && e.Size == 7), "recursive filtered paths");
    Check(LocalFiles.List(source, ignore, "sub", "mD").Single().Path == "sub/角色.MD", "subdirectory filename query");
    Check(LocalFiles.DirectoryPath(source, ignore, "sub") == InRoot("sub"), "subdirectory path");
    Check(LocalFiles.DirectoryPath(source, ignore, "") == root && Resolve("sub\\角色.MD") == doc, "verified paths");
    foreach (var path in new[] { "../外部.md", "sub/../角色.txt", "sub//角色.MD", "sub./角色.MD", "sub /角色.MD",
        doc, "/角色.txt", "角色.txt:副本.md", "ignored/角色.md", "sub/secret/角色.md", "sub/角色.tmp.md", ".git/角色.md", "~$角色.docx", "角色.exe", "sub" })
        Reject<UnauthorizedAccessException>(() => Resolve(path), path);
    Reject<UnauthorizedAccessException>(() => LocalFiles.List(source with { Enabled=false }, [], "", ""), "disabled source");
    Reject<UnauthorizedAccessException>(() => LocalFiles.DirectoryPath(source, ignore, ".."), "directory escape");
    Reject<UnauthorizedAccessException>(() => LocalFiles.DirectoryPath(source, ignore, "ignored"), "ignored directory");
    var single = source with { Path=doc };
    Check(LocalFiles.List(single, [], "", "").Single().Path == "角色.MD", "single file listing");
    Check(LocalFiles.Resolve(single, [], "") == doc && LocalFiles.Resolve(single, [], "角色.MD") == doc, "single file resolution");
    Reject<UnauthorizedAccessException>(() => LocalFiles.Resolve(single, [], "other.md"), "single file sibling");
    Reject<UnauthorizedAccessException>(() => LocalFiles.DirectoryPath(single, [], ""), "single file cannot grant directory");

    var outside = fixture.CreateSubdirectory("outside").FullName;
    var external = Path.Combine(outside, "hidden.md");
    File.WriteAllText(external, "private");
    var junction = InRoot("linked");
    if (OperatingSystem.IsWindows())
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{outside}\"") { UseShellExecute=false })!;
        process.WaitForExit();
        Check(process.ExitCode == 0,"junction fixture created");
    }
    else Directory.CreateSymbolicLink(junction, outside);
    try
    {
        Reject<UnauthorizedAccessException>(() => Resolve("linked/hidden.md"), "junction traversal");
        Reject<UnauthorizedAccessException>(() => LocalFiles.DirectoryPath(source, [], "linked"), "junction directory");
        Reject<UnauthorizedAccessException>(() => LocalFiles.Resolve(source with { Path=InRoot("linked/hidden.md") }, [], ""), "junction ancestor");
        Check(LocalFiles.List(source, ignore, "", "hidden").Count == 0, "no linked subtree search");
        Reject<UnauthorizedAccessException>(() => new MarkdownFile(InRoot("linked/hidden.md")).Read(), "direct junction access");
    }
    finally { Directory.Delete(junction); }
    Check(File.ReadAllText(external) == "private", "junction target intact");

    Reject<ArgumentException>(() => new MarkdownFile(InRoot("参数.csv")), "CSV cannot be edited");
    var editor = new MarkdownFile(doc);
    var before = editor.Read();
    var originalWrite = File.GetLastWriteTimeUtc(doc);
    Check(editor.Save(before.Text, before.Version) == before, "unchanged no-op");
    File.WriteAllText(doc,"updated");
    File.SetLastWriteTimeUtc(doc, originalWrite);
    Reject<FileConflictException>(() => editor.Save("stale",before.Version), "same length and timestamp conflict");
    Check(File.ReadAllText(doc) == "updated", "conflict preserves external changes");
    var replacement = editor.Save("confirmed", editor.Read().Version);
    Check(replacement.Text == "confirmed" && replacement == editor.Read(), "confirmed overwrite with latest version");
    using (File.Open(doc, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        Reject<IOException>(() => editor.Read(), "exclusive read");
        Reject<IOException>(() => editor.Save("locked", replacement.Version), "exclusive save");
    }
    using (File.Open(doc, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        if (OperatingSystem.IsWindows()) Reject<IOException>(() => editor.Save("blocked", replacement.Version), "atomic replace blocked");
    }
    Check(File.ReadAllText(doc)=="confirmed" && !Directory.EnumerateFiles(InRoot("sub"), ".zhiyu-*.tmp").Any(), "failure leaves no staging files");
    File.SetAttributes(doc, FileAttributes.ReadOnly);
    try
    {
        Check(editor.Read().ReadOnly, "read-only metadata");
        Reject<UnauthorizedAccessException>(() => editor.Save("read only", replacement.Version), "read-only save");
    }
    finally { File.SetAttributes(doc, FileAttributes.Normal); }
    var moved = InRoot("moved.md");
    File.Move(doc, moved);
    Reject<FileConflictException>(() => editor.Save("recreated", replacement.Version), "moved file");
    Check(!File.Exists(doc), "save never creates missing target");
    File.Move(moved, doc);

    File.WriteAllText(doc, "A\r\nB\nC\rD");
    var mixed = editor.Save("A\nZ\nC\nD", editor.Read().Version);
    Check(mixed.Text == "A\r\nZ\nC\rD", "mixed line endings preserved when changing a line");
    if (OperatingSystem.IsWindows())
    {
        var timestamp = File.GetLastWriteTimeUtc(doc);
        File.Move(doc,moved);
        File.Copy(moved,doc);
        File.SetLastWriteTimeUtc(doc,timestamp);
        Reject<FileConflictException>(() => editor.Save("stale", mixed.Version), "replaced file identity even if bytes and time match");
    }

    var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936)!;
    foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, gbk })
    {
        File.WriteAllText(doc, "你好\r\n文档\r\n", encoding);
        var current = editor.Read();
        Check(current.Text == "你好\r\n文档\r\n", "decode " + encoding.WebName);
        Check(editor.Save("你好\n文档\n",current.Version) == current, "textarea no-op " + encoding.WebName);
        editor.Save("游戏\n策划\n",current.Version);
        Check(File.ReadAllBytes(doc).SequenceEqual(encoding.GetPreamble().Concat(encoding.GetBytes("游戏\r\n策划\r\n"))), "preserve BOM, code page and CRLF " + encoding.WebName);
    }
    var legacy = editor.Read();
    Reject<InvalidDataException>(() => editor.Save("🏝️", legacy.Version), "lossy encoding refused");
    Check(editor.Read() == legacy, "encoding error preserves content");
    var saves = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => {
        try { new MarkdownFile(doc).Save($"并发{i}", legacy.Version); return 1; }
        catch (FileConflictException) { return 0; }
    })));
    Check(saves.Sum() == 1, "one concurrent writer succeeds");
    Console.WriteLine($"LocalFiles and MarkdownFile: {checks} checks passed");
}
finally { fixture.Delete(recursive:true); }
