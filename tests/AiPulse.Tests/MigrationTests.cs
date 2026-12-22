using AiPulse.Services;
using AiPulse.Services.Data;
using AiPulse.Services.Productivity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AiPulse.Tests;

/// <summary>
/// EF Core migrations replaced the hand-written CREATE/ALTER TABLE code. These tests pin the three startup cases: a brand-new
/// database, a database built by the OLD code (which has tables but no migrations history and must be adopted, not recreated),
/// and one that is already migrated. The old statements are copied below on purpose - they are the shape of every database in the wild.
/// </summary>
public sealed class MigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aipulse-migration-tests", Guid.NewGuid().ToString("N"));

    public MigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string NewPath() => Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".db");
    private static string Cs(string path) => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    private static AiPulseDbContext MainDb(string path) => new(new DbContextOptionsBuilder<AiPulseDbContext>().UseSqlite(Cs(path)).Options);
    private static ProductivityDbContext ProductivityDb(string path) => new(new DbContextOptionsBuilder<ProductivityDbContext>().UseSqlite(Cs(path)).Options);

    // ---- helpers over the raw file (never through EF, so they see exactly what is on disk) ----
    private static List<object?[]> Query(string path, string sql)
    {
        using var conn = new SqliteConnection(Cs(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<object?[]>();
        while (r.Read())
        {
            var row = new object?[r.FieldCount];
            for (var i = 0; i < r.FieldCount; i++) row[i] = r.IsDBNull(i) ? null : r.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private static long Count(string path, string sql) => Convert.ToInt64(Query(path, sql)[0][0]);
    private static void Exec(string path, params string[] statements)
    {
        using var conn = new SqliteConnection(Cs(path));
        conn.Open();
        foreach (var sql in statements)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    private static string[] Tables(string path) =>
        Query(path, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EFMigrationsHistory%' ORDER BY name").Select(r => (string)r[0]!).ToArray();

    /// <summary>table -> sorted "column type notnull pk" lines (defaults and AUTOINCREMENT are deliberately not compared: tables the
    /// old code made through EnsureCreated never had defaults).</summary>
    private static Dictionary<string, string[]> Shape(string path) =>
        Tables(path).ToDictionary(t => t, t => Query(path, $"SELECT name, type, \"notnull\", pk FROM pragma_table_info('{t}')")
            .Select(r => $"{r[0]} {r[1]} {r[2]} {r[3]}").OrderBy(x => x, StringComparer.Ordinal).ToArray());

    private static string[] Indexes(string path) =>
        Query(path, "SELECT name FROM sqlite_master WHERE type='index' AND name NOT LIKE 'sqlite_%' ORDER BY name").Select(r => (string)r[0]!).ToArray();

    // ---- the OLD schema, exactly as the old code (and EnsureCreated) left it in a current database ----
    private static readonly string[] LegacyCurrentSchema =
    {
        """
        CREATE TABLE "AuditLog" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLog" PRIMARY KEY AUTOINCREMENT,
            "TimestampUtc" TEXT NOT NULL,
            "Action" TEXT NOT NULL,
            "ActorUserId" INTEGER NULL,
            "ActorUsername" TEXT NULL,
            "TargetUserId" INTEGER NULL,
            "TargetUsername" TEXT NULL,
            "Detail" TEXT NULL
        )
        """,
        """
        CREATE TABLE "BookmarkAnnotations" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_BookmarkAnnotations" PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "Link" TEXT NOT NULL,
            "Tags" TEXT NOT NULL,
            "Note" TEXT NOT NULL,
            "UpdatedUtc" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "BookmarkCollectionEntries" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_BookmarkCollectionEntries" PRIMARY KEY AUTOINCREMENT,
            "CollectionId" INTEGER NOT NULL,
            "UserId" INTEGER NOT NULL,
            "Link" TEXT NOT NULL,
            "AddedUtc" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "BookmarkCollections" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_BookmarkCollections" PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "Name" TEXT NOT NULL,
            "CreatedUtc" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "ChatMessages" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_ChatMessages" PRIMARY KEY AUTOINCREMENT,
            "SessionId" INTEGER NOT NULL,
            "Role" TEXT NOT NULL,
            "Content" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "ChatSessions" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_ChatSessions" PRIMARY KEY AUTOINCREMENT,
            "ModelName" TEXT NOT NULL,
            "Title" TEXT NOT NULL,
            "SystemPrompt" TEXT NULL,
            "Username" TEXT NULL,
            "CreatedAt" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "Comments" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_Comments" PRIMARY KEY AUTOINCREMENT,
            "ArticleLink" TEXT NOT NULL,
            "UserId" INTEGER NOT NULL,
            "ParentCommentId" INTEGER NULL,
            "Body" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL,
            "EditedAt" TEXT NULL,
            "DeletedAt" TEXT NULL
        )
        """,
        """
        CREATE TABLE "ContentCandidates" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_ContentCandidates" PRIMARY KEY AUTOINCREMENT,
            "Kind" TEXT NOT NULL,
            "Name" TEXT NOT NULL,
            "Category" TEXT NULL,
            "RawNote" TEXT NULL,
            "DiscoveredAt" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "ReviewedAt" TEXT NULL
        )
        """,
        """
        CREATE TABLE "DiscoveryRunLog" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_DiscoveryRunLog" PRIMARY KEY AUTOINCREMENT,
            "RanAt" TEXT NOT NULL,
            "CandidatesFound" INTEGER NOT NULL,
            "EntriesFlagged" INTEGER NOT NULL,
            "Summary" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "ExternalLogins" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_ExternalLogins" PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "Provider" TEXT NOT NULL,
            "ProviderKey" TEXT NOT NULL,
            "Email" TEXT NULL,
            "CreatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "Follows" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_Follows" PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "FollowType" TEXT NOT NULL,
            "FollowKey" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "FreeApiCandidates" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_FreeApiCandidates" PRIMARY KEY AUTOINCREMENT,
            "Name" TEXT NOT NULL,
            "SourceUrl" TEXT NOT NULL,
            "RawNote" TEXT NULL,
            "SuggestedSummary" TEXT NULL,
            "SuggestedModels" TEXT NULL,
            "DiscoveredAt" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "ReviewedAt" TEXT NULL
        )
        """,
        """
        CREATE TABLE "FreeApis" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_FreeApis" PRIMARY KEY AUTOINCREMENT,
            "Name" TEXT NOT NULL,
            "Category" TEXT NOT NULL,
            "FreeTierSummary" TEXT NOT NULL,
            "Models" TEXT NOT NULL,
            "RateLimit" TEXT NOT NULL,
            "SignupUrl" TEXT NOT NULL,
            "HowToUse" TEXT NOT NULL,
            "OpenAiCompatible" INTEGER NOT NULL,
            "DocsUrl" TEXT NULL,
            "LastVerified" TEXT NOT NULL,
            "NeedsReview" INTEGER NOT NULL,
            "NeedsReviewReason" TEXT NULL
        )
        """,
        """
        CREATE TABLE "ModelUsage" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_ModelUsage" PRIMARY KEY AUTOINCREMENT,
            "Slug" TEXT NOT NULL,
            "LastUsedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "OAuthProviderSettings" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_OAuthProviderSettings" PRIMARY KEY AUTOINCREMENT,
            "Provider" TEXT NOT NULL,
            "Enabled" INTEGER NOT NULL,
            "ClientId" TEXT NOT NULL,
            "ClientSecret" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "PasswordResetTokens" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_PasswordResetTokens" PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "TokenHash" TEXT NOT NULL,
            "ExpiresAt" TEXT NOT NULL,
            "UsedAt" TEXT NULL,
            "CreatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "SavedSearchHits" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_SavedSearchHits" PRIMARY KEY AUTOINCREMENT,
            "RuleId" INTEGER NOT NULL,
            "UserId" INTEGER NOT NULL,
            "LinkHash" TEXT NOT NULL,
            "Link" TEXT NOT NULL,
            "Title" TEXT NOT NULL,
            "SourceName" TEXT NOT NULL,
            "Notified" INTEGER NOT NULL,
            "CreatedUtc" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "SavedSearchRules" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_SavedSearchRules" PRIMARY KEY AUTOINCREMENT,
            "UserId" INTEGER NOT NULL,
            "Name" TEXT NOT NULL,
            "Keywords" TEXT NOT NULL,
            "Tags" TEXT NOT NULL,
            "Sources" TEXT NOT NULL,
            "AlertEnabled" INTEGER NOT NULL,
            "WebhookEnabled" INTEGER NOT NULL,
            "CreatedUtc" TEXT NOT NULL,
            "UpdatedUtc" TEXT NOT NULL,
            "AlertsSinceUtc" TEXT NULL,
            "LastAlertUtc" TEXT NULL
        )
        """,
        """
        CREATE TABLE "Sources" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_Sources" PRIMARY KEY AUTOINCREMENT,
            "Name" TEXT NOT NULL,
            "Url" TEXT NOT NULL,
            "Category" TEXT NOT NULL,
            "Enabled" INTEGER NOT NULL,
            "Note" TEXT NULL,
            "ContentType" TEXT NOT NULL,
            "Level" TEXT NOT NULL,
            "TagsCsv" TEXT NOT NULL,
            "FullTextFetch" INTEGER NOT NULL,
            "IsScrape" INTEGER NOT NULL,
            "ScrapeItemXPath" TEXT NULL,
            "ScrapeTitleXPath" TEXT NULL,
            "ScrapeLinkXPath" TEXT NULL,
            "ScrapeDateXPath" TEXT NULL,
            "Tags" TEXT NOT NULL
        , "AiOnly" INTEGER NOT NULL DEFAULT 0)
        """,
        """
        CREATE TABLE "UserProductivitySettings" (
            "UserId" INTEGER NOT NULL CONSTRAINT "PK_UserProductivitySettings" PRIMARY KEY,
            "DigestOptIn" INTEGER NOT NULL,
            "DigestLastSentUtc" TEXT NULL,
            "DigestNonce" TEXT NOT NULL,
            "OnboardingDismissed" INTEGER NOT NULL,
            "OnboardingManualSteps" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "UserProfiles" (
            "UserId" INTEGER NOT NULL CONSTRAINT "PK_UserProfiles" PRIMARY KEY AUTOINCREMENT,
            "Bio" TEXT NULL,
            "AvatarUrl" TEXT NULL,
            "WebsiteUrl" TEXT NULL,
            "DisplayName" TEXT NULL,
            "UpdatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "UserTwoFactors" (
            "UserId" INTEGER NOT NULL CONSTRAINT "PK_UserTwoFactors" PRIMARY KEY,
            "Enabled" INTEGER NOT NULL,
            "SecretProtected" TEXT NOT NULL,
            "PendingSecretProtected" TEXT NULL,
            "PendingCreatedAt" TEXT NULL,
            "EnabledAt" TEXT NULL,
            "LastUsedStep" INTEGER NOT NULL,
            "FailedAttempts" INTEGER NOT NULL,
            "LockoutUntil" TEXT NULL,
            "RecoveryCodeHashes" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL
        )
        """,
        """
        CREATE TABLE "Users" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_Users" PRIMARY KEY AUTOINCREMENT,
            "Username" TEXT NOT NULL,
            "PasswordHash" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL,
            "Email" TEXT NULL,
            "EmailVerified" INTEGER NOT NULL,
            "SecurityStamp" TEXT NOT NULL,
            "LastLoginAt" TEXT NULL,
            "FailedLoginCount" INTEGER NOT NULL,
            "LockoutUntil" TEXT NULL
        , "MustChangePassword" INTEGER NOT NULL DEFAULT 0)
        """,
        """
        CREATE TABLE "WebSubSubscriptions" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_WebSubSubscriptions" PRIMARY KEY AUTOINCREMENT,
            "SourceId" INTEGER NOT NULL,
            "Topic" TEXT NOT NULL,
            "HubUrl" TEXT NOT NULL,
            "Secret" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "LeaseExpiresAt" TEXT NULL,
            "CreatedAt" TEXT NOT NULL,
            "LastPushAt" TEXT NULL,
            "FailCount" INTEGER NOT NULL
        )
        """,
        """
        CREATE UNIQUE INDEX "IX_BookmarkAnnotations_User_Link" ON "BookmarkAnnotations" ("UserId", "Link")
        """,
        """
        CREATE UNIQUE INDEX "IX_BookmarkCollectionEntries_Collection_Link" ON "BookmarkCollectionEntries" ("CollectionId", "Link")
        """,
        """
        CREATE INDEX "IX_BookmarkCollectionEntries_UserId" ON "BookmarkCollectionEntries" ("UserId")
        """,
        """
        CREATE INDEX "IX_BookmarkCollections_UserId" ON "BookmarkCollections" ("UserId")
        """,
        """
        CREATE UNIQUE INDEX "IX_SavedSearchHits_Rule_Link" ON "SavedSearchHits" ("RuleId", "LinkHash")
        """,
        """
        CREATE INDEX "IX_SavedSearchHits_User_Created" ON "SavedSearchHits" ("UserId", "CreatedUtc")
        """,
        """
        CREATE INDEX "IX_SavedSearchRules_UserId" ON "SavedSearchRules" ("UserId")
        """,
    };

    /// <summary>The oldest shapes the old column patching still handled: no Email/SecurityStamp/... on Users, no scrape/AiOnly columns on
    /// Sources, no Suggested* on FreeApiCandidates, no SystemPrompt/Username on ChatSessions, an ApiTokens table without Scopes/expiry,
    /// and none of the lazily-created tables (Comments, Follows, ...).</summary>
    private static readonly string[] LegacyOldestSchema =
    {
        """CREATE TABLE "Users" ("Id" INTEGER NOT NULL CONSTRAINT "PK_Users" PRIMARY KEY AUTOINCREMENT, "Username" TEXT NOT NULL, "PasswordHash" TEXT NOT NULL, "Role" TEXT NOT NULL, "Status" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL)""",
        """CREATE TABLE "Sources" ("Id" INTEGER NOT NULL CONSTRAINT "PK_Sources" PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL, "Url" TEXT NOT NULL, "Category" TEXT NOT NULL, "Enabled" INTEGER NOT NULL, "Note" TEXT NULL, "ContentType" TEXT NOT NULL, "Level" TEXT NOT NULL, "TagsCsv" TEXT NOT NULL, "Tags" TEXT NOT NULL)""",
        """CREATE TABLE "FreeApiCandidates" ("Id" INTEGER NOT NULL CONSTRAINT "PK_FreeApiCandidates" PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL, "SourceUrl" TEXT NOT NULL, "RawNote" TEXT NULL, "DiscoveredAt" TEXT NOT NULL, "Status" TEXT NOT NULL DEFAULT 'Pending', "ReviewedAt" TEXT NULL)""",
        """CREATE TABLE "ChatSessions" ("Id" INTEGER NOT NULL CONSTRAINT "PK_ChatSessions" PRIMARY KEY AUTOINCREMENT, "ModelName" TEXT NOT NULL, "Title" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL, "UpdatedAt" TEXT NOT NULL)""",
        """CREATE TABLE "ApiTokens" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "UserId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Prefix" TEXT NOT NULL, "TokenHash" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL)""",
        """CREATE TABLE "ChatMessages" ("Id" INTEGER NOT NULL CONSTRAINT "PK_ChatMessages" PRIMARY KEY AUTOINCREMENT, "SessionId" INTEGER NOT NULL, "Role" TEXT NOT NULL, "Content" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL)""",
    };

    private static readonly string[] LegacyRows =
    {
        """INSERT INTO "Users" ("Username","PasswordHash","Role","Status","CreatedAt") VALUES ('alice','hash-a','Admin','Approved','2026-01-01T00:00:00.0000000+00:00'), ('bob','hash-b','User','Approved','2026-01-02T00:00:00.0000000+00:00')""",
        """INSERT INTO "Sources" ("Name","Url","Category","Enabled","Note","ContentType","Level","TagsCsv","Tags") VALUES ('Feed One','https://one.example/rss','News',1,NULL,'News','Beginner','a,b','["a","b"]'), ('Feed Two','https://two.example/rss','Blog',0,'n','News','Advanced','','[]')""",
        """INSERT INTO "ChatSessions" ("ModelName","Title","CreatedAt","UpdatedAt") VALUES ('m1','chat one','2026-01-01T00:00:00.0000000+00:00','2026-01-01T00:00:00.0000000+00:00')""",
        """INSERT INTO "ChatMessages" ("SessionId","Role","Content","CreatedAt") VALUES (1,'user','hello','2026-01-01T00:00:00.0000000+00:00')""",
        """INSERT INTO "FreeApiCandidates" ("Name","SourceUrl","DiscoveredAt") VALUES ('cand','https://c.example','2026-01-01T00:00:00.0000000+00:00')""",
        """INSERT INTO "ApiTokens" ("UserId","Name","Prefix","TokenHash","CreatedAt") VALUES (1,'laptop','ap_abc','HASH','2026-01-01T00:00:00.0000000+00:00')""",
    };

    private static readonly string[] MainTables =
    {
        "ApiTokens", "AuditLog", "ChatMessages", "ChatSessions", "Comments", "ContentCandidates", "DiscoveryRunLog", "ExternalLogins", "Follows",
        "FreeApiCandidates", "FreeApis", "ModelUsage", "OAuthProviderSettings", "PasswordResetTokens", "Sources", "UserProfiles", "UserTwoFactors",
        "Users", "WebSubSubscriptions",
    };

    private static readonly string[] ProductivityTables =
    {
        "BookmarkAnnotations", "BookmarkCollectionEntries", "BookmarkCollections", "SavedSearchHits", "SavedSearchRules", "UserProductivitySettings",
    };

    // ---- (a) fresh database ----

    [Fact]
    public async Task A_fresh_database_gets_every_table_from_migrations_and_records_them()
    {
        var path = NewPath();
        await using (var db = MainDb(path)) Assert.Equal(SchemaMigrationOutcome.Created, await SchemaMigrator.MigrateAsync(db));
        await using (var db = ProductivityDb(path)) Assert.Equal(SchemaMigrationOutcome.Created, await SchemaMigrator.MigrateAsync(db));

        Assert.Equal(MainTables.Concat(ProductivityTables).OrderBy(x => x, StringComparer.Ordinal), Tables(path));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
        Assert.Equal(1, Count(path, $"SELECT COUNT(*) FROM \"{ProductivityDbContext.MigrationsHistoryTable}\""));
        Assert.EndsWith("_InitialCreate", (string)Query(path, "SELECT MigrationId FROM \"__EFMigrationsHistory\"")[0][0]!);
    }

    [Fact]
    public async Task A_fresh_database_has_the_defaults_and_indexes_the_old_code_created()
    {
        var path = NewPath();
        await using (var db = MainDb(path)) await SchemaMigrator.MigrateAsync(db);
        await using (var db = ProductivityDb(path)) await SchemaMigrator.MigrateAsync(db);

        string DefaultOf(string table, string column) => (string?)Query(path, $"SELECT dflt_value FROM pragma_table_info('{table}') WHERE name='{column}'")[0][0] ?? "(none)";
        Assert.Equal("0", DefaultOf("Users", "MustChangePassword"));
        Assert.Equal("0", DefaultOf("Users", "EmailVerified"));
        Assert.Equal("''", DefaultOf("Users", "SecurityStamp"));
        Assert.Equal("0", DefaultOf("Sources", "FullTextFetch"));
        Assert.Equal("0", DefaultOf("Sources", "AiOnly"));
        Assert.Equal("0", DefaultOf("Sources", "IsScrape"));
        Assert.Equal("'read'", DefaultOf("ApiTokens", "Scopes"));
        Assert.Equal("-1", DefaultOf("UserTwoFactors", "LastUsedStep"));
        Assert.Equal("'Pending'", DefaultOf("FreeApiCandidates", "Status"));

        var indexes = Indexes(path);
        foreach (var expected in new[]
        {
            "IX_ApiTokens_TokenHash", "IX_ApiTokens_UserId", "IX_Comments_ArticleLink", "IX_Comments_UserId", "IX_ExternalLogins_Provider_ProviderKey",
            "IX_Follows_Type_Key", "IX_Follows_User_Type_Key", "IX_SavedSearchRules_UserId", "IX_SavedSearchHits_Rule_Link", "IX_SavedSearchHits_User_Created",
            "IX_BookmarkCollections_UserId", "IX_BookmarkCollectionEntries_Collection_Link", "IX_BookmarkCollectionEntries_UserId", "IX_BookmarkAnnotations_User_Link",
        })
            Assert.Contains(expected, indexes);
    }

    [Fact]
    public async Task A_fresh_database_stores_and_reads_rows_through_the_model()
    {
        var path = NewPath();
        await using (var db = MainDb(path))
        {
            await SchemaMigrator.EnsureAsync(db);
            db.Sources.Add(new AiPulse.Models.SourceRecord { Name = "S", Url = "https://s.example", Category = "News", Tags = new[] { "x", "y" }, AiOnly = true });
            db.UserTwoFactors.Add(new AiPulse.Models.UserTwoFactor { UserId = 7, LastUsedStep = 0 });
            await db.SaveChangesAsync();
        }
        await using (var db = MainDb(path))
        {
            var s = await db.Sources.SingleAsync();
            Assert.True(s.AiOnly);
            Assert.False(s.FullTextFetch);
            Assert.Equal(new[] { "x", "y" }, s.Tags);
            Assert.Equal(0, (await db.UserTwoFactors.SingleAsync()).LastUsedStep); // an explicit 0 is stored, not swapped for the -1 default
        }
    }

    // ---- (b) a database built by the old code ----

    [Fact]
    public async Task A_database_built_by_the_old_code_is_baselined_not_recreated_and_keeps_its_rows()
    {
        var path = NewPath();
        Exec(path, LegacyCurrentSchema);
        Exec(path,
            """INSERT INTO "Users" ("Username","PasswordHash","Role","Status","CreatedAt","SecurityStamp","EmailVerified","FailedLoginCount") VALUES ('alice','hash-a','Admin','Approved','2026-01-01T00:00:00.0000000+00:00','stamp-1',0,0)""",
            """INSERT INTO "Sources" ("Name","Url","Category","Enabled","ContentType","Level","TagsCsv","FullTextFetch","IsScrape","Tags","AiOnly") VALUES ('Feed One','https://one.example/rss','News',1,'News','Beginner','a,b',1,0,'["a","b"]',1)""",
            """INSERT INTO "FreeApis" ("Name","Category","FreeTierSummary","Models","RateLimit","SignupUrl","HowToUse","OpenAiCompatible","LastVerified","NeedsReview") VALUES ('API','LLM','free','m','10/min','https://x.example','use',1,'2026-01','0')""");
        Assert.False(Tables(path).Contains("ApiTokens")); // the old code created this one lazily, so a real database may not have it yet
        Assert.Equal(0, Count(path, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE '__EFMigrationsHistory%'"));

        await using (var db = MainDb(path)) Assert.Equal(SchemaMigrationOutcome.Baselined, await SchemaMigrator.MigrateAsync(db));
        await using (var db = ProductivityDb(path)) Assert.Equal(SchemaMigrationOutcome.Baselined, await SchemaMigrator.MigrateAsync(db));

        // History records InitialCreate as applied, and the migration was NOT run over the existing tables.
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
        Assert.Equal(1, Count(path, $"SELECT COUNT(*) FROM \"{ProductivityDbContext.MigrationsHistoryTable}\""));
        // Rows survived untouched.
        Assert.Equal("stamp-1", (string)Query(path, "SELECT SecurityStamp FROM Users WHERE Username='alice'")[0][0]!);
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM Users"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM Sources WHERE Name='Feed One' AND FullTextFetch=1 AND AiOnly=1"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM FreeApis WHERE Name='API'"));
        // The table the old code had not made yet now exists, and the model reads the data.
        Assert.Equal(MainTables.Concat(ProductivityTables).OrderBy(x => x, StringComparer.Ordinal), Tables(path));
        await using var check = MainDb(path);
        Assert.Equal("alice", (await check.Users.SingleAsync()).Username);
        Assert.Equal(new[] { "a", "b" }, (await check.Sources.SingleAsync()).Tags);

        // Inserting works even where a column has no database default (tables the old EnsureCreated made): EF sends false/0 itself.
        check.Sources.Add(new AiPulse.Models.SourceRecord { Name = "Added", Url = "https://added.example", Category = "News" });
        check.Users.Add(new AiPulse.Models.AppUser { Username = "erin", PasswordHash = "h" });
        check.WebSubSubscriptions.Add(new AiPulse.Models.WebSubSubscription { SourceId = 1, Topic = "t", HubUrl = "h", Secret = "s" });
        check.FreeApis.Add(new AiPulse.Models.FreeApiRecord { Name = "n", Category = "c", FreeTierSummary = "f", Models = "m", SignupUrl = "u", LastVerified = "v" });
        await check.SaveChangesAsync();
        Assert.Equal(2, await check.Sources.CountAsync());
    }

    [Fact]
    public async Task A_baselined_database_has_the_same_tables_columns_and_indexes_as_a_freshly_migrated_one()
    {
        var legacy = NewPath();
        Exec(legacy, LegacyCurrentSchema);
        await using (var db = MainDb(legacy)) await SchemaMigrator.MigrateAsync(db);
        await using (var db = ProductivityDb(legacy)) await SchemaMigrator.MigrateAsync(db);

        var fresh = NewPath();
        await using (var db = MainDb(fresh)) await SchemaMigrator.MigrateAsync(db);
        await using (var db = ProductivityDb(fresh)) await SchemaMigrator.MigrateAsync(db);

        var expected = Shape(fresh);
        var actual = Shape(legacy);
        Assert.Equal(expected.Keys, actual.Keys);
        foreach (var table in expected.Keys)
            Assert.True(expected[table].SequenceEqual(actual[table]), $"{table} differs:\nfresh:  {string.Join(" | ", expected[table])}\nlegacy: {string.Join(" | ", actual[table])}");
        Assert.Equal(Indexes(fresh), Indexes(legacy));
    }

    [Fact]
    public async Task A_database_missing_the_newest_columns_and_tables_is_brought_up_to_date_then_baselined()
    {
        var path = NewPath();
        Exec(path, LegacyOldestSchema);
        Exec(path, LegacyRows);

        await using (var db = MainDb(path)) Assert.Equal(SchemaMigrationOutcome.Baselined, await SchemaMigrator.MigrateAsync(db));

        // Existing rows are all still there...
        Assert.Equal(2, Count(path, "SELECT COUNT(*) FROM Users"));
        Assert.Equal(2, Count(path, "SELECT COUNT(*) FROM Sources"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM ChatMessages WHERE Content='hello'"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM FreeApiCandidates WHERE Name='cand' AND Status='Pending'"));
        // ...the new columns exist with the old defaults (MustChangePassword/AiOnly/FullTextFetch 0, Scopes 'read')...
        Assert.Equal(2, Count(path, "SELECT COUNT(*) FROM Users WHERE MustChangePassword=0 AND EmailVerified=0 AND FailedLoginCount=0 AND Email IS NULL"));
        Assert.Equal(2, Count(path, "SELECT COUNT(*) FROM Sources WHERE FullTextFetch=0 AND AiOnly=0 AND IsScrape=0 AND ScrapeItemXPath IS NULL"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM ApiTokens WHERE Scopes='read' AND ExpiresAt IS NULL"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM FreeApiCandidates WHERE SuggestedSummary IS NULL AND SuggestedModels IS NULL"));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM ChatSessions WHERE SystemPrompt IS NULL AND Username IS NULL"));
        // ...every pre-existing user got its own security stamp (not one shared '')...
        Assert.Equal(0, Count(path, "SELECT COUNT(*) FROM Users WHERE SecurityStamp=''"));
        Assert.Equal(2, Count(path, "SELECT COUNT(DISTINCT SecurityStamp) FROM Users"));
        // ...and tables the old code had not created yet are there.
        Assert.Equal(MainTables.OrderBy(x => x, StringComparer.Ordinal), Tables(path));
        Assert.Contains("IX_ApiTokens_TokenHash", Indexes(path));

        // The model can read and write all of it.
        await using var check = MainDb(path);
        Assert.Equal(2, await check.Users.CountAsync());
        Assert.Equal(2, await check.Sources.CountAsync());
        check.Users.Add(new AiPulse.Models.AppUser { Username = "carol", PasswordHash = "h" });
        await check.SaveChangesAsync();
        Assert.Equal(3, await check.Users.CountAsync());
    }

    [Fact]
    public async Task A_legacy_table_missing_a_required_timestamp_column_backfills_a_value_EF_can_read_back()
    {
        // Hypothetical "the old code never had a CreatedAt column" scenario for ApiTokens - proves the general,
        // model-driven fallback (not a hardcoded per-column override) gives a NOT NULL DateTimeOffset column with no
        // migration default a value EF can actually parse back, instead of the empty string the generic
        // storage-type-only fallback ('' for any TEXT column) would otherwise write - which throws a FormatException
        // the next time EF reads that row as a DateTimeOffset.
        var path = NewPath();
        Exec(path, """CREATE TABLE "ApiTokens" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "UserId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Prefix" TEXT NOT NULL, "TokenHash" TEXT NOT NULL)""");
        Exec(path, """INSERT INTO "ApiTokens" ("UserId","Name","Prefix","TokenHash") VALUES (1,'laptop','ap_abc','HASH')""");

        await using (var db = MainDb(path)) Assert.Equal(SchemaMigrationOutcome.Baselined, await SchemaMigrator.MigrateAsync(db));

        // The backfilled value is a real, parseable DateTimeOffset literal, not ''.
        var raw = (string)Query(path, "SELECT CreatedAt FROM ApiTokens")[0][0]!;
        Assert.NotEqual("", raw);
        Assert.True(DateTimeOffset.TryParse(raw, out _));

        // And the model reads it back without throwing - the actual symptom this guards against.
        await using var check = MainDb(path);
        var token = await check.ApiTokens.SingleAsync();
        Assert.Equal(DateTimeOffset.MinValue, token.CreatedAt);
    }

    // ---- (c) already migrated ----

    [Fact]
    public async Task Migrating_twice_is_a_no_op()
    {
        foreach (var legacy in new[] { false, true })
        {
            var path = NewPath();
            if (legacy) Exec(path, LegacyCurrentSchema);
            await using (var db = MainDb(path)) await SchemaMigrator.MigrateAsync(db);
            await using (var db = ProductivityDb(path)) await SchemaMigrator.MigrateAsync(db);
            Exec(path, """INSERT INTO "Users" ("Username","PasswordHash","Role","Status","CreatedAt","EmailVerified","SecurityStamp","FailedLoginCount","MustChangePassword") VALUES ('dave','h','User','Approved','2026-01-01T00:00:00.0000000+00:00',0,'s',0,0)""");

            string Fingerprint() => string.Join("\n", Query(path, "SELECT type, name, sql FROM sqlite_master ORDER BY name").Select(r => string.Join("|", r)))
                + "\n" + string.Join(",", Query(path, "SELECT MigrationId FROM \"__EFMigrationsHistory\"").Select(r => r[0]))
                + "\n" + Count(path, "SELECT COUNT(*) FROM Users");
            var before = Fingerprint();

            await using (var db = MainDb(path)) Assert.Equal(SchemaMigrationOutcome.Migrated, await SchemaMigrator.MigrateAsync(db));
            await using (var db = MainDb(path)) Assert.Equal(SchemaMigrationOutcome.Migrated, await SchemaMigrator.MigrateAsync(db));
            await using (var db = ProductivityDb(path)) Assert.Equal(SchemaMigrationOutcome.Migrated, await SchemaMigrator.MigrateAsync(db));

            Assert.Equal(before, Fingerprint());
        }
    }

    [Fact]
    public async Task EnsureAsync_is_safe_to_call_concurrently_on_a_legacy_database()
    {
        var path = NewPath();
        Exec(path, LegacyCurrentSchema);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var db = MainDb(path);
            await SchemaMigrator.EnsureAsync(db);
        }));
        Assert.Equal(1, Count(path, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
        Assert.Contains("ApiTokens", Tables(path));
    }

    [Fact]
    public async Task EnsureAsync_migrates_again_when_the_database_file_was_deleted_and_recreated()
    {
        var path = NewPath();
        await using (var db = MainDb(path)) await SchemaMigrator.EnsureAsync(db);
        SqliteConnection.ClearAllPools();
        File.Delete(path);
        await using (var db = MainDb(path)) await SchemaMigrator.EnsureAsync(db);
        Assert.Contains("Users", Tables(path));
    }

    // ---- the whole app on a legacy database ----

    [Fact]
    public async Task The_app_boots_on_a_database_built_by_the_old_code_and_keeps_its_data()
    {
        var factory = new E2E.AiPulseAppFactory();
        try
        {
            var dbPath = Path.Combine(factory.ContentRoot, "App_Data", "aipulse.db");
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
            Exec(dbPath, LegacyCurrentSchema);
            Exec(dbPath,
                """INSERT INTO "Users" ("Username","PasswordHash","Role","Status","CreatedAt","SecurityStamp","EmailVerified","FailedLoginCount") VALUES ('legacy-admin','hash','Admin','Approved','2026-01-01T00:00:00.0000000+00:00','s1',0,0)""",
                """INSERT INTO "Sources" ("Name","Url","Category","Enabled","ContentType","Level","TagsCsv","FullTextFetch","IsScrape","Tags","AiOnly") VALUES ('Legacy Feed','https://legacy.example/rss','News',1,'News','Beginner','',0,0,'[]',0)""");

            await ((Xunit.IAsyncLifetime)factory).InitializeAsync();
            using var client = factory.CreateClient();
            var home = await client.GetAsync("/login");
            Assert.True(home.IsSuccessStatusCode, $"GET /login -> {(int)home.StatusCode}");
            factory.AssertNoServerErrors();

            Assert.Equal(1, Count(dbPath, "SELECT COUNT(*) FROM Users WHERE Username='legacy-admin' AND SecurityStamp='s1'"));
            Assert.Equal(1, Count(dbPath, "SELECT COUNT(*) FROM Sources WHERE Name='Legacy Feed'"));
            Assert.Equal(1, Count(dbPath, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\""));
            Assert.Equal(1, Count(dbPath, $"SELECT COUNT(*) FROM \"{ProductivityDbContext.MigrationsHistoryTable}\""));
            Assert.Contains("ApiTokens", Tables(dbPath));
        }
        finally { await ((Xunit.IAsyncLifetime)factory).DisposeAsync(); }
    }
}
