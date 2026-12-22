using System.Text.RegularExpressions;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// Quality gate for hashtag-timeline sources (Mastodon/Fediverse <c>/tags/ai.rss</c>). A tag feed returns whatever anyone posted
/// with that hashtag - memes, politics, retro-computing, spam, other languages - and being very high volume and always the newest,
/// it crowds the real news out of a recency-sorted list. Items from those feeds are kept only if they have real text and are
/// actually about AI. Normal news/blog feeds are never filtered.
/// </summary>
internal static class FeedQuality
{
    private static readonly Regex TagTimeline = new(@"/tags/[^/?#]+\.rss(?:[?#]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Urls = new(@"(?:https?://|www\.)\s?\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // Mastodon renders "#AI" as "# AI" once the markup is stripped, hence the optional space.
    private static readonly Regex Hashtags = new(@"#\s?\w+", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    // Words that say "this post is really about AI" (the hashtag itself proves nothing - it is why the post is in the feed).
    private static readonly Regex AiTerms = new(
        @"\b(ai|a\.i\.|llms?|gpt-?\d*|chatgpt|claude|anthropic|openai|gemini|copilot|llama|mistral|deepseek|nvidia|chatbots?|" +
        @"machine learning|neural (?:nets?|networks?)|generative|artificial intelligence|agentic|language models?|opus|sonnet)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>A hashtag timeline returns ~20 of the newest posts every poll, so left alone it outweighs every real news source in a
    /// recency-sorted list. Each poll keeps at most this many of its best (newest, on-topic) posts.</summary>
    public const int MaxPerTimelinePoll = 3;

    /// <summary>How many of a hashtag timeline's posts the stored history keeps (the newest); older ones are social chatter, not news worth archiving for 90 days.</summary>
    public const int MaxStoredPerTimeline = 15;

    private const int MinTextChars = 30;
    private const double MinLatinShare = 0.7;

    public static bool IsHashtagTimeline(FeedSource source) => TagTimeline.IsMatch(source.Url ?? "");

    /// <summary>The post text with links and hashtags removed - what a reader would actually read.</summary>
    internal static string ReadableText(string? text) =>
        Spaces.Replace(Hashtags.Replace(Urls.Replace(text ?? "", " "), " "), " ").Trim();

    /// <summary>True when an item from a hashtag-timeline source is worth showing.</summary>
    public static bool Keep(FeedItem item)
    {
        var text = ReadableText(item.Title + " " + item.Summary);
        if (text.Length < MinTextChars) return false;

        var letters = text.Where(char.IsLetter).ToList();
        if (letters.Count == 0) return false;
        var latin = letters.Count(c => c < 0x250); // Basic Latin through Latin Extended-B: English, German, French, ...
        if ((double)latin / letters.Count < MinLatinShare) return false;

        return AiTerms.IsMatch(text);
    }
}
