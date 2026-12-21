using System.Runtime.InteropServices;

namespace Puck.Laws;

public static unsafe partial class GpuLaws {
    const uint ColorAttachmentOptimal = 2, TransferSrcOptimal = 6;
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

    static ulong Layout(Gpu gpu, PushRange* range, ulong* set = null) {
        var info = gpu.Alloc<LayoutInfo>();
        info->SType = 30;
        info->SetCount = set is null ? 0u : 1u;
        info->Sets = set;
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
        bi->Flags = 1;                          // VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT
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
