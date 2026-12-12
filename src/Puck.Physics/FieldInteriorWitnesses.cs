using Puck.Maths;

namespace Puck.Physics;

/// <summary>
/// Points an immutable scalar field reads at or below zero, kept by cell, so a clearance proof over a box that holds one
/// is refused without walking the field's bounds: the box holds a point of the solid, so no certified enclosure of the
/// field over it lies above zero (<see cref="IFieldBounds"/>).
/// </summary>
/// <remarks>
/// <para><b>The invariant.</b> Every point held is one the field answered at or below zero, and the field's answers never
/// change. Then a box that holds a witness, its corners included, has a point whose answer is at most zero, and every
/// certified interval over the box has its lower end at or below that answer, so the box is never proved clear. The
/// witnesses therefore decide only whether a walk that must fail is taken, never what any proof answers: a query answers
/// the same with any witnesses or none, whatever the order the points were noted in.</para>
/// <para><b>What enforces it.</b> A witness is noted only with the reading that proved it (<see cref="Note"/> refuses a
/// reading above zero), and an owner creates the index only for a field it holds immutable: one whose program is
/// compiled once and never edited, the premise its bounds cache already rests on. A field that can change carries
/// none.</para>
/// <para><b>Storage.</b> One slot per cell hash, at most <see cref="Slots"/>, allocated at the first witness: a cell's
/// first witness stays until another cell's takes the slot. Each slot is written under its own sequence number, so a
/// reader on any thread accepts only a point a finished write left whole; a slot it cannot read whole is a miss, which
/// costs a walk and changes no answer. The cell a slot was meant for is not checked: any held point that lies in the
/// box refuses it, whichever cell it came from.</para>
/// </remarks>
public sealed class FieldInteriorWitnesses {
    /// <summary>The slots one index holds.</summary>
    public const int Slots = 512;
    /// <summary>The most cells one query reads: a box spanning more is not refused by its witnesses and walks as it
    /// would without them.</summary>
    public const int CellLimit = 64;
    // A cell's edge is half a unit: 2⁻¹ of the field's frame, as a shift of a raw coordinate.
    private const int CellShift = (FixedQ4816.FractionBitCount - 1);

    private Slot[]? m_slots;

    // One witness and the sequence number its writes run under: zero while empty, odd while a write is under way.
    private struct Slot {
        public int Sequence;
        public long X;
        public long Y;
        public long Z;
    }

    /// <summary>Notes a point the field read at or below zero. A reading above zero, or a point whose slot already
    /// holds a point of the same cell or is being written, notes nothing.</summary>
    /// <param name="point">The point, in the field's own frame.</param>
    /// <param name="reading">The field's answer at <paramref name="point"/>.</param>
    public void Note(FixedVector3 point, FixedQ4816 reading) {
        if (reading > FixedQ4816.Zero) {
            return;
        }

        var (x, y, z) = (point.X.Value, point.Y.Value, point.Z.Value);
        var slots = (Volatile.Read(location: ref m_slots) ?? Allocate());
        ref var slot = ref slots[SlotOf(x: (x >> CellShift), y: (y >> CellShift), z: (z >> CellShift))];
        var sequence = Volatile.Read(location: ref slot.Sequence);

        if (((sequence & 1) != 0) ||
            ((sequence != 0) && ((slot.X >> CellShift) == (x >> CellShift)) && ((slot.Y >> CellShift) == (y >> CellShift)) && ((slot.Z >> CellShift) == (z >> CellShift)))) {
            return;
        }
        // The exchange is a full fence, so the point's writes follow it; the release publishes them before the even
        // sequence a reader checks.
        if (Interlocked.CompareExchange(comparand: sequence, location1: ref slot.Sequence, value: unchecked(sequence + 1)) != sequence) {
            return;
        }

        slot.X = x;
        slot.Y = y;
        slot.Z = z;
        // A sequence that wraps to zero reads as empty again: a miss, never a wrong point.
        Volatile.Write(location: ref slot.Sequence, value: unchecked(sequence + 2));
    }
    /// <summary>Returns whether a witness lies in the box <c>[<paramref name="lower"/>, <paramref name="upper"/>]</c>,
    /// corners included: a box no certified bound proves clear.</summary>
    /// <param name="lower">The box's least corner, in the field's own frame.</param>
    /// <param name="upper">The box's greatest corner, at or above <paramref name="lower"/> on every axis.</param>
    /// <returns><see langword="true"/> when a held point lies in the box; <see langword="false"/> when none is found
    /// among the cells it reads, which proves nothing.</returns>
    public bool Holds(FixedVector3 lower, FixedVector3 upper) {
        if (Volatile.Read(location: ref m_slots) is not { } slots) {
            return false;
        }

        var (x0, y0, z0) = ((lower.X.Value >> CellShift), (lower.Y.Value >> CellShift), (lower.Z.Value >> CellShift));
        var (x1, y1, z1) = ((upper.X.Value >> CellShift), (upper.Y.Value >> CellShift), (upper.Z.Value >> CellShift));

        var (spanX, spanY, spanZ) = (((x1 - x0) + 1L), ((y1 - y0) + 1L), ((z1 - z0) + 1L));

        if ((spanX is <= 0L or > CellLimit) || (spanY is <= 0L or > CellLimit) || (spanZ is <= 0L or > CellLimit) ||
            ((spanX * spanY * spanZ) > CellLimit)) {
            return false;
        }

        for (var x = x0; (x <= x1); x++) {
            for (var y = y0; (y <= y1); y++) {
                for (var z = z0; (z <= z1); z++) {
                    if (Within(lower: lower, slot: ref slots[SlotOf(x: x, y: y, z: z)], upper: upper)) {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    // Whether a slot holds, whole, a point of the box. The point is read between two reads of the sequence; only a point
    // that lies in the box pays the fence that orders its loads before the second read.
    private static bool Within(ref Slot slot, FixedVector3 lower, FixedVector3 upper) {
        var sequence = Volatile.Read(location: ref slot.Sequence);

        if ((sequence == 0) || ((sequence & 1) != 0)) {
            return false;
        }

        var (x, y, z) = (slot.X, slot.Y, slot.Z);

        if ((x < lower.X.Value) || (x > upper.X.Value) || (y < lower.Y.Value) || (y > upper.Y.Value) || (z < lower.Z.Value) || (z > upper.Z.Value)) {
            return false;
        }

        Interlocked.MemoryBarrier();
        return (Volatile.Read(location: ref slot.Sequence) == sequence);
    }
    // A cell's slot: its coordinates folded as the bounds cache folds a box's, so the slot is the same in every process.
    private static int SlotOf(long x, long y, long z) {
        var hash = ProbeHash.Create();

        hash.Add(value: x);
        hash.Add(value: y);
        hash.Add(value: z);
        return ((int)(hash.Value & (Slots - 1)));
    }
    private Slot[] Allocate() {
        var fresh = new Slot[Slots];

        return (Interlocked.CompareExchange(comparand: null, location1: ref m_slots, value: fresh) ?? fresh);
    }
}
