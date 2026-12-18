using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Zhiyu;

// One editable Markdown file. Preview requests use a separate read-only image grant.
internal sealed class EditorWindow : Form
{
    private const string Url="https://editor.invalid/editor/index.html";
    private readonly WebView2 view = new() { Dock=DockStyle.Fill, AllowExternalDrop=false };
    private readonly MarkdownFile file;
    private readonly string path;
    private readonly Action saved;
    private readonly Func<string,Task<string>> image;
    private readonly System.Windows.Forms.Timer poll = new() { Interval=1600 };
    private readonly SemaphoreSlim gate = new(1);
    private string? version;
    private bool busy, checking, confirmed, dirty;
    public bool HasUnsavedWork => busy || dirty;

    public EditorWindow(CoreWebView2Environment env,string path,Func<string,Task<string>> image,Action saved)
    {
        this.path=path;
        this.saved=saved;
        this.image=image;
        file=new MarkdownFile(path);
        Text=$"{Path.GetFileName(path)} · 知屿编辑器";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize=new Size(1030,750);
        MinimumSize=new Size(710,490);
        StartPosition=FormStartPosition.CenterScreen;
        Controls.Add(view);
        Shown += async (_,_) => {
            try {
                await view.EnsureCoreWebView2Async(env);
                if (IsDisposed) return;
                var web=view.CoreWebView2;
                web.Settings.AreDevToolsEnabled=false;
                web.Settings.IsStatusBarEnabled=false;
                web.Settings.AreDefaultContextMenusEnabled=false;
                web.SetVirtualHostNameToFolderMapping("editor.invalid",Path.Combine(AppContext.BaseDirectory,"web"),CoreWebView2HostResourceAccessKind.Deny);
                web.NavigationStarting += (_,e)=> e.Cancel=e.Uri!=Url;
                web.NewWindowRequested += (_,e)=> e.Handled=true;
                web.DownloadStarting += (_,e)=> e.Cancel=true;
                web.WebMessageReceived += Receive;
                web.Navigate(Url);
                poll.Tick += CheckDisk;
                poll.Start();
            } catch(Exception ex) { if (!IsDisposed) { MessageBox.Show(this,ex.Message,Text); confirmed=true; Close(); } }
        };
        FormClosed += (_,_)=>poll.Dispose();
        FormClosing += async (_,e)=> {
            if (confirmed) return;
            // WM_QUERYENDSESSION needs an immediate decision, not the normal asynchronous Close retry.
            if (e.CloseReason == CloseReason.WindowsShutDown) { e.Cancel = HasUnsavedWork; return; }
            e.Cancel=true;
            if (!await CanCloseAsync()) return;
            await Task.Yield();
            CloseConfirmed();
        };
    }

    public void CloseConfirmed() { confirmed=true; Close(); }
    public async Task<bool> CanCloseAsync()
    {
        if (checking || busy) return false;
        checking=true;
        try {
            if (view.CoreWebView2 is not {} web) return true;
            bool dirty=true;
            try { dirty=await web.ExecuteScriptAsync("Boolean(window.zhiyuDirty)").WaitAsync(TimeSpan.FromSeconds(3))!="false"; }
            catch(Exception) { /* If WebView is unresponsive, preserve edits unless the user confirms. */ }
            return !busy && (!dirty || MessageBox.Show(this,"文档尚未保存。放弃本次修改并关闭？",Text,MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes);
        } finally { checking=false; }
    }

    private async void CheckDisk(object? sender,EventArgs e)
    {
        if (version==null || !gate.Wait(0)) return;
        try {
            string next;
            try { var snap=await Task.Run(file.Read); next=snap.Version+snap.ReadOnly; }
            catch(Exception) { next="missing-or-busy"; }
            if (IsDisposed || next==version) return;
            version=next;
            view.CoreWebView2.PostWebMessageAsJson("""{"type":"changed"}""");
        } finally {gate.Release();}
    }

    private object Snapshot(FileSnapshot snap) {
        version=snap.Version+snap.ReadOnly;
        return new {snap.Text,snap.Version,snap.ReadOnly,name=Path.GetFileName(path)};
    }

    private async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source!=Url || confirmed) return;
        var msg=JsonSerializer.Deserialize<JsonElement>(e.WebMessageAsJson);
        if (!msg.TryGetProperty("id",out var id)) return;
        object? result=null;
        string? error=null;
        if (msg.GetProperty("action").GetString()=="dirty") {
            dirty=msg.GetProperty("data").GetProperty("value").GetBoolean();
            view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {id},Store.Json));
            return;
        }
        if (msg.GetProperty("action").GetString()=="image") {
            try {
                var uri=msg.GetProperty("data").GetProperty("path").GetString();
                result=await image(uri ?? "");
            } catch (Exception) { error="未找到图片或当前文档源未授权读取"; }
            if (!IsDisposed) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {id,result,error}, Store.Json));
            return;
        }
        await gate.WaitAsync();
        try {
            if (IsDisposed || confirmed) return;
            busy=true;
            switch(msg.GetProperty("action").GetString()) {
                case "read": result=Snapshot(await Task.Run(file.Read)); break;
                case "save":
                    var data=msg.GetProperty("data");
                    var text=data.GetProperty("text").GetString() ?? throw new InvalidDataException();
                    var expected=data.GetProperty("version").GetString() ?? throw new InvalidDataException();
                    try {
                        result=Snapshot(await Task.Run(()=>file.Save(text,expected)));
                        saved();
                    } catch(FileConflictException) {result=new {conflict=true,current=Snapshot(await Task.Run(file.Read))};}
                    break;
                default: throw new ArgumentException("无效编辑操作");
            }
        } catch(Exception ex) {error=ex.Message;}
        finally {busy=false; gate.Release();}
        if (!IsDisposed) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {id,result,error},Store.Json));
    }
}
