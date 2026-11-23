using AiPulse.Models;

namespace AiPulse.Services;

public sealed partial class ReadingStateService
{
    public IReadOnlyList<BookmarkItem> Bookmarks
    {
        get { EnsureLoaded(); lock (_lock) return _state!.Bookmarks.OrderByDescending(b => b.SavedAt).ToList(); }
    }

    public bool IsBookmarked(string link)
    {
        EnsureLoaded();
        lock (_lock) return _state!.Bookmarks.Any(b => b.Link == link);
    }

    /// <summary>Adds or removes a bookmark. Returns the new bookmarked state.</summary>
    public bool ToggleBookmark(FeedItem item)
    {
        EnsureLoaded();
        lock (_lock)
        {
            var existing = _state!.Bookmarks.FirstOrDefault(b => b.Link == item.Link);
            if (existing is not null)
            {
                _state.Bookmarks.Remove(existing);
                Save();
                return false;
            }
            _state.Bookmarks.Add(new BookmarkItem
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
            Save();
            return true;
        }
    }

    public void RemoveBookmark(string link)
    {
        EnsureLoaded();
        lock (_lock)
        {
            var existing = _state!.Bookmarks.FirstOrDefault(b => b.Link == link);
            if (existing is not null) { _state.Bookmarks.Remove(existing); Save(); }
        }
    }

    /// <summary>
    /// Adds a bookmark for a link that isn't necessarily in AiPulse's own feed history - used by the read-it-later
    /// importer (Pocket/Instapaper/browser bookmark exports) and the quick-capture bookmarklet. Unlike
    /// <see cref="ToggleBookmark"/> this never removes an existing bookmark; it's a no-op (returns false) if the
    /// link is already saved, so re-importing the same export file twice doesn't duplicate anything.
    /// </summary>
    public bool AddExternalBookmark(string title, string link, DateTimeOffset? savedAt = null, string[]? tags = null)
    {
        EnsureLoaded();
        lock (_lock)
        {
            if (_state!.Bookmarks.Any(b => b.Link == link)) return false;
            _state.Bookmarks.Add(new BookmarkItem
            {
                Title = string.IsNullOrWhiteSpace(title) ? link : title,
                Link = link,
                SourceName = "Imported",
                Tags = tags ?? Array.Empty<string>(),
                SavedAt = savedAt ?? DateTimeOffset.Now
            });
            Save();
            return true;
        }
    }
}
