using System.Collections;
using System.Reflection;
using System.Text.Json;
using AiPulse.Models;

namespace AiPulse.Services;

/// <summary>
/// An open tab keeps its own in-memory copy of reading-state.json and used to write the WHOLE copy back, silently discarding anything the
/// bookmarklet, the mobile app, a Fever client or another tab had changed in the file since this tab loaded it (lost update).
/// Before writing, the service folds those outside changes into its own copy, using the snapshot it took at load/last save as the
/// common ancestor (a three-way merge). Items are matched by identity (a bookmark by its Link, a saved search by its Id, a plain
/// string by itself), so an edit is seen as an edit rather than as "one item gone, another new":
///  - added elsewhere: added here, unless this tab already has it;
///  - deleted elsewhere: deleted here, unless this tab changed it meanwhile;
///  - edited elsewhere: the edit is taken, unless this tab changed the same item meanwhile;
///  - dictionaries and single values follow the same rule per key / per value.
/// What this tab deleted stays deleted, and what this tab changed wins any conflict.
/// </summary>
internal static class ReadingStateMerge
{
    private static readonly PropertyInfo[] Props = typeof(ReadingState).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite).ToArray();

    private static readonly string[] IdentityNames = { "Id", "Link", "Key", "Url" };

    public static ReadingState Clone(ReadingState s) =>
        JsonSerializer.Deserialize<ReadingState>(JsonSerializer.Serialize(s)) ?? new ReadingState();

    private static string Json(object? o) => JsonSerializer.Serialize(o);

    /// <summary>What makes two list entries "the same item": its Id/Link/Key/Url property if it has one, otherwise its whole value.</summary>
    private static string Identity(object? item)
    {
        if (item is null) return "";
        foreach (var name in IdentityNames)
            if (item.GetType().GetProperty(name)?.GetValue(item) is { } v && !string.IsNullOrEmpty(v.ToString()))
                return name + ":" + v;
        return Json(item);
    }

    private static Dictionary<string, object?> Map(IEnumerable? items)
    {
        var map = new Dictionary<string, object?>();
        if (items is null) return map;
        foreach (var item in items) map[Identity(item)] = item;   // a duplicated identity keeps the last, which is fine for state like this
        return map;
    }

    public static void MergeExternal(ReadingState baseline, ReadingState disk, ReadingState mine)
    {
        foreach (var p in Props)
        {
            var b = p.GetValue(baseline);
            var d = p.GetValue(disk);
            var m = p.GetValue(mine);

            if (d is IDictionary dd && m is IDictionary md)
            {
                MergeDictionary(b as IDictionary, dd, md);
            }
            else if (d is IEnumerable de && d is not string && m is IEnumerable me && b is IEnumerable be)
            {
                MergeCollection(be, de, me, m);
            }
            else if (Json(d) != Json(b) && Json(m) == Json(b))
            {
                p.SetValue(mine, d);                                   // changed elsewhere, untouched here
            }
        }
    }

    private static void MergeDictionary(IDictionary? bd, IDictionary dd, IDictionary md)
    {
        foreach (DictionaryEntry e in dd)
        {
            var inBase = bd is not null && bd.Contains(e.Key);
            if (inBase && Json(bd![e.Key]) == Json(e.Value)) continue;                         // not changed elsewhere
            if (md.Contains(e.Key) && inBase && Json(md[e.Key]) != Json(bd![e.Key])) continue;  // changed here too: ours wins
            md[e.Key] = e.Value;
        }
        if (bd is null) return;
        foreach (var key in bd.Keys.Cast<object>().ToList())
            if (!dd.Contains(key) && md.Contains(key) && Json(md[key]) == Json(bd[key]))        // removed elsewhere, untouched here
                md.Remove(key);
    }

    private static void MergeCollection(IEnumerable baseItems, IEnumerable diskItems, IEnumerable mineItems, object mine)
    {
        var bm = Map(baseItems);
        var dm = Map(diskItems);
        var mm = Map(mineItems);
        var type = mine.GetType();
        var elementType = type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
        var add = type.GetMethod("Add", new[] { elementType });
        var remove = type.GetMethod("Remove", new[] { elementType });

        foreach (var (id, item) in dm)
        {
            if (!bm.TryGetValue(id, out var was))
            {
                if (!mm.ContainsKey(id)) add?.Invoke(mine, new[] { item });                       // added elsewhere
            }
            else if (Json(was) != Json(item) && mm.TryGetValue(id, out var here) && Json(here) == Json(was))
            {
                Replace(mine, remove, add, here, item);                                           // edited elsewhere, untouched here
            }
        }

        foreach (var (id, was) in bm)
            if (!dm.ContainsKey(id) && mm.TryGetValue(id, out var here) && Json(here) == Json(was))
                remove?.Invoke(mine, new[] { here });                                             // deleted elsewhere, untouched here
    }

    private static void Replace(object collection, MethodInfo? remove, MethodInfo? add, object? old, object? replacement)
    {
        if (collection is IList { IsReadOnly: false, IsFixedSize: false } list)
        {
            var i = list.IndexOf(old);
            if (i >= 0) { list[i] = replacement; return; }
        }
        // A set has no positions: swap the member.
        remove?.Invoke(collection, new[] { old });
        add?.Invoke(collection, new[] { replacement });
    }
}
