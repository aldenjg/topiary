using System;
using System.Collections.Generic;
using System.Linq;

namespace Topiary.Engine;

/// <summary>
/// "Biggest N" selection that keeps the top entries by <b>both</b> size bases.
///
/// <para>Ranking candidates by logical size and letting the UI re-sort that
/// shortlist by allocated size does not work: whatever was dropped during
/// selection can never come back. A volume holding a few hundred sparse virtual
/// disks would fill every list with files that occupy almost nothing, and the
/// genuinely space-consuming entries would be gone before the user switched to
/// "size on disk". Every list the UI can re-sort is therefore selected on both
/// measures, and the result is their union.</para>
/// </summary>
internal static class Largest
{
    /// <summary>
    /// Top <paramref name="count"/> by each size basis, unioned and ordered by
    /// logical size. Use when the candidates are already in memory.
    /// </summary>
    public static List<T> ByBothBases<T>(
        IReadOnlyCollection<T> items,
        Func<T, long> logical,
        Func<T, long> allocated,
        Func<T, string> key,
        int count)
    {
        if (count <= 0)
            return new List<T>();
        if (items.Count <= count)
            return Order(items, logical, key).ToList();

        var kept = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Order(items, logical, key).Take(count))
            kept[key(item)] = item;
        foreach (var item in Order(items, allocated, key).Take(count))
            kept[key(item)] = item;

        return Order(kept.Values, logical, key).ToList();
    }

    /// <summary>Biggest first, with the path as a stable tie-break.</summary>
    private static IOrderedEnumerable<T> Order<T>(IEnumerable<T> items, Func<T, long> measure, Func<T, string> key) =>
        items.OrderByDescending(measure).ThenBy(key, StringComparer.OrdinalIgnoreCase);
}
