using System.Collections.Concurrent;
using System.Text.Json;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// The single place that touches a user's reading-state.json. ReadingStateService, MobileReadingStore and the
/// Fever/capture helpers all go through it so they share ONE process-wide lock per file, and so writes are
/// atomic (temp file + replace) - a crash or concurrent reader can never see a half-written file.
/// A file that fails to parse is moved aside to *.corrupt-{timestamp} instead of being silently overwritten,
/// so a bad read can never wipe a user's data.
/// </summary>
internal static class ReadingStateFile
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The lock every reader/writer of this file must hold.</summary>
    public static object LockFor(string path) => Locks.GetOrAdd(Path.GetFullPath(path), _ => new object());

    /// <summary>Reads the file. Caller must hold <see cref="LockFor"/>.</summary>
    public static ReadingState Read(string path)
    {
        if (!File.Exists(path)) return new ReadingState();
        try
        {
            return JsonSerializer.Deserialize<ReadingState>(File.ReadAllText(path)) ?? new ReadingState();
        }
        catch (JsonException)
        {
            QuarantineCorrupt(path);
            return new ReadingState();
        }
    }

    /// <summary>Writes atomically. Caller must hold <see cref="LockFor"/>.</summary>
    public static void Write(string path, ReadingState state)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Locked read-modify-write.</summary>
    public static void Mutate(string path, Action<ReadingState> mutate)
    {
        lock (LockFor(path))
        {
            var state = Read(path);
            mutate(state);
            Write(path, state);
        }
    }

    private static void QuarantineCorrupt(string path)
    {
        try { File.Move(path, $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true); }
        catch (IOException) { /* best effort - the caller still starts from an empty state */ }
    }
}
