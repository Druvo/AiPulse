using System.Net;
using AiPulse.Models;
using AiPulse.Services;
using Xunit;

namespace AiPulse.Tests;

public class FeedRegressionTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static FeedItem Item(string title, string link, string source, int hoursAgo = 0, string[]? tags = null) => new()
    {
        Title = title,
        Link = link,
        SourceName = source,
        Category = "News",
        Published = Now.AddHours(-hoursAgo),
        Tags = tags ?? Array.Empty<string>()
    };

    // A short title ("Show HN: NeuroSymbolic") carries too little signal to merge by title, so two searches returning it used to leave two
    // rows with the same link, and the News list (keyed by link) threw while rendering.
    [Fact]
    public void The_same_link_from_two_sources_is_one_item_even_when_the_title_is_too_short_to_match()
    {
        var result = FeedDeduplicator.Deduplicate(new[]
        {
            Item("Show HN: NeuroSymbolic", "https://github.com/x/neuro", "HN agents", hoursAgo: 1, tags: new[] { "Agents" }),
            Item("Show HN: NeuroSymbolic", "https://github.com/x/neuro", "HN LLM", hoursAgo: 2, tags: new[] { "LLM" }),
        }).ToList();

        var only = Assert.Single(result);
        Assert.Equal("HN LLM", only.SourceName); // the earlier report wins
        Assert.Equal(new[] { "HN agents" }, only.AlsoSeenOn);
        Assert.Equal(new[] { "LLM", "Agents" }, only.Tags);
    }

    [Fact]
    public void The_same_link_under_two_different_titles_is_one_item()
    {
        var result = FeedDeduplicator.Deduplicate(new[]
        {
            Item("Anthropic publishes interpretability research update", "https://example.com/a", "Blog", hoursAgo: 3),
            Item("Why this matters for everyone building tools", "https://example.com/a", "Aggregator"),
        }).ToList();

        Assert.Equal("Blog", Assert.Single(result).SourceName);
    }

    [Fact]
    public void Sources_folded_in_by_link_survive_a_later_merge_by_title()
    {
        var result = FeedDeduplicator.Deduplicate(new[]
        {
            Item("Company releases reasoning model benchmark", "https://a.example/1", "A", hoursAgo: 3),
            Item("Company releases reasoning model benchmark", "https://a.example/1", "B", hoursAgo: 2),
            Item("Company releases reasoning model benchmark", "https://c.example/2", "C", hoursAgo: 1),
        }).ToList();

        Assert.Equal(new[] { "B", "C" }, Assert.Single(result).AlsoSeenOn.Order().ToArray());
    }

    [Fact]
    public void Items_without_a_link_are_not_merged_with_each_other()
    {
        var result = FeedDeduplicator.CollapseSameLink(new[] { Item("One", "", "A"), Item("Two", "", "B") });

        Assert.Equal(2, result.Count);
    }

    // The shared client's default Accept lists feed types only; github.com answers a page request that carries it with 406.
    [Fact]
    public async Task A_scraped_page_is_requested_as_html()
    {
        var handler = new StubHttpHandler(request =>
            request.Headers.Accept.Any(a => a.MediaType == "text/html")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<article><h2><a href='/o/r'>o / r</a></h2></article>") }
                : new HttpResponseMessage(HttpStatusCode.NotAcceptable));
        var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml");
        var source = new FeedSource
        {
            Name = "Trending", Url = "https://github.com/trending", Category = "Tools",
            IsScrape = true, ScrapeItemXPath = "//article", ScrapeLinkXPath = ".//h2/a"
        };

        var items = await FeedScraper.ScrapeAsync(source, http, CancellationToken.None);

        Assert.Equal("https://github.com/o/r", Assert.Single(items).Link);
    }
}
