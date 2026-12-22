namespace AiPulse.Services;

/// <summary>
/// The shared "feeds" HttpClient advertises only feed content types (application/rss+xml, atom, xml) as its default Accept header,
/// which is right for feeds but wrong for everything else it is also used for. Servers that honour Accept (Mastodon's Rails app,
/// among others) answer a page request with 406 Not Acceptable, so favicons, article full text, the reader view and feed discovery
/// silently failed for those hosts. These helpers send the Accept header that fits the resource.
/// </summary>
internal static class WebFetch
{
    public const string HtmlAccept = "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8";
    public const string ImageAccept = "image/*,*/*;q=0.8";

    public static Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string accept,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, CancellationToken ct = default) =>
        GetAsync(client, new Uri(url), accept, completion, ct);

    public static Task<HttpResponseMessage> GetAsync(HttpClient client, Uri url, string accept,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Clear();
        request.Headers.Accept.ParseAdd(accept);
        return client.SendAsync(request, completion, ct);
    }

    /// <summary>GET a page as text with a browser-style Accept header. Throws on a non-success status, like GetStringAsync.</summary>
    public static async Task<string> GetHtmlAsync(HttpClient client, string url, CancellationToken ct = default)
    {
        using var resp = await GetAsync(client, url, HtmlAccept, HttpCompletionOption.ResponseContentRead, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public static async Task<string> GetHtmlAsync(HttpClient client, Uri url, CancellationToken ct = default)
    {
        using var resp = await GetAsync(client, url, HtmlAccept, HttpCompletionOption.ResponseContentRead, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }
}
