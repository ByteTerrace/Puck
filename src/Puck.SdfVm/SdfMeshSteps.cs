using Puck.Abstractions.Jobs;

namespace Puck.SdfVm;

// The resume points the simplifier's resumable work shares (SdfMeshPlanarMerge.Merging and Flattening,
// SdfMeshChunks.Splitting, SdfMeshCollapse.Levelling): how often a loop reads its budget, a copy cut into slices, and a
// sort cut into steps. A loop keeps its cursor in its run's state, so a stop changes only where the next step starts.
internal static class SdfMeshSteps {
    // The items a loop of small items (a vertex's, a half-edge's or a triangle's few reads and writes) runs between reads
    // of its budget.
    internal const int Small = 4096;
    // The items a loop of middling items (a place's or a triangle's fan read, a hash map's probe) runs between reads.
    internal const int Medium = 256;
    // The items a loop of large items (a ring removed and its flips, a place's collapses tried) runs between reads.
    internal const int Large = 16;
    // The items a loop of items whose one run can itself be long (a place's collapses tried, over a fan that can hold
    // thousands of triangles) runs between reads: every one, since sixteen such held a bake's unit for seconds.
    internal const int Each = 1;
    // The elements a copy or a merge moves between reads of its budget.
    internal const int Slice = 65536;

    // Whether a loop stops for its budget before its next item: it reads the budget once each `every` items the call has
    // run, never before the first, so each call does some work before it can stop. `done` counts the call's items, from
    // zero at the call's start.
    internal static bool Stops(ref int done, int every, WorkBudget budget) {
        var ran = done++;

        return ((ran > 0) && ((ran % every) == 0) && budget.Spent);
    }

    // Copies `source` into `destination` from `copied` on, a slice at a time, reading the budget between slices; true once
    // every element is copied.
    internal static bool Copy<T>(ReadOnlySpan<T> source, Span<T> destination, ref int copied, WorkBudget budget) {
        var done = 0;

        while (copied < source.Length) {
            if (Stops(budget: budget, done: ref done, every: 1)) { return false; }

            var length = Math.Min(val1: Slice, val2: (source.Length - copied));

            source.Slice(start: copied, length: length).CopyTo(destination: destination[copied..]);
            copied += length;
        }

        return true;
    }
}

// A sort of a span under a total order, cut into steps: runs of RunLength items each sorted whole, then merged pairwise,
// the run width doubling, between the span and a scratch span as long, and copied back where the last merge wrote the
// scratch. Under a total order (no two items compare equal) one sorted order exists, so the steps leave what one
// MemoryExtensions.Sort of the span does, wherever budgets cut them; a span no longer than one run is that one sort. The
// cursor lives in the struct, which its owner keeps in a field; the items and scratch are the owner's, passed to each step.
internal struct SdfMeshSteppedSort<T, TOrder> where T : unmanaged where TOrder : struct, IComparer<T> {
    private const int RunLength = 4096;

    private readonly int m_count;
    // Zero while the runs are sorted; then the width of the runs being merged.
    private int m_width;
    // The run being sorted, or the first item of the pair being merged.
    private int m_start;
    // The merge's cursors: the next item of the pair's left run and of its right run, and the next item written.
    private int m_left;
    private int m_right;
    private int m_out;
    // Whether the latest merged runs lie in the scratch; and how far the copy back has gone.
    private bool m_inScratch;
    private int m_copied;

    // A sort of the first `count` items of the span each step is given.
    internal SdfMeshSteppedSort(int count) => m_count = count;

    // Sorts on from where the last step stopped; true once the items are sorted.
    internal bool Advance(Span<T> items, Span<T> scratch, WorkBudget budget) {
        var order = default(TOrder);
        var done = 0;

        items = items[..m_count];
        scratch = scratch[..m_count];
        while (m_width == 0) {
            if (m_start >= m_count) {
                m_width = RunLength;
                Pair(start: 0);
                break;
            }
            if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: 1)) { return false; }

            var length = Math.Min(val1: RunLength, val2: (m_count - m_start));

            items.Slice(start: m_start, length: length).Sort(comparer: order);
            m_start += length;
        }
        while (m_width < m_count) {
            var from = (m_inScratch ? scratch : items);
            var to = (m_inScratch ? items : scratch);

            while (m_start < m_count) {
                var middle = Math.Min(val1: (m_start + m_width), val2: m_count);
                var end = Math.Min(val1: (m_start + (2 * m_width)), val2: m_count);

                while (m_out < end) {
                    if (SdfMeshSteps.Stops(budget: budget, done: ref done, every: 1)) { return false; }

                    var stop = Math.Min(val1: end, val2: (m_out + SdfMeshSteps.Slice));

                    while (m_out < stop) {
                        to[m_out++] = (((m_right >= end) || ((m_left < middle) && (order.Compare(x: from[m_left], y: from[m_right]) <= 0))) ? from[m_left++] : from[m_right++]);
                    }
                }
                Pair(start: end);
            }
            m_inScratch = !m_inScratch;
            m_width *= 2;
            Pair(start: 0);
        }
        if (!m_inScratch) { return true; }
        if (!SdfMeshSteps.Copy(budget: budget, copied: ref m_copied, destination: items, source: scratch)) { return false; }
        m_inScratch = false;

        return true;
    }

    // Points the merge's cursors at the pair of runs that starts at `start`.
    private void Pair(int start) {
        m_start = start;
        m_left = start;
        m_right = Math.Min(val1: (start + m_width), val2: m_count);
        m_out = start;
    }
}
