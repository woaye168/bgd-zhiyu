using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Zhiyu;

// Each library owns a separate listener, catalog and AI context. No desktop RPC is exposed here.
internal sealed class Site : IAsyncDisposable
{
    private Library library;
    private readonly Store store;
    private readonly Dictionary<string,WebApplication> listeners = [];
    private readonly PhysicalFileProvider assets;
    private volatile AiService? ai;
    private readonly object indexLock = new();
    private readonly CancellationTokenSource lifetime = new();
    private int epoch;
    private string Revision => $"{Catalog.Revision}-{Volatile.Read(ref epoch)}";
    public string[] Urls { get; private set; } = [];
    public string NetworkStatus { get; private set; } = "";
    public Catalog Catalog { get; }
    public string AiStatus => ai is { } current ? $"{current.ChatStatus} · {current.Status}" : "未启用";
    public string AiSummary => ai is not { } current ? "" : !current.Enabled ? "AI 问答尚未配置" :
        $"{current.Models[0]} · {current.Status.Split('·')[0].Trim()}";

    public Site(Library lib, Store store)
    {
        library = lib;
        this.store = store;
        assets = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"web","assets"));
        Catalog = new Catalog(lib.Sources, lib.Home, lib.Ignore, lib.AutoRefresh);
        Catalog.Changed += OnChanged;
    }

    private async Task ListenAsync(string address)
    {
        var local = address == "127.0.0.1";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions {
            Args = [], ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 512 * 1024;
            options.Listen(IPAddress.Parse(address), library.Port);
        });
        var app = builder.Build();
        try {
            MapRoutes(app,address,local);
            await app.StartAsync(lifetime.Token);
            listeners.Add(address,app);
        } catch { await app.DisposeAsync(); throw; }
    }

    public async Task NetworkAsync(Adapter[] adapters)
    {
        var wanted = adapters.Where(a => library.Lan).OrderByDescending(a => a.Id == library.PreferredAdapter)
            .Select(a => a.Address).Distinct().ToArray();
        foreach (var address in listeners.Keys.Where(x => x != "127.0.0.1" && !wanted.Contains(x)).ToArray()) {
            if (listeners.Remove(address,out var old)) await StopListener(old);
        }
        List<string> failed = [];
        foreach (var address in wanted.Where(a => !listeners.ContainsKey(a))) {
            try { await ListenAsync(address); }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) {
                failed.Add(address);
                store.Log($"局域网监听失败 {address} {ex.Message}");
            }
        }
        NetworkStatus = failed.Count > 0 ? "监听失败：" + string.Join("、",failed) :
            library.Lan && wanted.Length == 0 ? "没有可用的局域网地址" : "";
        Urls = wanted.Where(listeners.ContainsKey).Prepend("127.0.0.1")
            .Select(ip => $"http://{ip}:{library.Port}/").ToArray();
    }

    private void OnChanged() => Index(false);
    private void Index(bool force)
    {
        lock (indexLock) {
            if (ai == null) return;
            var names = library.Sources.ToDictionary(s => s.Id, s => s.Name);
            ai.Update(Catalog.Docs.Select(d => new AiDoc(d.Id,d.Title,d.Text,d.Path,d.SourceId,
                names.GetValueOrDefault(d.SourceId,"首页"))).ToArray(), force);
        }
    }

    public async Task ApplyAsync(Library value, bool reloadAi = false)
    {
        var old = library;
        library = value;
        Catalog.AutoRefresh = value.AutoRefresh;
        if (value.Ai != old.Ai || reloadAi) ReloadAi();
        if (value.Lan != old.Lan || value.PreferredAdapter != old.PreferredAdapter)
            await NetworkAsync(Adapter.Discover());
    }

    public void ReloadAi()
    {
        var next = library.Ai ? new AiService(store.AiPath,Path.Combine(store.Root,"index",library.Id)) : null;
        lock (indexLock) {
            var previous = ai;
            ai = next;
            if (next != null && (previous == null || !next.AdoptIndex(previous))) Index(false);
            Interlocked.Increment(ref epoch);
            previous?.Dispose();
        }
    }

    public async Task RebuildAsync()
    {
        await Catalog.RefreshAsync(true, lifetime.Token);
        Index(true);
    }

    public async Task StartAsync()
    {
        await Catalog.RefreshAsync(false, lifetime.Token);
        await ListenAsync("127.0.0.1");
        if (library.Ai) ReloadAi();
        await NetworkAsync(Adapter.Discover());
    }

    private void MapRoutes(WebApplication app, string address, bool local)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "web");
        app.Use(async (ctx,next) => {
            var req = ctx.Request;
            var host = req.Host.Host;
            if (req.Host.Port != library.Port || (host != address && !(local && host == "localhost")) ||
                ctx.Connection.RemoteIpAddress is not { } ip || (local ? !IPAddress.IsLoopback(ip) : !library.Lan || !Adapter.IsPrivate(ip)) ||
                (req.Headers.TryGetValue("Origin", out var origin) && origin.ToString() != "http://" + req.Host))
            { ctx.Response.StatusCode = 403; return; }
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data: blob: https: http:; style-src 'self' 'unsafe-inline'; font-src 'self' data:; worker-src blob: 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'";
            ctx.Response.Headers.CacheControl = req.Path.StartsWithSegments("/assets") ? "public, max-age=86400" : "no-store";
            await next(ctx);
        });
        app.UseStaticFiles(new StaticFileOptions {
            FileProvider = assets, RequestPath = "/assets"
        });
        app.MapGet("/", () => Results.File(Path.Combine(root, "site", "index.html"), "text/html; charset=utf-8"));
        app.MapGet("/favicon.ico", () => Results.File(Path.Combine(AppContext.BaseDirectory, "zhiyu.ico"), "image/x-icon"));
        app.MapGet("/api/revision", () => Results.Json(Revision));
        app.MapGet("/api/library", (HttpContext ctx) => Results.Json(new {
            library.Id, library.Name, Revision, home = Catalog.HomeId,
            sources = library.Sources.Where(s => s.Enabled).Select(s => new {s.Id, s.Name}),
            docs = Catalog.Docs.Select(d => new { d.Id, d.SourceId, d.Path, d.Title }),
            ai = local && ai?.Enabled == true, semantic = local && ai != null,
            models = local ? ai?.Models ?? [] : Array.Empty<string>(), aiStatus = local ? AiStatus : ""
        }));
        app.MapGet("/api/doc", (string id) => Catalog.Docs.FirstOrDefault(d => d.Id == id) is { } doc
            ? Results.Text(doc.Text, "text/plain; charset=utf-8") : Results.NotFound());
        app.MapGet("/api/image", (string id, string path) => Catalog.Image(id, path) is { } image
            ? Results.Bytes(image.Data, image.Mime) : Results.NotFound());
        app.MapGet("/api/search", (string q) => Results.Json(Catalog.Search(q)));
        app.MapGet("/api/semantic", async (HttpContext ctx,string q) => local && ai is { } service
            ? Results.Json(await service.SearchAsync(q,ctx.RequestAborted)) : Results.NotFound());
        app.MapPost("/api/chat", async (HttpContext ctx) => {
            if (!local || ai is not { Enabled:true } service || !ctx.Request.HasJsonContentType())
            { ctx.Response.StatusCode = 403; return; }
            ctx.Response.ContentType = "application/x-ndjson; charset=utf-8";
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ctx.RequestAborted);
            var body = await ctx.Request.ReadFromJsonAsync<JsonElement>(linked.Token);
            await service.ChatAsync(body, ctx.Response.Body, linked.Token);
        });
    }

    private static async Task StopListener(WebApplication app)
    {
        try { await app.StopAsync(TimeSpan.FromSeconds(3)); }
        finally { await app.DisposeAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        Catalog.Changed -= OnChanged;
        try { await Task.WhenAll(listeners.Values.Select(StopListener)); }
        finally {
            assets.Dispose();
            Catalog.Dispose();
            ai?.Dispose();
            lifetime.Dispose();
        }
    }
}
