using Puck.Hosting.Jobs;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // A continuation keeps its group's authoring slot. Price only the work from this point to the next handoff,
    // above the inputs still charged to that slot. A smaller peak immediately opens room for new first slabs. A
    // refused growth retains just the inputs and waits in the pool, with the same progress and retirement rules as
    // a refinement. The job holds a work reference through settlement, including when retirement drops it unrun.
    private void WithWorkspace(Group group, long extra, Action work) {
        if (group.Retired) { return; }
        var peak = checked(group.Memory.Bytes + extra);

        if (group.Memory.TryReserve(peak)) {
            work();
        } else if (group.QueueWork()) {
            EnqueueStage(group, work, urgent: false, admission: new JobAdmission(group.Memory, peak) { KeepsReservation = true });
        }
    }

    // Estimates of concurrent native scratch. The account measures actual holdings, including any excess over
    // these estimates. Use the topology that survived each step, since a crossing can disappear in extraction,
    // a welded vertex can split at a crease, and the material cut can add triangles.
    // Weld planes, incident lists and split vertices, plus the four corner queries, answers and edge maps per quad.
    private static long FinishBytes(SdfContour contour) => 160L * contour.VertexCount + 352L * contour.QuadCount;

    // The cut writes temporary and final vertex and index planes together. Only boundary edges add sites, paired
    // vertices and midpoint lookups. At this point the search knows how many edges need them.
    private static long CutBytes(SdfContour contour, int edges) =>
        96L * contour.VertexCount + 192L * contour.QuadCount + 256L * edges;

    // The merge holds corner keys, their sorted copy and adjacency. Collapse holds per-site quadrics, samples,
    // candidates and fan lists. Include the feature-distance heap and rejection maps alongside the fixed planes.
    // Count the whole mesh even when several pieces level on different workers.
    private static long SimplifyBytes(SdfMesh mesh) => 640L * mesh.VertexCount + 256L * mesh.TriangleCount;
}
