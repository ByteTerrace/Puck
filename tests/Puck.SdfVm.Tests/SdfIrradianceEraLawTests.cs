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

        var moved = CrossEra(frame: frame, moveCamera: moveCamera, volume: volume);

        // The pass that started the era leaves nothing standing over the last era's words, whatever else it moved.
        Assert.False(condition: volume.WindowsStand, userMessage: volume.Describe());

        // The next staging lays the volume out afresh, in words of the new era.
        _ = Trace(frame: moved, volume: volume);
        Assert.True(condition: volume.WindowsStand, userMessage: volume.Describe());
    }

    /// <summary>A camera sample a reader holds is out of the new era's reach: once the era starts, a view's held camera
    /// light and open sky read as none (the exposures shade nothing of the ended era), and any value held through
    /// <see cref="SdfCameraSampleHold{T}"/>, as a bounded medium's light is, is refused, until the volume answers
    /// again.</summary>
    [Fact]
    public void ACameraSampleHeldFromAnEndedEraIsNeverRead() {
        var volume = Volume(eraBits: 2);
        var frame = Frame();

        _ = Trace(frame: frame, volume: volume);

        var exposures = new SdfViewExposures();
        Span<Vector4> rows = stackalloc Vector4[6];
        var medium = new SdfCameraSampleHold<int>();

        exposures.Stage(frame: frame, irradiance: volume, seconds: 0.1d);
        exposures.LightOf(rows: rows, view: 0);
        Assert.Equal(expected: 1f, actual: rows[0].W);
        medium.Hold(reach: volume.CameraSampleReach, value: 7);
        Assert.True(condition: medium.TryRead(irradiance: volume, value: out var standing));
        Assert.Equal(expected: 7, actual: standing);

        var reach = volume.CameraSampleReach;
        var moved = CrossEra(frame: frame, moveCamera: false, volume: volume);

        Assert.NotEqual(expected: reach, actual: volume.CameraSampleReach);
        exposures.Stage(frame: moved, irradiance: volume, seconds: 0.1d);
        exposures.LightOf(rows: rows, view: 0);
        foreach (var row in rows) { Assert.Equal(expected: Vector4.Zero, actual: row); }
        Assert.Equal(expected: 0f, actual: exposures.AirLightOf(view: 0));
        Assert.Contains(expectedSubstring: "camera=none", actualString: exposures.Describe()[0]);
        Assert.False(condition: medium.TryRead(irradiance: volume, value: out _));
    }

    /// <summary>A view and a bounded medium cannot keep the previous producer's light while waiting for the first
    /// reading from a new producer, even with both volumes in the same era.</summary>
    [Fact]
    public void ChangingProducerDropsHeldCameraAndMediumLight() {
        var first = Volume();
        var next = Volume();
        var frame = Frame();

        _ = Trace(frame: frame, volume: first);
        Assert.Equal(expected: first.Era, actual: next.Era);

        var exposures = new SdfViewExposures();
        Span<Vector4> rows = stackalloc Vector4[6];
        var medium = new SdfCameraSampleHold<int>();

        exposures.Stage(frame: frame, irradiance: first, seconds: 0.1d);
        exposures.LightOf(rows: rows, view: 0);
        Assert.Equal(expected: 1f, actual: rows[0].W);
        medium.Hold(reach: first.CameraSampleReach, value: 7);
        Assert.True(condition: medium.TryRead(irradiance: first, value: out _));

        exposures.Stage(frame: frame, irradiance: next, seconds: 0.1d);
        exposures.LightOf(rows: rows, view: 0);
        foreach (var row in rows) { Assert.Equal(expected: Vector4.Zero, actual: row); }
        Assert.Equal(expected: 0f, actual: exposures.AirLightOf(view: 0));
        Assert.False(condition: medium.TryRead(irradiance: next, value: out _));
        Assert.False(condition: medium.TryRead(irradiance: first, value: out _));

        medium.Hold(reach: next.CameraSampleReach, value: 9);
        Assert.True(condition: medium.TryRead(irradiance: next, value: out var reading));
        Assert.Equal(expected: 9, actual: reading);
        Assert.False(condition: medium.TryRead(irradiance: first, value: out _));
    }

    // Relights the one light a step at a time, one lighting jump (one epoch) each, until a staging's capture crosses the
    // era's end; returns the frame that staging took.
    private static SdfFrame CrossEra(SdfMeshIrradiance volume, SdfFrame frame, bool moveCamera) {
        var first = volume.Era;
        var weight = frame.Lights.Records[0].Weight;
        var moved = frame;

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
        return moved;
    }
}
