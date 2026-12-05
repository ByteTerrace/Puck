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

    // Whether the world's own residency owes a reading nothing: it stands parked (SdfWorldResidency.StandsParked: no render
    // or sight has wanted it since it gave its tables back). Every frame that displays the world, or sees or nears a window
    // onto it, wants it in the host's capture (WorldViewGraphHost.WantSightedWorlds), which claims the wake before the
    // pump reads this, so a world anything shows never stands aside.
    internal bool HostStandsAside => (ViewHost is { StandsParked: true });

    /// <inheritdoc/>
    public bool IsSettledSince(long mark) => (FirstPending(mark: mark, requireReady: true).Kind == PendingBakeKind.Settled);
    /// <inheritdoc/>
    public string? PendingReasonSince(long mark) {
        var pending = FirstPending(mark: mark, requireReady: true);

        return pending.Kind switch {
            PendingBakeKind.Settled => null,
            PendingBakeKind.NoProgram => "the engine is not ready, so the world has drawn no program to bake",
            PendingBakeKind.EngineNotReady => EngineNotReadyReason(world: pending.Residency!),
            PendingBakeKind.ProgramBuilding or PendingBakeKind.AwaitingFrame => "the world's program is still being built from the content the wait armed on",
            PendingBakeKind.MeasuringDemand => "the world's bake is still measuring its groups against the demand the wait armed on",
            PendingBakeKind.HostBehindProgram => $"still baking: the world's bake holds another program than the presenter's ({Reasons(bake: pending.Residency!.MeshPathBake)}) {pending.Residency.MeshPathBake.Describe()}",
            // What holds a bake, then its report, which opens with its own tag ([sdf.mesh-bake]) that `puck world player` cuts at.
            PendingBakeKind.HostBaking or PendingBakeKind.ViewBaking => $"still baking: ({Reasons(bake: pending.Residency!.MeshPathBake)}) {pending.Residency.MeshPathBake.Describe()}",
            PendingBakeKind.HostDetailMoving => $"the world's meshes are still moving to the detail their demand asks ({Reasons(bake: pending.Residency!.MeshPathBake)}): {pending.Residency.MeshPathBake.Describe()}",
            PendingBakeKind.ScatterPending => "scatter cells pending",
            _ => throw new InvalidOperationException(message: $"Unknown pending bake kind {pending.Kind}."),
        };

        // The bake starts on its own kernels while the frame's pipelines still build (SdfWorldPipelines.PollRequired).
        string EngineNotReadyReason(SdfWorldResidency world) {
            var notReady = (m_renderProbe?.NotReadyReason ?? "the renderer has not been composed");

            return ((world.MeshPathBake.Program is null)
                ? $"the engine is not ready ({notReady}), so the world has drawn no program to bake"
                : $"the engine is not ready ({notReady}), while the world's bake runs: {world.MeshPathBake.Describe()}");
        }
        static string Reasons(SdfMeshPathBake bake) => ((bake.DescribeUnsettled() is { Length: > 0 } reasons) ? reasons : "no part holds now");
    }
    /// <inheritdoc/>
    public bool IsResidentSince(long mark) => (IsSettledSince(mark: mark) && (PendingMeshResidency is null));
    /// <inheritdoc/>
    public string? PendingResidencyReasonSince(long mark) => (PendingReasonSince(mark: mark) ?? PendingMeshResidency);

    // Concise bake status for measurement stamping, checking the same conditions as IsSettledSince(0) less engine readiness.
    internal string? PendingBakeSummary() {
        var pending = FirstPending(mark: 0L, requireReady: false);

        return pending.Kind switch {
            PendingBakeKind.Settled => null,
            PendingBakeKind.NoProgram => "no program",
            PendingBakeKind.ProgramBuilding => "program building",
            PendingBakeKind.AwaitingFrame or PendingBakeKind.MeasuringDemand => "measuring demand",
            PendingBakeKind.HostBehindProgram => "bake behind program",
            PendingBakeKind.HostBaking => ((pending.Residency!.MeshPathBake.DescribeUnsettled() is { Length: > 0 } reasons) ? reasons : "baking"),
            PendingBakeKind.HostDetailMoving => ((pending.Residency!.MeshPathBake.DescribeUnsettled() is { Length: > 0 } reasons) ? reasons : "detail moving"),
            PendingBakeKind.ViewBaking => $"{pending.Residency!.Name} baking",
            PendingBakeKind.ScatterPending => "scatter cells pending",
            _ => throw new InvalidOperationException(message: $"Unknown pending bake kind {pending.Kind}."),
        };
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

    // One zero-allocating walk over every bake-readiness condition, returning the first that holds. IsSettledSince,
    // PendingReasonSince and PendingBakeSummary are its three spellings, so the test and both reasons can never disagree
    // while a bake moves.
    private PendingBake FirstPending(long mark, bool requireReady) {
        if ((ViewHost is not { } world) || (Presenter is not { } presenter)) {
            return new(Kind: PendingBakeKind.NoProgram);
        }
        if (requireReady && !(m_renderProbe?.IsReady ?? false)) {
            return new(Kind: PendingBakeKind.EngineNotReady, Residency: world);
        }
        if (presenter.Composed.Building) {
            return new(Kind: PendingBakeKind.ProgramBuilding);
        }

        var frames = presenter.Composed.Frames;

        if (frames <= mark) {
            return new(Kind: PendingBakeKind.AwaitingFrame);
        }
        if ((frames - mark) < SdfMeshTier.SettleFrames) {
            return new(Kind: PendingBakeKind.MeasuringDemand);
        }

        var parked = HostStandsAside;

        if (!parked) {
            if (!ReferenceEquals(objA: world.MeshPathBake.Program, objB: presenter.Composed.Program)) {
                return new(Kind: PendingBakeKind.HostBehindProgram, Residency: world);
            }
            if (world.MeshPathBake.StillPending) {
                return new(Kind: PendingBakeKind.HostBaking, Residency: world);
            }
        }
        foreach (var residency in m_routedResidencies.Values) {
            if (Bakes(bake: residency.MeshPathBake)) { return new(Kind: PendingBakeKind.ViewBaking, Residency: residency); }
        }
        foreach (var view in m_viewResidencies.Values) {
            if (Bakes(bake: view.Residency.MeshPathBake)) { return new(Kind: PendingBakeKind.ViewBaking, Residency: view.Residency); }
        }
        foreach (var root in m_infinityRoots.Values) {
            foreach (var entry in root.Entries.Values) {
                if ((entry.Residency is { } residency) && Bakes(bake: residency.MeshPathBake)) { return new(Kind: PendingBakeKind.ViewBaking, Residency: residency); }
            }
        }
        if (!parked && !world.MeshPathBake.DetailSettled) {
            return new(Kind: PendingBakeKind.HostDetailMoving, Residency: world);
        }
        if (m_stamps.Rigid.HasPendingScatterCells) {
            return new(Kind: PendingBakeKind.ScatterPending);
        }

        return new(Kind: PendingBakeKind.Settled);
    }

    private enum PendingBakeKind : byte {
        Settled,
        NoProgram,
        EngineNotReady,
        ProgramBuilding,
        AwaitingFrame,
        MeasuringDemand,
        HostBehindProgram,
        HostBaking,
        HostDetailMoving,
        ViewBaking,
        ScatterPending,
    }
    private readonly record struct PendingBake(PendingBakeKind Kind, SdfWorldResidency? Residency = null);
    // Whether a residency besides the world's own holds a wait on the bakes: its bake owes a group, or is between the
    // rungs of a ladder it is filling (SdfMeshPathBake.Filling), while a view draws it (SdfMeshPathBake.Driven). One no
    // view draws lands nothing, so a product of its left waiting when its last view turned away holds no wait.
    private static bool Bakes(SdfMeshPathBake bake) => ((bake.StillPending || bake.Filling) && bake.Driven);
}
