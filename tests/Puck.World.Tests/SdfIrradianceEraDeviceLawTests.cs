using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

/// <summary>The era law's device half. A residency whose irradiance volume rolls its epoch era over in a few lighting
/// jumps (a two-bit era) renders on the device until its views read a published feedback table and a camera sample from
/// the device, then relights until the era starts. From the frame the era starts, nothing held from the ended era is read:
/// the camera samples' reach has moved, a bounded medium's light (read only from the device's camera sample) reads none,
/// and a view's camera light reads none unless the frame thread's own trace of the new era answered it. The World sets
/// never bind the ended era's feedback table again: they bind none, then the table the new era's first relight made, a
/// buffer of another identity, once the old one has been retired through the tables. The new era's device camera sample
/// then lands under the reach the era started.</summary>
[Trait("Category", "Gpu")]
public sealed class SdfIrradianceEraDeviceLawTests {
    private const uint Extent = 32;

    [Fact]
    public void VulkanDropsTheEndedErasTableAndCameraSamples() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfIrradianceEraDeviceLawTests));

        Verify(device: device, target: ShaderTarget.Spirv);
    }

    private static void Verify(IGpuDeviceContext device, ShaderTarget target) {
        var source = new Relit(frame: Scene());
        var pipelines = new GpuPassPipelineCache();
        var catalog = new SdfWorldPipelineCatalog(
            regionCopy: new GpuRegionCopyPass(target: target, pipelines: pipelines),
            meshRaster: new SdfMeshRasterPass(target: target, pipelines: pipelines));
        using var residency = new SdfWorldResidency(pipelines: catalog, frameSource: source, kernels: catalog.LoadDeployed(target: target),
            name: "world", width: Extent, height: Extent, irradianceEraBits: 2);
        var passes = new SdfWorldPasses(resolve: _ => new SdfWorldView(Residency: residency, View: 0));
        var packages = new RenderGraphPackageRecorders(regionCopy: catalog.RegionCopy);

        packages.Register(factory: passes, package: RenderGraphPackageCatalog.SdfWorld);
        Assert.True(condition: RenderGraphInstanceSet.TryCreate(instances: [new RenderGraphInstance(
            ExternalPackage: RenderGraphPackageCatalog.SdfWorld, Name: "world", Passes: SdfWorldPackage.TemporalFragment.Passes.Count,
            Reads: [], Refresh: RenderGraphRefresh.EveryFrame)], set: out var set, refusal: out var setRefusal), userMessage: setRefusal?.Message);
        Assert.True(condition: RenderGraphRuntime.TryCreate(deviceContext: device, graphs: new RenderGraphRuntimeGraph?[1],
            hostsOnDirectX: (target == ShaderTarget.Dxil), packages: packages, pipelines: pipelines, root: "world", set: set,
            runtime: out var runtime, refusal: out var refusal), userMessage: refusal?.Message);
        using var running = runtime!;
        var context = SdfTestFrames.Context(device: device, extent: Extent);
        var index = 0L;
        var rows = new Vector4[6];

        void Produce() {
            var scheduled = new RenderGraphFrame(DisplayHeight: ((int)Extent), DisplayWidth: ((int)Extent), DisplayHertz: 60,
                Footprints: [], Index: index, Tick: index++, Roots: [new RenderGraphRoot(Height: 1, Instance: "world", Width: 1)]);

            _ = running.ProduceFrame(context: in context, frame: in scheduled);
        }
        string Reason() => $"{residency.NotReadyReason} {string.Join(separator: " | ", values: residency.Exposures.Describe())} {residency.MeshIrradiance.Describe()}";

        // The views read a published table, and the device's camera sample answers the medium's centre.
        residency.Until(step: () => {
            Produce();
            return ((residency.Tables?.MeshIrradianceTable is not null) && !residency.VolumeLight.RowsOf(index: 0).IsEmpty);
        }, reason: Reason);

        var ended = residency.Tables!.MeshIrradianceTable!;
        var era = residency.MeshIrradiance.Era;
        var reach = residency.MeshIrradiance.CameraSampleReach;

        // Each capture relights the light, one lighting jump; the frame whose capture crosses the era's end starts it.
        residency.Until(step: () => {
            source.Jumps++;
            Produce();
            return (residency.MeshIrradiance.Era != era);
        }, reason: Reason);

        var started = residency.MeshIrradiance.CameraSampleReach;

        Assert.NotEqual(expected: reach, actual: started);
        Assert.True(condition: residency.VolumeLight.RowsOf(index: 0).IsEmpty, userMessage: Reason());
        residency.Exposures.LightOf(rows: rows, view: 0);
        Assert.True(condition: (rows.All(predicate: static row => (row == Vector4.Zero)) || residency.Exposures.Describe()[0].Contains(value: "camera=camera-trace", comparisonType: StringComparison.Ordinal)), userMessage: Reason());

        // The lighting stands from here: the new era's first relight makes a table of its own, which the views bind once
        // the old one is unbound, and the old one is never bound again. The old one stays bound until the probe service
        // retires it at that relight's take (SdfMeshProbeGpuWork) and a preparation unbinds it; until then the era's
        // start has ended the publication, so the views read no volume through it.
        var unbound = false;

        residency.Until(step: () => {
            Produce();
            var bound = residency.Tables!.MeshIrradianceTable;

            if (ReferenceEquals(objA: bound, objB: ended)) {
                Assert.False(condition: unbound, userMessage: Reason());
                Assert.False(condition: residency.MeshIrradianceParameters.Enabled, userMessage: Reason());
                return false;
            }
            unbound = true;
            return (bound is not null);
        }, reason: Reason);
        // The device's camera sample of the new era lands under the reach the era started, which nothing has moved since.
        residency.Until(step: () => {
            Produce();
            return !residency.VolumeLight.RowsOf(index: 0).IsEmpty;
        }, reason: Reason);
        Assert.Equal(expected: started, actual: residency.MeshIrradiance.CameraSampleReach);
        device.WaitIdle();
    }

    // A white unit sphere seen from 5 m, a point light beside it, and a bounded medium between them whose centre the
    // device's camera sample reads; indirect light at the high tier, lit by the lights alone. The light casts shadows, so
    // the volume traces it (SdfLight.IsTraced) and each step of its weight is a lighting change the volume relights under.
    private static SdfFrame Scene() {
        var lights = new SdfLights();

        lights.Set(index: 0, light: new SdfLight(Color: Vector3.One, Direction: new Vector3(x: 2f, y: 2f, z: -2f), Kind: SdfLightKind.Point, Param: 40f, Shadows: true, Weight: SdfPhotometry.PositionalWeight(candela: 2000f)));
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        var gains = new SdfIndirectGains(Emission: 0f, Feedback: 1f, Lights: 1f, Screens: 0f, Sky: 0f);

        return SdfTestFrames.Of(program: SdfTestFrames.UnitSphere(), extent: Extent) with {
            IndirectGains = gains,
            IndirectSources = gains.Sources,
            IndirectTier = SdfIndirectTier.High,
            Lights = lights,
            Volumes = [new SdfVolume(
                Axis: 1f,
                DynamicSlot: SdfProgram.NoDynamicTransformSlot,
                Extinction: 0.5f,
                HalfExtent: new Vector3(value: 0.5f),
                Intensity: 1f,
                Kind: SdfVolumeKind.Flow,
                Position: new Vector3(x: 0f, y: 0f, z: -2.5f),
                Ramp: [new SdfDensityStop(Color: Vector3.One, Density: 0.5f)],
                Rotation: Quaternion.Identity,
                Seed: 1u,
                Speed: 1f,
                Steps: 16,
                Width: 0.5f
            )],
        };
    }

    // The scene, its light's weight stepped once per jump the law asks for, so each capture after a jump is a lighting
    // change the volume relights under.
    private sealed class Relit(SdfFrame frame) : ISdfFrameSource {
        public int Jumps;

        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
            var lights = new SdfLights();

            lights.Set(index: 0, light: frame.Lights.Records[0] with { Weight = (frame.Lights.Records[0].Weight * (1f + (0.1f * Jumps))) });
            lights.Count = 1;
            lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);
            return (frame with { Lights = lights });
        }
    }
}
