namespace AiPulse.Models;

/// <summary>
/// Schema-only mapping of the ApiTokens table. <see cref="Services.Api.ApiTokenService"/> reads and writes the table with plain SQL
/// (it stores timestamps as round-trip ISO strings), so nothing queries this entity; it exists so the EF model, and therefore the
/// migrations, own the table definition.
/// </summary>
public sealed class ApiTokenRecord
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public required string Name { get; set; }
    public required string Prefix { get; set; }
    public required string TokenHash { get; set; }
    public string Scopes { get; set; } = "read";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
