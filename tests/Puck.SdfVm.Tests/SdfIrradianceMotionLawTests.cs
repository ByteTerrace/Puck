using System.Numerics;
using Puck.Hosting;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>Laws for what motion owes the irradiance volume, a body's, the scene's and the lighting's: work in proportion
/// to what a change can reach, and a settle verdict that counts that work and nothing past it.</summary>
public sealed class SdfIrradianceMotionLawTests : SdfMeshIrradianceTestBase {
    // A dynamic block 1 m on a side standing 3 m in front of the camera on the lower floor, turned `degrees` about its
    // own vertical axis, as a turntable turns an exhibit: the same identity every frame, so it is one body that moves.
    private static SdfMeshDraw TurningBody(object identity, float degrees) {
        var turn = (Matrix4x4.CreateRotationY(radians: float.DegreesToRadians(degrees)) * Matrix4x4.CreateTranslation(position: new Vector3(x: 3f, y: 0.5f, z: 0f)));

        return new SdfMeshDraw(identity: identity, material: 0, mesh: Box(high: new Vector3(x: 0.5f, y: 0.5f, z: 0.5f), low: new Vector3(x: -0.5f, y: -0.5f, z: -0.5f)), objectToWorld: turn) { IsDynamic = true };
    }

    /// <summary>A body that turns every frame owes the volume nothing: a moving draw receives the volume's light and casts
    /// none into it (the static scene holds only opaque static rows), so its swept bound reaches no probe's hits or shadow
    /// rays, and the volume, settled before it turned, stays settled on every frame it turns and traces no probe.</summary>
    [Fact]
    public void ABodyTurningEveryFrameOwesTheVolumeNoWorkAndLeavesItSettled() {
        var identity = new object();
        var still = Frame();
        var frame = still with { MeshDraws = [.. still.MeshDraws, TurningBody(identity: identity, degrees: 0f)] };
        var volume = Volume();

        _ = Trace(frame: frame, volume: volume);

        var traced = volume.Counters.Read(kind: SdfMeshIrradiance.Traced);

        for (var turn = 1; (turn <= 90); turn++) {
            var turned = frame with { MeshDraws = [.. still.MeshDraws, TurningBody(identity: identity, degrees: (4f * turn))] };

            Step(volume: volume);
            _ = volume.Stage(bakePending: false, frame: turned, tier: SdfIndirectTier.High, write: _ => { });
            Assert.True(condition: (volume.MeasurementPending() is null), userMessage: $"turn {turn}: {volume.MeasurementPending()}; {volume.Describe()}");
        }
        Assert.Equal(expected: traced, actual: volume.Counters.Read(kind: SdfMeshIrradiance.Traced));
    }

    // A static block 2 m wide and 1 m high on the lower floor's plane, centred at `x` along the camera's axis.
    private static SdfMeshDraw Block(float x) => Draw(mesh: Box(high: new Vector3(x: (x + 1f), y: 1f, z: 1f), low: new Vector3(x: (x - 1f), y: 0f, z: -1f)));

    /// <summary>The settle verdict counts the work a change owes where the volume holds probes that can read it, and no
    /// more: each static block below changes the scene, and each time the volume settles again only once the probes its
    /// box reaches are traced. A block outside every level's window owes no probe; one 400 m behind the camera, inside
    /// only the coarsest window, owes the few coarse probes about it, a sliver of the window; one before the camera owes
    /// the probes the view reads about it.</summary>
    [Fact]
    public void TheSettleVerdictCountsOwedWorkWhereTheVolumeIsReadAndNoneOutsideIt() {
        var frame = Frame();
        var volume = Volume();

        _ = Trace(frame: frame, volume: volume);

        var settled = volume.Counters.Read(kind: SdfMeshIrradiance.Traced);
        var beyond = frame with { MeshDraws = [.. frame.MeshDraws, Block(x: -2000f)] };

        _ = Trace(frame: beyond, volume: volume);
        Assert.Equal(expected: settled, actual: volume.Counters.Read(kind: SdfMeshIrradiance.Traced));

        var far = beyond with { MeshDraws = [.. beyond.MeshDraws, Block(x: -400f)] };

        _ = Trace(frame: far, volume: volume);

        var farTraced = (volume.Counters.Read(kind: SdfMeshIrradiance.Traced) - settled);

        Assert.InRange(actual: farTraced, low: 1L, high: (settled / 100));

        var near = far with { MeshDraws = [.. far.MeshDraws, Block(x: 3f)] };

        // Trace stages until MeasurementPending is null, so the probes the block reaches had to be traced first.
        _ = Trace(frame: near, volume: volume);
        Assert.True(condition: (volume.Counters.Read(kind: SdfMeshIrradiance.Traced) > (settled + farTraced)), userMessage: volume.Describe());
    }

    // The engine ticks a 60 Hz frame spans, the unit of a presented clock's whole ticks.
    private const ulong FrameTicks = (FixedTickConversion.TicksPerSecond / 60UL);

    // The sunlit floor (OpenFloor) at a presented clock `ticks` engine ticks in, its sun turned `degrees` about the
    // vertical, on a half-degree capture grid under an eight-second age target and an unbounded relight.
    private static SdfFrame Sunlit(SdfFrame floor, float degrees, ulong ticks) {
        var lights = new SdfLights();
        var sun = Vector3.Transform(value: Vector3.Normalize(value: new Vector3(x: 0.3f, y: 1f, z: 0.2f)), rotation: Quaternion.CreateFromAxisAngle(angle: float.DegreesToRadians(degrees: degrees), axis: Vector3.UnitY));

        lights.Set(index: 0, light: new SdfLight(Color: Vector3.One, Direction: sun, Kind: SdfLightKind.Directional, Param: 0f, Shadows: true, Weight: 1000f));
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        return floor with {
            Clock = new PresentedTick(Fraction: 0d, Whole: ticks),
            IndirectBudget = new SdfIndirectBudget(Age: 8f, RelightPerFrame: 0, TracePerFrame: 0),
            IndirectLightingGrid = new SdfIndirectLightingGrid(DirectionDegrees: 0.5f, Openings: 0f, Radiance: 0f),
            Lights = lights,
        };
    }
    // Stages one frame of the volume's clock and answers what keeps it from rest then, before the work the frame started
    // runs; then waits that work out.
    private static string? StageFrame(SdfMeshIrradiance volume, SdfFrame frame) {
        Step(volume: volume);
        _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.Medium, write: _ => { });

        var pending = volume.MeasurementPending();

        TestLiveness.Until(reason: volume.Describe, step: () => !volume.HostWorking);
        return pending;
    }

    /// <summary>The settle verdict of a lighting a clock moves is a steady state, and of a still lighting a rest. A sun the
    /// clock turns across the capture grid keeps the volume settled on every frame from the second it moves, though each
    /// grid step owes a relight and the volume rests between steps; held while the clock runs, the sun is still once the
    /// age target has passed, so a turn then owes a relight the verdict waits for, as does a turn made while the clock
    /// stands, which is an edit and never motion.</summary>
    [Fact]
    public void ASunTheClockTurnsSettlesAsASteadyStateAndAStillSunAtRest() {
        var floor = OpenFloor();
        var volume = Volume();
        var ticks = FrameTicks;
        var degrees = 0f;

        _ = Trace(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), tier: SdfIndirectTier.Medium, volume: volume);

        var captures = volume.LightingCaptures;

        // Two and a half degrees a second for four seconds: twenty grid steps.
        for (var frame = 1; (frame <= 240); frame++) {
            ticks += FrameTicks;
            degrees += (2.5f / 60f);

            var pending = StageFrame(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), volume: volume);

            Assert.True(condition: ((frame < 2) || (pending is null)), userMessage: $"frame {frame}: {pending}; {volume.Describe()}");
        }
        Assert.True(condition: (volume.LightingCaptures >= (captures + 10)), userMessage: volume.Describe());

        // Held while the clock runs past the age target: still, so one turn owes a relight the verdict waits for.
        for (var frame = 0; (frame < (9 * 60)); frame++) {
            ticks += FrameTicks;
            _ = StageFrame(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), volume: volume);
        }
        ticks += FrameTicks;
        degrees += 10f;
        Assert.NotNull(StageFrame(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), volume: volume));

        // Turned at two frames while the clock stands: an edit, so the verdict still waits for the relight.
        _ = Trace(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), tier: SdfIndirectTier.Medium, volume: volume);
        degrees += 10f;
        _ = StageFrame(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), volume: volume);
        degrees += 10f;
        Assert.NotNull(StageFrame(frame: Sunlit(degrees: degrees, floor: floor, ticks: ticks), volume: volume));
    }
}
