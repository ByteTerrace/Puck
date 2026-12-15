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
// Far geometry consumes completed CPU products. The device need not place them in the mesh region.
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

    // The sky can wait on a routed scene before it has a live camera. Its first CPU product
    // participates in the minimum queue until the same witness FarReadiness accepts is available.
    // Keep this separate from InView so the sky requests neither a live draw nor its placement.
    private bool NeedsFarProduct(Group group) => !group.Fill && !group.RefusedBox &&
        FarTierOf(group) is { } far && FarCpuProduct(group, far) is null;

    private sealed partial class Group {
        public bool FarMinimum { get; set; }
        public bool ProductMinimum => SharedMinimum || FarMinimum;
    }

    // The tier a plan with no demand point asks of a group: its far tier while a product is owed and reads it, else its
    // floor.
    private int Undemanded(SdfMeshBakeGroup group) => (FarTierOf(group: group) ?? group.FloorTier);
    // Lists every group the demand has measured for the tier decisions once the far demand moved, so each is decided
    // against it. A group never measured is planned against it (Tiers). Under the gate, on the frame's thread.
    private void AttendFarDemand() {
        if (Interlocked.Exchange(location1: ref m_farDemandMoved, value: 0) == 0) { return; }
        // The tier decisions must read the new demand before reporting settled detail.
        Volatile.Write(location: ref m_detailQuiet, value: 0);
        foreach (var group in m_groups) {
            if (!group.Retired && group.Listed && group.HasDemandBox) { Attend(group: group); }
        }
    }

    /// <summary>Reads CPU readiness for the groups the current far product consumes.</summary>
    public SdfProductOutcome FarReadiness() {
        if (FarDemand is null || KernelIdentityPending || Volatile.Read(location: ref m_farDemandMoved) != 0) {
            return SdfProductOutcome.Pending;
        }
        using (EnterGate(site: SdfMeshBakeReport.Gate.Observe)) {
            if (m_program is null) { return SdfProductOutcome.Pending; }
            var outcome = SdfProductOutcome.Empty;
            foreach (var group in m_groups) {
                if (group.Retired || !group.Listed || group.RefusedBox || (FarTierOf(group: group) is not { } far)) { continue; }
                var ready = FarCpuProduct(group: group, far: far);
                if (ready is null) {
                    if (!group.RetryPending && group.CpuOutcome is SdfProductOutcome.Failed or SdfProductOutcome.ShapeRefused) { return group.CpuOutcome; }
                    outcome = SdfProductOutcome.Pending;
                } else if (outcome == SdfProductOutcome.Empty && ready.Mesh is not null) {
                    outcome = SdfProductOutcome.Ready;
                }
            }
            return outcome;
        }
    }

    private Group? FarCpuProduct(Group group, int far) {
        var identity = Identity.Value;
        if (!group.Fill && Uses(group, withinFarTier: true)) { return group; }
        var previous = group.Replaces;
        var terminal = group.CpuOutcome is SdfProductOutcome.ShapeRefused or SdfProductOutcome.Failed;
        if (previous is not null && previous.Shape == group.Shape && Uses(previous, withinFarTier: !terminal)) { return previous; }

        // A completed budget decision or a rung that meshed nothing settles at the best available result.
        if (previous is not null || !(group.DeclinedTier != TierDecline.None || group.FarHeldBack || group.EmptyResult || DetailSettled)) { return null; }
        return Uses(group, withinFarTier: false) ? group : null;

        bool Uses(Group candidate, bool withinFarTier) =>
            candidate.CpuOutcome is SdfProductOutcome.Ready or SdfProductOutcome.Empty &&
            candidate.Identity == identity && (!withinFarTier || candidate.Tier <= far);
    }

    // Collects each CPU product with the material offset from its numbering into the current plan.
    internal bool DescribeFarMeshes(Dictionary<int, SdfFarShown> into, SdfMeshClaims claims) {
        using (EnterGate(site: SdfMeshBakeReport.Gate.Observe)) {
            var degraded = false;
            foreach (var group in m_groups) {
                if (group.Retired || !group.Listed || !SdfFarProduct.Places(group: group)) { continue; }
                if (FarTierOf(group: group) is { } far) {
                    if (FarCpuProduct(group: group, far: far) is { CpuOutcome: SdfProductOutcome.Ready, Mesh: { } result } product &&
                        product.ProductNumbering.ShiftTo(to: group.MaterialOrder) is { } shift) {
                        Add(group.Selector, result, shift);
                        degraded |= product.Tier > far;
                    }
                } else if (group.Shown is { } shown && group.ShownNumbering.ShiftTo(to: group.MaterialOrder) is { } shift) {
                    Add(group.Selector, shown, shift);
                }
            }
            return degraded;
        }

        void Add(int selector, SdfMesh mesh, int shift) {
            claims.Claim(mesh);
            into[selector] = new SdfFarShown(Mesh: mesh, Shift: shift);
        }
    }
}
