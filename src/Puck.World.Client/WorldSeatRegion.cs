using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>
/// A region of an emitter's dynamic-transform slots handed out as seats: runs of slots an owner (a stamp registration, a
/// rigid template) keeps from the moment it takes one until it gives it back, so an owner coming, going or resizing
/// moves no other owner's slots. Seats are taken first fit from the lowest free run, and freed runs coalesce, so an owner
/// that gives a seat back and takes one of the same size again, with nothing taking the run between, lands where it was.
/// <para>The region's capacity grows geometrically (<see cref="ArrayCapacity.Grown"/>) when a seat passes it and otherwise
/// stands, so whatever is laid out after the region moves only when it grows. Every row of the region no seat holds reads
/// parked from the first <see cref="ParkUnheld"/> after the seats moved. Not thread-safe: its owner's frame thread writes
/// it.</para>
/// </summary>
public sealed class WorldSeatRegion {
    // The span is far past any region, so it never refuses; the capacity is the region's own number.
    private readonly GpuRangeAllocator m_runs = new(size: int.MaxValue);
    private bool[] m_held = [];
    private bool m_moved;

    /// <summary>Gets the slots the region reserves: its seats and the free runs between them.</summary>
    public int Capacity { get; private set; }
    /// <summary>Gets the slots the region's seats hold.</summary>
    public int Used { get; private set; }
    /// <summary>Gets the free runs below <see cref="Capacity"/>: one where the free slots are contiguous, more as seats
    /// leave holes, zero when the region is full or empty of capacity.</summary>
    public int FreeRuns => ((m_runs.FreeRanges - 1) + ((m_runs.LiveEnd < (ulong)Capacity) ? 1 : 0));

    /// <summary>Takes a seat of <paramref name="count"/> slots from the lowest free run that holds it, growing the
    /// capacity when the seat passes it.</summary>
    /// <param name="count">The seat's slot count; at least one.</param>
    /// <returns>The seat's first slot, relative to the region's start.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    public int Take(int count) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: count);

        var start = checked((int)m_runs.Allocate(count: (ulong)count));

        Capacity = ArrayCapacity.Grown(current: Capacity, required: checked(start + count));
        ArrayCapacity.EnsureLength(array: ref m_held, required: Capacity);
        m_held.AsSpan(start: start, length: count).Fill(value: true);
        Used += count;
        m_moved = true;

        return start;
    }
    /// <summary>Gives a seat back.</summary>
    /// <param name="start">The seat's first slot, as <see cref="Take"/> returned it.</param>
    /// <exception cref="InvalidOperationException"><paramref name="start"/> starts no seat the region holds.</exception>
    public void Give(int start) {
        var count = checked((int)m_runs.Free(start: (ulong)start));

        m_held.AsSpan(start: start, length: count).Clear();
        Used -= count;
        m_moved = true;
    }
    /// <summary>Parks every row of the region no seat holds, once the seats or the region's start moved since the last
    /// call, owing each run of rows that held anything else; a frame that owes the whole table finds the host has parked
    /// it already. Called before any owner writes its own seat, so a departed owner's last pose never lingers on a row a
    /// later owner or the bake could read.</summary>
    /// <param name="table">The whole shared dynamic-transform table.</param>
    /// <param name="start">The region's first slot in <paramref name="table"/>.</param>
    /// <param name="moved">The frame's moved set.</param>
    /// <param name="parkPosition">Where a hidden slot parks.</param>
    /// <param name="startMoved">Whether the region's first slot moved since the last call.</param>
    /// <returns><see langword="true"/> when any row changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="moved"/> is <see langword="null"/>.</exception>
    public bool ParkUnheld(Span<DynamicTransform> table, int start, SdfMovedTransforms moved, Vector3 parkPosition, bool startMoved) {
        ArgumentNullException.ThrowIfNull(argument: moved);

        if (!m_moved && !startMoved) {
            return false;
        }

        m_moved = false;
        if (moved.Everything) {
            return false;
        }

        var parked = new DynamicTransform(Orientation: Quaternion.Identity, Position: parkPosition);
        var runStart = -1;
        var any = false;

        for (var row = 0; (row <= Capacity); row++) {
            var changed = ((row < Capacity) && !m_held[row] && SdfMovedTransforms.Write(slot: (start + row), table: table, value: parked));

            if (changed) {
                any = true;
                if (runStart < 0) { runStart = row; }
            } else if (runStart >= 0) {
                moved.Owe(count: (row - runStart), start: (start + runStart));
                runStart = -1;
            }
        }

        return any;
    }
}
