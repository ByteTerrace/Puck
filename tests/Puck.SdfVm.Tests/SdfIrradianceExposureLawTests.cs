using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Cameras;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfIrradianceExposureLawTests : SdfMeshIrradianceTestBase {
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_lightLabel")]
    private static extern ref DeliveryLabelUnion CapturedLight(SdfMeshIrradiance volume);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CanInstallLight")]
    private static extern bool CanInstallLight(SdfMeshIrradiance volume, int withdrawals);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SettleLight")]
    private static extern void SettleLight(SdfMeshIrradiance volume, in DeliveryLatch latch);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CameraSamplesAndRelightsLoseAdmissionBeforeAndAfterTheFrameSettles(bool revoke) {
        var volume = Volume();
        var route = new DeliverySpanSource();
        CapturedLight(volume).Add(DeliveryLabel.Of(route.Span));
        Assert.True(CanInstallLight(volume, 0));
        if (revoke) { route.Close(); }
        else { _ = route.Advance(); }
        Assert.False(CanInstallLight(volume, 0));
        SettleLight(volume, DeliveryLatch.Capture());
        Assert.False(CanInstallLight(volume, 0));
        Assert.True(CanInstallLight(volume, 1));
    }

    [Fact]
    public void PortalEvidenceDuringPlacementNeverResolvesACameraOrCapturesAResidency() {
        var resolves = 0;
        var passes = new SdfWorldPasses(_ => { resolves++; return null; });
        var camera = Frame().Views[0].Camera;
        Assert.False(passes.PortalOccluded("first", 0, in camera, default, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ));
        Assert.Equal(0, resolves);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("audience")]
    [InlineData("hidden")]
    public void ReturningToTheSameCameraDoesNotReviveAnOutstandingExposure(string change) {
        var initial = Frame();
        var frame = initial with {
            Exposure = SdfExposure.Default with { Mode = SdfExposureMode.Auto, Ev100 = 8f },
            Views = [initial.Views[0] with { Source = new object() }],
        };
        var exposures = new SdfViewExposures();
        var volume = Volume();
        long Read(SdfFrame next) {
            exposures.Stage(next, volume, 0.1d);
            _ = exposures.MultiplierOf(0);
            return exposures.GenerationOf(0);
        }
        var first = Read(frame);
        if (change == "removed") { exposures.Stage(frame with { Views = [] }, volume, 1d); }
        else if (change == "hidden") {
            // The hidden slot need never be read. Its first subsequent reading owes a new meter.
            exposures.Stage(frame with { Views = [frame.Views[0] with { DisplayHeight = 0f }] }, volume, 1d);
        }
        else { _ = Read(frame with { Views = [frame.Views[0] with { Audience = 1 }] }); }
        var returned = Read(frame);
        Assert.True(returned > first);
        var meter = new uint[SdfExposure.MeterWords];
        meter[78] = 1000;
        exposures.Publish(0, first, 1f, float.NaN, 0f, meter);
        _ = Read(frame);
        Assert.Contains("meter=none", exposures.Describe()[0]);
        exposures.Publish(0, returned, 1f, float.NaN, 0f, meter);
        exposures.Publish(0, first, 1f, float.NaN, 0f, meter);
        _ = Read(frame);
        Assert.Contains("source=image", exposures.Describe()[0]);
    }

    /// <summary>A lockstep frame's exposure adapts over its own presentation time since the frame staged before it, never
    /// backward and nothing for the first; any other frame over the host frame's interval.</summary>
    [Fact]
    public void ALockstepFrameAdaptsExposureOverItsOwnTime() {
        var frame = (Frame() with { TickLocked = true, Time = 2.5f });

        Assert.Equal(expected: 0.5d, actual: SdfViewExposures.SecondsOf(frame: frame, frameSeconds: 0.016d, previousTime: 2f), precision: 6);
        Assert.Equal(expected: 0d, actual: SdfViewExposures.SecondsOf(frame: frame, frameSeconds: 0.016d, previousTime: float.NaN));
        Assert.Equal(expected: 0d, actual: SdfViewExposures.SecondsOf(frame: frame, frameSeconds: 0.016d, previousTime: 3f));
        Assert.Equal(expected: 0.016d, actual: SdfViewExposures.SecondsOf(frame: (frame with { TickLocked = false }), frameSeconds: 0.016d, previousTime: 2f));
    }

    /// <summary>THE LAW: the meter answers while the bake still lands static meshes: a frame with the bake pending builds
    /// a scene from the meshes it has, the probes trace it, and the meter reads; a pending bake with no static mesh landed
    /// builds no scene, since an empty one would measure open sky where walls have yet to land; a lockstep frame builds
    /// none while its bake is pending.</summary>
    [Fact]
    public void TheCameraSampleAnswersWhileTheBakeStillLands() {
        var lit = Frame();
        // In the upper room, under its point light.
        var frame = lit with {
            IndirectBounces = 0,
            Views = [lit.Views[0] with { Camera = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: 0.5f, y: 5.5f, z: 0.5f), target: new Vector3(x: 1.5f, y: 5.5f, z: 0.5f), viewportHeight: 4u, viewportWidth: 4u) }],
        };
        var volume = Volume();

        TestLiveness.Within(frames: 200_000, step: () => {
            Step(volume: volume);
            _ = volume.Stage(bakePending: true, frame: frame, tier: SdfIndirectTier.Medium, write: static _ => { });
            return !volume.Settling;
        }, building: () => volume.HostWorking, reason: volume.Describe);

        using var scene = volume.DiagnosticScene(frame: frame);
        Assert.NotNull(@object: scene);
        Assert.True(condition: volume.SampleLuminance(forward: Vector3.UnitX, luminance: out var luminance, position: frame.Views[0].Camera.Position, skyVisibility: out _, source: out var source));
        Assert.Equal(expected: SdfCameraSampleSource.Probes, actual: source);
        Assert.True(condition: (luminance > 0f));

        var bare = Volume();

        _ = bare.Stage(bakePending: true, frame: (frame with { MeshDraws = [] }), tier: SdfIndirectTier.Medium, write: static _ => { });
        using var bareScene = bare.DiagnosticScene(frame: (frame with { MeshDraws = [] }));
        Assert.Null(@object: bareScene);
        Assert.False(condition: bare.SampleLuminance(forward: Vector3.UnitX, luminance: out _, position: frame.Views[0].Camera.Position, skyVisibility: out _, source: out _));

        var locked = Volume();

        _ = locked.Stage(bakePending: true, frame: (frame with { ConvergesLighting = true }), tier: SdfIndirectTier.Medium, write: static _ => { });
        using var lockedScene = locked.DiagnosticScene(frame: frame);
        Assert.Null(@object: lockedScene);
    }
    /// <summary>THE LAW: the image meter holds within its band and adapts after a cut. A view's first image reading sets
    /// its exposure at once; a reading within the band leaves it; a reading past the band moves it toward the new target;
    /// and after a cut or view swap a reading the view rendered under the old generation is ignored until one rendered
    /// under the new generation lands, which replaces the target (even inside the old dead band) and eases toward it at
    /// the authored adaptation rate.</summary>
    [Fact]
    public void TheImageMeterHoldsWithinItsBandAndAdaptsAfterACut() {
        var frame = Frame() with {
            Exposure = new SdfExposure(Adaptation: 0.75f, Compensation: 0f, Ev100: 15f, Local: 0f, Maximum: 20f, Minimum: -6f, Mode: SdfExposureMode.Auto, Band: 0.5f, Low: 0f, High: 1f, Center: 0f),
        };
        var exposures = new SdfViewExposures();
        var multiplier = SdfPhotometry.ExposureOf(ev100: 10f);
        // A histogram of one bin, and the EV100 its reading aims for at that multiplier.
        uint[] Bins(int bin) {
            var bins = new uint[SdfExposure.MeterWords];

            bins[bin] = 1000u;
            return bins;
        }
        float TargetOf(int bin) => frame.Exposure.Target(luminance: (MathF.Pow(x: 2f, y: (SdfExposure.MeterLowestStop + ((bin + 0.5f) / SdfExposure.MeterBinsPerStop))) / multiplier));
        float Ev100() => exposures.Ev100Of(view: 0);
        void Step(SdfFrame staged, double seconds = 0.1d) {
            exposures.Stage(frame: staged, irradiance: Volume(), seconds: seconds);
            _ = exposures.MultiplierOf(view: 0);
        }

        Step(staged: frame);
        Assert.Contains(expectedSubstring: "meter=none source=initial", actualString: exposures.Describe()[0]);
        exposures.Publish(generation: 0, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 80));
        Step(staged: frame);
        Assert.Equal(expected: TargetOf(bin: 80), actual: Ev100(), precision: 4);
        // Three bins are three eighths of a stop: within the band, so the exposure holds.
        exposures.Publish(generation: 0, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 83));
        Step(staged: frame);
        Assert.Equal(expected: TargetOf(bin: 80), actual: Ev100(), precision: 4);
        Assert.Contains(expectedSubstring: "band=holding", actualString: exposures.Describe()[0]);
        // Eight bins are a stop: past the band, so the exposure follows.
        exposures.Publish(generation: 0, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 88));
        Step(staged: frame);
        Assert.InRange(actual: Ev100(), low: (TargetOf(bin: 80) + 0.01f), high: (TargetOf(bin: 88) - 0.01f));
        Assert.Contains(expectedSubstring: "band=following", actualString: exposures.Describe()[0]);
        var cutFrame = frame with { Views = [frame.Views[0] with { CutRevision = 1 }] };
        var beforeCut = Ev100();

        // A reading rendered before the cut holds the exposure; the first after it replaces the target and adapts at
        // the authored rate rather than snapping, with time spent waiting for the cut reading belonging to the old EV.
        exposures.Publish(generation: 0, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 40));
        Step(staged: cutFrame);
        Assert.Equal(expected: beforeCut, actual: Ev100());
        Assert.Contains(expectedSubstring: "source=cut", actualString: exposures.Describe()[0]);
        exposures.Publish(generation: 1, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 40));
        Step(staged: cutFrame);
        Assert.Equal(expected: beforeCut, actual: Ev100(), precision: 4);
        Assert.Contains(expectedSubstring: "source=image", actualString: exposures.Describe()[0]);
        Assert.Contains(expectedSubstring: "band=following", actualString: exposures.Describe()[0]);
        Step(staged: cutFrame);
        Assert.Equal(expected: frame.Exposure.Adapt(current: beforeCut, seconds: 0.1f, target: TargetOf(bin: 40)), actual: Ev100(), precision: 4);
        Step(staged: cutFrame, seconds: 10d);
        Assert.Equal(expected: TargetOf(bin: 40), actual: Ev100(), precision: 4);
        Assert.Contains(expectedSubstring: "band=holding", actualString: exposures.Describe()[0]);
        // A cut whose destination reads inside the old dead band (two bins = quarter stop) still takes the new target.
        var nearCut = cutFrame with { Views = [cutFrame.Views[0] with { CutRevision = 2 }] };

        Step(staged: nearCut);
        exposures.Publish(generation: 2, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 42));
        Step(staged: nearCut);
        Assert.Contains(expectedSubstring: "band=following", actualString: exposures.Describe()[0]);
        Step(staged: nearCut, seconds: 10d);
        Assert.Equal(expected: TargetOf(bin: 42), actual: Ev100(), precision: 4);
        // Another view takes the slot at the same cut: a reading the slot's former view was recorded under lands on
        // nothing, and the newcomer's first reading replaces the target and adapts toward it.
        var swapped = nearCut with { Views = [nearCut.Views[0] with { Source = new object() }] };
        var beforeSwap = Ev100();

        Step(staged: swapped);
        Assert.Equal(expected: 3L, actual: exposures.GenerationOf(view: 0));
        exposures.Publish(generation: 2, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 88));
        Step(staged: swapped);
        Assert.Equal(expected: beforeSwap, actual: Ev100());
        exposures.Publish(generation: 3, local: 0f, multiplier: multiplier, reference: float.NaN, view: 0, words: Bins(bin: 88));
        Step(staged: swapped);
        Assert.Equal(expected: beforeSwap, actual: Ev100(), precision: 4);
        Assert.Contains(expectedSubstring: "band=following", actualString: exposures.Describe()[0]);
        Step(staged: swapped);
        Assert.Equal(expected: frame.Exposure.Adapt(current: beforeSwap, seconds: 0.1f, target: TargetOf(bin: 88)), actual: Ev100(), precision: 4);
        Step(staged: swapped, seconds: 10d);
        Assert.Equal(expected: TargetOf(bin: 88), actual: Ev100(), precision: 4);
    }
    /// <summary>THE LAW: the image meter averages between its percentiles. Pixels below the low percentile and above the
    /// high one leave the reading, so a bright light fitting in view does not move it.</summary>
    [Fact]
    public void TheImageMeterAveragesBetweenItsPercentiles() {
        var exposure = SdfExposure.Default with { Low = 0.1f, High = 0.9f };
        var bins = new uint[SdfExposure.MeterBins];

        bins[10] = 50u;
        bins[60] = 900u;
        bins[127] = 50u;
        Assert.True(condition: exposure.Meter(bins: bins, luminance: out var luminance, multiplier: 1f));
        Assert.Equal(expected: (SdfExposure.MeterLowestStop + (60.5f / SdfExposure.MeterBinsPerStop)), actual: MathF.Log2(x: luminance), precision: 4);
        Assert.False(condition: exposure.Meter(bins: new uint[SdfExposure.MeterBins], luminance: out _, multiplier: 1f));
    }
    /// <summary>THE LAW: a reading settles whatever reference the local adaptation shaded it against. An image whose
    /// covered surfaces follow their reference by the local share reads differently shaded from below or above; both
    /// settle at the one reference that reads itself, so the dead band does not hold the meter wherever it arrived.</summary>
    [Fact]
    public void AReadingSettlesWhateverReferenceTheLocalAdaptationShadedItAgainst() {
        // Its unadapted image reads stop 4; at local 0.5 over a wholly covered image it reads itself at stop 8.
        float ReadingAt(float reference) => (4f + (0.5f * reference));

        Assert.Equal(expected: 8f, actual: SdfExposure.Settled(covered: 1f, local: 0.5f, reading: ReadingAt(reference: 6f), reference: 6f), precision: 5);
        Assert.Equal(expected: 8f, actual: SdfExposure.Settled(covered: 1f, local: 0.5f, reading: ReadingAt(reference: 10f), reference: 10f), precision: 5);
        Assert.Equal(expected: 7f, actual: SdfExposure.Settled(covered: 1f, local: 0.5f, reading: 7f, reference: float.NaN));
        Assert.Equal(expected: 7f, actual: SdfExposure.Settled(covered: 0f, local: 0.5f, reading: 7f, reference: 6f));
    }
}
