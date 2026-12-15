using System.Numerics;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// What moves a still view's render inputs is named: an edit to a light moves the tables' lights and nothing else moves the
// frames after it, so a still scene that keeps rendering names its cause in world.cadence's status.
public sealed partial class SdfPassCadenceLawTests : SdfWorldPassesTestBase {
    // The history fill's publications leave the views' signature alone while every probe stays within the convergence
    // bound, and the publication after the fill ends moves it once, so a still view takes one settle with the final
    // corrected probes and then stands (SdfMeshIrradiance.Publish).
    //
    // The law owes the fill itself: a slab entering a settled scene traces the probes about it, a traced probe holds no
    // correction history (SdfMeshIrradiance.Young), and so the volume owes a fill that no frame count or pool timing
    // decides the start of. Every frame is observed with the volume's host work waited out, so the fill, which one
    // worker run may finish inside a frame, is read by what it leaves: the revision stands until the fill is owed
    // nothing, and moves once.
    [Fact]
    public void AHistoryFillMovesTheIrradianceRevisionOnceWhenItEnds() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, temporal: true);

        var volume = rig.Selected.MeshIrradiance;
        var tables = rig.Selected.Tables!;

        // Land the slab as a moving draw, outside the static scene. Adding a static draw before its mesh stands
        // can build two scenes, first one omitting the slab, then one including it. The law measures one edit.
        var slab = Slab();

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [slab with { IsDynamic = true }] };
        TestLiveness.Within(frames: SdfTestSettling.SettleFrames, step: () => {
            Frame();
            return (tables.MeshStands(mesh: slab.Mesh) && !Filling() && !volume.Settling);
        }, building: () => (volume.HostWorking || tables.MeshesPacking),
            reason: () => $"the slab or the initial fill never settled: {tables.MeshResidencyPending()} {volume.Describe()}");
        rig.StandConverged();

        var before = tables.MeshIrradianceRevision;
        var traced = volume.Counters.Read(kind: SdfMeshIrradiance.Traced);

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [slab] };

        TestLiveness.Within(frames: SdfTestSettling.SettleFrames, step: () => {
            Frame();

            var revision = tables.MeshIrradianceRevision;

            // A fill that is owed or running publishes nothing a still view renders again for.
            if (Filling()) { Assert.Equal(expected: before, actual: revision); }
            // The revision moves once, and only after the fill is owed nothing: a move while one is owed or running would
            // render the still view again for each of a fill's publications.
            Assert.InRange(actual: revision, low: before, high: (before + 1));
            return ((revision == (before + 1)) && !Filling() && !volume.Settling);
        }, building: () => volume.HostWorking, reason: () => $"the fill never moved the revision once: revision {tables.MeshIrradianceRevision} from {before}, {volume.Describe()}");
        Assert.True(condition: (volume.Counters.Read(kind: SdfMeshIrradiance.Traced) > traced), userMessage: "the slab traced no probe, so no fill was owed");

        // The view settles with the final corrected probes, and then stands with the revision where it is.
        rig.StandConverged();
        for (var frame = 0; (frame < 30); frame++) { rig.Produce(); }
        Assert.True(condition: rig.Stood());
        Assert.Equal(expected: (before + 1), actual: tables.MeshIrradianceRevision);

        // Produces one frame and waits out the host work it started, so the frame's observation never reads a worker
        // mid-run.
        void Frame() {
            rig.Produce();
            TestLiveness.Until(step: () => !volume.HostWorking, reason: volume.Describe);
        }
        // Whether the volume still owes a history fill, or runs one (SdfMeshIrradiance.Describe's history-fill).
        bool Filling() => !volume.Describe().Contains(value: "history-fill=none", comparisonType: StringComparison.Ordinal);
        // A quad four metres square standing at the origin, inside the rig's probe windows.
        static SdfMeshDraw Slab() => new(identity: "slab", material: 0, objectToWorld: Matrix4x4.CreateScale(scale: 4f),
            mesh: new SdfMesh(indices: new uint[] { 0, 1, 2, 0, 2, 3 }, positions: new Vector3[] { Vector3.Zero, Vector3.UnitY, (Vector3.UnitY + Vector3.UnitZ), Vector3.UnitZ }));
    }
    // A bounded medium that advects with the presented clock (a body's exhaust, a cloud) packs new words every frame, and a
    // view that only reads them composites again and nothing more: its converged history and ring stand.
    [Fact]
    public void AnAdvectingMediumCostsTheVisualPassesAndLeavesTheViewsHistoryStanding() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, temporal: true);
        var medium = new SdfVolume(Kind: SdfVolumeKind.Cloud, Position: Vector3.Zero,
            Rotation: Quaternion.Identity, HalfExtent: Vector3.One, DynamicSlot: SdfProgram.NoDynamicTransformSlot,
            Axis: 1f, Width: 1f, Speed: 0.5f, Seed: 123u, Steps: 8,
            Ramp: [new SdfDensityStop(Density: 0f, Color: Vector3.Zero), new SdfDensityStop(Density: 1f, Color: Vector3.One)],
            Intensity: 1f, Extinction: 0.5f);

        rig.SourceFrame = rig.SourceFrame with { Volumes = [medium] };
        rig.StandConverged();

        // The history count is read from the composite's block, which only a frame that runs the composite writes: a
        // standing frame leaves the block of the last composite, recorded before the render it followed was counted. So
        // the count is taken from the loop's first frame, which composites; only a render of the views or the resolve
        // advances it, and every frame of the loop is checked to run neither.
        uint? completed = null;
        var tables = rig.Selected.Tables!;
        var packed = 0;
        var counts = new List<uint>();

        for (var frame = 1; (frame <= 12); frame++) {
            var words = tables.VolumeContentRevision;

            rig.SourceFrame = rig.SourceFrame with { Clock = new Puck.Hosting.PresentedTick(Whole: ((ulong)(frame * 30)), Fraction: 0d) };
            rig.Produce();
            packed += ((tables.VolumeContentRevision != words) ? 1 : 0);
            Assert.Equal(expected: SkyToDisplay, actual: Executed(work: CadenceWork(rig: rig)));
            counts.Add(item: rig.HistoryFrames());
            completed ??= counts[0];
            Assert.True(condition: (counts[^1] == completed), userMessage: $"the history advanced while the medium advected: counts by frame [{string.Join(separator: ", ", values: counts)}]");
        }
        Assert.True(condition: (packed >= 10), userMessage: $"the medium's words moved on {packed} of 12 frames");
    }
    // A lane gain of zero is a medium that is not there: its entry stands while the clock runs, and moves once the lane
    // lifts it.
    [Fact]
    public void AnIdleMediumPacksNoMotionUntilItsLaneLiftsIt() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, temporal: true);
        var medium = new SdfVolume(Kind: SdfVolumeKind.Cloud, Position: Vector3.Zero,
            Rotation: Quaternion.Identity, HalfExtent: Vector3.One, DynamicSlot: SdfProgram.NoDynamicTransformSlot,
            Axis: 1f, Width: 1f, Speed: 0.5f, Seed: 123u, Steps: 8,
            Ramp: [new SdfDensityStop(Density: 0f, Color: Vector3.Zero), new SdfDensityStop(Density: 1f, Color: Vector3.One)],
            Intensity: 1f, Extinction: 0.5f, PulseAmplitude: 0.1f, PulseFrequency: 3f, IntensityLane: SdfLanes.FirstWorld);

        rig.SourceFrame = rig.SourceFrame with { Volumes = [medium], WorldLanes = Vector4.Zero };
        rig.StandConverged();

        var tables = rig.Selected.Tables!;
        var idle = tables.VolumeContentRevision;

        for (var frame = 1; (frame <= 12); frame++) {
            rig.SourceFrame = rig.SourceFrame with { Clock = new Puck.Hosting.PresentedTick(Whole: ((ulong)(frame * 30)), Fraction: 0d) };
            rig.Produce();
        }
        Assert.Equal(expected: idle, actual: tables.VolumeContentRevision);
        rig.SourceFrame = rig.SourceFrame with { WorldLanes = new Vector4(x: 1f, y: 0f, z: 0f, w: 0f), Clock = new Puck.Hosting.PresentedTick(Whole: 600UL, Fraction: 0d) };
        rig.Produce();
        Assert.NotEqual(expected: idle, actual: tables.VolumeContentRevision);
    }
    [Fact]
    public void ALightEditIsNamedAsTheInputThatMovedTheFrame() {
        using var rig = new TemporalRig(views: 1, cadence: true);

        rig.StandConverged();
        rig.Lights.Set(index: 0, light: rig.Lights[0] with { Color = new Vector3(x: 0.3f, y: 0.5f, z: 0.7f) });
        rig.SourceFrame = rig.SourceFrame with { };
        rig.Produce();
        Assert.False(condition: rig.Stood());

        var moved = rig.Selected.CadenceMoves.Describe();

        Assert.Contains(expectedSubstring: "tables.lights=", actualString: moved);
        Assert.Contains(expectedSubstring: "tables.lights", actualString: moved[moved.IndexOf(value: "latest frames", comparisonType: StringComparison.Ordinal)..]);
    }
}
