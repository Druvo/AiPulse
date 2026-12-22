using System.Security.Cryptography;
using System.Text.Json;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// "Quick capture" bookmarklet support: a user drags a link to their bookmarks bar, and clicking it on any page
/// saves that page to their Reading List without opening AiPulse first. Same shape as <c>ReadingStateService.Fever.cs</c>
/// - the capture endpoint is anonymous at the ASP.NET Core level (a bookmarklet running on an arbitrary third-party
/// page can't send our login cookie), so auth is a per-user token checked by hand, and the cross-user helpers below
/// operate directly on a specific user's file by key rather than "the current circuit's user".
/// </summary>
public sealed partial class ReadingStateService
{
    public string? CaptureKey
    {
        get { EnsureLoaded(); lock (_lock) return _state!.CaptureKey; }
    }

    /// <summary>Generates a new capture key, replacing any existing one (old bookmarklets stop working). Returns the plaintext key.</summary>
    public string GenerateCaptureKey()
    {
        EnsureLoaded();
        lock (_lock)
        {
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            _state!.CaptureKey = key;
            Save();
            UserKeyIndex.Invalidate(); // after the save, so a rescan can never read the file before the new key is in it
            return key;
        }
    }

    public void ClearCaptureKey()
    {
        EnsureLoaded();
        lock (_lock) { _state!.CaptureKey = null; Save(); UserKeyIndex.Invalidate(); }
    }

    /// <summary>Finds which user's sanitized folder key owns this capture key, or null.</summary>
    public static string? FindUserKeyByCaptureKey(IWebHostEnvironment env, string? key)
    {
        var usersDir = Path.Combine(env.ContentRootPath, "App_Data", "users");
        return UserKeyIndex.For(usersDir, "capture", st => st.CaptureKey, StringComparer.Ordinal).Find(usersDir, key);
    }

    /// <summary>Saves a captured link for a specific user by folder key. Returns false if already bookmarked.</summary>
    public static bool AddExternalBookmarkForUserKey(IWebHostEnvironment env, string userKey, string title, string link)
    {
        var added = false;
        MutateUserFile(env, userKey, state =>
        {
            if (state.Bookmarks.Any(b => b.Link == link)) return;
            state.Bookmarks.Add(new BookmarkItem
            {
                Title = string.IsNullOrWhiteSpace(title) ? link : title,
                Link = link,
                SourceName = "Captured",
                SavedAt = DateTimeOffset.Now
            });
            added = true;
        });
        return added;
    }
}
