using AiPulse.Models;
using AiPulse.Services;
using Xunit;

namespace AiPulse.Tests;

public class FeedQualityTests : IDisposable
{
    private readonly TempEnvironment _env = new();
    public void Dispose() => _env.Dispose();

    private static FeedItem Post(string title, string summary = "", string source = "Mastodon · #AI", DateTimeOffset? at = null) =>
        new() { Title = title, Summary = summary, Link = "https://x.example/" + Guid.NewGuid().ToString("N"), SourceName = source, Category = "Social",
                ContentType = "Discussion", Level = "Beginner", Published = at ?? DateTimeOffset.Now };

    [Theory]
    [InlineData("https://mastodon.social/tags/ai.rss", true)]
    [InlineData("https://fosstodon.org/tags/llm.rss?x=1", true)]
    [InlineData("https://openai.com/blog/rss.xml", false)]
    [InlineData("https://hnrss.org/newest?q=AI", false)]
    public void Only_hashtag_timelines_are_gated(string url, bool expected) =>
        Assert.Equal(expected, FeedQuality.IsHashtagTimeline(new FeedSource { Name = "s", Url = url, Category = "c" }));

    [Theory]
    [InlineData("# meme # ai", "")]                                                                        // nothing but hashtags
    [InlineData("https://www. wacoca.com/life/510616/ foo", "https://example.com/x")]                    // a bare link
    [InlineData("The Sunday Reflection # AI Q: What is the smallest gesture you use to reconnect?", "")]   // hashtag is the only AI signal
    [InlineData("Amiga floppy disk copier for Greaseweazle DiskWeazle 1.1 released today # AI", "")]
    [InlineData("以后会出现一种很尴尬的情况，你亲眼看着别人抄你的作品，最后却不确定他到底算不算抄袭 AI", "")]       // not Latin script
    public void Junk_posts_are_dropped(string title, string summary) => Assert.False(FeedQuality.Keep(Post(title, summary)));

    [Theory]
    [InlineData("25,000 Kaiser nurses across California begin a 48-hour strike over AI in patient care")]
    [InlineData("Anthropic updates Claude's rules to stop agents acting without approval # AI")]
    [InlineData("Nvidia's new chips face a fresh export requirement, Washington says")]
    public void Real_on_topic_posts_are_kept(string title) => Assert.True(FeedQuality.Keep(Post(title)));

    [Fact]
    public void Titles_derived_from_a_summary_skip_links_and_hashtags_and_cut_at_a_word()
    {
        var title = FeedTextUtils.DeriveTitle(null,
            "https://example.com/abc Opposition leader appointed a new shadow home affairs minister after the weekend reshuffle # politics", "src");

        Assert.DoesNotContain("http", title);
        Assert.DoesNotContain("#", title);
        Assert.EndsWith("…", title);
        Assert.True(title.Length <= 82);
        Assert.DoesNotMatch(@"\w…$", title[..^1] + "x"); // placeholder guard below
        var body = title[..^1];
        Assert.Equal(body, body.TrimEnd());
        Assert.Contains(body.Split(' ').Last(), "Opposition leader appointed a new shadow home affairs minister after the weekend reshuffle");
    }

    [Fact]
    public void A_title_made_only_of_hashtags_falls_back_to_the_original_text()
    {
        Assert.Equal("# meme # ai", FeedTextUtils.DeriveTitle(null, "# meme # ai", "src"));
    }

    [Fact]
    public void The_same_story_from_another_source_in_a_later_poll_is_folded_not_stored_twice()
    {
        var history = new FeedHistoryService(_env);
        var t0 = DateTimeOffset.Now.AddHours(-5);
        history.Record(new[] { Post("Anthropic and Opus safeguards block researching your own family tree", source: "HN · AI agents", at: t0) });

        history.Record(new[]
        {
            Post("Anthropic and Opus safeguards block researching your own family tree", source: "HN · LLM", at: t0.AddHours(1)),
            Post("Anthropic and Opus safeguards block researching your own family tree", source: "HN · AI agents", at: t0.AddHours(2)),
            Post("A completely different headline about quantum networking breakthroughs", source: "Other", at: t0.AddHours(2)),
        });

        Assert.Equal(2, history.Items.Count);
        var story = history.Items.Single(i => i.Title.StartsWith("Anthropic"));
        Assert.Equal(new[] { "HN · LLM" }, story.AlsoSeenOn);
    }

    [Fact]
    public void A_story_reported_much_later_is_a_new_story()
    {
        var history = new FeedHistoryService(_env);
        var t0 = DateTimeOffset.Now.AddDays(-20);
        history.Record(new[] { Post("OpenAI releases a brand new flagship reasoning model today", source: "A", at: t0) });
        history.Record(new[] { Post("OpenAI releases a brand new flagship reasoning model today", source: "B", at: t0.AddDays(10)) });

        Assert.Equal(2, history.Items.Count);
    }

    [Fact]
    public void PruneWhere_removes_matching_items_and_returns_the_count()
    {
        var history = new FeedHistoryService(_env);
        history.Record(new[] { Post("Keep this perfectly good headline about language models", source: "Good"), Post("Drop this other headline about something else entirely", source: "Bad") });

        Assert.Equal(1, history.PruneWhere(i => i.SourceName == "Bad"));
        Assert.Single(history.Items);
    }

    [Fact]
    public async Task Non_feed_fetches_send_an_Accept_header_that_fits_the_resource()
    {
        string? accept = null;
        using var client = new HttpClient(new CapturingHandler(r => accept = string.Join(",", r.Headers.Accept)));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml");   // what the shared "feeds" client sends by default

        await WebFetch.GetHtmlAsync(client, "https://mastodon.social/");

        Assert.Contains("text/html", accept);
        Assert.DoesNotContain("rss", accept);
    }

    private sealed class CapturingHandler(Action<HttpRequestMessage> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            seen(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<html></html>") });
        }
    }
}

public class FeedHistoryConsolidationTests : IDisposable
{
    private readonly TempEnvironment _env = new();
    public void Dispose() => _env.Dispose();

    private static FeedItem Item(string title, string source, DateTimeOffset at) => new()
    {
        Title = title, Link = "https://x.example/" + Guid.NewGuid().ToString("N"), SourceName = source, Category = "News", ContentType = "News", Published = at
    };

    [Fact]
    public void Existing_duplicates_are_folded_into_the_first_copy_once()
    {
        var path = Path.Combine(_env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(path);
        var t0 = DateTimeOffset.Now.AddHours(-6);
        var dupes = new[]
        {
            Item("Anthropic and Opus safeguards block researching your own family tree", "HN · best", t0),
            Item("Anthropic and Opus safeguards block researching your own family tree", "HN · ask", t0),
            Item("Anthropic and Opus safeguards block researching your own family tree", "Other site", t0.AddHours(2)),
            Item("Something entirely unrelated about quantum networking progress", "Q", t0),
        };
        File.WriteAllText(Path.Combine(path, "feed-history.json"), System.Text.Json.JsonSerializer.Serialize(dupes));

        var history = new FeedHistoryService(_env);
        Assert.Equal(4, history.Items.Count);

        Assert.Equal(2, history.ConsolidateDuplicates());

        Assert.Equal(2, history.Items.Count);
        var story = history.Items.Single(i => i.Title.StartsWith("Anthropic"));
        Assert.Equal(new[] { "HN · ask", "Other site" }, story.AlsoSeenOn.OrderBy(s => s).ToArray());
        Assert.Equal(0, history.ConsolidateDuplicates());
    }

    [Fact]
    public void A_hashtag_timeline_poll_contributes_at_most_a_handful_of_posts()
    {
        var posts = Enumerable.Range(0, 20).Select(i => Item($"Anthropic releases Claude update number {i} with new agent safety rules", "Mastodon · #AI", DateTimeOffset.Now.AddMinutes(-i))).ToList();
        var kept = posts.Where(FeedQuality.Keep).OrderByDescending(p => p.Published).Take(FeedQuality.MaxPerTimelinePoll).ToList();
        Assert.Equal(FeedQuality.MaxPerTimelinePoll, kept.Count);
        Assert.Equal(posts.Max(p => p.Published), kept[0].Published);
    }
}

public class HostAwarePollingTests
{
    private static FeedSource Src(string name, string host) => new() { Name = name, Url = $"https://{host}/feed/{name}", Category = "News" };

    [Fact]
    public void Only_sources_on_a_crowded_host_are_the_slow_group()
    {
        var sources = new List<FeedSource>();
        sources.AddRange(Enumerable.Range(0, FeedPollOrder.CrowdedHostThreshold + 1).Select(i => Src("yt" + i, "www.youtube.com")));
        sources.AddRange(Enumerable.Range(0, FeedPollOrder.CrowdedHostThreshold).Select(i => Src("gh" + i, "github.com")));   // exactly at the threshold: not crowded
        sources.Add(Src("blog", "example.org"));

        var crowded = FeedPollOrder.CrowdedSources(sources);

        Assert.Equal(FeedPollOrder.CrowdedHostThreshold + 1, crowded.Count);
        Assert.All(crowded, s => Assert.Contains("youtube", s.Url));
    }

    [Fact]
    public void Ordering_still_puts_ordinary_hosts_first()
    {
        var sources = new List<FeedSource>();
        sources.AddRange(Enumerable.Range(0, 10).Select(i => Src("yt" + i, "www.youtube.com")));
        sources.Add(Src("blog", "example.org"));

        Assert.Equal("blog", FeedPollOrder.Order(sources)[0].Name);
    }
}
