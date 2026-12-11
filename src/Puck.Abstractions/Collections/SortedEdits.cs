using System.Runtime.InteropServices;

namespace Puck.Abstractions.Collections;

/// <summary>Applies a batch of removals and insertions to an ascending list of distinct elements in one merge, so a batch
/// of k edits to a list of n costs n + k steps rather than a search and a shift of the list for each edit.</summary>
public static class SortedEdits {
    /// <summary>Writes the ascending list of distinct elements a source keeps once the elements leaving it go and those
    /// joining it come.</summary>
    /// <typeparam name="T">The element.</typeparam>
    /// <param name="source">The ascending list of distinct elements to edit.</param>
    /// <param name="leaving">The ascending elements that leave; one the source does not hold changes nothing.</param>
    /// <param name="joining">The ascending elements that join; one the source holds stays once, and one that both leaves
    /// and joins stays.</param>
    /// <param name="into">The list the result is written to, cleared first; it must not be the list behind
    /// <paramref name="source"/>.</param>
    /// <returns>Whether the result differs from <paramref name="source"/>.</returns>
    public static bool Apply<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> leaving, ReadOnlySpan<T> joining, List<T> into) where T : IComparable<T>, IEquatable<T> {
        ArgumentNullException.ThrowIfNull(argument: into);
        into.Clear();
        var left = 0;
        var joined = 0;

        foreach (var element in source) {
            while ((joined < joining.Length) && (joining[joined].CompareTo(other: element) < 0)) { Push(into: into, element: joining[joined++]); }
            while ((left < leaving.Length) && (leaving[left].CompareTo(other: element) < 0)) { left++; }
            if ((left < leaving.Length) && (leaving[left].CompareTo(other: element) == 0)) { continue; }
            Push(into: into, element: element);
        }
        while (joined < joining.Length) { Push(into: into, element: joining[joined++]); }
        return !CollectionsMarshal.AsSpan(list: into).SequenceEqual(other: source);

        static void Push(List<T> into, T element) {
            if ((into.Count == 0) || (into[^1].CompareTo(other: element) != 0)) { into.Add(item: element); }
        }
    }
}
