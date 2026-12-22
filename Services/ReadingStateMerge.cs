using System.Collections;
using System.Reflection;
using System.Text.Json;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// An open tab keeps its own in-memory copy of reading-state.json and used to write the WHOLE copy back, silently discarding anything the
/// bookmarklet, the mobile app, a Fever client or another tab had added to the file since this tab loaded it (lost update).
/// Before writing, the service now folds those outside changes into its own copy, using the snapshot it took at load/last save as the
/// common ancestor (a three-way merge):
///  - collections (bookmarks, read links, history ...): anything the file has that the snapshot did not is added;
///  - dictionaries: keys the file added or changed are taken unless this tab changed the same key;
///  - single values: the file's value is taken if this tab did not change it.
/// What this tab deleted stays deleted, and what this tab changed wins any conflict.
/// </summary>
internal static class ReadingStateMerge
{
    private static readonly PropertyInfo[] Props = typeof(ReadingState).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite).ToArray();

    public static ReadingState Clone(ReadingState s) =>
        JsonSerializer.Deserialize<ReadingState>(JsonSerializer.Serialize(s)) ?? new ReadingState();

    private static string Key(object? o) => JsonSerializer.Serialize(o);

    public static void MergeExternal(ReadingState baseline, ReadingState disk, ReadingState mine)
    {
        foreach (var p in Props)
        {
            var b = p.GetValue(baseline);
            var d = p.GetValue(disk);
            var m = p.GetValue(mine);

            if (d is IDictionary dd && m is IDictionary md)
            {
                var bd = b as IDictionary;
                foreach (DictionaryEntry e in dd)
                {
                    var inBase = bd is not null && bd.Contains(e.Key);
                    if (inBase && Key(bd![e.Key]) == Key(e.Value)) continue;               // file did not change this key
                    if (md.Contains(e.Key) && inBase && Key(md[e.Key]) != Key(bd![e.Key])) continue; // this tab changed it too: ours wins
                    md[e.Key] = e.Value;
                }
            }
            else if (d is IEnumerable de && d is not string && m is not null && b is not null)
            {
                var baseKeys = ((IEnumerable)b).Cast<object?>().Select(Key).ToHashSet();
                var mineKeys = ((IEnumerable)m).Cast<object?>().Select(Key).ToHashSet();
                var add = m.GetType().GetMethod("Add", new[] { m.GetType().GetGenericArguments()[0] });
                foreach (var item in de)
                {
                    var k = Key(item);
                    if (baseKeys.Contains(k) || mineKeys.Contains(k)) continue;           // known already, or this tab removed it on purpose... or has it
                    add?.Invoke(m, new[] { item });
                    mineKeys.Add(k);
                }
            }
            else if (Key(d) != Key(b) && Key(m) == Key(b))
            {
                p.SetValue(mine, d);                                                       // file changed it, this tab did not
            }
        }
    }
}
