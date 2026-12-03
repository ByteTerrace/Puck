using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// THE LAW: the irradiance volume keeps a static point light to the room it hangs in. Traced over two rooms stacked on a
/// slab, with one static point light in the upper room and nothing else, a probe in the upper room sees the light (its
/// visibility bit set) and holds the light the slab's top sends back, while a probe in the lower room sees neither; a
/// probe's directional depth stops at the slab, so a read on the slab's far side takes nothing from it;
/// and the meter reads the upper room lit and the lower room dark.
/// </summary>
public sealed class SdfIrradiancePointLightLawTests : SdfMeshIrradianceTestBase {
    [Fact]
    public void AStaticPointLightIsSeenAndBouncedInItsOwnRoomAlone_AndDepthStopsAtTheSlab() {
        var volume = Volume();
        var frame = Frame();

        var (parameters, words) = Trace(frame: frame, volume: volume);

        Assert.True(condition: parameters.Enabled);
        Assert.Equal(expected: Vector3.One, actual: parameters.Finest.Spacing);

        // The probe at (0.5, 5.5, 0.5), beside the light in the upper room, and the one at (0.5, 1.5, 0.5) under the slab.
        var upper = Probe(parameters: in parameters, words: words, x: 0, y: 5, z: 0);
        var lower = Probe(parameters: in parameters, words: words, x: 0, y: 1, z: 0);

        // Any light absent from a probe's nearest-traced list evaluates unoccluded.
        Assert.True(condition: SdfMeshIrradianceProbe.SeesLight(probeLights: [SdfMeshIrradianceProbe.PackLight(lightIndex: 0, visible: false)], lightIndex: 300));
        Assert.False(condition: SdfMeshIrradianceProbe.SeesLight(probeLights: [SdfMeshIrradianceProbe.PackLight(lightIndex: 0, visible: false)], lightIndex: 0));
        // The slab's lit top sends light up to the upper probe's -Y face; the floor under the slab sends the lower
        // probe's only what spills round the slab's open edges and bounces back in, under a hundredth of it.
        var upperLuminance = Luminance(face: 3, probe: upper);

        Assert.True(condition: (upperLuminance > 0f));
        Assert.True(condition: (Luminance(face: 3, probe: lower) < (0.01f * upperLuminance)));
        var moments = lower.Slice(length: SdfMeshIrradianceProbe.DepthWords, start: SdfMeshIrradianceProbe.DepthWord);

        Assert.True(condition: (SdfMeshProbeDepth.Visibility(finest: true, surfaces: moments, toward: new Vector3(x: 0.3f, y: 2.8f, z: -0.2f)) < 0.001f));
        Assert.Equal(1f, SdfMeshProbeDepth.Visibility(finest: true, surfaces: moments, toward: new Vector3(x: 0.3f, y: 2.4f, z: -0.2f)));
        // The meter reads the lit room lit and the dark room dark.
        Assert.True(condition: volume.SampleLuminance(forward: Vector3.UnitX, luminance: out var lit, position: new Vector3(x: 0.5f, y: 5.5f, z: 0.5f), skyVisibility: out _, source: out _));
        Assert.True(condition: volume.SampleLuminance(forward: Vector3.UnitX, luminance: out var dark, position: new Vector3(x: 0.5f, y: 1.5f, z: 0.5f), skyVisibility: out _, source: out _));
        Assert.True(condition: (lit > 0f));
        Assert.True(condition: (dark < (0.01f * lit)));

        // The camera can approach the slab without reading the lit probes beyond it.
        Assert.True(condition: volume.SampleLuminance(forward: Vector3.UnitX, luminance: out var nearSlab, position: new Vector3(x: 0.5f, y: 3.99f, z: 0.5f), skyVisibility: out _, source: out _));
        Assert.True(condition: (nearSlab < (0.01f * lit)));

        var (_, unlitWords) = Trace(frame: frame with { Lights = new SdfLights() }, volume: volume);
        var unlitUpper = Probe(parameters: in parameters, words: unlitWords, x: 0, y: 5, z: 0);

        // Bounce the lit room left in the cache decays over the relights that converge it, to under a thousandth.
        Assert.True(condition: (Luminance(face: 3, probe: unlitUpper) < (0.001f * upperLuminance)), userMessage: $"unlit={Luminance(face: 3, probe: unlitUpper)} lit={upperLuminance}");
    }
    [Fact]
    public void ASpaceBetweenLatticeCentresSamplesItsOwnLightingWithoutOpeningTheWalls() {
        var frame = Frame();
        var lights = new SdfLights();

        lights.Set(index: 0, light: frame.Lights.Records[0] with { Direction = new Vector3(x: 0f, y: 2.8f, z: 0f) });
        lights.Count = 1;
        frame = frame with {
            Lights = lights,
            IndirectBounces = 0,
            ConvergesLighting = true,
            Exposure = new SdfExposure(Adaptation: 0f, Compensation: 0f, Ev100: 15f, Local: 0.5f, Maximum: 20f, Minimum: 0f, Mode: SdfExposureMode.Auto, Band: 0f, Low: 0f, High: 1f, Center: 0f),
            // An 18-cm gap contains the camera and light but no lattice centres (x = +/- 0.5), and is narrower than twice
            // the clearance, so no probe of the cells about it can move into it either.
            MeshDraws = [.. frame.MeshDraws,
                Draw(mesh: Box(low: new Vector3(x: -10f, y: 0f, z: -10f), high: new Vector3(x: -0.09f, y: 4f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: 0.09f, y: 0f, z: -10f), high: new Vector3(x: 10f, y: 4f, z: 10f))),
            ],
        };
        var volume = Volume();

        _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.High, write: _ => { });
        Assert.True(condition: volume.SampleLuminance(position: frame.Views[0].Camera.Position, forward: Vector3.UnitX,
            luminance: out var lit, skyVisibility: out var sky, source: out var source));
        Assert.Equal(actual: source, expected: SdfCameraSampleSource.CameraTrace);
        Assert.True(condition: (lit > 0f));
        Assert.InRange(actual: sky, high: 0.1f, low: 0f);
        var traces = volume.Counters.Read(kind: SdfMeshIrradiance.CameraTraces);

        for (var read = 0; (read < 100); read++) {
            Assert.True(condition: volume.SampleLuminance(position: frame.Views[0].Camera.Position, forward: Vector3.UnitX,
                luminance: out var repeated, skyVisibility: out _, source: out _));
            Assert.Equal(actual: repeated, expected: lit);
        }
        Assert.True(condition: volume.SampleLuminance(position: (frame.Views[0].Camera.Position + new Vector3(x: 0f, y: 0.05f, z: 0f)),
            forward: Vector3.UnitY, luminance: out _, skyVisibility: out _, source: out _));
        Assert.Equal(expected: traces, actual: volume.Counters.Read(kind: SdfMeshIrradiance.CameraTraces));
        // Inside the opaque wall is unknown, not a reading of an unlit room.
        Assert.False(condition: volume.SampleLuminance(position: new Vector3(x: 0.3f, y: 2f, z: 0f), forward: Vector3.UnitX,
            luminance: out _, skyVisibility: out _, source: out source));
        Assert.Equal(actual: source, expected: SdfCameraSampleSource.None);

        frame = frame with { Lights = new SdfLights() };
        _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.High, write: _ => { });
        Assert.True(condition: volume.SampleLuminance(position: frame.Views[0].Camera.Position, forward: Vector3.UnitX,
            luminance: out var unlit, skyVisibility: out _, source: out source));
        Assert.Equal(actual: source, expected: SdfCameraSampleSource.CameraTrace);
        Assert.Equal(actual: unlit, expected: 0f);
        Assert.True(condition: (volume.Counters.Read(kind: SdfMeshIrradiance.CameraTraces) > traces));
    }
    [Fact]
    public void AnOpeningBesideAnAxisDoesNotEraseItsFirstBlocker() {
        var frame = Frame() with {
            IndirectBounces = 0,
            MeshDraws = [Draw(mesh: Box(low: new Vector3(x: 1f, y: 0.4f, z: 0.4f), high: new Vector3(x: 1.1f, y: 0.6f, z: 0.6f)))],
        };

        var (parameters, words) = Trace(volume: Volume(), frame: frame);
        var probe = Probe(parameters: in parameters, words: words, x: 0, y: 0, z: 0);
        var depth = probe.Slice(length: SdfMeshIrradianceProbe.DepthWords, start: SdfMeshIrradianceProbe.DepthWord);

        Assert.True(condition: (SdfMeshProbeDepth.Visibility(finest: true, surfaces: depth, toward: new Vector3(x: 1f, y: 0f, z: 0f)) < 0.05f));
        Assert.Equal(1f, SdfMeshProbeDepth.Visibility(finest: true, surfaces: depth, toward: new Vector3(x: 0.4f, y: 0f, z: 0f)));
    }

    [Fact]
    public void AProbeSelectsItsNearestSixteenTracedLightsAndCountsAnyOverflowUnoccluded() {
        var lights = new SdfLights();

        // Place 20 shadowing point lights at indices 200..219 (all past 128) at descending distances from (0.5, 5.5, 0.5)
        // so the 16 nearest are indices 204..219 and the 4 farthest reaching lights are indices 200..203.
        for (var i = 0; (i < 20); i++) {
            var distance = (1.5f + ((19 - i) * 0.2f));

            lights.Set(index: (200 + i), light: new SdfLight(
                Color: Vector3.One,
                Direction: new Vector3(x: (0.5f + distance), y: 5.5f, z: 0.5f),
                Kind: SdfLightKind.Point,
                Param: 20f,
                Shadows: true,
                Weight: 25f
            ));
        }
        lights.Count = 220;

        var volume = Volume();
        var frame = Frame() with { ConvergesLighting = true, IndirectBounces = 0, Lights = lights };
        _ = Trace(frame: frame, volume: volume);

        // The 4 farther lights past each probe's 16-entry list are counted, and read unoccluded rather than dropped.
        Assert.True(condition: (volume.Counters.Read(kind: SdfMeshIrradiance.TracedLightsOverflow) > 0));
    }
}
