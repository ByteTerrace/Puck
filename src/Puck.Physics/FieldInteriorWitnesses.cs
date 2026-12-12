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
/// none. A witness is an immutable object published whole by one reference write, so a reader on any thread takes a
/// point some writer noted, never a mixture of two.</para>
/// <para><b>Storage.</b> One slot per cell hash, at most <see cref="Slots"/>, allocated at the first witness: a cell's
/// first witness stays until another cell's takes the slot, so a witness is allocated only when a slot changes cell.
/// The cell a slot was meant for is not checked: any held point that lies in the box refuses it, whichever cell it came
/// from.</para>
/// </remarks>
public sealed class FieldInteriorWitnesses {
    /// <summary>The slots one index holds.</summary>
    public const int Slots = 512;
    /// <summary>The most cells one query reads: a box spanning more is not refused by its witnesses and walks as it
    /// would without them.</summary>
    public const int CellLimit = 64;
    // A cell's edge is half a unit: 2⁻¹ of the field's frame, as a shift of a raw coordinate.
    private const int CellShift = (FixedQ4816.FractionBitCount - 1);

    private Witness?[]? m_slots;

    // One point the field read inside, in raws, never changed once made.
    private sealed class Witness(long x, long y, long z) {
        public readonly long X = x;
        public readonly long Y = y;
        public readonly long Z = z;
    }

    /// <summary>Notes a point the field read at or below zero. A reading above zero, or a point whose slot already
    /// holds a point of the same cell, notes nothing.</summary>
    /// <param name="point">The point, in the field's own frame.</param>
    /// <param name="reading">The field's answer at <paramref name="point"/>.</param>
    public void Note(FixedVector3 point, FixedQ4816 reading) {
        if (reading > FixedQ4816.Zero) {
            return;
        }

        var (x, y, z) = (point.X.Value, point.Y.Value, point.Z.Value);
        var slots = (Volatile.Read(location: ref m_slots) ?? Allocate());
        ref var slot = ref slots[SlotOf(x: (x >> CellShift), y: (y >> CellShift), z: (z >> CellShift))];

        if ((Volatile.Read(location: ref slot) is { } held) &&
            ((held.X >> CellShift) == (x >> CellShift)) && ((held.Y >> CellShift) == (y >> CellShift)) && ((held.Z >> CellShift) == (z >> CellShift))) {
            return;
        }

        // Two writers racing on one slot each leave a whole witness; the later stands.
        Volatile.Write(location: ref slot, value: new Witness(x: x, y: y, z: z));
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
        // Each span is bounded before the three are multiplied; a raw shifted down by CellShift cannot reach a cell
        // coordinate whose increment wraps.
        var (spanX, spanY, spanZ) = (((x1 - x0) + 1L), ((y1 - y0) + 1L), ((z1 - z0) + 1L));

        if ((spanX is <= 0L or > CellLimit) || (spanY is <= 0L or > CellLimit) || (spanZ is <= 0L or > CellLimit) ||
            ((spanX * spanY * spanZ) > CellLimit)) {
            return false;
        }

        for (var x = x0; (x <= x1); x++) {
            for (var y = y0; (y <= y1); y++) {
                for (var z = z0; (z <= z1); z++) {
                    if ((Volatile.Read(location: ref slots[SlotOf(x: x, y: y, z: z)]) is { } witness) &&
                        (witness.X >= lower.X.Value) && (witness.X <= upper.X.Value) && (witness.Y >= lower.Y.Value) &&
                        (witness.Y <= upper.Y.Value) && (witness.Z >= lower.Z.Value) && (witness.Z <= upper.Z.Value)) {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    // A cell's slot: its coordinates folded as the bounds cache folds a box's, so the slot is the same in every process.
    private static int SlotOf(long x, long y, long z) {
        var hash = ProbeHash.Create();

        hash.Add(value: x);
        hash.Add(value: y);
        hash.Add(value: z);
        return ((int)(hash.Value & (Slots - 1)));
    }
    private Witness?[] Allocate() {
        var fresh = new Witness?[Slots];

        return (Interlocked.CompareExchange(comparand: null, location1: ref m_slots, value: fresh) ?? fresh);
    }
}
