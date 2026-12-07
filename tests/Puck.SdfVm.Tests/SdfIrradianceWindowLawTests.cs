using System.Numerics;
using System.Reflection;
using Puck.Abstractions.Cameras;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfIrradianceWindowLawTests : SdfMeshIrradianceTestBase {
    [Fact]
    public void AResizedOrMovedWindowPublishesOnlyAfterItsCellsHaveMeasurements() {
        var frame = Frame() with { IndirectBounces = 0 };
        var volume = Volume();

        _ = Trace(frame: frame, volume: volume);
        var (resized, _) = Trace(frame: frame, tier: SdfIndirectTier.Medium, volume: volume);

        Assert.Equal(expected: new Vector3(value: 2f), actual: resized.Finest.Spacing);
        var view = frame.Views[0];

        SdfFrame At(float x) => frame with {
            Views = [view with {
            Camera = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: x, y: 2f, z: 0f),
                target: new Vector3(x: (x + 1f), y: 2f, z: 0f), viewportHeight: 4u, viewportWidth: 4u),
        }],
        };
        // A camera still in the window's middle keeps it; one past it recentres the window on its cell.
        var kept = volume.Stage(bakePending: false, frame: At(x: 6f), tier: SdfIndirectTier.Medium, write: static _ => { });

        var (moved, _) = Trace(frame: At(x: 30f), tier: SdfIndirectTier.Medium, volume: volume);

        Assert.Equal(expected: resized.Finest.Low, actual: kept.Finest.Low);
        Assert.Equal(expected: (resized.Finest.Low.X + 15), actual: moved.Finest.Low.X);
    }
    /// <summary>The finest window holds its first camera in its middle, an eighth of the window short of each face, though
    /// it centres a quarter of its extent ahead of the camera: a camera walking backward, straight or sideways, moves the
    /// window before it nears the back face, and a camera turning in place moves it only as its anchor leaves the middle,
    /// about every third of a turn.</summary>
    [Theory]
    [InlineData(SdfIndirectTier.Medium)]
    [InlineData(SdfIndirectTier.High)]
    public void TheFinestWindowKeepsItsCameraInItsMiddle(SdfIndirectTier tier) {
        const BindingFlags Private = (BindingFlags.Instance | BindingFlags.NonPublic);
        var finest = SdfMeshIrradiance.LevelsOf(tier: tier)[0];
        var volume = Volume();
        var layout = typeof(SdfMeshIrradiance).GetNestedType(name: "Layout", bindingAttr: BindingFlags.NonPublic)!.GetMethod(name: "Of", bindingAttr: (BindingFlags.Static | BindingFlags.Public))!.Invoke(obj: null, parameters: [tier, 0, 60f, Frame().IndirectLevels, Frame().IndirectWindow]);
        var windowLow = typeof(SdfMeshIrradiance).GetMethod(name: "WindowLow", bindingAttr: Private)!;
        var camera = typeof(SdfMeshIrradiance).GetField(name: "m_camera", bindingAttr: Private)!;
        var cameras = typeof(SdfMeshIrradiance).GetField(name: "m_viewCameras", bindingAttr: Private)!;
        var low = default((int X, int Y, int Z));
        var moves = 0;

        // The look-ahead a staged frame hands the volume (Stage), as the standard authors it.
        typeof(SdfMeshIrradiance).GetField(name: "m_lookAhead", bindingAttr: Private)!.SetValue(obj: volume, value: Frame().IndirectWindow.LookAhead);

        void Step(Vector3 position, Vector3 forward, bool resizing) {
            camera.SetValue(obj: volume, value: position);
            cameras.SetValue(obj: volume, value: new[] { CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: position, target: (position + forward), viewportHeight: 4u, viewportWidth: 4u) });

            var next = ((int X, int Y, int Z))windowLow.Invoke(obj: volume, parameters: [0, layout, low, resizing])!;

            moves += ((next != low) ? 1 : 0);
            low = next;

            int[] cell = [(int)MathF.Floor(x: (position.X / finest.Spacing.X)), (int)MathF.Floor(x: (position.Y / finest.Spacing.Y)), (int)MathF.Floor(x: (position.Z / finest.Spacing.Z))];
            int[] first = [low.X, low.Y, low.Z];
            int[] dims = [finest.Dims.X, finest.Dims.Y, finest.Dims.Z];

            for (var axis = 0; (axis < 3); axis++) {
                var margin = Math.Max(val1: 1, val2: (dims[axis] / 8));

                Assert.InRange(actual: cell[axis], low: (first[axis] + margin), high: ((first[axis] + dims[axis]) - margin - 1));
            }
        }

        Step(position: new Vector3(x: 0f, y: 2f, z: 0f), forward: Vector3.UnitX, resizing: true);
        for (var step = 1; (step <= 400); step++) {
            Step(position: new Vector3(x: (-0.25f * step), y: 2f, z: (-0.1f * step)), forward: Vector3.UnitX, resizing: false);
        }
        moves = 0;
        for (var step = 0; (step <= 72); step++) {
            var angle = (step * (MathF.PI / 36f));

            Step(position: new Vector3(x: -100f, y: 2f, z: -40f), forward: new Vector3(x: MathF.Cos(x: angle), y: 0f, z: MathF.Sin(x: angle)), resizing: false);
        }
        Assert.InRange(actual: moves, low: 1, high: 4);
    }
    // A first view another residency renders (a seat crossed into another world, its camera in that world's coordinates)
    // holds the window where it stood and meters no exposure; the window follows the view again once this residency
    // renders it.
    [Fact]
    public void AWindowHoldsWhileItsFirstViewRendersElsewhereAndFollowsItBack() {
        var frame = Frame() with { IndirectBounces = 0 };
        var volume = Volume();

        var (here, _) = Trace(frame: frame, tier: SdfIndirectTier.Medium, volume: volume);
        var camera = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: 40f, y: 2f, z: 0f),
            target: new Vector3(x: 41f, y: 2f, z: 0f), viewportHeight: 4u, viewportWidth: 4u);
        var elsewhere = frame with { Views = [frame.Views[0] with { Camera = camera, Elsewhere = true }] };
        var held = volume.Stage(bakePending: false, frame: elsewhere, tier: SdfIndirectTier.Medium, write: static _ => { });
        var exposures = new SdfViewExposures();

        exposures.Stage(frame: elsewhere, irradiance: volume, seconds: 0.1d);
        // A view meters on its first read in the frame.
        _ = exposures.MultiplierOf(view: 0);

        Assert.Equal(expected: here.Finest.Low, actual: held.Finest.Low);
        Assert.Contains(expectedSubstring: "source=elsewhere", actualString: exposures.Describe()[0]);

        var (back, _) = Trace(frame: (elsewhere with { Views = [elsewhere.Views[0] with { Elsewhere = false }] }), tier: SdfIndirectTier.Medium, volume: volume);

        Assert.Equal(expected: (here.Finest.Low.X + 20), actual: back.Finest.Low.X);
    }

    /// <summary>THE LAW: a surface past the finest window reads a coarser level's measured light, never the absence of a
    /// measurement. On a sunlit floor whose camera stands 60 m away, the floor's top reads the second level's probes as
    /// measured, with weight; one past every window still reads its nearest probes' light, unmeasured, and a traced
    /// light's visibility there is zero.</summary>
    [Fact]
    public void ASurfacePastTheFinestWindowReadsACoarserLevelsMeasuredLight() {
        var volume = Volume();
        var (parameters, words) = Trace(frame: OpenFloor() with { ConvergesLighting = true }, tier: SdfIndirectTier.Medium, volume: volume);

        Assert.True(condition: parameters.Middle.Present && parameters.Far.Present);
        Assert.Equal(expected: new Vector3(x: 4f, y: 2f, z: 4f), actual: parameters.Middle.Spacing);

        var far = volume.DescribeProbes(point: new Vector3(x: 60f, y: 0f, z: 0f), normal: Vector3.UnitY)[0];

        Assert.Contains(expectedSubstring: "level=1 measured=1", actualString: far);
        Assert.DoesNotContain(expectedSubstring: "weight=0]", actualString: far);

        var beyond = volume.DescribeProbes(point: new Vector3(x: 2000f, y: 0f, z: 0f), normal: Vector3.UnitY)[0];

        Assert.Contains(expectedSubstring: "level=2 measured=0", actualString: beyond);
        Assert.DoesNotContain(expectedSubstring: "weight=0]", actualString: beyond);
        Assert.Equal(expected: 0f, actual: volume.LightVisibility(lightIndex: 0, normal: Vector3.UnitY, point: new Vector3(x: 2000f, y: 0f, z: 0f)));
        Assert.True(condition: (words.Length == ((parameters.Window(level: 0).Count + parameters.Middle.Count + parameters.Far.Count) * SdfMeshIrradianceProbe.ProbeWords)));
    }
    /// <summary>THE LAW: a finer level's probes answer a receiver past their window as far as their surface maps reach,
    /// before a coarser level does. At the High tier the finest window about a camera looking at the origin from a quarter
    /// of the window behind it ends half a metre short of a room's end wall, whose metres-wide coarse taps cannot resolve
    /// it. The wall reads the finest level's
    /// boundary probes, measured, with weight; a floor far past the finest probes' reach still reads the coarser level.
    /// The inner wall of a sealed room past that reach reads light rather than black.</summary>
    [Fact]
    public void AReceiverJustPastTheFinestWindowReadsTheFinestProbesThatMeasuredIt() {
        const float EndWall = 24.3f;
        var volume = Volume();
        var room = Frame() with {
            ConvergesLighting = true,
            Views = [Frame().Views[0] with { Camera = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: -12f, y: 2f, z: 0f), target: new Vector3(x: -11f, y: 2f, z: 0f), viewportHeight: 4u, viewportWidth: 4u) }],
            MeshDraws = [
                Draw(mesh: Box(low: new Vector3(x: -10f, y: -0.3f, z: -10f), high: new Vector3(x: (EndWall + 0.3f), y: 0f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: -10f, y: 4f, z: -10f), high: new Vector3(x: (EndWall + 0.3f), y: 4.3f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: EndWall, y: 0f, z: -10f), high: new Vector3(x: (EndWall + 0.3f), y: 4f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: -300f, y: -0.6f, z: -300f), high: new Vector3(x: 300f, y: -0.3f, z: 300f))),
                // A sealed room 3 m on a side, 60 m out: a floor, a roof and four walls.
                Draw(mesh: Box(low: new Vector3(x: 60f, y: -0.3f, z: 0f), high: new Vector3(x: 63.3f, y: 0f, z: 3.3f))),
                Draw(mesh: Box(low: new Vector3(x: 60f, y: 3f, z: 0f), high: new Vector3(x: 63.3f, y: 3.3f, z: 3.3f))),
                Draw(mesh: Box(low: new Vector3(x: 60f, y: 0f, z: 0f), high: new Vector3(x: 60.3f, y: 3f, z: 3.3f))),
                Draw(mesh: Box(low: new Vector3(x: 63f, y: 0f, z: 0f), high: new Vector3(x: 63.3f, y: 3f, z: 3.3f))),
                Draw(mesh: Box(low: new Vector3(x: 60.3f, y: 0f, z: 0f), high: new Vector3(x: 63f, y: 3f, z: 0.3f))),
                Draw(mesh: Box(low: new Vector3(x: 60.3f, y: 0f, z: 3f), high: new Vector3(x: 63f, y: 3f, z: 3.3f))),
            ],
        };
        var (parameters, _) = Trace(frame: room, tier: SdfIndirectTier.High, volume: volume);
        var finest = parameters.Window(level: 0);
        var point = new Vector3(x: EndWall, y: 2f, z: 0.5f);
        var beyond = ((point.X - SdfMeshIrradianceProbe.NormalBias) - ((finest.Low.X + finest.Dims.X - 0.5f) * finest.Spacing.X));

        Assert.InRange(actual: beyond, low: 0.01f, high: SdfMeshIrradiance.SurfaceReachOf(spacing: finest.Spacing));

        var wall = volume.DescribeProbes(point: point, normal: -Vector3.UnitX)[0];

        Assert.Contains(expectedSubstring: "level=0 measured=1", actualString: wall);
        Assert.DoesNotContain(expectedSubstring: "weight=0]", actualString: wall);
        Assert.Contains(expectedSubstring: "level=1 measured=1", actualString: volume.DescribeProbes(point: new Vector3(x: 50f, y: -0.3f, z: 0f), normal: Vector3.UnitY)[0]);

        var sealedWall = volume.DescribeProbes(point: new Vector3(x: 63f, y: 1.5f, z: 1.65f), normal: -Vector3.UnitX)[0];

        Assert.DoesNotContain(expectedSubstring: "weight=0]", actualString: sealedWall);
    }
    /// <summary>THE LAW: the finest level hands a receiver past its window to the next stage across the outer half of its
    /// reach, not at one line. Along a sunlit floor at the High tier, from the finest window's boundary probes out past
    /// their reach every 5 cm, the finest level's share of the answer falls from whole to none and never steps by more than
    /// a fifth between neighbours, and the receivers past the reach read the storey level.</summary>
    [Fact]
    public void TheFinestLevelHandsAReceiverPastItsWindowOverAcrossItsReach() {
        var volume = Volume();
        var (parameters, _) = Trace(frame: OpenFloor() with { ConvergesLighting = true }, tier: SdfIndirectTier.High, volume: volume);
        var finest = parameters.Window(level: 0);
        var boundary = ((finest.Low.X + finest.Dims.X - 0.5f) * finest.Spacing.X);
        var reach = SdfMeshIrradiance.SurfaceReachOf(spacing: finest.Spacing);
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];
        var previous = 1f;
        var steepest = 0f;

        for (var x = boundary; (x < (boundary + reach + 0.5f)); x += 0.05f) {
            Assert.True(condition: volume.TryGather(cells: cells, normal: Vector3.UnitY, point: new Vector3(x: x, y: 0f, z: 0.3f), reports: default, selection: out var selection, weights: weights));

            var share = ((selection.Level == 0) ? selection.Share : 0f);

            steepest = MathF.Max(x: steepest, y: MathF.Abs(x: (share - previous)));
            previous = share;
            if (x > (boundary + reach + 0.1f)) { Assert.Equal(expected: 1, actual: selection.Level); }
        }
        Assert.Equal(expected: 0f, actual: previous);
        Assert.True(condition: (steepest <= 0.2f), userMessage: $"the finest level's share steps by {steepest} between receivers 5 cm apart");
    }
}
