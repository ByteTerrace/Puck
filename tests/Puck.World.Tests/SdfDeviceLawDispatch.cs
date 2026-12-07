using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Shaders;

namespace Puck.World.Tests;

internal static class SdfDeviceLawDispatch {
    public static IGpuStorageBuffer Upload<T>(GpuDeviceServices services, ReadOnlySpan<T> data) where T : unmanaged {
        var buffer = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: (ulong)(data.Length * Marshal.SizeOf<T>()), usage: GpuBufferUsage.Storage);

        buffer.Write<T>(data: data);
        return buffer;
    }
    // Dispatches a law kernel's `groups` groups and waits for it: its group 3 binds `buffers` in order, read-only or
    // read-write, at every binding but the results image's, which `image` names with its height (its width is `groups`).
    // Returns the image's texels, or none without an image.
    public static Vector4[] Dispatch(GpuDeviceServices services, string kernel, string extension, uint groups,
        (IGpuBuffer Buffer, uint Stride, bool Writes)[] buffers, (uint Binding, uint Height)? image) {
        var bindings = new List<GpuGroupBinding>();
        var at = 0u;

        foreach (var (_, _, writes) in buffers) {
            if (at == image?.Binding) { bindings.Add(item: new GpuGroupBinding(binding: at++, kind: GpuBindingKind.StorageImage)); }
            bindings.Add(item: new GpuGroupBinding(binding: at++, kind: (writes ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer)));
        }
        if (at == image?.Binding) { bindings.Add(item: new GpuGroupBinding(binding: at, kind: GpuBindingKind.StorageImage)); }

        var description = new GpuComputePipelineDescription(Bindings: [], Name: kernel, PushConstantBinding: null,
            Layout: new GpuPipelineLayoutDescription(groups: [new GpuGroupLayoutDescription(ordinal: 3, bindings: [.. bindings])], pushesIndex: false, stages: GpuShaderStage.Compute));
        using var module = services.ShaderModuleFactory.Create(stage: GpuShaderStage.Compute,
            bytecode: File.ReadAllBytes(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Assets", path3: "Shaders", path4: (kernel + extension))));
        using var pipeline = services.PipelineFactory.Create(computeShaderModule: module, description: description, name: default);
        using var output = ((image is { } results) ? services.ImageFactory.Create(format: GpuPixelFormat.R32G32B32A32Float, height: results.Height, name: default,
            usage: GpuImageUsage.Storage, width: groups) : null);
        using var readback = services.SurfaceTransferFactory.CreateReadback();
        using var commands = services.CommandPoolFactory.Create(name: default);
        var pool = services.Bindings.CreatePool(name: default, sizes: GpuDescriptorPoolSizes.ForGroups(groups: description.Layout!.Groups));

        try {
            var set = services.Bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[3], name: default, poolHandle: pool);

            foreach (var binding in bindings) {
                if (binding.Kind == GpuBindingKind.StorageImage) {
                    services.Bindings.WriteStorageImage(arrayElement: 0, binding: binding.Binding, descriptorSetHandle: set, imageViewHandle: output!.ImageViewHandle);
                    continue;
                }

                var (buffer, stride, _) = buffers[(int)(binding.Binding - (((image is { } named) && (binding.Binding > named.Binding)) ? 1u : 0u))];

                services.Bindings.WriteBuffer(binding: binding.Binding, bufferHandle: buffer.BufferHandle, bufferSize: buffer.SizeBytes,
                    descriptorSetHandle: set, elementStride: stride, kind: binding.Kind);
            }

            var recorder = services.Recorder;
            var command = commands.CommandBufferHandle;

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            if (output is not null) {
                recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: output.ImageHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, oldLayout: GpuImageLayout.Undefined,
                    destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader, newLayout: GpuImageLayout.General);
            }
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: pipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: 3, pipelineLayoutHandle: pipeline.LayoutHandle);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: groups, groupCountY: 1, groupCountZ: 1);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            services.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);
            if (output is null) { return []; }

            var result = readback.Read(format: GpuPixelFormat.R32G32B32A32Float, height: image!.Value.Height, width: groups,
                sourceImageHandle: output.ImageHandle, sourceLayout: GpuImageLayout.General);

            return MemoryMarshal.Cast<byte, Vector4>(span: result.Span).ToArray();
        } finally {
            services.Bindings.DestroyPool(poolHandle: pool);
        }
    }
}
