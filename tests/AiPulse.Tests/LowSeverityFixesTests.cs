using System.IO.Compression;
using AiPulse.Models;
using AiPulse.Services;
using AiPulse.Services.Productivity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AiPulse.Tests;

public class LowSeverityFixesTests : IDisposable
{
    private readonly TempEnvironment _env = new();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aipulse-low-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch { }
        _env.Dispose();
    }

    private sealed class Factory(string path) : IDbContextFactory<AiPulseDbContext>
    {
        public AiPulseDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AiPulseDbContext>().UseSqlite($"Data Source={path}").Options);
    }

    private async Task<(WebSubService Svc, Factory Db)> WebSubWithRowAsync(string status)
    {
        var db = new Factory(_dbPath);
        var svc = new WebSubService(db, null!, Microsoft.Extensions.Options.Options.Create(new WebSubOptions { PublicBaseUrl = "https://x.example", RequestedLeaseSeconds = 1000 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WebSubService>.Instance);
        await svc.GetAllStatusesAsync(); // creates the table
        await using var ctx = db.CreateDbContext();
        ctx.WebSubSubscriptions.Add(new WebSubSubscription { SourceId = 7, Topic = "https://feed.example/rss", HubUrl = "https://hub.example", Secret = "s", Status = status });
        await ctx.SaveChangesAsync();
        return (svc, db);
    }

    private static async Task<WebSubSubscription> RowAsync(Factory db)
    {
        await using var ctx = db.CreateDbContext();
        return await ctx.WebSubSubscriptions.SingleAsync();
    }

    [Fact]
    public async Task A_pending_subscription_is_verified_and_the_lease_is_capped_to_what_we_asked_for()
    {
        var (svc, db) = await WebSubWithRowAsync(WebSubStatuses.Pending);

        var echoed = await svc.HandleVerificationAsync(7, "subscribe", "https://feed.example/rss", "chal", leaseSeconds: 999_999_999);

        Assert.Equal("chal", echoed);
        var row = await RowAsync(db);
        Assert.Equal(WebSubStatuses.Verified, row.Status);
        Assert.True(row.LeaseExpiresAt < DateTimeOffset.Now.AddSeconds(1100), "hub cannot stretch the lease beyond RequestedLeaseSeconds");
    }

    [Fact]
    public async Task An_anonymous_unsubscribe_does_not_change_a_verified_subscription()
    {
        var (svc, db) = await WebSubWithRowAsync(WebSubStatuses.Verified);

        Assert.Null(await svc.HandleVerificationAsync(7, "unsubscribe", "https://feed.example/rss", "chal", null));

        Assert.Equal(WebSubStatuses.Verified, (await RowAsync(db)).Status);
    }

    [Fact]
    public async Task A_subscribe_poke_on_an_already_verified_row_is_ignored_and_cannot_rewrite_the_lease()
    {
        var (svc, db) = await WebSubWithRowAsync(WebSubStatuses.Verified);

        Assert.Null(await svc.HandleVerificationAsync(7, "subscribe", "https://feed.example/rss", "chal", 5));

        Assert.Null((await RowAsync(db)).LeaseExpiresAt);
    }

    [Fact]
    public async Task A_wrong_topic_is_still_rejected()
    {
        var (svc, _) = await WebSubWithRowAsync(WebSubStatuses.Pending);
        Assert.Null(await svc.HandleVerificationAsync(7, "subscribe", "https://other.example/rss", "chal", null));
    }

    [Fact]
    public void Dashboard_widget_html_is_stripped_of_scripts_handlers_and_javascript_links()
    {
        var clean = ReaderSanitizer.Sanitize("<p onclick=\"x()\">hi</p><script>alert(1)</script><a href=\"javascript:alert(1)\">l</a><img src=x onerror=alert(1)>");

        Assert.DoesNotContain("<script", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hi", clean);
    }

    [Fact]
    public void Backup_is_a_consistent_snapshot_without_wal_sidecars_and_streams_to_any_stream()
    {
        var data = Path.Combine(_env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(data);
        var live = Path.Combine(data, "aipulse.db");

        // A live database in WAL mode with committed rows that are still only in the -wal file.
        var keepOpen = new SqliteConnection($"Data Source={live}");
        keepOpen.Open();
        using (var cmd = keepOpen.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE t(x INTEGER); INSERT INTO t VALUES (1),(2),(3);";
            cmd.ExecuteNonQuery();
        }
        File.WriteAllText(Path.Combine(data, "jwt.key"), "k");
        Assert.True(File.Exists(live + "-wal"), "precondition: rows live in the WAL");

        using var ms = new MemoryStream();
        new BackupService(_env).WriteBackupZip(ms);
        keepOpen.Dispose();

        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("aipulse.db", names);
        Assert.Contains("jwt.key", names);
        Assert.DoesNotContain("aipulse.db-wal", names);
        Assert.DoesNotContain("aipulse.db-shm", names);

        // The snapshot alone contains every committed row.
        var restored = Path.Combine(_env.ContentRootPath, "restored.db");
        using (var s = zip.GetEntry("aipulse.db")!.Open()) using (var f = File.Create(restored)) s.CopyTo(f);
        using var check = new SqliteConnection($"Data Source={restored};Pooling=False");
        check.Open();
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM t";
        Assert.Equal(3L, count.ExecuteScalar());
    }
}
