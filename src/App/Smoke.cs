using System.Net;
using System.Text.Json;

namespace Zhiyu;

// Exercise the published binaries and web assets in a fresh profile, without touching user data.
internal static class Smoke
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static async Task<int> Run(string directory)
    {
        if (Directory.Exists(directory)) return 2;
        Directory.CreateDirectory(directory);
        try {
            await TestUpdates(directory);
            var store = new Store(directory);
            // Avoid loading any existing BGE weights in an installer self-test.
            File.WriteAllText(store.AiPath,"""{"embeddingDir":"","rerankerDir":"","models":[]}""");
            var shared = Directory.CreateDirectory(Path.Combine(directory,"游戏设计")).FullName;
            var page = Path.Combine(shared,"README.md");
            var csv = Path.Combine(shared,"属性.csv");
            var extra = Path.Combine(directory,"项目计划.md");
            File.WriteAllText(page, "# 角色设计\n\n## 基础数值\n\n参见[属性表](属性.csv)。\n\n```mermaid\ngraph LR\nA[角色] --> B[装备]\n```\n");
            File.WriteAllText(csv, "编号,职业,攻击力\n1,战士,78\n2,法师,95\n");
            File.WriteAllText(extra, "# 迭代计划\n仅第二个知识库可见");
            File.WriteAllText(Path.Combine(shared,"忽略.md"), "不应出现");
            var a = new Library { Name="战斗系统", Sources=[new Source("","策划文档",shared)], Home=page, Ignore=["忽略.md"] }.Normalize([]);
            var b = new Library { Name="项目资料", Ai=false, Sources=[new Source("","数值配置",csv),new Source("","计划",extra)] }.Normalize([a]);
            store.Commit([a,b]);
            var saved = new Store(directory).Items;
            Check(saved.Count == 2 && saved[1].Port == b.Port && a.Port != b.Port,"配置或端口错误");
            Check(saved[0].Ai && !saved[1].Ai && saved[0].LanAi && JsonSerializer.Deserialize<Library>("{}")!.LanAi, "新旧库应默认允许局域网 AI 并保留原有总开关");
            await using var second = new Site(saved[1],store);
            await second.StartAsync();
            using var http = new HttpClient(new HttpClientHandler { UseProxy=false });
            string url;
            await using (var first = new Site(saved[0],store)) {
                await first.StartAsync();
                url = first.Urls[0];
                Check((await http.GetStringAsync(url)).Contains("/assets/"), "阅读器资源缺失");
                var info = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync(url+"api/library"));
                Check(info.GetProperty("docs").GetArrayLength()==2 && !info.GetProperty("ai").GetBoolean(),"文档过滤或默认 AI 状态错误");
                var text = await http.GetStringAsync(url+"api/doc?id="+info.GetProperty("home").GetString());
                Check(text.Contains("角色设计"),"自选首页失败");
                Check((await http.GetStringAsync(url+"api/search?q=基础数值")).Contains("h-2"),"章节定位失败");
                Check((await http.GetStringAsync(url+"api/search?q=战士"))!="[]","CSV 搜索失败");
                var otherId = second.Catalog.Docs.Single(x => x.Title=="迭代计划").Id;
                Check((await http.GetAsync(url+"api/doc?id="+otherId)).StatusCode==HttpStatusCode.NotFound,"文档未隔离");
                Check((await http.GetStringAsync(url+"api/search?q=迭代计划"))=="[]","搜索范围错误");
                var snapshot = first.Catalog.Revision;
                await first.ApplyAsync(a with { Lan=true, AutoRefresh=false });
                Check(first.Urls[0]==url && first.Catalog.Revision==snapshot, "开启局域网意外重启了本地站点");
                var lanLinks = first.Urls.Skip(1).ToArray();
                Check(lanLinks.Length > 0, "未能建立访客监听，请检查端口或可用的私网网卡");
                if (Adapter.TestLoopback)
                    Check(lanLinks.SequenceEqual([$"http://{Adapter.GuestLoopback}:{a.Port}/"]), "访客测试未隔离");
                foreach (var link in lanLinks) {
                    var lan = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync(link+"api/library"));
                    Check(lan.GetProperty("semantic").GetBoolean() && !lan.GetProperty("ai").GetBoolean() &&
                        lan.GetProperty("models").GetArrayLength()==0 && !lan.GetProperty("local").GetBoolean(), "局域网权限错误");
                }
                await first.ApplyAsync(a with { Lan=true,LanAi=false,AutoRefresh=false });
                foreach (var link in lanLinks) {
                    Check((await http.GetAsync(link+"api/semantic?q=test")).StatusCode==HttpStatusCode.NotFound,"未禁用局域网语义搜索");
                    Check((await http.GetAsync(link+"api/library")).IsSuccessStatusCode,"切换权限影响了阅读");
                }
                Check((await http.GetAsync(url+"api/semantic?q=test")).IsSuccessStatusCode,"切换局域网影响本机权限");
                await first.ApplyAsync(a with { Ai=false, AutoRefresh=false });
                Check(first.Urls.Length==1 && first.Catalog.Revision==snapshot && !first.Catalog.AutoRefresh,"关闭局域网或 AI 后快照被替换");
                Check((await http.GetAsync(url+"api/semantic?q=test")).StatusCode==HttpStatusCode.NotFound,"AI 服务未停止");
                foreach (var link in lanLinks) {
                    try { await http.GetAsync(link); throw new InvalidOperationException("局域网监听未关闭"); }
                    catch (HttpRequestException) { }
                }
                await first.ApplyAsync(a);
                Check(first.Catalog.AutoRefresh && first.Catalog.Revision==snapshot && first.Urls[0]==url,"自动刷新恢复失败");
                File.AppendAllText(page,"\n新增段落\n");
                await first.RebuildAsync();
                Check((await http.GetStringAsync(url+"api/search?q=新增段落"))!="[]","重建索引失败");
            }
            Check((await http.GetAsync(second.Urls[0])).IsSuccessStatusCode,"站点独立停止失败");
            await using (var restart = new Site(saved[0],store)) {
                await restart.StartAsync();
                Check(restart.Urls[0] == url && File.Exists(csv),"端口复用或文档保留失败");
            }
            if (Adapter.TestLoopback) await TestGuestPort(store, saved[0], saved[1], http);
            return 0;
        } catch (Exception e) {
            File.WriteAllText(Path.Combine(directory,"error.log"),e.ToString());
            return 1;
        }
    }

    private static async Task TestGuestPort(Store store, Library first, Library second, HttpClient http)
    {
        // Local bind succeeds first; the guest address alone conflicts. Both must move together.
        using var occupied = new System.Net.Sockets.TcpListener(IPAddress.Parse(Adapter.GuestLoopback), first.Port);
        occupied.Start();
        var manual = first with { AutoPort=false, Lan=true, LanAi=false, Ai=false };
        store.Commit([manual,second]);
        await using var site = new Site(manual,store);
        await site.StartAsync();
        var changed = new Store(store.Root).Items[0];
        Check(!changed.AutoPort && changed.Port != first.Port && changed.Port != second.Port &&
            site.Urls.Length == 2 && site.Urls.All(url => new Uri(url).Port == changed.Port), "本机和访客端口未一同变更");
        Check(!changed.LanAi && !changed.Ai && changed.Lan && (await http.GetAsync(site.Urls[1]+"api/library")).IsSuccessStatusCode,
            "端口切换改变了访问权限或站点不可用");
        store.Commit([first,second]);
    }

    private sealed class UpdateStub(string release) : HttpMessageHandler
    {
        public string Payload = "abc";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/latest") ? release : Payload)
            });
    }

    private static async Task TestUpdates(string directory)
    {
        const string sample = """
            {"tag_name":"v1.3.1","assets":[{"name":"BGD-Zhiyu-v1.3.1-win-x64-Setup.exe","size":3,
            "digest":"sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"}]}
            """;
        Check(Updates.ParseRelease(sample,new Version(1,3,1,0)) == null, "相同版本不应重复更新");
        Check(Updates.ParseRelease(sample,new Version(1,10,0,0)) == null, "更新程序不能降级");
        var stub = new UpdateStub(sample) { Payload="bad" };
        using var client = new HttpClient(stub);
        var steps = new List<string>();
        bool confirm = false, failLaunch = false;
        using var updater = new Updates(directory,new Version(1,2,9,0),() => steps.Add("exit")) {
            Client = client,
            ConfirmExit = async () => { await Task.Yield(); steps.Add("confirm"); return confirm; },
            StartInstaller = _ => {
                steps.Add("start");
                if (failLaunch) throw new IOException("模拟安装器启动失败");
            }
        };
        await updater.CheckAsync();
        await updater.InstallAsync();
        Check(updater.Current.State == "error" && steps.Count == 0,"校验失败不应询问退出或执行安装器");
        stub.Payload = "abc";
        await updater.CheckAsync();
        await updater.InstallAsync();
        Check(updater.Current is { State:"available", Version:"1.3.1" } && steps.SequenceEqual(["confirm"]),
            "取消升级必须保留重试入口且不启动安装器");
        steps.Clear(); confirm = failLaunch = true;
        await updater.InstallAsync();
        Check(updater.Current.State == "error" && steps.SequenceEqual(["confirm","start"]),"安装器启动失败不应退出");
        steps.Clear(); failLaunch = false;
        await updater.CheckAsync();
        await updater.InstallAsync();
        Check(steps.SequenceEqual(["confirm","start","exit"]),"升级须先确认一次，再启动安装器并真正退出");
    }
}
