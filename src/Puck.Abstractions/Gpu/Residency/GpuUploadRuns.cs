using Puck.Maths;
namespace Puck.Abstractions.Gpu;

/// <summary>
/// The ranges of one host table that still have to reach the GPU, as half-open <c>[start, start + length)</c> runs in
/// the table's own unit (words for a device-local copy, bytes or words for a host-visible buffer). A range that
/// touches the last run, or starts within the merge gap after it, extends that run, so a table dirtied in increasing
/// order coalesces into as few runs as its changes allow; an out-of-order range absorbs every run it overlaps or
/// touches. The run count is bounded by the construction capacity: when a new run would exceed it, the runs closest
/// together merge across the narrowest gaps until half the capacity remains, which keeps the upload correct and its run
/// list sorted and disjoint at the price of re-sending those gaps, and never joins two runs far apart (a table's head and a write at
/// its far end) while nearer runs stay apart. Allocation-free after construction. An exact set never coarsens: past its
/// capacity it doubles its arrays, so its runs cover only units that were added (and the merge gaps it joined across),
/// as an owner that can supply no other unit needs (<see cref="GpuRegion.Shadow"/>'s exact source).
/// </summary>
public sealed class GpuUploadRuns {
    private int[] m_ends;
    // The gaps between the runs in order, and the same gaps sorted, as a coarsening reads them.
    private readonly int[] m_gaps;
    private readonly int[] m_widths;
    private readonly int m_mergeGap;
    private readonly bool m_exact;
    private int[] m_starts;

    private int m_count;

    /// <summary>Initializes a new instance of the <see cref="GpuUploadRuns"/> class.</summary>
    /// <param name="capacity">The most runs held at once, or for an exact set the runs it holds before it first grows; at
    /// least two.</param>
    /// <param name="mergeGap">The largest gap after the last run that a new range still joins it across.</param>
    /// <param name="exact">Whether the set grows past <paramref name="capacity"/> rather than coarsening.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below two, or
    /// <paramref name="mergeGap"/> is negative.</exception>
    public GpuUploadRuns(int capacity, int mergeGap = 0, bool exact = false) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 2,
            value: capacity
        );
        ArgumentOutOfRangeException.ThrowIfNegative(value: mergeGap);

        m_ends = new int[capacity];
        // Exact runs grow and never coarsen, so they have no gap selection scratch.
        m_gaps = exact ? [] : new int[capacity];
        m_mergeGap = mergeGap;
        m_exact = exact;
        m_starts = new int[capacity];
        m_widths = exact ? [] : new int[capacity];
    }

    /// <summary>Gets the number of runs held.</summary>
    public int Count => m_count;

    /// <summary>Adds another set's represented runs, retaining this set's bounded coarsening. Null and self append
    /// owe nothing new.</summary>
    /// <param name="source">The runs to append, or null.</param>
    /// <param name="limit">The exclusive bound of incoming runs; existing destination runs are retained.</param>
    public void Append(GpuUploadRuns? source, int limit = int.MaxValue) {
        if ((source is null) || ReferenceEquals(objA: source, objB: this)) { return; }
        for (var run = 0; (run < source.Count); run++) { Add(start: source.Start(index: run), length: Math.Min(val1: (limit - source.Start(index: run)), val2: source.Length(index: run))); }
    }

    /// <summary>Gets the logical bytes in the retained integer arrays, excluding object and array headers.</summary>
    public long StorageBytes => ((((((long)m_ends.Length) + m_gaps.Length) + m_widths.Length) + m_starts.Length) * sizeof(int));

    /// <summary>Records <c>[start, start + length)</c> as owed; an empty range records nothing.</summary>
    /// <param name="start">The first unit of the range.</param>
    /// <param name="length">The range's length in units.</param>
    public void Add(int start, int length) {
        if (length <= 0) {
            return;
        }

        var end = checked((start + length));

        // Increasing writes keep the common append/extend case constant-time. The last run is the rightmost one.
        if ((m_count > 0) && (start >= m_starts[(m_count - 1)])) {
            if (((long)start) <= (((long)m_ends[(m_count - 1)]) + m_mergeGap)) {
                m_ends[(m_count - 1)] = Math.Max(val1: end, val2: m_ends[(m_count - 1)]);
                return;
            }
            if (m_exact && (m_count == m_starts.Length)) { Widen(); }
            if (m_count < m_starts.Length) {
                m_starts[m_count] = start;
                m_ends[m_count++] = end;
                return;
            }
        }

        // The runs are sorted and disjoint, so their ends strictly ascend: the first run the range may touch is the first
        // whose end reaches its start, found by a binary search rather than a walk from the head.
        var found = ((ReadOnlySpan<int>)m_ends.AsSpan(start: 0, length: m_count)).BinarySearch(comparable: start);
        var first = ((found >= 0) ? found : ~found);
        var after = first;

        while ((after < m_count) && (m_starts[after] <= end)) {
            start = Math.Min(val1: start, val2: m_starts[after]);
            end = Math.Max(val1: end, val2: m_ends[after]);
            after++;
        }
        if ((first == after) && (m_count == m_starts.Length)) {
            if (!m_exact) {
                Coarsen();
                Add(length: (end - start), start: start);
                return;
            }
            Widen();
        }

        // Absorb every touched run, not only the first: otherwise a bridging write leaves overlapping GPU copies.
        Array.Copy(destinationArray: m_starts, destinationIndex: (first + 1), length: (m_count - after), sourceArray: m_starts, sourceIndex: after);
        Array.Copy(destinationArray: m_ends, destinationIndex: (first + 1), length: (m_count - after), sourceArray: m_ends, sourceIndex: after);
        m_starts[first] = start;
        m_ends[first] = end;
        m_count += (1 - (after - first));
    }
    /// <summary>Records as owed each run of words in which <paramref name="current"/> differs from
    /// <paramref name="previous"/> at the same index, and every word of <paramref name="current"/> past
    /// <paramref name="previous"/>'s end, in increasing order, offset by <paramref name="startWord"/>.</summary>
    /// <param name="previous">The words a table held.</param>
    /// <param name="current">The words it holds now.</param>
    /// <param name="startWord">The destination word corresponding to the spans' index zero.</param>
    /// <returns>The differing or newly present words before merging or coarsening owed runs.</returns>
    public int AddDifferences(ReadOnlySpan<uint> previous, ReadOnlySpan<uint> current, int startWord = 0) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: startWord);
        _ = checked((startWord + current.Length));
        var shared = Math.Min(
            val1: previous.Length,
            val2: current.Length
        );
        var before = previous[..shared];
        var after = current[..shared];
        var index = 0;
        var changed = 0;

        while (index < shared) {
            index += after[index..].CommonPrefixLength(other: before[index..]);

            if (index >= shared) {
                break;
            }

            var start = index;

            while ((index < shared) && (after[index] != before[index])) {
                index++;
            }

            Add(
                length: (index - start),
                start: (startWord + start)
            );
            changed += (index - start);
        }

        Add(
            length: (current.Length - shared),
            start: (startWord + shared)
        );
        return (changed + (current.Length - shared));
    }
    /// <summary>Records the units marked by a writer's exact change mask, in increasing order.</summary>
    /// <param name="mask">One bit per changed unit.</param>
    /// <param name="start">The destination unit corresponding to bit zero.</param>
    /// <returns>The changed units before merging or coarsening.</returns>
    public int AddMask(ulong mask, int start = 0) {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        var changed = System.Numerics.BitOperations.PopCount(value: mask);

        while (mask != 0) {
            var first = System.Numerics.BitOperations.TrailingZeroCount(value: mask);
            var length = System.Numerics.BitOperations.TrailingZeroCount(value: ~(mask >> first));

            Add(length: length, start: checked((start + first)));
            var end = (first + length);

            mask = ((end == 64) ? 0UL : mask & (ulong.MaxValue << end));
        }
        return changed;
    }
    /// <summary>Forgets every run, as a table's owed ranges reach the GPU.</summary>
    public void Clear() => m_count = 0;
    /// <summary>Gets run <paramref name="index"/>'s length in units.</summary>
    /// <param name="index">The run, below <see cref="Count"/>.</param>
    /// <returns>The run's length.</returns>
    public int Length(int index) => (m_ends[index] - m_starts[index]);
    /// <summary>Gets run <paramref name="index"/>'s first unit.</summary>
    /// <param name="index">The run, below <see cref="Count"/>.</param>
    /// <returns>The run's start.</returns>
    public int Start(int index) => m_starts[index];
    /// <summary>Returns whether a unit lies in the retained sorted runs. Coarsening includes the gaps it closed, so
    /// membership describes the conservative represented ranges rather than only the originally added units.</summary>
    /// <param name="value">The unit to find.</param>
    /// <returns>Whether a run contains the unit, including its start and excluding its end.</returns>
    public bool Contains(int value) => Overlaps(length: 1, start: value);
    /// <summary>Returns whether any unit of <c>[start, start + length)</c> lies in the retained sorted runs, with the
    /// same conservative membership as <see cref="Contains"/>.</summary>
    /// <param name="start">The first unit of the range.</param>
    /// <param name="length">The range's length in units; an empty range overlaps nothing.</param>
    /// <returns>Whether a run holds a unit of the range.</returns>
    public bool Overlaps(int start, int length) {
        if (length <= 0) {
            return false;
        }

        var run = PartitionPoint.Of(span: m_ends.AsSpan(start: 0, length: m_count), state: start, isBefore: static (at, end) => (end <= at));

        return ((run < m_count) && (((long)m_starts[run]) < (((long)start) + length)));
    }

    // Doubles an exact set's capacity: the one place its arrays change after construction.
    private void Widen() {
        var capacity = checked((m_starts.Length * 2));

        Array.Resize(array: ref m_starts, newSize: capacity);
        Array.Resize(array: ref m_ends, newSize: capacity);
    }
    // Halves the run count by closing the smallest gaps: the runs are already ordered, and each gap no wider
    // than the one that leaves half the runs is closed, so the units re-sent are the narrowest gaps between runs and never
    // a span between runs far apart while nearer ones stay separate.
    private void Coarsen() {
        var target = (m_starts.Length / 2);
        var closing = (m_count - target);

        for (var index = 0; (index < (m_count - 1)); index++) {
            m_gaps[index] = Math.Max(
                val1: 0,
                val2: (m_starts[(index + 1)] - m_ends[index])
            );
        }

        m_gaps.AsSpan(length: (m_count - 1), start: 0).CopyTo(destination: m_widths);

        // The widest gap closed; gaps of exactly its width close only while fewer than `closing` have.
        var widest = OrderStatistics.Select(rank: (closing - 1), values: m_widths.AsSpan(length: (m_count - 1), start: 0));
        var narrower = 0;

        for (var index = 0; (index < (m_count - 1)); index++) {
            if (m_gaps[index] < widest) {
                narrower++;
            }
        }

        var equalClosing = (closing - narrower);
        var kept = 0;

        for (var index = 0; (index < m_count); index++) {
            var joins = (
                (index > 0) &&
                (
                    (m_gaps[(index - 1)] < widest) ||
                    ((m_gaps[(index - 1)] == widest) && (equalClosing-- > 0))
                )
            );

            if (joins) {
                m_ends[(kept - 1)] = Math.Max(
                    val1: m_ends[(kept - 1)],
                    val2: m_ends[index]
                );

                continue;
            }

            m_starts[kept] = m_starts[index];
            m_ends[kept] = m_ends[index];
            kept++;
        }

        m_count = kept;
    }
}
