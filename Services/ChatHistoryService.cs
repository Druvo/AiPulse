using AiPulse.Models;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;

namespace AiPulse.Services;

/// <summary>
/// Persists Playground chat sessions and their messages in SQLite, scoped to the signed-in user, so old
/// conversations survive app restarts and each account only sees its own history. Registered Scoped (one
/// instance per circuit) so the resolved username stays correct per signed-in user. Same EnsureCreated
/// caveat as other DB-backed services here: existing databases don't automatically gain new
/// tables/columns, so schema is reconciled with a one-time raw-SQL check on first use.
/// </summary>
public sealed class ChatHistoryService
{
    private readonly IDbContextFactory<AiPulseDbContext> _dbFactory;
    private readonly AuthenticationStateProvider _authProvider;
    private string? _username;

    public ChatHistoryService(IDbContextFactory<AiPulseDbContext> dbFactory, AuthenticationStateProvider authProvider)
    {
        _dbFactory = dbFactory;
        _authProvider = authProvider;
    }

    private async Task<string> GetUsernameAsync()
    {
        if (_username is not null) return _username;
        var state = await _authProvider.GetAuthenticationStateAsync();
        return _username = state.User.Identity?.Name ?? "anonymous";
    }

    public async Task<List<ChatSessionRecord>> GetSessionsAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var username = await GetUsernameAsync();
        var all = await db.ChatSessions.Where(s => s.Username == username).ToListAsync();
        return all.OrderByDescending(s => s.UpdatedAt).ToList();
    }

    public async Task<List<ChatMessageRecord>> GetMessagesAsync(int sessionId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var msgs = await db.ChatMessages.Where(m => m.SessionId == sessionId).ToListAsync();
        return msgs.OrderBy(m => m.Id).ToList();
    }

    public async Task<ChatSessionRecord> CreateSessionAsync(string modelName, string? systemPrompt = null)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var now = DateTimeOffset.Now;
        var session = new ChatSessionRecord
        {
            ModelName = modelName,
            Title = "New chat",
            SystemPrompt = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt.Trim(),
            Username = await GetUsernameAsync(),
            CreatedAt = now,
            UpdatedAt = now
        };
        db.ChatSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    public async Task RenameSessionAsync(int sessionId, string title)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var session = await db.ChatSessions.FindAsync(sessionId);
        if (session is not null)
        {
            session.Title = string.IsNullOrWhiteSpace(title) ? session.Title : title.Trim();
            await db.SaveChangesAsync();
        }
    }

    public async Task<ChatMessageRecord> AddMessageAsync(int sessionId, string role, string content)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var message = new ChatMessageRecord { SessionId = sessionId, Role = role, Content = content, CreatedAt = DateTimeOffset.Now };
        db.ChatMessages.Add(message);

        var session = await db.ChatSessions.FindAsync(sessionId);
        if (session is not null)
        {
            session.UpdatedAt = DateTimeOffset.Now;
            if (session.Title == "New chat" && role == "user")
                session.Title = content.Length > 50 ? content[..50] + "…" : content;
        }

        await db.SaveChangesAsync();
        return message;
    }

    public async Task DeleteMessageAsync(int messageId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var message = await db.ChatMessages.FindAsync(messageId);
        if (message is not null)
        {
            db.ChatMessages.Remove(message);
            await db.SaveChangesAsync();
        }
    }

    public async Task DeleteSessionAsync(int sessionId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await EnsureSchemaAsync(db);

        var msgs = db.ChatMessages.Where(m => m.SessionId == sessionId);
        db.ChatMessages.RemoveRange(msgs);

        var session = await db.ChatSessions.FindAsync(sessionId);
        if (session is not null) db.ChatSessions.Remove(session);

        await db.SaveChangesAsync();
    }


    /// <summary>The schema is owned by EF Core migrations; this applies them once per database (see <see cref="Data.SchemaMigrator"/>).</summary>
    private static Task EnsureSchemaAsync(AiPulseDbContext db) => Data.SchemaMigrator.EnsureAsync(db);

}
