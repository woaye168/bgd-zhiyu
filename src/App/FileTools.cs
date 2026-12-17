using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace Zhiyu;

internal sealed partial class Dashboard
{
    private sealed record FileTool(string Id,string Name,string[] Extensions,bool CanWrite,Action<string,Library,Source> Launch);
    private readonly Dictionary<string,EditorWindow> editors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileTool> tools = [];
    private FileTool? ToolFor(string file) => tools.FirstOrDefault(t =>
        t.Extensions.Contains(Path.GetExtension(file),StringComparer.OrdinalIgnoreCase));

    private void RegisterTools() => tools.Add(new("markdown-editor","知屿编辑器",[".md"],true,OpenMarkdown));

    private void OpenMarkdown(string path, Library library, Source source)
    {
        if (editors.TryGetValue(path,out var existing)) {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState=FormWindowState.Normal;
            existing.Activate();
            return;
        }
        Task<string> LoadImage(string relative)
        {
            // Re-resolve the grant when a document source has changed since opening the window.
            var current = store.Items.FirstOrDefault(lib => lib.Id==library.Id);
            var grant = current?.Sources.FirstOrDefault(s => s.Id==source.Id && s.Enabled && s.Path==source.Path);
            if (current==null || grant==null) throw new UnauthorizedAccessException("图片所在文档源已关闭或变更");
            return Task.Run(()=>EditorImages.Read(grant,current.Ignore,path,relative));
        }
        var editor = new EditorWindow(view.CoreWebView2.Environment,path, LoadImage, () => PostChange(async () => {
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

    private sealed record FolderView(Library Library,Source Source,string Path,string Query,bool Single,
        IReadOnlyList<FileEntry> Files);
    private sealed record BrowserRow(string Name,string Path,bool Folder,long Size,DateTime Modified,string Plugin);
    private sealed record BrowserPage(bool Single,BrowserRow[] Entries,int Total,int Page,int PageSize);
    [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int StrCmpLogicalW(string lhs, string rhs);
    private static void PrepareList()
    {
        // Warm only shared sort and serialization code. Do not open a source before the user asks.
        _ = StrCmpLogicalW("资料2","资料10");
        _ = JsonSerializer.Serialize(new BrowserPage(false,[new("","",false,0,DateTime.Now,"")],1,0,50),Store.Json);
    }
    private FolderView? fileView;
    private CancellationTokenSource? fileScan;

    private async Task<object> FilePageAsync(Library library, JsonElement data)
    {
        string Field(string key) => data.TryGetProperty(key,out var value) ? value.GetString() ?? "" : "";
        var source = library.Sources.Single(s=>s.Id==Field("sourceId"));
        string path=Field("path"), query=Field("query"), filter=Field("filter"), sort=Field("sort");
        bool reverse=data.TryGetProperty("reverse",out var rev) && rev.GetBoolean();
        int requested=data.TryGetProperty("page",out var page) ? page.GetInt32() : 0;
        var previous=fileView;
        if (previous?.Library!=library || previous.Source!=source || previous.Path!=path || previous.Query!=query) previous=null;
        fileScan?.Cancel();
        using var pending=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        fileScan=pending;
        var ct=pending.Token;
        try {
            var result=await Task.Run(()=> {
                var current=previous;
                if (current==null || Field("refresh")!="view") {
                    var files=LocalFiles.List(source,library.Ignore,path,query,ct,sorted:false);
                    ct.ThrowIfCancellationRequested();
                    if (current != null && Field("refresh")=="poll" && files.SequenceEqual(current.Files))
                        return (current, (object)new { unchanged=true });
                    current=new FolderView(library,source,path,query,File.Exists(source.Path),files);
                }
                var direction=reverse ? -1 : 1;
                int Compare(FileEntry a, FileEntry b) {
                    if (a.Folder!=b.Folder) return a.Folder ? -1 : 1;
                    int delta=sort switch {"size"=>a.Size.CompareTo(b.Size),"modified"=>a.Modified.CompareTo(b.Modified),_=>0};
                    if (delta==0) delta=StrCmpLogicalW(a.Name,b.Name);
                    if (delta==0) delta=StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path);
                    return delta*direction;
                }
                var ordered = current.Files.Where(x=>filter=="" || x.Folder || x.Name.EndsWith("."+filter,StringComparison.OrdinalIgnoreCase)).ToArray();
                ct.ThrowIfCancellationRequested();
                Array.Sort(ordered,Compare);
                const int pageSize=50;
                int index=Math.Clamp(requested,0,Math.Max(0,(ordered.Length-1)/pageSize));
                var entries=ordered.Skip(index*pageSize).Take(pageSize).Select(row=>new BrowserRow(
                    row.Name,row.Path,row.Folder,row.Size,row.Modified,row.Folder ? "" : ToolFor(row.Path)?.Name ?? ""
                )).ToArray();
                return (current,(object)new BrowserPage(current.Single,entries,ordered.Length,index,pageSize));
            },ct);
            ct.ThrowIfCancellationRequested();
            fileView=result.current;
            return result.Item2;
        } finally { if (fileScan==pending) fileScan=null; }
    }

    private async Task<object?> FileActionAsync(Library lib,string sourceId,string relative,string verb)
    {
        var source = lib.Sources.FirstOrDefault(s => s.Id==sourceId) ?? throw new IOException("文档源不存在，请刷新");
        var single = File.Exists(source.Path);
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
                plugin.Launch(file,lib,source); break;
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
