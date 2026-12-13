namespace Puck.SdfVm;

public sealed partial class SdfMeshBakeClosure {
    // The members the bake's walks reach only through a marked boundary (Puck.Abstractions.CodeIdentityBoundaryAttribute:
    // its jobs, its refinement queue, a take's price), each with why it changes no mesh, so the identity leaves it out:
    // a member, keyed by its canonical name, or a type with the types nested in it. A hidden member with no reason here is
    // folded into the identity and reported ("[code identity] Unlisted hidden member"); SdfMeshBakeClosureLawTests holds
    // the bake to none.
    private static readonly IReadOnlyDictionary<string, string> NeutralMembers = new Dictionary<string, string>(comparer: StringComparer.Ordinal) {
        // A stage's rank against the other residencies' (StageJob.DisplayRank, read by the bakes' peers' order).
        ["Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.DisplayRankOf`0(Puck.SdfVm.SdfMeshPathBake/Group,Double)Single"] = RankReason,
        ["Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.get_Weight`0()Double instance"] = RankReason,
        // The refinement queue's door counts the refinements holding their reservation (SdfMeshPathBake.RefinementsHeld).
        ["Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/Group.HoldRefinement`0()Void instance"] = "Counts a refinement holding its group's reservation, which paces when refinements start and never what one samples.",
        // A take's price (SdfMeshPathBake.BakePrice) reads a lattice's searched rows to weigh its GPU work.
        ["Puck.SdfVm!Puck.SdfVm.SdfMeshBakeRequest.get_SearchedRows`0()Int32 instance"] = "A take's price batches, splits and charges lattices by their GPU work, never a sample's answer.",
        // A field slice's completion job (SliceCompletion) runs the slice's completion action.
        ["Puck.SdfVm!Puck.SdfVm.SdfFieldSlice"] = "A field slice is the distance diagnostic's cut through the field: its samples and completion draw an image, never a mesh.",
        // A stage's unit past the pool's bound is named by the phase of its work's longest stretch (StageJob.OverBoundName).
        ["Puck.Abstractions!Puck.Abstractions.Jobs.IResumableWorkPhases"] = PhaseReason,
    };

    private const string PhaseReason = "A resumable work's longest phase names where a unit past the pool's bound ran, for the bake report alone, never what the work makes.";

    private const string RankReason = "A stage's rank on the display orders the pool's work across residencies, never what a stage makes.";
}
