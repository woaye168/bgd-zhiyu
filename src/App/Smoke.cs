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
            var store = new Store(directory);
            var shared = Directory.CreateDirectory(Path.Combine(directory,"游戏设计")).FullName;
            var page = Path.Combine(shared,"README.md");
            var csv = Path.Combine(shared,"属性.csv");
            var extra = Path.Combine(directory,"项目计划.md");
            File.WriteAllText(page, "# 角色设计\n\n## 基础数值\n\n参见[属性表](属性.csv)。\n\n```mermaid\ngraph LR\nA[角色] --> B[装备]\n```\n");
            File.WriteAllText(csv, "编号,职业,攻击力\n1,战士,78\n2,法师,95\n");
            File.WriteAllText(extra, "# 迭代计划\n仅第二个知识库可见");
            File.WriteAllText(Path.Combine(shared,"忽略.md"), "不应出现");
            var a = new Library { Name="战斗系统", Sources=[new Source("","策划文档",shared)], Home=page, Ignore=["忽略.md"] }.Normalize([]);
            var b = new Library { Name="项目资料", Sources=[new Source("","数值配置",csv),new Source("","计划",extra)] }.Normalize([a]);
            store.Commit([a,b]);
            var saved = new Store(directory).Items;
            Check(saved.Count == 2 && saved[1].Port == b.Port && a.Port != b.Port,"配置或端口错误");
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
                File.AppendAllText(page,"\n新增段落\n");
                await first.RebuildAsync();
                Check((await http.GetStringAsync(url+"api/search?q=新增段落"))!="[]","重建索引失败");
            }
            Check((await http.GetAsync(second.Urls[0])).IsSuccessStatusCode,"站点独立停止失败");
            await using var restart = new Site(saved[0],store);
            await restart.StartAsync();
            Check(restart.Urls[0] == url && File.Exists(csv),"端口复用或文档保留失败");
            return 0;
        } catch (Exception e) {
            File.WriteAllText(Path.Combine(directory,"error.log"),e.ToString());
            return 1;
        }
    }
}
