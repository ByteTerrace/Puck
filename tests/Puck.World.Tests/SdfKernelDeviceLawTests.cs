using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Every deployed SDF compute kernel the adapter supports must create a pipeline with
/// its actual pass interface. A gallery walk alone leaves some on-demand variants unbuilt.</summary>
[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SdfKernelDeviceLawTests {
    [Fact]
    public void VulkanBuildsEverySupportedComputePipeline() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfKernelDeviceLawTests));
        Verify(device, ShaderTarget.Spirv);
    }

    [Fact]
    public void DirectXBuildsEverySupportedComputePipeline() {
        using var device = DirectXTestDevices.Hardware();
        Verify(device, ShaderTarget.Dxil);
    }

    private static void Verify(IGpuDeviceContext device, ShaderTarget target) {
        var kernels = SdfKernelSet.Load(target: target);
        var built = 0;

        foreach (var kernel in SdfKernelSet.Kernels) {
            if (!SdfWorldPipelines.Runs(device: device, kernel: kernel)) {
                Console.Error.WriteLine($"{target} omits {kernel} on an adapter without {SdfKernelSet.RequiresOf(kernel)}.");
                continue;
            }

            using var module = device.Services.ShaderModuleFactory.Create(bytecode: kernels[kernel], stage: GpuShaderStage.Compute);
            using var pipeline = device.Services.PipelineFactory.Create(
                computeShaderModule: module,
                description: SdfKernelSet.PipelineOf(kernel: kernel),
                name: new GpuObjectName(index: GpuObjectName.NoIndex, owner: nameof(SdfKernelDeviceLawTests), part: SdfKernelSet.StemOf(kernel))
            );
            Assert.NotNull(pipeline);
            built++;
        }

        Assert.True(built > 0);
        Console.Error.WriteLine($"{target} built {built} of {SdfKernelSet.Kernels.Count} SDF compute pipelines.");

        // Raster owns an additional compute kernel outside SdfKernelSet. Build it against the real
        // visibility interface along with each graphics variant that consumes its draw commands.
        var mesh = new SdfMeshRasterPass(pipelines: new GpuPassPipelineCache(), target: target);
        var ledger = new GpuWorkLedger(framesInFlight: 2, name: "gpu.sdf-kernel-device");
        using var selection = GpuPassPipelineCache.Build(device: device, key: mesh.OcclusionKey, ledger: ledger);
        Assert.NotNull(selection.Compute);
        foreach (var key in new[] {
            mesh.Key, mesh.SolidKey, mesh.GlassKey,
            mesh.ShadowKey, mesh.ShadowEntryKey, mesh.ShadowExitKey, mesh.ShadowGlassKey,
        }) {
            using var raster = GpuPassPipelineCache.Build(device: device, key: key, ledger: ledger);
            Assert.NotNull(raster.Graphics);
        }
        Console.Error.WriteLine($"{target} built mesh occlusion and seven raster pipelines.");
    }
}
