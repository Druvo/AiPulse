using AiPulse.Models;
using Microsoft.EntityFrameworkCore;

namespace AiPulse.Services;

/// <summary>
/// SQLite-backed store for dynamically managed sources, accounts and the rest of the app's data (App_Data/aipulse.db).
/// The schema is owned by EF Core migrations (Migrations/Main); <see cref="Data.SchemaMigrator"/> applies them at startup and
/// baselines databases that were built by the older hand-written CREATE/ALTER TABLE code.
/// </summary>
public sealed class AiPulseDbContext : DbContext
{
    public AiPulseDbContext(DbContextOptions<AiPulseDbContext> options) : base(options) { }

    public DbSet<SourceRecord> Sources => Set<SourceRecord>();
    public DbSet<ModelUsageRecord> ModelUsage => Set<ModelUsageRecord>();
    public DbSet<ChatSessionRecord> ChatSessions => Set<ChatSessionRecord>();
    public DbSet<ChatMessageRecord> ChatMessages => Set<ChatMessageRecord>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<WebSubSubscription> WebSubSubscriptions => Set<WebSubSubscription>();
    public DbSet<FreeApiRecord> FreeApis => Set<FreeApiRecord>();
    public DbSet<FreeApiCandidate> FreeApiCandidates => Set<FreeApiCandidate>();
    public DbSet<DiscoveryRunLogEntry> DiscoveryRunLog => Set<DiscoveryRunLogEntry>();
    public DbSet<ContentCandidate> ContentCandidates => Set<ContentCandidate>();
    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<OAuthProviderSettings> OAuthProviderSettings => Set<OAuthProviderSettings>();
    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();
    public DbSet<FollowRecord> Follows => Set<FollowRecord>();
    public DbSet<CommentRecord> Comments => Set<CommentRecord>();
    public DbSet<UserProfileRecord> UserProfiles => Set<UserProfileRecord>();
    public DbSet<UserTwoFactor> UserTwoFactors => Set<UserTwoFactor>();
    /// <summary>Schema only - ApiTokenService uses plain SQL; see <see cref="ApiTokenRecord"/>.</summary>
    public DbSet<ApiTokenRecord> ApiTokens => Set<ApiTokenRecord>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Column defaults and indexes below mirror what the old hand-written DDL created, so databases built by that code and
        // databases built by the InitialCreate migration have the same shape.
        b.Entity<SourceRecord>(e =>
        {
            e.Property(x => x.FullTextFetch).HasDefaultValue(false);
            e.Property(x => x.AiOnly).HasDefaultValue(false);
            e.Property(x => x.IsScrape).HasDefaultValue(false);
        });

        b.Entity<AppUser>(e =>
        {
            e.Property(x => x.EmailVerified).HasDefaultValue(false);
            e.Property(x => x.SecurityStamp).HasDefaultValue("");
            e.Property(x => x.FailedLoginCount).HasDefaultValue(0);
            e.Property(x => x.MustChangePassword).HasDefaultValue(false);
        });

        b.Entity<OAuthProviderSettings>(e =>
        {
            e.Property(x => x.Enabled).HasDefaultValue(false);
            e.Property(x => x.ClientId).HasDefaultValue("");
            e.Property(x => x.ClientSecret).HasDefaultValue("");
        });

        b.Entity<ExternalLogin>().HasIndex(x => new { x.Provider, x.ProviderKey }).IsUnique().HasDatabaseName("IX_ExternalLogins_Provider_ProviderKey");

        b.Entity<FollowRecord>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.FollowType, x.FollowKey }).IsUnique().HasDatabaseName("IX_Follows_User_Type_Key");
            e.HasIndex(x => new { x.FollowType, x.FollowKey }).HasDatabaseName("IX_Follows_Type_Key");
        });

        b.Entity<CommentRecord>(e =>
        {
            e.HasIndex(x => x.ArticleLink).HasDatabaseName("IX_Comments_ArticleLink");
            e.HasIndex(x => x.UserId).HasDatabaseName("IX_Comments_UserId");
        });

        b.Entity<WebSubSubscription>().Property(x => x.FailCount).HasDefaultValue(0);

        b.Entity<FreeApiRecord>(e =>
        {
            e.Property(x => x.RateLimit).HasDefaultValue("");
            e.Property(x => x.HowToUse).HasDefaultValue("");
            e.Property(x => x.OpenAiCompatible).HasDefaultValue(false);
            e.Property(x => x.NeedsReview).HasDefaultValue(false);
        });
        b.Entity<FreeApiCandidate>().Property(x => x.Status).HasDefaultValue("Pending");
        b.Entity<DiscoveryRunLogEntry>(e =>
        {
            e.Property(x => x.CandidatesFound).HasDefaultValue(0);
            e.Property(x => x.EntriesFlagged).HasDefaultValue(0);
        });
        b.Entity<ContentCandidate>().Property(x => x.Status).HasDefaultValue("Pending");

        b.Entity<UserTwoFactor>(e =>
        {
            e.Property(x => x.Enabled).HasDefaultValue(false);
            e.Property(x => x.SecretProtected).HasDefaultValue("");
            e.Property(x => x.LastUsedStep).HasDefaultValue(-1L); // -1 = "no TOTP step used yet"
            e.Property(x => x.FailedAttempts).HasDefaultValue(0);
            e.Property(x => x.RecoveryCodeHashes).HasDefaultValue("");
        });

        b.Entity<ApiTokenRecord>(e =>
        {
            e.Property(x => x.Scopes).HasDefaultValue("read");
            e.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("IX_ApiTokens_TokenHash");
            e.HasIndex(x => x.UserId).HasDatabaseName("IX_ApiTokens_UserId");
        });

        // The defaults above exist for the DDL only (they are what lets a column be added to a table that already has rows). EF must
        // still send every value itself: by default it omits a property equal to its CLR default (false, 0) and leaves the insert to the
        // database default, which databases built by the old EnsureCreated code do not have (NOT NULL, no DEFAULT) - that would fail.
        foreach (var property in b.Model.GetEntityTypes().SelectMany(t => t.GetProperties()).Where(p => p.FindAnnotation(Microsoft.EntityFrameworkCore.Metadata.RelationalAnnotationNames.DefaultValue) is not null || p.FindAnnotation(Microsoft.EntityFrameworkCore.Metadata.RelationalAnnotationNames.DefaultValueSql) is not null))
            property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
    }
}
