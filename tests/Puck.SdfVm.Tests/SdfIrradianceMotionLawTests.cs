using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>Laws for what motion owes the irradiance volume: work in proportion to what a change can reach, and a settle
/// verdict that counts that work and nothing past it.</summary>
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
}
