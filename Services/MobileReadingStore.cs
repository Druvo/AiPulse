using System.Text.Json;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// Per-user bookmarks/read-state for the mobile API. Reads and writes the exact same
/// App_Data/users/{username}/reading-state.json file <see cref="ReadingStateService"/> uses, so bookmarks
/// made in the app show up on the website and vice versa - but doesn't depend on
/// ReadingStateService itself, since that resolves "who's signed in" via Blazor's
/// AuthenticationStateProvider (tied to a Server-render circuit), which an ASP.NET Core Web API
/// controller under JWT bearer auth never has. Loads fresh from disk on every call instead of caching
/// in memory for a circuit's lifetime, since a singleton here could otherwise go stale across requests
/// from different users.
/// </summary>
public sealed class MobileReadingStore
{
    private readonly string _usersDir;

    public MobileReadingStore(IWebHostEnvironment env)
    {
        _usersDir = Path.Combine(env.ContentRootPath, "App_Data", "users");
    }

    private static string SanitizeForPath(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.ToLowerInvariant();
    }

    private string PathFor(string username)
    {
        var dir = Path.Combine(_usersDir, SanitizeForPath(username));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "reading-state.json");
    }

    private ReadingState Load(string username)
    {
        var path = PathFor(username);
        lock (ReadingStateFile.LockFor(path)) return ReadingStateFile.Read(path);
    }

    /// <summary>Locked read-modify-write on the shared per-user file (same lock ReadingStateService uses).</summary>
    private void Mutate(string username, Action<ReadingState> mutate) =>
        ReadingStateFile.Mutate(PathFor(username), mutate);

    public IReadOnlyList<BookmarkItem> GetBookmarks(string username) =>
        Load(username).Bookmarks.OrderByDescending(b => b.SavedAt).ToList();

    public bool IsBookmarked(string username, string link) =>
        Load(username).Bookmarks.Any(b => b.Link == link);

    public bool IsRead(string username, string link) =>
        Load(username).ReadLinks.Contains(link);

    /// <summary>Adds or removes a bookmark. Returns the new bookmarked state.</summary>
    public bool ToggleBookmark(string username, BookmarkRequestData item)
    {
        var nowBookmarked = false;
        Mutate(username, state =>
        {
            var existing = state.Bookmarks.FirstOrDefault(b => b.Link == item.Link);
            if (existing is not null)
            {
                state.Bookmarks.Remove(existing);
                nowBookmarked = false;
                return;
            }

            state.Bookmarks.Add(new BookmarkItem
            {
                Title = item.Title,
                Link = item.Link,
                SourceName = item.SourceName,
                Category = item.Category,
                ContentType = item.ContentType,
                Level = item.Level,
                Tags = item.Tags,
                SavedAt = DateTimeOffset.Now,
                Summary = item.Summary,
                ImageUrl = item.ImageUrl
            });
            nowBookmarked = true;
        });
        return nowBookmarked;
    }

    public void RemoveBookmark(string username, string link) =>
        Mutate(username, state =>
        {
            var existing = state.Bookmarks.FirstOrDefault(b => b.Link == link);
            if (existing is not null) state.Bookmarks.Remove(existing);
        });

    public void MarkRead(string username, string link) =>
        Mutate(username, state => state.ReadLinks.Add(link));
}

/// <summary>Plain data carrier so <see cref="MobileReadingStore"/> doesn't need to depend on the API
/// layer's request model.</summary>
public sealed record BookmarkRequestData(
    string Title, string Link, string SourceName, string Category,
    string ContentType, string Level, string[] Tags, string? Summary, string? ImageUrl);
