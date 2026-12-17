using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Zhiyu;

if (args.Length == 0 || args[0] != "--live") {
    Console.Error.WriteLine("Pass --live to send synthetic queries to your configured provider. Usage charges may apply.");
    return 2;
}
var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BGD","Zhiyu","ai.json");
if (!File.Exists(config)) return 3;
var directory = Directory.CreateTempSubdirectory("zhiyu-bench-").FullName;
using var ai = new AiService(config, directory);
if (!ai.Enabled) {Console.Error.WriteLine(ai.ChatStatus); return 4;}
var clock = Stopwatch.StartNew();
ai.Update([
    new AiDoc("rules","角色设计","# 角色设计\n战士编号 1001，强化攻击力是基础攻击力的 2 倍。详见属性表。\n## 道具\n蓝色药剂每次恢复 30 点生命。","角色.md","s","测试"),
    new AiDoc("map","地图","# 地图\n霜桥关卡的首领有 312 点生命，攻击无防御减免。","地图.md","s","测试"),
    new AiDoc("stats","属性表","编号,职业,基础攻击力\n1001,战士,78\n1002,法师,95","属性.csv","s","测试")
],false);
while (clock.Elapsed.TotalSeconds < 90 && !ai.Status.Contains("就绪") && !ai.Status.Contains("关键词") && !ai.Status.Contains("失败")) await Task.Delay(100);
Console.WriteLine($"{ai.Models[0]} index {clock.ElapsedMilliseconds} ms {ai.Status}");
var questions = new[] {
    ("简单","蓝色药剂恢复多少生命？","30"),
    ("总结","一句话总结当前角色设计，包括战士强化倍数和药剂恢复量。","30"),
    ("综合","根据角色设计和属性表，强化战士攻击力是多少？","156"),
    ("表格","根据属性 CSV，法师的基础攻击力是多少？","95"),
    ("追问","那战士呢？请给出未强化的基础数值。","78"),
    ("重复","蓝色药剂恢复多少生命？","30")
};
int failures=0;
for (int run=0; run<(args.Length>1 ? int.Parse(args[1]) : 1); run++) {
    string previous="";
    foreach(var (name,question,expected) in questions) {
        var history = new List<object>();
        if(name=="追问") {
            history.Add(new {role="user",content=questions[3].Item2});
            history.Add(new {role="assistant",content=previous});
        }
        history.Add(new {role="user",content=question+" 只需一句话，请用阿拉伯数字并标注引用。"});
        var request=JsonSerializer.SerializeToElement(new {model=ai.Models[0],docId="rules",messages=history});
        using var output=new Events();
        await ai.ChatAsync(request,output,CancellationToken.None);
        var answer=new StringBuilder();int tools=0,sources=0;string error="";
        var metrics="";
        foreach(var line in Encoding.UTF8.GetString(output.ToArray()).Split('\n',StringSplitOptions.RemoveEmptyEntries)) {
            var obj=JsonSerializer.Deserialize<JsonElement>(line);
            if(obj.TryGetProperty("text",out var text)) answer.Append(text.GetString());
            if(obj.TryGetProperty("sources",out var src)) sources=src.GetArrayLength();
            if(obj.TryGetProperty("tool",out var tool) && tool.GetProperty("status").GetString()=="running")tools++;
            if(obj.TryGetProperty("metrics",out var m)) metrics=m.GetRawText();
            if(obj.TryGetProperty("error",out var err)) error=err.GetString()??"";
        }
        previous=answer.ToString();
        bool ok=error=="" && previous.Contains(expected) && sources>0;
        if (!ok) failures++;
        Console.WriteLine($"{run+1} {name} {output.First} {output.Elapsed} {tools} {sources} {ok} {metrics} {error}");
    }
}
return failures==0?0:1;

sealed class Events : MemoryStream {
    readonly Stopwatch stopwatch=Stopwatch.StartNew();
    public long First {get;private set;}
    public long Elapsed => stopwatch.ElapsedMilliseconds;
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default) {
        if(First==0 && buffer.Span.StartsWith("{\"text\":"u8)) First=Elapsed;
        return base.WriteAsync(buffer,ct);
    }
}
