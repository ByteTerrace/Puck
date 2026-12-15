using System.Buffers.Binary;
using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.Maths;

namespace Puck.SdfVm;

// Reconstruction uses the residency's optional reloadable pipeline: native views allocate none of its GPU resources.
// The pass binds the residency's World set, whose tables sdfReprojection reads, and its pass group: the render-grid
// color, the visibility records and the samples' air it reads the grid through, and the surface transport it writes;
// a spatial resolve also the lit image it writes, and a temporal one the reactivity, the history of the preceding frame
// and of this one, whose color is the picture it writes in the lit image's place, and the stationary window it updates in
// place. A temporal resolve with glass also writes the lit image for the composite, and one in a view that decides a rate
// reads the surface pass's survey of the render tiles.
// The sky and the composite follow it, so it leaves the render to the composite to complete.
internal sealed class SdfResolveRecorder : SdfViewRecorder, IRenderGraphPackageRecorder {
    // The output tiles by the path that wrote them, then the output pixels whose sample no pass shaded this frame
    // (sdf-resolve.comp.hlsl): those that show their history as steps, and those whose history did not stand for them,
    // which show the samples about them, as texels.
    // In the two history rows, steps count full histories and texels count all eligible receivers.
    private static readonly string[] ResolveDetails = ["glass overlay tiles written", "pure sky tiles", "opaque stationary tiles", "general reconstruction tiles", "rate-carried", "history-moving", "history-still"];
    // Resolve-only values may shift common members. Compile the name-based copies once; native pass blocks retain
    // their established layout, and the one frame writer remains authoritative for common values.
    private static readonly SdfFrameBlock.Copy[] FrameCopies = SdfFrameBlock.CopiesInto(layout: SdfWorldInterfaces.ResolveParameters);
    // The resolve's buffer inputs after the render-grid color in either mode, by the member each binds at, in port order.
    private static readonly string[] Inputs = [
        SdfWorldPackage.VisibilityRecords,
        SdfWorldPackage.SampleAir,
        SdfWorldPackage.DrawThinning,
    ];
    // The temporal fragment's resolve inputs after those, by the member each binds at, in port order. The stationary
    // window is an input the resolve updates in place, bound read-write.
    private static readonly string[] TemporalInputs = [
        SdfWorldPackage.Reactivity,
        SdfWorldPackage.HistoryColor,
        SdfWorldPackage.HistorySurface,
        SdfWorldPackage.HistoryWindowWritten,
    ];
    // The temporal fragment's resolve outputs after the surface transport, by the member each binds at, in port order.
    private static readonly string[] TemporalOutputs = [
        SdfWorldPackage.HistoryColorWritten,
        SdfWorldPackage.HistorySurfaceWritten,
    ];

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly SdfWorldPasses m_owner;
    private readonly RenderGraphPackageSets m_sets;
    private readonly RenderGraphPackageWorkCounters m_work;
    // Per frame slot, the tables the slot's pass set was written against.
    private readonly SdfWorldTables?[] m_portTables;
    private readonly (nint Current, nint Lit, nint ColorRead, nint SurfaceRead, nint ColorWrite, nint SurfaceWrite, nint Window)[] m_portHistory;
    // Per frame slot, the glass image and glass tiles the slot's pass set binds: only in a frame whose glass passes ran
    // (SdfWorldPasses.GlassSeen), the tables' dummy otherwise, which shows no tile (frame/sdf-glass-tiles.hlsli).
    private readonly (IGpuBuffer? Image, IGpuBuffer? Tiles, IGpuBuffer? Window)[] m_portGlass;
    // The positions of the glass image, the glass tiles and the glass window among the pass's inputs, or -1 in a view with
    // no glass (the window only in a temporal one).
    private readonly int m_glassImageInput;
    private readonly int m_glassTilesInput;
    private readonly int m_glassWindowInput;
    // The position of the rate tiles among the pass's inputs, or -1 in a view that decides no rate
    // (SdfWorldPackage.WithRate); and, per frame slot, the rate tiles the slot's pass set binds.
    private readonly int m_rateTilesInput;
    private readonly IGpuBuffer?[] m_portRateTiles;
    private readonly int m_litOutput;
    private readonly int m_resolvedTilesOutput;
    private readonly SdfKernel m_kernel;

    // The graph the recorder is built for owns the storage layout. A budget change chooses the next graph,
    // never a different kernel for a graph that is already built or still being assembled.
    private static readonly string WindowSuffix = RenderGraphPackageFragment.Spliced(name: SdfWorldPackage.Parts.HistoryWindow, pass: string.Empty);
    internal static SdfKernel KernelOf(RenderGraphPackageRecorderContext context) {
        foreach (var input in context.Inputs) {
            if (!input.Name.EndsWith(WindowSuffix, StringComparison.Ordinal)) { continue; }
            return SdfKernelSet.ResolveOf(input.Count![0].Elements);
        }
        return SdfKernel.Resolve;
    }

    private bool m_disposed;

    internal SdfResolveRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups, SdfWorldPasses owner, SdfWorldTables tables, SdfWorldView view) : base(owner: owner, context: context, view: view) {
        m_context = context;
        m_owner = owner;
        m_portTables = new SdfWorldTables?[context.InFlightFrames];
        m_portHistory = new (nint, nint, nint, nint, nint, nint, nint)[context.InFlightFrames];
        m_portGlass = new (IGpuBuffer?, IGpuBuffer?, IGpuBuffer?)[context.InFlightFrames];
        var inputs = LocalNames(pass: context.Pass, part: SdfWorldPackage.Resolve, ports: context.Inputs);

        m_glassImageInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.GlassImage);
        m_glassTilesInput = Array.FindIndex(array: inputs, match: SdfGlassTilesRecorder.IsTilesVersion);
        m_glassWindowInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.GlassWindow);
        m_rateTilesInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.ShadeBinned);
        m_portRateTiles = new IGpuBuffer?[context.InFlightFrames];
        var outputs = LocalNames(pass: context.Pass, part: SdfWorldPackage.Resolve, ports: context.Outputs);

        m_litOutput = Array.IndexOf(array: outputs, value: (m_temporal ? SdfWorldPackage.Parts.GlassOverlay : SdfWorldPackage.Parts.Lit));
        m_resolvedTilesOutput = Array.IndexOf(array: outputs, value: SdfWorldPackage.Parts.ResolvedTiles);
        m_kernel = KernelOf(context);
        m_sets = new RenderGraphPackageSets(context: context, groups: groups, groupLayoutHandles: tables.Pipeline(kernel: m_kernel).GroupLayoutHandles);
        m_work = new RenderGraphPackageWorkCounters(context: context, sets: m_sets);
    }

    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        LeaveView();
    }
    public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
        var residency = m_view.Residency;
        var tables = residency.Staged(context: recording.Context);
        var frame = residency.Frame!;

        m_owner.RecordHits(instance: m_context.Instance, part: SdfWorldPackage.Resolve, tables: tables);
        var temporal = m_owner.TemporalOf(instance: m_context.Instance, tables: tables, view: m_view, width: recording.FrameWidth, height: recording.FrameHeight, debug: tables.PassValues.DebugMode, temporal: m_temporal, unread: recording.UnreadFrames, renderWidth: recording.RenderWidth, renderHeight: recording.RenderHeight);
        var index = m_owner.WriteFrameInto(recording: in recording, instance: m_context.Instance, view: in m_view, tables: tables, copies: FrameCopies, temporalEnabled: m_temporal, temporal: temporal);

        BinaryPrimitives.WriteSingleLittleEndian(destination: recording.PassBlock[((int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.UpscaleSharpness))..], value: frame.Views[index].UpscaleSharpness);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[((int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ResolveGlassOutput))..], value: ((m_temporal && (m_litOutput >= 0)) ? 1u : 0u));
        if (m_rateTilesInput >= 0) {
            // What the surface pass's block carries where its fragment binds the rate tiles (SdfWorldPassRecorder): that
            // it binds them, and the output extent, so sdfViewsRateSurveys reads the same in both passes and the resolve
            // reads the tiles' decisions only on a frame that wrote them.
            var rate = ((int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ViewsRate));

            BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[(rate + sizeof(uint))..], value: 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[(rate + (2 * sizeof(uint)))..], value: recording.FrameWidth);
            BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[(rate + (3 * sizeof(uint)))..], value: recording.FrameHeight);
        }
        var set = m_sets.PassSet(slot: recording.Slot);

        m_work.Write(passSet: set, recording: recording);
        BindPorts(recording: in recording, set: set, tables: tables);
        var pipeline = tables.Pipeline(kernel: m_kernel);

        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets);
        recording.Recorder.Dispatch(commandBufferHandle: recording.CommandBuffer, groupCountX: recording.Width.CeilingDivide(divisor: 8u), groupCountY: recording.Height.CeilingDivide(divisor: 8u), groupCountZ: 1);
        return RenderGraphPackageOutcome.Drew;
    }
    public IReadOnlyList<string> WorkDetails(in Puck.Hosting.FrameContext context) => ResolveDetails;
    private protected override void Commit() => m_owner.MarkSampleRendered(instance: m_context.Instance);

    // Ordinary ports follow the slot. History follows its writer, so refresh cached bindings whenever the resolved
    // history handles change, even on a slot whose tables stay the same. The color input's handle is part of the key too,
    // and so are the glass image and tiles, bound only while the frame's glass passes run.
    private void BindPorts(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var slot = recording.Slot;
        var current = recording.Inputs[0].ReadImage(latch: recording.Latch).ImageViewHandle;
        var lit = ((m_litOutput >= 0) ? recording.Outputs[m_litOutput].ReadImage(latch: recording.Latch).ImageViewHandle : tables.StorageFiller.ImageViewHandle);
        // The temporal fragment's outputs open with the transport (SdfWorldPackage.TemporalFragment), the spatial one's
        // with the lit image it writes.
        var transportOutput = (m_temporal ? 0 : 1);
        var history = (m_temporal
            ? (current, lit, recording.Inputs[(Inputs.Length + 2)].ReadImage(latch: recording.Latch).ImageViewHandle, recording.Inputs[(Inputs.Length + 3)].Buffer!.BufferHandle,
                recording.Outputs[1].ReadImage(latch: recording.Latch).ImageViewHandle, recording.Outputs[2].Buffer!.BufferHandle, recording.Inputs[(Inputs.Length + 4)].Buffer!.BufferHandle)
            : (current, lit, (nint)0, (nint)0, (nint)0, (nint)0, (nint)0));

        var seen = ((m_glassImageInput >= 0) && (m_glassTilesInput >= 0) && m_owner.GlassSeen(instance: m_context.Instance, view: m_view, context: recording.Context));
        // The window is the view's own retained storage, bound whether or not the frame's glass passes ran: a frame with no
        // glass shows no glass footprint, so it reads and writes none of it.
        var window = ((m_glassWindowInput >= 0) ? recording.Inputs[m_glassWindowInput].Buffer : null) ?? tables.DummyBuffer;
        var glass = (seen
            ? (recording.Inputs[m_glassImageInput].Buffer, recording.Inputs[m_glassTilesInput].Buffer, window)
            : (tables.DummyBuffer, tables.DummyBuffer, window));
        var rateTiles = ((m_rateTilesInput >= 0) ? recording.Inputs[m_rateTilesInput].Buffer : null) ?? tables.DummyBuffer;

        if (ReferenceEquals(objA: m_portTables[slot], objB: tables) && (m_portHistory[slot] == history) &&
            ReferenceEquals(objA: m_portGlass[slot].Image, objB: glass.Item1) && ReferenceEquals(objA: m_portGlass[slot].Tiles, objB: glass.Item2) &&
            ReferenceEquals(objA: m_portGlass[slot].Window, objB: glass.Item3) && ReferenceEquals(objA: m_portRateTiles[slot], objB: rateTiles)) {
            return;
        }

        var bindings = m_context.Services.Bindings;

        tables.WriteInterfaceBuffer(buffer: rateTiles, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.ViewsRateTiles, set: set);
        m_portRateTiles[slot] = rateTiles;

        tables.WriteInterfaceBuffer(buffer: glass.Item1!, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.GlassImage, set: set);
        tables.WriteInterfaceBuffer(buffer: glass.Item2!, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.GlassTiles, set: set);
        tables.WriteInterfaceBuffer(buffer: glass.Item3, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.GlassWindowWritten, set: set);
        tables.WriteInterfaceBuffer(buffer: recording.Outputs[m_resolvedTilesOutput].Buffer!,
            layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.ResolvedTilesWritten, set: set);
        m_portGlass[slot] = glass;

        bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.CurrentColor), descriptorSetHandle: set, imageViewHandle: current);
        bindings.WriteStorageImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.Output), descriptorSetHandle: set, imageViewHandle: lit);
        tables.WriteInterfaceBuffer(buffer: recording.Outputs[transportOutput].Buffer!, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.TransportWritten, set: set);
        for (var port = 0; (port < Inputs.Length); port++) {
            tables.WriteInterfaceBuffer(buffer: recording.Inputs[(port + 1)].Buffer!, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: Inputs[port], set: set);
        }
        for (var port = 0; (port < TemporalInputs.Length); port++) {
            var member = TemporalInputs[port];
            var bound = (m_temporal ? recording.Inputs[((port + 1) + Inputs.Length)] : default);

            if (member == SdfWorldPackage.HistoryColor) {
                bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: member), descriptorSetHandle: set,
                    imageViewHandle: (m_temporal ? bound.ReadImage(latch: recording.Latch).ImageViewHandle : tables.SampledFiller.ImageViewHandle));
            } else {
                tables.WriteInterfaceBuffer(buffer: ((m_temporal ? bound.Buffer : null) ?? tables.DummyBuffer), layout: SdfWorldInterfaces.ResolveParameters.Layout, member: member, set: set);
            }
        }
        for (var port = 0; (port < TemporalOutputs.Length); port++) {
            var member = TemporalOutputs[port];
            var bound = (m_temporal ? recording.Outputs[(port + 1)] : default);

            if (member == SdfWorldPackage.HistoryColorWritten) {
                bindings.WriteStorageImage(arrayElement: 0, binding: m_sets.BindingOf(member: member), descriptorSetHandle: set,
                    imageViewHandle: (m_temporal ? bound.ReadImage(latch: recording.Latch).ImageViewHandle : tables.StorageFiller.ImageViewHandle));
            } else {
                tables.WriteInterfaceBuffer(buffer: ((m_temporal ? bound.Buffer : null) ?? tables.DummyBuffer), layout: SdfWorldInterfaces.ResolveParameters.Layout, member: member, set: set);
            }
        }
        m_portTables[slot] = tables;
        m_portHistory[slot] = history;
    }
}
