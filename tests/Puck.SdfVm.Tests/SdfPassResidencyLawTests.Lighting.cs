using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassResidencyLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_MeasuredLighting")]
    private static extern SdfMeshIrradiance Measured(SdfWorldResidency world);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_demand")]
    private static extern ref SdfDisplayDemand LightDemand(SdfMeshIrradiance volume);

    [Fact]
    public void AFollowersCameraAndCutsReachTheProducerEvenWithAnUnusedPaletteEntry() {
        var gpu = new UploadModelGpu(clock: VirtualClock.ForDevice());
        using var retirement = new SdfTestRetirement(gpu);
        var pipelines = SdfTestPipelines.Cache(regionCopy: UploadModelGpu.RegionCopyBytecode);
        var context = SdfTestFrames.Context(device: gpu, extent: Extent);
        var frame = DrawnFrame();
        var builder = new SdfProgramBuilder();
        builder.Sphere(material: builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One)), radius: 1f);
        builder.AddMaterial(new SdfMaterial(Albedo: Vector3.UnitY));
        var eye = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: Vector3.UnitX * 4f,
            target: Vector3.Zero, viewportHeight: Extent, viewportWidth: Extent);
        var other = frame with { Program = builder.Build(), Views = [frame.Views[0] with { Camera = eye }] };
        using var library = new SdfMeshLibrary(account: SdfTestMemory.TraceAccount());
        SdfWorldResidency World(string name, Func<SdfFrame> read, SdfMeshLibrary? meshes = null) => new(
            frameSource: new CapturingFrameSource(read), height: Extent, kernels: SdfTestPipelines.Kernels(),
            meshLibrary: meshes, name: name, pipelines: pipelines, width: Extent);
        using var jobs = new JobPool(workers: new JobWorkers(requested: 1));
        using var source = World("source", () => frame, library);
        using var reader = World("reader", () => other);
        var volume = source.MeshIrradiance;

        volume.Jobs = jobs;
        // No background unit can start after the pacer's deadline. Make the follower arrive
        // while the producer's first volume is still queued, even on an idle machine.
        jobs.BeginPacerWait(deadline: WaitDeadline.At(timestamp: 0));
        try {
            source.ProduceFirstFrame(in context);
            reader.ProduceFirstFrame(in context);
            Assert.Same(volume, Measured(reader));
            source.ProduceFrame(in context);
            Assert.True(volume.HostWorking);
            Assert.True(volume.SettlingNow.HasFlag(SdfMeshSettling.VolumeAllocation));
        } finally {
            jobs.EndFrameLoop();
        }
        // Staging installs the prepared volume and only then records its observers.
        TestLiveness.Until(reason: volume.Describe, step: () => {
            if (volume.HostWorking) { return false; }
            source.ProduceFrame(in context);
            return !volume.SettlingNow.HasFlag(SdfMeshSettling.VolumeAllocation);
        });
        var demand = LightDemand(volume);
        Assert.Equal(2, demand.RenderedCount);
        Assert.Equal(eye, demand.Observers[1].Camera);
        Assert.Equal(0, demand.Observers[1].View);
        other = other with { Views = [other.Views[0] with { CutRevision = 43 }] };
        reader.ProduceFrame(in context);
        source.ProduceFrame(in context);
        Assert.Equal(43, LightDemand(volume).Observers[1].CutRevision);
        reader.Dispose();
        source.ProduceFrame(in context);
        Assert.Equal(1, LightDemand(volume).RenderedCount);
    }

    [Fact]
    public void EqualCasterAndLightInputsUseOneProducerUntilAnInputOrTheProducerChanges() {
        var gpu = new UploadModelGpu(clock: VirtualClock.ForDevice());
        using var retirement = new SdfTestRetirement(gpu);
        var pipelines = SdfTestPipelines.Cache(regionCopy: UploadModelGpu.RegionCopyBytecode);
        var context = SdfTestFrames.Context(device: gpu, extent: Extent);
        var frame = DrawnFrame();
        var other = frame with { };
        SdfWorldResidency World(string name, Func<SdfFrame> read) => new(
            frameSource: new CapturingFrameSource(read), height: Extent, kernels: SdfTestPipelines.Kernels(),
            name: name, pipelines: pipelines, width: Extent);
        using var source = World("source", () => frame);
        using var reader = World("reader", () => other);
        source.ProduceFirstFrame(in context);
        reader.ProduceFirstFrame(in context);
        Assert.Same(source.MeshIrradiance, Measured(reader));
        Assert.Equal(0L, reader.Tables!.Lighting.Bytes);
        Assert.Same(source.Tables!.MeshIrradianceTable, reader.Tables.MeshIrradianceTable);
        other = frame with { IndirectSources = SdfIndirectSources.Emission };
        reader.ProduceFrame(in context);
        Assert.Same(reader.MeshIrradiance, Measured(reader));
        Assert.True(reader.Tables.Lighting.Bytes > 0);
        other = frame with { };
        reader.ProduceFrame(in context);
        Assert.Same(source.MeshIrradiance, Measured(reader));
        source.Dispose();
        reader.ProduceFrame(in context);
        Assert.Same(reader.MeshIrradiance, Measured(reader));
    }
}
