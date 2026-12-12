using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassShadowsLawTests : SdfWorldPassesTestBase {
    [Theory]
    [InlineData("blocks")]
    [InlineData("optical")]
    public void ARefusedShadowAllocationLeavesTheUploadUsableAndRetriesWhenMemoryReturns(string detail) {
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: true, lights: new SdfLights(), glass: detail == "optical");
        var refused = 0;
        rig.DestinationPages = (name, bytes) => {
            if (name.Detail != detail || name.Part?.StartsWith("shadow-", StringComparison.Ordinal) != true) { return null; }
            Assert.True(GpuMemoryProvisioning.Deferring);
            refused++;
            throw new GpuMemoryRefusedException((long)bytes, "pool", name.Part, byDevice: false);
        };
        rig.SourceFrame = rig.SourceFrame with {
            Lights = SdfEnvironmentFixture.ShadowedDirectional(),
            ShadowCoverage = new SdfShadowCoverage(Near: 16f, Far: 120f, Casters: 200f),
            IndirectSources = SdfIndirectSources.None,
        };
        rig.Produce();
        var tables = rig.Selected.Tables!;
        Assert.True(refused > 0, tables.DescribeShadows());
        Assert.False(tables.ShadowsStand);
        Assert.Contains($"memory-waits={refused} ", tables.DescribeShadows(), StringComparison.Ordinal);
        var before = refused;
        for (var frame = 0; frame < SdfWorldPackage.ConvergedRenders; frame++) { rig.Produce(); }
        Assert.True(refused > before);
        rig.DestinationPages = null;
        rig.StandConverged();
        Assert.True(tables.ShadowsStand);
        Assert.DoesNotContain("/memory-waits", tables.DescribeShadows(), StringComparison.Ordinal);
        if (detail == "optical") { Assert.Contains("/optical", tables.DescribeShadows(), StringComparison.Ordinal); }
    }

    // Each shadow resolution halves the cascades' texels a side, and a restriction keeps the coarser of two.
    [Fact]
    public void AShadowResolutionHalvesTheTexelsAndARestrictionKeepsTheCoarser() {
        Assert.Equal(
            expected: [2048, 1024, 512],
            actual: Enum.GetValues<SdfShadowResolution>().Select(selector: static resolution => SdfShadowResolutions.Texels(resolution: resolution))
        );
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: static () => SdfShadowResolutions.Texels(resolution: ((SdfShadowResolution)3)));

        var half = new SdfViewQuality { ShadowResolution = SdfShadowResolution.Half };

        Assert.Equal(expected: SdfShadowResolution.Half, actual: half.Restrict(other: default).ShadowResolution);
        Assert.Equal(expected: SdfShadowResolution.Quarter, actual: half.Restrict(other: new SdfViewQuality { ShadowResolution = SdfShadowResolution.Quarter }).ShadowResolution);
    }
    // A shadow handoff is a pass value: the views kernel fades the outgoing light from its slot's cascade, so neither the
    // fade policy nor a live handoff plans, allocates or rebuilds anything.
    [Fact]
    public void ShadowFadePoliciesAndHandoffsNeverMoveThePlan() {
        var gpu = new UploadModelGpu(clock: VirtualClock.ForDevice());
        var pipelines = SdfTestPipelines.Cache(regionCopy: UploadModelGpu.RegionCopyBytecode);
        var current = ShadowFrame(active: false, capacity: 0, weight: 0f);
        using var view = new SdfTestView(device: gpu, extent: Extent, hostsOnDirectX: false, pipelines: pipelines,
            residency: new SdfWorldResidency(frameSource: new CapturingFrameSource(capture: () => current), height: Extent,
                kernels: SdfTestPipelines.Kernels(), name: SdfTestView.Instance, pipelines: pipelines, width: Extent));
        var context = SdfTestFrames.Context(device: gpu, extent: Extent);

        view.Residency.Until(step: () => view.Produce(context: in context), reason: () => view.NotReadyReason);
        var node = view.Runtime.Node(instance: 0);

        Settle(capacity: 0);
        var bytes = node.AllocationBytes;
        var plan = node.Plan;
        var revision = node.WorkRevision;
        var counts = ((IWorkCounterSource)node);

        Assert.True(condition: counts.TryRead(kind: GpuWork.ImagesCreated, value: out var images));
        foreach (var capacity in new[] { 1, 2, 0 }) {
            Settle(capacity: capacity);
            foreach (var (active, weight) in new[] { (true, 0.25f), (true, 0.75f), (false, 0f) }) {
                // Forced through the cadence gate: with no fade capacity a handoff changes nothing, and the view would stand.
                current = (ShadowFrame(active: active, capacity: capacity, weight: weight) with { EnableCadenceGate = false });
                _ = view.Produce(context: in context);
                Assert.Equal(expected: RenderGraphInstanceStatus.Rendered, actual: view.Runtime.Latest!.Instances[0].Status);
                Assert.Equal(expected: revision, actual: node.WorkRevision);
                Assert.Same(expected: plan, actual: node.Plan);
                Assert.Equal(expected: bytes, actual: node.AllocationBytes);
                Assert.True(condition: counts.TryRead(kind: GpuWork.ImagesCreated, value: out var afterImages));
                Assert.Equal(actual: afterImages, expected: images);
            }
        }

        // The kernel counters grow their named detail rows as each frame slot of a graph records a frame, so every
        // measurement follows frames forced through the cadence gate into every slot.
        void Settle(int capacity) {
            current = (ShadowFrame(active: false, capacity: capacity, weight: 0f) with { EnableCadenceGate = false });
            for (var frame = 0; (frame <= SdfWorldTables.FrameRingSize); frame++) {
                _ = view.Produce(context: in context);
            }
            current = ShadowFrame(active: false, capacity: capacity, weight: 0f);
            _ = view.Produce(context: in context);
        }
        static SdfFrame ShadowFrame(int capacity, bool active, float weight) {
            var lights = SdfEnvironmentFixture.ShadowedDirectional();

            for (var index = 1; (index < 4); index++) {
                lights.Set(index: index, light: lights[0]);
            }
            lights.Count = 4;
            lights.ShadowSlots.Configure(fadeCapacity: capacity, slots: 2);
            lights.ShadowSlots.SetSlot(light: 0, slot: 0);
            lights.ShadowSlots.SetSlot(light: 1, slot: 1);
            if (active) {
                SdfShadowHandoff[] controls = [new(Incoming: 2, Outgoing: 0, Slot: 0, Weight: weight), new(Incoming: 3, Outgoing: 1, Slot: 1, Weight: weight)];

                lights.ShadowSlots.SetHandoffs(handoffs: controls.AsSpan(length: capacity, start: 0));
            }
            return Frame() with { EnableCadenceGate = true, Lights = lights };
        }
    }
}
