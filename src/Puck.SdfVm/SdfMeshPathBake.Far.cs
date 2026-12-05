using Puck.Maths;

namespace Puck.SdfVm;

// The far tier: what a far product (SdfFarProduct) derives from when the store holds none. While a product is owed from
// the bake's residency (FarDemand), every group a product reads (SdfFarProduct.Reads) is demanded at least at its far tier
// (SdfMeshTier.Far): the coarser of its floor and the rung under half the product's cell, its coarsest rung where its box
// stays under the product's least size. That demand joins the views' demand as one more demand point would, the finer of
// the two winning (DemandedTierOf), so a residency's demand is the union of its views' and a far viewer's, and a far
// viewer's never asks more than the far tier. A product the store holds is read before any demand is set (its name is
// the world's plan, SdfFarProduct.Take), so a bake carries far demand only while a product is derived from it.
//
// Invariant: a product is taken only once every group it reads draws a mesh at its far tier or finer, or the detail has
// settled against the far demand (FarTierLanded), so a group a view left at a coarser rung (one out of every view's
// frustum) enters a product at that rung only where the budget held its far tier back. Enforced at the one door that
// hands a product a bake's meshes, the presentation's PublishFarProduct, which asks FarTierLanded first.
public sealed partial class SdfMeshPathBake {
    // The far product the bake's residency owes, or null; whether it moved since the tier decisions last attended to it.
    private SdfFarProductOptions? m_farDemand;
    private int m_farDemandMoved;

    /// <summary>Gets or sets the far product the bake's residency owes (<see cref="SdfFarProduct"/>): while set, every
    /// group a product reads is demanded at least at its far tier (<see cref="SdfMeshTier.Far"/>) beside the tier its
    /// views ask; <see langword="null"/>, the default, demands nothing past the views'. Set it on the frame's thread; a
    /// plan made on another thread reads it as it stands.</summary>
    public SdfFarProductOptions? FarDemand {
        get => Volatile.Read(location: ref m_farDemand);
        set {
            if (Equals(objA: Volatile.Read(location: ref m_farDemand), objB: value)) { return; }
            Volatile.Write(location: ref m_farDemand, value: value);
            _ = Interlocked.Exchange(location1: ref m_farDemandMoved, value: 1);
        }
    }

    // The far tier a group is demanded at while a product is owed, held to its rungs, or null for a group no product reads
    // or with none owed.
    private int? FarTierOf(SdfMeshBakeGroup group) {
        if ((FarDemand is not { } far) || !SdfFarProduct.Reads(group: group)) { return null; }

        var tier = SdfMeshTier.Far(cell: far.Cell, coarsest: group.CoarsestTier, floor: group.FloorTier, longestExtent: VectorFunctions.MaxComponent(value: (group.PlannedHigh - group.PlannedLow)), minimumSize: far.MinimumSize);

        return SdfMeshTier.Clamp(coarsest: group.CoarsestTier, finest: FinestTierNow(group: group), tier: tier);
    }
    // The finer of the tier the views demand of a group and its far tier.
    private int WithFarTier(SdfMeshBakeGroup group, int demanded) =>
        ((FarTierOf(group: group) is { } far) ? Math.Min(val1: demanded, val2: far) : demanded);
    // Whether an owed far product reads a group planned at its tier: one at its far tier or coarser.
    private bool FarReads(SdfMeshBakeGroup group) => ((FarTierOf(group: group) is { } far) && (group.Tier >= far));
    // The tier a plan with no demand point asks of a group: its far tier while a product is owed and reads it, else its
    // floor.
    private int Undemanded(SdfMeshBakeGroup group) => (FarTierOf(group: group) ?? group.FloorTier);
    // Lists every group the demand has measured for the tier decisions once the far demand moved, so each is decided
    // against it. A group never measured is planned against it (Tiers). Under the gate, on the frame's thread.
    private void AttendFarDemand() {
        if (Interlocked.Exchange(location1: ref m_farDemandMoved, value: 0) == 0) { return; }
        // The detail settled against the demand before it moved is not settled against this one (FarTierLanded).
        Volatile.Write(location: ref m_detailQuiet, value: 0);
        foreach (var group in m_groups) {
            if (!group.Retired && group.Listed && group.HasDemandBox) { Attend(group: group); }
        }
    }

    /// <summary>Returns whether every group a far product reads draws a mesh at its far tier or finer, or finished with
    /// no surface, or the detail has settled against the far demand with some held back (by the budget, or a tier that
    /// meshed nothing): what a product taken from the bake's latest frame may be derived from (<see cref="FarDemand"/>).
    /// True when no product is owed; false until the tier decisions have read a demand that moved. Takes the gate; on the
    /// frame's thread.</summary>
    /// <returns>Whether the far tier has landed.</returns>
    public bool FarTierLanded() {
        if (FarDemand is null) { return true; }
        if (Volatile.Read(location: ref m_farDemandMoved) != 0) { return false; }
        if (DetailSettled) { return true; }
        using (EnterGate(site: SdfMeshBakeReport.Gate.Observe)) {
            foreach (var group in m_groups) {
                if (group.Retired || !group.Listed || group.RefusedBox || (FarTierOf(group: group) is not { } far)) { continue; }

                var drawing = (group.Replaces ?? group);

                if (!drawing.Done || (drawing.Tier > far)) { return false; }
            }
        }
        return true;
    }

    // Names the mesh each listed group a far product places draws (SdfFarProduct.Places), by the group's selector, with
    // the offset its draws add to its triangles' ids (FrameAccess.MaterialOf): what a far product's derivation places at
    // the plan's placements of that group, whatever tier it was baked at (SdfFarProduct.Take). A group drawing nothing, or
    // a mesh no offset carries onto its own ids, is left out. Takes the gate; on the frame's thread.
    internal void DescribeShown(Dictionary<int, SdfFarShown> into) {
        using (EnterGate(site: SdfMeshBakeReport.Gate.Observe)) {
            foreach (var group in m_groups) {
                if (group.Retired || !group.Listed || !SdfFarProduct.Places(group: group) || (group.Shown is not { } shown)) { continue; }
                if (group.ShownNumbering.ShiftTo(to: group.MaterialOrder) is { } shift) { into[group.Selector] = new SdfFarShown(Mesh: shown, Shift: shift); }
            }
        }
    }
}
