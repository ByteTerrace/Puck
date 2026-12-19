using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The emitted shaders run on the device (P2's radv obligation): shape.pir's two stages draw the slice's triangle
/// into an offscreen R8G8B8A8_UNORM image through dynamic rendering, and the readback holds the clear colour outside
/// the shape and the push block's colour at its centre; control.pir's compute entry builds and dispatches. Where the
/// device reports pipeline statistics, no pipeline spills or uses scratch (spec/frame.md §2, FRM02).
/// </summary>
public static unsafe partial class GpuLaws {
    const int Size = 64;
    const uint Rgba8Unorm = 37, ColorAttachmentOptimal = 2, TransferSrcOptimal = 6;
    static readonly float[] Clear = [0.05f, 0.05f, 0.08f, 1f];

    /// <summary>The push block of spec/vectors/layout/push-draw: at, size, colour.</summary>
    static readonly float[] Push = [0.25f, -0.25f, 0.5f, 0f, 1f, 0.6f, 0.1f, 1f];

    [Law("gpu/draw-readback", Alone = true)]
    public static void DrawReadback() {
        var (pixels, device) = Draw(SpirVLaws.Shader("shape", "draw_fragment"));
        static byte[] Unorm(ReadOnlySpan<float> c) => [.. c.ToArray().Select(v => (byte)Math.Round(v * 255))];
        void Near(byte[] want, int x, int y, string what) {
            var got = Pixel(pixels, x, y);
            Assert.True(want.Zip(got).All(p => Math.Abs(p.First - p.Second) <= 1),
                $"{what} on {device}: expected {Convert.ToHexString(want)}, got {Convert.ToHexString(got)} (within 1 per channel)");
        }
        // the triangle's corners are at + size * (-0.5, -0.5), (0, 0.5), (0.5, -0.5): (0, -0.5), (0.25, 0), (0.5, -0.5)
        // in normalised device coordinates; its centroid (0.25, -1/3) is pixel (40, 21) of 64
        Near(Unorm(Push.AsSpan(4, 4)), 40, 21, "the shape's colour at its centre");
        Near(Unorm(Clear), 4, 4, "the clear colour at a corner");
        Near(Unorm(Clear), 40, 40, "the clear colour below the shape");
    }

    [Law("gpu/stripes-readback", Alone = true)]
    public static void StripesReadback() {
        var fragment = SpirVLaws.Shader("stripes", "stripes");
        SpirVLaws.Validate(fragment);
        var (pixels, device) = Draw(fragment);
        // @stripe adds 1, 2, 6, 10. The step advances by 1 in the first arm and by 2 in the second.
        // Blue comes from a second call starting at 8 on both sides. Alpha overwrites the copied blue lane.
        Assert.Bytes([5, 3, 27, 255], Pixel(pixels, 39, 21), $"early exit on {device}");
        Assert.Bytes([21, 7, 27, 255], Pixel(pixels, 40, 21), $"bound reached on {device}");
    }

    static byte[] Pixel(byte[] pixels, int x, int y) => pixels[((y * Size + x) * 4)..((y * Size + x) * 4 + 4)];

    /// <summary>The shape's triangle drawn with a fragment and the push block given (the shape's own when not), read back.</summary>
    internal static (byte[] Pixels, string Device) Draw(byte[] fragment, float[]? push = null) {
        _ = Gpu.Driver.Value;
        return Drawn(fragment, push);
    }

    internal static (byte[] Pixels, string Device) Drawn(byte[] fragment, float[]? push = null) {
        var vertex = SpirVLaws.Shader("shape", "draw_vertex");
        using var gpu = Gpu.Open();
        var dev = gpu.Device;

        // the colour target and the buffer it is copied into
        var ici = gpu.Alloc<ImageInfo>();
        ici->SType = 14;
        ici->ImageType = 1;
        ici->Format = Rgba8Unorm;
        ici->Width = Size;
        ici->Height = Size;
        ici->Depth = 1;
        ici->MipLevels = 1;
        ici->ArrayLayers = 1;
        ici->Samples = 1;
        ici->Usage = 0x10 | 0x1;                // COLOR_ATTACHMENT | TRANSFER_SRC
        ulong image;
        Gpu.Check(((delegate* unmanaged<nint, ImageInfo*, nint, ulong*, int>)gpu.D("vkCreateImage"))(dev, ici, 0, &image), "vkCreateImage");
        gpu.Destroy("vkDestroyImage", image);
        var req = gpu.Alloc<MemoryRequirements>();
        ((delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)gpu.D("vkGetImageMemoryRequirements"))(dev, image, req);
        var imageMemory = Allocate(gpu, req->Size, gpu.MemoryType(req->TypeBits, 1));
        Gpu.Check(((delegate* unmanaged<nint, ulong, ulong, ulong, int>)gpu.D("vkBindImageMemory"))(dev, image, imageMemory, 0), "vkBindImageMemory");
        var vci = gpu.Alloc<ViewInfo>();
        vci->SType = 15;
        vci->Image = image;
        vci->ViewType = 1;
        vci->Format = Rgba8Unorm;
        vci->Aspect = 1;
        vci->LevelCount = 1;
        vci->LayerCount = 1;
        ulong view;
        Gpu.Check(((delegate* unmanaged<nint, ViewInfo*, nint, ulong*, int>)gpu.D("vkCreateImageView"))(dev, vci, 0, &view), "vkCreateImageView");
        gpu.Destroy("vkDestroyImageView", view);
        var bci = gpu.Alloc<BufferInfo>();
        bci->SType = 12;
        bci->Size = Size * Size * 4;
        bci->Usage = 0x2;                       // TRANSFER_DST
        ulong buffer;
        Gpu.Check(((delegate* unmanaged<nint, BufferInfo*, nint, ulong*, int>)gpu.D("vkCreateBuffer"))(dev, bci, 0, &buffer), "vkCreateBuffer");
        gpu.Destroy("vkDestroyBuffer", buffer);
        ((delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)gpu.D("vkGetBufferMemoryRequirements"))(dev, buffer, req);
        var bufferMemory = Allocate(gpu, req->Size, gpu.MemoryType(req->TypeBits, 2 | 4));
        Gpu.Check(((delegate* unmanaged<nint, ulong, ulong, ulong, int>)gpu.D("vkBindBufferMemory"))(dev, buffer, bufferMemory, 0), "vkBindBufferMemory");

        // the pipeline: the emitted stages, one 32-byte push range for both (spec/frame.md §3)
        var range = gpu.Alloc<PushRange>();
        range->Stages = 0x1 | 0x10;
        range->Size = 32;
        var layout = Layout(gpu, range);
        var stages = (StageInfo*)gpu.Alloc(2 * sizeof(StageInfo));
        stages[0] = new StageInfo { SType = 18, Stage = 0x1, Module = gpu.ShaderModule(vertex), Name = gpu.Utf8("main") };
        stages[1] = new StageInfo { SType = 18, Stage = 0x10, Module = gpu.ShaderModule(fragment), Name = gpu.Utf8("main") };
        var rendering = gpu.Alloc<RenderingPipelineInfo>();
        rendering->SType = 1000044002;
        rendering->ColorCount = 1;
        var format = gpu.Alloc<uint>();
        *format = Rgba8Unorm;
        rendering->ColorFormats = format;
        var vertexInput = gpu.Alloc<StateInfo>();
        vertexInput->SType = 19;
        var assembly = gpu.Alloc<AssemblyInfo>();
        assembly->SType = 20;
        assembly->Topology = 3;                 // TRIANGLE_LIST
        var viewport = gpu.Alloc<Viewport>();
        *viewport = new Viewport { Width = Size, Height = Size, MaxDepth = 1 };
        var scissor = gpu.Alloc<Rect>();
        scissor->Width = Size;
        scissor->Height = Size;
        var viewportState = gpu.Alloc<ViewportInfo>();
        viewportState->SType = 22;
        viewportState->ViewportCount = 1;
        viewportState->Viewports = viewport;
        viewportState->ScissorCount = 1;
        viewportState->Scissors = scissor;
        var raster = gpu.Alloc<RasterInfo>();
        raster->SType = 23;
        raster->LineWidth = 1;
        var multisample = gpu.Alloc<MultisampleInfo>();
        multisample->SType = 24;
        multisample->Samples = 1;
        var attachment = gpu.Alloc<BlendAttachment>();
        attachment->WriteMask = 0xF;
        var blend = gpu.Alloc<BlendInfo>();
        blend->SType = 26;
        blend->AttachmentCount = 1;
        blend->Attachments = attachment;
        var gci = gpu.Alloc<GraphicsInfo>();
        gci->SType = 28;
        gci->Next = rendering;
        gci->Flags = gpu.Statistics ? 0x40u : 0;   // CAPTURE_STATISTICS
        gci->StageCount = 2;
        gci->Stages = stages;
        gci->VertexInput = vertexInput;
        gci->Assembly = assembly;
        gci->Viewport = viewportState;
        gci->Raster = raster;
        gci->Multisample = multisample;
        gci->Blend = blend;
        gci->Layout = layout;
        ulong pipeline;
        Gpu.Check(((delegate* unmanaged<nint, ulong, uint, GraphicsInfo*, nint, ulong*, int>)gpu.D("vkCreateGraphicsPipelines"))(dev, 0, 1, gci, 0, &pipeline), "vkCreateGraphicsPipelines");
        gpu.Destroy("vkDestroyPipeline", pipeline);
        NoSpills(gpu, pipeline, "the draw pipeline");

        // record: to colour attachment, clear and draw, to transfer source, copy out, make it visible to the host
        var cmd = Begin(gpu, out var pool);
        var barrier = (delegate* unmanaged<nint, Dependency*, void>)gpu.D("vkCmdPipelineBarrier2");
        ImageBarrier(gpu, barrier, cmd, image, 0, 0, 0x400, 0x100, 0, ColorAttachmentOptimal);
        var color = gpu.Alloc<AttachmentInfo>();
        color->SType = 1000044001;
        color->View = view;
        color->Layout = ColorAttachmentOptimal;
        color->LoadOp = 1;                      // CLEAR
        color->StoreOp = 0;                     // STORE
        for (var i = 0; i < 4; i++) {
            color->Clear[i] = Clear[i];
        }
        var ri = gpu.Alloc<RenderingInfo>();
        ri->SType = 1000044000;
        ri->Area.Width = Size;
        ri->Area.Height = Size;
        ri->LayerCount = 1;
        ri->ColorCount = 1;
        ri->Colors = color;
        ((delegate* unmanaged<nint, RenderingInfo*, void>)gpu.D("vkCmdBeginRendering"))(cmd, ri);
        ((delegate* unmanaged<nint, uint, ulong, void>)gpu.D("vkCmdBindPipeline"))(cmd, 0, pipeline);
        fixed (float* p = push ?? Push) {
            ((delegate* unmanaged<nint, ulong, uint, uint, uint, void*, void>)gpu.D("vkCmdPushConstants"))(cmd, layout, 0x1 | 0x10, 0, 32, p);
        }
        ((delegate* unmanaged<nint, uint, uint, uint, uint, void>)gpu.D("vkCmdDraw"))(cmd, 3, 1, 0, 0);
        ((delegate* unmanaged<nint, void>)gpu.D("vkCmdEndRendering"))(cmd);
        ImageBarrier(gpu, barrier, cmd, image, 0x400, 0x100, 0x100000000UL, 0x800, ColorAttachmentOptimal, TransferSrcOptimal);
        var copy = gpu.Alloc<BufferImageCopy>();
        copy->Aspect = 1;
        copy->LayerCount = 1;
        copy->Width = Size;
        copy->Height = Size;
        copy->Depth = 1;
        ((delegate* unmanaged<nint, ulong, uint, ulong, uint, BufferImageCopy*, void>)gpu.D("vkCmdCopyImageToBuffer"))(cmd, image, TransferSrcOptimal, buffer, 1, copy);
        var host = gpu.Alloc<MemoryBarrier2>();
        *host = new MemoryBarrier2 { SType = 1000314000, SrcStage = 0x100000000UL, SrcAccess = 0x1000, DstStage = 0x4000, DstAccess = 0x2000 };
        var dep = gpu.Alloc<Dependency>();
        dep->SType = 1000314003;
        dep->MemoryCount = 1;
        dep->Memory = host;
        barrier(cmd, dep);
        Submit(gpu, cmd, pool);

        // read the pixels back
        void* mapped;
        Gpu.Check(((delegate* unmanaged<nint, ulong, ulong, ulong, uint, void**, int>)gpu.D("vkMapMemory"))(dev, bufferMemory, 0, Size * Size * 4, 0, &mapped), "vkMapMemory");
        var pixels = new byte[Size * Size * 4];
        Marshal.Copy((nint)mapped, pixels, 0, pixels.Length);
        ((delegate* unmanaged<nint, ulong, void>)gpu.D("vkUnmapMemory"))(dev, bufferMemory);
        return (pixels, gpu.DeviceName);
    }

    [Law("gpu/compute-dispatch", Alone = true)]
    public static void ComputeDispatch() {
        _ = Gpu.Driver.Value;
        var fill = SpirVLaws.Shader("control", "fill");
        using var gpu = Gpu.Open();
        var dev = gpu.Device;
        var layout = Layout(gpu, null);
        var cci = gpu.Alloc<ComputeInfo>();
        cci->SType = 29;
        cci->Flags = gpu.Statistics ? 0x40u : 0;
        cci->Stage = new StageInfo { SType = 18, Stage = 0x20, Module = gpu.ShaderModule(fill), Name = gpu.Utf8("main") };
        cci->Layout = layout;
        ulong pipeline;
        Gpu.Check(((delegate* unmanaged<nint, ulong, uint, ComputeInfo*, nint, ulong*, int>)gpu.D("vkCreateComputePipelines"))(dev, 0, 1, cci, 0, &pipeline), "vkCreateComputePipelines");
        gpu.Destroy("vkDestroyPipeline", pipeline);
        NoSpills(gpu, pipeline, "the fill pipeline");
        var cmd = Begin(gpu, out var pool);
        ((delegate* unmanaged<nint, uint, ulong, void>)gpu.D("vkCmdBindPipeline"))(cmd, 1, pipeline);
        ((delegate* unmanaged<nint, uint, uint, uint, void>)gpu.D("vkCmdDispatch"))(cmd, 4, 1, 1);
        Submit(gpu, cmd, pool);
    }

    static void NoSpills(Gpu gpu, ulong pipeline, string what) {
        if (!gpu.Statistics) {
            return;
        }
        foreach (var (exec, stats) in gpu.PipelineStatistics(pipeline)) {
            foreach (var name in new[] { "Spilled SGPRs", "Spilled VGPRs", "Scratch size" }.Where(stats.ContainsKey)) {
                Assert.Equal(0UL, stats[name], $"{what}'s {exec} executable on {gpu.DeviceName}: {name} (FRM02)");
            }
        }
    }

    static ulong Allocate(Gpu gpu, ulong size, uint type) {
        var info = gpu.Alloc<AllocateInfo>();
        info->SType = 5;
        info->Size = size;
        info->Type = type;
        ulong memory;
        Gpu.Check(((delegate* unmanaged<nint, AllocateInfo*, nint, ulong*, int>)gpu.D("vkAllocateMemory"))(gpu.Device, info, 0, &memory), "vkAllocateMemory");
        gpu.Destroy("vkFreeMemory", memory);
        return memory;
    }

    static ulong Layout(Gpu gpu, PushRange* range) {
        var info = gpu.Alloc<LayoutInfo>();
        info->SType = 30;
        info->RangeCount = range is null ? 0u : 1u;
        info->Ranges = range;
        ulong layout;
        Gpu.Check(((delegate* unmanaged<nint, LayoutInfo*, nint, ulong*, int>)gpu.D("vkCreatePipelineLayout"))(gpu.Device, info, 0, &layout), "vkCreatePipelineLayout");
        gpu.Destroy("vkDestroyPipelineLayout", layout);
        return layout;
    }

    static nint Begin(Gpu gpu, out ulong pool) {
        var pci = gpu.Alloc<PoolInfo>();
        pci->SType = 39;
        pci->Family = gpu.Family;
        ulong p;
        Gpu.Check(((delegate* unmanaged<nint, PoolInfo*, nint, ulong*, int>)gpu.D("vkCreateCommandPool"))(gpu.Device, pci, 0, &p), "vkCreateCommandPool");
        pool = p;
        gpu.Destroy("vkDestroyCommandPool", p);
        var aci = gpu.Alloc<CommandAllocateInfo>();
        aci->SType = 40;
        aci->Pool = p;
        aci->Count = 1;
        nint cmd;
        Gpu.Check(((delegate* unmanaged<nint, CommandAllocateInfo*, nint*, int>)gpu.D("vkAllocateCommandBuffers"))(gpu.Device, aci, &cmd), "vkAllocateCommandBuffers");
        var bi = gpu.Alloc<BeginInfo>();
        bi->SType = 42;
        bi->Flags = 1;                          // ONE_TIME_SUBMIT
        Gpu.Check(((delegate* unmanaged<nint, BeginInfo*, int>)gpu.D("vkBeginCommandBuffer"))(cmd, bi), "vkBeginCommandBuffer");
        return cmd;
    }

    static void Submit(Gpu gpu, nint cmd, ulong pool) {
        Gpu.Check(((delegate* unmanaged<nint, int>)gpu.D("vkEndCommandBuffer"))(cmd), "vkEndCommandBuffer");
        var fi = gpu.Alloc<FenceInfo>();
        fi->SType = 8;
        ulong fence;
        Gpu.Check(((delegate* unmanaged<nint, FenceInfo*, nint, ulong*, int>)gpu.D("vkCreateFence"))(gpu.Device, fi, 0, &fence), "vkCreateFence");
        gpu.Destroy("vkDestroyFence", fence);
        var cmds = gpu.Alloc<nint>();
        *cmds = cmd;
        var si = gpu.Alloc<SubmitInfo>();
        si->SType = 4;
        si->CommandCount = 1;
        si->Commands = cmds;
        Gpu.Check(((delegate* unmanaged<nint, uint, SubmitInfo*, ulong, int>)gpu.D("vkQueueSubmit"))(gpu.Queue, 1, si, fence), "vkQueueSubmit");
        Gpu.Check(((delegate* unmanaged<nint, uint, ulong*, uint, ulong, int>)gpu.D("vkWaitForFences"))(gpu.Device, 1, &fence, 1, 5_000_000_000UL), "vkWaitForFences (5 s)");
        _ = pool;
    }

    static void ImageBarrier(Gpu gpu, delegate* unmanaged<nint, Dependency*, void> barrier, nint cmd, ulong image, ulong srcStage, ulong srcAccess, ulong dstStage, ulong dstAccess, uint from, uint to) {
        var b = gpu.Alloc<ImageBarrier2>();
        *b = new ImageBarrier2 { SType = 1000314002, SrcStage = srcStage, SrcAccess = srcAccess, DstStage = dstStage, DstAccess = dstAccess, OldLayout = from, NewLayout = to, SrcFamily = ~0u, DstFamily = ~0u, Image = image, Aspect = 1, LevelCount = 1, LayerCount = 1 };
        var dep = gpu.Alloc<Dependency>();
        dep->SType = 1000314003;
        dep->ImageCount = 1;
        dep->Images = b;
        barrier(cmd, dep);
    }

    [StructLayout(LayoutKind.Sequential)] struct ImageInfo { public int SType; public void* Next; public uint Flags, ImageType, Format, Width, Height, Depth, MipLevels, ArrayLayers, Samples, Tiling, Usage, Sharing, FamilyCount; public uint* Families; public uint InitialLayout; }
    [StructLayout(LayoutKind.Sequential)] struct ViewInfo { public int SType; public void* Next; public uint Flags; public ulong Image; public uint ViewType, Format, R, G, B, A, Aspect, BaseLevel, LevelCount, BaseLayer, LayerCount; }
    [StructLayout(LayoutKind.Sequential)] struct BufferInfo { public int SType; public void* Next; public uint Flags; public ulong Size; public uint Usage, Sharing, FamilyCount; public uint* Families; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryRequirements { public ulong Size, Alignment; public uint TypeBits; }
    [StructLayout(LayoutKind.Sequential)] struct AllocateInfo { public int SType; public void* Next; public ulong Size; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] struct PushRange { public uint Stages, Offset, Size; }
    [StructLayout(LayoutKind.Sequential)] struct LayoutInfo { public int SType; public void* Next; public uint Flags, SetCount; public ulong* Sets; public uint RangeCount; public PushRange* Ranges; }
    [StructLayout(LayoutKind.Sequential)] struct StageInfo { public int SType; public void* Next; public uint Flags, Stage; public ulong Module; public byte* Name; public void* Specialization; }
    [StructLayout(LayoutKind.Sequential)] struct RenderingPipelineInfo { public int SType; public void* Next; public uint ViewMask, ColorCount; public uint* ColorFormats; public uint DepthFormat, StencilFormat; }
    [StructLayout(LayoutKind.Sequential)] struct StateInfo { public int SType; public void* Next; public uint Flags, BindingCount; public void* Bindings; public uint AttributeCount; public void* Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct AssemblyInfo { public int SType; public void* Next; public uint Flags, Topology, Restart; }
    [StructLayout(LayoutKind.Sequential)] struct Viewport { public float X, Y, Width, Height, MinDepth, MaxDepth; }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int X, Y; public uint Width, Height; }
    [StructLayout(LayoutKind.Sequential)] struct ViewportInfo { public int SType; public void* Next; public uint Flags, ViewportCount; public Viewport* Viewports; public uint ScissorCount; public Rect* Scissors; }
    [StructLayout(LayoutKind.Sequential)] struct RasterInfo { public int SType; public void* Next; public uint Flags, DepthClamp, Discard, PolygonMode, CullMode, FrontFace, DepthBias; public float BiasConstant, BiasClamp, BiasSlope, LineWidth; }
    [StructLayout(LayoutKind.Sequential)] struct MultisampleInfo { public int SType; public void* Next; public uint Flags, Samples, SampleShading; public float MinSampleShading; public uint* SampleMask; public uint AlphaToCoverage, AlphaToOne; }
    [StructLayout(LayoutKind.Sequential)] struct BlendAttachment { public uint Enable, SrcColor, DstColor, ColorOp, SrcAlpha, DstAlpha, AlphaOp, WriteMask; }
    [StructLayout(LayoutKind.Sequential)] struct BlendInfo { public int SType; public void* Next; public uint Flags, LogicOpEnable, LogicOp, AttachmentCount; public BlendAttachment* Attachments; public fixed float Constants[4]; }
    [StructLayout(LayoutKind.Sequential)] struct GraphicsInfo { public int SType; public void* Next; public uint Flags, StageCount; public StageInfo* Stages; public StateInfo* VertexInput; public AssemblyInfo* Assembly; public void* Tessellation; public ViewportInfo* Viewport; public RasterInfo* Raster; public MultisampleInfo* Multisample; public void* DepthStencil; public BlendInfo* Blend; public void* Dynamic; public ulong Layout, RenderPass; public uint Subpass; public ulong Base; public int BaseIndex; }
    [StructLayout(LayoutKind.Sequential)] struct ComputeInfo { public int SType; public void* Next; public uint Flags; public StageInfo Stage; public ulong Layout, Base; public int BaseIndex; }
    [StructLayout(LayoutKind.Sequential)] struct PoolInfo { public int SType; public void* Next; public uint Flags, Family; }
    [StructLayout(LayoutKind.Sequential)] struct CommandAllocateInfo { public int SType; public void* Next; public ulong Pool; public uint Level, Count; }
    [StructLayout(LayoutKind.Sequential)] struct BeginInfo { public int SType; public void* Next; public uint Flags; public void* Inheritance; }
    [StructLayout(LayoutKind.Sequential)] struct AttachmentInfo { public int SType; public void* Next; public ulong View; public uint Layout, ResolveMode; public ulong ResolveView; public uint ResolveLayout, LoadOp, StoreOp; public fixed float Clear[4]; }
    [StructLayout(LayoutKind.Sequential)] struct RenderingInfo { public int SType; public void* Next; public uint Flags; public Rect Area; public uint LayerCount, ViewMask, ColorCount; public AttachmentInfo* Colors; public void* Depth; public void* Stencil; }
    [StructLayout(LayoutKind.Sequential)] struct ImageBarrier2 { public int SType; public void* Next; public ulong SrcStage, SrcAccess, DstStage, DstAccess; public uint OldLayout, NewLayout, SrcFamily, DstFamily; public ulong Image; public uint Aspect, BaseLevel, LevelCount, BaseLayer, LayerCount; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryBarrier2 { public int SType; public void* Next; public ulong SrcStage, SrcAccess, DstStage, DstAccess; }
    [StructLayout(LayoutKind.Sequential)] struct Dependency { public int SType; public void* Next; public uint Flags, MemoryCount; public MemoryBarrier2* Memory; public uint BufferCount; public void* Buffers; public uint ImageCount; public ImageBarrier2* Images; }
    [StructLayout(LayoutKind.Sequential)] struct BufferImageCopy { public ulong Offset; public uint RowLength, ImageHeight, Aspect, Level, BaseLayer, LayerCount; public int X, Y, Z; public uint Width, Height, Depth; }
    [StructLayout(LayoutKind.Sequential)] struct FenceInfo { public int SType; public void* Next; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] struct SubmitInfo { public int SType; public void* Next; public uint WaitCount; public ulong* Waits; public uint* WaitStages; public uint CommandCount; public nint* Commands; public uint SignalCount; public ulong* Signals; }
}
