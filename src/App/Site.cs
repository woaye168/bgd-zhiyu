using System.Net;
using System.Net.NetworkInformation;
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
    private readonly Library library;
    private readonly WebApplication app;
    private readonly PhysicalFileProvider assets;
    private readonly AiService? ai;
    private readonly CancellationTokenSource lifetime = new();
    private readonly string[] hosts;
    public string[] Urls { get; }
    public Catalog Catalog { get; }
    public string AiStatus => ai == null ? "未启用" : $"{ai.ChatStatus} · {ai.Status}";

    public Site(Library lib, Store store)
    {
        library = lib;
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && IsPrivate(ip))
            .Select(ip => ip.ToString()).Distinct().ToArray();
        hosts = lib.Lan ? ["127.0.0.1", .. addresses] : ["127.0.0.1"];
        Urls = hosts.Select(host => $"http://{host}:{lib.Port}/").ToArray();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions {
            Args = [], ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 512 * 1024;
            foreach (var host in hosts) options.Listen(IPAddress.Parse(host), lib.Port);
        });
        app = builder.Build();
        assets = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"web","assets"));
        if (lib.Ai) ai = new AiService(store.AiPath, Path.Combine(store.Root, "index", lib.Id));
        Catalog = new Catalog(lib.Sources, lib.Home, lib.Ignore, lib.AutoRefresh);
        Catalog.Changed += OnChanged;
    }

    static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    private void OnChanged() => Index(false);
    private void Index(bool force) => ai?.Update(Catalog.Docs.Select(d => new AiDoc(d.Id,d.Title,d.Text)).ToList(), force);

    public async Task RebuildAsync()
    {
        await Catalog.RefreshAsync(true, lifetime.Token);
        Index(true);
    }

    private static bool Local(HttpContext ctx) => ctx.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);

    public async Task StartAsync()
    {
        await Catalog.RefreshAsync(false, lifetime.Token);
        if (Catalog.Docs.Count != 0) Index(false);
        var root = Path.Combine(AppContext.BaseDirectory, "web");
        app.Use(async (ctx,next) => {
            var req = ctx.Request;
            bool local = Local(ctx);
            var host = req.Host.Host;
            if (req.Host.Port != library.Port || (!hosts.Contains(host) && host != "localhost") ||
                (!local && (!library.Lan || ctx.Connection.RemoteIpAddress is not { } ip || !IsPrivate(ip))) ||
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
        app.MapGet("/api/revision", () => Results.Json(Catalog.Revision));
        app.MapGet("/api/library", (HttpContext ctx) => Results.Json(new {
            library.Id, library.Name, Catalog.Revision, home = Catalog.HomeId,
            sources = library.Sources.Where(s => s.Enabled).Select(s => new {s.Id, s.Name}),
            docs = Catalog.Docs.Select(d => new { d.Id, d.SourceId, d.Path, d.Title }),
            ai = Local(ctx) && ai?.Enabled == true, semantic = Local(ctx) && ai != null,
            models = Local(ctx) ? ai?.Models ?? [] : Array.Empty<string>(), aiStatus = Local(ctx) ? AiStatus : ""
        }));
        app.MapGet("/api/doc", (string id) => Catalog.Docs.FirstOrDefault(d => d.Id == id) is { } doc
            ? Results.Text(doc.Text, "text/plain; charset=utf-8") : Results.NotFound());
        app.MapGet("/api/image", (string id, string path) => Catalog.Image(id, path) is { } image
            ? Results.Bytes(image.Data, image.Mime) : Results.NotFound());
        app.MapGet("/api/search", (string q) => Results.Json(Catalog.Search(q)));
        app.MapGet("/api/semantic", async (HttpContext ctx,string q) => Local(ctx) && ai != null
            ? Results.Json(await ai.SearchAsync(q,ctx.RequestAborted)) : Results.NotFound());
        app.MapPost("/api/chat", async (HttpContext ctx) => {
            if (!Local(ctx) || ai?.Enabled != true || !ctx.Request.HasJsonContentType())
            { ctx.Response.StatusCode = 403; return; }
            ctx.Response.ContentType = "application/x-ndjson; charset=utf-8";
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ctx.RequestAborted);
            var body = await ctx.Request.ReadFromJsonAsync<JsonElement>(linked.Token);
            await ai.ChatAsync(body, ctx.Response.Body, linked.Token);
        });
        await app.StartAsync(lifetime.Token);
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        Catalog.Changed -= OnChanged;
        try { await app.StopAsync(TimeSpan.FromSeconds(3)); }
        finally {
            await app.DisposeAsync();
            assets.Dispose();
            Catalog.Dispose();
            ai?.Dispose();
            lifetime.Dispose();
        }
    }
}
