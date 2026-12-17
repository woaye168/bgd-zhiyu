using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zhiyu;

internal sealed partial class Dashboard
{
    private sealed record FileTool(string Id,string Name,string[] Extensions,bool CanWrite,Action<string> Launch);
    private readonly Dictionary<string,EditorWindow> editors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileTool> tools = [];
    private FileTool? ToolFor(string file) => tools.FirstOrDefault(t =>
        t.Extensions.Contains(Path.GetExtension(file),StringComparer.OrdinalIgnoreCase));

    private void RegisterTools() => tools.Add(new("markdown-editor","知屿编辑器",[".md"],true,OpenMarkdown));

    private void OpenMarkdown(string path)
    {
        if (editors.TryGetValue(path,out var existing)) {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState=FormWindowState.Normal;
            existing.Activate();
            return;
        }
        var editor = new EditorWindow(view.CoreWebView2.Environment,path, () => PostChange(async () => {
            foreach (var site in sites.Values.Where(s=>s.ContainsPath(path))) {
                try { await site.RefreshAsync(); }
                catch (Exception e) { store.Log("刷新文档失败："+e.Message); }
            }
        }));
        editor.FormClosed += (_,_)=>editors.Remove(path);
        editors.Add(path,editor);
        editor.Show();
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct OpenAsInfo { public string File; public string? Class; public uint Flags; }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int SHOpenWithDialog(IntPtr hwnd, ref OpenAsInfo info);

    private static void Reveal(string path)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")) {
            UseShellExecute = false, Arguments = $"/select,\"{path}\""
        };
        Process.Start(start)?.Dispose();
    }

    private async Task<object?> FileActionAsync(Library lib,string sourceId,string relative,string query,string verb)
    {
        var source = lib.Sources.FirstOrDefault(s => s.Id==sourceId) ?? throw new IOException("文档源不存在，请刷新");
        var single = File.Exists(source.Path);
        if (verb=="list") {
            var rows = await Task.Run(()=>LocalFiles.List(source,lib.Ignore,relative,query));
            return new { single, entries = rows.Select(row=>new {row.Name,row.Path,row.Folder,row.Size,row.Modified,
                plugin=row.Folder ? "" : ToolFor(row.Path)?.Name ?? ""}).ToArray() };
        }
        if (verb=="folder" && !single) {
            Open(LocalFiles.DirectoryPath(source,lib.Ignore,relative));
            return null;
        }
        var file = LocalFiles.Resolve(source,lib.Ignore,relative);
        var plugin = ToolFor(file);
        switch (verb) {
            case "folder": case "reveal": Reveal(file); break;
            case "copy": Clipboard.SetText(file); break;
            case "choose": {
                var info = new OpenAsInfo {File=file,Flags=4}; // OAIF_EXEC
                var result = SHOpenWithDialog(Handle,ref info);
                if (result<0 && result!=unchecked((int)0x800704C7)) Marshal.ThrowExceptionForHR(result);
                break;
            }
            case "auto" when plugin==null: case "default": Open(file); break;
            case "auto": case "plugin":
                if (plugin==null) throw new InvalidOperationException("没有适用于此文档的内置工具");
                if (updates.Current.State=="downloading") throw new InvalidOperationException("正在更新，稍后再打开编辑器");
                plugin.Launch(file); break;
            case "read": {
                if (!source.Enabled) throw new InvalidOperationException("请先启用此文档源");
                await Start(lib);
                var site=sites[lib.Id];
                string docPath=single?Path.GetFileName(file):Path.GetRelativePath(source.Path,file).Replace('\\','/');
                Doc? Find() => site.Catalog.Docs.FirstOrDefault(d=>d.SourceId==source.Id && d.Path.Equals(docPath,StringComparison.OrdinalIgnoreCase));
                if (Find()==null) await site.RefreshAsync();
                var doc=Find() ?? throw new FileNotFoundException("未索引此文件，请检查文件及忽略规则");
                Open(site.Urls[0]+"?doc="+Uri.EscapeDataString(doc.Id));
                break;
            }
            default: throw new ArgumentException("未知的文件操作");
        }
        return null;
    }
}
