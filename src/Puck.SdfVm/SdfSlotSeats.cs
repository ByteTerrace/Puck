using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The seat space of one dynamic-transform table: runs of rows (seats) that each owner (an articulated registration, a
/// rigid template, a guess layer, a screen, a body drawn across a seam, a rigid copy's root) keeps from the moment it takes
/// one until it gives it back. Every owner of one table takes its rows from the one space, so no owner's rows are placed
/// relative to another's: an owner coming, going or resizing, and the table growing, move no other owner's rows.
/// <para>Seats are taken first fit from the lowest free run, and freed runs coalesce, so an owner that gives a seat back and
/// takes one of the same size again, with nothing taking the run between, lands where it was. The table must hold
/// <see cref="End"/> rows. Every row no seat holds reads parked from the first <see cref="ParkUnheld"/> after it was given
/// back. Each seat carries a tag naming the kind of owner that holds it, which the table's change ledger and its budget
/// name rows by. Not thread-safe: the frame thread that packs the table writes it.</para>
/// </summary>
public sealed class SdfSlotSeats {
    // The span is far past any table, so it never refuses.
    private readonly GpuRangeAllocator m_runs = new(size: int.MaxValue);
    // Per row: whether a seat holds it, the length of the seat that starts there (zero where none starts) and that seat's tag.
    private bool[] m_held = [];
    private int[] m_lengths = [];
    private string?[] m_tags = [];
    // The runs given back since the last ParkUnheld, which it parks where no seat holds them again.
    private readonly List<(int Start, int Count)> m_unparked = [];
    // The rows each tag's seats hold.
    private readonly Dictionary<string, int> m_usedByTag = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets one past the highest row a seat holds: the rows a table laid over the space must hold.</summary>
    public int End => (int)m_runs.LiveEnd;
    /// <summary>Gets the rows the seats hold.</summary>
    public int Used { get; private set; }
    /// <summary>Gets the seats held.</summary>
    public int Seats => m_runs.LiveRanges;
    /// <summary>Gets the free runs below <see cref="End"/>: zero where the seats are contiguous, more as seats leave
    /// holes.</summary>
    public int FreeRuns => (m_runs.FreeRanges - 1);

    /// <summary>Takes a seat of <paramref name="count"/> rows from the lowest free run that holds it.</summary>
    /// <param name="count">The seat's row count; at least one.</param>
    /// <param name="tag">The kind of owner that holds the seat, which the ledger and the budget name its rows by.</param>
    /// <returns>The seat's first row in the table.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="tag"/> is <see langword="null"/>.</exception>
    public int Take(int count, string tag) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: count);
        ArgumentNullException.ThrowIfNull(argument: tag);

        var start = checked((int)m_runs.Allocate(count: (ulong)count));
        var end = checked(start + count);

        ArrayCapacity.EnsureLength(array: ref m_held, required: end);
        ArrayCapacity.EnsureLength(array: ref m_lengths, required: end);
        ArrayCapacity.EnsureLength(array: ref m_tags, required: end);
        m_held.AsSpan(start: start, length: count).Fill(value: true);
        m_lengths[start] = count;
        m_tags[start] = tag;
        Used += count;
        m_usedByTag[tag] = (m_usedByTag.GetValueOrDefault(key: tag) + count);

        return start;
    }
    /// <summary>Gives a seat back. Its rows park at the next <see cref="ParkUnheld"/> unless a seat holds them again by
    /// then, whose owner writes them.</summary>
    /// <param name="start">The seat's first row, as <see cref="Take"/> returned it.</param>
    /// <exception cref="InvalidOperationException"><paramref name="start"/> starts no seat the space holds.</exception>
    public void Give(int start) {
        var count = checked((int)m_runs.Free(start: (ulong)start));
        var tag = m_tags[start]!;

        m_held.AsSpan(start: start, length: count).Clear();
        m_lengths[start] = 0;
        m_tags[start] = null;
        Used -= count;
        m_usedByTag[tag] -= count;
        m_unparked.Add(item: (start, count));
    }
    /// <summary>Returns the seat that starts at a row: its length and tag.</summary>
    /// <param name="row">The row.</param>
    /// <param name="length">The seat's row count, or zero where no seat starts at <paramref name="row"/>.</param>
    /// <param name="tag">The seat's tag, or the empty string where no seat starts at <paramref name="row"/>.</param>
    /// <returns><see langword="true"/> when a seat starts at <paramref name="row"/>.</returns>
    public bool TrySeatAt(int row, out int length, out string tag) {
        if ((((uint)row) < ((uint)m_lengths.Length)) && (m_lengths[row] > 0)) {
            length = m_lengths[row];
            tag = m_tags[row]!;

            return true;
        }
        length = 0;
        tag = string.Empty;

        return false;
    }
    /// <summary>Returns the first row of the seat that holds a row, walking back from it to the seat's start, so the walk
    /// is bounded by the seat's length.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The seat's first row, or -1 where no seat holds <paramref name="row"/>.</returns>
    public int SeatStartOf(int row) {
        if ((((uint)row) >= ((uint)m_held.Length)) || !m_held[row]) {
            return -1;
        }

        // Seats are disjoint runs of held rows, so the nearest seat start at or before a held row is its own seat's.
        while (m_lengths[row] == 0) {
            row--;
        }

        return row;
    }
    /// <summary>Returns the rows the seats of one tag hold.</summary>
    /// <param name="tag">The tag.</param>
    /// <returns>The rows; zero for a tag no seat carries.</returns>
    public int UsedBy(string tag) => m_usedByTag.GetValueOrDefault(key: tag);
    /// <summary>Describes the space as <c>world.budget</c> reports it: the rows held against <see cref="End"/>, the
    /// seats, the free runs between them, and the rows each tag's seats hold.</summary>
    /// <returns>The description.</returns>
    public string Describe() {
        var tags = string.Join(separator: ", ", values: m_usedByTag.Where(predicate: static pair => (pair.Value > 0)).OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal)
            .Select(selector: static pair => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{pair.Key} {pair.Value}")));

        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{Used}/{End} row(s) in {Seats} seat(s) with {FreeRuns} free run(s){((tags.Length == 0) ? string.Empty : $" ({tags})")}");
    }
    /// <summary>Parks every row given back since the last call that no seat holds now, owing each run of rows that held
    /// anything else; with <paramref name="whole"/>, every row of the table no seat holds. A frame that owes the whole
    /// table finds its packer has parked it already. The table's packer calls it before any owner writes its own seat, so
    /// a departed owner's last pose never lingers on a row a later owner, a held program or the bake could read.</summary>
    /// <param name="table">The whole shared dynamic-transform table.</param>
    /// <param name="moved">The frame's moved set.</param>
    /// <param name="parkPosition">Where a hidden row parks.</param>
    /// <param name="whole">Whether every unheld row parks, as on a table's first pack, rather than those given back.</param>
    /// <returns><see langword="true"/> when any row changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="moved"/> is <see langword="null"/>.</exception>
    public bool ParkUnheld(Span<DynamicTransform> table, SdfMovedTransforms moved, Vector3 parkPosition, bool whole = false) {
        ArgumentNullException.ThrowIfNull(argument: moved);

        if (moved.Everything) {
            m_unparked.Clear();

            return false;
        }
        if (!whole && (m_unparked.Count == 0)) {
            return false;
        }

        var parked = new DynamicTransform(Orientation: Quaternion.Identity, Position: parkPosition);
        var any = false;

        if (whole) {
            any = ParkRun(moved: moved, parked: in parked, start: 0, count: table.Length, table: table);
        } else {
            foreach (var (start, count) in m_unparked) {
                any |= ParkRun(moved: moved, parked: in parked, start: start, count: count, table: table);
            }
        }
        m_unparked.Clear();

        return any;
    }
    // Parks the unheld rows of one run inside the table, owing each run of rows that changed.
    private bool ParkRun(Span<DynamicTransform> table, SdfMovedTransforms moved, in DynamicTransform parked, int start, int count) {
        var end = Math.Min(val1: (start + count), val2: table.Length);
        var runStart = -1;
        var any = false;

        for (var row = start; (row <= end); row++) {
            var changed = ((row < end) && ((row >= m_held.Length) || !m_held[row]) && SdfMovedTransforms.Write(slot: row, table: table, value: parked));

            if (changed) {
                any = true;
                if (runStart < 0) { runStart = row; }
            } else if (runStart >= 0) {
                moved.Owe(count: (row - runStart), start: runStart);
                runStart = -1;
            }
        }

        return any;
    }
}
