using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    // The passes an upload counts, in recording order: the fillers' first transitions and clears, the regions' copies, the
    // sky's CPU environment candidate projection, the still words, the posed vertices and the world's shadow layers. The
    // graph counts the device map and reduction in their own passes.
    private const int FillersPass = 0;
    private const int UploadPass = 1;
    private const int EnvironmentPass = 2;
    private const int StillPass = 3;
    private const int PosePass = 4;
    private const int ShadowsPass = 5;

    private static readonly string[] PassLabelTable = ["fillers", "upload", "environment", "still", "pose", "shadows"];
    private static readonly WorkClass[] PassClassTable = [WorkClass.Deterministic, WorkClass.PerBackendDeterministic, WorkClass.Deterministic, WorkClass.Deterministic, WorkClass.Deterministic, WorkClass.PerBackendDeterministic];

    // The ledger every wrapped GPU service counts into: the owner's (a residency that outlives device-loss rebuilds) or
    // the tables' own.
    private readonly GpuWorkLedger m_work;

    // The pass configuration's revision: one more for every UploadProgram and every InstallReload that installs a
    // pipeline, so a sample says which program and kernel set its counts ran under.
    private long m_workRevision;

    /// <summary>Gets the labels of an upload's passes, in submission order: <c>fillers</c>, the fillers' first transitions
    /// and clears, on the first upload alone; <c>upload</c>, the region copies; <c>environment</c>, the CPU projection
    /// deciding whether a procedural sky owes a device refresh; <c>still</c>, the still words (<see cref="SdfMeshStill"/>),
    /// one dispatch over the staged draws; <c>pose</c>, the posed vertices
    /// (<see cref="SdfMeshPosed"/>), one dispatch a pose set, skipped while the slot's vertices stand for the inputs; and <c>shadows</c>, the world's shadow layers
    /// (<see cref="SdfWorldShadows"/>). An upload skips a pass it has no work for, which then reads skipped.</summary>
    public static ReadOnlySpan<string> PassLabels => PassLabelTable;
    /// <summary>Gets what two runs of each pass may be held to agree on, in <see cref="PassLabels"/> order:
    /// <c>fillers</c>, <c>environment</c>, <c>still</c> and <c>pose</c>, whose dispatches follow the staged draws, the views'
    /// overlays and whether what the pose kernel reads moved (<see cref="SdfPoseStanding"/>), are <see cref="WorkClass.Deterministic"/>; <c>upload</c> is
    /// <see cref="WorkClass.PerBackendDeterministic"/>, because what it writes and copies follows the residency policy
    /// each device's memory profile selects; <c>shadows</c> is <see cref="WorkClass.PerBackendDeterministic"/> too, since
    /// the layers it draws follow the frames the residency packs on that device.</summary>
    public static ReadOnlySpan<WorkClass> PassClasses => PassClassTable;
    /// <summary>Gets the GPU work the tables' uploads recorded, for the newest upload known to have completed.</summary>
    public IGpuWorkSource Work =>
        m_work;

    private void ReconfigureWork() {
        m_workRevision++;
        m_work.Configure(
            passClasses: PassClassTable,
            passLabels: PassLabelTable,
            revision: m_workRevision
        );
    }
}
