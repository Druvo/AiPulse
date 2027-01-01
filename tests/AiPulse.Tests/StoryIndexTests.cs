using AiPulse.Services;
using Xunit;

namespace AiPulse.Tests;

public class StoryIndexTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The rule, applied the slow and obvious way: half of the shorter title's words shared, within three days.</summary>
    private static bool SameStory(string a, DateTimeOffset aAt, string b, DateTimeOffset bAt)
    {
        var x = a.Split(' ');
        var y = b.Split(' ');
        return (aAt - bAt).Duration() <= TimeSpan.FromDays(3) && (double)x.Intersect(y).Count() / Math.Min(x.Length, y.Length) >= 0.5;
    }

    // A small vocabulary and a narrow span of time, so that matches, near misses and day boundaries all come up often.
    private static (string Key, DateTimeOffset At) Any(Random random)
    {
        var words = Enumerable.Range(0, 12).OrderBy(_ => random.Next()).Take(random.Next(3, 8)).Select(i => "word" + i);
        return (string.Join(' ', words), Now.AddHours(-random.Next(0, 240)));
    }

    [Fact]
    public void Finds_exactly_what_comparing_every_pair_would_find_in_the_order_added()
    {
        var random = new Random(1);
        var index = new StoryIndex<int>();
        var stored = Enumerable.Range(0, 600).Select(_ => Any(random)).ToList();
        for (var i = 0; i < stored.Count; i++) index.Add(i, stored[i].Key, stored[i].At);
        var removed = Enumerable.Range(0, stored.Count).Where(i => i % 7 == 0).ToHashSet();
        foreach (var i in removed) index.Remove(i);

        for (var n = 0; n < 300; n++)
        {
            var (key, at) = Any(random);
            var expected = Enumerable.Range(0, stored.Count).Where(i => !removed.Contains(i) && SameStory(key, at, stored[i].Key, stored[i].At));

            Assert.Equal(expected, index.Matches(key, at));
        }
    }

    [Fact]
    public void Exactly_three_days_apart_still_matches_across_any_time_of_day()
    {
        var index = new StoryIndex<string>();
        var late = new DateTimeOffset(2027, 1, 1, 23, 59, 0, TimeSpan.Zero);
        index.Add("old", "alpha bravo delta", late.AddDays(-3));

        Assert.Equal(new[] { "old" }, index.Matches("alpha bravo delta", late));
        Assert.Empty(index.Matches("alpha bravo delta", late.AddMinutes(1)));
    }
}
