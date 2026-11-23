using System.Security.Claims;
using System.Text;
using AiPulse.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Xunit;

namespace AiPulse.Tests;

public class ReadItLaterImportTests
{
    // A signed-in identity, not an anonymous one: ReadingStateService only persists to disk for a real
    // username (see EnsureLoaded) - anonymous circuits are deliberately in-memory-only and never written,
    // which would make FindUserKeyByCaptureKey (a disk scan) unable to find anything either.
    private sealed class SignedIn : AuthenticationStateProvider
    {
        private readonly string _username;
        public SignedIn(string username) => _username = username;
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
                new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, _username) }, "test"))));
    }

    private const string NetscapeExport = """
        <!DOCTYPE NETSCAPE-Bookmark-file-1>
        <TITLE>Pocket Export</TITLE>
        <H1>Pocket Export</H1>
        <DL><p>
        <DT><A HREF="https://www.example.com/one" TAGS="ai,claude" ADD_DATE="1732200000">First &amp; Best Article</A>
        <DT><A HREF="https://www.example.com/two" ADD_DATE="1732300000">Second article</A>
        <DT><A HREF="javascript:alert(1)">Not a real link</A>
        </DL><p>
        """;

    private static Stream StreamOf(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));

    [Fact]
    public async Task Imports_valid_links_decodes_entities_tags_and_dates_and_rejects_non_http_hrefs()
    {
        using var env = new TempEnvironment();
        var reading = new ReadingStateService(env, new SignedIn("testuser"));
        var import = new ReadItLaterImportService();

        var result = await import.ImportAsync(StreamOf(NetscapeExport), reading);

        Assert.Equal(2, result.Added);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Invalid);

        var bookmarks = reading.Bookmarks;
        Assert.Equal(2, bookmarks.Count);

        var first = bookmarks.Single(b => b.Link == "https://www.example.com/one");
        Assert.Equal("First & Best Article", first.Title);
        Assert.Equal(new[] { "ai", "claude" }, first.Tags);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1732200000), first.SavedAt);
        Assert.Equal("Imported", first.SourceName);
    }

    [Fact]
    public async Task Re_importing_the_same_file_skips_everything_already_saved()
    {
        using var env = new TempEnvironment();
        var reading = new ReadingStateService(env, new SignedIn("testuser"));
        var import = new ReadItLaterImportService();

        await import.ImportAsync(StreamOf(NetscapeExport), reading);
        var second = await import.ImportAsync(StreamOf(NetscapeExport), reading);

        Assert.Equal(0, second.Added);
        Assert.Equal(2, second.Skipped);
        Assert.Equal(2, reading.Bookmarks.Count); // no duplicates
    }

    [Fact]
    public void AddExternalBookmark_is_a_noop_the_second_time_for_the_same_link()
    {
        using var env = new TempEnvironment();
        var reading = new ReadingStateService(env, new SignedIn("testuser"));

        Assert.True(reading.AddExternalBookmark("Title", "https://example.com/x"));
        Assert.False(reading.AddExternalBookmark("Title again", "https://example.com/x"));
        Assert.Single(reading.Bookmarks);
    }

    [Fact]
    public void Capture_key_round_trips_through_FindUserKeyByCaptureKey_and_can_be_cleared()
    {
        using var env = new TempEnvironment();
        var reading = new ReadingStateService(env, new SignedIn("testuser"));

        Assert.Null(reading.CaptureKey);
        Assert.Null(ReadingStateService.FindUserKeyByCaptureKey(env, "anything"));

        var key = reading.GenerateCaptureKey();
        Assert.Equal(key, reading.CaptureKey);

        var userKey = ReadingStateService.FindUserKeyByCaptureKey(env, key);
        Assert.NotNull(userKey);

        Assert.True(ReadingStateService.AddExternalBookmarkForUserKey(env, userKey!, "Captured title", "https://example.com/captured"));
        Assert.False(ReadingStateService.AddExternalBookmarkForUserKey(env, userKey!, "Captured title", "https://example.com/captured"));

        // The capture endpoint writes via a different circuit than "reading" (a bookmarklet has no cookie/circuit
        // of its own), so it won't show up on the already-loaded instance above - re-read through a fresh one,
        // same as a real later page load for this user would.
        var reloaded = new ReadingStateService(env, new SignedIn("testuser"));
        Assert.Single(reloaded.Bookmarks, b => b.Link == "https://example.com/captured" && b.SourceName == "Captured");

        reading.ClearCaptureKey();
        Assert.Null(reading.CaptureKey);
        Assert.Null(ReadingStateService.FindUserKeyByCaptureKey(env, key));
    }
}
