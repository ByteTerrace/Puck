using System.Numerics;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The draw floor failed the lighting check. Ask once for a mesh at the scale of the finest probes whose rays
    // can reach this shape. It has a claim of its own and never takes a display row. Only the gate's holder can
    // offer it to the scene, after the same bidirectional check as the floor. The scene uses the drawn surface
    // until all pieces stand in the region and whenever the selector reclaims their optional placement.
    private sealed record ProbeProduct(SdfMesh Mesh, SdfMeshNumbering Numbering, SdfMeshGeometry Geometry,
        int Tier, TraceVerdict Verdict);

    private readonly Queue<Group> m_traceRequests = new();
    private long m_traceAdmitted;
    private long m_traceDeclined;
    private long m_traceUnavailable;

    private sealed partial class Group {
        public bool FillingTrace { get; set; }
        public bool TraceQueued { get; set; }
        public bool TraceTried { get; set; }
        public ProbeProduct? ProbeCandidate { get; private set; }
        public ProbeProduct? ProbeTrace => ProbeCandidate is { Verdict.Accepted: true, Mesh.Lost: false } product &&
            product.Numbering.ShiftTo(MaterialOrder) is { } offset && offset == ShownNumbering.ShiftTo(MaterialOrder)
            ? product : null;

        public void TakeTrace(Group source, SdfMesh mesh, SdfMeshNumbering numbering) {
            if (Retired || Shape != source.Shape || numbering.ShiftTo(MaterialOrder) is null) { return; }
            ReleaseTrace();
            ProbeCandidate = new(mesh.Acquire(), numbering, source.Sealed, source.Tier, new TraceVerdict {
                TraceOnly = true, TestsLighting = true, DisplayReach = SdfMeshTraceJudge.Tolerance,
            });
            Owner?.Judgeable(this);
        }

        // A tier swap may replace the group while its judge runs. The verdict follows the geometry and every
        // holder keeps its own claim. A different shape or an incompatible palette cannot inherit the product.
        private void KeepTraceOf(Group old) {
            if (Shape != old.Shape || Live || Dynamic || Glass || ProbeCandidate is not null) { return; }
            TraceTried = old.TraceTried;
            if (old.ProbeCandidate is not { Mesh.Lost: false } product ||
                product.Numbering.ShiftTo(MaterialOrder) is null) { return; }
            _ = product.Mesh.Acquire();
            ProbeCandidate = product;
            Owner?.Keep(this);
        }

        public void ReleaseTrace() {
            ProbeCandidate?.Mesh.Release();
            ProbeCandidate = null;
        }
    }

    private bool MayTrace(Group group) => LandsAhead && Selection is null && !group.Retired && group.Done &&
        !group.Live && !group.Dynamic && !group.Glass && !group.Fill && !group.TraceTried &&
        group.CurrentFloor is not null && group.FloorVerdict is { TestsLighting: true, Declined: true } &&
        group.JudgedAgainst is not null && !Emits(group);

    private void QueueTrace(Group group) {
        if (group.TraceQueued || !MayTrace(group)) { return; }
        group.TraceQueued = true;
        m_traceRequests.Enqueue(group);
    }

    // Called only when a result changed a floor. Its original group may already have given the verdict to a
    // successor. A quiet frame walks no groups here.
    private void ReviewTraceTiers() {
        for (var index = 0; index < m_keepers.Count; index++) {
            var group = m_keepers[index];
            if (group.Retired) { continue; }
            if (group.ProbeCandidate is { Verdict.Declined: true }) { group.ReleaseTrace(); }
            QueueTrace(group);
        }
    }

    // The installed window includes its actual look-ahead and the spacing of a smaller or shared volume. Before
    // publication, budget for the finest configured level. Neither display pixels nor detail bias select this rung.
    private static int ProbeTier(SdfMeshIrradianceParameters windows, Vector3 center, Vector3 half, float reach,
        Vector3 initialSpacing, int finest, int floor) {
        var spacing = initialSpacing;
        for (var level = 0; level < SdfMeshIrradianceProbe.Levels; level++) {
            var window = windows.Window(level);
            if (!window.Present) { continue; }
            spacing = window.Spacing;
            var low = new Vector3(window.Low.X, window.Low.Y, window.Low.Z) * spacing;
            var high = low + new Vector3(window.Dims.X, window.Dims.Y, window.Dims.Z) * spacing;
            var gap = Vector3.Max(Vector3.Max(low - center, center - high) - half, Vector3.Zero);
            if (gap.LengthSquared() <= reach * reach) { break; }
        }
        var cell = MathF.Min(spacing.X, MathF.Min(spacing.Y, spacing.Z)) * 0.25f;
        // A declined floor itself can never be its own alternative. A large floor may skip several rungs.
        return Math.Max(finest, Math.Min(floor - 1, SdfMeshTier.Finest(cell)));
    }

    private void FillTraceTiers(SdfFrame frame, int active) {
        var grant = m_detail;
        var windows = grant?.Selector.TraceWindows(grant) ?? default;
        var level = SdfMeshIrradiance.FinestOf(frame.IndirectLevels);
        var initial = level == 1 ? frame.IndirectWindow.Middle : SdfMeshIrradiance.LevelsOf(frame.IndirectTier)[level].Spacing;
        var left = Math.Min(m_traceRequests.Count, SdfMeshTier.EvictionPieces);
        while (left-- > 0 && active < SdfMeshTier.FirstsPerFrame) {
            var drawing = m_traceRequests.Dequeue();
            drawing.TraceQueued = false;
            if (!MayTrace(drawing) || !GroupList.Holds(drawing)) { continue; }
            if (drawing.Ahead || drawing.Replaces is not null) { QueueTrace(drawing); continue; }
            var (center, half) = WorldBox(drawing);
            var tier = ProbeTier(windows, center, half, frame.FarDistance, initial, drawing.FinestTier, drawing.KeptFloorTier);
            drawing.TraceTried = true;
            active++;
            if (tier == drawing.Tier) {
                drawing.TakeTrace(drawing, drawing.JudgedAgainst!, drawing.ProductNumbering);
                continue;
            }
            if (RungOf(drawing, tier) is not { } candidate) { m_traceUnavailable++; continue; }
            candidate.FillingTrace = true;
            candidate.InView = false;
            _ = StartReplacement(candidate, drawing, drawing.Index);
        }
    }

    private void JudgeTrace(Group group) {
        if (group.ProbeCandidate is not { Verdict.State: TraceVerdict.Unjudged } candidate ||
            group.JudgedAgainst is not { } finer || group.Fill) { return; }
        candidate.Verdict.State = TraceVerdict.Judging;
        QueueJudgement(candidate.Mesh.Acquire(), finer.Acquire(), candidate.Verdict,
            (group.Identity, candidate.Geometry, group.Sealed));
    }
}
