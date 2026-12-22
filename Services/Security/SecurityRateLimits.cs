using System.Threading.RateLimiting;

namespace AiPulse.Services.Security;

public sealed record RateLimitRule(string Name, int PermitLimit, TimeSpan Window);

/// <summary>
/// Per-client-IP limits for the anonymous endpoints people (or bots) can hammer: sign-in, the 2FA step, Clerk's session
/// exchange, external sign-in kick-off, account recovery/registration pages, and the CSP report sink. Account-level lockouts
/// (5 wrong passwords or 5 wrong codes = 15 minutes) still apply on top; these limits stop one client cycling through many
/// accounts. The register/forgot/reset forms submit over the Blazor circuit, not HTTP, so they are also throttled inside
/// UserService - the limit here caps how fast new circuits for those pages can be opened.
/// </summary>
public static class SecurityRateLimits
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    public static readonly RateLimitRule Login = new("login", 10, Minute);
    public static readonly RateLimitRule TwoFactor = new("two-factor", 10, Minute);
    public static readonly RateLimitRule ClerkSession = new("clerk-session", 10, Minute);
    public static readonly RateLimitRule ExternalSignIn = new("external-signin", 20, Minute);
    public static readonly RateLimitRule AccountPages = new("account-pages", 20, Minute);
    public static readonly RateLimitRule SignOutEverywhere = new("sign-out-everywhere", 10, Minute);
    public static readonly RateLimitRule CspReport = new("csp-report", 60, Minute);
    public static readonly RateLimitRule AppDownload = new("app-download", 20, Minute);
    // Both are anonymous (the key in the URL is the credential) and each lookup reads every user's state file, so an
    // unthrottled loop is a cheap CPU/disk DoS. Fever clients legitimately make several calls per sync, hence the higher cap.
    public static readonly RateLimitRule Capture = new("capture", 30, Minute);
    public static readonly RateLimitRule Fever = new("fever", 120, Minute);
    // The mobile app's news list is its home screen (pagination/search-as-you-type), hence the higher cap;
    // bookmark add/remove/mark-read are deliberate user actions, so a tighter cap is plenty.
    public static readonly RateLimitRule MobileNews = new("mobile-news", 120, Minute);
    public static readonly RateLimitRule MobileBookmarks = new("mobile-bookmarks", 60, Minute);

    public static RateLimitRule? Match(string method, PathString path)
    {
        var post = HttpMethods.IsPost(method);
        if (post && (path.Equals("/login", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/mobile/v1/auth/login", StringComparison.OrdinalIgnoreCase))) return Login;
        if (post && path.Equals(TwoFactorLoginFlow.PagePath, StringComparison.OrdinalIgnoreCase)) return TwoFactor;
        if (post && path.Equals("/auth/clerk/session", StringComparison.OrdinalIgnoreCase)) return ClerkSession;
        if (post && path.Equals("/account/sign-out-everywhere", StringComparison.OrdinalIgnoreCase)) return SignOutEverywhere;
        if (post && path.Equals(SecurityHeaderPolicy.CspReportPath, StringComparison.OrdinalIgnoreCase)) return CspReport;
        if (path.Equals("/download/android", StringComparison.OrdinalIgnoreCase)) return AppDownload;
        if (path.Equals("/capture", StringComparison.OrdinalIgnoreCase)) return Capture;
        if (path.StartsWithSegments("/fever", StringComparison.OrdinalIgnoreCase)) return Fever;
        if (path.StartsWithSegments("/api/mobile/v1/news", StringComparison.OrdinalIgnoreCase)) return MobileNews;
        if (path.StartsWithSegments("/api/mobile/v1/bookmarks", StringComparison.OrdinalIgnoreCase)) return MobileBookmarks;
        if (path.StartsWithSegments("/auth/external", StringComparison.OrdinalIgnoreCase)) return ExternalSignIn;
        if (path.Equals("/register", StringComparison.OrdinalIgnoreCase) || path.Equals("/forgot-password", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/reset-password", StringComparison.OrdinalIgnoreCase)) return AccountPages;
        return null;
    }

    /// <summary>
    /// The client IP, read the same way Program.cs's forwarded-headers setup reads it (the last X-Forwarded-For hop, else the
    /// socket address). This runs before that middleware, so it repeats the logic rather than relying on it. As Program.cs notes,
    /// the app port must only be reachable through the proxy - otherwise a client could vary X-Forwarded-For.
    /// </summary>
    /// <summary>Loopback, RFC1918, link-local and IPv6 unique-local peers: a reverse proxy on the same host or Docker network.</summary>
    internal static bool IsTrustedProxyPeer(System.Net.IPAddress? peer)
    {
        if (peer is null) return false;
        if (peer.IsIPv4MappedToIPv6) peer = peer.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(peer)) return true;
        if (peer.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return peer.IsIPv6LinkLocal || peer.IsIPv6UniqueLocal;
        var b = peer.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    public static string ClientKey(HttpContext context)
    {
        var forwarded = context.Request.Headers["X-Forwarded-For"].ToString();
        // Only believe X-Forwarded-For when the direct peer is a local/private proxy hop. A client that reaches the app
        // directly from the internet could otherwise rotate the header to get a fresh rate-limit bucket on every request.
        if (!string.IsNullOrWhiteSpace(forwarded) && IsTrustedProxyPeer(context.Connection.RemoteIpAddress))
        {
            var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (!string.IsNullOrEmpty(last)) return last;
        }
        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    public static PartitionedRateLimiter<HttpContext> CreateLimiter() =>
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var rule = Match(context.Request.Method, context.Request.Path);
            if (rule is null) return RateLimitPartition.GetNoLimiter("none");
            return RateLimitPartition.GetFixedWindowLimiter(rule.Name + "|" + ClientKey(context), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rule.PermitLimit,
                Window = rule.Window,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });
}
