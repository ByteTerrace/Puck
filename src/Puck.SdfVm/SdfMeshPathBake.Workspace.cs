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
        var peak = checked((group.Memory.Bytes + extra));

        if (TryReserveWork(group: group, peak: peak)) {
            work();
        } else if (group.QueueWork()) {
            EnqueueStage(group, work, urgent: false, admission: new JobAdmission(memory: group.Memory, peak: peak) { KeepsReservation = true });
        }
    }
    // Estimates of concurrent native scratch. The account measures actual holdings, including any excess over
    // these estimates. Use the topology that survived each step, since a crossing can disappear in extraction,
    // a welded vertex can split at a crease, and the material cut can add triangles.
    // Weld planes, incident lists and split vertices, plus the four corner queries, answers and edge maps per quad.
    // Each weld table has at least two slots per entry. Its slots borrow positions and store just
    // an index, saving at least two Vector3 values per entry before power-of-two rounding.
    private static long FinishBytes(SdfContour contour) => ((136L * contour.VertexCount) + (352L * contour.QuadCount));
    // The cut writes temporary and final planes together. A material island inside a face needs a centre
    // and edge middles even if every corner agrees. Search and quartering use disjoint, welded edge keys.
    // The original weld table and the shared edge index are already charged to the group's holdings.
    // Seam, topology and final fan lists reuse this peak in sequence. Each is released before the next
    // one starts and before the cut copies the position, normal, site, index and material planes.
    // An indexed fan pass reuses its ordered list for CPU corrections. Only the
    // bounded point window is additional, with three float4 rows per triangle.
    private long CutBytes(SdfContour contour, SdfMeshMaterialCut cut) =>
        ((((((96L * contour.VertexCount) + (192L * contour.QuadCount)) + (232L * cut.Edges)) +
        (128L * cut.QuarterEdges)) + (224L * cut.QuarterFaces)) +
        ((SamplesOnGpu && (cut.SeamField is { Field.IndexesRegions: true }))
            ? ((16L * SdfFanProbes.RowsPerFace) * Math.Min(val1: SdfFanProbes.Window, val2: (((long)SdfMeshMaterialCut.MaxTrianglesPerQuad) * contour.QuadCount)))
            : 0L));
    // The merge holds corner keys, their sorted copy and adjacency. Collapse holds per-site quadrics, samples,
    // candidates and fan lists. Include the feature-distance heap and rejection maps alongside the fixed planes.
    // Count the whole mesh even when several pieces level on different workers.
    private static long SimplifyBytes(SdfMesh mesh) => ((640L * mesh.VertexCount) + (256L * mesh.TriangleCount));
}
