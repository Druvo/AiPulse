using System.Text.Json;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// Persists a deduped, rolling history of feed items to disk so the Timeline page has real
/// multi-week data to show, beyond whatever the 15-min live feed cache currently holds.
/// </summary>
public sealed class FeedHistoryService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly TimeSpan RetainFor = TimeSpan.FromDays(90);

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, FeedItem> _byLink;
    // Normalised-title key per stored link, so "have we already got this story?" does not re-tokenise every stored title.
    private Dictionary<string, (string Key, DateTimeOffset Published)>? _keys;

    public FeedHistoryService(IWebHostEnvironment env)
    {
        var dir = Path.Combine(env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "feed-history.json");
        _byLink = Load();
    }

    /// <summary>Raised after a Record() that actually added or removed items, once the history is saved. Lets the dashboard offer "N new items" without a reload.</summary>
    public event Action? Changed;

    public IReadOnlyList<FeedItem> Items
    {
        get { lock (_lock) return _byLink.Values.OrderByDescending(i => i.Published).ToList(); }
    }

    private Dictionary<string, (string Key, DateTimeOffset Published)> EnsureKeys()
    {
        if (_keys is not null) return _keys;
        _keys = new();
        foreach (var (link, item) in _byLink)
            if (FeedDeduplicator.TitleKey(item.Title) is { } k) _keys[link] = (k, item.Published);
        return _keys;
    }

    private static string? FindSameStory(Dictionary<string, (string Key, DateTimeOffset Published)> keys, string key, DateTimeOffset published)
    {
        foreach (var (link, other) in keys)
        {
            if ((other.Published - published).Duration() > FeedDeduplicator.SameStoryWindow) continue;
            if (FeedDeduplicator.KeysMatch(key, other.Key)) return link;
        }
        return null;
    }

    /// <summary>Adds any not-yet-seen items (by link) and prunes anything older than the retention window.</summary>
    public void Record(IEnumerable<FeedItem> items)
    {
        bool changed;
        lock (_lock)
        {
            changed = false;
            var keys = EnsureKeys();
            foreach (var item in items)
            {
                if (string.IsNullOrEmpty(item.Link) || _byLink.ContainsKey(item.Link))
                    continue;

                // The live pass only dedupes within one poll. The same story reported by another source in a LATER poll (after the
                // first copy has dropped out of its own feed) used to be stored as a second item, so it showed up twice. Fold it
                // into the stored copy instead, remembering the extra source the way the live "+N" badge does.
                var key = FeedDeduplicator.TitleKey(item.Title);
                if (key is not null && FindSameStory(keys, key, item.Published) is { } existingLink)
                {
                    var existing = _byLink[existingLink];
                    var known = existing.AlsoSeenOn.Append(existing.SourceName);
                    if (!known.Contains(item.SourceName, StringComparer.OrdinalIgnoreCase))
                    {
                        _byLink[existingLink] = existing with { AlsoSeenOn = existing.AlsoSeenOn.Append(item.SourceName).ToArray() };
                        changed = true;
                    }
                    continue;
                }

                _byLink[item.Link] = item;
                if (key is not null) keys[item.Link] = (key, item.Published);
                changed = true;
            }

            var cutoff = DateTimeOffset.Now - RetainFor;
            foreach (var key in _byLink.Where(kv => kv.Value.Published < cutoff).Select(kv => kv.Key).ToList())
            {
                _byLink.Remove(key);
                keys.Remove(key);
                changed = true;
            }

            if (changed) Save();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>
    /// One-time clean-up of duplicates stored before <see cref="Record"/> learned to fold them: walks the history oldest-first and folds
    /// every item that is the same story (same rule and 3-day window as the live pass) into the first copy, keeping the extra source
    /// names in AlsoSeenOn. Returns how many items were folded away. Idempotent - a second call finds nothing to do.
    /// </summary>
    public int ConsolidateDuplicates()
    {
        int folded = 0;
        lock (_lock)
        {
            var kept = new Dictionary<string, FeedItem>();
            var keys = new Dictionary<string, (string Key, DateTimeOffset Published)>();
            foreach (var item in _byLink.Values.OrderBy(i => i.Published))
            {
                var key = FeedDeduplicator.TitleKey(item.Title);
                if (key is not null && FindSameStory(keys, key, item.Published) is { } keptLink)
                {
                    var existing = kept[keptLink];
                    var known = existing.AlsoSeenOn.Append(existing.SourceName);
                    var extras = item.AlsoSeenOn.Append(item.SourceName).Where(s => !known.Contains(s, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
                    kept[keptLink] = existing with { AlsoSeenOn = existing.AlsoSeenOn.Concat(extras).ToArray() };
                    folded++;
                    continue;
                }
                kept[item.Link] = item;
                if (key is not null) keys[item.Link] = (key, item.Published);
            }

            if (folded > 0)
            {
                _byLink.Clear();
                foreach (var (link, item) in kept) _byLink[link] = item;
                _keys = keys;
                Save();
            }
        }
        if (folded > 0) Changed?.Invoke();
        return folded;
    }

    /// <summary>Removes stored items matching <paramref name="remove"/> (e.g. low-quality posts recorded before a filter existed). Returns how many.</summary>
    public int PruneWhere(Func<FeedItem, bool> remove)
    {
        int removed;
        lock (_lock)
        {
            var doomed = _byLink.Where(kv => remove(kv.Value)).Select(kv => kv.Key).ToList();
            foreach (var link in doomed) { _byLink.Remove(link); _keys?.Remove(link); }
            removed = doomed.Count;
            if (removed > 0) Save();
        }
        if (removed > 0) Changed?.Invoke();
        return removed;
    }

    /// <summary>
    /// One-time repair for items recorded before the "(untitled)" fix (<see cref="FeedAggregatorService.DeriveTitle"/>)
    /// - re-derives a title from the stored summary/source instead of the frozen placeholder. Safe to call on every
    /// startup: a no-op once every stale item has been fixed.
    /// </summary>
    public int RepairUntitledTitles()
    {
        lock (_lock)
        {
            var fixedCount = 0;
            foreach (var key in _byLink.Keys.ToList())
            {
                var item = _byLink[key];
                if (item.Title != "(untitled)") continue;

                var newTitle = FeedAggregatorService.DeriveTitle(null, item.Summary, item.SourceName);
                if (newTitle == item.Title) continue;

                _byLink[key] = item with { Title = newTitle };
                fixedCount++;
            }
            if (fixedCount > 0) Save();
            return fixedCount;
        }
    }

    private Dictionary<string, FeedItem> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var list = JsonSerializer.Deserialize<List<FeedItem>>(File.ReadAllText(_path));
                if (list is not null)
                    return list.Where(i => !string.IsNullOrEmpty(i.Link)).ToDictionary(i => i.Link, i => i);
            }
        }
        catch { /* corrupt file -> start fresh */ }
        return new Dictionary<string, FeedItem>();
    }

    private void Save()
    {
        // Caller holds _lock.
        File.WriteAllText(_path, JsonSerializer.Serialize(_byLink.Values.ToList(), JsonOpts));
    }
}
