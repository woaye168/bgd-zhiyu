using System.Reflection;

// Exercise the released updater without depending on WebView2 automation on Windows Server.
if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
var folder = AppContext.BaseDirectory;
var app = Assembly.Load(File.ReadAllBytes(Path.Combine(folder, "Zhiyu.dll")));
var version = app.GetName().Version!;
var baseline = Environment.GetEnvironmentVariable("BASE_VERSION") ?? "0.4.1";
var target = Environment.GetEnvironmentVariable("TARGET_VERSION") ?? "0.4.2";
if (version.ToString(3) != baseline) throw new InvalidOperationException($"Expected a clean v{baseline} installation");
var type = app.GetType("Zhiyu.Updates", true)!;
bool exitRequested = false;
var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BGD", "Zhiyu");
using var updater = (IDisposable)Activator.CreateInstance(type, root, version, (Action)(() => exitRequested = true))!;
async Task<object> Invoke(string name) {
    await (Task)type.GetMethod(name)!.Invoke(updater, null)!;
    var status = type.GetProperty("Current")!.GetValue(updater)!;
    Console.WriteLine(status);
    return status;
}
var info = await Invoke("CheckAsync");
if ((string?)info.GetType().GetProperty("State")!.GetValue(info) != "available") return 3;
var offered = (string)info.GetType().GetProperty("Version")!.GetValue(info)!;
if (offered != target) throw new InvalidOperationException($"Expected v{target}, but updater offered v{offered}");
using var mutex = new Mutex(false, "Local\\BGD.Zhiyu.Desktop");
await Invoke("InstallAsync");
return exitRequested ? 0 : 4;
