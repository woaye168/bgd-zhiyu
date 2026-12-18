using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Zhiyu;

// Only the public release API and published installer are needed on the client.
internal sealed class Updates(string root, Version installed, Action exit) : IDisposable
{
    internal record Status(string State, string Message, string Version = "");
    internal record Release(string Tag, string FileName, string Digest, long Size);
    private const string Repo = "woaye168/bgd-zhiyu";
    private readonly CancellationTokenSource shutdown = new();
    private Release? candidate;
    public Status Current { get; private set; } = new("idle", "尚未检查更新");
    internal Func<Task<bool>> ConfirmExit { get; init; } = () => Task.FromResult(true);
    internal HttpClient Client { get; init; } = GitHub;
    internal Action<ProcessStartInfo> StartInstaller { get; init; } = setup => {
        using var process = Process.Start(setup) ?? throw new IOException("无法启动安装向导");
    };

    internal static Release? ParseRelease(string json, Version installed)
    {
        using var data = JsonDocument.Parse(json);
        var info = data.RootElement;
        var tag = info.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..],out var remote) ||
            remote.Build < 0 || remote.Revision != -1 || tag != "v" + remote.ToString(3))
            throw new InvalidDataException("版本标签格式无效");
        if (remote <= new Version(installed.ToString(3))) return null;
        var name = $"BGD-Zhiyu-{tag}-win-x64-Setup.exe";
        foreach (var file in info.GetProperty("assets").EnumerateArray()) {
            if (file.GetProperty("name").GetString() != name) continue;
            string digest = file.GetProperty("digest").GetString() ?? "";
            if (digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                || !digest[7..].All(Uri.IsHexDigit)) throw new InvalidDataException("安装包缺少有效的 SHA-256 校验值");
            return new(tag,name,digest[7..],file.GetProperty("size").GetInt64());
        }
        throw new InvalidDataException("新版安装包尚未发布，请稍后再检查");
    }

    private static readonly HttpClient GitHub = new(new HttpClientHandler { UseCookies = false }) {
        DefaultRequestHeaders = { { "User-Agent", "BGD-Zhiyu/Windows" } }, Timeout = Timeout.InfiniteTimeSpan
    };

    private async Task Download(Release release, string installer, CancellationToken ct)
    {
        var url = $"https://github.com/{Repo}/releases/download/{release.Tag}/{release.FileName}";
        using var response = await Client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(installer,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
        var buffer = new byte[131072];
        long received = 0;
        while (await stream.ReadAsync(buffer,ct) is int n && n > 0) {
            received += n;
            if (received > release.Size) throw new InvalidDataException("安装包大小异常，已取消安装");
            await output.WriteAsync(buffer.AsMemory(0,n),ct);
            Current = Current with { Message = $"正在下载 {received * 100 / release.Size}%" };
        }
    }

    public async Task CheckAsync()
    {
        if (Current.State is "checking" or "downloading") return;
        Current = new("checking","正在检查 GitHub 最新版本…");
        candidate = null;
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            var json = await Client.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest",timeout.Token);
            candidate = ParseRelease(json,installed);
            Current = candidate == null ? new("latest","当前已是最新版本",installed.ToString(3))
                : new("available", $"发现新版 {candidate.Tag}",candidate.Tag[1..]);
        } catch (Exception ex) { ReportFailure(ex); }
    }

    private static async Task Verify(FileStream stream, Release release, CancellationToken ct)
    {
        if (stream.Length != release.Size || !Convert.ToHexString(await SHA256.HashDataAsync(stream,ct))
            .Equals(release.Digest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包校验失败，已取消安装，请重新检查更新");
    }

    public async Task InstallAsync()
    {
        if (Current.State != "available" || candidate is not { } release) return;
        var available = Current;
        Current = new("downloading",$"正在下载并校验 {release.Tag}…",release.Tag[1..]);
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            var dir = Directory.CreateDirectory(Path.Combine(root,"updates",Guid.NewGuid().ToString("N"))).FullName;
            var installer = Path.Combine(dir,release.FileName);
            await Download(release,installer,timeout.Token);
            Current = Current with { Message = "正在校验安装包…" };
            // Keep the verified file read-locked across the potentially long user prompt.
            using var verified = File.OpenRead(installer);
            await Verify(verified,release,timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (!await ConfirmExit()) { Current = available; return; }
            timeout.Token.ThrowIfCancellationRequested();
            var setup = new ProcessStartInfo(installer) { UseShellExecute = false, WorkingDirectory = dir };
            foreach (var arg in new[]{"/VERYSILENT","/SUPPRESSMSGBOXES","/NORESTART","/UPGRADE=1",
                       "/DIR="+Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),"/LOG="+Path.Combine(dir,"upgrade.log")})
                setup.ArgumentList.Add(arg);
            StartInstaller(setup);
            exit();
        } catch (Exception ex) { ReportFailure(ex); }
    }

    private void ReportFailure(Exception ex) => Current = new("error",ex switch {
        OperationCanceledException => "请求超时，请稍后重试",
        HttpRequestException => "暂时无法连接 GitHub，请检查网络后重试",
        InvalidOperationException or InvalidDataException => ex.Message,
        _ => "更新未完成，请检查网络、磁盘空间和安装目录权限后重试"
    });

    public void Dispose() { shutdown.Cancel(); shutdown.Dispose(); }
}
