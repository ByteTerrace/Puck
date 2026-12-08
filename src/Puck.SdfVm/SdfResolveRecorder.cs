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
    // Resolve-only values may shift common members. Compile the name-based copies once; native pass blocks retain
    // their established layout, and the one frame writer remains authoritative for common values.
    private static readonly SdfFrameBlock.Copy[] FrameCopies = SdfFrameBlock.CopiesInto(layout: SdfWorldInterfaces.ResolveParameters);
    private static readonly int HistoryFramesOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.HistoryFrames);
    private static readonly int HistoryTrailOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.HistoryTrail);
    private static readonly int PreviousViewOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.PreviousView);
    private static readonly int ViewPositionOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ViewPosition);
    private static readonly int ViewRightOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ViewRight);
    private static readonly int ViewUpOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ViewUp);
    private static readonly int ViewForwardOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ViewForward);
    private static readonly int TanHalfFovOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.TanHalfFieldOfView);
    private static readonly int AspectRatioOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.AspectRatio);
    private static readonly int ImageExtentOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ImageExtent);
    private static readonly int NearDistanceOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.NearDistance);
    private static readonly int FrustumOffsetOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.FrustumOffset);
    private static readonly int ResolveGlassOutputOffset = (int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ResolveGlassOutput);
    private const ulong FallbackArgsBytes = (6u * sizeof(uint));
    private const ulong FallbackListBaseWords = 8u;
    // The resolve's buffer inputs after the render-grid color in either mode, by the member each binds at, in port order.
    private static readonly string[] Inputs = [
        SdfWorldPackage.VisibilityRecords,
        SdfWorldPackage.SampleAir,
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
    private readonly IGpuBuffer?[] m_fallbackArgs;
    private readonly bool[] m_fallbackArgsReady;

    private bool m_disposed;

    internal SdfResolveRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups, SdfWorldPasses owner, SdfWorldTables tables, SdfWorldView view) : base(owner: owner, instance: context.Instance, view: view) {
        m_context = context;
        m_owner = owner;
        m_portTables = new SdfWorldTables?[context.InFlightFrames];
        m_portHistory = new (nint, nint, nint, nint, nint, nint, nint)[context.InFlightFrames];
        m_portGlass = new (IGpuBuffer?, IGpuBuffer?, IGpuBuffer?)[context.InFlightFrames];
        var inputs = LocalNames(pass: context.Pass, part: SdfWorldPackage.Resolve, ports: context.Inputs);

        m_glassImageInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.GlassImage);
        m_glassTilesInput = Array.FindIndex(array: inputs, match: SdfGlassTilesRecorder.IsTilesVersion);
        m_glassWindowInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.GlassWindow);
        m_rateTilesInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.RateTiles);
        m_portRateTiles = new IGpuBuffer?[context.InFlightFrames];
        m_litOutput = Array.IndexOf(array: LocalNames(pass: context.Pass, part: SdfWorldPackage.Resolve, ports: context.Outputs), value: SdfWorldPackage.Parts.Lit);
        m_sets = new RenderGraphPackageSets(context: context, groups: groups, groupLayoutHandles: tables.Pipeline(kernel: SdfKernel.Resolve).GroupLayoutHandles);
        m_work = new RenderGraphPackageWorkCounters(context: context, sets: m_sets);
        m_fallbackArgs = new IGpuBuffer?[context.InFlightFrames];
        m_fallbackArgsReady = new bool[context.InFlightFrames];
        if (m_temporal) {
            var buffers = context.Services.BufferFactory;
            for (var slot = 0; (slot < m_fallbackArgs.Length); slot++) {
                m_fallbackArgs[slot] = buffers.CreateDeviceLocal(
                    name: new GpuObjectName(detail: "resolve fallback args", index: slot, owner: context.Instance, part: context.Part!),
                    sizeBytes: FallbackArgsBytes, usage: (GpuBufferUsage.Storage | GpuBufferUsage.Indirect));
            }
        }
    }

    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        foreach (var args in m_fallbackArgs) { args?.Dispose(); }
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
        if (m_rateTilesInput >= 0) {
            // The extent the surface pass's block carries where its fragment binds the rate tiles (SdfWorldPassRecorder), so
            // sdfViewsRateDecides reads the same in both passes and the resolve reads the survey only on a frame that wrote it.
            var rate = ((int)SdfWorldInterfaces.ResolveParameters.BlockOffsetOf(member: SdfWorldPackage.ViewsRate));

            BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[(rate + (2 * sizeof(uint)))..], value: recording.FrameWidth);
            BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[(rate + (3 * sizeof(uint)))..], value: recording.FrameHeight);
        }
        var set = m_sets.PassSet(slot: recording.Slot);

        m_work.Write(passSet: set, recording: recording);
        var seen = BindPorts(recording: in recording, set: set, tables: tables);
        var viewSnapshot = frame.Views[index];
        var skipOpaqueTransport = (m_temporal && (tables.PassValues.DebugMode == 0));
        var noVolumes = (skipOpaqueTransport || (!viewSnapshot.Quality.GeometryOnly && (tables.PassValues.DebugMode == 0) &&
            !SdfWorldTables.HasActiveVolumesForView(frame: frame, view: in viewSnapshot, width: recording.Width, height: recording.Height)));
        var groupsX = recording.Width.CeilingDivide(divisor: 8u);
        var groupsY = recording.Height.CeilingDivide(divisor: 8u);
        var totalTiles = ((ulong)groupsX * (ulong)groupsY);
        var windowBuffer = (m_temporal ? recording.Inputs[(Inputs.Length + 4)].Buffer : null);
        var hasGlass = (seen && (m_litOutput >= 0));
        var useIndirectLists = (m_temporal && (tables.PassValues.DebugMode == 0) && (windowBuffer is not null) &&
            (m_fallbackArgs[recording.Slot] is not null) &&
            (windowBuffer.SizeBytes >= ((FallbackListBaseWords + (2u * totalTiles)) * sizeof(uint))));
        var staticSplit = (useIndirectLists && CanRunStaticResolve(passBlock: recording.PassBlock));
        var glassFlags = (((m_temporal && (m_litOutput >= 0) && (seen || (tables.PassValues.DebugMode != 0))) ? 1u : 0u)
            | (noVolumes ? 2u : 0u)
            | (staticSplit ? 4u : 0u)
            | (useIndirectLists ? 8u : 0u));
        BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[ResolveGlassOutputOffset..], value: glassFlags);
        if (m_temporal && (tables.PassValues.DebugMode == 0)) {
            var recorder = recording.Recorder;
            var commandBuffer = recording.CommandBuffer;
            if (useIndirectLists && (staticSplit || hasGlass)) {
                recorder.ClearStorageBuffer(bufferHandle: windowBuffer!.BufferHandle, commandBufferHandle: commandBuffer, sizeBytes: FallbackArgsBytes);
                recorder.TransitionBuffer(bufferHandle: windowBuffer.BufferHandle, commandBufferHandle: commandBuffer,
                    destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader,
                    sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer);
            }

            var primaryPipeline = tables.Pipeline(kernel: (staticSplit ? SdfKernel.ResolveOpaqueStatic : SdfKernel.ResolveOpaque));

            BindCompute(pipeline: primaryPipeline, recording: in recording, tables: tables, sets: m_sets);
            recorder.Dispatch(commandBufferHandle: commandBuffer, groupCountX: groupsX, groupCountY: groupsY, groupCountZ: 1);

            if (useIndirectLists && (staticSplit || hasGlass)) {
                var argsBuffer = m_fallbackArgs[recording.Slot]!;
                var copyOffset = (staticSplit ? 0UL : (3UL * sizeof(uint)));
                var copyBytes = (staticSplit ? (hasGlass ? FallbackArgsBytes : (3UL * sizeof(uint))) : (3UL * sizeof(uint)));

                recorder.TransitionBuffer(bufferHandle: windowBuffer!.BufferHandle, commandBufferHandle: commandBuffer,
                    destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer,
                    sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader);
                recorder.TransitionBuffer(bufferHandle: argsBuffer.BufferHandle, commandBufferHandle: commandBuffer,
                    destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer,
                    sourceAccessMask: (m_fallbackArgsReady[recording.Slot] ? GpuAccess.IndirectCommandRead : GpuAccess.None),
                    sourceStageMask: (m_fallbackArgsReady[recording.Slot] ? GpuStage.DrawIndirect : GpuStage.TopOfPipe));
                recorder.CopyBuffer(commandBufferHandle: commandBuffer, destinationBufferHandle: argsBuffer.BufferHandle,
                    destinationOffsetBytes: copyOffset, sizeBytes: copyBytes,
                    sourceBufferHandle: windowBuffer.BufferHandle, sourceOffsetBytes: copyOffset);
                m_fallbackArgsReady[recording.Slot] = true;
                recorder.TransitionBuffer(bufferHandle: argsBuffer.BufferHandle, commandBufferHandle: commandBuffer,
                    destinationAccessMask: GpuAccess.IndirectCommandRead, destinationStageMask: GpuStage.DrawIndirect,
                    sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer);
                recorder.TransitionBuffer(bufferHandle: windowBuffer.BufferHandle, commandBufferHandle: commandBuffer,
                    destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader,
                    sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer);

                if (staticSplit) {
                    var movingPipeline = tables.Pipeline(kernel: SdfKernel.ResolveOpaque);

                    BindCompute(pipeline: movingPipeline, recording: in recording, tables: tables, sets: m_sets);
                    recorder.DispatchIndirect(argumentBufferHandle: argsBuffer.BufferHandle, argumentBufferOffset: 0, commandBufferHandle: commandBuffer);
                }
                if (hasGlass) {
                    var glassPipeline = tables.Pipeline(kernel: SdfKernel.ResolveGlass);

                    BindCompute(pipeline: glassPipeline, recording: in recording, tables: tables, sets: m_sets);
                    recorder.DispatchIndirect(argumentBufferHandle: argsBuffer.BufferHandle, argumentBufferOffset: (3UL * sizeof(uint)), commandBufferHandle: commandBuffer);
                }
            } else if (hasGlass) {
                var glassPipeline = tables.Pipeline(kernel: SdfKernel.ResolveGlass);

                BindCompute(pipeline: glassPipeline, recording: in recording, tables: tables, sets: m_sets);
                recorder.Dispatch(commandBufferHandle: commandBuffer, groupCountX: groupsX.CeilingDivide(divisor: 2u), groupCountY: groupsY.CeilingDivide(divisor: 2u), groupCountZ: 1);
            }
            return RenderGraphPackageOutcome.Drew;
        }
        var pipeline = tables.Pipeline(kernel: SdfKernel.Resolve);

        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets);
        recording.Recorder.Dispatch(commandBufferHandle: recording.CommandBuffer, groupCountX: groupsX, groupCountY: groupsY, groupCountZ: 1);
        return RenderGraphPackageOutcome.Drew;
    }
    public ulong? Signature(in Puck.Hosting.FrameContext context, Puck.Hosting.RenderGraphExternalReads? reads) => m_owner.SignatureOf(instance: m_context.Instance, part: SdfWorldPackage.Resolve, temporal: m_temporal, context: in context, reads: reads);
    public void Submitted() => m_owner.MarkSampleRendered(instance: m_context.Instance);

    // Matches sdfResolveCameraStill() and requires historyFrames != 0 and no active historyTrail.
    private static bool CanRunStaticResolve(ReadOnlySpan<byte> passBlock) {
        if ((BinaryPrimitives.ReadUInt32LittleEndian(source: passBlock[HistoryFramesOffset..]) == 0u) ||
            (BinaryPrimitives.ReadSingleLittleEndian(source: passBlock[HistoryTrailOffset..]) > 0f)) {
            return false;
        }
        static float F(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadSingleLittleEndian(source: b[o..]);
        var pv = PreviousViewOffset;
        return (F(passBlock, pv + 12) != 0f)
            && (F(passBlock, ViewPositionOffset) == F(passBlock, pv))
            && (F(passBlock, ViewPositionOffset + 4) == F(passBlock, pv + 4))
            && (F(passBlock, ViewPositionOffset + 8) == F(passBlock, pv + 8))
            && (F(passBlock, ViewRightOffset) == F(passBlock, pv + 16))
            && (F(passBlock, ViewRightOffset + 4) == F(passBlock, pv + 20))
            && (F(passBlock, ViewRightOffset + 8) == F(passBlock, pv + 24))
            && (F(passBlock, TanHalfFovOffset) == F(passBlock, pv + 28))
            && (F(passBlock, ViewUpOffset) == F(passBlock, pv + 32))
            && (F(passBlock, ViewUpOffset + 4) == F(passBlock, pv + 36))
            && (F(passBlock, ViewUpOffset + 8) == F(passBlock, pv + 40))
            && (F(passBlock, AspectRatioOffset) == F(passBlock, pv + 44))
            && (F(passBlock, ViewForwardOffset) == F(passBlock, pv + 48))
            && (F(passBlock, ViewForwardOffset + 4) == F(passBlock, pv + 52))
            && (F(passBlock, ViewForwardOffset + 8) == F(passBlock, pv + 56))
            && ((float)BinaryPrimitives.ReadUInt32LittleEndian(source: passBlock[ImageExtentOffset..]) == F(passBlock, pv + 64))
            && ((float)BinaryPrimitives.ReadUInt32LittleEndian(source: passBlock[(ImageExtentOffset + 4)..]) == F(passBlock, pv + 68))
            && (F(passBlock, NearDistanceOffset) == F(passBlock, pv + 80))
            && (F(passBlock, FrustumOffsetOffset) == F(passBlock, pv + 84))
            && (F(passBlock, FrustumOffsetOffset + 4) == F(passBlock, pv + 88));
    }

    // Ordinary ports follow the slot. History follows its writer, so refresh cached bindings whenever the resolved
    // history handles change, even on a slot whose tables stay the same. The color input's handle is part of the key too,
    // and so are the glass image and tiles, bound only while the frame's glass passes run.
    private bool BindPorts(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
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
            return seen;
        }

        var bindings = m_context.Services.Bindings;

        tables.WriteInterfaceBuffer(buffer: rateTiles, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.ViewsRateTiles, set: set);
        m_portRateTiles[slot] = rateTiles;

        tables.WriteInterfaceBuffer(buffer: glass.Item1!, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.GlassImage, set: set);
        tables.WriteInterfaceBuffer(buffer: glass.Item2!, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.GlassTiles, set: set);
        tables.WriteInterfaceBuffer(buffer: glass.Item3, layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.GlassWindowWritten, set: set);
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
        return seen;
    }
}
