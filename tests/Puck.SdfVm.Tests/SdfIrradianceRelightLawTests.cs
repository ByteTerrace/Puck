using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfIrradianceRelightLawTests : SdfMeshIrradianceTestBase {
    /// <summary>A light change relights the probes' cached hits and traces nothing; a budget bounds the relights each
    /// frame's grant makes: one frame's count, whatever the wall time since the frame before.</summary>
    [Fact]
    public void ALightChangeRelightsWithoutATraceUnderTheFramesBudget() {
        var volume = Volume();
        var frame = Frame();

        _ = Trace(frame: frame, tier: SdfIndirectTier.Medium, volume: volume);
        var traced = volume.Counters.Read(kind: SdfMeshIrradiance.Traced);
        var relit = volume.Counters.Read(kind: SdfMeshIrradiance.Relit);
        var lights = new SdfLights();

        lights.Set(index: 0, light: frame.Lights.Records[0] with { Weight = (0.5f * frame.Lights.Records[0].Weight) });
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        // A hundred probes a frame, granted after a long gap: the grant is the frame's, not the gap's, so a stalled
        // frame owes no more than a prompt one.
        var dimmed = frame with { Lights = lights, IndirectBudget = new SdfIndirectBudget(RelightPerFrame: 100, TracePerFrame: 0, Age: 0f) };

        Step(volume: volume, span: TimeSpan.FromSeconds(value: 0.3));
        _ = volume.Stage(bakePending: false, frame: dimmed, tier: SdfIndirectTier.Medium, write: _ => { });
        TestLiveness.Until(reason: () => $"relit {(volume.Counters.Read(kind: SdfMeshIrradiance.Relit) - relit)} of the 100 the grant funds", step: () => (volume.Counters.Read(kind: SdfMeshIrradiance.Relit) >= (relit + 100)));
        // One frame's grant bounds the relights before the next frame grants more.
        Assert.Equal(expected: 100L, actual: (volume.Counters.Read(kind: SdfMeshIrradiance.Relit) - relit));
        _ = Trace(frame: dimmed with { IndirectBudget = SdfIndirectBudget.Unbounded }, tier: SdfIndirectTier.Medium, volume: volume);
        Assert.Equal(expected: traced, actual: volume.Counters.Read(kind: SdfMeshIrradiance.Traced));
        Assert.True(condition: (volume.Counters.Read(kind: SdfMeshIrradiance.Relit) > (relit + 200L)));
    }
}
