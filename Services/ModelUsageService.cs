using AiPulse.Models;
using Microsoft.EntityFrameworkCore;

namespace AiPulse.Services;

/// <summary>
/// Tracks which Ollama models the user has pulled or chatted with, so the Explore page can offer a
/// "previously used" quick-pull shortcut even after a model's been deleted locally. Backed by the same
/// SQLite DB as Sources; since the app uses EnsureCreated (not full migrations), this table is added to
/// already-existing databases via a one-time raw-SQL check rather than relying on EnsureCreated (which
/// only creates the whole schema for a brand-new DB file, not incremental tables for existing ones).
/// </summary>
public sealed class ModelUsageService
{
    private readonly IDbContextFactory<AiPulseDbContext> _dbFactory;

    public ModelUsageService(IDbContextFactory<AiPulseDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task RecordUsageAsync(string slug)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var existing = await db.ModelUsage.FirstOrDefaultAsync(m => m.Slug == slug);
        if (existing is null)
            db.ModelUsage.Add(new ModelUsageRecord { Slug = slug, LastUsedAt = DateTimeOffset.Now });
        else
            existing.LastUsedAt = DateTimeOffset.Now;

        await db.SaveChangesAsync();
    }

    public async Task<List<ModelUsageRecord>> GetRecentAsync(int take = 10)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        // SQLite's EF provider can't translate ORDER BY on DateTimeOffset - order client-side instead
        // (this table stays small, so pulling it all into memory first is cheap).
        var all = await db.ModelUsage.ToListAsync();
        return all.OrderByDescending(m => m.LastUsedAt).Take(take).ToList();
    }


    /// <summary>The schema is owned by EF Core migrations; this applies them once per database (see <see cref="Data.SchemaMigrator"/>).</summary>
    private static Task EnsureSchemaAsync(AiPulseDbContext db) => Data.SchemaMigrator.EnsureAsync(db);
}
