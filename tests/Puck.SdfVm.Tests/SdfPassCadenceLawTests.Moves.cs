using System.Numerics;
using Puck.Shaders;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

// What moves a still view's render inputs is named: an edit to a light moves the tables' lights and nothing else moves the
// frames after it, so a still scene that keeps rendering names its cause in world.cadence's status.
public sealed partial class SdfPassCadenceLawTests : SdfWorldPassesTestBase {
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
            Assert.Equal(expected: new[] { SdfWorldPackage.Parts.Sky, SdfWorldPackage.Parts.Composite, SdfWorldPackage.Display }, actual: Executed(work: CadenceWork(rig: rig)));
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
