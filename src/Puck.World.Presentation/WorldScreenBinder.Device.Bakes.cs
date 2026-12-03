using Puck.SdfVm;

namespace Puck.World;

// The presentation's mesh-path bakes as the console reads them (world.wait bakes): settled since a mark once the engine is
// ready (WorldRenderProbe.IsReady), the world's presenter has captured SdfMeshTier.SettleFrames frames after the mark and
// holds the program the latest one's content called for (SdfCompositionFrameSource.Building false), the world's
// residency (ViewHost) bakes that very program with its meshes at the detail its demand asks
// (SdfMeshPathBake.DetailSettled), and neither it nor any residency the binder renders besides it, a session view's, a
// routed scene's or an infinity layer's, owes a group of its program while a view draws it (SdfMeshPathBake.StillPending,
// Driven): live geometry's next plans (a body that keeps cutting, a field that keeps moving) hold no wait once it draws a
// mesh of its own shape, or a world in motion would never settle. Without the frames and the
// program, a change delivered before the wait (a world.reload, a camera moved to a stop) reads settled while its program
// is still queued or building, or while the bake has yet to measure its groups against the moved demand, since the
// residency's bake of what came before it is done. The detail is the world's own residency's: the others draw at their
// own cadence, so one that stops drawing would hold a wait on frames that never come. The world's own residency holds
// none of those conditions while it stands aside (HostStandsAside). Read on the host pump.
public sealed partial class WorldScreenBinder : IWorldBakeReadiness {
    /// <inheritdoc/>
    public long Frames => (Presenter?.Composed.Frames ?? 0L);
    /// <inheritdoc/>
    public long Work => SdfMeshPathBake.Begun;

    // Whether the world's own residency owes a reading nothing: it stands parked (SdfWorldResidency.StandsParked: no render
    // or sight has wanted it since it gave its tables back) and the last Dress presented no seat in this world
    // (WorldFramePresenter.SeatsHere). The seat count closes the frame between the Dress that brings a seat home and the
    // next frame's seated want (SdfWorldPasses.BeginFrame) claiming the wake, in which the residency still stands parked
    // though a seat now sees it; a window onto the world claims the wake through the sight's want before its frame renders.
    internal bool HostStandsAside => ((ViewHost is { StandsParked: true }) && (Presenter is { SeatsHere: 0 }));

    /// <inheritdoc/>
    public bool IsSettledSince(long mark) => (
        (m_renderProbe?.IsReady ?? false) &&
        (Presenter is { } presenter) &&
        ((presenter.Composed.Frames - mark) >= SdfMeshTier.SettleFrames) &&
        !presenter.Composed.Building &&
        !m_stamps.Rigid.HasPendingScatterCells &&
        (ViewHost is { } world) &&
        (HostStandsAside || ((world.MeshPathBake is { StillPending: false, DetailSettled: true } bake) && ReferenceEquals(objA: bake.Program, objB: presenter.Composed.Program))) &&
        !ViewsBake()
    );
    /// <inheritdoc/>
    public string? PendingReasonSince(long mark) {
        if (IsSettledSince(mark: mark)) {
            return null;
        }
        if ((ViewHost is not { } world) || (Presenter is not { } presenter)) {
            return "the engine is not ready, so the world has drawn no program to bake";
        }
        // The bake starts on its own kernels while the frame's pipelines still build (SdfWorldPipelines.PollRequired).
        if (!(m_renderProbe?.IsReady ?? false)) {
            var notReady = (m_renderProbe?.NotReadyReason ?? "the renderer has not been composed");

            return ((world.MeshPathBake.Program is null)
                ? $"the engine is not ready ({notReady}), so the world has drawn no program to bake"
                : $"the engine is not ready ({notReady}), while the world's bake runs: {world.MeshPathBake.Describe()}");
        }
        if ((presenter.Composed.Frames <= mark) || presenter.Composed.Building) {
            return "the world's program is still being built from the content the wait armed on";
        }
        if ((presenter.Composed.Frames - mark) < SdfMeshTier.SettleFrames) {
            return "the world's bake is still measuring its groups against the demand the wait armed on";
        }

        var names = new List<string>();
        var parked = HostStandsAside;

        if (!parked && !ReferenceEquals(objA: world.MeshPathBake.Program, objB: presenter.Composed.Program)) {
            names.Add(item: $"the world's bake holds another program than the presenter's ({Reasons(bake: world.MeshPathBake)}) {world.MeshPathBake.Describe()}");
        } else if (!parked && world.MeshPathBake.StillPending) {
            names.Add(item: Named(bake: world.MeshPathBake));
        }
        foreach (var residency in m_routedResidencies.Values) {
            if (Bakes(bake: residency.MeshPathBake)) { names.Add(item: Named(bake: residency.MeshPathBake)); }
        }
        foreach (var view in m_viewResidencies.Values) {
            if (Bakes(bake: view.Residency.MeshPathBake)) { names.Add(item: Named(bake: view.Residency.MeshPathBake)); }
        }
        foreach (var entry in InfinityEntries()) {
            if ((entry.Residency is { } residency) && Bakes(bake: residency.MeshPathBake)) { names.Add(item: Named(bake: residency.MeshPathBake)); }
        }

        if ((names.Count == 0) && !parked && !world.MeshPathBake.DetailSettled) {
            return $"the world's meshes are still moving to the detail their demand asks ({Reasons(bake: world.MeshPathBake)}): {world.MeshPathBake.Describe()}";
        }
        if ((names.Count == 0) && m_stamps.Rigid.HasPendingScatterCells) {
            return "scatter cells pending";
        }

        return $"still baking: {string.Join(separator: ", ", values: names)}";

        // What holds a bake, then its report, which opens with its own tag ([sdf.mesh-bake]) that `puck world player` cuts at.
        static string Named(SdfMeshPathBake bake) => $"({Reasons(bake: bake)}) {bake.Describe()}";
        static string Reasons(SdfMeshPathBake bake) => ((bake.DescribeUnsettled() is { Length: > 0 } reasons) ? reasons : "no part holds now");
    }
    /// <inheritdoc/>
    public bool IsResidentSince(long mark) => (IsSettledSince(mark: mark) && (PendingMeshResidency is null));
    /// <inheritdoc/>
    public string? PendingResidencyReasonSince(long mark) => (PendingReasonSince(mark: mark) ?? PendingMeshResidency);

    // Concise bake status for measurement stamping, checking the same conditions as IsSettledSince(0) less engine readiness.
    internal string? PendingBakeSummary() {
        if ((ViewHost is not { } world) || (Presenter is not { } presenter)) {
            return "no program";
        }
        if (presenter.Composed.Building) {
            return "program building";
        }
        if (presenter.Composed.Frames < SdfMeshTier.SettleFrames) {
            return "measuring demand";
        }
        if (!HostStandsAside) {
            if (!ReferenceEquals(objA: world.MeshPathBake.Program, objB: presenter.Composed.Program)) {
                return "bake behind program";
            }
            if (world.MeshPathBake.StillPending) {
                return ((world.MeshPathBake.DescribeUnsettled() is { Length: > 0 } reasons) ? reasons : "baking");
            }
            if (!world.MeshPathBake.DetailSettled) {
                return ((world.MeshPathBake.DescribeUnsettled() is { Length: > 0 } reasons) ? reasons : "detail moving");
            }
        }
        foreach (var residency in m_routedResidencies.Values) {
            if (Bakes(bake: residency.MeshPathBake)) { return $"{residency.Name} baking"; }
        }
        foreach (var view in m_viewResidencies.Values) {
            if (Bakes(bake: view.Residency.MeshPathBake)) { return $"{view.Residency.Name} baking"; }
        }
        foreach (var entry in InfinityEntries()) {
            if ((entry.Residency is { } residency) && Bakes(bake: residency.MeshPathBake)) { return $"{residency.Name} baking"; }
        }
        if (m_stamps.Rigid.HasPendingScatterCells) {
            return "scatter cells pending";
        }
        return null;
    }

    internal string? PendingMeshResidencyReason => PendingMeshResidency;

    internal IEnumerable<SdfWorldResidency> AllResidencies() => Residencies();

    private string? PendingMeshResidency => ((ViewHost is not { } host)
        ? "the world has no residency"
        : ((!HostStandsAside && (host.MeshResidencyPending is { } pending))
        ? $"the world's residency {pending}"
        : ((m_renderProbe is { Root.Runtime: { } runtime, Views: { } views })
            ? views.PendingMeshesIn(runtime: runtime)
            : "the render graph is not ready")));

    // Whether a residency besides the world's own still owes its bake; allocates nothing, so a hold polls it every drain.
    private bool ViewsBake() {
        foreach (var residency in m_routedResidencies.Values) {
            if (Bakes(bake: residency.MeshPathBake)) { return true; }
        }
        foreach (var view in m_viewResidencies.Values) {
            if (Bakes(bake: view.Residency.MeshPathBake)) { return true; }
        }
        foreach (var root in m_infinityRoots.Values) {
            foreach (var entry in root.Entries.Values) {
                if ((entry.Residency is { } residency) && Bakes(bake: residency.MeshPathBake)) { return true; }
            }
        }

        return false;
    }
    // Whether a residency besides the world's own holds a wait on the bakes: its bake owes a group, or is between the
    // rungs of a ladder it is filling (SdfMeshPathBake.Filling), while a view draws it (SdfMeshPathBake.Driven). One no
    // view draws lands nothing, so a product of its left waiting when its last view turned away holds no wait.
    private static bool Bakes(SdfMeshPathBake bake) => ((bake.StillPending || bake.Filling) && bake.Driven);
}
