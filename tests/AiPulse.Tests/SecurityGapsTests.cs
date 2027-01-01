using AiPulse.Models;
using AiPulse.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AiPulse.Tests;

public class SecurityGapsTests : IDisposable
{
    private readonly TempEnvironment _env = new();
    private readonly string _db = Path.Combine(Path.GetTempPath(), "aipulse-gaps-" + Guid.NewGuid().ToString("N") + ".db");

    public void Dispose()
    {
        _env.Dispose();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" }) if (File.Exists(f)) { try { File.Delete(f); } catch { } }
    }

    private sealed class Factory(string path) : IDbContextFactory<AiPulseDbContext>
    {
        public AiPulseDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AiPulseDbContext>().UseSqlite($"Data Source={path}").Options);
    }

    private async Task<UserService> MakeUsers(AuthOptions? opt = null)
    {
        var users = new UserService(new Factory(_db), Options.Create(opt ?? new AuthOptions { Username = "" }), new FakeEmailSender(), NullLogger<UserService>.Instance);
        await users.EnsureSchemaAndBootstrapAsync();
        return users;
    }

    // ---- registration default ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_signup_waits_for_approval_unless_the_site_says_otherwise()
    {
        var users = await MakeUsers(); // options that say nothing about approval

        Assert.True((await users.RegisterAsync("newcomer", "Str0ng-Pass-9!x")).Success);

        Assert.Equal(LoginResult.PendingApproval, (await users.TryLoginAsync("newcomer", "Str0ng-Pass-9!x")).Result);
    }

    // ---- escalating lockout ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(5, 1)]
    [InlineData(10, 2)]
    [InlineData(15, 4)]
    [InlineData(20, 8)]
    [InlineData(25, 15)]
    [InlineData(500, 15)]
    public void Lockout_grows_with_repeated_failures_and_is_capped(int failures, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), UserService.LockoutFor(failures));

    [Fact]
    public async Task Five_wrong_passwords_lock_an_account_for_a_minute_not_a_quarter_hour()
    {
        var users = await MakeUsers(new AuthOptions { Username = "admin", Password = "Str0ng-Pass-9!x", RequireApproval = false });
        for (var i = 0; i < 4; i++)
            Assert.Equal(LoginResult.InvalidCredentials, (await users.TryLoginAsync("admin", "wrong")).Result);
        Assert.Equal(LoginResult.LockedOut, (await users.TryLoginAsync("admin", "wrong")).Result);

        var admin = (await users.GetByUsernameAsync("admin"))!;
        var left = admin.LockoutUntil!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(left.TotalSeconds, 30, 65);

        // Locked: even the right password is refused until it passes.
        Assert.Equal(LoginResult.LockedOut, (await users.TryLoginAsync("admin", "Str0ng-Pass-9!x")).Result);
    }

    // ---- forced password change --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_generated_bootstrap_password_must_be_changed_and_changing_it_clears_the_flag()
    {
        // Not Development here, so the published default is replaced by a random password and the account is flagged.
        var prior = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Production");
        try
        {
            var users = await MakeUsers(new AuthOptions { Username = "admin", Password = "changeme" });
            var admin = (await users.GetByUsernameAsync("admin"))!;
            Assert.True(await users.MustChangePasswordAsync(admin.Id));

            var (ok, error) = await users.SetPasswordAsync(admin.Id, "My-Own-Password-1");
            Assert.True(ok, error);
            Assert.False(await users.MustChangePasswordAsync(admin.Id));
        }
        finally { Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", prior); }
    }

    [Fact]
    public async Task An_operator_chosen_password_is_never_flagged()
    {
        var users = await MakeUsers(new AuthOptions { Username = "admin", Password = "Str0ng-Pass-9!x" });
        Assert.False(await users.MustChangePasswordAsync((await users.GetByUsernameAsync("admin"))!.Id));
    }

    // ---- token index -------------------------------------------------------------------------------------------------------------

    private string UsersDir => Path.Combine(_env.ContentRootPath, "App_Data", "users");

    private void Put(string user, Action<ReadingState> set)
    {
        var dir = Path.Combine(UsersDir, user);
        Directory.CreateDirectory(dir);
        ReadingStateFile.Mutate(Path.Combine(dir, "reading-state.json"), set);
    }

    [Fact]
    public void A_capture_key_finds_its_owner_and_unknown_keys_do_not_rescan_the_disk()
    {
        Put("alice", s => s.CaptureKey = "key-alice");
        Put("bob", s => s.CaptureKey = "key-bob");
        UserKeyIndex.Invalidate();

        Assert.Equal("bob", ReadingStateService.FindUserKeyByCaptureKey(_env, "key-bob"));
        var index = UserKeyIndex.For(UsersDir, "capture", st => st.CaptureKey, StringComparer.Ordinal);
        var scansAfterFirst = index.Scans;

        for (var i = 0; i < 200; i++)
            Assert.Null(ReadingStateService.FindUserKeyByCaptureKey(_env, "guess-" + i));

        Assert.Equal(scansAfterFirst, index.Scans); // 200 anonymous guesses cost zero extra directory scans
    }

    [Fact]
    public void A_rotated_or_revoked_key_stops_working_at_once_and_a_new_key_works_after_invalidate()
    {
        Put("alice", s => s.CaptureKey = "old-key");
        UserKeyIndex.Invalidate();
        Assert.Equal("alice", ReadingStateService.FindUserKeyByCaptureKey(_env, "old-key"));

        Put("alice", s => s.CaptureKey = "new-key");
        Assert.Null(ReadingStateService.FindUserKeyByCaptureKey(_env, "old-key"));  // verified against the file on every hit

        UserKeyIndex.Invalidate();
        Assert.Equal("alice", ReadingStateService.FindUserKeyByCaptureKey(_env, "new-key"));
    }

    [Fact]
    public void Fever_keys_match_case_insensitively()
    {
        Put("carol", s => s.FeverApiKey = "abcdef0123456789abcdef0123456789");
        UserKeyIndex.Invalidate();
        Assert.Equal("carol", ReadingStateService.FindUserKeyByFeverApiKey(_env, "ABCDEF0123456789ABCDEF0123456789"));
    }

    // ---- lost-update merge -------------------------------------------------------------------------------------------------------

    private static BookmarkItem Bm(string link) => new() { Title = link, Link = link };

    [Fact]
    public void Changes_made_by_other_writers_survive_this_tabs_save()
    {
        var baseline = new ReadingState { Bookmarks = { Bm("a") }, ReadLinks = { "r1" } };
        var mine = ReadingStateMerge.Clone(baseline);

        // This tab: reads one more item and adds a bookmark.
        mine.ReadLinks.Add("r2");
        mine.Bookmarks.Add(Bm("from-tab"));

        // Meanwhile the bookmarklet and the mobile app wrote to the file.
        var disk = ReadingStateMerge.Clone(baseline);
        disk.Bookmarks.Add(Bm("from-bookmarklet"));
        disk.ReadLinks.Add("from-mobile");

        ReadingStateMerge.MergeExternal(baseline, disk, mine);

        Assert.Equal(new[] { "a", "from-tab", "from-bookmarklet" }, mine.Bookmarks.Select(b => b.Link).ToArray());
        Assert.Equal(new[] { "r1", "r2", "from-mobile" }, mine.ReadLinks.OrderBy(x => x == "from-mobile" ? 1 : 0).ThenBy(x => x).ToArray());
    }

    [Fact]
    public void Something_this_tab_deleted_stays_deleted_and_this_tabs_edits_win()
    {
        var baseline = new ReadingState { Bookmarks = { Bm("keep"), Bm("drop") }, WelcomeDismissed = false };
        baseline.ModuleNotes["m1"] = "original";

        var mine = ReadingStateMerge.Clone(baseline);
        mine.Bookmarks.RemoveAll(b => b.Link == "drop");
        mine.ModuleNotes["m1"] = "mine";

        var disk = ReadingStateMerge.Clone(baseline);   // the file still has "drop"
        disk.ModuleNotes["m1"] = "theirs";
        disk.ModuleNotes["m2"] = "new from elsewhere";
        disk.WelcomeDismissed = true;                   // changed elsewhere, untouched here

        ReadingStateMerge.MergeExternal(baseline, disk, mine);

        Assert.DoesNotContain(mine.Bookmarks, b => b.Link == "drop");
        Assert.Equal("mine", mine.ModuleNotes["m1"]);
        Assert.Equal("new from elsewhere", mine.ModuleNotes["m2"]);
        Assert.True(mine.WelcomeDismissed);
    }
}

public class ReadingStateMergeEditsAndDeletesTests
{
    private static BookmarkItem Bm(string link, string title = "t") => new() { Title = title, Link = link };

    [Fact]
    public void A_bookmark_deleted_elsewhere_is_removed_here_unless_this_tab_changed_it()
    {
        var baseline = new ReadingState { Bookmarks = { Bm("gone"), Bm("kept"), Bm("both-touched", "orig") } };
        var mine = ReadingStateMerge.Clone(baseline);
        mine.Bookmarks[2] = Bm("both-touched", "edited here");

        var disk = ReadingStateMerge.Clone(baseline);
        disk.Bookmarks.RemoveAll(b => b.Link is "gone" or "both-touched");   // the mobile app removed two

        ReadingStateMerge.MergeExternal(baseline, disk, mine);

        Assert.Equal(new[] { "kept", "both-touched" }, mine.Bookmarks.Select(b => b.Link).ToArray());
        Assert.Equal("edited here", mine.Bookmarks.Single(b => b.Link == "both-touched").Title); // our edit wins over their delete
    }

    [Fact]
    public void A_bookmark_edited_elsewhere_is_updated_in_place_not_duplicated()
    {
        var baseline = new ReadingState { Bookmarks = { Bm("a", "old title"), Bm("b") } };
        var mine = ReadingStateMerge.Clone(baseline);

        var disk = ReadingStateMerge.Clone(baseline);
        disk.Bookmarks[0] = Bm("a", "renamed elsewhere");

        ReadingStateMerge.MergeExternal(baseline, disk, mine);

        Assert.Equal(2, mine.Bookmarks.Count);
        Assert.Equal("renamed elsewhere", mine.Bookmarks[0].Title);
    }

    [Fact]
    public void An_edit_made_in_both_places_keeps_this_tabs_version()
    {
        var baseline = new ReadingState { Bookmarks = { Bm("a", "old") } };
        var mine = ReadingStateMerge.Clone(baseline);
        mine.Bookmarks[0] = Bm("a", "mine");
        var disk = ReadingStateMerge.Clone(baseline);
        disk.Bookmarks[0] = Bm("a", "theirs");

        ReadingStateMerge.MergeExternal(baseline, disk, mine);

        Assert.Equal("mine", mine.Bookmarks.Single().Title);
    }

    [Fact]
    public void A_read_mark_removed_elsewhere_disappears_here_and_a_dictionary_key_removed_elsewhere_too()
    {
        var baseline = new ReadingState { ReadLinks = { "x", "y" } };
        baseline.ModuleNotes["m1"] = "note";
        var mine = ReadingStateMerge.Clone(baseline);

        var disk = ReadingStateMerge.Clone(baseline);
        disk.ReadLinks.Remove("x");
        disk.ModuleNotes.Remove("m1");

        ReadingStateMerge.MergeExternal(baseline, disk, mine);

        Assert.Equal(new[] { "y" }, mine.ReadLinks.ToArray());
        Assert.False(mine.ModuleNotes.ContainsKey("m1"));
    }
}
