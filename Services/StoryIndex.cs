namespace AiPulse.Services;

/// <summary>
/// Answers "which stored titles are the same story as this one?" without comparing against every one of them. Two title keys can
/// only match if they share words, so each entry is filed under each of its words and the day it was published; a lookup reads the
/// few lists for its own words and days, and counts how often each entry turns up, which is the number of words in common.
/// Same story: the words in common are at least <see cref="FeedDeduplicator.FuzzyDuplicateThreshold"/> of the shorter title's,
/// and the two are within <see cref="FeedDeduplicator.SameStoryWindow"/>. Comparing all pairs took minutes once the history
/// reached tens of thousands of items.
/// </summary>
internal sealed class StoryIndex<T> where T : notnull
{
    private sealed record Entry(int Order, string[] Words, DateTimeOffset Published, T Value);

    private static readonly int WindowDays = (int)Math.Ceiling(FeedDeduplicator.SameStoryWindow.TotalDays);

    private readonly Dictionary<(string Word, int Day), List<Entry>> _lists = new();
    private readonly Dictionary<T, Entry> _entries = new();
    private int _added;

    private static int Day(DateTimeOffset at) => (int)(at.UtcTicks / TimeSpan.TicksPerDay);

    /// <summary>Files <paramref name="value"/> under a <see cref="FeedDeduplicator.TitleKey"/>, replacing what was filed for it before.</summary>
    public void Add(T value, string key, DateTimeOffset published)
    {
        Remove(value);
        var entry = new Entry(_added++, key.Split(' '), published, value);
        _entries[value] = entry;
        var day = Day(published);
        foreach (var word in entry.Words)
        {
            if (!_lists.TryGetValue((word, day), out var list)) _lists[(word, day)] = list = new();
            list.Add(entry);
        }
    }

    public void Remove(T value)
    {
        if (!_entries.Remove(value, out var entry)) return;
        var day = Day(entry.Published);
        foreach (var word in entry.Words)
            if (_lists.TryGetValue((word, day), out var list) && list.Remove(entry) && list.Count == 0)
                _lists.Remove((word, day));
    }

    /// <summary>Every entry that is the same story, in the order they were added.</summary>
    public List<T> Matches(string key, DateTimeOffset published)
    {
        var words = key.Split(' ');
        var day = Day(published);
        var shared = new Dictionary<Entry, int>(ReferenceEqualityComparer.Instance);
        foreach (var word in words)
            for (var d = day - WindowDays; d <= day + WindowDays; d++)
                if (_lists.TryGetValue((word, d), out var list))
                    foreach (var entry in list)
                        shared[entry] = shared.GetValueOrDefault(entry) + 1;

        return shared
            .Where(p => (double)p.Value / Math.Min(words.Length, p.Key.Words.Length) >= FeedDeduplicator.FuzzyDuplicateThreshold
                        && (p.Key.Published - published).Duration() <= FeedDeduplicator.SameStoryWindow)
            .OrderBy(p => p.Key.Order)
            .Select(p => p.Key.Value)
            .ToList();
    }
}
