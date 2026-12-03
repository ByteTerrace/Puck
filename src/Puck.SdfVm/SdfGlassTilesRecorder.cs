using System.Buffers.Binary;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// The glass tiles' upkeep (SdfKernel.GlassTiles, passes/sdf-glass-tiles.comp.hlsl) on the glass interface, for two parts:
// - the glass clear (SdfWorldPackage.Parts.GlassClear) zeroes the sums slots and the slot words of the tiles the
//   preceding frame listed, then the tiles' header and both masks, so the cost follows the tiles the glass covered, not
//   the image;
// - the glass tiles pass (SdfWorldPackage.Parts.GlassTiles) commits the instance's glass plan
//   (SdfWorldPasses.CommitShadePlan with glass), lists the tiles the raster marked in tile order, writes the glass
//   shading pass's indirect arguments for the plan from their count, and counts the pool's slots, the listed tiles a slot
//   holds and those it held none for (ListDetails); then resolves each listed pixel's nearest front face into the sums'
//   front words against the visibility records and the view the frame block holds, which the glass probe lookup, the
//   glass reflections and the glass shading pass read in place of resolving it again.
// Both skip a frame whose glass passes do not run (SdfWorldPasses.GlassSeen), with the raster.
// The clear's invariant: every slot word outside the tiles the last executed tiles pass listed is zero, every sums word of
// a slot none of those tiles holds is zero, and the tiles buffer's count and list name those tiles
// (frame/sdf-glass-tiles.hlsli). The GPU keeps it from one frame to the next (the clear zeroes the listed tiles' slots
// and slot words, the raster marks every tile it claims a slot for, sdfGlassClaimTile, and the tiles pass, which records
// whenever the raster does, lists every marked tile); the host knows it holds only for the pair of buffers whose whole
// clear a submitted recording made (m_kept), so any other pair, a new allocation or one a graph replacement brought, is
// cleared whole before its first raster. The clear and the raster stand or record together (one signature, one input),
// so the raster never accumulates onto a clear it did not see.
internal sealed class SdfGlassTilesRecorder : SdfViewRecorder, IRenderGraphPackageRecorder {
    private static readonly SdfFrameBlock.Copy[] FrameCopies = SdfFrameBlock.CopiesInto(layout: SdfWorldInterfaces.GlassParameters);
    private static readonly int GlassJobsOffset = ((int)SdfWorldInterfaces.GlassParameters.BlockOffsetOf(member: SdfWorldPackage.GlassJobs));
    // The steps of the kernel, the low bits of its pushed index (passes/sdf-glass-tiles.comp.hlsl); the front resolve's
    // pushed index carries the groups it dispatched above them.
    private const uint ClearSumsStep = 0u;
    private const uint ClearMasksStep = 1u;
    private const uint ListStep = 2u;
    private const uint ResolveFrontsStep = 3u;
    private const int StepBits = 2;
    // The invocations of a group, SdfGlassTilesGroupSize in the kernel.
    private const uint GroupSize = 256u;
    // The tiles one group of the front resolve takes at a time, an invocation a pixel.
    private const uint ResolveTilesPerGroup = (GroupSize / SdfWorldPackage.GlassTilePixels);
    // The most groups the clear's first step and the front resolve dispatch, each striding over the listed tiles: enough
    // to keep the device busy over a screen of tiles, few enough that a frame listing a handful launches almost nothing.
    private const uint StrideGroups = 1024u;
    // The tiles pass's ports by position: the visibility records it reads the opaque hit from, and the tiles, the arguments
    // and the sums it writes.
    private const int VisibilityInput = 0;
    private const int TilesOutput = 0;
    private const int ArgumentsOutput = 1;
    private const int SumsOutput = 2;
    // The members only the glass shading pass reads or writes, which this kernel binds fillers at.
    private static readonly string[] ShadingBuffers = [
        SdfWorldPackage.GlassSums,
        SdfWorldPackage.ViewsProbeRecords,
        SdfWorldPackage.GlassImageWritten,
    ];
    // The tiles pass's detail rows (passes/sdf-glass-tiles.comp.hlsl, the list and resolve steps), each counted as steps:
    // the slots the pool holds, the listed tiles a slot holds, the listed tiles the pool held no slot for, which show no
    // glass, and the pixels the resolve found a front face for.
    private static readonly string[] ListDetails = ["slots", "slots-claimed", "tiles-unslotted", "fronts"];

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly SdfWorldPasses m_owner;
    private readonly RenderGraphPackageSets m_sets;
    private readonly RenderGraphPackageWorkCounters m_work;
    private readonly bool m_clears;
    // Per frame slot, the tables and the buffers the slot's pass set was written with: the sums, the tiles, the arguments
    // and the visibility records.
    private readonly (SdfWorldTables? Tables, IGpuBuffer? Sums, IGpuBuffer? Tiles, IGpuBuffer? Arguments, IGpuBuffer? Visibility)[] m_ports;
    // The pair of glass sums and tiles buffers the clear keeps zero outside the listed tiles, and the pair a recording
    // cleared whole, which becomes the kept pair once that recording's submission reaches the queue.
    private (IGpuBuffer Sums, IGpuBuffer Tiles)? m_kept;
    private (IGpuBuffer Sums, IGpuBuffer Tiles)? m_pending;
    private bool m_disposed;

    internal SdfGlassTilesRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups, SdfWorldPasses owner, SdfWorldTables tables, SdfWorldView view) : base(owner: owner, instance: context.Instance, view: view) {
        m_context = context;
        m_owner = owner;
        m_clears = (context.Part == SdfWorldPackage.Parts.GlassClear);
        m_ports = new (SdfWorldTables?, IGpuBuffer?, IGpuBuffer?, IGpuBuffer?, IGpuBuffer?)[context.InFlightFrames];
        m_sets = new RenderGraphPackageSets(context: context, groups: groups, groupLayoutHandles: tables.Pipeline(kernel: SdfKernel.GlassTiles).GroupLayoutHandles);
        m_work = new RenderGraphPackageWorkCounters(context: context, sets: m_sets);
    }

    // Whether a fragment version is one of the glass tiles' (SdfWorldPackage.GlassTiles): each pass's port names the version
    // of the clear's storage it bound.
    internal static bool IsTilesVersion(string name) =>
        (name is SdfWorldPackage.Parts.GlassTilesCleared or SdfWorldPackage.Parts.GlassTilesMarked or SdfWorldPackage.Parts.GlassTilesListed or SdfWorldPackage.Parts.GlassTilesShaded);

    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        LeaveView();
    }
    public bool Skips(in FrameContext context) => !m_owner.GlassSeen(instance: m_context.Instance, view: m_view, context: in context);
    public IReadOnlyList<string> WorkDetails(in FrameContext context) => (m_clears ? Array.Empty<string>() : ListDetails);
    public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) =>
        m_owner.SignatureOf(instance: m_context.Instance, part: m_context.Part!, temporal: m_temporal, context: in context, reads: reads);
    public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
        var residency = m_view.Residency;
        var tables = residency.Staged(context: recording.Context);
        var set = m_sets.PassSet(slot: recording.Slot);

        m_pending = null;
        if (!m_clears) {
            // The front resolve reads the view, the opaque hits and the mesh records through the frame block's values.
            var frame = residency.Frame!;
            var index = Math.Min(val1: m_view.View, val2: (frame.Views.Count - 1));

            m_owner.RecordHits(instance: m_context.Instance, part: SdfWorldPackage.Parts.GlassTiles, tables: tables);
            SdfFrameBlock.WriteInto(passBlock: recording.PassBlock, copies: FrameCopies, tables: tables.PassValues, frame: frame, view: index,
                width: recording.RenderWidth, height: recording.RenderHeight, temporal: m_owner.SkyTemporalOf(instance: m_context.Instance), temporalEnabled: m_temporal,
                residency: residency, occluderMask: tables.OccluderMaskOf(frame: frame, view: index));
        }
        m_work.Write(passSet: set, recording: recording);
        if (m_clears) {
            RecordClear(recording: in recording, set: set, tables: tables);
        } else {
            RecordTiles(recording: in recording, set: set, tables: tables);
        }
        return RenderGraphPackageOutcome.Drew;
    }
    public void Submitted() {
        if (m_pending is { } cleared) {
            m_kept = cleared;
            m_pending = null;
        }
    }

    // Zeroes the sums slots and slot words of the tiles the preceding raster listed, then the tiles' header and masks; or,
    // for a pair the host does not know is kept, both buffers whole.
    private void RecordClear(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var sums = recording.Outputs[0].Buffer!;
        var tiles = recording.Outputs[1].Buffer!;
        var recorder = recording.Recorder;
        var commandBuffer = recording.CommandBuffer;

        if (m_kept is not { } kept || !ReferenceEquals(objA: kept.Sums, objB: sums) || !ReferenceEquals(objA: kept.Tiles, objB: tiles)) {
            recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: sums.BufferHandle, sizeBytes: sums.SizeBytes);
            recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: tiles.BufferHandle, sizeBytes: tiles.SizeBytes);
            m_pending = (sums, tiles);
            return;
        }

        var capacity = SdfWorldPackage.GlassTileCapacity(bytes: tiles.SizeBytes);
        var groups = (uint)Math.Clamp(value: capacity, min: 1UL, max: StrideGroups);
        var maskGroups = (uint)Math.Max(val1: 1UL, val2: SdfWorldPackage.GlassTileClearWords(capacity: capacity).CeilingDivide(divisor: GroupSize));

        WriteJobs(block: recording.PassBlock, width: 0u, count: groups);
        BindPorts(recording: in recording, set: set, tables: tables, sums: sums, tiles: tiles, arguments: tables.DummyBuffer, visibility: tables.DummyBuffer);
        var pipeline = Bind(recording: in recording, tables: tables);

        recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: ClearSumsStep, groupCountX: groups);
        // The second step zeroes the count and the list's marks the first read.
        recorder.OrderComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: tiles.BufferHandle);
        recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: ClearMasksStep, groupCountX: maskGroups);
    }
    // Commits the instance's glass plan, lists the marked tiles in tile order, writes a record of the shading pass's
    // indirect arguments for each of the plan's jobs, and counts the pool's slots from the sums; then, once the list
    // stands, resolves every listed pixel's front face into the sums, a group taking a few tiles at a time and striding by
    // the groups dispatched.
    private void RecordTiles(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var residency = m_view.Residency;
        var frame = residency.Frame!;
        var index = Math.Min(val1: m_view.View, val2: (frame.Views.Count - 1));
        var plan = m_owner.CommitShadePlan(instance: m_context.Instance, frame: frame, width: recording.RenderWidth, height: recording.RenderHeight,
            tableLights: tables.Lights.Count, selectedLights: tables.SelectedLightCountOf(frame: frame, view: index, glass: true), glass: true);
        var tiles = recording.Outputs[TilesOutput].Buffer!;
        var sums = recording.Outputs[SumsOutput].Buffer!;
        // A listed tile the pool holds a slot for is resolved, so the tiles a group takes at a time need cover no more than
        // the slots or the grid's tiles, whichever is fewer.
        var slots = (sums.SizeBytes / (sizeof(uint) * SdfWorldPackage.GlassSlotWords));
        var resolved = Math.Min(val1: slots, val2: SdfWorldPackage.GlassTileCapacity(bytes: tiles.SizeBytes));
        var groups = (uint)Math.Clamp(value: resolved.CeilingDivide(divisor: ResolveTilesPerGroup), min: 1UL, max: StrideGroups);

        WriteJobs(block: recording.PassBlock, width: plan.JobWidth, count: (uint)plan.Jobs.Count);
        BindPorts(recording: in recording, set: set, tables: tables, sums: sums, tiles: tiles, arguments: recording.Outputs[ArgumentsOutput].Buffer!,
            visibility: recording.Inputs[VisibilityInput].Buffer!);
        var pipeline = Bind(recording: in recording, tables: tables);
        var recorder = recording.Recorder;

        recorder.DispatchStep(commandBufferHandle: recording.CommandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: ListStep, groupCountX: 1u);
        // The resolve walks the count and the list the list step wrote.
        recorder.OrderComputeBuffer(commandBufferHandle: recording.CommandBuffer, bufferHandle: tiles.BufferHandle);
        recorder.DispatchStep(commandBufferHandle: recording.CommandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: (ResolveFrontsStep | (groups << StepBits)), groupCountX: groups);
    }

    private static void WriteJobs(Span<byte> block, uint width, uint count) {
        BinaryPrimitives.WriteUInt32LittleEndian(destination: block[GlassJobsOffset..], value: width);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: block[(GlassJobsOffset + sizeof(uint))..], value: count);
    }
    // Binds the kernel with the slot's pass set and the residency's World set, which the glass layout holds.
    private IGpuComputePipeline Bind(in RenderGraphPackageRecording recording, SdfWorldTables tables) {
        var pipeline = tables.Pipeline(kernel: SdfKernel.GlassTiles);

        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets);
        return pipeline;
    }
    // Writes, once per slot, tables and set of buffers, a filler at every member the kernel does not read, then the
    // members it reads and writes: the sums it zeroes, counts the slots of and resolves the fronts into, the tiles, the
    // arguments and the visibility records.
    private void BindPorts(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables, IGpuBuffer sums, IGpuBuffer tiles, IGpuBuffer arguments, IGpuBuffer visibility) {
        var bound = m_ports[recording.Slot];

        if (ReferenceEquals(objA: bound.Tables, objB: tables) && ReferenceEquals(objA: bound.Sums, objB: sums) && ReferenceEquals(objA: bound.Tiles, objB: tiles) &&
            ReferenceEquals(objA: bound.Arguments, objB: arguments) && ReferenceEquals(objA: bound.Visibility, objB: visibility)) {
            return;
        }

        var bindings = m_context.Services.Bindings;
        var layout = SdfWorldInterfaces.GlassParameters.Layout;

        bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.LitImage), descriptorSetHandle: set, imageViewHandle: tables.SampledFiller.ImageViewHandle);
        foreach (var member in ShadingBuffers) {
            tables.WriteInterfaceBuffer(buffer: tables.DummyBuffer, layout: layout, member: member, set: set);
        }
        tables.WriteInterfaceBuffer(buffer: visibility, layout: layout, member: SdfWorldPackage.VisibilityRecords, set: set);
        tables.WriteInterfaceBuffer(buffer: sums, layout: layout, member: SdfWorldPackage.GlassSumsUpkeepWritten, set: set);
        tables.WriteInterfaceBuffer(buffer: tiles, layout: layout, member: SdfWorldPackage.GlassTilesWritten, set: set);
        tables.WriteInterfaceBuffer(buffer: arguments, layout: layout, member: SdfWorldPackage.GlassArgumentsWritten, set: set);
        m_ports[recording.Slot] = (tables, sums, tiles, arguments, visibility);
    }
}
