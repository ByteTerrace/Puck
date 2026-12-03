using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

// WHERE HUMANS STAND. One image holds where the bodies humans attend from stood when it was last read (ReadOccupied):
// the bodies humans occupy (IsHumanOccupied) and the bodies a participant possesses (a camera a seat flies, a vehicle
// it drives), which a human sees and hears through while its own body idles elsewhere. One query answers how near the
// nearest of them is to a point (NearestOccupiedSquared), through the sweep grid every other range query of the
// population uses. The population reads the image before it plans a tick, for its kits' far cadences, the host reads
// it when it settles a world's sessions, for a surface's attention, and the tick reads it for a machine's attention;
// all then ask the same query, so they cannot disagree on who is near.
public sealed partial class WorldPopulation {
    // The cell the occupied image is gridded at when no kit authors a far distance: a width for the index alone, since
    // a query visits whatever cells its reach covers.
    private static readonly FixedQ4816 OccupiedCellWidth = FixedQ4816.FromInteger(value: 32L);

    private FixedSweepGrid? m_occupiedGrid;
    private FixedSweepSphere[] m_occupiedSpheres = [];
    // Each occupied body's position as of the last read, by slot: a body moves during the tick that reads it.
    private FixedVector3[] m_occupiedCenters = [];
    private int[] m_occupiedCandidates = [];
    private int m_occupiedCount;

    /// <summary>Finds the first slot at or after <paramref name="from"/> that a human occupies
    /// (<see cref="IsHumanOccupied"/>).</summary>
    /// <param name="from">The slot to search from; a value past the capacity finds none.</param>
    /// <returns>The slot, or -1 when no human occupies a slot at or after <paramref name="from"/>.</returns>
    public int NextHumanOccupied(int from) {
        for (var index = Math.Max(val1: from, val2: 0); (index < Capacity); index++) {
            if (IsHumanOccupied(bodyIndex: index)) {
                return index;
            }
        }

        return -1;
    }
    // Whether any kit authors a far cadence, and so whether a tick reads the occupied image before it plans.
    private bool HasFarCadence() {
        foreach (var kit in m_kits) {
            if (kit.AutonomousFar is not null) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Reads where the bodies humans occupy, and the bodies a participant possesses
    /// (<see cref="BodyProducerStandDown.Possessed"/>, as the last <see cref="SyncPossession"/> left it), stand now,
    /// replacing the image <see cref="NearestOccupiedSquared"/> answers from. Runs between this population's steps or
    /// before a step plans its bodies, never while a kit partition runs.</summary>
    public void ReadOccupied() {
        ThrowIfPartitioned();
        if (m_occupiedGrid is null) {
            m_occupiedGrid = new FixedSweepGrid(capacity: Capacity);
            m_occupiedSpheres = new FixedSweepSphere[Capacity];
            m_occupiedCenters = new FixedVector3[Capacity];
            m_occupiedCandidates = new int[Capacity];
        }
        m_occupiedCount = 0;
        for (var index = 0; (index < Capacity); index++) {
            if (
                (m_entries[index] is not { Active: true, Body: { } body } entry) ||
                (!IsHumanOccupied(bodyIndex: index) && ((entry.ProducerState.StandDown & BodyProducerStandDown.Possessed) == BodyProducerStandDown.None))
            ) {
                continue;
            }

            var center = body.FixedPosition;

            m_occupiedCenters[index] = center;
            m_occupiedSpheres[m_occupiedCount++] = new FixedSweepSphere(Center: center, Index: index, Radius: FixedQ4816.Zero);
        }

        var width = OccupiedCellWidth;

        foreach (var kit in m_kits) {
            if (kit.AutonomousFar is { } far) { width = FixedQ4816.Max(x: width, y: far.Beyond); }
        }
        m_occupiedGrid.Rebuild(minimumCellWidth: width, spheres: m_occupiedSpheres.AsSpan(length: m_occupiedCount, start: 0));
    }
    /// <summary>Reads the squared distance from a point to the nearest body a human occupied when the image was last
    /// read (<see cref="ReadOccupied"/>), among those within <paramref name="reach"/> of it.</summary>
    /// <param name="point">The point, in this world's coordinates.</param>
    /// <param name="reach">The distance searched, at least zero.</param>
    /// <returns>The squared distance, or <see langword="null"/> when no occupied body stood within
    /// <paramref name="reach"/> of the point or the image holds none.</returns>
    /// <param name="among">The bodies the query counts: every occupied body by default, or only those a region holds
    /// (<see cref="OccupiedAmong.Held"/>).</param>
    public FixedQ4816? NearestOccupiedSquared(in FixedVector3 point, FixedQ4816 reach, OccupiedAmong among = default) =>
        NearestOccupiedWith(among: among, candidates: m_occupiedCandidates, front: null, point: in point, reach: reach);
    /// <summary>Reads the squared distance from a point on a face to the nearest body a human occupied when the image
    /// was last read (<see cref="ReadOccupied"/>), among those within <paramref name="reach"/> of it that stand before
    /// the face or no farther than <paramref name="behind"/> behind its plane.</summary>
    /// <param name="point">The point on the face, in this world's coordinates.</param>
    /// <param name="reach">The distance searched, at least zero.</param>
    /// <param name="facing">The unit normal of the face, pointing to the side it faces.</param>
    /// <param name="behind">The distance behind the face's plane a body may stand, at least zero.</param>
    /// <returns>The squared distance, or <see langword="null"/> when no occupied body stood there or the image holds
    /// none.</returns>
    /// <param name="among">The bodies the query counts: every occupied body by default, or only those a region holds
    /// (<see cref="OccupiedAmong.Held"/>).</param>
    public FixedQ4816? NearestOccupiedBeforeSquared(in FixedVector3 point, FixedQ4816 reach, in FixedVector3 facing, FixedQ4816 behind, OccupiedAmong among = default) =>
        NearestOccupiedWith(among: among, candidates: m_occupiedCandidates, front: (facing, behind), point: in point, reach: reach);
    // The same query over a caller's scratch, at least as long as the image holds occupied bodies, so the partitions of
    // a plan fork ask side by side: the image is read-only between two reads.
    private FixedQ4816? NearestOccupiedWith(in FixedVector3 point, FixedQ4816 reach, int[] candidates, (FixedVector3 Facing, FixedQ4816 Behind)? front, OccupiedAmong among = default) {
        if ((m_occupiedGrid is not { } grid) || (m_occupiedCount == 0)) {
            return null;
        }

        var count = grid.Query(box: FixedAabb.Around(center: point, radius: reach), destination: candidates);
        var limit = (reach * reach);
        FixedQ4816? nearest = null;

        for (var candidate = 0; (candidate < count); candidate++) {
            if (!among.Counts(body: candidates[candidate])) {
                continue;
            }

            var offset = (m_occupiedCenters[candidates[candidate]] - point);
            var squared = offset.LengthSquared;

            if ((front is { } face) && (FixedVector3.Dot(left: offset, right: face.Facing) < -face.Behind)) {
                continue;
            }
            // The box holds its corners, which lie past the reach.
            if ((squared <= limit) && ((nearest is not { } least) || (squared < least))) {
                nearest = squared;
            }
        }

        return nearest;
    }
}
/// <summary>Which occupied bodies a query of the occupied image counts (<see cref="WorldPopulation.NearestOccupiedSquared"/>):
/// every one, the default, or only those a held set marks, such as the bodies a region holds
/// (<see cref="WorldEventFeed.Holds"/>).</summary>
public readonly ref struct OccupiedAmong {
    private readonly ReadOnlySpan<bool> m_held;
    private readonly bool m_restricted;

    private OccupiedAmong(ReadOnlySpan<bool> held) {
        m_held = held;
        m_restricted = true;
    }

    /// <summary>Returns a set that counts only the bodies <paramref name="held"/> marks.</summary>
    /// <param name="held">The latches by body index; a body past its end is not counted, so an empty span counts none.</param>
    /// <returns>The restricted set, which borrows <paramref name="held"/>.</returns>
    public static OccupiedAmong Held(ReadOnlySpan<bool> held) => new(held: held);

    /// <summary>Returns whether the set counts a body.</summary>
    /// <param name="body">The body index.</param>
    /// <returns><see langword="true"/> for every body of an unrestricted set, or for one the held latches mark.</returns>
    public bool Counts(int body) => (!m_restricted || (((uint)body < (uint)m_held.Length) && m_held[body]));
}
