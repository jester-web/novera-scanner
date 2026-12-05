using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;
using NoveraServer;

var builder = WebApplication.CreateBuilder(args);

var opts = new NoveraOptions();
builder.Configuration.GetSection("Novera").Bind(opts);
var trustForwardedHeaders = opts.TrustedProxyIps.Length > 0 || opts.TrustedProxyNetworks.Length > 0;
var root = builder.Environment.ContentRootPath;
var dataDir = Path.GetFullPath(Path.Combine(root, opts.DataDir));
Directory.CreateDirectory(dataDir);

using var startupLoggerFactory = LoggerFactory.Create(logging => logging.AddConsole());
var firestore = FirestoreMirror.TryCreate(builder.Configuration, startupLoggerFactory.CreateLogger<FirestoreMirror>());
var dbPath = Path.Combine(dataDir, "novera.db");
var db = new Db(dbPath, firestore);
if (firestore != null)
{
    try
    {
        firestore.TestAsync().GetAwaiter().GetResult();
        startupLoggerFactory.CreateLogger<FirestoreMirror>().LogInformation("Firestore yazma testi başarılı.");
    }
    catch (Exception ex)
    {
        startupLoggerFactory.CreateLogger<FirestoreMirror>().LogError(ex, "Firestore yazma testi başarısız.");
    }
}
var template = new ClientTemplate(Path.GetFullPath(Path.Combine(root, opts.ClientExePath)));
var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
var discordUserCache = new ConcurrentDictionary<string, (DateTime ExpiresAt, DiscordUserInfo User)>(StringComparer.Ordinal);
var panelUrl = string.IsNullOrWhiteSpace(opts.PanelUrl) ? $"http://localhost:{opts.PanelPort}" : opts.PanelUrl.TrimEnd('/');

builder.Services.AddSingleton(opts);
builder.Services.AddSingleton(db);
builder.Services.AddHttpClient(nameof(Ga4Analytics));
builder.Services.AddSingleton<Ga4Analytics>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Ga4Analytics>());
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
builder.Services.AddRequestDecompression();
// Forwarded client IP and HTTPS scheme are honored only from configured
// TrustedProxyIps/TrustedProxyNetworks. Forwarded hosts never choose API origins.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = trustForwardedHeaders
        ? ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        : ForwardedHeaders.None;
    o.ForwardLimit = null;
    o.KnownProxies.Clear();
    o.KnownIPNetworks.Clear();
#pragma warning disable ASPDEPR005 // Clear the legacy collection too; the middleware still honors it.
    o.KnownNetworks.Clear();
#pragma warning restore ASPDEPR005
    foreach (var raw in opts.TrustedProxyIps)
    {
        if (!IPAddress.TryParse(raw.Trim(), out var proxy))
            throw new InvalidOperationException($"Novera:TrustedProxyIps değeri geçerli bir IP değil: {raw}");
        o.KnownProxies.Add(proxy);
    }
    foreach (var raw in opts.TrustedProxyNetworks)
    {
        if (!System.Net.IPNetwork.TryParse(raw.Trim(), out var network))
            throw new InvalidOperationException($"Novera:TrustedProxyNetworks değeri geçerli bir CIDR değil: {raw}");
        o.KnownIPNetworks.Add(network);
    }
});
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 20 * 1024 * 1024);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "novera_auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    o.Events.OnValidatePrincipal = async c =>
    {
        var id = c.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var row = id == null ? null : db.Row("""
            SELECT u.disabled, COALESCE(o.disabled,0) AS owner_disabled
            FROM users u LEFT JOIN users o ON o.id=u.parent_id WHERE u.id=$id
            """, new { id = long.Parse(id) });
        if (row == null || Convert.ToInt64(row["disabled"]) != 0 || Convert.ToInt64(row["owner_disabled"]) != 0)
        {
            c.RejectPrincipal();
            await c.HttpContext.SignOutAsync();
        }
    };
});
builder.Services.AddAuthorization(o => o.AddPolicy("super", p => p.RequireRole("super")));

static string ClientIp(HttpContext ctx)
{
    var remote = ctx.Connection.RemoteIpAddress;
    if (remote != null)
    {
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        return remote.ToString();
    }
    return "?";
}

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    static RateLimitPartition<string> PerIp(HttpContext ctx, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(ctx),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) });
    o.AddPolicy("pin", ctx => PerIp(ctx, 10));
    o.AddPolicy("widget", ctx => PerIp(ctx, 20));
    o.AddPolicy("lookup", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is string id ? "user:" + id : "ip:" + ClientIp(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("pin-create", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is string id ? "user:" + id : "ip:" + ClientIp(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("login", ctx => PerIp(ctx, 10));
    o.AddPolicy("client", ctx => PerIp(ctx, 120));
    o.AddPolicy("webhook", ctx => PerIp(ctx, 5));
    o.AddPolicy("shopier", ctx => PerIp(ctx, 10));
    o.AddPolicy("shopier-webhook", ctx => PerIp(ctx, 60));
});

var app = builder.Build();
var vtProtector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("novera-virustotal-api-key-v1");
var analytics = app.Services.GetRequiredService<Ga4Analytics>();
var web = app.Environment.WebRootPath;
var widgetToken = Environment.GetEnvironmentVariable("NOVERA_WIDGET_TOKEN")?.Trim();
var siteFiles = new PhysicalFileProvider(Path.Combine(web, "site"));
var panelFiles = new PhysicalFileProvider(Path.Combine(web, "panel"));
var sharedFiles = new PhysicalFileProvider(Path.Combine(web, "shared"));

if (trustForwardedHeaders) app.UseForwardedHeaders();
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "İşlenmeyen istek hatası: {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.Clear();
            ctx.Response.StatusCode = 500;
            var isApi = ctx.Request.Path.StartsWithSegments("/api") ||
                        ctx.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
            var errFile = Path.Combine(web, "site", "500.html");
            if (!isApi && HttpMethods.IsGet(ctx.Request.Method) && File.Exists(errFile))
            {
                ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.SendFileAsync(errFile);
            }
            else
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsJsonAsync(new { error = "internal_error" });
            }
        }
    }
});
if (!app.Environment.IsDevelopment())
{
    app.Use(async (ctx, next) =>
    {
        if (!ctx.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
        {
            var forwardedProto = ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault();
            var isHttps = ctx.Request.IsHttps || string.Equals(forwardedProto, "https", StringComparison.OrdinalIgnoreCase);
            var host = ctx.Request.Host.Host;
            var isWww = host.Equals("www.noverascanner.com", StringComparison.OrdinalIgnoreCase);
            if (!isHttps || isWww)
            {
                var targetHost = isWww ? "noverascanner.com" : ctx.Request.Host.Value;
                ctx.Response.Redirect($"https://{targetHost}{ctx.Request.Path}{ctx.Request.QueryString}", permanent: true);
                return;
            }
        }
        await next();
    });
}
Seed.Run(db, opts, dataDir, app.Logger);
if (!File.Exists(template.Path))
    app.Logger.LogWarning("Scanner EXE bulunamadı: {Path} — önce build.ps1 çalıştır.", template.Path);

// ---------- two websites on one server: panel (by port or host) and the public site ----------
bool IsPanel(HttpContext ctx) =>
    ctx.Request.Path.StartsWithSegments("/panel") ||
    ctx.Connection.LocalPort == opts.PanelPort ||
    opts.PanelHosts.Any(h =>
        string.Equals(h, ctx.Request.Host.Host, StringComparison.OrdinalIgnoreCase));
var legacyPanelPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "/login.html", "/scan.html", "/customize.html", "/team.html",
    "/sessions.html", "/account.html", "/super.html"
};
var panelAssetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "/panel.css", "/panel.js", "/login.js", "/dashboard.js", "/customize.js",
    "/custom-strings.js", "/overview.js", "/leaderboard.js", "/lookup.js", "/notifications.js", "/tutorial.js", "/team.js", "/sessions.js", "/account.js", "/scan.js", "/super.js"
};
var cleanPages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["/"] = "/index.html",
    ["/pin"] = "/pin.html",
    ["/privacy"] = "/privacy.html",
    ["/terms"] = "/terms.html",
    ["/refund"] = "/refund.html",
    ["/dmca"] = "/dmca.html",
    ["/partner"] = "/partner.html",
    ["/security"] = "/security.html",
    ["/panel/login"] = "/panel/login.html",
    ["/panel/scans"] = "/panel/scans.html",
    ["/panel/leaderboard"] = "/panel/leaderboard.html",
    ["/panel/lookup"] = "/panel/lookup.html",
    ["/panel/notifications"] = "/panel/notifications.html",
    ["/panel/tutorial"] = "/panel/tutorial.html",
    ["/panel/scan"] = "/panel/scan.html",
    ["/panel/customize"] = "/panel/customize.html",
    ["/panel/custom-strings"] = "/panel/custom-strings.html",
    ["/panel/team"] = "/panel/team.html",
    ["/panel/sessions"] = "/panel/sessions.html",
    ["/panel/account"] = "/panel/account.html",
    ["/panel/super"] = "/panel/super.html"
};

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    var cspNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
    ctx.Items["GtmCspNonce"] = cspNonce;
    h["X-Content-Type-Options"] = "nosniff";
    var isWidget = ctx.Request.Path.Equals("/widget/lookup.html", StringComparison.OrdinalIgnoreCase);
    if (!isWidget) h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    h["Content-Security-Policy"] = $"default-src 'self'; script-src 'self' https://www.googletagmanager.com 'nonce-{cspNonce}'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob: https://cdn.discordapp.com https://www.google-analytics.com; connect-src 'self' https://www.googletagmanager.com https://www.google-analytics.com https://region1.google-analytics.com; frame-src 'self' https://www.googletagmanager.com; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors {(isWidget ? "*" : "'none'")}";
    if (!app.Environment.IsDevelopment()) h["Strict-Transport-Security"] = "max-age=15552000";
    if (IsPanel(ctx) || ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/d") || ctx.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
        h["X-Robots-Tag"] = "noindex, nofollow";
    await next();
});
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "/";
    if (path.Length > 1 && path.EndsWith('/') && !path.StartsWith("/panel", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.Redirect(path.TrimEnd('/') + ctx.Request.QueryString, permanent: true);
        return;
    }
    if (cleanPages.TryGetValue(path, out var document))
    {
        ctx.Request.Path = document;
        await next();
        return;
    }
    var clean = cleanPages.FirstOrDefault(x => x.Value.Equals(path, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrEmpty(clean.Key))
    {
        ctx.Response.Redirect(clean.Key + ctx.Request.QueryString, permanent: true);
        return;
    }
    await next();
});
app.Use(async (ctx, next) =>
{
    var originalBody = ctx.Response.Body;
    await using var buffer = new MemoryStream();
    ctx.Response.Body = buffer;
    try
    {
        await next();
        var isPublicHtml = ctx.Response.StatusCode == 200 &&
            ctx.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true &&
            !IsPanel(ctx) && !ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Path.StartsWithSegments("/d");
        if (isPublicHtml)
        {
            var file = Path.GetFileName(ctx.Request.Path.Value ?? "").ToLowerInvariant();
            var seo = file switch
            {
                "privacy.html" => ("Gizlilik · Novera Scanner", "Privacy · Novera Scanner", "Novera Scanner'ın oyuncu bilgisayarından hangi verileri topladığını, kime gönderdiğini ve ne kadar sakladığını açıklayan gizlilik bildirimi.", "Privacy information explaining what Novera Scanner collects from a player's PC, who receives it and how long it is kept.", "/privacy"),
                "terms.html" => ("Kullanım şartları · Novera Scanner", "Terms of use · Novera Scanner", "Novera Scanner hizmetinin kullanım şartları, yetkili tarama kuralları ve kabul edilebilir kullanım ilkeleri.", "Novera Scanner terms of use, authorised scanning rules and acceptable use principles.", "/terms"),
                "refund.html" => ("İade ve satın alma · Novera Scanner", "Refunds and purchases · Novera Scanner", "Novera Scanner abonelik satın alma, destek ve iade talepleri hakkında bilgiler.", "Information about Novera Scanner subscription purchases, support and refund requests.", "/refund"),
                "dmca.html" => ("DMCA · Novera Scanner", "DMCA · Novera Scanner", "Novera Scanner DMCA ve telif hakkı bildirimleri için başvuru ve iletişim bilgileri.", "How to submit a DMCA or copyright notice to Novera Scanner.", "/dmca"),
                "partner.html" => ("Partnerlik · Novera Scanner", "Partnerships · Novera Scanner", "Novera Scanner ile FiveM toplulukları, içerik üreticileri ve teknik projeler için partnerlik bilgileri.", "Partnership information for FiveM communities, creators and technical projects working with Novera Scanner.", "/partner"),
                "security.html" => ("Güvenlik bildirimi · Novera Scanner", "Security disclosure · Novera Scanner", "Novera Scanner güvenlik açıklarını sorumlu biçimde bildirme süreci ve iletişim bilgileri.", "How to report a potential security issue in Novera Scanner responsibly.", "/security"),
                _ => ("", "", "", "", "")
            };
            buffer.Position = 0;
            using var reader = new StreamReader(buffer, Encoding.UTF8, leaveOpen: true);
            var html = await reader.ReadToEndAsync();
            var cspNonce = ctx.Items["GtmCspNonce"] as string ?? "";
            var gtmHead = $"<script nonce=\"{cspNonce}\">(function(w,d,s,l,i){{w[l]=w[l]||[];w[l].push({{'gtm.start':new Date().getTime(),event:'gtm.js'}});var f=d.getElementsByTagName(s)[0],j=d.createElement(s),dl=l!='dataLayer'?'&l='+l:'';j.async=true;j.src='https://www.googletagmanager.com/gtm.js?id='+i+dl;f.parentNode.insertBefore(j,f);}})(window,document,'script','dataLayer','GTM-PKDWZG3V');</script>";
            var gtmBody = "<noscript><iframe src=\"https://www.googletagmanager.com/ns.html?id=GTM-PKDWZG3V\" height=\"0\" width=\"0\" style=\"display:none;visibility:hidden\"></iframe></noscript>";
            html = html.Replace("</head>", gtmHead + "</head>", StringComparison.OrdinalIgnoreCase);
            html = Regex.Replace(html, "<body([^>]*)>", "$0" + gtmBody, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (!string.IsNullOrEmpty(seo.Item1))
            {
                Func<string, string> encode = HtmlEncoder.Default.Encode;
                var trTitle = encode(seo.Item1);
                var enTitle = encode(seo.Item2);
                var trDescription = encode(seo.Item3);
                var enDescription = encode(seo.Item4);
                var canonicalUrl = encode($"https://noverascanner.com{seo.Item5}");
                var activeTitle = ctx.Request.Headers.AcceptLanguage.FirstOrDefault()?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true
                    ? seo.Item2
                    : seo.Item1;
                var breadcrumbJson = new JsonObject
                {
                    ["@context"] = "https://schema.org",
                    ["@type"] = "BreadcrumbList",
                    ["itemListElement"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["@type"] = "ListItem",
                            ["position"] = 1,
                            ["name"] = "Novera Scanner",
                            ["item"] = "https://noverascanner.com/"
                        },
                        new JsonObject
                        {
                            ["@type"] = "ListItem",
                            ["position"] = 2,
                            ["name"] = activeTitle,
                            ["item"] = $"https://noverascanner.com{seo.Item5}"
                        }
                    }
                };
                var breadcrumbScript = JsonSerializer.Serialize(breadcrumbJson);
                var tags = $"<meta name=\"description\" data-tr=\"{trDescription}\" data-en=\"{enDescription}\" content=\"{trDescription}\"><link rel=\"canonical\" href=\"{canonicalUrl}\"><meta property=\"og:type\" content=\"article\"><meta property=\"og:title\" data-tr=\"{trTitle}\" data-en=\"{enTitle}\" content=\"{trTitle}\"><meta property=\"og:description\" data-tr=\"{trDescription}\" data-en=\"{enDescription}\" content=\"{trDescription}\"><meta property=\"og:url\" content=\"{canonicalUrl}\"><meta property=\"og:image\" content=\"https://noverascanner.com/shared/og-banner.png\"><meta name=\"twitter:card\" content=\"summary_large_image\"><meta name=\"twitter:title\" data-tr=\"{trTitle}\" data-en=\"{enTitle}\" content=\"{trTitle}\"><meta name=\"twitter:description\" data-tr=\"{trDescription}\" data-en=\"{enDescription}\" content=\"{trDescription}\"><meta name=\"twitter:image\" content=\"https://noverascanner.com/shared/og-banner.png\"><script type=\"application/ld+json\">{breadcrumbScript}</script>";
                html = html.Replace("</head>", tags + "</head>", StringComparison.OrdinalIgnoreCase);
            }
            buffer.SetLength(0);
            await using var writer = new StreamWriter(buffer, new UTF8Encoding(false), 1024, leaveOpen: true);
            await writer.WriteAsync(html);
            await writer.FlushAsync();
        }
        ctx.Response.ContentLength = null;
        buffer.Position = 0;
        await buffer.CopyToAsync(originalBody);
    }
    finally
    {
        ctx.Response.Body = originalBody;
    }
});
app.Use(async (ctx, next) =>
{
    await next();
    var p = ctx.Request.Path.Value ?? "/";
    if (ctx.Response.StatusCode == 404 && !ctx.Response.HasStarted &&
        HttpMethods.IsGet(ctx.Request.Method) &&
        !ctx.Request.Path.StartsWithSegments("/api") &&
        !IsPanel(ctx) &&
        (!Path.HasExtension(p) || p.EndsWith(".html", StringComparison.OrdinalIgnoreCase)))
    {
        var notFoundFile = Path.Combine(web, "site", "404.html");
        if (File.Exists(notFoundFile))
        {
            ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.SendFileAsync(notFoundFile);
        }
    }
});
app.UseRequestDecompression();
// Protect panel documents before static files can stream their HTML. This
// prevents the unauthenticated panel shell from briefly flashing before the
// client-side /api/auth/me check redirects to Discord login.
app.UseAuthentication();
app.Use(async (ctx, next) =>
{
    if (legacyPanelPages.Contains(ctx.Request.Path.Value ?? ""))
    {
        ctx.Response.Redirect($"/panel{ctx.Request.Path}{ctx.Request.QueryString}");
        return;
    }
    var panelDocument = ctx.Request.Path.StartsWithSegments("/panel") &&
        (ctx.Request.Path == "/panel" || ctx.Request.Path == "/panel/" ||
         (ctx.Request.Path.Value?.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ?? false));
    var loginDocument = ctx.Request.Path.Equals("/panel/login.html", StringComparison.OrdinalIgnoreCase);
    if (panelDocument && !loginDocument && !(ctx.User.Identity?.IsAuthenticated ?? false))
    {
        ctx.Response.Redirect("/panel/login.html");
        return;
    }
    await next();
});
app.UseStaticFiles(new StaticFileOptions { FileProvider = sharedFiles, RequestPath = "/shared" });
// Panel pages use root-relative asset URLs. Serve those assets independently
// of host detection so they also work behind a single-host Docker proxy.
app.UseWhen(ctx => panelAssetNames.Contains(ctx.Request.Path.Value ?? ""), b =>
{
    b.Use(async (ctx, next) =>
    {
        ctx.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        ctx.Response.Headers.Pragma = "no-cache";
        await next();
    });
    b.UseStaticFiles(new StaticFileOptions { FileProvider = panelFiles });
});
app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/panel"), b =>
{
    b.Use(async (ctx, next) =>
    {
        ctx.Request.Path = ctx.Request.Path.Value!["/panel".Length..];
        await next();
    });

    b.UseDefaultFiles(new DefaultFilesOptions { FileProvider = panelFiles });
    b.UseStaticFiles(new StaticFileOptions { FileProvider = panelFiles });
});
app.UseWhen(ctx => !IsPanel(ctx) &&
    !ctx.Request.Path.Equals("/robots.txt", StringComparison.OrdinalIgnoreCase) &&
    !ctx.Request.Path.Equals("/sitemap.xml", StringComparison.OrdinalIgnoreCase) &&
    !ctx.Request.Path.Equals("/404.html", StringComparison.OrdinalIgnoreCase) &&
    !ctx.Request.Path.Equals("/500.html", StringComparison.OrdinalIgnoreCase), b =>
{
    b.UseDefaultFiles(new DefaultFilesOptions { FileProvider = siteFiles });
    b.UseStaticFiles(new StaticFileOptions { FileProvider = siteFiles });
});
app.UseRouting();
app.Use(async (ctx, next) =>
{
    if (ctx.GetEndpoint()?.Metadata.GetMetadata<MaxRequestBodySizeMetadata>() is { } limit &&
        ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
        bodySize.MaxRequestBodySize = limit.MaxBytes;
    await next();
});
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/favicon.ico", () =>
{
    var faviconPath = Path.Combine(web, "favicon.ico");
    return File.Exists(faviconPath)
        ? Results.File(faviconPath, "image/x-icon")
        : Results.NotFound();
});

app.MapGet("/robots.txt", (HttpContext ctx) =>
{
    var robotsPath = Path.Combine(web, "site", "robots.txt");
    var body = File.Exists(robotsPath)
        ? File.ReadAllText(robotsPath, Encoding.UTF8)
        : "User-agent: *\nAllow: /\nDisallow: /panel/\nDisallow: /panel\nDisallow: /api/\nDisallow: /d/\nDisallow: /health\n\nSitemap: https://noverascanner.com/sitemap.xml\n";
    ctx.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.Text(body, "text/plain; charset=utf-8");
});

app.MapGet("/sitemap.xml", (HttpContext ctx) =>
{
    var entries = new (string Path, string File, string Freq, string Priority)[]
    {
        ("/", "index.html", "weekly", "1.0"),
        ("/pin", "pin.html", "monthly", "0.8"),
        ("/privacy", "privacy.html", "monthly", "0.5"),
        ("/terms", "terms.html", "monthly", "0.5"),
        ("/refund", "refund.html", "monthly", "0.4"),
        ("/dmca", "dmca.html", "monthly", "0.3"),
        ("/partner", "partner.html", "monthly", "0.6"),
        ("/security", "security.html", "monthly", "0.5"),
    };
    var sb = new StringBuilder();
    sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
    sb.AppendLine("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");
    foreach (var e in entries)
    {
        var full = Path.Combine(web, "site", e.File);
        var lastmod = (File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        sb.AppendLine("  <url>");
        sb.AppendLine($"    <loc>https://noverascanner.com{e.Path}</loc>");
        sb.AppendLine($"    <lastmod>{lastmod}</lastmod>");
        sb.AppendLine($"    <changefreq>{e.Freq}</changefreq>");
        sb.AppendLine($"    <priority>{e.Priority}</priority>");
        sb.AppendLine("  </url>");
    }
    sb.AppendLine("</urlset>");
    ctx.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.Text(sb.ToString(), "application/xml; charset=utf-8");
});

app.MapGet("/health", () =>
{
    try
    {
        _ = db.Scalar("SELECT 1");
        return Results.Json(new { status = "ok", database = "ok", time = DateTime.UtcNow });
    }
    catch
    {
        return Results.Json(new { status = "degraded", database = "error", time = DateTime.UtcNow }, statusCode: 503);
    }
});

// ---------- helpers ----------
var usernameRx = new Regex("^[a-zA-Z0-9_.-]{3,32}$");
var webhookPathRx = new Regex(@"^/api/webhooks/\d+/[\w-]+$");
bool ValidWebhook(string? value)
{
    if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
        uri.Port != 443 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
        !webhookPathRx.IsMatch(uri.AbsolutePath)) return false;
    return uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) ||
           uri.Host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase) ||
           uri.Host.Equals("ptb.discord.com", StringComparison.OrdinalIgnoreCase) ||
           uri.Host.Equals("ptb.discordapp.com", StringComparison.OrdinalIgnoreCase) ||
           uri.Host.Equals("canary.discord.com", StringComparison.OrdinalIgnoreCase) ||
           uri.Host.Equals("canary.discordapp.com", StringComparison.OrdinalIgnoreCase);
}
string PublicOrigin(HttpContext ctx)
{
    var value = !string.IsNullOrWhiteSpace(opts.PublicUrl)
        ? opts.PublicUrl.TrimEnd('/')
        : builder.Environment.IsDevelopment() ? $"{ctx.Request.Scheme}://{ctx.Request.Host}" : "";
    if (!Uri.TryCreate(value, UriKind.Absolute, out var origin) || origin.UserInfo.Length != 0 ||
        origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.AbsolutePath != "/") return "";
    if (!builder.Environment.IsDevelopment() && origin.Scheme != Uri.UriSchemeHttps) return "";
    if (builder.Environment.IsDevelopment() && origin.Scheme != Uri.UriSchemeHttps && !(origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback)) return "";
    return origin.GetLeftPart(UriPartial.Authority);
}
bool IsSameSiteOrigin(HttpContext ctx)
{
    var expected = PublicOrigin(ctx);
    var supplied = ctx.Request.Headers.Origin.ToString();
    return expected.Length > 0 && Uri.TryCreate(supplied, UriKind.Absolute, out var origin) &&
           origin.UserInfo.Length == 0 && origin.Query.Length == 0 && origin.Fragment.Length == 0 &&
           origin.GetLeftPart(UriPartial.Authority).Equals(expected, StringComparison.OrdinalIgnoreCase);
}
var colorRx = new Regex("^#[0-9a-fA-F]{6}$");
string[] sigTypes = ["keyword", "filename", "sha256", "sha1", "memstring"];
string[] severities = ["high", "medium", "low", "info"];
string[] teamRoles = ["staff", "viewer"];
string[] decisions = ["clean", "cheat", "suspicious"];

static IResult Err(int code, string message) => Results.Json(new { error = message }, statusCode: code);

bool ApplyShopierActivation(
    Microsoft.Data.Sqlite.SqliteConnection connection,
    Microsoft.Data.Sqlite.SqliteTransaction transaction,
    long userId,
    string orderId,
    string productId,
    string emailHash,
    string discordId,
    string serverName,
    string? serverIcon,
    string serverInvite,
    string? draftTokenHash)
{
    if (!ShopierActivation.TryGetProduct(productId, out var product)) return false;
    var account = db.Row(connection, transaction, "SELECT role,parent_id,discord_id,expires_at FROM users WHERE id=$id", new { id = userId });
    if (account == null || (string?)account["role"] == "super" || account["parent_id"] != null ||
        !string.Equals(account["discord_id"] as string, discordId, StringComparison.Ordinal)) return false;

    var nowUtc = DateTime.UtcNow;
    var existingExpiry = account["expires_at"] as string;
    var isAlreadyLifetime = existingExpiry?.StartsWith("9999-", StringComparison.Ordinal) == true;
    var expiry = product.Lifetime || isAlreadyLifetime
        ? "9999-12-31T23:59:59.999Z"
        : Db.Iso(DateTime.TryParse(existingExpiry, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) && parsed > nowUtc
            ? parsed.AddDays(product.Days)
            : nowUtc.AddDays(product.Days));

    if (db.Exec(connection, transaction, "UPDATE users SET server_name=$name,server_icon=$icon,server_invite=$invite,expires_at=$expiry,subscription_plan=$plan,max_members=$seats WHERE id=$id",
            new { name = serverName, icon = serverIcon, invite = serverInvite, expiry, plan = product.SubscriptionName, seats = product.Seats, id = userId }) != 1)
        return false;
    if (db.Exec(connection, transaction, "UPDATE shopier_orders SET activated_by=$user,activated_at=$now WHERE order_id=$order AND product_id=$product AND payment_status='paid' AND email_hash=$email AND activated_at IS NULL",
            new { user = userId, now = Db.Now(), order = orderId, product = productId, email = emailHash }) != 1)
        return false;
    if (draftTokenHash != null)
        db.Exec(connection, transaction, "DELETE FROM shopier_activation_drafts WHERE token_hash=$token", new { token = draftTokenHash });
    db.Exec(connection, transaction, "INSERT INTO audit_log(user_id,team_id,action,target,details,created_at) VALUES($user,$team,'shopier.subscription.activated',$order,$details,$now)",
        new { user = userId, team = userId, order = orderId, details = $"product={productId};seats={product.Seats}", now = Db.Now() });
    return true;
}

void Audit(UserCtx c, string action, string? target = null, string? details = null) =>
    db.Exec("INSERT INTO audit_log(user_id,team_id,action,target,details,created_at) VALUES($u,$t,$a,$g,$d,$now)",
        new { u = c.Id, t = c.TeamId, a = action, g = target, d = details, now = Db.Now() });

var teamStreams = new ConcurrentDictionary<long, ConcurrentDictionary<Guid, Channel<string>>>();
void NotifyTeam(long teamId, string kind = "refresh")
{
    if (!teamStreams.TryGetValue(teamId, out var subs)) return;
    foreach (var ch in subs.Values) ch.Writer.TryWrite(kind);
}
void NotifyAllTeams(string kind = "refresh")
{
    foreach (var subs in teamStreams.Values)
        foreach (var ch in subs.Values) ch.Writer.TryWrite(kind);
}

static string? DiscordAvatarUrl(object? discordId, object? avatarHash)
{
    if (avatarHash is string ah && !string.IsNullOrWhiteSpace(ah))
    {
        if (ah.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || ah.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return ah;
        if (discordId is string did && !string.IsNullOrWhiteSpace(did))
        {
            var ext = ah.StartsWith("a_", StringComparison.Ordinal) ? "gif" : "png";
            return $"https://cdn.discordapp.com/avatars/{did}/{ah}.{ext}?size=64";
        }
    }
    return null;
}

static string DiscordDefaultAvatarUrl(string discordId) =>
    ulong.TryParse(discordId, out var uid)
        ? $"https://cdn.discordapp.com/embed/avatars/{(uid >> 22) % 6}.png"
        : "https://cdn.discordapp.com/embed/avatars/0.png";

static string? MaskWidgetId(string? value) =>
    string.IsNullOrWhiteSpace(value) ? null : value.Length <= 8 ? value : value[..4] + new string('*', value.Length - 8) + value[^4..];

UserCtx Ctx(ClaimsPrincipal p) => CtxById(p.Id());

UserCtx CtxById(long userId)
{
    var u = db.Row("""
        SELECT u.id,u.username,u.role,u.parent_id,u.team_role,
               COALESCE(owner.expires_at,u.expires_at) AS subscription_expires_at,
               COALESCE(owner.subscription_plan,u.subscription_plan) AS subscription_plan,
               COALESCE(owner.role,u.role) AS owner_role
        FROM users u LEFT JOIN users owner ON owner.id=COALESCE(u.parent_id,u.id)
        WHERE u.id=$id
        """, new { id = userId })!;
    bool super = (string?)u["role"] == "super";
    bool ownerSuper = (string?)u["owner_role"] == "super";
    long? parent = u["parent_id"] as long?;
    var teamRole = super || parent == null ? "owner" : (string?)u["team_role"] ?? "viewer";
    return new UserCtx((long)u["id"]!, (string)u["username"]!, parent ?? (long)u["id"]!, teamRole, super, ownerSuper, u["subscription_expires_at"] as string, u["subscription_plan"] as string);
}

int TeamMaxMembers(long teamId)
{
    var val = db.Scalar("SELECT max_members FROM users WHERE id=$t", new { t = teamId });
    if (val != null && val != DBNull.Value && Convert.ToInt64(val) is long n && n > 0)
        return Math.Clamp((int)n, 1, 500);
    return opts.MaxTeamMembers;
}

object Me(UserCtx c)
{
    var team = db.Row("SELECT server_name,credits,brand_name FROM users WHERE id=$id", new { id = c.TeamId })!;
    var displayName = db.Scalar("SELECT COALESCE(NULLIF(discord_username,''),username) FROM users WHERE id=$id", new { id = c.Id }) as string ?? c.Username;
    var avatar = db.Row("SELECT discord_id,discord_avatar FROM users WHERE id=$id", new { id = c.Id });
    var avatarUrl = DiscordAvatarUrl(avatar?["discord_id"], avatar?["discord_avatar"]);
    var plan = !c.HasSubscription ? null : !string.IsNullOrWhiteSpace(c.SubscriptionPlan) ? c.SubscriptionPlan : c.IsUnlimitedSubscription ? "Sınırsız" : "Aktif Abonelik";
    var memberCount = 1 + Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM users WHERE parent_id=$t", new { t = c.TeamId }) ?? 0);
    var maxMembers = TeamMaxMembers(c.TeamId);
    return new
    {
        id = c.Id, username = c.Username, display_name = displayName, discord_id = avatar?["discord_id"], avatar_url = avatarUrl,
        role = c.IsSuper ? "super" : "admin", team_role = c.TeamRole, team_id = c.TeamId,
        team_name = team["server_name"], credits = team["credits"], unlimited = c.Unlimited,
        member_count = memberCount, max_members = maxMembers,
        subscription_active = c.HasSubscription, subscription_unlimited = c.IsUnlimitedSubscription,
        subscription_plan = plan, subscription_expires_at = c.SubscriptionExpiresAt,
        can_manage = c.CanManage, can_operate = c.CanOperate
    };
}

string EffectiveStatus(Dictionary<string, object?> p)
{
    var s = (string)p["status"]!;
    if (s is "waiting" or "downloaded" or "scanning" && string.CompareOrdinal((string)p["expires_at"]!, Db.Now()) < 0) return "expired";
    return s;
}

bool IsAbortedScan(Dictionary<string, object?> p)
{
    if (EffectiveStatus(p) != "scanning") return false;
    var hb = (p.TryGetValue("last_heartbeat", out var lhv) ? lhv as string : null)
          ?? (p.TryGetValue("started_at", out var sav) ? sav as string : null);
    if (string.IsNullOrWhiteSpace(hb)) return false;
    return DateTime.TryParse(hb, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var hbUtc)
        && (DateTime.UtcNow - hbUtc).TotalSeconds > 25;
}

void CheckAbortedScans()
{
    var active = db.Rows("""
        SELECT p.id,p.pin,p.owner_id,p.label,p.player_discord_id,p.player_name,p.status,p.expires_at,p.started_at,p.last_heartbeat,p.progress,p.stage,u.webhook_url
        FROM pins p JOIN users u ON u.id=p.owner_id
        WHERE p.status='scanning' AND p.aborted_notified=0 AND p.expires_at>$now
        """, new { now = Db.Now() });
    foreach (var p in active)
    {
        if (!IsAbortedScan(p)) continue;
        if (db.Exec("UPDATE pins SET aborted_notified=1 WHERE id=$id AND status='scanning' AND aborted_notified=0", new { id = p["id"] }) != 1) continue;
        if (p["webhook_url"] is string hook && ValidWebhook(hook))
        {
            var pct = p["progress"] is long pr ? pr : 0;
            var stage = string.IsNullOrWhiteSpace(p["stage"] as string) ? "Başlangıç" : (string)p["stage"]!;
            var fields = new List<object>
            {
                new { name = "PIN", value = (string)p["pin"]!, inline = true },
                new { name = "Son ilerleme", value = $"%{pct} ({stage})", inline = true },
            };
            var playerText = FormatPinPlayer(p["player_name"] as string ?? p["label"] as string, p["player_discord_id"] as string);
            if (!string.IsNullOrEmpty(playerText))
                fields.Add(new { name = "Oyuncu", value = playerText, inline = false });
            _ = Webhook(hook, Embed("Tarama yarıda kesildi: Oyuncu süreci kapattı", "Oyuncu tarama tamamlanmadan uygulamayı sonlandırmış olabilir.", 0xFF5D5D, fields, $"{panelUrl}/scan.html?id={p["id"]}"));
        }
    }
}

void Credit(long teamId, int delta, string reason, long? userId, string? pin)
{
    db.Exec("UPDATE users SET credits=credits+$d WHERE id=$t", new { d = delta, t = teamId });
    db.Exec("INSERT INTO credit_log(team_id,delta,reason,user_id,pin,created_at) VALUES($t,$d,$r,$u,$p,$now)",
        new { t = teamId, d = delta, r = reason, u = userId, p = pin, now = Db.Now() });
}

// PINs that expired before anyone downloaded them give their session back.
void RefundExpired(long? teamId)
{
    var rows = db.Rows("SELECT id,pin,owner_id FROM pins WHERE status='waiting' AND charged=1 AND refunded=0 AND expires_at <= $now" +
                       (teamId == null ? "" : " AND owner_id=$t"), new { now = Db.Now(), t = teamId });
    foreach (var r in rows)
        if (db.Exec("UPDATE pins SET refunded=1 WHERE id=$id AND refunded=0", new { id = r["id"] }) == 1)
            Credit((long)r["owner_id"]!, 1, "PIN kullanılmadan süresi doldu (iade)", null, (string)r["pin"]!);
}

async Task SignIn(HttpContext ctx, Dictionary<string, object?> u)
{
    var claims = new[]
    {
        new Claim(ClaimTypes.NameIdentifier, u["id"]!.ToString()!),
        new Claim(ClaimTypes.Name, (string)u["username"]!),
        new Claim(ClaimTypes.Role, (string)u["role"]!),
    };
    await ctx.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
}

bool UsernameTaken(string username) => db.Scalar("SELECT COUNT(*) FROM users WHERE username=$u", new { u = username }) is long c && c > 0;

IResult? RedeemCode(string? raw, long teamId, long userId)
{
    var normalized = (raw ?? "").Trim().ToUpperInvariant();
    if (!Regex.IsMatch(normalized, @"^(?:NVR)-(?:[A-Z2-9]{4}-){3}[A-Z2-9]{4}$")) return Err(400, "Kod geçersiz veya daha önce kullanılmış.");
    var code = db.Row("SELECT * FROM codes WHERE code=$c", new { c = normalized });
    if (code == null || Convert.ToInt64(code["revoked"]) != 0 || code["used_by"] != null) return Err(400, "Kod geçersiz veya daha önce kullanılmış.");
    var owner = db.Row("SELECT expires_at FROM users WHERE id=$id", new { id = teamId });
    var rawExp = owner?["expires_at"] as string;
    if (!string.IsNullOrEmpty(rawExp) && rawExp.StartsWith("9999-", StringComparison.Ordinal))
        return Err(400, "Bu hesabın zaten sınırsız aboneliği var.");
    var now = Db.Now();
    if (db.Exec("UPDATE codes SET used_by=$t, used_at=$now WHERE id=$id AND used_by IS NULL AND revoked=0", new { t = teamId, now, id = code["id"] }) != 1)
        return Err(400, "Kod daha önce kullanılmış.");
    var n = Convert.ToInt32(code["sessions"]);
    var nowUtc = DateTime.UtcNow;
    var current = DateTime.TryParse(rawExp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) && parsed > nowUtc ? parsed : nowUtc;
    var expiry = Db.Iso(current.AddDays(n * 30));
    var plan = n == 1 ? "1 Aylık" : n == 3 ? "3 Aylık" : $"{n} Aylık";
    db.Exec("UPDATE users SET expires_at=$e, subscription_plan=$p WHERE id=$id", new { e = expiry, p = plan, id = teamId });
    NotifyTeam(teamId);
    return null;
}

async Task Webhook(string url, object payload)
{
    try { using var _ = await http.PostAsJsonAsync(url, payload); } catch { /* Discord down or URL removed */ }
}

object Embed(string title, string description, int color, IEnumerable<object> fields, string? link) => new
{
    username = "Novera Scanner",
    embeds = new[] { new { title, description, color, url = link, fields, timestamp = DateTime.UtcNow.ToString("o") } }
};

const string ActivePin = "status IN ('waiting','downloaded','scanning') AND expires_at > $now";
const string RequiredScannerConsentVersion = "2026-12-02-v1";

static string? ShopierJsonText(JsonElement node, string name)
{
    if (node.ValueKind != JsonValueKind.Object) return null;
    foreach (var property in node.EnumerateObject())
    {
        if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
        return property.Value.ValueKind switch
        {
            JsonValueKind.String => property.Value.GetString(),
            JsonValueKind.Number => property.Value.GetRawText(),
            _ => null
        };
    }
    return null;
}

static JsonElement ShopierJsonValue(JsonElement node, string name)
{
    if (node.ValueKind != JsonValueKind.Object) return default;
    foreach (var property in node.EnumerateObject())
        if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
    return default;
}

app.MapPost("/api/shopier/webhook", (Func<HttpContext, Task<IResult>>)(async (HttpContext ctx) =>
{
    var webhookToken = Environment.GetEnvironmentVariable("SHOPIER_WEBHOOK_TOKEN")?.Trim();
    if (string.IsNullOrWhiteSpace(webhookToken)) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    const int maxBodyBytes = 512 * 1024;
    if (ctx.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    await using var bodyStream = new MemoryStream();
    var buffer = new byte[8192];
    while (true)
    {
        var count = await ctx.Request.Body.ReadAsync(buffer.AsMemory(), ctx.RequestAborted);
        if (count == 0) break;
        if (bodyStream.Length + count > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        await bodyStream.WriteAsync(buffer.AsMemory(0, count), ctx.RequestAborted);
    }
    var rawBody = bodyStream.ToArray();
    if (!ShopierActivation.VerifySignature(rawBody, webhookToken, ctx.Request.Headers["Shopier-Signature"].ToString()))
        return Results.Unauthorized();

    JsonDocument document;
    try { document = JsonDocument.Parse(rawBody); }
    catch (JsonException) { return Results.BadRequest(new { error = "invalid_payload" }); }
    using (document)
    {
        var payload = document.RootElement;
        var nested = ShopierJsonValue(payload, "data");
        if (nested.ValueKind == JsonValueKind.Object) payload = nested;
        var orderId = ShopierJsonText(payload, "id")?.Trim();
        if (string.IsNullOrWhiteSpace(orderId) || orderId.Length > 80 || !Regex.IsMatch(orderId, "^[A-Za-z0-9_-]+$"))
            return Results.BadRequest(new { error = "invalid_order" });

        var lineItems = ShopierJsonValue(payload, "lineItems");
        if (lineItems.ValueKind == JsonValueKind.Undefined) return Results.Ok(new { received = true, ignored = true });
        if (lineItems.ValueKind != JsonValueKind.Array) return Results.BadRequest(new { error = "invalid_order_items" });
        var mappedProducts = new List<(string Id, int Quantity)>();
        foreach (var item in lineItems.EnumerateArray())
        {
            var productId = ShopierJsonText(item, "productId");
            if (!ShopierActivation.TryGetProduct(productId, out _)) continue;
            var rawQuantity = ShopierJsonText(item, "quantity");
            var quantity = int.TryParse(rawQuantity, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedQuantity) ? parsedQuantity : 1;
            mappedProducts.Add((productId!, quantity));
        }
        var distinctProducts = mappedProducts.Select(item => item.Id).Distinct(StringComparer.Ordinal).ToArray();
        if (distinctProducts.Length != 1 || mappedProducts.Count != 1 || mappedProducts[0].Quantity != 1)
            return Results.Ok(new { received = true, ignored = true });

        var email = ShopierJsonText(ShopierJsonValue(payload, "billingInfo"), "email");
        if (string.IsNullOrWhiteSpace(email)) email = ShopierJsonText(ShopierJsonValue(payload, "shippingInfo"), "email");
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254)
            return Results.Ok(new { received = true, ignored = true });

        var paymentStatus = ShopierJsonText(payload, "paymentStatus")?.Trim().ToLowerInvariant() ?? "unknown";
        var refunds = ShopierJsonValue(payload, "refunds");
        if (refunds.ValueKind == JsonValueKind.Array && refunds.GetArrayLength() > 0)
            paymentStatus = "refunded";
        var now = Db.Now();
        var emailHash = ShopierActivation.EmailHash(webhookToken, email);
        db.Exec("""
            INSERT INTO shopier_orders(order_id,product_id,payment_status,email_hash,created_at,updated_at)
            VALUES($order,$product,$status,$email,$now,$now)
            ON CONFLICT(order_id) DO UPDATE SET
                product_id=excluded.product_id,
                payment_status=excluded.payment_status,
                email_hash=excluded.email_hash,
                updated_at=excluded.updated_at
            WHERE shopier_orders.activated_at IS NULL
              AND (shopier_orders.payment_status <> 'refunded' OR excluded.payment_status = 'refunded')
            """, new { order = orderId, product = distinctProducts[0], status = paymentStatus, email = emailHash, now });
        return Results.Ok(new { received = true });
    }
})).RequireRateLimiting("shopier-webhook").WithMetadata(new MaxRequestBodySizeMetadata(512 * 1024));

app.MapPost("/api/shopier/activate", (Func<ShopierActivationReq, HttpContext, ClaimsPrincipal, Task<IResult>>)(async (ShopierActivationReq req, HttpContext ctx, ClaimsPrincipal principal) =>
{
    if (!IsSameSiteOrigin(ctx)) return Err(403, "İstek doğrulanamadı. Sayfayı yenileyip tekrar dene.");
    var webhookToken = Environment.GetEnvironmentVariable("SHOPIER_WEBHOOK_TOKEN")?.Trim();
    if (string.IsNullOrWhiteSpace(webhookToken)) return Err(503, "Sipariş doğrulama şu anda yapılandırılmamış.");

    var orderId = (req.OrderId ?? "").Trim();
    var email = (req.Email ?? "").Trim();
    var productId = (req.ProductId ?? "").Trim();
    var discordId = (req.DiscordId ?? "").Trim();
    var invite = (req.ServerInvite ?? "").Trim();
    if (!Regex.IsMatch(orderId, "^[A-Za-z0-9_-]{1,80}$") || email.Length > 254 ||
        !Regex.IsMatch(discordId, "^[0-9]{15,22}$") || !ShopierActivation.TryGetProduct(productId, out _))
        return Err(400, "Sipariş bilgilerini kontrol edip tekrar dene.");
    try
    {
        var parsedEmail = new System.Net.Mail.MailAddress(email);
        if (!parsedEmail.Address.Equals(email, StringComparison.OrdinalIgnoreCase)) return Err(400, "Sipariş bilgilerini kontrol edip tekrar dene.");
    }
    catch (FormatException) { return Err(400, "Sipariş bilgilerini kontrol edip tekrar dene."); }

    var emailHash = ShopierActivation.EmailHash(webhookToken, email);
    var order = db.Row("SELECT product_id,payment_status,email_hash,activated_by FROM shopier_orders WHERE order_id=$id", new { id = orderId });
    if (order == null || !string.Equals(order["payment_status"] as string, "paid", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(order["product_id"] as string, productId, StringComparison.Ordinal) ||
        !ShopierActivation.FixedTimeHexEquals(order["email_hash"] as string, emailHash))
        return Err(400, "Sipariş doğrulanamadı. Sipariş kodu, ürün ve Shopier e-postasını kontrol et.");

    var (serverName, serverIcon, serverInvite, inviteError) = await ResolveDiscordInviteAsync(invite);
    if (inviteError != null || serverName == null || serverInvite == null) return Err(400, inviteError ?? "Discord sunucu daveti doğrulanamadı.");

    if (principal.Identity?.IsAuthenticated == true)
    {
        var userIdText = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(userIdText, out var userId)) return Err(401, "Önce Discord hesabınla giriş yap.");
        var account = db.Row("SELECT discord_id,role,parent_id FROM users WHERE id=$id", new { id = userId });
        if (account == null || (string?)account["role"] == "super" || account["parent_id"] != null ||
            !string.Equals(account["discord_id"] as string, discordId, StringComparison.Ordinal))
            return Err(403, "Giriş yaptığın Discord hesabı ile girilen kullanıcı ID eşleşmiyor. Ekip sahibi hesabıyla giriş yap.");
        if (order["activated_by"] is long activatedBy)
            return activatedBy == userId
                ? Results.Json(new { activated = true, already_activated = true })
                : Err(409, "Bu sipariş daha önce etkinleştirilmiş.");

        var activated = db.Transaction((connection, transaction) => ApplyShopierActivation(
            connection, transaction, userId, orderId, productId, emailHash, discordId, serverName, serverIcon, serverInvite, null));
        if (!activated) return Err(409, "Sipariş daha önce kullanılmış veya artık doğrulanamıyor.");
        return Results.Json(new { activated = true, plan = ShopierActivation.TryGetProduct(productId, out var selected) ? selected.SubscriptionName : "", server = serverName });
    }

    var activationToken = Keys.Token();
    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(activationToken)));
    var nowUtc = DateTime.UtcNow;
    var createdAt = Db.Iso(nowUtc);
    var expiresAt = Db.Iso(nowUtc.AddMinutes(15));
    var draftSaved = db.Transaction((connection, transaction) =>
    {
        db.Exec(connection, transaction, "DELETE FROM shopier_activation_drafts WHERE expires_at<=$now", new { now = createdAt });
        return db.Exec(connection, transaction, """
            INSERT INTO shopier_activation_drafts(token_hash,order_id,product_id,email_hash,discord_id,server_name,server_icon,server_invite,created_at,expires_at)
            SELECT $token,$order,$product,$email,$discord,$name,$icon,$invite,$created,$expires
            WHERE EXISTS (SELECT 1 FROM shopier_orders WHERE order_id=$order AND product_id=$product AND payment_status='paid' AND email_hash=$email AND activated_at IS NULL)
            """, new { token = tokenHash, order = orderId, product = productId, email = emailHash, discord = discordId, name = serverName, icon = serverIcon, invite = serverInvite, created = createdAt, expires = expiresAt }) == 1;
    });
    if (!draftSaved) return Err(409, "Bu sipariş daha önce kullanılmış veya artık doğrulanamıyor.");

    ctx.Response.Cookies.Append("novera_shopier_activation", activationToken, new CookieOptions
    {
        HttpOnly = true,
        Secure = !builder.Environment.IsDevelopment() || ctx.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        MaxAge = TimeSpan.FromMinutes(15),
        Path = "/api/auth/discord"
    });
    return Results.Json(new { authorization_required = true, redirect_url = "/api/auth/discord" });
})).RequireRateLimiting("shopier").WithMetadata(new MaxRequestBodySizeMetadata(16 * 1024));

// ---------- auth ----------
app.MapPost("/api/auth/login", () => Err(410, "discord_only"));
app.MapPost("/api/auth/register", () => Err(410, "discord_only"));
app.MapPost("/api/auth/password", () => Err(410, "discord_only"));

app.MapPost("/api/auth/logout", async (HttpContext ctx) => { await ctx.SignOutAsync(); return Results.Ok(); });

app.MapGet("/api/auth/discord", (HttpContext ctx) =>
{
    if (string.IsNullOrWhiteSpace(opts.DiscordClientId) || string.IsNullOrWhiteSpace(opts.DiscordClientSecret)) return Results.Redirect("/panel/login.html?discord=unconfigured");
    var origin = PublicOrigin(ctx);
    if (string.IsNullOrWhiteSpace(opts.DiscordRedirectUri) && string.IsNullOrWhiteSpace(origin)) return Results.StatusCode(503);
    var redirect = builder.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(opts.DiscordRedirectUri)
        ? opts.DiscordRedirectUri
        : $"{origin}/api/auth/discord/callback";
    var state = Keys.Token();
    ctx.Response.Cookies.Append("novera_discord_state", state, new CookieOptions { HttpOnly = true, Secure = !builder.Environment.IsDevelopment() || ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10), Path = "/api/auth/discord" });
    return Results.Redirect("https://discord.com/oauth2/authorize?client_id=" + Uri.EscapeDataString(opts.DiscordClientId) + "&response_type=code&redirect_uri=" + Uri.EscapeDataString(redirect) + "&scope=identify&state=" + Uri.EscapeDataString(state));
}).RequireRateLimiting("login");

app.MapGet("/api/auth/discord/callback", async (HttpContext ctx) =>
{
    var state = ctx.Request.Query["state"].ToString(); var saved = ctx.Request.Cookies["novera_discord_state"]; var code = ctx.Request.Query["code"].ToString();
    var analyticsEventKey = state;
    ctx.Response.Cookies.Delete("novera_discord_state", new CookieOptions { HttpOnly = true, Secure = !builder.Environment.IsDevelopment() || ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/api/auth/discord" });
    if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(saved) ||
        !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(saved), Encoding.UTF8.GetBytes(state))) return Results.Redirect("/panel/login.html?discord=cancelled");
    var origin = PublicOrigin(ctx);
    if (string.IsNullOrWhiteSpace(opts.DiscordClientId) || string.IsNullOrWhiteSpace(opts.DiscordClientSecret) || (string.IsNullOrWhiteSpace(opts.DiscordRedirectUri) && string.IsNullOrWhiteSpace(origin))) return Results.Redirect("/panel/login.html?discord=unconfigured");
    var redirect = builder.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(opts.DiscordRedirectUri)
        ? opts.DiscordRedirectUri
        : $"{origin}/api/auth/discord/callback";
    using var tokenRes = await http.PostAsync("https://discord.com/api/oauth2/token", new FormUrlEncodedContent(new Dictionary<string,string> { ["client_id"] = opts.DiscordClientId, ["client_secret"] = opts.DiscordClientSecret, ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect }));
    if (!tokenRes.IsSuccessStatusCode) return Results.Redirect("/panel/login.html?discord=failed");
    var token = JsonNode.Parse(await tokenRes.Content.ReadAsStringAsync())?["access_token"]?.ToString(); if (string.IsNullOrWhiteSpace(token)) return Results.Redirect("/panel/login.html?discord=failed");
    using var userReq = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/users/@me"); userReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
    using var userRes = await http.SendAsync(userReq); if (!userRes.IsSuccessStatusCode) return Results.Redirect("/panel/login.html?discord=failed");
    var du = JsonNode.Parse(await userRes.Content.ReadAsStringAsync()); var discordId = du?["id"]?.ToString(); var discordName = du?["username"]?.ToString() ?? "Discord user"; var discordAvatar = du?["avatar"]?.ToString();
    if (string.IsNullOrWhiteSpace(discordId)) return Results.Redirect("/panel/login.html?discord=failed");
    var isDiscordSuper = opts.DiscordSuperAdminIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(discordId, StringComparer.Ordinal);
    var activationToken = ctx.Request.Cookies["novera_shopier_activation"]?.Trim();
    ctx.Response.Cookies.Delete("novera_shopier_activation", new CookieOptions { HttpOnly = true, Secure = !builder.Environment.IsDevelopment() || ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/api/auth/discord" });
    string? activationTokenHash = null;
    Dictionary<string, object?>? activationDraft = null;
    if (!string.IsNullOrWhiteSpace(activationToken))
    {
        activationTokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(activationToken)));
        activationDraft = db.Row("""
            SELECT d.*,o.payment_status,o.email_hash AS order_email_hash,o.product_id AS order_product_id,o.activated_at
            FROM shopier_activation_drafts d JOIN shopier_orders o ON o.order_id=d.order_id
            WHERE d.token_hash=$token AND d.expires_at>$now
            """, new { token = activationTokenHash, now = Db.Now() });
        if (activationDraft == null || !string.Equals(activationDraft["payment_status"] as string, "paid", StringComparison.OrdinalIgnoreCase) ||
            activationDraft["activated_at"] != null ||
            !ShopierActivation.FixedTimeHexEquals(activationDraft["email_hash"] as string, activationDraft["order_email_hash"] as string) ||
            !string.Equals(activationDraft["product_id"] as string, activationDraft["order_product_id"] as string, StringComparison.Ordinal))
            return Results.Redirect("/?activation=expired");
        if (!string.Equals(activationDraft["discord_id"] as string, discordId, StringComparison.Ordinal))
            return Results.Redirect("/?activation=discord-mismatch");
        if (isDiscordSuper) return Results.Redirect("/?activation=failed");
    }
    var row = db.Row("SELECT * FROM users WHERE discord_id=$d", new { d = discordId });
    if (row == null && !isDiscordSuper && activationDraft == null) return Results.Redirect("/panel/login.html?discord=unauthorized");
    var created = false;
    var activatedShopierOrder = false;
    if (row == null && activationDraft != null)
    {
        var username = "discord_" + discordId;
        long createdUserId = 0;
        var committed = db.Transaction((connection, transaction) =>
        {
            createdUserId = db.Insert(connection, transaction,
                "INSERT INTO users(username,pass_hash,role,team_role,server_name,discord_id,discord_username,discord_avatar,created_at) VALUES($u,$h,'admin','owner','Novera',$d,$dn,$da,$t)",
                new { u = username, h = Passwords.Hash(Keys.Password()), d = discordId, dn = discordName, da = discordAvatar, t = Db.Now() });
            return ApplyShopierActivation(connection, transaction, createdUserId,
                (string)activationDraft["order_id"]!, (string)activationDraft["product_id"]!, (string)activationDraft["email_hash"]!,
                discordId, (string)activationDraft["server_name"]!, activationDraft["server_icon"] as string,
                (string)activationDraft["server_invite"]!, activationTokenHash);
        });
        if (!committed) return Results.Redirect("/?activation=failed");
        row = db.Row("SELECT * FROM users WHERE id=$id", new { id = createdUserId });
        created = true;
        activatedShopierOrder = true;
    }
    else if (row == null)
    {
        var bootstrap = db.Row("SELECT * FROM users WHERE username=$u AND role='super' AND discord_id IS NULL", new { u = opts.SuperAdminUser });
        if (bootstrap != null)
        {
            db.Exec("UPDATE users SET discord_id=$d,discord_username=$n,discord_avatar=$a WHERE id=$id", new { d = discordId, n = discordName, a = discordAvatar, id = bootstrap["id"] });
            row = db.Row("SELECT * FROM users WHERE id=$id", new { id = bootstrap["id"] });
        }
        else
        {
            var username = "discord_" + discordId;
            var id = db.Insert("INSERT INTO users(username,pass_hash,role,team_role,server_name,discord_id,discord_username,discord_avatar,created_at) VALUES($u,$h,'super','owner','Novera',$d,$dn,$da,$t)",
                new { u = username, h = Passwords.Hash(Keys.Password()), d = discordId, dn = discordName, da = discordAvatar, t = Db.Now() });
            row = db.Row("SELECT * FROM users WHERE id=$id", new { id });
            created = true;
        }
    }
    else if (isDiscordSuper)
    {
        db.Exec("UPDATE users SET role='super',parent_id=NULL,team_role='owner',discord_username=$n,discord_avatar=$a WHERE discord_id=$d", new { n = discordName, a = discordAvatar, d = discordId });
        row = db.Row("SELECT * FROM users WHERE discord_id=$d", new { d = discordId });
    }
    else db.Exec("UPDATE users SET discord_username=$n,discord_avatar=$a WHERE discord_id=$d", new { n = discordName, a = discordAvatar, d = discordId });

    if (Convert.ToInt64(row!["disabled"]) != 0 || row["parent_id"] is long ownerId && db.Scalar("SELECT disabled FROM users WHERE id=$id", new { id = ownerId }) is long ownerDisabled && ownerDisabled != 0)
        return Results.Redirect("/panel/login.html?discord=disabled");
    if (activationDraft != null && !activatedShopierOrder)
    {
        activatedShopierOrder = db.Transaction((connection, transaction) => ApplyShopierActivation(
            connection, transaction, Convert.ToInt64(row["id"], CultureInfo.InvariantCulture),
            (string)activationDraft["order_id"]!, (string)activationDraft["product_id"]!, (string)activationDraft["email_hash"]!,
            discordId, (string)activationDraft["server_name"]!, activationDraft["server_icon"] as string,
            (string)activationDraft["server_invite"]!, activationTokenHash));
        if (!activatedShopierOrder) return Results.Redirect("/?activation=failed");
    }
    await SignIn(ctx, row);
    var clientId = analytics.GetOrCreateClientId(ctx);
    var rowId = row["id"]!.ToString()!;
    await analytics.TrackAsync(created ? "sign_up" : "login", clientId, created ? "user:" + rowId : "oauth:" + analyticsEventKey);
    return Results.Redirect(activatedShopierOrder ? "/?activation=success" : "/panel/");
}).RequireRateLimiting("login");

app.MapGet("/api/auth/me", (HttpContext ctx, ClaimsPrincipal user) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.Json(Me(Ctx(user)));
}).RequireAuthorization();

app.MapGet("/api/events", async (HttpContext ctx, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    ctx.Response.ContentType = "text/event-stream";

    var subs = teamStreams.GetOrAdd(c.TeamId, _ => new ConcurrentDictionary<Guid, Channel<string>>());
    var connId = Guid.NewGuid();
    var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest });
    subs[connId] = ch;
    try
    {
        await ctx.Response.WriteAsync(": connected\n\n", ctx.RequestAborted);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        while (!ctx.RequestAborted.IsCancellationRequested)
        {
            using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            pingCts.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var msg = await ch.Reader.ReadAsync(pingCts.Token);
                await ctx.Response.WriteAsync($"data: {msg}\n\n", ctx.RequestAborted);
            }
            catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
            {
                await ctx.Response.WriteAsync(": ping\n\n", ctx.RequestAborted);
            }
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        }
    }
    catch (OperationCanceledException) { }
    finally
    {
        subs.TryRemove(connId, out _);
    }
}).RequireAuthorization();

app.MapGet("/api/account/settings", (HttpContext ctx, ClaimsPrincipal user) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var c = Ctx(user);
    if (!c.CanManage) return Results.Json(new { webhook_url = (string?)null, can_edit = false });
    var row = db.Row("SELECT webhook_url FROM users WHERE id=$id", new { id = c.TeamId });
    return Results.Json(new { webhook_url = row?["webhook_url"], can_edit = true });
}).RequireAuthorization();

app.MapPost("/api/account/settings", (AccountSettingsReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Bu ayarı yalnızca ekip sahibi değiştirebilir.");
    var hook = string.IsNullOrWhiteSpace(req.WebhookUrl) ? null : req.WebhookUrl.Trim();
    if (hook != null && !ValidWebhook(hook)) return Err(400, "Geçerli bir Discord webhook adresi gir.");
    db.Exec("UPDATE users SET webhook_url=$h WHERE id=$id", new { h = hook, id = c.TeamId });
    NotifyTeam(c.TeamId);
    return Results.Ok();
}).RequireAuthorization();

app.MapGet("/api/leaderboard", (string? scope, string? range, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    var isTeam = string.Equals(scope, "team", StringComparison.OrdinalIgnoreCase);
    var isMonth = string.Equals(range, "month", StringComparison.OrdinalIgnoreCase);

    var nowUtc = DateTime.UtcNow;
    DateTime startUtc;
    if (isMonth)
    {
        startUtc = nowUtc.Date.AddDays(-29);
    }
    else
    {
        var diff = ((int)nowUtc.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        startUtc = nowUtc.Date.AddDays(-diff);
    }
    var sinceIso = Db.Iso(startUtc);

    var sql = isTeam
        ? """
          SELECT u.id,
                 COALESCE(NULLIF(u.discord_username,''), u.username) AS display_name,
                 u.discord_id,
                 u.discord_avatar,
                 COALESCE(owner.server_name, u.server_name, 'Novera') AS team_name,
                 COUNT(s.id) AS scan_count,
                 COALESCE(SUM(CASE WHEN (s.decision='cheat' OR ((s.decision IS NULL OR s.decision<>'clean') AND s.verdict='detected')) THEN 1 ELSE 0 END), 0) AS detected_count,
                 MAX(s.received_at) AS last_scan_at
          FROM users u
          LEFT JOIN users owner ON owner.id=COALESCE(u.parent_id, u.id)
          LEFT JOIN pins p ON p.created_by=u.id
          LEFT JOIN scans s ON s.pin_id=p.id AND s.received_at >= $since
          WHERE (u.id=$team OR u.parent_id=$team) AND u.disabled=0
          GROUP BY u.id
          HAVING scan_count > 0 OR u.id = $me
          ORDER BY detected_count DESC, scan_count DESC, COALESCE(last_scan_at, '9999') ASC, u.id ASC
          """
        : """
          SELECT u.id,
                 COALESCE(NULLIF(u.discord_username,''), u.username) AS display_name,
                 u.discord_id,
                 u.discord_avatar,
                 COALESCE(owner.server_name, u.server_name, 'Novera') AS team_name,
                 COUNT(s.id) AS scan_count,
                 COALESCE(SUM(CASE WHEN (s.decision='cheat' OR ((s.decision IS NULL OR s.decision<>'clean') AND s.verdict='detected')) THEN 1 ELSE 0 END), 0) AS detected_count,
                 MAX(s.received_at) AS last_scan_at
          FROM users u
          LEFT JOIN users owner ON owner.id=COALESCE(u.parent_id, u.id)
          JOIN pins p ON p.created_by=u.id
          JOIN scans s ON s.pin_id=p.id AND s.received_at >= $since
          WHERE u.disabled=0 AND COALESCE(owner.disabled, 0)=0
          GROUP BY u.id
          HAVING scan_count > 0
          ORDER BY detected_count DESC, scan_count DESC, COALESCE(last_scan_at, '9999') ASC, u.id ASC
          """;

    var rawRows = db.Rows(sql, new { since = sinceIso, team = c.TeamId, me = c.Id });
    var list = new List<object>(rawRows.Count);
    int? myRank = null;
    long myDetected = 0;
    long myScans = 0;

    for (int i = 0; i < rawRows.Count; i++)
    {
        var r = rawRows[i];
        var uid = Convert.ToInt64(r["id"]);
        var scansCount = Convert.ToInt64(r["scan_count"]);
        var detCount = Convert.ToInt64(r["detected_count"]);
        var rate = scansCount > 0 ? (int)Math.Round(detCount * 100.0 / scansCount) : 0;
        var rank = i + 1;
        var isMe = uid == c.Id;
        if (isMe)
        {
            myRank = rank;
            myDetected = detCount;
            myScans = scansCount;
        }
        list.Add(new
        {
            rank,
            id = uid,
            display_name = (string?)r["display_name"] ?? "Kullanıcı",
            avatar_url = DiscordAvatarUrl(r["discord_id"], r["discord_avatar"]),
            team_name = (string?)r["team_name"] ?? "Novera",
            detected = detCount,
            scans = scansCount,
            rate,
            is_me = isMe
        });
    }

    return Results.Json(new
    {
        scope = isTeam ? "team" : "global",
        range = isMonth ? "month" : "week",
        period_start = Db.Iso(startUtc),
        period_end = Db.Iso(nowUtc),
        my_rank = myRank,
        my_detected = myDetected,
        my_scans = myScans,
        total_competitors = list.Count,
        rows = list
    });
}).RequireAuthorization();

app.MapGet("/api/discord-user", async (string? id) =>
{
    var (info, err) = await ResolveDiscordUserAsync(id);
    return err != null || info == null
        ? Err(400, err ?? "Discord kullanıcısı bulunamadı.")
        : Results.Json(new
        {
            id = info.Id,
            username = info.Username,
            global_name = info.GlobalName,
            display_name = info.DisplayName,
            avatar_url = info.AvatarUrl
        });
}).RequireAuthorization();

app.MapGet("/api/lookup", async (string? q, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    var raw = (q ?? "").Trim();
    if (raw.Length < 2 || raw.Length > 200) return Err(400, "Geçerli bir SteamID64, Steam profil bağlantısı veya Discord kimliği gir.");

    var steamUrlMatch = Regex.Match(raw, @"steamcommunity\.com/profiles/(7656119\d{10})", RegexOptions.IgnoreCase);
    var kind = "query";
    var target = raw;
    if (steamUrlMatch.Success)
    {
        kind = "steam";
        target = steamUrlMatch.Groups[1].Value;
    }
    else if (Regex.IsMatch(raw, @"^7656119\d{10}$"))
    {
        kind = "steam";
        target = raw;
    }
    else if (Regex.IsMatch(raw, @"^\d{15,22}$"))
    {
        kind = "discord";
        target = raw;
    }

    var nowUtc = DateTime.UtcNow;
    var since30 = Db.Iso(nowUtc.AddDays(-30));
    var since365 = Db.Iso(nowUtc.AddDays(-365));

    string? knownName = null;
    string? knownAvatar = null;
    if (kind == "discord")
    {
        knownName = db.Scalar("SELECT NULLIF(discord_username,'') FROM users WHERE discord_id=$d LIMIT 1", new { d = target }) as string;
        var (resolvedUser, _) = await ResolveDiscordUserAsync(target);
        if (resolvedUser != null)
        {
            knownName = resolvedUser.DisplayName;
            knownAvatar = resolvedUser.AvatarUrl;
        }
    }

    var allRecent = db.Rows("""
        SELECT p.id,p.pin,p.owner_id,p.label,p.player_discord_id,p.player_name,p.player_avatar,s.verdict,s.high,s.medium,s.low,s.machine,s.win_user,s.hwid,s.decision,s.received_at,s.report,
               COALESCE(u.lookup_sharing_enabled,0) AS lookup_shared
        FROM pins p JOIN scans s ON s.pin_id=p.id
        JOIN users u ON u.id=p.owner_id
        WHERE s.received_at >= $since365
        ORDER BY s.received_at DESC
        """, new { since365 });

    bool MatchesTarget(Dictionary<string, object?> row)
    {
        var label = (row["label"] as string) ?? "";
        var pDid = (row["player_discord_id"] as string) ?? "";
        var pName = (row["player_name"] as string) ?? "";
        var machine = (row["machine"] as string) ?? "";
        var winUser = (row["win_user"] as string) ?? "";
        if (pDid.Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
        if (pName.Contains(target, StringComparison.OrdinalIgnoreCase)) return true;
        if (label.Contains(target, StringComparison.OrdinalIgnoreCase)) return true;
        if (kind == "query" && (machine.Equals(target, StringComparison.OrdinalIgnoreCase) || winUser.Equals(target, StringComparison.OrdinalIgnoreCase))) return true;
        if (target.Length >= 15 && row["report"] is string rep && rep.Contains(target, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    var ownScans = new List<object>();
    var matchedHwids = new HashSet<string>(StringComparer.Ordinal);
    var ownHasDetected = false;
    var ownHasSuspicious = false;

    foreach (var r in allRecent)
    {
        if (!MatchesTarget(r)) continue;
        var ownerId = Convert.ToInt64(r["owner_id"]);
        if (ownerId != c.TeamId && Convert.ToInt64(r["lookup_shared"] ?? 0) != 1) continue;
        if (r["hwid"] is string hw && !string.IsNullOrWhiteSpace(hw)) matchedHwids.Add(hw);
        if (ownerId != c.TeamId) continue;
        var receivedAt = (r["received_at"] as string) ?? "";
        if (string.CompareOrdinal(receivedAt, since30) < 0) continue;

        var verdict = (r["verdict"] as string) ?? "clean";
        var decision = r["decision"] as string;
        if (decision == "cheat" || (decision != "clean" && verdict == "detected")) ownHasDetected = true;
        else if (verdict == "suspicious") ownHasSuspicious = true;

        ownScans.Add(new
        {
            id = r["id"],
            pin = r["pin"],
            label = r["label"],
            player_discord_id = r["player_discord_id"],
            player_name = r["player_name"],
            player_avatar_url = DiscordAvatarUrl(r["player_discord_id"], r["player_avatar"]),
            verdict,
            decision,
            high = r["high"],
            medium = r["medium"],
            low = r["low"],
            machine = r["machine"],
            win_user = r["win_user"],
            received_at = receivedAt
        });
    }

    int sharedTotal = 0, sharedDetected = 0, sharedSuspicious = 0, sharedClean = 0;
    string? sharedLastSeen = null;
    foreach (var r in allRecent)
    {
        var ownerId = Convert.ToInt64(r["owner_id"]);
        if (ownerId == c.TeamId) continue;
        if (Convert.ToInt64(r["lookup_shared"] ?? 0) != 1) continue;
        var hwidMatch = r["hwid"] is string hw && !string.IsNullOrWhiteSpace(hw) && matchedHwids.Contains(hw);
        if (!MatchesTarget(r) && !hwidMatch) continue;

        sharedTotal++;
        sharedLastSeen ??= r["received_at"] as string;
        var verdict = (r["verdict"] as string) ?? "clean";
        var decision = r["decision"] as string;
        if (decision == "cheat" || (decision != "clean" && verdict == "detected")) sharedDetected++;
        else if (verdict == "suspicious") sharedSuspicious++;
        else sharedClean++;
    }

    var linkedDiscord = new HashSet<string>(StringComparer.Ordinal);
    var linkedSteam = new HashSet<string>(StringComparer.Ordinal);
    if (matchedHwids.Count > 0)
    {
        foreach (var r in allRecent)
        {
            var ownerId = Convert.ToInt64(r["owner_id"]);
            if (ownerId != c.TeamId && Convert.ToInt64(r["lookup_shared"] ?? 0) != 1) continue;
            var directMatch = MatchesTarget(r);
            var hasMatchingHwid = r["hwid"] is string hw && !string.IsNullOrWhiteSpace(hw) && matchedHwids.Contains(hw);
            if (!directMatch && !hasMatchingHwid) continue;
            var label = (r["label"] as string) ?? "";
            var pDid = (r["player_discord_id"] as string) ?? "";
            if (Regex.IsMatch(pDid, @"^\d{15,22}$") && !string.Equals(pDid, target, StringComparison.Ordinal))
                linkedDiscord.Add(pDid);
            var report = (r["report"] as string) ?? "";
            foreach (Match m in Regex.Matches(report, @"7656119\d{10}"))
                if (!string.Equals(m.Value, target, StringComparison.Ordinal)) linkedSteam.Add(m.Value);
            foreach (Match m in Regex.Matches(label, @"\b\d{15,22}\b"))
            {
                if (string.Equals(m.Value, target, StringComparison.Ordinal)) continue;
                if (m.Value.StartsWith("7656119", StringComparison.Ordinal) && m.Value.Length == 17) linkedSteam.Add(m.Value);
                else linkedDiscord.Add(m.Value);
            }
        }
    }

    var threat = (ownScans.Count == 0 && sharedTotal == 0) ? "none"
        : (ownHasDetected || sharedDetected > 0) ? "high"
        : (ownHasSuspicious || sharedSuspicious > 0) ? "suspicious"
        : "clean";

    return Results.Json(new
    {
        query = raw,
        kind,
        target,
        display_name = knownName,
        avatar_url = knownAvatar,
        threat,
        own_scans = ownScans,
        shared = new { total = sharedTotal, detected = sharedDetected, suspicious = sharedSuspicious, clean = sharedClean, last_seen = sharedLastSeen },
        linked_discord = linkedDiscord.Take(20).ToArray(),
        linked_steam = linkedSteam.Take(20).ToArray()
    });
}).RequireAuthorization().RequireRateLimiting("lookup");

app.MapGet("/api/notifications", (HttpContext ctx, ClaimsPrincipal user) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var c = Ctx(user);
    var items = db.Rows("SELECT id,tag,title,body,created_at FROM notifications ORDER BY id DESC LIMIT 50");
    return Results.Json(new { items, can_post = c.IsSuper });
}).RequireAuthorization();

// ---------- pins ----------
app.MapGet("/api/pins", (ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    RefundExpired(c.IsSuper ? null : c.TeamId);
    CheckAbortedScans();
    var sql = """
        SELECT p.id,p.pin,p.label,p.player_discord_id,p.player_name,p.player_avatar,p.status,p.created_at,p.expires_at,p.started_at,p.last_heartbeat,p.progress,p.stage,p.refunded,p.consent_accepted_at,p.consent_version,
               u.server_name AS team, COALESCE(NULLIF(cb.discord_username,''),cb.username) AS created_by_name,
               cb.discord_id AS created_by_discord_id, cb.discord_avatar AS created_by_avatar,
               s.verdict,s.high,s.medium,s.low,s.info,s.machine,s.win_user,s.decision,
               (SELECT COUNT(*) FROM scans s2 JOIN pins p2 ON p2.id=s2.pin_id
                 WHERE s.hwid IS NOT NULL AND s2.hwid=s.hwid AND p2.owner_id=p.owner_id AND s2.id<>s.id) AS hwid_seen
        FROM pins p JOIN users u ON u.id=p.owner_id LEFT JOIN users cb ON cb.id=p.created_by LEFT JOIN scans s ON s.pin_id=p.id
        """ + (c.IsSuper ? "" : " WHERE p.owner_id=$team") + " ORDER BY p.id DESC LIMIT 500";
    var rows = db.Rows(sql, new { team = c.TeamId });
    foreach (var r in rows)
    {
        r["status"] = IsAbortedScan(r) ? "aborted" : EffectiveStatus(r);
        r["created_by_avatar_url"] = DiscordAvatarUrl(r["created_by_discord_id"], r["created_by_avatar"]);
        r["player_avatar_url"] = DiscordAvatarUrl(r["player_discord_id"], r["player_avatar"]);
        r.Remove("created_by_discord_id");
        r.Remove("created_by_avatar");
        r.Remove("player_avatar");
    }
    return Results.Json(rows);
}).RequireAuthorization();

app.MapPost("/api/pins", async (PinReq req, ClaimsPrincipal user, HttpContext ctx) =>
{
    var c = Ctx(user);
    if (!c.CanOperate) return Err(403, "Bu işlem için yetkin yok.");
    RefundExpired(c.TeamId);

    var rawDiscord = !string.IsNullOrWhiteSpace(req.DiscordId) ? req.DiscordId : req.Label;
    var (playerUser, playerErr) = await ResolveDiscordUserAsync(rawDiscord);
    if (playerErr != null || playerUser == null)
        return Err(400, playerErr ?? "Geçerli bir oyuncu Discord ID gir.");

    var label = Clean(playerUser.DisplayName, 80) ?? playerUser.Id;
    var playerName = Clean(playerUser.DisplayName, 80) ?? playerUser.Username;
    var playerAvatar = playerUser.AvatarUrl;
    var gaClientId = analytics.GetOrCreateClientId(ctx);

    string pin;
    int tries = 0;
    do
    {
        pin = Keys.Pin();
        if (++tries > 50) return Err(500, "PIN üretilemedi, tekrar dene.");
    } while (db.Scalar($"SELECT COUNT(*) FROM pins WHERE pin=$pin AND {ActivePin}", new { pin, now = Db.Now() }) is long n && n > 0);

    if (!c.Unlimited && db.Exec("UPDATE users SET credits=credits-1 WHERE id=$t AND credits>0", new { t = c.TeamId }) != 1)
        return Err(402, "Oturum hakkın kalmadı. Oturumlar sayfasından kod kullan veya paket satın al.");

    var id = db.Insert("INSERT INTO pins(pin,owner_id,created_by,label,player_discord_id,player_name,player_avatar,ga_client_id,status,charged,created_at,expires_at) VALUES($pin,$team,$uid,$label,$pdid,$pname,$pavatar,$ga,'waiting',$ch,$t,$e)",
        new { pin, team = c.TeamId, uid = c.Id, label, pdid = playerUser.Id, pname = playerName, pavatar = playerAvatar, ga = gaClientId, ch = c.Unlimited ? 0 : 1, t = Db.Now(), e = Db.Iso(DateTime.UtcNow.AddMinutes(opts.PinTtlMinutes)) });
    await analytics.TrackAsync("pin_generate", gaClientId, $"pin:{id}");
    if (!c.Unlimited)
        db.Exec("INSERT INTO credit_log(team_id,delta,reason,user_id,pin,created_at) VALUES($t,-1,'PIN oluşturuldu',$u,$p,$now)",
            new { t = c.TeamId, u = c.Id, p = pin, now = Db.Now() });
    Audit(c, "pin.created", id.ToString(CultureInfo.InvariantCulture), "PIN oluşturuldu");
    return Results.Json(new
    {
        id,
        pin,
        expires_at = db.Scalar("SELECT expires_at FROM pins WHERE id=$id", new { id }),
        player_discord_id = playerUser.Id,
        player_name = playerName,
        player_avatar_url = playerAvatar
    });
}).RequireAuthorization().RequireRateLimiting("pin-create").WithMetadata(new MaxRequestBodySizeMetadata(4 * 1024));

app.MapDelete("/api/pins/{id:long}", async (long id, ClaimsPrincipal user, HttpContext ctx) =>
{
    var c = Ctx(user);
    if (!c.CanOperate) return Err(403, "Bu işlem için yetkin yok.");
    var p = db.Row("SELECT * FROM pins WHERE id=$id", new { id });
    if (p == null || (!c.IsSuper && (long)p["owner_id"]! != c.TeamId)) return Err(404, "Kayıt bulunamadı.");
    bool refund = Convert.ToInt64(p["charged"]) == 1 && Convert.ToInt64(p["refunded"]) == 0 && (string)p["status"]! == "waiting";
    db.Exec("DELETE FROM pins WHERE id=$id", new { id });
    await db.FlushPendingReportDeletesAsync(ctx.RequestAborted);
    if (refund) Credit((long)p["owner_id"]!, 1, "Kullanılmamış PIN silindi (iade)", c.Id, (string)p["pin"]!);
    Audit(c, "pin.deleted", id.ToString(CultureInfo.InvariantCulture), refund ? "refunded" : null);
    return Results.Json(new { refunded = refund });
}).RequireAuthorization();

app.MapGet("/api/scans/{pinId:long}", (long pinId, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    CheckAbortedScans();
    var p = db.Row("""
        SELECT p.id,p.pin,p.label,p.player_discord_id,p.player_name,p.player_avatar,p.status,p.created_at,p.expires_at,p.downloaded_at,p.started_at,p.last_heartbeat,p.completed_at,p.progress,p.stage,p.consent_accepted_at,p.consent_version,
               p.owner_id,p.download_ip,p.client_ip,u.username AS owner,u.server_name,COALESCE(NULLIF(cb.discord_username,''),cb.username) AS created_by_name
        FROM pins p JOIN users u ON u.id=p.owner_id LEFT JOIN users cb ON cb.id=p.created_by WHERE p.id=$id
        """, new { id = pinId });
    if (p == null || (!c.IsSuper && (long)p["owner_id"]! != c.TeamId)) return Err(404, "Kayıt bulunamadı.");
    p["status"] = IsAbortedScan(p) ? "aborted" : EffectiveStatus(p);
    p["player_avatar_url"] = DiscordAvatarUrl(p["player_discord_id"], p["player_avatar"]);
    p.Remove("player_avatar");
    var s = db.Row("SELECT verdict,high,medium,low,info,received_at,hwid,machine,win_user,decision,decision_note,decided_by,decided_at,report FROM scans WHERE pin_id=$id", new { id = pinId });
    var report = s?["report"] as string;
    s?.Remove("report");

    List<Dictionary<string, object?>> history = [];
    if (s?["hwid"] is string hwid && !string.IsNullOrWhiteSpace(hwid))
        history = db.Rows("""
            SELECT p.id,p.pin,p.label,p.player_discord_id,p.player_name,s.received_at,s.verdict,s.decision,u.server_name AS team
            FROM scans s JOIN pins p ON p.id=s.pin_id JOIN users u ON u.id=p.owner_id
            WHERE s.hwid=$h AND s.pin_id<>$id
            """ + (c.IsSuper ? "" : " AND p.owner_id=$team") + " ORDER BY s.id DESC LIMIT 50",
            new { h = hwid, id = pinId, team = c.TeamId });
    var legacyMachine = s != null && s.TryGetValue("machine", out var machineValue) ? machineValue as string : null;
    var legacyWinUser = s != null && s.TryGetValue("win_user", out var winUserValue) ? winUserValue as string : null;
    if (history.Count == 0 && !string.IsNullOrWhiteSpace(legacyMachine) && !string.IsNullOrWhiteSpace(legacyWinUser))
        history = db.Rows("""
            SELECT p.id,p.pin,p.label,p.player_discord_id,p.player_name,s.received_at,s.verdict,s.decision,u.server_name AS team
            FROM scans s JOIN pins p ON p.id=s.pin_id JOIN users u ON u.id=p.owner_id
            WHERE s.machine=$machine AND s.win_user=$winUser AND s.pin_id<>$id
            """ + (c.IsSuper ? "" : " AND p.owner_id=$team") + " ORDER BY s.id DESC LIMIT 50",
            new { machine = legacyMachine, winUser = legacyWinUser, id = pinId, team = c.TeamId });

    var json = $"{{\"pin\":{JsonSerializer.Serialize(p)},\"scan\":{JsonSerializer.Serialize(s)},\"history\":{JsonSerializer.Serialize(history)},\"can_decide\":{(c.CanOperate ? "true" : "false")},\"report\":{report ?? "null"}}}";
    return Results.Text(json, "application/json");
}).RequireAuthorization();

app.MapPost("/api/scans/{pinId:long}/decision", (long pinId, DecisionReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanOperate) return Err(403, "Bu işlem için yetkin yok.");
    var p = db.Row("SELECT owner_id FROM pins WHERE id=$id", new { id = pinId });
    if (p == null || (!c.IsSuper && (long)p["owner_id"]! != c.TeamId)) return Err(404, "Kayıt bulunamadı.");
    var decision = string.IsNullOrWhiteSpace(req.Decision) ? null : req.Decision.Trim();
    if (decision != null && !decisions.Contains(decision)) return Err(400, "Geçersiz karar.");
    var note = (req.Note ?? "").Trim();
    if (note.Length > 1000) note = note[..1000];
    var n = db.Exec("UPDATE scans SET decision=$d, decision_note=$n, decided_by=$by, decided_at=$t WHERE pin_id=$id",
        new { d = decision, n = note, by = c.Username, t = Db.Now(), id = pinId });
    return n > 0 ? Results.Ok() : Err(404, "Bu PIN için rapor yok.");
}).RequireAuthorization();

// ---------- team: members, branding, sessions ----------
app.MapGet("/api/team", (ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Ekip üyelerini yalnızca hesap sahibi yönetebilir.");
    var members = db.Rows("""
        SELECT u.id,u.username,u.discord_id,u.discord_username,u.discord_avatar,u.team_role AS role,u.disabled,u.created_at,
               (SELECT COUNT(*) FROM pins p WHERE p.created_by=u.id) AS pin_count
        FROM users u WHERE u.id=$team OR u.parent_id=$team ORDER BY u.parent_id IS NOT NULL, u.id
        """, new { team = c.TeamId });
    foreach (var m in members)
    {
        if ((long)m["id"]! == c.TeamId) m["role"] = "owner";
        m["avatar_url"] = DiscordAvatarUrl(m["discord_id"], m["discord_avatar"]);
        m.Remove("discord_avatar");
    }
    var lookupSharing = db.Scalar("SELECT COALESCE(lookup_sharing_enabled,0) FROM users WHERE id=$team", new { team = c.TeamId });
    return Results.Json(new { can_manage = c.CanManage, max = TeamMaxMembers(c.TeamId), lookup_sharing_enabled = Convert.ToInt64(lookupSharing ?? 0) == 1, members });
}).RequireAuthorization();

app.MapPost("/api/team/lookup-sharing", (LookupSharingReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Lookup paylaşımını yalnızca hesap sahibi değiştirebilir.");
    var enabled = req.Enabled;
    db.Exec("UPDATE users SET lookup_sharing_enabled=$enabled WHERE id=$team", new { enabled = enabled ? 1 : 0, team = c.TeamId });
    Audit(c, "team.lookup_sharing.updated", c.TeamId.ToString(CultureInfo.InvariantCulture), enabled ? "enabled" : "disabled");
    return Results.Json(new { lookup_sharing_enabled = enabled });
}).RequireAuthorization();

app.MapGet("/api/team/audit", (ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "İşlem kayıtlarını yalnızca hesap sahibi görüntüleyebilir.");
    return Results.Json(db.Rows("SELECT id,user_id,action,target,details,created_at FROM audit_log WHERE team_id=$team ORDER BY id DESC LIMIT 500", new { team = c.TeamId }));
}).RequireAuthorization();

app.MapPost("/api/team/members", async (MemberReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Ekibi yalnızca hesap sahibi yönetebilir.");
    var discordId = req.DiscordId?.Trim() ?? "";
    if (!Regex.IsMatch(discordId, "^[0-9]{15,22}$")) return Err(400, "Geçerli bir Discord ID gir (15-22 rakam).");
    if (!teamRoles.Contains(req.Role)) return Err(400, "Geçersiz rol.");
    if (db.Row("SELECT id FROM users WHERE discord_id=$d", new { d = discordId }) != null) return Err(400, "Bu Discord ID zaten kayıtlı.");
    var maxMembers = TeamMaxMembers(c.TeamId);
    if (db.Scalar("SELECT COUNT(*) FROM users WHERE parent_id=$t", new { t = c.TeamId }) is long n && 1 + n >= maxMembers)
        return Err(400, $"Ekip paketin en fazla {maxMembers} kişi destekliyor.");
    var (du, _) = await ResolveDiscordUserAsync(discordId);
    var username = "discord_" + discordId;
    var id = db.Insert("INSERT INTO users(username,pass_hash,role,parent_id,team_role,discord_id,discord_username,discord_avatar,created_at) VALUES($u,$h,'admin',$t,$r,$d,$dn,$da,$now)",
        new { u = username, h = Passwords.Hash(Keys.Password()), t = c.TeamId, r = req.Role, d = discordId, dn = du?.DisplayName, da = du?.AvatarHash ?? du?.AvatarUrl, now = Db.Now() });
    Audit(c, "team.member.created", id.ToString(CultureInfo.InvariantCulture), req.Role);
    NotifyTeam(c.TeamId);
    return Results.Json(new { id });
}).RequireAuthorization();

app.MapPost("/api/team/members/{id:long}", (long id, MemberUpdateReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Ekibi yalnızca hesap sahibi yönetebilir.");
    if (db.Row("SELECT id FROM users WHERE id=$id AND parent_id=$t", new { id, t = c.TeamId }) == null) return Err(404, "Üye bulunamadı.");
    if (req.Role != null)
    {
        if (!teamRoles.Contains(req.Role)) return Err(400, "Geçersiz rol.");
        db.Exec("UPDATE users SET team_role=$r WHERE id=$id", new { r = req.Role, id });
    }
    if (req.Disabled is bool dis) db.Exec("UPDATE users SET disabled=$d WHERE id=$id", new { d = dis ? 1 : 0, id });
    Audit(c, "team.member.updated", id.ToString(), $"role={req.Role ?? "-"};disabled={req.Disabled?.ToString() ?? "-"}");
    NotifyTeam(c.TeamId);
    return Results.Ok();
}).RequireAuthorization();

app.MapDelete("/api/team/members/{id:long}", (long id, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Ekibi yalnızca hesap sahibi yönetebilir.");
    // Keep the member's PINs: they belong to the team; only the creator link is cleared.
    db.Exec("UPDATE pins SET created_by=NULL WHERE created_by=$id AND owner_id=$t", new { id, t = c.TeamId });
    var removed = db.Exec("DELETE FROM users WHERE id=$id AND parent_id=$t", new { id, t = c.TeamId });
    if (removed > 0)
    {
        Audit(c, "team.member.deleted", id.ToString());
        NotifyTeam(c.TeamId);
    }
    return removed > 0 ? Results.Ok() : Err(404, "Üye bulunamadı.");
}).RequireAuthorization();

app.MapGet("/api/team/branding", (ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var b = db.Row("SELECT server_name,brand_name,brand_tag,warning_text,pin_title,pin_desc,pin_button,load_title,scan_title,done_title,done_desc,brand_color,brand_logo,background_image,bg_opacity,bg_blur,scan_lang FROM users WHERE id=$t", new { t = c.TeamId })!;
    b["can_manage"] = true;
    return Results.Json(b);
}).RequireAuthorization();

app.MapPost("/api/team/branding", (BrandingReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var name = (req.BrandName ?? "").Trim();
    if (name.Length > 40) return Err(400, "Görünen ad en fazla 40 karakter olabilir.");
    var color = string.IsNullOrWhiteSpace(req.BrandColor) ? null : req.BrandColor.Trim();
    if (color != null && !colorRx.IsMatch(color)) return Err(400, "Renk #RRGGBB biçiminde olmalı.");
    var lang = req.ScanLang is "tr" or "en" ? req.ScanLang : "en";
    var hook = string.IsNullOrWhiteSpace(req.WebhookUrl) ? null : req.WebhookUrl.Trim();
    if (hook != null && !ValidWebhook(hook)) return Err(400, "Discord webhook adresi https://discord.com/api/webhooks/... biçiminde olmalı.");

    string? logo = db.Scalar("SELECT brand_logo FROM users WHERE id=$t", new { t = c.TeamId }) as string;
    if (req.RemoveLogo) logo = null;
    else if (!string.IsNullOrEmpty(req.Logo))
    {
        var m = Regex.Match(req.Logo, "^data:image/(png|jpeg);base64,([A-Za-z0-9+/=]+)$");
        if (!m.Success) return Err(400, "Logo PNG veya JPG olmalı.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(m.Groups[2].Value); } catch { return Err(400, "Logo okunamadı."); }
        if (bytes.Length > 150 * 1024) return Err(400, "Logo en fazla 150 KB olabilir.");
        bool png = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        bool jpg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        if (!png && !jpg) return Err(400, "Logo PNG veya JPG olmalı.");
        logo = req.Logo;
    }
    string? background = db.Scalar("SELECT background_image FROM users WHERE id=$t", new { t = c.TeamId }) as string;
    if (req.RemoveBackground) background = null;
    else if (!string.IsNullOrEmpty(req.Background)) { if (!Regex.IsMatch(req.Background, "^data:image/(png|jpeg|webp);base64,[A-Za-z0-9+/=]+$")) return Err(400, "Arka plan PNG, JPG veya WEBP olmalı."); if (req.Background.Length > 900000) return Err(400, "Arka plan en fazla 650 KB olabilir."); background = req.Background; }
    db.Exec("""UPDATE users SET brand_name=$n, brand_tag=$tag, warning_text=$warning, pin_title=$pt, pin_desc=$pd, pin_button=$pb, load_title=$load, scan_title=$scan, done_title=$done, done_desc=$dd, brand_color=$c, scan_lang=$l, brand_logo=$logo, background_image=$bg, bg_opacity=$opacity, bg_blur=$blur WHERE id=$t""",
        new { n = name.Length == 0 ? null : name, tag = Clean(req.BrandTag, 40), warning = Clean(req.Warning, 220), pt = Clean(req.PinTitle, 120), pd = Clean(req.PinDesc, 220), pb = Clean(req.PinButton, 80), load = Clean(req.LoadTitle, 120), scan = Clean(req.ScanTitle, 120), done = Clean(req.DoneTitle, 120), dd = Clean(req.DoneDesc, 220), c = color, l = lang, logo, bg = background, opacity = Math.Clamp(req.BgOpacity, 0, 1), blur = Math.Clamp(req.BgBlur, 0, 24), t = c.TeamId });
    Audit(c, "team.branding.updated", c.TeamId.ToString());
    NotifyTeam(c.TeamId);
    return Results.Ok();
}).RequireAuthorization();

app.MapPost("/api/team/webhook-test", async (ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Bu ayarı yalnızca ekip sahibi test edebilir.");
    var hook = db.Scalar("SELECT webhook_url FROM users WHERE id=$t", new { t = c.TeamId }) as string;
    if (hook == null || !ValidWebhook(hook)) return Err(400, "Önce geçerli bir Discord webhook adresi kaydet.");
    using var res = await http.PostAsJsonAsync(hook, Embed("Novera bağlantı testi", "Tarama sonuçları bu kanala düşecek.", 0xF4F4F5, [], panelUrl));
    Audit(c, "team.webhook.tested", null, res.IsSuccessStatusCode ? "success" : $"status={(int)res.StatusCode}");
    return res.IsSuccessStatusCode ? Results.Ok() : Err(400, $"Discord isteği reddetti ({(int)res.StatusCode}). Adresi kontrol et.");
}).RequireAuthorization().RequireRateLimiting("webhook");

// ---------- team: custom detection strings ----------
app.MapGet("/api/team/custom-strings", (ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var rows = db.Rows("SELECT id,type,value,label,severity,created_at FROM signatures WHERE owner_id=$team ORDER BY id DESC", new { team = c.TeamId });
    var key = db.Scalar("SELECT vt_api_key FROM users WHERE id=$team", new { team = c.TeamId }) as string;
    return Results.Json(new { strings = rows, virustotal = !string.IsNullOrWhiteSpace(key) });
}).RequireAuthorization();

app.MapPost("/api/team/custom-strings", (CustomStringsReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var type = (req.Type ?? "keyword").Trim().ToLowerInvariant();
    if (!sigTypes.Contains(type)) return Err(400, "Geçersiz imza tipi.");
    var value = (req.Value ?? "").Trim();
    var label = Clean(req.Label, 120) ?? value;
    if (value.Length is < 1 or > 500) return Err(400, "String 1-500 karakter olmalı.");
    if (type == "sha256" && !Regex.IsMatch(value, "^[0-9a-fA-F]{64}$")) return Err(400, "SHA-256 64 hex karakter olmalı.");
    if (type == "sha1" && !Regex.IsMatch(value, "^[0-9a-fA-F]{40}$")) return Err(400, "SHA-1 40 hex karakter olmalı.");
    var id = db.Insert("INSERT INTO signatures(type,value,label,severity,enabled,created_at,owner_id) VALUES($type,$value,$label,$sev,1,$t,$team)",
        new { type, value, label, sev = req.Severity is "high" or "medium" or "low" or "info" ? req.Severity : "medium", t = Db.Now(), team = c.TeamId });
    Audit(c, "team.string.created", id.ToString(), type);
    return Results.Json(new { id });
}).RequireAuthorization();

app.MapPost("/api/team/custom-strings/bulk", (BulkStringsReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var lines = req.Lines ?? "";
    if (lines.Length > 100_000) return Err(400, "Toplu liste en fazla 100 KB olabilir.");
    var count = 0;
    foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(500))
    {
        var parts = line.Trim().Split(new[] { ':' }, 2);
        if (parts.Length != 2) continue;
        var value = parts[1].Trim(); if (value.Length == 0) continue;
        if (value.Length > 500) continue;
        db.Exec("INSERT INTO signatures(type,value,label,severity,enabled,created_at,owner_id) VALUES('keyword',$v,$l,'medium',1,$t,$team)",
            new { v = value, l = Clean(parts[0], 120) ?? value, t = Db.Now(), team = c.TeamId }); count++;
    }
    Audit(c, "team.strings.bulk_created", null, count.ToString());
    return Results.Json(new { count });
}).RequireAuthorization();

app.MapDelete("/api/team/custom-strings/{id:long}", (long id, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var removedString = db.Exec("DELETE FROM signatures WHERE id=$id AND owner_id=$team", new { id, team = c.TeamId });
    if (removedString > 0) Audit(c, "team.string.deleted", id.ToString());
    return removedString > 0 ? Results.Ok() : Err(404, "String bulunamadı.");
}).RequireAuthorization();

app.MapPost("/api/team/virustotal", (VirusTotalReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanCustomize) return Err(403, "Bu hesabın özelleştirme yetkisi yok.");
    var key = (req.ApiKey ?? "").Trim();
    if (key.Length > 200) return Err(400, "API key geçersiz.");
    var protectedKey = key.Length == 0 ? null : "enc:" + vtProtector.Protect(key);
    db.Exec("UPDATE users SET vt_api_key=$key WHERE id=$team", new { key = protectedKey, team = c.TeamId });
    Audit(c, "team.virustotal.updated", null, key.Length == 0 ? "removed" : "configured");
    return Results.Ok();
}).RequireAuthorization();

app.MapGet("/api/team/sessions", (HttpContext ctx, ClaimsPrincipal user) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Oturum ve abonelik bilgilerini yalnızca hesap sahibi görüntüleyebilir.");
    RefundExpired(c.TeamId);
    var credits = db.Scalar("SELECT credits FROM users WHERE id=$t", new { t = c.TeamId });
    var log = db.Rows("""
        SELECT l.delta,l.reason,l.pin,l.created_at,u.username FROM credit_log l LEFT JOIN users u ON u.id=l.user_id
        WHERE l.team_id=$t ORDER BY l.id DESC LIMIT 100
        """, new { t = c.TeamId });
    var used = db.Scalar("SELECT COUNT(*) FROM pins p JOIN scans s ON s.pin_id=p.id WHERE p.owner_id=$t", new { t = c.TeamId });
    var recent = db.Rows("""
        SELECT a.action,a.target,a.details,a.created_at,COALESCE(NULLIF(u.discord_username,''),u.username) AS actor
        FROM audit_log a LEFT JOIN users u ON u.id=a.user_id
        WHERE a.team_id=$t ORDER BY a.id DESC LIMIT 50
        """, new { t = c.TeamId });
    var memberCount = 1 + Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM users WHERE parent_id=$t", new { t = c.TeamId }) ?? 0);
    var maxMembers = TeamMaxMembers(c.TeamId);
    return Results.Json(new
    {
        credits,
        unlimited = c.Unlimited,
        member_count = memberCount,
        max_members = maxMembers,
        subscription_active = c.HasSubscription,
        subscription_unlimited = c.IsUnlimitedSubscription,
        subscription_plan = !c.HasSubscription ? null : !string.IsNullOrWhiteSpace(c.SubscriptionPlan) ? c.SubscriptionPlan : c.IsUnlimitedSubscription ? "Sınırsız" : "Aktif Abonelik",
        subscription_expires_at = c.SubscriptionExpiresAt,
        used,
        can_manage = c.CanManage,
        can_operate = c.CanOperate,
        log,
        recent
    });
}).RequireAuthorization();

app.MapPost("/api/team/redeem", (CodeReq req, ClaimsPrincipal user) =>
{
    var c = Ctx(user);
    if (!c.CanManage) return Err(403, "Kodu yalnızca hesap sahibi kullanabilir.");
    return RedeemCode(req.Code, c.TeamId, c.Id) ?? Results.Json(new { credits = db.Scalar("SELECT credits FROM users WHERE id=$t", new { t = c.TeamId }) });
}).RequireAuthorization().RequireRateLimiting("login");

// ---------- public ----------
app.MapGet("/d/{pin}", (string pin, HttpContext ctx) =>
{
    if (!Regex.IsMatch(pin ?? "", "^[0-9]{6}$")) return Results.NotFound();
    var ua = ctx.Request.Headers.UserAgent.ToString();
    var isPreviewBot = Regex.IsMatch(ua, "Discordbot|Twitterbot|Slackbot|WhatsApp|TelegramBot|facebookexternalhit|LinkedInBot|Embedly|crawler|bot|preview", RegexOptions.IgnoreCase);
    if (!isPreviewBot) return Results.Redirect($"/pin?pin={pin}");

    var origin = PublicOrigin(ctx);
    if (string.IsNullOrEmpty(origin)) origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    var img = $"{origin}/shared/og-banner.png";
    var url = $"{origin}/d/{pin}";
    const string title = "Novera Scanner - FiveM Ban Appeal Evidence Scanner";
    const string desc = "Evidence-based Windows scanning for FiveM ban appeals. Get a ranked evidence list and a detailed report; the final decision always stays with you.";
    var html = $"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <title>{title}</title>
          <meta name="description" content="{desc}">
          <meta name="robots" content="noindex, nofollow">
          <meta name="theme-color" content="#0d0e12">
          <meta property="og:type" content="website">
          <meta property="og:site_name" content="Novera Scanner">
          <meta property="og:title" content="{title}">
          <meta property="og:description" content="{desc}">
          <meta property="og:url" content="{url}">
          <meta property="og:image" content="{img}">
          <meta property="og:image:width" content="960">
          <meta property="og:image:height" content="640">
          <meta name="twitter:card" content="summary_large_image">
          <meta name="twitter:title" content="{title}">
          <meta name="twitter:description" content="{desc}">
          <meta name="twitter:image" content="{img}">
          <meta http-equiv="refresh" content="0;url=/pin?pin={pin}">
        </head>
        <body></body>
        </html>
        """;
    return Results.Content(html, "text/html; charset=utf-8");
});

app.MapGet("/api/public/info", (HttpContext ctx) =>
{
    var plans = db.Rows("SELECT sessions,price,badge FROM plans WHERE active=1 ORDER BY sort, sessions");
    var discord = db.Scalar("SELECT value FROM settings WHERE key='discord_url'") as string;
    // Prefer the explicitly configured panel URL. When it is omitted, use the
    // forwarded public origin in production; keep the two-port localhost
    // default for local development.
    var configuredPanelHost = app.Environment.IsDevelopment() ? null : opts.PanelHosts.FirstOrDefault(h =>
        !string.IsNullOrWhiteSpace(h) &&
        !h.Equals("panel.noverascanner.com", StringComparison.OrdinalIgnoreCase));
    var resolvedPanelUrl = !string.IsNullOrWhiteSpace(opts.PanelUrl)
        ? opts.PanelUrl.TrimEnd('/')
        : app.Environment.IsDevelopment() ? panelUrl
        : configuredPanelHost != null
            ? $"{ctx.Request.Scheme}://{configuredPanelHost}"
            : PublicOrigin(ctx);
    return Results.Json(new { plans, discord_url = discord, panel_url = resolvedPanelUrl });
});

app.MapPost("/api/widget/lookup", (WidgetLookupReq req) =>
{
    if (string.IsNullOrWhiteSpace(widgetToken)) return Err(503, "widget_unconfigured");
    var providedToken = (req.Token ?? "").Trim();
    if (providedToken.Length > 256) return Err(401, "invalid_widget_token");
    var expected = SHA256.HashData(Encoding.UTF8.GetBytes(widgetToken));
    var actual = SHA256.HashData(Encoding.UTF8.GetBytes(providedToken));
    if (string.IsNullOrWhiteSpace(providedToken) || !CryptographicOperations.FixedTimeEquals(actual, expected))
        return Err(401, "invalid_widget_token");

    var query = (req.Query ?? "").Trim();
    if (query.Length > 80) return Err(400, "discord_or_steam_required");
    var steam = Regex.Match(query, @"(?:steamcommunity\.com/profiles/)?(7656119\d{10})$", RegexOptions.IgnoreCase);
    var discord = Regex.IsMatch(query, @"^\d{15,22}$") ? query : null;
    var steamId = steam.Success ? steam.Groups[1].Value : null;
    if (discord == null && steamId == null) return Err(400, "discord_or_steam_required");

    var rows = db.Rows("""
        SELECT p.player_discord_id,p.player_name,p.player_avatar,s.high,s.medium,s.received_at,s.report
        FROM pins p JOIN scans s ON s.pin_id=p.id
        WHERE s.received_at >= $since
        ORDER BY s.received_at DESC
        """, new { since = Db.Iso(DateTime.UtcNow.AddYears(-1)) });
    var matches = rows.Where(r =>
    {
        if (discord != null && string.Equals(r["player_discord_id"] as string, discord, StringComparison.Ordinal)) return true;
        return steamId != null && (r["report"] as string)?.Contains(steamId, StringComparison.Ordinal) == true;
    }).ToList();
    if (matches.Count == 0) return Results.Json(new { found = false });

    var latest = matches[0];
    return Results.Json(new
    {
        found = true,
        player_name = latest["player_name"] as string,
        avatar_url = DiscordAvatarUrl(latest["player_discord_id"], latest["player_avatar"]),
        discord_id = MaskWidgetId(latest["player_discord_id"] as string),
        match = true,
        high = Convert.ToInt32(latest["high"] ?? 0),
        medium = Convert.ToInt32(latest["medium"] ?? 0),
        last_scan_at = latest["received_at"] as string,
        scan_count = matches.Count
    });
}).RequireRateLimiting("widget").WithMetadata(new MaxRequestBodySizeMetadata(4 * 1024));

app.MapPost("/api/download", (DownloadReq req, HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers.Pragma = "no-cache";
    var pin = (req.Pin ?? "").Trim();
    if (!Regex.IsMatch(pin, "^[0-9]{6}$")) return Err(400, "pin_format");
    var p = db.Row("""
        SELECT p.*, u.disabled, u.server_name, u.brand_name, u.brand_tag, u.warning_text, u.pin_title, u.pin_desc, u.pin_button, u.load_title, u.scan_title, u.done_title, u.done_desc, u.brand_color, u.brand_logo, u.background_image, u.bg_opacity, u.bg_blur, u.scan_lang
        FROM pins p JOIN users u ON u.id=p.owner_id
        WHERE p.pin=$pin AND p.status IN ('waiting','downloaded') AND p.expires_at > $now ORDER BY p.id DESC LIMIT 1
        """, new { pin, now = Db.Now() });
    if (p == null) return Err(404, "pin_invalid");
    if (Convert.ToInt64(p["disabled"]) != 0) return Err(403, "team_disabled");
    if (!File.Exists(template.Path)) return Err(503, "exe_missing");
    var server = PublicOrigin(ctx);
    if (string.IsNullOrWhiteSpace(server)) return Err(503, "public_url_missing");

    var token = p["token"] as string ?? Keys.Token();
    var logo = p["brand_logo"] as string;
    var brandName = (p["brand_name"] as string) ?? "";
    if (brandName.Trim().Equals("Nox", StringComparison.OrdinalIgnoreCase) ||
        brandName.Trim().Equals("Nox Scanner", StringComparison.OrdinalIgnoreCase))
        brandName = "Novera Scanner";
    var brand = new
    {
        name = brandName,
        tag = (p["brand_tag"] as string) ?? "",
        warning = (p["warning_text"] as string) ?? "",
        pinTitle = (p["pin_title"] as string) ?? "",
        pinDesc = (p["pin_desc"] as string) ?? "",
        pinButton = (p["pin_button"] as string) ?? "",
        loadTitle = (p["load_title"] as string) ?? "",
        scanTitle = (p["scan_title"] as string) ?? "",
        doneTitle = (p["done_title"] as string) ?? "",
        doneDesc = (p["done_desc"] as string) ?? "",
        color = (p["brand_color"] as string) ?? "",
        lang = (p["scan_lang"] as string) ?? "en",
        logo = logo == null ? "" : logo[(logo.IndexOf(',') + 1)..],
        background = p["background_image"] is string bg && bg.Contains(',') ? bg[(bg.IndexOf(',') + 1)..] : (p["background_image"] as string) ?? "",
        bgOpacity = p["bg_opacity"], bgBlur = p["bg_blur"],
    };
    var bytes = template.Build(JsonSerializer.Serialize(new { pin, server, token, brand }));
    if (bytes == null) return Err(503, "exe_missing");
    var now = Db.Now();
    var updated = db.Exec("UPDATE pins SET status='downloaded', token=COALESCE(token,$token), downloaded_at=COALESCE(downloaded_at,$t), download_ip=$ip, expires_at=$e WHERE id=$id AND status IN ('waiting','downloaded') AND expires_at>$now",
        new { token, t = now, now, ip = ClientIp(ctx), e = Db.Iso(DateTime.UtcNow.AddMinutes(opts.RunWindowMinutes)), id = p["id"] });
    if (updated != 1) return Err(410, "pin_expired");
    var issuedToken = db.Scalar("SELECT token FROM pins WHERE id=$id", new { id = p["id"] }) as string;
    if (issuedToken != token)
    {
        bytes = template.Build(JsonSerializer.Serialize(new { pin, server, token = issuedToken, brand }));
        if (bytes == null) return Err(503, "exe_missing");
    }
    return Results.File(bytes, "application/octet-stream", $"NoveraScanner_{pin}.exe");
}).RequireRateLimiting("pin").WithMetadata(new MaxRequestBodySizeMetadata(4 * 1024));

// ---------- scanner client ----------
Dictionary<string, object?>? PinByToken(HttpContext ctx)
{
    var token = ctx.Request.Headers["X-Novera-Token"].ToString();
    if (token.Length != 64) return null;
    return db.Row("SELECT * FROM pins WHERE token=$token", new { token });
}

app.MapPost("/api/client/hello", async (HttpContext ctx) =>
{
    var p = PinByToken(ctx);
    if (p == null) return Err(401, "invalid_token");
    JsonObject? hello;
    try { hello = await JsonNode.ParseAsync(ctx.Request.Body) as JsonObject; }
    catch { return Err(400, "bad_request"); }
    var consentAccepted = string.Equals(hello?["consentAccepted"]?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
    var consentVersion = hello?["consentVersion"]?.ToString();
    if (!consentAccepted) return Err(403, "consent_required");
    if (!string.Equals(consentVersion, RequiredScannerConsentVersion, StringComparison.Ordinal))
        return Err(400, "consent_version_required");
    var st = EffectiveStatus(p);
    if (st == "completed") return Err(410, "already_completed");
    if (st == "expired") return Err(410, "expired");
    var existing = db.Row("SELECT id,scan_id,nonce,expires_at,consumed_at FROM scan_sessions WHERE pin_id=$id", new { id = p["id"] });
    if (st == "scanning")
    {
        if (existing == null || existing["consumed_at"] != null ||
            !DateTime.TryParse(existing["expires_at"] as string, out var priorExpiry) || priorExpiry <= DateTime.UtcNow)
            return Err(410, "already_started");
    }
    else if (st != "downloaded") return Err(410, "expired");

    var now = Db.Now();
    var sessionId = existing?["id"] as string ?? Keys.Token();
    var scanId = existing?["scan_id"] as string ?? Keys.Token();
    var nonce = existing?["nonce"] as string ?? Keys.Token();
    var challengeExpires = existing?["expires_at"] as string ?? Db.Iso(DateTime.UtcNow.AddMinutes(60));
    if (existing == null)
    {
        var created = db.Transaction((connection, transaction) =>
        {
            if (db.Exec(connection, transaction,
                "UPDATE pins SET status='scanning',started_at=$t,last_heartbeat=$t,aborted_notified=0,client_ip=$ip,progress=0,stage=NULL,consent_accepted_at=COALESCE(consent_accepted_at,$t),consent_version=$version WHERE id=$id AND status='downloaded' AND expires_at>$now",
                new { t = now, now, ip = ClientIp(ctx), id = p["id"], version = consentVersion }) != 1) return false;
            db.Exec(connection, transaction,
                "INSERT INTO scan_sessions(id,scan_id,pin_id,owner_id,nonce,created_at,expires_at) VALUES($sid,$scan,$pin,$owner,$nonce,$t,$expiry)",
                new { sid = sessionId, scan = scanId, pin = p["id"], owner = p["owner_id"], nonce, t = now, expiry = challengeExpires });
            return true;
        });
        if (!created) return Err(410, "already_started");
    }
    var gaClientId = p["ga_client_id"] as string;
    if (string.IsNullOrWhiteSpace(gaClientId))
    {
        gaClientId = Ga4Analytics.NewClientId();
        db.Exec("UPDATE pins SET ga_client_id=$ga WHERE id=$id", new { ga = gaClientId, id = p["id"] });
    }
    await analytics.TrackAsync("scanner_start", gaClientId, $"pin:{p["id"]}");
    var sigs = db.Rows("SELECT id,type,value,label,severity FROM signatures WHERE enabled=1 AND (owner_id IS NULL OR owner_id=$team)", new { team = p["owner_id"] });
    return Results.Json(new { pin = p["pin"], sessionId, scanId, nonce, expiresAt = challengeExpires, signatures = sigs });
}).RequireRateLimiting("client").WithMetadata(new MaxRequestBodySizeMetadata(32 * 1024));

app.MapPost("/api/client/progress", (ProgressReq req, HttpContext ctx) =>
{
    var p = PinByToken(ctx);
    if (p == null) return Err(401, "invalid_token");
    if (EffectiveStatus(p) != "scanning") return Err(410, "not_scanning");
    var stage = (req.Stage ?? "").Trim();
    if (stage.Length > 60) stage = stage[..60];
    if (db.Exec("UPDATE pins SET progress=$p, stage=$s, last_heartbeat=$now, aborted_notified=0 WHERE id=$id AND status='scanning' AND expires_at>$now",
        new { p = Math.Clamp(req.Percent, 0, 100), s = stage, now = Db.Now(), id = p["id"] }, mirrorToFirestore: false) != 1) return Err(410, "not_scanning");
    return Results.Ok();
}).RequireRateLimiting("client").WithMetadata(new MaxRequestBodySizeMetadata(4 * 1024));

app.MapPost("/api/client/report", async (HttpContext ctx) =>
{
    var p = PinByToken(ctx);
    if (p == null) return Err(401, "invalid_token");
    var status = EffectiveStatus(p);
    if (status == "completed") return Results.Conflict(new { error = "report_already_received" });
    if (status == "expired") return Err(410, "expired");
    if (p["consent_accepted_at"] is not string acceptedAt || string.IsNullOrWhiteSpace(acceptedAt) ||
        !string.Equals(p["consent_version"] as string, RequiredScannerConsentVersion, StringComparison.Ordinal))
        return Err(403, "consent_required");
    if (status != "scanning") return Err(410, "not_scanning");
    var providedSignature = ctx.Request.Headers["X-Novera-Report-Proof"].ToString();
    var tokenText = p["token"] as string ?? "";
    if (!Regex.IsMatch(providedSignature, "^[0-9a-fA-F]{64}$") || string.IsNullOrWhiteSpace(tokenText)) return Err(401, "invalid_report_proof");

    const int maxReportBytes = 16 * 1024 * 1024;
    if (ctx.Request.ContentLength is long contentLength && contentLength > maxReportBytes) return Err(413, "report_too_large");
    using var reportBuffer = new MemoryStream();
    var chunk = new byte[64 * 1024];
    int read;
    while ((read = await ctx.Request.Body.ReadAsync(chunk, 0, chunk.Length)) > 0)
    {
        if (reportBuffer.Length + read > maxReportBytes) return Err(413, "report_too_large");
        reportBuffer.Write(chunk, 0, read);
    }
    var body = Encoding.UTF8.GetString(reportBuffer.ToArray());
    JsonNode? node;
    try { node = JsonNode.Parse(body, documentOptions: new JsonDocumentOptions { MaxDepth = 48 }); } catch { return Err(400, "bad_json"); }
    if (node is not JsonObject obj) return Err(400, "bad_json");
    if (obj["scanSession"] is not JsonObject scanSession) return Err(401, "invalid_challenge");
    var sessionId = scanSession["sessionId"]?.ToString() ?? "";
    var scanId = scanSession["scanId"]?.ToString() ?? "";
    var nonce = scanSession["nonce"]?.ToString() ?? "";
    var session = db.Row("SELECT * FROM scan_sessions WHERE id=$id AND scan_id=$scan AND pin_id=$pin AND owner_id=$owner", new { id = sessionId, scan = scanId, pin = p["id"], owner = p["owner_id"] });
    if (session == null || session["consumed_at"] != null || !string.Equals(session["nonce"] as string, nonce, StringComparison.Ordinal) ||
        !DateTime.TryParse(session["expires_at"] as string, out var sessionExpiry) || sessionExpiry <= DateTime.UtcNow)
        return Err(401, "invalid_or_expired_challenge");
    var bodyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
    var proofText = $"NoveraScanner/1\n{sessionId}\n{scanId}\n{nonce}\n{bodyHash}";
    using (var mac = new HMACSHA256(Encoding.UTF8.GetBytes(tokenText)))
    {
        var expected = Convert.ToHexString(mac.ComputeHash(Encoding.UTF8.GetBytes(proofText)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(providedSignature.ToUpperInvariant()))) return Err(401, "invalid_report_proof");
    }
    var screenshots = obj["screenCaptures"] as JsonArray;
    if (screenshots is { Count: > 1 }) return Err(400, "too_many_screenshots");
    if (screenshots is { Count: > 0 })
    {
        if (p["consent_accepted_at"] is not string screenshotConsentAt || string.IsNullOrWhiteSpace(screenshotConsentAt))
            return Err(403, "consent_required");
        if (screenshots[0] is not JsonObject capture ||
            !string.Equals(capture["mimeType"]?.ToString(), "image/jpeg", StringComparison.Ordinal))
            return Err(400, "bad_screenshot");
        var encoded = capture["data"]?.ToString() ?? "";
        if (encoded.Length == 0 || encoded.Length > 2_800_000) return Err(413, "screenshot_too_large");
        byte[] imageBytes;
        try { imageBytes = Convert.FromBase64String(encoded); } catch { return Err(400, "bad_screenshot"); }
        if (imageBytes.Length > 2 * 1024 * 1024 || imageBytes.Length < 4 ||
            imageBytes[0] != 0xFF || imageBytes[1] != 0xD8 ||
            !int.TryParse(capture["width"]?.ToString(), out var captureWidth) || captureWidth < 1 || captureWidth > 1280 ||
            !int.TryParse(capture["height"]?.ToString(), out var captureHeight) || captureHeight < 1 || captureHeight > 1600)
            return Err(400, "bad_screenshot");
    }

    int high = 0, medium = 0, low = 0, info = 0;
    if (obj["findings"] is JsonArray allFindings && allFindings.Count > 5000) return Err(400, "report_too_large");
    if (obj["modules"] is JsonArray moduleRows && moduleRows.Count > 100) return Err(400, "bad_report");
    if (obj["artifacts"] is JsonObject artifactRows && (artifactRows.Count > 80 || artifactRows.Any(x => x.Value is JsonArray rows && rows.Count > 5000))) return Err(400, "bad_report");
    if (p["consent_accepted_at"] is string && obj["system"]?["steamIds"] is JsonArray steamIds)
    {
        var profiles = await ResolveSteamProfilesAsync(steamIds);
        if (profiles.Count > 0) obj["steamProfiles"] = profiles;
    }
    if (obj["findings"] is JsonArray findings)
        foreach (var f in findings)
        {
            var severity = f is JsonObject finding && finding["severity"] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
            switch (severity)
            {
                case "high": high++; break;
                case "medium": medium++; break;
                case "low": low++; break;
                default: info++; break;
            }
        }
    var verdict = high > 0 ? "detected" : medium > 0 ? "suspicious" : "clean";
    string? Str(string key) => obj["system"]?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    long? dur = obj["durationMs"] is JsonValue dv && dv.TryGetValue<long>(out var d) ? d : null;

    var receivedAt = Db.Now();
    var finishedAt = Db.Now();
    var saved = db.Transaction((connection, transaction) =>
    {
        if (db.Exec(connection, transaction,
            "UPDATE scan_sessions SET consumed_at=$t WHERE id=$sid AND scan_id=$scan AND pin_id=$pid AND consumed_at IS NULL AND expires_at>$now",
            new { t = finishedAt, now = finishedAt, sid = sessionId, scan = scanId, pid = p["id"] }) != 1) return false;
        if (db.Exec(connection, transaction,
            "UPDATE pins SET status='completed', started_at=COALESCE(started_at,$t), completed_at=$t, progress=100 WHERE id=$id AND status='scanning' AND expires_at>$now",
            new { t = finishedAt, now = finishedAt, id = p["id"] }) != 1) return false;
        obj.Remove("scanSession");
        db.Exec(connection, transaction, """
        INSERT INTO scans(pin_id,scan_session_id,scan_id,received_at,verdict,high,medium,low,info,machine,win_user,hwid,duration_ms,report)
        VALUES($pid,$sid,$scan,$t,$verdict,$high,$medium,$low,$info,$machine,$user,$hwid,$dur,$report)
        """,
        new { pid = p["id"], sid = sessionId, scan = scanId, t = receivedAt, verdict, high, medium, low, info, machine = Str("machineName"), user = Str("userName"), hwid = Str("hwid"), dur, report = obj.ToJsonString() });
        return true;
    });
    // The client may retry when the response was lost after the transaction
    // committed. Treat that case as success instead of showing a false expiry.
    if (!saved)
    {
        var alreadyCompleted = db.Scalar("SELECT COUNT(*) FROM scans WHERE pin_id=$id", new { id = p["id"] });
        if (alreadyCompleted is long count && count > 0) return Results.Conflict(new { error = "report_already_received" });
        return Err(410, "invalid_or_expired_challenge");
    }

    var completeClientId = p["ga_client_id"] as string;
    if (string.IsNullOrWhiteSpace(completeClientId))
    {
        completeClientId = Ga4Analytics.NewClientId();
        db.Exec("UPDATE pins SET ga_client_id=$ga WHERE id=$id", new { ga = completeClientId, id = p["id"] });
    }
    await analytics.TrackAsync("scanner_complete", completeClientId, $"pin:{p["id"]}");

    var team = db.Row("SELECT webhook_url FROM users WHERE id=$t", new { t = p["owner_id"] });
    if (team?["webhook_url"] is string hook && ValidWebhook(hook))
    {
        var (title, color) = verdict switch
        {
            "detected" => ("Eşleşme bulundu", 0xFF5D5D),
            "suspicious" => ("Şüpheli bulgular var", 0xFFB547),
            _ => ("Temiz görünüyor", 0x4FD18B),
        };
        var seen = Str("hwid") is string hw
            ? db.Scalar("SELECT COUNT(*) FROM scans s JOIN pins p ON p.id=s.pin_id WHERE s.hwid=$h AND p.owner_id=$o AND s.pin_id<>$id",
                new { h = hw, o = p["owner_id"], id = p["id"] }) as long? ?? 0 : 0;
        var fields = new List<object>
        {
            new { name = "PIN", value = (string)p["pin"]!, inline = true },
            new { name = "Bulgular", value = $"{high} yüksek · {medium} orta · {low} düşük", inline = true },
            new { name = "Bilgisayar", value = $"{Str("machineName") ?? "?"} / {Str("userName") ?? "?"}", inline = true },
        };
        var playerText = FormatPinPlayer(p["player_name"] as string ?? p["label"] as string, p["player_discord_id"] as string);
        if (!string.IsNullOrEmpty(playerText)) fields.Add(new { name = "Oyuncu", value = playerText, inline = false });
        if (seen > 0) fields.Add(new { name = "HWID geçmişi", value = $"Bu bilgisayar daha önce {seen} kez tarandı.", inline = false });
        _ = Webhook(hook, Embed($"Tarama tamamlandı: {title}", "Raporu panelde aç.", color, fields, $"{panelUrl}/scan.html?id={p["id"]}"));
    }
    return Results.Ok(new { ok = true });
}).RequireRateLimiting("client").WithMetadata(new MaxRequestBodySizeMetadata(16 * 1024 * 1024));

// ---------- super admin ----------
var super = app.MapGroup("/api/super").RequireAuthorization("super");

super.MapGet("/discord-invite", async (string? url) =>
{
    var (name, iconUrl, inviteUrl, err) = await ResolveDiscordInviteAsync(url);
    return err != null ? Err(400, err) : Results.Json(new { name, icon_url = iconUrl, invite_url = inviteUrl });
});

super.MapGet("/users", () =>
{
    var rows = db.Rows("""
        SELECT u.id,u.username,u.discord_id,u.discord_username,u.discord_avatar,u.role,u.server_name,u.server_icon,u.server_invite,u.credits,u.expires_at,u.subscription_plan,
               COALESCE(NULLIF(u.max_members,0), $defMax) AS max_members,
               u.disabled,u.created_at,
               1 + (SELECT COUNT(*) FROM users m WHERE m.parent_id=u.id) AS member_count,
               (SELECT COUNT(*) FROM pins p WHERE p.owner_id=u.id) AS pin_count,
               (SELECT COUNT(*) FROM pins p JOIN scans s ON s.pin_id=p.id WHERE p.owner_id=u.id) AS scan_count
        FROM users u WHERE u.parent_id IS NULL ORDER BY u.id
        """, new { defMax = opts.MaxTeamMembers });
    foreach (var r in rows)
    {
        r["avatar_url"] = DiscordAvatarUrl(r["discord_id"], r["discord_avatar"]);
        r.Remove("discord_avatar");
    }
    return Results.Json(rows);
});

super.MapPost("/users", async (CreateUserReq req, ClaimsPrincipal me) =>
{
    var discordId = req.DiscordId?.Trim() ?? "";
    var (du, duErr) = await ResolveDiscordUserAsync(discordId);
    if (duErr != null || du == null) return Err(400, duErr ?? "Geçerli bir Discord ID gir (15-22 rakam).");
    if (db.Row("SELECT id FROM users WHERE discord_id=$d", new { d = discordId }) != null) return Err(400, "Bu Discord ID zaten kayıtlı.");
    var username = "discord_" + discordId;
    if (UsernameTaken(username)) return Err(400, "Bu Discord hesabına bağlı bir kullanıcı adı zaten var.");

    string? server = null;
    string? serverIcon = null;
    string? serverInvite = null;
    if (!string.IsNullOrWhiteSpace(req.InviteUrl))
    {
        var (resolvedName, iconUrl, inviteUrl, err) = await ResolveDiscordInviteAsync(req.InviteUrl);
        if (err != null) return Err(400, err);
        server = resolvedName;
        serverIcon = iconUrl;
        serverInvite = inviteUrl;
    }
    else
    {
        server = (req.ServerName ?? "").Trim();
        if (server.Length is < 2 or > 64) return Err(400, "Geçerli bir Discord sunucu daveti veya sunucu adı gir.");
    }

    var storedAvatar = du.AvatarHash ?? du.AvatarUrl;
    var id = db.Insert("INSERT INTO users(username,pass_hash,role,team_role,server_name,server_icon,server_invite,brand_name,credits,discord_id,discord_username,discord_avatar,created_at) VALUES($u,$h,'admin','owner',$s,$si,$inv,$s,0,$d,$dn,$da,$t)",
        new { u = username, h = Passwords.Hash(Keys.Password()), s = server, si = serverIcon, inv = serverInvite, d = discordId, dn = du.DisplayName, da = storedAvatar, t = Db.Now() });
    if (req.Credits > 0) Credit(id, Math.Min(req.Credits, 10000), "Yönetici tarafından eklendi", me.Id(), null);
    Audit(Ctx(me), "super.user.created", id.ToString(), discordId);
    return Results.Json(new { id, server_name = server, server_icon = serverIcon, server_invite = serverInvite, discord_id = discordId, discord_username = du.DisplayName, avatar_url = du.AvatarUrl });
});

super.MapPost("/users/{id:long}", async (long id, UpdateUserReq req, ClaimsPrincipal me) =>
{
    var u = db.Row("SELECT * FROM users WHERE id=$id AND parent_id IS NULL", new { id });
    if (u == null) return Err(404, "Bulunamadı.");
    if (req.Disabled is bool dis)
    {
        if (id == me.Id()) return Err(400, "Kendi hesabını devre dışı bırakamazsın.");
        db.Exec("UPDATE users SET disabled=$d WHERE id=$id", new { d = dis ? 1 : 0, id });
    }
    if (req.DiscordId is string rawDiscordId)
    {
        var discordId = rawDiscordId.Trim();
        var (du, duErr) = await ResolveDiscordUserAsync(discordId);
        if (duErr != null || du == null) return Err(400, duErr ?? "Geçerli bir Discord ID gir (15-22 rakam).");
        if (db.Row("SELECT id FROM users WHERE discord_id=$d AND id<>$id", new { d = discordId, id }) != null) return Err(400, "Bu Discord ID başka bir hesaba bağlı.");
        db.Exec("UPDATE users SET discord_id=$d, discord_username=$dn, discord_avatar=$da WHERE id=$id", new { d = discordId, dn = du.DisplayName, da = du.AvatarHash ?? du.AvatarUrl, id });
    }
    if (req.AddCredits is int add && add != 0)
    {
        var cur = Convert.ToInt64(u["credits"]);
        if (cur + add < 0) add = (int)-cur;
        if (add != 0) Credit(id, add, add > 0 ? "Yönetici tarafından eklendi" : "Yönetici tarafından düşüldü", me.Id(), null);
    }
    Audit(Ctx(me), "super.user.updated", id.ToString());
    NotifyTeam(id);
    return Results.Ok();
});

super.MapDelete("/users/{id:long}", async (long id, ClaimsPrincipal me, HttpContext ctx) =>
{
    var u = db.Row("SELECT id,role,server_name,username FROM users WHERE id=$id AND parent_id IS NULL", new { id });
    if (u == null) return Err(404, "Sunucu bulunamadı.");
    if (id == me.Id() || (string?)u["role"] == "super") return Err(400, "Süper yönetici hesabı silinemez.");
    db.Exec("DELETE FROM users WHERE parent_id=$id", new { id });
    db.Exec("DELETE FROM users WHERE id=$id", new { id });
    await db.FlushPendingReportDeletesAsync(ctx.RequestAborted);
    Audit(Ctx(me), "super.user.deleted", id.ToString(), (u["server_name"] as string) ?? (u["username"] as string));
    NotifyTeam(id);
    return Results.Ok();
});

super.MapPost("/users/{id:long}/subscription", (long id, SubscriptionReq req, ClaimsPrincipal me) =>
{
    var u = db.Row("SELECT id,expires_at,max_members FROM users WHERE id=$id AND parent_id IS NULL", new { id });
    if (u == null) return Err(404, "Hesap bulunamadı.");
    if (req.MaxMembers is < 1 or > 500) return Err(400, "Ekip kişi limiti 1-500 arası olmalı.");
    string? expiry;
    string? plan;
    if (req.Revoke)
    {
        expiry = null;
        plan = null;
        db.Exec("UPDATE users SET expires_at=NULL, subscription_plan=NULL, max_members=NULL WHERE id=$id", new { id });
        Audit(Ctx(me), "super.subscription.revoked", id.ToString());
    }
    else if (req.Unlimited)
    {
        expiry = "9999-12-31T23:59:59.000Z";
        plan = Clean(req.Plan, 40) ?? "Sınırsız";
        db.Exec("UPDATE users SET expires_at=$e, subscription_plan=$p, max_members=COALESCE($m, max_members) WHERE id=$id", new { e = expiry, p = plan, m = req.MaxMembers, id });
        Audit(Ctx(me), "super.subscription.granted", id.ToString(), $"unlimited;max={req.MaxMembers?.ToString() ?? "-"}");
    }
    else
    {
        if (req.Days is < 1 or > 3650) return Err(400, "Abonelik süresi 1-3650 gün olmalı.");
        var now = DateTime.UtcNow;
        var raw = u["expires_at"] as string;
        var current = !string.IsNullOrEmpty(raw) && !raw.StartsWith("9999-", StringComparison.Ordinal) &&
                      DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) && parsed > now
            ? parsed : now;
        expiry = Db.Iso(current.AddDays(req.Days));
        plan = Clean(req.Plan, 40) ?? (req.Days == 30 ? "1 Aylık" : req.Days == 90 ? "3 Aylık" : $"{req.Days} Günlük");
        db.Exec("UPDATE users SET expires_at=$e, subscription_plan=$p, max_members=COALESCE($m, max_members) WHERE id=$id", new { e = expiry, p = plan, m = req.MaxMembers, id });
        Audit(Ctx(me), "super.subscription.granted", id.ToString(), $"days={req.Days};plan={plan};max={req.MaxMembers?.ToString() ?? "-"};expires={expiry}");
    }
    NotifyTeam(id);
    return Results.Json(new { id, subscription_expires_at = expiry, subscription_plan = plan, unlimited = req.Unlimited, max_members = TeamMaxMembers(id) });
});

super.MapGet("/audit", () => Results.Json(db.Rows("SELECT * FROM audit_log ORDER BY id DESC LIMIT 500")));

super.MapGet("/codes", () => Results.Json(db.Rows("""
    SELECT c.id,c.code,c.sessions,c.note,c.created_at,c.used_at,c.revoked,u.server_name AS used_by_name
    FROM codes c LEFT JOIN users u ON u.id=c.used_by ORDER BY c.id DESC LIMIT 500
    """)));

super.MapPost("/codes", (CodeCreateReq req, ClaimsPrincipal me) =>
{
    var sessions = Math.Clamp(req.Sessions, 1, 1000);
    var count = Math.Clamp(req.Count, 1, 50);
    var list = new List<string>();
    for (int i = 0; i < count; i++)
    {
        var code = Keys.Code();
        db.Exec("INSERT INTO codes(code,sessions,note,created_at) VALUES($code,$s,$n,$t)", new { code, s = sessions, n = (req.Note ?? "").Trim(), t = Db.Now() });
        list.Add(code);
    }
    Audit(Ctx(me), "super.codes.created", null, $"count={count};units={sessions}");
    return Results.Json(new { codes = list });
});

super.MapDelete("/codes/{id:long}", (long id, ClaimsPrincipal me) =>
{
    var changed = db.Exec("UPDATE codes SET revoked=1 WHERE id=$id AND used_by IS NULL", new { id });
    if (changed > 0) Audit(Ctx(me), "super.code.revoked", id.ToString());
    return changed > 0 ? Results.Ok() : Err(400, "Kullanılmış kod iptal edilemez.");
});

super.MapGet("/plans", () => Results.Json(db.Rows("SELECT * FROM plans ORDER BY sort, sessions")));

super.MapPost("/plans", (PlanReq req, ClaimsPrincipal me) =>
{
    if (req.Sessions is < 1 or > 1000) return Err(400, "Oturum sayısı 1-1000 olmalı.");
    var id = db.Insert("INSERT INTO plans(sessions,price,badge,sort,active) VALUES($s,$p,$b,$o,$a)",
        new { s = req.Sessions, p = Clean(req.Price, 40), b = Clean(req.Badge, 24), o = req.Sort, a = req.Active ? 1 : 0 });
    Audit(Ctx(me), "super.plan.created", id.ToString());
    return Results.Json(new { id });
});

super.MapPost("/plans/{id:long}", (long id, PlanReq req, ClaimsPrincipal me) =>
{
    if (req.Sessions is < 1 or > 1000) return Err(400, "Oturum sayısı 1-1000 olmalı.");
    var changed = db.Exec("UPDATE plans SET sessions=$s, price=$p, badge=$b, sort=$o, active=$a WHERE id=$id",
        new { s = req.Sessions, p = Clean(req.Price, 40), b = Clean(req.Badge, 24), o = req.Sort, a = req.Active ? 1 : 0, id });
    if (changed > 0) Audit(Ctx(me), "super.plan.updated", id.ToString());
    return changed > 0 ? Results.Ok() : Err(404, "Bulunamadı.");
});

super.MapDelete("/plans/{id:long}", (long id) => db.Exec("DELETE FROM plans WHERE id=$id", new { id }) > 0 ? Results.Ok() : Err(404, "Bulunamadı."));

super.MapGet("/settings", () => Results.Json(new { discord_url = db.Scalar("SELECT value FROM settings WHERE key='discord_url'") }));

super.MapPost("/settings", (SettingsReq req, ClaimsPrincipal me) =>
{
    var url = (req.DiscordUrl ?? "").Trim();
    if (url.Length > 0 && !Regex.IsMatch(url, @"^https://(discord\.gg|discord\.com|www\.discord\.com)/[\w/-]+$"))
        return Err(400, "Discord adresi https://discord.gg/... biçiminde olmalı.");
    db.Exec("INSERT INTO settings(key,value) VALUES('discord_url',$v) ON CONFLICT(key) DO UPDATE SET value=$v", new { v = url.Length == 0 ? null : url });
    Audit(Ctx(me), "super.settings.updated", "discord_url");
    return Results.Ok();
});

super.MapGet("/signatures", () => Results.Json(db.Rows("SELECT * FROM signatures ORDER BY id DESC")));

super.MapPost("/signatures", (SignatureReq req, ClaimsPrincipal me) =>
{
    var type = (req.Type ?? "").Trim().ToLowerInvariant();
    var sev = (req.Severity ?? "medium").Trim().ToLowerInvariant();
    var value = (req.Value ?? "").Trim();
    if (!sigTypes.Contains(type)) return Err(400, "Geçersiz imza tipi.");
    if (!severities.Contains(sev)) return Err(400, "Geçersiz önem seviyesi.");
    if (value.Length < 3 || value.Length > 200) return Err(400, "Değer 3-200 karakter olmalı.");
    if (type == "sha256" && !Regex.IsMatch(value, "^[0-9a-fA-F]{64}$")) return Err(400, "SHA-256 64 hex karakter olmalı.");
    if (type == "sha1" && !Regex.IsMatch(value, "^[0-9a-fA-F]{40}$")) return Err(400, "SHA-1 40 hex karakter olmalı.");
    if (type is "sha256" or "sha1") value = value.ToLowerInvariant();
    var id = db.Insert("INSERT INTO signatures(type,value,label,severity,enabled,created_at) VALUES($type,$value,$label,$sev,1,$t)",
        new { type, value, label = (req.Label ?? "").Trim(), sev, t = Db.Now() });
    Audit(Ctx(me), "super.signature.created", id.ToString(), type);
    var totalRules = db.Scalar("SELECT COUNT(*) FROM signatures WHERE enabled=1 AND owner_id IS NULL") ?? 0;
    db.Exec("INSERT INTO notifications(tag,title,body,created_at) VALUES('Sürüm','Yeni tarama kuralları yayınlandı',$body,$t)",
        new { body = $"Güncel aktif kural sayısı: {totalRules} kural", t = Db.Now() });
    NotifyAllTeams();
    return Results.Json(new { id });
});

super.MapPost("/signatures/{id:long}/toggle", (long id, ClaimsPrincipal me) =>
{
    var changed = db.Exec("UPDATE signatures SET enabled=1-enabled WHERE id=$id", new { id });
    if (changed > 0) Audit(Ctx(me), "super.signature.toggled", id.ToString());
    return changed > 0 ? Results.Ok() : Err(404, "Bulunamadı.");
});

super.MapDelete("/signatures/{id:long}", (long id, ClaimsPrincipal me) =>
{
    var changed = db.Exec("DELETE FROM signatures WHERE id=$id", new { id });
    if (changed > 0) Audit(Ctx(me), "super.signature.deleted", id.ToString());
    return changed > 0 ? Results.Ok() : Err(404, "Bulunamadı.");
});

super.MapPost("/notifications", (NotificationReq req, ClaimsPrincipal me) =>
{
    var title = Clean(req.Title, 140);
    if (string.IsNullOrWhiteSpace(title)) return Err(400, "Başlık gerekli.");
    var tag = Clean(req.Tag, 24) ?? "Sürüm";
    var body = Clean(req.Body, 500) ?? "";
    var id = db.Insert("INSERT INTO notifications(tag,title,body,created_at) VALUES($tag,$title,$body,$t)",
        new { tag, title, body, t = Db.Now() });
    Audit(Ctx(me), "super.notification.created", id.ToString(), title);
    NotifyAllTeams();
    return Results.Json(new { id });
});

super.MapDelete("/notifications/{id:long}", (long id, ClaimsPrincipal me) =>
{
    var changed = db.Exec("DELETE FROM notifications WHERE id=$id", new { id });
    if (changed > 0)
    {
        Audit(Ctx(me), "super.notification.deleted", id.ToString());
        NotifyAllTeams();
    }
    return changed > 0 ? Results.Ok() : Err(404, "Bulunamadı.");
});

static string? Clean(string? s, int max)
{
    var t = (s ?? "").Trim();
    return t.Length == 0 ? null : t.Length > max ? t[..max] : t;
}

static string? FormatPinPlayer(string? name, string? discordId)
{
    var hasName = !string.IsNullOrWhiteSpace(name);
    var hasId = !string.IsNullOrWhiteSpace(discordId);
    if (hasName && hasId) return $"{name} (`{discordId}`)";
    if (hasName) return name;
    if (hasId) return $"`{discordId}`";
    return null;
}

async Task<(DiscordUserInfo? user, string? error)> ResolveDiscordUserAsync(string? raw)
{
    var discordId = (raw ?? "").Trim();
    if (!Regex.IsMatch(discordId, "^[0-9]{15,22}$"))
        return (null, "Geçerli bir Discord ID gir (15-22 rakam).");

    if (discordUserCache.TryGetValue(discordId, out var cached) && cached.ExpiresAt > DateTime.UtcNow)
        return (cached.User, null);

    DiscordUserInfo? resolved = null;

    if (!string.IsNullOrWhiteSpace(opts.DiscordBotToken))
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://discord.com/api/v10/users/{discordId}");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bot", opts.DiscordBotToken.Trim());
            using var res = await http.SendAsync(req);
            if (res.IsSuccessStatusCode)
            {
                var node = JsonNode.Parse(await res.Content.ReadAsStringAsync());
                var username = Clean(node?["username"]?.ToString(), 64);
                var globalName = Clean(node?["global_name"]?.ToString(), 64);
                var avatarHash = node?["avatar"]?.ToString();
                if (!string.IsNullOrWhiteSpace(username))
                {
                    var display = globalName ?? username;
                    var avatarUrl = DiscordAvatarUrl(discordId, avatarHash) ?? DiscordDefaultAvatarUrl(discordId);
                    resolved = new DiscordUserInfo(discordId, username, globalName, display, avatarHash, avatarUrl);
                }
            }
        }
        catch { }
    }

    if (resolved == null)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://japi.rest/discord/v1/user/{discordId}");
            req.Headers.UserAgent.ParseAdd("NoveraScanner/1.0");
            using var res = await http.SendAsync(req);
            if (res.IsSuccessStatusCode)
            {
                var data = JsonNode.Parse(await res.Content.ReadAsStringAsync())?["data"];
                var username = Clean(data?["username"]?.ToString(), 64);
                var globalName = Clean(data?["global_name"]?.ToString(), 64);
                var avatarHash = data?["avatar"]?.ToString();
                var defaultAvatar = data?["defaultAvatarURL"]?.ToString();
                if (!string.IsNullOrWhiteSpace(username))
                {
                    var display = globalName ?? username;
                    var avatarUrl = DiscordAvatarUrl(discordId, avatarHash) ?? defaultAvatar ?? DiscordDefaultAvatarUrl(discordId);
                    resolved = new DiscordUserInfo(discordId, username, globalName, display, avatarHash, avatarUrl);
                }
            }
        }
        catch { }
    }

    if (resolved == null)
    {
        var existing = db.Row("SELECT discord_username, discord_avatar FROM users WHERE discord_id=$d AND NULLIF(discord_username,'') IS NOT NULL LIMIT 1", new { d = discordId });
        if (existing?["discord_username"] is string dn && !string.IsNullOrWhiteSpace(dn))
        {
            var ah = existing["discord_avatar"] as string;
            var avatarUrl = DiscordAvatarUrl(discordId, ah) ?? DiscordDefaultAvatarUrl(discordId);
            resolved = new DiscordUserInfo(discordId, dn, dn, dn, ah, avatarUrl);
        }
    }

    if (resolved == null)
        return (null, "Bu Discord ID için kullanıcı bilgisi bulunamadı.");

    discordUserCache[discordId] = (DateTime.UtcNow.AddMinutes(10), resolved);
    return (resolved, null);
}

async Task<JsonArray> ResolveSteamProfilesAsync(JsonArray rawIds)
{
    var apiKey = builder.Configuration["STEAM_WEB_API_KEY"]?.Trim();
    if (string.IsNullOrWhiteSpace(apiKey)) return [];

    var ids = rawIds.Select(value => value?.ToString() ?? "")
        .Where(value => Regex.IsMatch(value, "^7656119[0-9]{10}$"))
        .Distinct(StringComparer.Ordinal)
        .Take(25)
        .ToArray();
    if (ids.Length == 0) return [];

    try
    {
        var url = "https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?key=" +
            Uri.EscapeDataString(apiKey) + "&steamids=" + Uri.EscapeDataString(string.Join(",", ids));
        using var response = await http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return [];

        var rootNode = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        var players = rootNode?["response"]?["players"] as JsonArray;
        if (players == null) return [];

        var allowedIds = new HashSet<string>(ids, StringComparer.Ordinal);
        var profiles = new JsonArray();
        foreach (var player in players)
        {
            if (player is not JsonObject playerObject) continue;
            var steamId = playerObject["steamid"]?.ToString();
            if (steamId == null || !allowedIds.Contains(steamId)) continue;

            var avatarUrl = playerObject["avatarfull"]?.ToString() ?? playerObject["avatarmedium"]?.ToString() ?? playerObject["avatar"]?.ToString();
            if (Uri.TryCreate(avatarUrl, UriKind.Absolute, out var avatarUri) &&
                avatarUri.Scheme == Uri.UriSchemeHttps &&
                (avatarUri.Host.Equals("steamcdn-a.akamaihd.net", StringComparison.OrdinalIgnoreCase) ||
                 avatarUri.Host.Equals("steamstatic.com", StringComparison.OrdinalIgnoreCase) ||
                 avatarUri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase)))
            {
                avatarUrl = avatarUri.AbsoluteUri;
            }
            else avatarUrl = null;

            profiles.Add(new JsonObject
            {
                ["steamId"] = steamId,
                ["personaName"] = Clean(playerObject["personaname"]?.ToString(), 64),
                ["profileUrl"] = $"https://steamcommunity.com/profiles/{steamId}",
                ["avatarUrl"] = avatarUrl
            });
        }
        return profiles;
    }
    catch
    {
        // Optional public profile lookup must never prevent a signed scan report from being saved.
        return [];
    }
}

async Task<(string? name, string? iconUrl, string? inviteUrl, string? error)> ResolveDiscordInviteAsync(string? raw)
{
    var text = (raw ?? "").Trim();
    if (string.IsNullOrEmpty(text)) return (null, null, null, "Discord sunucu davet bağlantısı gir.");
    var m = Regex.Match(text, @"(?:https?://)?(?:www\.)?(?:discord\.gg|discord(?:app)?\.com/invite)/([A-Za-z0-9-]+)", RegexOptions.IgnoreCase);
    var code = m.Success ? m.Groups[1].Value : (Regex.IsMatch(text, @"^[A-Za-z0-9-]{2,32}$") ? text : "");
    if (string.IsNullOrEmpty(code)) return (null, null, null, "Geçerli bir Discord davet adresi gir (örn. https://discord.gg/...).");
    try
    {
        using var res = await http.GetAsync($"https://discord.com/api/v10/invites/{Uri.EscapeDataString(code)}?with_counts=true");
        if (!res.IsSuccessStatusCode) return (null, null, null, "Discord sunucu daveti geçersiz veya süresi dolmuş.");
        var node = JsonNode.Parse(await res.Content.ReadAsStringAsync());
        var guild = node?["guild"];
        var guildName = Clean(guild?["name"]?.ToString(), 64);
        var guildId = guild?["id"]?.ToString();
        var iconHash = guild?["icon"]?.ToString();
        if (string.IsNullOrWhiteSpace(guildName)) return (null, null, null, "Bu davetten sunucu adı alınamadı.");
        var iconUrl = !string.IsNullOrWhiteSpace(guildId) && !string.IsNullOrWhiteSpace(iconHash)
            ? $"https://cdn.discordapp.com/icons/{guildId}/{iconHash}.png?size=64"
            : null;
        return (guildName, iconUrl, $"https://discord.gg/{code}", null);
    }
    catch
    {
        return (null, null, null, "Discord sunucu bilgisi alınamadı, biraz sonra tekrar dene.");
    }
}

_ = Task.Run(async () =>
{
    using var monitorTimer = new PeriodicTimer(TimeSpan.FromSeconds(15));
    var nextRetentionRun = DateTime.MinValue;
    try
    {
        while (await monitorTimer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
        {
            try { CheckAbortedScans(); }
            catch (Exception ex) { app.Logger.LogWarning(ex, "Yarıda kesilen tarama kontrolü başarısız."); }

            if (DateTime.UtcNow < nextRetentionRun) continue;
            try
            {
                var now = DateTime.UtcNow;
                var removed = db.PurgeExpiredScanData(now.AddDays(-30));
                var cloudReports = await db.FlushPendingReportDeletesAsync(app.Lifetime.ApplicationStopping);
                if (removed > 0 || cloudReports > 0)
                    app.Logger.LogInformation("30 günlük saklama süresi dolan kayıtlar temizlendi: {RemovedRows} satır, {CloudReports} bulut raporu.", removed, cloudReports);
                nextRetentionRun = now.AddHours(24);
            }
            catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "30 günlük tarama raporu temizliği başarısız; 5 dakika sonra yeniden denenecek.");
                nextRetentionRun = DateTime.UtcNow.AddMinutes(5);
            }
        }
    }
    catch (OperationCanceledException) { }
});

app.Run();

record PinReq(string? Label = null, string? DiscordId = null);
record ShopierActivationReq(string? OrderId, string? Email, string? ProductId, string? DiscordId, string? ServerInvite);
record WidgetLookupReq(string? Token, string? Query);
record DiscordUserInfo(string Id, string Username, string? GlobalName, string DisplayName, string? AvatarHash, string AvatarUrl);
record DownloadReq(string? Pin);
record DecisionReq(string? Decision, string? Note);
record MemberReq(string? DiscordId, string? Role);
record MemberUpdateReq(string? Role, bool? Disabled);
record BrandingReq(string? BrandName, string? BrandColor, string? ScanLang, string? WebhookUrl, string? Logo, bool RemoveLogo, string? BrandTag, string? Warning, string? PinTitle, string? PinDesc, string? PinButton, string? LoadTitle, string? ScanTitle, string? DoneTitle, string? DoneDesc, string? Background, bool RemoveBackground, double BgOpacity, int BgBlur);
record CodeReq(string? Code);
record ProgressReq(int Percent, string? Stage);
record LookupSharingReq(bool Enabled);
record CreateUserReq(string? DiscordId, string? ServerName, string? InviteUrl = null, int Credits = 0);
record UpdateUserReq(bool? Disabled, int? AddCredits, string? DiscordId);
record SubscriptionReq(int Days = 0, bool Unlimited = false, bool Revoke = false, string? Plan = null, int? MaxMembers = null);
record CodeCreateReq(int Sessions, int Count, string? Note);
record PlanReq(int Sessions, string? Price, string? Badge, int Sort, bool Active);
record SettingsReq(string? DiscordUrl);
record AccountSettingsReq(string? WebhookUrl);
record SignatureReq(string? Type, string? Value, string? Label, string? Severity);
record CustomStringsReq(string? Type, string? Value, string? Label, string? Severity);
record BulkStringsReq(string? Lines);
record VirusTotalReq(string? ApiKey);
record NotificationReq(string? Tag, string? Title, string? Body);
