using System.Net;
using System.Net.Sockets;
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
    private volatile Library library;
    private CancellationTokenSource guests = new();
    private readonly Store store;
    private readonly Dictionary<string,WebApplication> listeners = [];
    private readonly PhysicalFileProvider assets;
    private volatile AiService? ai;
    private readonly object indexLock = new();
    private readonly CancellationTokenSource lifetime = new();
    private int epoch, guestEpoch;
    private string Revision(bool local) => $"{Catalog.Revision}-{Volatile.Read(ref epoch)}-{(local ? 0 : Volatile.Read(ref guestEpoch))}";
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
        if (Adapter.TestLoopback && !local && address != Adapter.GuestLoopback)
            throw new InvalidOperationException("隔离测试仅允许本机回环监听");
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

    public async Task NetworkAsync(Adapter[] adapters, bool starting = false)
    {
        var wanted = adapters.Where(a => library.Lan).OrderByDescending(a => a.Id == library.PreferredAdapter)
            .Select(a => a.Address).Distinct().ToArray();
        foreach (var address in listeners.Keys.Where(x => x != "127.0.0.1" && !wanted.Contains(x)).ToArray()) {
            if (listeners.Remove(address,out var old)) await StopListener(old);
        }
        List<string> failed = [];
        foreach (var address in wanted.Where(a => !listeners.ContainsKey(a))) {
            try { await ListenAsync(address); }
            catch (Exception ex) when (ex is IOException or SocketException) {
                // Only a cold start may move the port. Hot network changes must preserve local readers.
                if (starting && PortOccupied(ex)) throw;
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
            ai.Update(Catalog.Docs.Where(d => string.IsNullOrEmpty(d.Error)).Select(d => new AiDoc(d.Id,d.Title,d.Text,d.Path,d.SourceId,
                names.GetValueOrDefault(d.SourceId,"首页"),d.Sheets)).ToArray(), force);
        }
    }

    public async Task ApplyAsync(Library value, bool reloadAi = false)
    {
        var old = library;
        library = value;
        if (old.LanAi != value.LanAi || old.Lan != value.Lan || old.Ai != value.Ai) {
            Interlocked.Exchange(ref guests, new()).Cancel();
            Interlocked.Increment(ref guestEpoch);
        }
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

    public async Task RefreshAsync()
    {
        string before = Catalog.Revision;
        await Catalog.RefreshAsync(false,lifetime.Token);
        if (Catalog.Revision != before) Index(false);
    }

    public bool ContainsPath(string full) => library.Sources.Where(s=>s.Enabled).Any(s =>
        full.Equals(s.Path,StringComparison.OrdinalIgnoreCase) ||
        full.StartsWith(Path.TrimEndingDirectorySeparator(s.Path)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        || full.Equals(library.Home,StringComparison.OrdinalIgnoreCase);

    private IResult SheetPage(string id,int sheet,int? offset,int? limit,int? row)
    {
        var doc = Catalog.Docs.FirstOrDefault(d=>d.Id==id);
        if (doc?.Sheets is not {} sheets || sheet < 0 || sheet >= sheets.Length) return Results.NotFound();
        var rows = sheets[sheet].Rows;
        int take = Math.Clamp(limit ?? 150,1,300);
        int start = Math.Clamp(offset ?? 0,0,rows.Length);
        if (row.HasValue) {
            int pos = Array.FindIndex(rows,x=>x.Number==row.Value);
            if (pos < 0) return Results.NotFound();
            start = pos / take * take;
        }
        return Results.Json(new { offset=start,total=rows.Length,rows=rows.Skip(start).Take(take) });
    }

    private bool PortOccupied(Exception error)
    {
        for (Exception? e = error; e != null; e = e.InnerException) {
            if (e is Microsoft.AspNetCore.Connections.AddressInUseException ||
                e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }) return true;
            // On Windows an exclusive listener can produce WSAEACCES instead of WSAEADDRINUSE.
            if (e is SocketException { SocketErrorCode: SocketError.AccessDenied }) {
                var endpoints = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                return endpoints.Any(p => p.Port == library.Port && !listeners.ContainsKey(p.Address.ToString()));
            }
        }
        return false;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        await Catalog.RefreshAsync(false, ct);
        var adapters = Adapter.Discover();
        var reserved = store.Items.Select(x => x.Port).ToHashSet();
        int original = library.Port;
        for (int attempt = 0; ; attempt++) {
            ct.ThrowIfCancellationRequested();
            try {
                await ListenAsync("127.0.0.1");
                await NetworkAsync(adapters, starting:true);
                break;
            } catch (Exception ex) when (attempt < 8 && PortOccupied(ex)) {
                await Task.WhenAll(listeners.Values.Select(StopListener));
                listeners.Clear();
                reserved.Add(library.Port);
                library = library with { Port = library.AvailablePort(reserved) };
            }
        }
        ct.ThrowIfCancellationRequested();
        if (library.Ai) ReloadAi();
        if (library.Port != original) {
            store.Commit(store.Items.Select(x => x.Id == library.Id ? library : x).ToList());
            store.Log($"站点 {library.Id} 端口占用，已调整 {original} → {library.Port}");
        }
    }

    private void MapRoutes(WebApplication app, string address, bool local)
    {
        bool CanConnect(IPAddress ip) => local ? IPAddress.IsLoopback(ip) : library.Lan &&
            (Adapter.TestLoopback && address == Adapter.GuestLoopback ? IPAddress.IsLoopback(ip) : Adapter.IsPrivate(ip));
        bool CanAsk() => library.Ai && (local || library.Lan && library.LanAi);
        var root = Path.Combine(AppContext.BaseDirectory, "web");
        app.Use(async (ctx,next) => {
            var req = ctx.Request;
            var host = req.Host.Host;
            if (req.Host.Port != library.Port || (host != address && !(local && host == "localhost")) ||
                ctx.Connection.RemoteIpAddress is not { } ip || !CanConnect(ip) ||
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
        app.MapGet("/api/revision", () => Results.Json(Revision(local)));
        app.MapGet("/api/library", (HttpContext ctx) => Results.Json(new {
            library.Id, library.Name, revision = Revision(local), home = Catalog.HomeId,
            sources = library.Sources.Where(s => s.Enabled).Select(s => new {s.Id, s.Name}),
            docs = Catalog.Docs.Select(d => new { d.Id, d.SourceId, d.Path, d.Title, d.Error,
                sheets = (d.Sheets ?? []).Select(s => new { s.Name, count = s.Rows.Length }) }),
            local, ai = CanAsk() && ai?.Enabled == true, semantic = CanAsk() && ai != null,
            models = local ? ai?.Models ?? [] : Array.Empty<string>(), aiStatus = local ? AiStatus : ""
        }));
        app.MapGet("/api/sheet", SheetPage);
        app.MapGet("/api/doc", (string id) => Catalog.Docs.FirstOrDefault(d => d.Id == id && d.Sheets == null) is { } doc
            ? Results.Text(doc.Text, "text/plain; charset=utf-8") : Results.NotFound());
        app.MapGet("/api/image", (string id, string path) => Catalog.Image(id, path) is { } image
            ? Results.Bytes(image.Data, image.Mime) : Results.NotFound());
        app.MapGet("/api/search", (string q) => Results.Json(Catalog.Search(q)));
        app.MapGet("/api/semantic", async (HttpContext ctx,string q) => {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(local ? lifetime.Token : guests.Token,ctx.RequestAborted);
            if (!CanAsk() || ai is not { } service) return Results.NotFound();
            return Results.Json(await service.SearchAsync(q,linked.Token));
        });
        app.MapPost("/api/chat", async (HttpContext ctx) => {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(local ? lifetime.Token : guests.Token, ctx.RequestAborted);
            if (!CanAsk() || ai is not { Enabled:true } service || !ctx.Request.HasJsonContentType())
            { ctx.Response.StatusCode = 403; return; }
            ctx.Response.ContentType = "application/x-ndjson; charset=utf-8";
            var body = await ctx.Request.ReadFromJsonAsync<JsonElement>(linked.Token);
            if (!local) {
                if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("messages",out var messages)) { ctx.Response.StatusCode=400; return; }
                string? docId = body.TryGetProperty("docId",out var doc) && doc.ValueKind==JsonValueKind.String ? doc.GetString() : null;
                body = JsonSerializer.SerializeToElement(new { docId, messages });
            }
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
        guests.Cancel();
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
