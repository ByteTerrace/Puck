namespace Puck.SdfVm;

// Which rungs of a geometry's tier ladder are meshes of their own.
//
// A tier enters a group's mesh only through its final lattice (FinalFor): its cell floors the spacings the lattice
// refines toward, and a tier past the floor coarsens the lattice itself. The lattice spans the box the coarse search
// settled, which no tier reads, so once that box is known the lattices of every tier at or under the floor can be built
// and compared (TierRungs). Two tiers whose lattices refine alike mesh alike, sample for sample: a large part whose
// refinement stops at its most factor, or whose regions stop at their detail, means the same mesh at every tier finer
// than that, and each of those tiers is a store key of its own (SdfMeshBakeGroup.Sealed hashes the tier), so a walk that
// demands them bakes the same mesh again under each key, with the refinement's seconds and its peak each time.
//
// Invariant: a demand never asks a tier whose mesh a coarser rung of the same geometry equals. The one door is
// CanonicalTier, which DemandedTierOf (the one rule every plan and decision asks) applies to the tier it answers: it
// asks the coarsest tier of the run of equal rungs the asked tier lies in. What enforces it stops at what is known: the
// rungs of a geometry are learned from its first final lattice in this bake (LearnRungs), so a geometry no bake has
// sampled a final lattice of since it started is asked as before, and a bake already started at a merged tier finds the
// equal stored rung at its final lattice and loads it (TakesEqualRung) rather than sampling. The rungs are a derived
// product, identified by the geometry at its floor (SdfMeshBakeGroup.SealedAt), which names everything a mesh is a
// function of but the tier: a miss reads them again at the next final lattice.
public sealed partial class SdfMeshPathBake {
    // The rungs learned (TierRungs), by shape, with the geometry at its floor they were read from: written under the gate,
    // read from any thread, since a plan made on a build's thread asks a demanded tier; and how many of them merge a tier,
    // which a demand reads first.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<UInt128, (SdfMeshGeometry Key, uint Rungs)> m_tierRungs = new();
    private int m_mergedLadders;

    // Whether a group's rungs can be read from its final lattice: geometry whose tier moves nothing but the lattice. A glyph
    // thickens to its tier's cell and an operand snaps to it, both before any lattice; live geometry is another shape at
    // each step, and a fitted group's box is its glyphs'.
    private static bool RungsKnowable(Group group) =>
        (!group.Live && !group.Fitted && !group.Geometry.ReadsOperands && !group.Geometry.ContainsGlyph && (group.FinestTier < group.FloorTier));

    // The rungs at and under a group's floor that mesh differently, from the lattices of each tier over the box the coarse
    // search settled: bit t set where tier t's lattice refines otherwise than tier t + 1's, and the floor's bit always,
    // since past the floor every tier coarsens the lattice itself. A tier then means the mesh of the lowest set bit at or
    // above it. Off the gate, on the worker that settled the box.
    private static uint TierRungs(Group group) {
        var floor = Math.Min(val1: group.FloorTier, val2: SdfMeshTier.Last);
        var rungs = (1u << floor);
        var coarser = FinalFor(group: group, tier: floor);

        for (var tier = (floor - 1); (tier >= group.FinestTier); tier--) {
            var here = FinalFor(group: group, tier: tier);

            if (!SameRefinement(here: here, other: coarser)) { rungs |= (1u << tier); }
            coarser.Dispose();
            coarser = here;
        }
        coarser.Dispose();
        return rungs;
    }
    // The rungs a group's geometry is known by, or null where no final lattice of it has been read. Any thread.
    private uint? KnownRungs(Group group) =>
        ((m_tierRungs.TryGetValue(key: group.Shape, value: out var known) && (group.LadderKey == known.Key)) ? known.Rungs : null);
    // Whether two final lattices of one group refine alike: the same lattice, regions and factors, and the same splits the
    // sampled lattice's plan reads (FactorOf, ThinSplit), which are all a tier moves of what the bake makes.
    private static bool SameRefinement(FinalLattice here, FinalLattice other) {
        if ((here.Lattice.Dims != other.Lattice.Dims) || (here.Lattice.Cell != other.Lattice.Cell) || (here.Lattice.Origin != other.Lattice.Origin) ||
            (here.Factor != other.Factor) || (here.PastFloor != other.PastFloor) || (here.MostRefinement != other.MostRefinement) || (here.FineCell != other.FineCell)) { return false; }

        var (split, axis) = FactorOf(final: here);
        var (otherSplit, otherAxis) = FactorOf(final: other);

        return ((split == otherSplit) && (axis == otherAxis) && (ThinSplit(final: here, factor: split) == ThinSplit(final: other, factor: otherSplit)) &&
            here.Regions.AsSpan().SequenceEqual(other: other.Regions));
    }
    // The run of equal rungs a tier lies in: from the tier after the previous set bit below it to the lowest set bit at or
    // above it.
    private static (int Finest, int Coarsest) EqualRungs(uint rungs, int tier) {
        var at = Math.Clamp(value: tier, min: 0, max: SdfMeshTier.Last);
        var above = (rungs & ~((1u << at) - 1u));

        if (above == 0u) { return (tier, tier); }

        var below = (rungs & ((1u << at) - 1u));

        return ((below == 0u) ? 0 : (System.Numerics.BitOperations.Log2(value: below) + 1), System.Numerics.BitOperations.TrailingZeroCount(value: above));
    }
    // Keeps a group's rungs for every plan and decision after. Under the gate.
    private void LearnRungs(Group group, uint rungs) {
        if (group.LadderKey is not { } key) { return; }

        var merged = Merges(group: group, rungs: rungs);

        if (m_tierRungs.TryGetValue(key: group.Shape, value: out var known)) {
            if ((known.Key == key) && (known.Rungs == rungs)) { return; }
            if (Merges(group: group, rungs: known.Rungs)) { _ = Interlocked.Decrement(location: ref m_mergedLadders); }
        }
        m_tierRungs[group.Shape] = (key, rungs);
        if (merged) {
            _ = Interlocked.Increment(location: ref m_mergedLadders);
            Library.Cache.Count(kind: SdfMeshCache.LaddersMerged);
        }
    }
    // Whether a group's rungs merge any of its tiers at or under its floor.
    private static bool Merges(SdfMeshBakeGroup group, uint rungs) =>
        (System.Numerics.BitOperations.PopCount(value: rungs) < ((Math.Min(val1: group.FloorTier, val2: SdfMeshTier.Last) - group.FinestTier) + 1));
    // The tier a demand for `tier` asks of a group: the coarsest of the equal rungs it lies in, where the group's rungs are
    // known and its slot's scale stands where it was sealed; `tier` otherwise. A plan asks a group's tier before sealing
    // it, when its ladder key is not yet made: a static group that reads no slot's pose is then named by its shape alone,
    // which with the tier is everything its geometry hashes (SdfMeshGeometryBuilder), and any other group asks as
    // planned until it is sealed. Read from any thread.
    private int CanonicalTier(SdfMeshBakeGroup group, int tier) {
        if ((Volatile.Read(location: ref m_mergedLadders) == 0) || (tier >= group.FloorTier) || group.Geometry.ReadsOperands ||
            !m_tierRungs.TryGetValue(key: group.Shape, value: out var entry) || (FinestTierNow(group: group) != group.FinestTier)) { return tier; }

        var named = ((group.LadderKey is { } key) ? (key == entry.Key) : (!group.Dynamic && (group.Geometry.Poses.Count == 0)));

        return (named ? EqualRungs(rungs: entry.Rungs, tier: tier).Coarsest : tier);
    }
    // Whether a tier of a group is a mesh of its own: not one a coarser rung of the same geometry equals.
    private bool OwnRung(SdfMeshBakeGroup group, int tier) => (CanonicalTier(group: group, tier: tier) == tier);

    // Learns a group's rungs at its final lattice and, for a static group whose tier a stored rung equals, loads that rung
    // in place of sampling the lattice, which the group samples should the read miss (Load). Whether it loads. A ladder's
    // fill of such a tier ends so too: no demand asks it, so the store needs no entry of it. Under the gate.
    private bool TakesEqualRung(Group group, FinalLattice final, uint rungs) {
        LearnRungs(group: group, rungs: rungs);
        if (group.Dynamic) { return false; }

        var (finest, coarsest) = EqualRungs(rungs: rungs, tier: group.Tier);
        var identity = Identity.Value;

        for (var tier = coarsest; (tier >= Math.Max(val1: finest, val2: group.FinestTier)); tier--) {
            if ((tier == group.Tier) || (group.SealedAt(tier: tier) is not { } rung) || !Library.Holds(geometry: rung, identity: identity)) { continue; }
            group.Final = final;
            group.Deferred = SlabOf(group: group);
            group.Next = null;
            group.Contouring = true;
            group.LoadsRung = rung;
            m_loadsQueued++;
            SdfMeshBakeReport.RungEqual(group: group, residency: Residency, rungs: rungs, tier: tier);
            ScheduleLoad(group: group);
            return true;
        }
        return false;
    }
}
