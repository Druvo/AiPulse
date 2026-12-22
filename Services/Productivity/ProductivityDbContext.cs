using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AiPulse.Services.Productivity;

/// <summary>
/// The productivity features' own tables (saved searches + alert dedupe, bookmark collections/notes, digest and onboarding settings),
/// in the same App_Data/aipulse.db as everything else. A separate DbContext (rather than more DbSets on AiPulseDbContext) keeps these
/// features self-contained; the schema is owned by EF Core migrations (Migrations/Productivity), applied by <see cref="Data.SchemaMigrator"/>, which also
/// baselines databases whose tables were made by the old hand-written CREATE TABLE IF NOT EXISTS code.
/// </summary>
public sealed class ProductivityDbContext : DbContext
{
    /// <summary>Own history table: this context shares aipulse.db with <see cref="AiPulseDbContext"/>, and each tracks its own migrations.</summary>
    public const string MigrationsHistoryTable = "__EFMigrationsHistory_Productivity";

    public ProductivityDbContext(DbContextOptions<ProductivityDbContext> options) : base(options) { }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseSqlite(o => o.MigrationsHistoryTable(MigrationsHistoryTable));

    public DbSet<SavedSearchRule> SavedSearchRules => Set<SavedSearchRule>();
    public DbSet<SavedSearchHit> SavedSearchHits => Set<SavedSearchHit>();
    public DbSet<BookmarkCollection> BookmarkCollections => Set<BookmarkCollection>();
    public DbSet<BookmarkCollectionEntry> BookmarkCollectionEntries => Set<BookmarkCollectionEntry>();
    public DbSet<BookmarkAnnotation> BookmarkAnnotations => Set<BookmarkAnnotation>();
    public DbSet<UserProductivitySettings> UserProductivitySettings => Set<UserProductivitySettings>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<SavedSearchRule>().ToTable("SavedSearchRules").HasIndex(x => x.UserId).HasDatabaseName("IX_SavedSearchRules_UserId");
        b.Entity<SavedSearchHit>().ToTable("SavedSearchHits");
        b.Entity<SavedSearchHit>().HasIndex(x => new { x.RuleId, x.LinkHash }).IsUnique().HasDatabaseName("IX_SavedSearchHits_Rule_Link");
        b.Entity<SavedSearchHit>().HasIndex(x => new { x.UserId, x.CreatedUtc }).HasDatabaseName("IX_SavedSearchHits_User_Created");
        b.Entity<BookmarkCollection>().ToTable("BookmarkCollections").HasIndex(x => x.UserId).HasDatabaseName("IX_BookmarkCollections_UserId");
        b.Entity<BookmarkCollectionEntry>().ToTable("BookmarkCollectionEntries");
        b.Entity<BookmarkCollectionEntry>().HasIndex(x => new { x.CollectionId, x.Link }).IsUnique().HasDatabaseName("IX_BookmarkCollectionEntries_Collection_Link");
        b.Entity<BookmarkCollectionEntry>().HasIndex(x => x.UserId).HasDatabaseName("IX_BookmarkCollectionEntries_UserId");
        b.Entity<BookmarkAnnotation>().ToTable("BookmarkAnnotations").HasIndex(x => new { x.UserId, x.Link }).IsUnique().HasDatabaseName("IX_BookmarkAnnotations_User_Link");
        b.Entity<UserProductivitySettings>().ToTable("UserProductivitySettings").HasKey(s => s.UserId);
        b.Entity<UserProductivitySettings>().Property(s => s.UserId).ValueGeneratedNever();

        // SQLite stores DateTime as text with no kind; everything here is written as UTC, so say so on the way back out.
        var utc = new ValueConverter<DateTime, DateTime>(v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        var utcNullable = new ValueConverter<DateTime?, DateTime?>(
            v => v == null ? null : (v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime()),
            v => v == null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));
        foreach (var entity in b.Model.GetEntityTypes())
        foreach (var prop in entity.GetProperties())
        {
            if (prop.ClrType == typeof(DateTime)) prop.SetValueConverter(utc);
            else if (prop.ClrType == typeof(DateTime?)) prop.SetValueConverter(utcNullable);
        }
    }

    /// <summary>Applies this context's migrations (or baselines a database built by the old hand-written DDL). Idempotent.</summary>
    public Task EnsureSchemaAsync(CancellationToken ct = default) => Data.SchemaMigrator.EnsureAsync(this, ct);
}

/// <summary>Hands out contexts with the schema guaranteed to exist. Singleton; the bootstrap runs once per process.</summary>
public sealed class ProductivityDb
{
    private readonly IDbContextFactory<ProductivityDbContext> _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _ready;

    public ProductivityDb(IDbContextFactory<ProductivityDbContext> factory) => _factory = factory;

    public async Task<ProductivityDbContext> OpenAsync(CancellationToken ct = default)
    {
        var db = await _factory.CreateDbContextAsync(ct);
        if (_ready) return db;
        await _gate.WaitAsync(ct);
        try
        {
            if (!_ready)
            {
                await db.EnsureSchemaAsync(ct);
                _ready = true;
            }
        }
        finally { _gate.Release(); }
        return db;
    }
}
