using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Zhiyu;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Adapter.TestLoopback = args is ["--smoke" or "--preview", _];
        if (args is ["--smoke" or "--smoke-lan", var directory]) return Smoke.Run(directory).GetAwaiter().GetResult();
        if (args is ["--preview" or "--preview-lan", var rootDir]) {
            Application.Run(new Dashboard(new Store(rootDir)));
            return 0;
        }
        using var mutex = new Mutex(true, "Local\\BGD.Zhiyu.Desktop", out var first);
        if (!first) { MessageBox.Show("知屿已在运行，请切换至现有窗口。", "知屿"); return 0; }
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BGD", "Zhiyu");
            Application.Run(new Dashboard(new Store(root)));
            return 0;
        }
        catch (Exception e) { MessageBox.Show(e.Message,"知屿启动失败"); return 1; }
    }
}

internal sealed partial class Dashboard : Form
{
    private readonly Store store;
    private readonly Updates updates;
    private readonly ModelDownload downloads;
    private readonly CancellationTokenSource shutdown = new();
    private readonly Dictionary<string, Site> sites = [];
    private readonly WebView2 view = new() { Dock = DockStyle.Fill, AllowExternalDrop = false };
    private readonly SemaphoreSlim gate = new(1);
    private const string ManagerUrl = "https://zhiyu.invalid/manager/index.html";
    private bool closing, finished, upgrading, checkingClose;
    private Adapter[] adapters = Adapter.Discover();

    public Dashboard(Store store)
    {
        this.store = store;
        RegisterTools();
        _ = Task.Run(PrepareList);
        updates = new Updates(store.Root, Assembly.GetExecutingAssembly().GetName().Version!, () => { upgrading = true; Close(); });
        downloads = new ModelDownload(Path.Combine(store.Root, "models"));
        downloads.Completed += OnModelReady;
        Text = "知屿";
        BackColor = Color.White;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        ClientSize = new Size(1100,750);
        MinimumSize = new Size(880,640);
        Controls.Add(view);
        Shown += Initialize;
        FormClosing += Shutdown;
    }

    private async void Initialize(object? sender, EventArgs e)
    {
        try {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(store.Root,"WebView"));
            await view.EnsureCoreWebView2Async(env);
            var web = view.CoreWebView2;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.IsStatusBarEnabled = false;
            web.SetVirtualHostNameToFolderMapping("zhiyu.invalid",Path.Combine(AppContext.BaseDirectory,"web"),CoreWebView2HostResourceAccessKind.Deny);
            web.NavigationStarting += (_,args) => args.Cancel = args.Uri != ManagerUrl;
            web.NewWindowRequested += (_,args) => args.Handled = true;
            web.WebMessageReceived += Receive;
            NetworkChange.NetworkAddressChanged += NetworkChanged;
            web.Navigate(ManagerUrl);
            _ = updates.CheckAsync();
        } catch (Exception ex) {
            if (closing) return;
            MessageBox.Show(this, "请确认已安装 Microsoft Edge WebView2 运行时。\n" + ex.Message, Text);
            Close();
        }
    }

    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closing || e.Source != ManagerUrl) return;
        var msg = JsonSerializer.Deserialize<JsonElement>(e.WebMessageAsJson);
        if (!msg.TryGetProperty("id", out var id)) return;
        var action = msg.GetProperty("action").GetString();
        bool serialized = action is not ("aiProbe" or "aiModels" or "modelProgress" or "updateStatus" or "files" or "cancelFiles");
        if (serialized) await gate.WaitAsync();
        object? result = null;
        string? error = null;
        try {
            if (closing) return;
            msg.TryGetProperty("data", out var data);
            result = await DispatchAsync(action, data);
        } catch (OperationCanceledException) when (action == "files") {
            error = "目录读取已取消";
        } catch (Exception ex) {
            error = ex.Message;
            store.Log(action is "aiModels" or "aiSave" or "aiProbe" ? "AI 配置操作失败" : error);
        } finally { if (serialized) gate.Release(); }
        if (!closing) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {id, result, error}, Store.Json));
    }

    private void PostChange(Func<Task> change)
    {
        if (closing || !IsHandleCreated) return;
        try {
            BeginInvoke(async () => {
                await gate.WaitAsync();
                try { if (!closing) await change(); }
                catch (Exception ex) { store.Log(ex.Message); }
                finally { gate.Release(); }
            });
        } catch (InvalidOperationException) when (closing) { }
    }

    private void NetworkChanged(object? sender, EventArgs e) => PostChange(async () => {
        adapters = Adapter.Discover();
        foreach (var site in sites.Values) await site.NetworkAsync(adapters);
    });

    private void OnModelReady(string kind, string path) => PostChange(() => {
        AiService.SetModelDirectory(store.AiPath, kind, path);
        foreach (var site in sites.Values) site.ReloadAi();
        return Task.CompletedTask;
    });

    private async Task Start(Library lib)
    {
        if (sites.ContainsKey(lib.Id)) return;
        var site = new Site(lib, store);
        try { await site.StartAsync(); }
        catch (Exception ex) {
            await site.DisposeAsync();
            throw new InvalidOperationException($"启动失败，请检查端口 {lib.Port} 和文档源。{ex.Message}", ex);
        }
        sites.Add(lib.Id, site);
        store.Log($"启动 {lib.Name} ({lib.Port})");
    }

    private async Task Stop(string id)
    {
        if (sites.Remove(id, out var site)) {
            await site.DisposeAsync();
            store.Log($"停止 {id}");
        }
    }

    private async Task StopAll()
    {
        foreach (var key in sites.Keys.ToArray()) await Stop(key);
    }

    private async void Shutdown(object? sender, FormClosingEventArgs e)
    {
        if (finished) return;
        e.Cancel = true;
        if (closing || checkingClose) return;
        if (!upgrading && e.CloseReason == CloseReason.UserClosing && view.CoreWebView2 is { } web) {
            checkingClose = true;
            try {
                if (await web.ExecuteScriptAsync("Boolean(window.zhiyuDirty)").WaitAsync(TimeSpan.FromSeconds(2)) == "true" &&
                    MessageBox.Show(this,"AI 配置尚未保存，放弃更改并退出知屿？",Text,MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            } catch (Exception ex) { store.Log(ex.Message); }
            finally { checkingClose = false; }
        }
        checkingClose=true;
        var windows=editors.Values.ToArray();
        foreach (var editor in windows) {
            if (editor.IsDisposed || await editor.CanCloseAsync()) continue;
            checkingClose=false;
            return;
        }
        foreach (var editor in windows) if (!editor.IsDisposed) editor.CloseConfirmed();
        closing = true;
        Enabled = false;
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        downloads.Completed -= OnModelReady;
        shutdown.Cancel();
        downloads.Dispose();
        updates.Dispose();
        await Task.Yield();
        await gate.WaitAsync();
        try { await StopAll(); }
        catch (Exception ex) { store.Log(ex.Message); }
        finally { gate.Release(); finished = true; Close(); }
    }

    private static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private async Task<object?> DispatchAsync(string? action, JsonElement data)
    {
        string Field(string key) => data.TryGetProperty(key, out var el) ? el.GetString() ?? "" : "";
        switch (action) {
            case "list":
                return new {
                    version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3),
                    libraries = store.Items.Select(x => {
                        sites.TryGetValue(x.Id, out var s);
                        return new { x.Id, x.Name, x.Port, x.Lan, x.Ai, x.AutoRefresh, x.Home, x.Ignore, x.Sources,
                            x.PreferredAdapter, x.LanAi, adapters, networkStatus = s?.NetworkStatus ?? "",
                            running = s != null, urls = s?.Urls ?? [], count = s?.Catalog.Docs.Count ?? 0,
                            status = s?.Catalog.Status ?? "已停止", aiStatus = s?.AiStatus ?? "", aiSummary = s?.AiSummary ?? "" };
                    }).ToArray()
                };
            case "cancelFiles":
                fileScan?.Cancel();
                fileView = null;
                return null;
            case "pick":
                if (Field("kind") == "folder") {
                    using var folder = new FolderBrowserDialog { Description = "选择文档源目录", UseDescriptionForTitle = true };
                    return folder.ShowDialog(this) == DialogResult.OK ? folder.SelectedPath : "";
                }
                using (var file = new OpenFileDialog { Filter = Field("kind") == "home" ? "Markdown|*.md" : "知屿文档|*.md;*.csv;*.txt;*.xlsx;*.docx" })
                    return file.ShowDialog(this) == DialogResult.OK ? file.FileName : "";
            case "save": {
                var value = data.Deserialize<Library>(Store.Json)!;
                var old = store.Items.FirstOrDefault(x => x.Id == value.Id);
                if (old != null && !data.TryGetProperty("lanAi",out _)) value = value with { LanAi=old.LanAi };
                var lib = value.Normalize(store.Items.Where(x => x != old));
                List<Library> updated = [..store.Items];
                if (old == null) updated.Add(lib); else updated[updated.IndexOf(old)] = lib;
                store.Commit(updated);
                if (sites.ContainsKey(lib.Id)) { await Stop(lib.Id); await Start(lib); }
                return lib.Id;
            }
            case "copy": Clipboard.SetText(Field("text")); return null;
            case "dataFolder": Open(store.Root); return null;
            case "repository": Open("https://github.com/woaye168/bgd-zhiyu"); return null;
            case "license": Open("https://github.com/woaye168/bgd-zhiyu/blob/main/LICENSE"); return null;
            case "logs": Open(store.LogPath); return null;
            case "aiGet": return AiService.ReadSettings(store.AiPath);
            case "aiProbe": return await AiService.ProbeAsync(store.AiPath,data,shutdown.Token);
            case "aiModels": return await AiService.FetchModelsAsync(store.AiPath, data, shutdown.Token);
            case "aiSave": {
                var enabled = data.GetProperty("enabledIds").EnumerateArray().Select(id => id.GetString()).ToHashSet();
                AiService.SaveSettings(store.AiPath, data);
                store.Commit(store.Items.Select(x => x with { Ai = enabled.Contains(x.Id) }).ToList());
                foreach (var lib in store.Items)
                    if (sites.TryGetValue(lib.Id,out var active)) await active.ApplyAsync(lib,true);
                return null;
            }
            case "modelDownload": downloads.Start(Field("kind")); return null;
            case "modelProgress": return downloads.Progress;
            case "modelCancel": downloads.Cancel(); return null;
            case "backup": {
                using var dlg = new SaveFileDialog { Filter = "知识库配置|*.json",FileName = $"知屿备份-{DateTime.Now:yyyyMMdd}.json" };
                if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dlg.FileName,JsonSerializer.Serialize(store.Items,Store.Json));
                return null;
            }
            case "restore": {
                using var dlg = new OpenFileDialog { Filter = "知识库配置|*.json" };
                if (dlg.ShowDialog(this) != DialogResult.OK) return null;
                var replacement = Store.Read(dlg.FileName);
                if (MessageBox.Show(this, $"恢复 {replacement.Count} 个知识库，将停止所有站点并替换当前配置。原始文档保持不变。",Text,MessageBoxButtons.OKCancel) == DialogResult.OK) {
                    await StopAll(); store.Commit(replacement);
                }
                return null;
            }
            case "update": _ = updates.CheckAsync(); return null;
            case "updateStatus": return updates.Current;
            case "installUpdate":
                if (editors.Count>0) throw new InvalidOperationException("请先保存并关闭知屿编辑器，再更新应用");
                _ = updates.InstallAsync(); return null;
        }
        var item = store.Items.Single(x => x.Id == Field("id"));
        switch (action) {
            case "files": return await FilePageAsync(item, data);
            case "fileAction":
                return await FileActionAsync(item,Field("sourceId"),Field("path"),Field("verb"));
            case "toggle": {
                var raw = data.GetProperty("value");
                var changed = Field("field") switch {
                    "ai" => item with { Ai = raw.GetBoolean() },
                    "lan" => item with { Lan = raw.GetBoolean() },
                    "lanAi" => item with { LanAi = raw.GetBoolean() },
                    "autoRefresh" => item with { AutoRefresh = raw.GetBoolean() },
                    "preferredAdapter" => item with { PreferredAdapter = raw.GetString() ?? "" },
                    _ => throw new ArgumentException("未知的站点设置")
                };
                store.Commit(store.Items.Select(x => x.Id == changed.Id ? changed : x).ToList());
                if (sites.TryGetValue(item.Id, out var site)) await site.ApplyAsync(changed);
                break;
            }
            case "delete": await Stop(item.Id); store.Commit(store.Items.Where(x => x != item).ToList()); break;
            case "start": await Start(item); break;
            case "stop": await Stop(item.Id); break;
            case "restart": await Stop(item.Id); await Start(item); break;
            case "rebuild": await sites[item.Id].RebuildAsync(); break;
            case "open":
                var urls = sites[item.Id].Urls;
                Open(urls.Contains(Field("url")) ? Field("url") : urls[0]); break;
            default: throw new ArgumentException("未知操作");
        }
        return null;
    }
}
