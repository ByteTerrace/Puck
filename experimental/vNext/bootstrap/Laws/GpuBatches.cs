using System.Runtime.InteropServices;
using Puck.Formats;

namespace Puck.Laws;

// Runs multiple shader programs on a Vulkan device in one submission; each instance covers one pixel across
// three render targets (unsigned integer, signed integer, and float32).
public static unsafe partial class GpuLaws {
    // One stage pair, its push constants, and 64 bytes per instance (program index at 0, operands at 16, 32, and 48).
    internal sealed record Batch(byte[] Vertex, byte[] Fragment, byte[] Push, byte[] Instances);

    // Instance vertex stride and render-target texel size, in bytes.
    internal const int Stride = 64, Texel = 16;

    // Returns per-batch pixel buffers for the three render targets in instance order, plus the device name.
    internal static (byte[][][] Pixels, string Device, ulong[]? Computed) Values(IReadOnlyList<Batch> batches, int columns, int rows, bool checkKernels = false) {
        uint[] formats = [107, 108, 109];       // R32G32B32A32_UINT, _SINT, _SFLOAT: mandatory color attachments (Vulkan "Required Format Support")
        var (width, height) = (columns, rows * batches.Count);
        using var gpu = Gpu.Open();
        if (!gpu.Int64Shaders && batches.Any(b => new[] { b.Vertex, b.Fragment }.Any(shader => BitConverter.ToUInt32(shader, 28) == 0x00020011)))
            throw new LawFailure("not run: this device lacks shaderInt64 for 64-bit arithmetic");
        var dev = gpu.Device;

        ulong Buffer(int size, uint usage, out ulong memory) {
            var bci = gpu.Alloc<BufferInfo>();
            (bci->SType, bci->Size, bci->Usage) = (12, (ulong)size, usage);
            ulong buffer;
            Gpu.Check(((delegate* unmanaged<nint, BufferInfo*, nint, ulong*, int>)gpu.D("vkCreateBuffer"))(dev, bci, 0, &buffer), "vkCreateBuffer");
            gpu.Destroy("vkDestroyBuffer", buffer);
            var req = gpu.Alloc<MemoryRequirements>();
            ((delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)gpu.D("vkGetBufferMemoryRequirements"))(dev, buffer, req);
            memory = Allocate(gpu, req->Size, gpu.MemoryType(req->TypeBits, 2 | 4));  // HOST_VISIBLE | HOST_COHERENT needs no explicit flush or invalidate
            Gpu.Check(((delegate* unmanaged<nint, ulong, ulong, ulong, int>)gpu.D("vkBindBufferMemory"))(dev, buffer, memory, 0), "vkBindBufferMemory");
            return buffer;
        }
        void Mapped(ulong memory, int size, Action<nint> use) {
            void* at;
            Gpu.Check(((delegate* unmanaged<nint, ulong, ulong, ulong, uint, void**, int>)gpu.D("vkMapMemory"))(dev, memory, 0, (ulong)size, 0, &at), "vkMapMemory");
            use((nint)at);
            ((delegate* unmanaged<nint, ulong, void>)gpu.D("vkUnmapMemory"))(dev, memory);
        }

        ulong[]? computed = null;
        if (checkKernels) {
            const int bytes = ResultBytes;
            var results = Buffer(bytes, 0x20, out var memory);
            Mapped(memory, bytes, at => new Span<byte>((void*)at, bytes).Fill(0xA5));
            ComputeValues(gpu, results);
            Mapped(memory, bytes, at => computed = new ReadOnlySpan<ulong>((void*)at, bytes / sizeof(ulong)).ToArray());

            // Send the actual Night Shift kernel the snapshot layout the compiler gave it.
            var (module, pass, fields, expected) = Light();
            var present = Buffer(fields.Length, 0x20, out var snapshot);
            Mapped(snapshot, fields.Length, at => fields.CopyTo(new Span<byte>((void*)at, fields.Length)));
            Mapped(memory, bytes, at => new Span<byte>((void*)at, bytes).Fill(0xA5));
            ComputeValues(gpu, results, present, module, pass);
            Mapped(memory, bytes, at => {
                var actual = new ReadOnlySpan<uint>((void*)at, expected.Length + FramePass.Group);
                for (var i = 0; i < actual.Length; i++)
                    Assert.Equal(i < expected.Length ? expected[i] : 0xA5A5A5A5u, actual[i], $"Night Shift light at tile {i} including tail sentinel");
            });
        }

        var starts = new int[batches.Count + 1];
        for (var i = 0; i < batches.Count; i++) starts[i + 1] = starts[i] + batches[i].Instances.Length;
        var instances = Buffer(starts[^1], 0x80, out var instanceMemory);       // VK_BUFFER_USAGE_VERTEX_BUFFER_BIT
        Mapped(instanceMemory, starts[^1], at => {
            for (var i = 0; i < batches.Count; i++) Marshal.Copy(batches[i].Instances, 0, at + starts[i], batches[i].Instances.Length);
        });
        var plane = width * height * Texel;
        var readback = Buffer(plane * formats.Length, 0x2, out var readbackMemory);  // VK_BUFFER_USAGE_TRANSFER_DST_BIT

        var images = new ulong[formats.Length];
        var views = new ulong[formats.Length];
        for (var i = 0; i < formats.Length; i++) {
            var ici = gpu.Alloc<ImageInfo>();
            *ici = new ImageInfo { SType = 14, ImageType = 1, Format = formats[i], Width = (uint)width, Height = (uint)height, Depth = 1, MipLevels = 1, ArrayLayers = 1, Samples = 1, Usage = 0x10 | 0x1 };
            ulong image;
            Gpu.Check(((delegate* unmanaged<nint, ImageInfo*, nint, ulong*, int>)gpu.D("vkCreateImage"))(dev, ici, 0, &image), "vkCreateImage");
            gpu.Destroy("vkDestroyImage", image);
            var req = gpu.Alloc<MemoryRequirements>();
            ((delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)gpu.D("vkGetImageMemoryRequirements"))(dev, image, req);
            Gpu.Check(((delegate* unmanaged<nint, ulong, ulong, ulong, int>)gpu.D("vkBindImageMemory"))(dev, image, Allocate(gpu, req->Size, gpu.MemoryType(req->TypeBits, 1)), 0), "vkBindImageMemory");
            var vci = gpu.Alloc<ViewInfo>();
            *vci = new ViewInfo { SType = 15, Image = image, ViewType = 1, Format = formats[i], Aspect = 1, LevelCount = 1, LayerCount = 1 };
            ulong view;
            Gpu.Check(((delegate* unmanaged<nint, ViewInfo*, nint, ulong*, int>)gpu.D("vkCreateImageView"))(dev, vci, 0, &view), "vkCreateImageView");
            gpu.Destroy("vkDestroyImageView", view);
            (images[i], views[i]) = (image, view);
        }

        var range = gpu.Alloc<PushRange>();
        (range->Stages, range->Size) = (0x1 | 0x10, 128);
        var layout = Layout(gpu, range);
        var pipelines = new ulong[batches.Count];
        for (var i = 0; i < batches.Count; i++) {
            pipelines[i] = Pipeline(gpu, batches[i], formats, layout, new Viewport { Y = i * rows, Width = columns, Height = rows, MaxDepth = 1 });
        }

        var cmd = Begin(gpu, out var pool);
        var barrier = (delegate* unmanaged<nint, Dependency*, void>)gpu.D("vkCmdPipelineBarrier2");
        var colors = (AttachmentInfo*)gpu.Alloc(formats.Length * sizeof(AttachmentInfo));
        for (var i = 0; i < formats.Length; i++) {
            ImageBarrier(gpu, barrier, cmd, images[i], 0, 0, 0x400, 0x100, 0, ColorAttachmentOptimal);
            colors[i] = new AttachmentInfo { SType = 1000044001, View = views[i], Layout = ColorAttachmentOptimal, LoadOp = 1, StoreOp = 0 };
        }
        var ri = gpu.Alloc<RenderingInfo>();
        *ri = new RenderingInfo { SType = 1000044000, Area = new Rect { Width = (uint)width, Height = (uint)height }, LayerCount = 1, ColorCount = (uint)formats.Length, Colors = colors };
        ((delegate* unmanaged<nint, RenderingInfo*, void>)gpu.D("vkCmdBeginRendering"))(cmd, ri);
        for (var i = 0; i < batches.Count; i++) {
            ((delegate* unmanaged<nint, uint, ulong, void>)gpu.D("vkCmdBindPipeline"))(cmd, 0, pipelines[i]);
            fixed (byte* push = batches[i].Push) {
                ((delegate* unmanaged<nint, ulong, uint, uint, uint, void*, void>)gpu.D("vkCmdPushConstants"))(cmd, layout, 0x1 | 0x10, 0, (uint)batches[i].Push.Length, push);
            }
            var (buffer, offset) = (instances, (ulong)starts[i]);
            ((delegate* unmanaged<nint, uint, uint, ulong*, ulong*, void>)gpu.D("vkCmdBindVertexBuffers"))(cmd, 0, 1, &buffer, &offset);
            ((delegate* unmanaged<nint, uint, uint, uint, uint, void>)gpu.D("vkCmdDraw"))(cmd, 3, (uint)(batches[i].Instances.Length / Stride), 0, 0);
        }
        ((delegate* unmanaged<nint, void>)gpu.D("vkCmdEndRendering"))(cmd);
        for (var i = 0; i < formats.Length; i++) {
            ImageBarrier(gpu, barrier, cmd, images[i], 0x400, 0x100, 0x100000000UL, 0x800, ColorAttachmentOptimal, TransferSrcOptimal);
            var copy = gpu.Alloc<BufferImageCopy>();
            *copy = new BufferImageCopy { Offset = (ulong)(i * plane), Aspect = 1, LayerCount = 1, Width = (uint)width, Height = (uint)height, Depth = 1 };
            ((delegate* unmanaged<nint, ulong, uint, ulong, uint, BufferImageCopy*, void>)gpu.D("vkCmdCopyImageToBuffer"))(cmd, images[i], TransferSrcOptimal, readback, 1, copy);
        }
        var host = gpu.Alloc<MemoryBarrier2>();
        *host = new MemoryBarrier2 { SType = 1000314000, SrcStage = 0x100000000UL, SrcAccess = 0x1000, DstStage = 0x4000, DstAccess = 0x2000 };
        var dep = gpu.Alloc<Dependency>();
        *dep = new Dependency { SType = 1000314003, MemoryCount = 1, Memory = host };
        barrier(cmd, dep);
        Submit(gpu, cmd, pool);

        var pixels = batches.Select(_ => formats.Select(_ => new byte[columns * rows * Texel]).ToArray()).ToArray();
        Mapped(readbackMemory, plane * formats.Length, at => {
            for (var b = 0; b < batches.Count; b++) {
                for (var i = 0; i < formats.Length; i++) {
                    Marshal.Copy(at + (i * plane) + (b * columns * rows * Texel), pixels[b][i], 0, pixels[b][i].Length);
                }
            }
        });
        return (pixels, gpu.DeviceName, computed);
    }

    static ulong Pipeline(Gpu gpu, Batch batch, uint[] formats, ulong layout, Viewport place) {
        var stages = (StageInfo*)gpu.Alloc(2 * sizeof(StageInfo));
        stages[0] = new StageInfo { SType = 18, Stage = 0x1, Module = gpu.ShaderModule(batch.Vertex), Name = gpu.Utf8("main") };
        stages[1] = new StageInfo { SType = 18, Stage = 0x10, Module = gpu.ShaderModule(batch.Fragment), Name = gpu.Utf8("main") };
        var colors = (uint*)gpu.Alloc(formats.Length * sizeof(uint));
        var attachments = (BlendAttachment*)gpu.Alloc(formats.Length * sizeof(BlendAttachment));
        for (var i = 0; i < formats.Length; i++) (colors[i], attachments[i].WriteMask) = (formats[i], 0xF);
        var rendering = gpu.Alloc<RenderingPipelineInfo>();
        *rendering = new RenderingPipelineInfo { SType = 1000044002, ColorCount = (uint)formats.Length, ColorFormats = colors };
        var binding = (uint*)gpu.Alloc(12);                     // VkVertexInputBindingDescription: binding, stride, VK_VERTEX_INPUT_RATE_INSTANCE
        (binding[1], binding[2]) = (Stride, 1);
        var attributes = (uint*)gpu.Alloc(4 * 16);              // VkVertexInputAttributeDescription: location, binding, format, offset
        foreach (var (location, format) in new uint[] { 98, 107, 107, 108 }.Select((f, i) => (i, f))) {  // R32_UINT, 2x R32G32B32A32_UINT, R32G32B32A32_SINT
            (attributes[4 * location], attributes[(4 * location) + 2], attributes[(4 * location) + 3]) = ((uint)location, format, (uint)(16 * location));
        }
        var input = gpu.Alloc<StateInfo>();
        *input = new StateInfo { SType = 19, BindingCount = 1, Bindings = binding, AttributeCount = 4, Attributes = attributes };
        var assembly = gpu.Alloc<AssemblyInfo>();
        *assembly = new AssemblyInfo { SType = 20, Topology = 3 };  // VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST
        var viewport = gpu.Alloc<Viewport>();
        *viewport = place;
        var scissor = gpu.Alloc<Rect>();
        *scissor = new Rect { Y = (int)place.Y, Width = (uint)place.Width, Height = (uint)place.Height };
        var viewports = gpu.Alloc<ViewportInfo>();
        *viewports = new ViewportInfo { SType = 22, ViewportCount = 1, Viewports = viewport, ScissorCount = 1, Scissors = scissor };
        var raster = gpu.Alloc<RasterInfo>();
        *raster = new RasterInfo { SType = 23, LineWidth = 1 };
        var multisample = gpu.Alloc<MultisampleInfo>();
        *multisample = new MultisampleInfo { SType = 24, Samples = 1 };
        var blend = gpu.Alloc<BlendInfo>();
        *blend = new BlendInfo { SType = 26, AttachmentCount = (uint)formats.Length, Attachments = attachments };
        var gci = gpu.Alloc<GraphicsInfo>();
        *gci = new GraphicsInfo {
            SType = 28, Next = rendering, StageCount = 2, Stages = stages, VertexInput = input, Assembly = assembly, Viewport = viewports, Raster = raster, Multisample = multisample, Blend = blend, Layout = layout,
        };
        ulong pipeline;
        Gpu.Check(((delegate* unmanaged<nint, ulong, uint, GraphicsInfo*, nint, ulong*, int>)gpu.D("vkCreateGraphicsPipelines"))(gpu.Device, 0, 1, gci, 0, &pipeline), "vkCreateGraphicsPipelines");
        gpu.Destroy("vkDestroyPipeline", pipeline);
        return pipeline;
    }
}
