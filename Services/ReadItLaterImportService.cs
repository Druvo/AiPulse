using System.Text.RegularExpressions;

namespace AiPulse.Services;

/// <summary>
/// Imports bookmarks from the Netscape Bookmark File Format - the one HTML export format Pocket, Instapaper,
/// Pinboard and every browser's own "export bookmarks" all produce. One parser covers every read-it-later service's
/// export without a per-service API integration (most of which need the user to register an app/API key anyway,
/// at odds with this app's zero-external-account-required stance). The inverse direction (export) already exists
/// via <see cref="ObsidianExportService"/>; this is the other half, so switching to or backing up from AiPulse
/// doesn't mean losing what you'd already saved elsewhere.
/// </summary>
public sealed class ReadItLaterImportService
{
    private static readonly Regex AnchorRegex = new(
        @"<A\s+(?<attrs>[^>]*)>(?<text>.*?)</A>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex AttrRegex = new(
        @"(?<name>[A-Za-z_]+)\s*=\s*""(?<val>[^""]*)""",
        RegexOptions.Compiled);

    private static readonly Regex TagStripRegex = new("<[^>]+>", RegexOptions.Compiled);

    public sealed record ImportResult(int Added, int Skipped, int Invalid);

    /// <summary>Parses the uploaded file and adds every link as a bookmark via <paramref name="reading"/>.</summary>
    public async Task<ImportResult> ImportAsync(Stream html, ReadingStateService reading)
    {
        var text = await new StreamReader(html).ReadToEndAsync();
        int added = 0, skipped = 0, invalid = 0;

        foreach (Match anchor in AnchorRegex.Matches(text))
        {
            var attrs = ParseAttrs(anchor.Groups["attrs"].Value);
            if (!attrs.TryGetValue("HREF", out var href) ||
                !Uri.TryCreate(System.Net.WebUtility.HtmlDecode(href), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                invalid++;
                continue;
            }

            var title = System.Net.WebUtility.HtmlDecode(TagStripRegex.Replace(anchor.Groups["text"].Value, "")).Trim();
            var tags = attrs.TryGetValue("TAGS", out var tagsRaw)
                ? tagsRaw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                : Array.Empty<string>();
            var addedAt = attrs.TryGetValue("ADD_DATE", out var addDate) && long.TryParse(addDate, out var unix) && unix > 0
                ? DateTimeOffset.FromUnixTimeSeconds(unix)
                : (DateTimeOffset?)null;

            if (reading.AddExternalBookmark(title, uri.ToString(), addedAt, tags)) added++; else skipped++;
        }

        return new ImportResult(added, skipped, invalid);
    }

    private static Dictionary<string, string> ParseAttrs(string raw)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttrRegex.Matches(raw))
            result[m.Groups["name"].Value.ToUpperInvariant()] = m.Groups["val"].Value;
        return result;
    }
}
