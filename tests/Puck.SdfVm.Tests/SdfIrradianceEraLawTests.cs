using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfIrradianceEraLawTests : SdfMeshIrradianceTestBase {
    /// <summary>The lighting jump that carries the epoch past an era's end, driven through the real capture path with a
    /// two-bit era, starts the era: the windows stop standing over the old era's words in that very staging, even when it
    /// also moved the camera, and stand again only over words made for the new era.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACaptureOfANewEpochEraLeavesTheWindowsStandingOnlyOverWordsOfTheNewEra(bool moveCamera) {
        var volume = Volume(eraBits: 2);
        var frame = Frame();

        _ = Trace(frame: frame, volume: volume);
        Assert.True(condition: volume.WindowsStand, userMessage: volume.Describe());

        var first = volume.Era;
        var weight = frame.Lights.Records[0].Weight;
        var moved = frame;

        // Each step relights the one light, which is one lighting jump (one epoch); the staging whose capture crosses the
        // era's end is the one that moves the era.
        for (var jump = 1; ((volume.Era == first) && (jump <= 16)); jump++) {
            var lights = new SdfLights();

            lights.Set(index: 0, light: frame.Lights.Records[0] with { Weight = (weight * (1f + (0.1f * jump))) });
            lights.Count = 1;
            lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);
            moved = (frame with { Lights = lights });
            if (moveCamera) {
                var eye = (frame.Views[0].Camera.Position + new Vector3(x: 5f, y: 0f, z: 0f));

                moved = (moved with { Views = [frame.Views[0] with { Camera = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: eye, target: (eye + Vector3.UnitX), viewportHeight: 4u, viewportWidth: 4u) }] });
            }
            Step(volume: volume, span: TimeSpan.FromSeconds(value: 0.3));
            _ = volume.Stage(bakePending: false, frame: moved, tier: SdfIndirectTier.High, write: _ => { });
        }
        Assert.NotEqual(expected: first, actual: volume.Era);
        // The pass that started the era leaves nothing standing over the last era's words, whatever else it moved.
        Assert.False(condition: volume.WindowsStand, userMessage: volume.Describe());

        // The next staging lays the volume out afresh, in words of the new era.
        _ = Trace(frame: moved, volume: volume);
        Assert.True(condition: volume.WindowsStand, userMessage: volume.Describe());
    }
}
