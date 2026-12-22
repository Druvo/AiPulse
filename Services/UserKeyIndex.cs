using System.Collections.Concurrent;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// Maps a per-user secret (bookmarklet capture key, Fever API key) to the folder that owns it. /capture and /fever/ are anonymous, so
/// the old "open every user's reading-state.json on every request" lookup let anyone burn disk and CPU with random keys.
/// This keeps an in-memory index instead:
///  - a hit is re-checked against that one user's file (so a rotated or revoked key stops working at once);
///  - a miss only triggers a rescan if the index is older than <see cref="RescanAfter"/>, so unknown keys cost one dictionary lookup;
///  - setting or clearing a key calls <see cref="Invalidate"/>, so a freshly created key works immediately.
/// </summary>
internal sealed class UserKeyIndex
{
    public static readonly TimeSpan RescanAfter = TimeSpan.FromSeconds(30);

    private static readonly ConcurrentDictionary<string, UserKeyIndex> Instances = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<ReadingState, string?> _select;
    private readonly StringComparer _comparer;
    private readonly object _gate = new();
    private Dictionary<string, string> _map;
    private DateTime _builtAtUtc = DateTime.MinValue;
    private bool _stale = true;
    private int _scans;

    private UserKeyIndex(Func<ReadingState, string?> select, StringComparer comparer)
    {
        _select = select;
        _comparer = comparer;
        _map = new Dictionary<string, string>(comparer);
    }

    /// <summary>How many full directory scans this index has done (for tests).</summary>
    internal int Scans => _scans;

    public static UserKeyIndex For(string usersDir, string kind, Func<ReadingState, string?> select, StringComparer comparer) =>
        Instances.GetOrAdd(Path.GetFullPath(usersDir) + "|" + kind, _ => new UserKeyIndex(select, comparer));

    /// <summary>Marks every index stale so the next lookup rescans (call after any key is created, changed or removed).</summary>
    public static void Invalidate()
    {
        foreach (var index in Instances.Values)
            lock (index._gate) index._stale = true;
    }

    public string? Find(string usersDir, string? key)
    {
        if (string.IsNullOrEmpty(key) || !Directory.Exists(usersDir)) return null;

        string? owner;
        lock (_gate) _map.TryGetValue(key, out owner);
        if (owner is not null && StillOwns(usersDir, owner, key)) return owner;

        lock (_gate)
        {
            var age = DateTime.UtcNow - _builtAtUtc;
            if (!_stale && age < RescanAfter) return null; // recently scanned and still not there: unknown key
            Rebuild(usersDir);
            return _map.TryGetValue(key, out owner) ? owner : null;
        }
    }

    private bool StillOwns(string usersDir, string owner, string key)
    {
        var file = Path.Combine(usersDir, owner, "reading-state.json");
        if (!File.Exists(file)) return false;
        lock (ReadingStateFile.LockFor(file))
        {
            var current = _select(ReadingStateFile.Read(file));
            return !string.IsNullOrEmpty(current) && _comparer.Equals(current, key);
        }
    }

    private void Rebuild(string usersDir)
    {
        var map = new Dictionary<string, string>(_comparer);
        foreach (var dir in Directory.GetDirectories(usersDir))
        {
            var file = Path.Combine(dir, "reading-state.json");
            if (!File.Exists(file)) continue;
            try
            {
                string? value;
                lock (ReadingStateFile.LockFor(file)) value = _select(ReadingStateFile.Read(file));
                if (!string.IsNullOrEmpty(value)) map[value] = Path.GetFileName(dir);
            }
            catch { /* unreadable file for that user -> skip */ }
        }
        _map = map;
        _builtAtUtc = DateTime.UtcNow;
        _stale = false;
        _scans++;
    }
}
