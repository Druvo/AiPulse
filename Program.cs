using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using AiPulse.Components;
using AiPulse.Models;
using AiPulse.Services;
using AiPulse.Services.Ai;
using AspNet.Security.OAuth.GitHub;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        // A phone that sleeps for a few minutes or switches from Wi-Fi to mobile data loses its connection; keeping the page's
        // server-side state for ten minutes (default: three) lets it pick up exactly where it was instead of needing a reload.
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(10);
        options.DisconnectedCircuitMaxRetained = 200;
    });

// JSON REST API for the Android/iOS app (Controllers/Api/*) - separate from the server-rendered Razor
// pages above, which the app can't use (no SignalR circuit on a phone).
builder.Services.AddControllers();

// HttpClient used for feed fetching. A real User-Agent stops some hosts (Reddit etc.) from blocking us.
builder.Services.AddHttpClient("feeds", c =>
{
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("AiPulse/1.0 (+https://localhost; personal AI news dashboard)");
    c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/rss+xml"));
    c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml"));
    c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
})
// Feed URLs, article links and webhook URLs are user-supplied, so this client must not be usable to reach loopback, the LAN or
// cloud metadata endpoints (SSRF). Self-hosters who deliberately read feeds from their own network can set
// Security:AllowPrivateFeedHosts=true.
.ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<IConfiguration>().GetValue<bool>("Security:AllowPrivateFeedHosts")
    ? new SocketsHttpHandler()
    : new SocketsHttpHandler { ConnectCallback = AiPulse.Services.Security.SsrfGuard.ConnectAsync });

// HttpClient for the Explore page's live lookups (Hugging Face trending, GitHub search/API, and the
// scraped github.com/trending pages - hence both JSON and HTML in Accept). GitHub's API requires a
// User-Agent on every request or it responds 403.
builder.Services.AddHttpClient("explore", c =>
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("AiPulse/1.0 (+https://localhost; personal AI news dashboard)");
    c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html", 0.9));
});

// HttpClient for talking to a locally-running Ollama instance (see OllamaService). No fixed short
// timeout here - pulling a model can legitimately take many minutes; individual calls set their own.
builder.Services.AddHttpClient("ollama", c =>
{
    c.Timeout = TimeSpan.FromMinutes(30);
});

// Sources are dynamically managed (add/edit/remove from the Sources page) and persisted in SQLite.
// A factory (not a plain DbContext) because KnowledgeBaseService is a singleton, and DbContext instances
// must be short-lived/scoped-per-operation - see KnowledgeBaseService for how it's used.
var dbPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "aipulse.db");
Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
builder.Services.AddDbContextFactory<AiPulseDbContext>(options => options.UseSqlite($"Data Source={dbPath}"));

// Data Protection keys persisted to App_Data (the same volume the SQLite DB lives on) rather than the
// OS-default location - without this, a container recreate (Docker) or a machine move rotates the key
// ring, and every OAuth ClientSecret encrypted with the old key becomes permanently undecryptable.
builder.Services.AddDataProtection()
    .SetApplicationName("AiPulse")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "dp-keys")));

// Core app services.
builder.Services.AddSingleton<KnowledgeBaseService>();
builder.Services.AddSingleton<FeedAggregatorService>();
// Scoped (one instance per signed-in circuit) - these resolve the current user via AuthenticationStateProvider.
builder.Services.AddScoped<ReadingStateService>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddSingleton<FeedHistoryService>();
builder.Services.AddSingleton<SiteStatsService>();
builder.Services.AddSingleton<UserService>();
builder.Services.AddSingleton<NotificationService>();
builder.Services.AddScoped<ObsidianExportService>();
builder.Services.AddSingleton<HuggingFaceService>();
builder.Services.AddSingleton<TrendingRepoHistoryService>();
builder.Services.AddSingleton<GitHubTrendingService>();
builder.Services.AddSingleton<OllamaService>();
builder.Services.AddSingleton<SystemInfoService>();
builder.Services.AddSingleton<ModelUsageService>();
builder.Services.AddScoped<ChatHistoryService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<OpmlService>();
builder.Services.AddSingleton<ReadItLaterImportService>();
builder.Services.AddSingleton<SourceHealthService>();
builder.Services.AddSingleton<ContentExtractorService>();
builder.Services.AddSingleton<FeedDiscoveryService>();
builder.Services.AddSingleton<FaviconService>();
builder.Services.AddSingleton<FollowService>();
builder.Services.AddSingleton<CommentService>();
builder.Services.AddSingleton<ProfileService>();
builder.Services.AddSingleton<MobileReadingStore>();
builder.Services.AddSingleton<PackService>(); // content packs: which topic bundles (feeds, glossary, tools, learning path) are on
builder.Services.AddSingleton<SiteProfileService>(); // the site's name, tagline and topic (admin-editable in Settings)
builder.Services.AddSingleton<AppDownloads>(); // the Android APK offered on /app (files live in App_Data/downloads)
builder.Services.AddHttpContextAccessor();
builder.Services.AddOpsConsole();

// "Ask AiPulse": grounded Q&A over the knowledge base and news, with pluggable language-model providers.
builder.Services.AddAiAssistant(builder.Configuration);

// WebSub (PubSubHubbub): subscribe to feeds that push updates instead of polling. Inert unless
// WebSub:PublicBaseUrl is configured - a hub can't call back to "localhost".
builder.Services.Configure<WebSubOptions>(builder.Configuration.GetSection("WebSub"));
builder.Services.AddSingleton<WebSubService>();
builder.Services.AddSingleton<WebhookService>();
builder.Services.AddSingleton<FeverApiService>();
builder.Services.AddSingleton<FreeApiDiscoveryService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FreeApiDiscoveryService>());

// Background watcher that raises desktop notifications for big releases & watchlist hits.
builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection("Notifications"));
builder.Services.AddHostedService<FeedWatcherService>();
AiPulse.Services.Productivity.ProductivityExtensions.AddProductivityFeatures(builder);


// Email hook: standalone by default. Password-reset links always work (shown in the server log, or
// via Users.razor's admin "Generate reset link" button) - only real delivery needs Smtp:Host configured.
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
if (string.IsNullOrWhiteSpace(builder.Configuration["Smtp:Host"]))
    builder.Services.AddSingleton<IEmailSender, NullEmailSender>();
else
    builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();

// --- Authentication (cookie based, single configured user) ---
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));

// Bearer tokens for the Android/iOS app - it has no browser to hold AiPulse's cookie, so it logs in once
// (Controllers/Api/AuthController) and attaches the resulting JWT as "Authorization: Bearer <token>" on
// every later request instead.
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
// The signing key is never taken from a value in the repository: a configured real secret wins, otherwise a random key is created once
// in App_Data/jwt.key (see JwtSigningKey).
var jwtSigningKey = JwtSigningKey.Resolve(builder.Configuration["Jwt:Secret"], Path.Combine(builder.Environment.ContentRootPath, "App_Data", "jwt.key"));
builder.Services.AddSingleton(jwtSigningKey);

// Google/GitHub sign-in: credentials are admin-configurable at runtime (Settings.razor), stored in the
// DB rather than appsettings.json - see OAuthSettingsService for why the handlers below are always
// registered even when neither provider is configured yet.
builder.Services.AddSingleton<OAuthSettingsService>();
builder.Services.AddSingleton<ExternalAuthService>();
// Optional Clerk sign-in (admin switch in Settings). Tokens are verified against the instance's public keys - no secret key is stored.
builder.Services.AddHttpClient("clerk", c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton(sp =>
{
    var http = sp.GetRequiredService<IHttpClientFactory>();
    return new ClerkTokenValidator((url, ct) => http.CreateClient("clerk").GetStringAsync(url, ct));
});
builder.Services.AddSingleton<ClerkAuthService>();
// Registered under IConfigureOptions<T> (the base interface), not IConfigureNamedOptions<T> directly -
// OptionsFactory<T> only resolves IEnumerable<IConfigureOptions<T>> from DI and checks "is
// IConfigureNamedOptions<T>" on each entry itself; registering under the derived interface means DI never
// surfaces it there and the configurator silently never runs.
builder.Services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<GoogleOptions>, GoogleOptionsConfigurator>();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<GitHubAuthenticationOptions>, GitHubOptionsConfigurator>();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<FacebookOptions>, FacebookOptionsConfigurator>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/auth/logout";
        options.AccessDeniedPath = "/access-denied";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Cookie.Name = "AiPulse.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;

        // Session-invalidation check: an admin's "Force logout," a password reset, or a Disable action all
        // bump AppUser.SecurityStamp. This compares that against the stamp baked into the session's own
        // claim on each request, so those actions actually take effect instead of just blocking future
        // logins. Throttled to once/minute per request (not exactly per-request) since it's a DB read -
        // costs nothing on Blazor Server's DB-free static asset/SignalR traffic, negligible on real navigation.
        options.Events.OnValidatePrincipal = async context =>
        {
            var lastCheckedRaw = context.Properties.Items.TryGetValue("stamp_checked", out var raw) ? raw : null;
            if (lastCheckedRaw is not null && DateTimeOffset.TryParse(lastCheckedRaw, out var lastChecked)
                && DateTimeOffset.UtcNow - lastChecked < TimeSpan.FromMinutes(1))
                return;

            var userIdClaim = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var stampClaim = context.Principal?.FindFirst("security_stamp")?.Value;
            if (userIdClaim is null || !int.TryParse(userIdClaim, out var userId))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var users = context.HttpContext.RequestServices.GetRequiredService<UserService>();
            var user = await users.GetByIdAsync(userId);
            if (user is null || user.Status != AiPulse.Models.UserStatuses.Approved || user.SecurityStamp != stampClaim)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            context.Properties.Items["stamp_checked"] = DateTimeOffset.UtcNow.ToString("o");
            context.ShouldRenew = true;
        };
    })
    .AddGoogle(options =>
    {
        // ClientId/ClientSecret come from GoogleOptionsConfigurator (DB-backed), not set here.
        options.CallbackPath = "/signin-google";
        options.Events.OnTicketReceived = ctx => HandleExternalTicketReceivedAsync(ctx, OAuthProviders.Google);
    })
    .AddGitHub(options =>
    {
        // ClientId/ClientSecret come from GitHubOptionsConfigurator (DB-backed), not set here.
        options.CallbackPath = "/signin-github";
        options.Scope.Add("user:email"); // GitHub omits email from the base profile unless requested
        options.Events.OnTicketReceived = ctx => HandleExternalTicketReceivedAsync(ctx, OAuthProviders.GitHub);
    })
    .AddFacebook(options =>
    {
        // AppId/AppSecret come from FacebookOptionsConfigurator (DB-backed), not set here.
        options.CallbackPath = "/signin-facebook";
        options.Scope.Add("email");
        options.Fields.Add("email");
        options.Events.OnTicketReceived = ctx => HandleExternalTicketReceivedAsync(ctx, OAuthProviders.Facebook);
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        // Registered as an additional scheme (the default stays Cookie, for the Razor pages above) - API
        // controllers opt into it explicitly via [Authorize(AuthenticationSchemes = "Bearer")], so a
        // missing/expired mobile token never gets redirected to /login like a browser session would.
        var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Issuer,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(jwtSigningKey.Bytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2)
        };
        // A bearer token outlives a password change, "sign out everywhere" and an admin disabling the account unless it is checked
        // against the account on every use: same rule the browser cookie follows (see OnValidatePrincipal above).
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var idClaim = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                var stampClaim = context.Principal?.FindFirst("security_stamp")?.Value;
                var users = context.HttpContext.RequestServices.GetRequiredService<UserService>();
                var user = int.TryParse(idClaim, out var userId) ? await users.GetByIdAsync(userId) : null;
                if (user is null || user.Status != AiPulse.Models.UserStatuses.Approved || user.SecurityStamp != stampClaim)
                    context.Fail("The account changed or was disabled; sign in again.");
            }
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddSecurityHardening(builder.Configuration); // 2FA sign-in guard, security headers + report-only CSP, rate limits (Services/Security)

// Shared by both providers' OnTicketReceived above: resolve/create the local AppUser (ExternalAuthService),
// then replace the provider's own principal with AiPulse's own 4-claim shape (same one Login.razor's
// SignIn builds) before letting the framework's default post-TicketReceived flow sign in under the
// cookie scheme and redirect to whatever RedirectUri the /auth/external/{provider} endpoint set below.
async Task HandleExternalTicketReceivedAsync(TicketReceivedContext ctx, string provider)
{
    var externalAuth = ctx.HttpContext.RequestServices.GetRequiredService<ExternalAuthService>();
    // Facebook may hand back an address the person never confirmed to us, so it is never used to attach a sign-in to an existing account
    // or to grant a role (emailVerified: false). Google's addresses are verified; GitHub keeps its long-standing behaviour.
    var (result, user) = await externalAuth.CompleteAsync(provider, ctx.Principal!, provider == OAuthProviders.Facebook ? false : null);

    if (result != ExternalLoginResult.Success || user is null)
    {
        ctx.HandleResponse();
        var reason = result == ExternalLoginResult.PendingApproval ? "pending" : "disabled";
        ctx.Response.Redirect($"/login?error={reason}");
        return;
    }

    var claims = AiPulse.Services.Security.TwoFactorLoginFlow.BuildClaims(user);
    ctx.Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
}
builder.Services.AddCascadingAuthenticationState();

// A reverse proxy or uptime monitor pings this to know the process is alive AND the DB is actually
// reachable, not just that Kestrel is accepting connections.
builder.Services.AddHealthChecks()
    .AddCheck<DbHealthCheck>("sqlite");

var app = builder.Build();

// Configure the HTTP request pipeline.

// TLS termination is expected to happen at a reverse proxy (Nginx/Caddy) in front of this app, not in
// Kestrel itself - standard for the Docker/VPS deploy this app targets. Without this, Kestrel only ever
// sees the plain-HTTP hop from the proxy, so UseHttpsRedirection() redirect-loops, secure-cookie logic
// misfires, and any code reading Request.Scheme (e.g. the OAuth callback, /sitemap.xml) thinks the site
// is HTTP even when the visitor is on HTTPS. KnownNetworks/KnownProxies are cleared because the proxy
// hop's source IP isn't a fixed, known value in every deployment topology (e.g. proxy and app in
// separate Docker containers) - safe as long as the app's own port is never exposed directly to the
// public internet, only reachable through the proxy (bind to localhost, or firewall it).
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeadersOptions.KnownNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// Force revalidation on every request for our own static assets (app.css, notify.js, icons) instead of
// letting the browser cache them heuristically - without this, editing app.css/notify.js during
// development (or after a self-hoster pulls an update) can silently keep serving stale JS/CSS from the
// browser's disk cache indefinitely, since ASP.NET Core's static file middleware sends no Cache-Control
// header by default. Revalidation is cheap (a 304 when unchanged) and guarantees correctness.
// The install manifest carries the site's name, so it is generated from the static template (wwwroot/manifest.webmanifest) at request time.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase))
    {
        var site = context.RequestServices.GetRequiredService<SiteProfileService>();
        var template = app.Environment.WebRootFileProvider.GetFileInfo("manifest.webmanifest");
        if (template.Exists)
        {
            using var reader = new StreamReader(template.CreateReadStream());
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(await reader.ReadToEndAsync())!.AsObject();
            manifest["name"] = site.Name;
            manifest["short_name"] = site.Name.Length <= 12 ? site.Name : site.Name[..12].TrimEnd();
            manifest["description"] = site.Tagline;
            context.Response.ContentType = "application/manifest+json";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.WriteAsync(manifest.ToJsonString());
            return;
        }
    }
    await next();
});

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache"
});
app.UseAntiforgery();

app.UseAuthentication();
app.UseAuthorization();

// An account still using the random bootstrap password (printed once in the log) must set its own before doing anything else:
// full page loads go to Settings until it is changed. Only navigations are redirected - the Blazor circuit, static files, the API and
// sign-out are left alone so the Settings page itself (and signing out) keeps working.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    if (HttpMethods.IsGet(ctx.Request.Method)
        && ctx.User.Identity?.IsAuthenticated == true
        && !path.StartsWithSegments("/settings") && !path.StartsWithSegments("/logout") && !path.StartsWithSegments("/_blazor")
        && !path.StartsWithSegments("/_framework") && !path.StartsWithSegments("/_content") && !path.StartsWithSegments("/api")
        && !path.StartsWithSegments("/health") && !path.Value!.Contains('.')
        && int.TryParse(ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var uid)
        && await ctx.RequestServices.GetRequiredService<UserService>().MustChangePasswordAsync(uid))
    {
        ctx.Response.Redirect("/settings?section=security&mustchange=1");
        return;
    }
    await next();
});

// Unauthenticated on purpose - a reverse proxy or uptime monitor hits this without a session.
app.MapHealthChecks("/health");
app.MapOpsEndpoints();

// Sign out and return to the login page.
app.MapPost("/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

// Kicks off a Google/GitHub sign-in. A minimal-API endpoint rather than something Login.razor calls
// directly - Blazor Interactive Server components run over SignalR and can't issue a Challenge result themselves.
app.MapGet("/auth/external/{provider}", async (string provider, OAuthSettingsService oauthSettings, string? returnUrl) =>
{
    var scheme = provider.ToLowerInvariant() switch
    {
        "google" => OAuthProviders.Google,
        "github" => OAuthProviders.GitHub,
        "facebook" => OAuthProviders.Facebook,
        _ => null
    };
    if (scheme is null) return Results.NotFound();
    if (!await oauthSettings.IsUsableAsync(scheme)) return Results.Redirect("/login");

    var safeReturnUrl = AiPulse.Services.Security.LocalUrl.Sanitize(returnUrl) ?? "/dashboard";
    return Results.Challenge(new AuthenticationProperties { RedirectUri = safeReturnUrl }, [scheme]);
});

// Second half of "Sign in with Clerk": the login page's script (js/clerk-login.js) lets Clerk's own component do the sign-in/verification,
// then posts the session token here. We verify it, find or create the local account (admin approval and roles still apply), and issue
// the normal AiPulse cookie. JSON-only on purpose: a cross-site form cannot send application/json, so a hostile page cannot sign a visitor
// in as someone else's Clerk user.
app.MapPost("/auth/clerk/session", async (ClerkSessionRequest body, HttpContext http, ClerkAuthService clerk) =>
{
    var origin = $"{http.Request.Scheme}://{http.Request.Host}";
    var (result, user, error) = await clerk.SignInAsync(body.Token, origin, http.RequestAborted);

    if (result == ExternalLoginResult.PendingApproval) return Results.Json(new { redirect = "/login?error=pending" });
    if (user is null || result != ExternalLoginResult.Success)
        return Results.Json(new { error = error ?? "Sign-in was not accepted." }, statusCode: error is null ? 403 : 401);

    var claims = AiPulse.Services.Security.TwoFactorLoginFlow.BuildClaims(user);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = body.Remember });

    var returnUrl = AiPulse.Services.Security.LocalUrl.Sanitize(body.ReturnUrl) ?? "/dashboard";
    return Results.Json(new { redirect = returnUrl });
});

// sitemap.xml and robots.txt are generated at request time from the request's own Host header, not static files - AiPulse is
// self-hosted with no fixed domain, so a committed copy would bake one deployment's URL (e.g. the maintainer's own demo
// instance) into every other self-hoster's repo. Both are built from PublicSite, the same list the public menus use.
app.MapGet("/sitemap.xml", (HttpRequest request, FeedHistoryService history) =>
{
    var now = DateTimeOffset.UtcNow;
    var topics = PublicFeeds.Topics(history.Items, now.AddDays(-30), take: 30).Select(t => PublicFeeds.TagPath(t.Tag));
    return Results.Text(PublicSite.Sitemap($"{request.Scheme}://{request.Host}", topics), "application/xml");
});

// Public Atom feed of the latest deduplicated headlines (optionally one topic: /feed.xml?tag=agents), so the news can be followed from
// any feed reader without an account. Release notes stay out; they have their own page.
app.MapGet("/feed.xml", (HttpRequest request, FeedHistoryService history, SiteProfileService site, string? tag) =>
{
    var now = DateTimeOffset.UtcNow;
    var origin = $"{request.Scheme}://{request.Host}";
    var wanted = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
    var items = wanted is null ? history.Items.Where(PublicFeeds.IsHeadline).Take(PublicFeeds.FeedLimit).ToList() : PublicFeeds.ForTag(history.Items, wanted, PublicFeeds.FeedLimit).ToList();
    var self = wanted is null ? "/feed.xml" : "/feed.xml?tag=" + Uri.EscapeDataString(wanted);
    var title = wanted is null ? site.FeedTitle : $"{site.Name} - {wanted}";
    return Results.Text(PublicFeeds.Atom(items, origin, title, self, now), "application/atom+xml; charset=utf-8");
});

app.MapGet("/robots.txt", (HttpRequest request) =>
    Results.Text(PublicSite.Robots($"{request.Scheme}://{request.Host}"), "text/plain"));

// Dev-only helper: generate a PBKDF2 hash to paste into appsettings ("Auth:PasswordHash").
if (app.Environment.IsDevelopment())
{
    app.MapGet("/auth/hash", (string password) => Results.Text(PasswordHasher.Hash(password)));

}

// Backup/restore App_Data (sources, bookmarks, chat history, feed history) as a single zip.
app.MapGet("/backup/download", (BackupService backup) =>
{
    // Built in a self-deleting temp file and streamed from disk, so a large App_Data is never held in memory (and the response
    // stream, which forbids synchronous writes, is only ever read into).
    var tmp = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
    try
    {
        backup.WriteBackupZip(tmp);
        tmp.Position = 0;
    }
    catch
    {
        tmp.Dispose();
        throw;
    }
    return Results.File(tmp, "application/zip", $"aipulse-backup-{DateTime.Now:yyyy-MM-dd}.zip");
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/backup/restore", async (HttpRequest request, BackupService backup) =>
{
    if (!request.HasFormContentType) return Results.BadRequest("Expected multipart form data.");
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    if (file is null) return Results.BadRequest("No file uploaded.");

    await using var stream = file.OpenReadStream();
    try { await backup.RestoreFromZipAsync(stream); }
    catch (InvalidDataException ex) { return Results.BadRequest(ex.Message); } // unsafe entry path or not a valid zip
    return Results.Redirect("/settings?restored=true");
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

// Per-source favicon, fetched and cached by AiPulse itself (never a third-party favicon CDN - see
// FaviconService for why). Anonymous, since News/Explore/Glossary/Tools are public pages whose cards
// need this too - but NOT a general-purpose open proxy: {host} must belong to a currently configured
// source, so an anonymous caller can't use this endpoint to make the server fetch/probe an arbitrary
// (e.g. internal-network) host. Uri.CheckHostName still runs first as a cheap format guard.
app.MapGet("/favicon-proxy/{host}", async (string host, HttpContext http, FaviconService favicons, KnowledgeBaseService kb) =>
{
    if (Uri.CheckHostName(host) is UriHostNameType.Unknown or UriHostNameType.Basic)
        return Results.BadRequest();

    if (!kb.IsConfiguredSourceHost(host))
        return Results.NotFound();

    var favicon = await favicons.GetFaviconAsync(host);
    if (favicon is null)
    {
        // A configured source whose site simply has no favicon (e.g. mastodon.social) - let the browser remember that for a while instead of re-asking on every page load.
        http.Response.Headers.CacheControl = "public, max-age=3600";
        return Results.NotFound();
    }

    // Without this the browser re-requests every favicon on every page load, for bytes that only change if the site redesigns.
    http.Response.Headers.CacheControl = "public, max-age=86400";
    return Results.File(favicon.Value.Bytes, favicon.Value.ContentType);
});

// Bulk import/export of sources via OPML - the standard RSS-reader interchange format.
app.MapGet("/opml/export", (OpmlService opml) =>
    Results.Text(opml.ExportOpml(), "text/x-opml", Encoding.UTF8))
    .RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/opml/import", async (HttpRequest request, OpmlService opml) =>
{
    if (!request.HasFormContentType) return Results.BadRequest("Expected multipart form data.");
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    if (file is null) return Results.BadRequest("No file uploaded.");

    await using var stream = file.OpenReadStream();
    var (added, skipped, unreachable) = await opml.ImportOpmlAsync(stream);
    return Results.Redirect($"/sources?opmlAdded={added}&opmlSkipped={skipped}&opmlUnreachable={unreachable}");
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

// WebSub callback: hubs are anonymous external servers, so these two endpoints are deliberately
// unauthenticated. Correctness/security instead comes from (a) matching hub.topic against what we
// actually subscribed to on the GET verification handshake, and (b) requiring a valid HMAC signature
// (computed from a per-subscription secret only we and the hub know) on every POST content push.
app.MapGet("/websub/callback/{sourceId:int}", async (int sourceId, HttpRequest request, WebSubService webSub) =>
{
    var mode = request.Query["hub.mode"].ToString();
    var topic = request.Query["hub.topic"].ToString();
    var challenge = request.Query["hub.challenge"].ToString();
    int? lease = int.TryParse(request.Query["hub.lease_seconds"], out var l) ? l : null;

    var echoed = await webSub.HandleVerificationAsync(sourceId, mode, topic, challenge, lease);
    return echoed is null ? Results.NotFound() : Results.Text(echoed, "text/plain");
});

app.MapPost("/websub/callback/{sourceId:int}", async (int sourceId, HttpRequest request, WebSubService webSub, KnowledgeBaseService kb, FeedAggregatorService feeds, FeedHistoryService history) =>
{
    using var ms = new MemoryStream();
    await request.Body.CopyToAsync(ms);
    var bodyBytes = ms.ToArray();

    var signature = request.Headers["X-Hub-Signature"].FirstOrDefault() ?? request.Headers["X-Hub-Signature-256"].FirstOrDefault();
    if (!await webSub.VerifyPushSignatureAsync(sourceId, bodyBytes, signature))
        return Results.Unauthorized();

    var source = kb.SourceRecords.FirstOrDefault(s => s.Id == sourceId)?.ToFeedSource();
    if (source is null) return Results.NotFound();

    var xml = Encoding.UTF8.GetString(bodyBytes);
    var pushedItems = await feeds.MergePushedContentAsync(source, xml);
    history.Record(pushedItems);
    return Results.Ok();
});

// Fever API - lets mobile RSS clients (Reeder, ReadKit, Fiery Feeds, etc.) read AiPulse's feed. Unauthenticated
// at the ASP.NET Core level like the WebSub callback (mobile apps don't send our login cookie); auth is the
// protocol's own api_key, checked per-user inside FeverApiService. Force feed refresh isn't triggered here -
// it reads whatever FeedHistoryService already has, which the background watcher keeps current.
app.MapMethods("/fever/", new[] { "GET", "POST" }, async (HttpRequest request, FeverApiService fever) =>
{
    IFormCollection? form = request.HasFormContentType ? await request.ReadFormAsync() : null;
    var apiKey = form?["api_key"].FirstOrDefault() ?? request.Query["api_key"].FirstOrDefault();
    var userKey = fever.Authenticate(apiKey);

    var response = await fever.BuildResponseAsync(userKey, request.Query, form);
    return Results.Json(response);
});

// Quick capture: a bookmarklet dragged from Settings saves the current page to the Reading List from the page
// itself, no need to open AiPulse first. Anonymous at the ASP.NET Core level like Fever/WebSub above (a
// bookmarklet runs on an arbitrary third-party page, so it can't send our login cookie) - auth is the capture
// key in the query string, the same trust model as a password-reset link. Opens as a popup (window.open from the
// bookmarklet), so the response is a tiny self-closing HTML page rather than JSON.
app.MapGet("/capture", (HttpRequest request, IWebHostEnvironment env, SiteProfileService site) =>
{
    var key = request.Query["key"].ToString();
    var url = request.Query["url"].ToString();
    var title = request.Query["title"].ToString();

    var userKey = ReadingStateService.FindUserKeyByCaptureKey(env, key);
    string message;
    if (userKey is null)
        message = "This capture link is not valid any more. Set it up again in Settings.";
    else if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        message = "That doesn't look like a web page link.";
    else
        message = ReadingStateService.AddExternalBookmarkForUserKey(env, userKey, string.IsNullOrWhiteSpace(title) ? uri.ToString() : title, uri.ToString())
            ? "Saved to your Reading List."
            : "Already in your Reading List.";

    var html = $$"""
        <!doctype html><html><head><meta charset="utf-8"><title>{{site.Name}} capture</title>
        <meta name="robots" content="noindex, nofollow">
        <style>body{font:15px system-ui,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;background:#111;color:#eee;text-align:center;padding:0 16px}</style>
        </head><body><div><p>{{System.Net.WebUtility.HtmlEncode(message)}}</p><p><button onclick="window.close()" style="padding:6px 14px">Close</button></p></div>
        <script>setTimeout(function(){window.close();}, 2000);</script></body></html>
        """;
    return Results.Content(html, "text/html");
});

app.MapPublicApi(); // read-only JSON API under /api/v1 (Services/Api, docs at /developers)
AiPulse.Services.Productivity.ProductivityExtensions.MapProductivityEndpoints(app);
app.MapControllers(); // JSON API for the Android/iOS app (Controllers/Api, under /api/mobile/v1)

// The Android app, served straight from this site. Public on purpose (it is how a visitor gets the app); the file is only offered
// when the build's checksum matches (AppDownloads), and Range support lets a flaky phone connection resume the download.
app.MapGet("/download/android", (AppDownloads downloads, HttpContext http) =>
{
    var info = downloads.Android();
    if (info is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "public, max-age=300";
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    return Results.File(info.FilePath, "application/vnd.android.package-archive", $"AiPulse-{info.Version}.apk", enableRangeProcessing: true);
});
app.MapGet("/download/android.json", (AppDownloads downloads) =>
    downloads.Android() is { } info
        ? Results.Json(new { version = info.Version, versionCode = info.VersionCode, size = info.Size, sha256 = info.Sha256, url = "/download/android" })
        : Results.NotFound());

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Ensure the sources DB exists and is seeded from Data/sources.json on first run.
using (var scope = app.Services.CreateScope())
{
    // Schema first: apply EF Core migrations (creating the database, or adopting one built by the older hand-written DDL).
    await using (var mainDb = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AiPulseDbContext>>().CreateDbContextAsync())
        await AiPulse.Services.Data.SchemaMigrator.EnsureAsync(mainDb);
    await using (var productivityDb = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AiPulse.Services.Productivity.ProductivityDbContext>>().CreateDbContextAsync())
        await AiPulse.Services.Data.SchemaMigrator.EnsureAsync(productivityDb);

    var kb = scope.ServiceProvider.GetRequiredService<KnowledgeBaseService>();
    await kb.InitializeSourcesAsync();
    await kb.InitializeFreeApisAsync();

    var authOptions = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AuthOptions>>().Value;
    await scope.ServiceProvider.GetRequiredService<UserService>().EnsureSchemaAndBootstrapAsync();

    // Upgrade path: move pre-multi-user reading-state.json into the bootstrapped Admin's per-user folder.
    ReadingStateService.MigrateLegacyStateFile(app.Environment, authOptions.Username);

    // One-time repair for items/bookmarks recorded before the "(untitled)" fix - no-op on subsequent runs.
    var history = scope.ServiceProvider.GetRequiredService<FeedHistoryService>();
    // Posts from hashtag timelines (Mastodon /tags/*.rss) stored before the quality gate existed: drop the junk once.
    var timelineSources = kb.Sources.Where(FeedQuality.IsHashtagTimeline).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var newestTimelinePosts = history.Items.Where(i => timelineSources.Contains(i.SourceName)).GroupBy(i => i.SourceName)
        .SelectMany(g => g.OrderByDescending(i => i.Published).Take(FeedQuality.MaxStoredPerTimeline)).Select(i => i.Link).ToHashSet();
    var prunedPosts = timelineSources.Count == 0 ? 0 : history.PruneWhere(i => timelineSources.Contains(i.SourceName) && (!FeedQuality.Keep(i) || !newestTimelinePosts.Contains(i.Link)));
    if (prunedPosts > 0) app.Logger.LogInformation("Removed {Count} off-topic, empty or surplus hashtag-timeline post(s) from the stored history", prunedPosts);
    var otherLanguage = history.PruneWhere(i => !FeedLanguage.IsAllowed(i));
    if (otherLanguage > 0) app.Logger.LogInformation("Removed {Count} stored stor(y/ies) that are not in English or Bangla", otherLanguage);
    var foldedDuplicates = history.ConsolidateDuplicates();
    if (foldedDuplicates > 0) app.Logger.LogInformation("Folded {Count} duplicate stor(y/ies) already in the stored history into their first copy", foldedDuplicates);
    var repairedTitles = history.RepairUntitledTitles();
    var repairedBookmarks = ReadingStateService.RepairUntitledBookmarksForAllUsers(app.Environment, history);
    if (repairedTitles > 0 || repairedBookmarks > 0)
        app.Logger.LogInformation("Repaired {Titles} historical item title(s) and {Bookmarks} bookmark title(s) that were \"(untitled)\"", repairedTitles, repairedBookmarks);
}

app.Run();
