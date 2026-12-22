namespace AiPulse.Services;

/// <summary>
/// The site's trusted public address, used for links that leave the site (password-reset emails). It must come from
/// configuration, never from the request's Host header: with AllowedHosts "*" an attacker can send a spoofed Host and
/// have the victim's reset token emailed to a link on their own domain.
/// </summary>
public static class PublicUrl
{
    /// <summary>
    /// Configured <c>PublicBaseUrl</c> (absolute http/https, no trailing slash). In Development only, falls back to the
    /// request's own base address so local testing works with zero setup. Returns null when neither is available.
    /// </summary>
    public static string? ForEmailLinks(string? configured, bool isDevelopment, string requestBaseUri)
    {
        if (!string.IsNullOrWhiteSpace(configured)
            && Uri.TryCreate(configured.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
            return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');

        return isDevelopment ? requestBaseUri.TrimEnd('/') : null;
    }
}
