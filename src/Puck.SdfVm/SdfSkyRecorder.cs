using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The sky's field runs and the composite (SdfWorldPackage.Parts.Sky and Parts.Composite), which read the sky interface
// (SdfWorldInterfaces.SkyParameters). The sky runs on its independent full or ceil-half field grid, reading the color views
// writes, in every fragment; the composite runs at the output extent, reading a native view's lit image with the
// visibility records, or a reduced or temporal view's resolved lit image and surface transport. Both bind
// the residency's World set, whose tables hold the sky block and layer table, the volumes and the dynamic transforms, and a
// pass group binding each port at its member, the screens the sky's layers sample (a panorama's, a textured disc's), and
// a filler at every member the pass does not read or write. Their block holds
// the frame's common values, the temporal ones every part of a frame writes alike among them, and ResolvedSurface, which
// only a resolved composite sets; the kernels take the sky's direction without the jitter, so the sky never moves with a
// temporal view's samples. The composite writes the view's color, so it completes the render.
// The composite also meters the image it writes (SdfExposure.Meter): each frame slot owns a histogram buffer, which the
// recording clears before the dispatch and copies into the slot's readback buffer after it, and the copy is read only once
// the node proves the slot complete (RenderGraphSlotResults), then handed to the residency's exposures
// (SdfViewExposures.Publish) with the view, its generation and the multiplier the frame drew with. Both buffers are the recorder's own,
// never a graph version, and each slot's are touched only by that slot's recordings, which the slot's fence orders.
internal sealed class SdfSkyRecorder : SdfViewRecorder, IRenderGraphPackageRecorder, IRenderGraphPackageReadback {
    // The common frame values copy by name from the world layout, whose block the one frame writer lays out.
    private static readonly SdfFrameBlock.Copy[] FrameCopies = SdfFrameBlock.CopiesInto(layout: SdfWorldInterfaces.SkyParameters);
    private static readonly int ResolvedSurfaceOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.ResolvedSurface));
    private static readonly int SkyFieldExtentOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.SkyFieldExtent));
    private static readonly int SkyViewsOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.SkyViews));
    private static readonly int ExposureCenterOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.ExposureCenter));
    private static readonly int ParticleDriftOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.ParticleDrift));
    private static readonly int ParticleLightTexelOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.ParticleLightTexel));
    private static readonly int FieldStyleZOffset = (((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.FieldStyle)) + (2 * sizeof(float)));
    private static readonly int DebugModeOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.DebugMode));
    private static readonly int GridFlagsOffset = ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.GridFlags));
    private static readonly int GridCursorWOffset = (((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.GridCursor)) + (3 * sizeof(float)));
    private static readonly int GridMarkWOffset = (((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: SdfWorldPackage.GridMark)) + (3 * sizeof(float)));
    private const ulong MeterBytes = (SdfExposure.MeterWords * sizeof(uint));
    private const uint SkyFallbackCountWord = 132u;
    private const uint SkyFallbackListWord = 135u;
    private const ulong MeterHeaderBytes = (SkyFallbackListWord * sizeof(uint));
    private const ulong SkyArgsBytes = (4u * sizeof(uint));
    // The interface's image members a port reads through, and those a port writes through.
    private static readonly string[] SampledMembers = [SdfWorldPackage.LitImage, SdfWorldPackage.OpaqueLitImage, SdfWorldPackage.SkyBaseImage, .. SdfWorldPackage.SkyUpperImages];
    private static readonly string[] StorageMembers = [SdfWorldPackage.SkyBaseWritten, .. SdfWorldPackage.SkyUpperWritten, SdfWorldPackage.Output];
    private static readonly string[] ReadParts = [SdfWorldPackage.Parts.SkyUpper0, SdfWorldPackage.Parts.SkyUpper1, SdfWorldPackage.Parts.SkyUpper2];
    private static readonly string[] BufferMembers = [SdfWorldPackage.VisibilityRecords, SdfWorldPackage.TransportRead, SdfWorldPackage.SampleAir, SdfWorldPackage.ExposureMeterWritten, SdfWorldPackage.FieldColors, SdfWorldPackage.GlassImage, SdfWorldPackage.GlassTiles, SdfWorldPackage.ParticleLightWritten];
    // The recordings a composite makes with no particle before it gives its slots' particle light back.
    private const int ParticleIdleRecordings = 600;

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly RenderGraphFragmentPass m_fragmentPass;
    private readonly SdfWorldPasses m_owner;
    // The units the particle pass records with, pinned until the recording's submission completes.
    private readonly SdfShadeSlots m_shade;
    private readonly RenderGraphPackageSets m_sets;
    private readonly RenderGraphPackageWorkCounters m_work;
    private readonly SdfKernel m_kernel;
    private readonly bool m_resolved;

    private int m_recordedView;

    // Per frame slot, the tables the slot's pass set was written against.
    private readonly SdfWorldTables?[] m_portTables;
    // Per frame slot, the lit and opaque-lit image views the slot's pass set binds.
    private readonly nint[] m_portLit;
    private readonly nint[] m_portOpaqueLit;
    // Per frame slot, whether the slot's pass set binds the glass image and the glass tiles: only in a frame whose glass
    // passes ran (SdfWorldPasses.GlassSeen), since a frame that skips them leaves the tiles as an earlier frame's glass
    // marked them; the dummy the set binds otherwise holds no tile, so every pixel reads the lit image and passes the sky as
    // it is (frame/sdf-glass-tiles.hlsli).
    private readonly bool[] m_portGlass;
    // Per frame slot, the glass image the slot's pass set binds, null where it binds the dummy.
    private readonly IGpuBuffer?[] m_portGlassImage;
    private readonly bool m_readsGlass;
    // Per slot, the infinity-view image each array element of the slot's set binds now, and the tables whose filler a
    // zero there stands for; a filler that already sits in an element is not written again, while a leased image always
    // is, since its handle may name a new image once the old one is released.
    private readonly nint[][] m_skyViewImages;
    private readonly SdfWorldTables?[] m_skyViewTables;
    // Per frame slot, the image each screen element of the pass set binds (zero before its first write), and which
    // screens the residency declares and the frame's sky samples.
    private readonly nint[][] m_screens;


    private bool m_disposed;
    // The composite's image meter, one slot each; empty for the sky.
    private readonly MeterSlot[] m_meters;
    private readonly RenderGraphSlotResults<MeterSlot>? m_meterCopies;
    // The composite's particle light, one buffer a frame slot, made when a frame first carries particles and sized to the
    // output extent over the view's particle light texel (ParticleLightBytes); the buffer each slot's pass set binds at the particle light member (the
    // tables' dummy until a particle flies); and the composite's recordings since the last that carried one. Like the
    // meter, each slot's buffer is touched only by that slot's recordings, which the slot's fence orders, so one is
    // replaced or given back only as its slot records again.
    private readonly IGpuBuffer?[] m_particleLight;
    private readonly IGpuBuffer?[] m_particleBound;
    private int m_particleIdle;

    // A frame slot's histogram (extended past MeterBytes with deferred 8x8 sky tile indirect args and list),
    // indirect argument copy buffer and readback buffer, and what the recording into it drew with.
    private sealed class MeterSlot(IGpuBuffer histogram, IGpuBuffer skyArgs, IGpuReadbackBuffer readback) {
        internal IGpuBuffer Histogram = histogram;
        internal readonly IGpuBuffer SkyArgs = skyArgs;
        internal readonly IGpuReadbackBuffer Readback = readback;
        internal bool SkyArgsReady;
        internal SdfViewExposures? Exposures;
        internal int View;
        internal long Generation;
        internal float Multiplier;
        internal float Reference;
        internal float Local;
    }

    internal SdfSkyRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups, SdfWorldPasses owner, SdfWorldTables tables, SdfWorldView view) : base(owner: owner, instance: context.Instance, view: view) {
        m_context = context;
        m_owner = owner;
        m_kernel = ((context.Part == SdfWorldPackage.Parts.Composite) ? SdfKernel.Composite : SdfKernel.Sky);

        var fragment = owner.FragmentOf(instance: context.Instance)!;

        m_resolved = fragment.Passes.Any(predicate: static pass => (pass.Name == SdfWorldPackage.Resolve));
        m_fragmentPass = fragment.Passes.Single(predicate: pass => string.Equals(a: pass.Name, b: context.Part, comparisonType: StringComparison.Ordinal));
        m_portTables = new SdfWorldTables?[context.InFlightFrames];
        m_portLit = new nint[context.InFlightFrames];
        m_portOpaqueLit = new nint[context.InFlightFrames];
        m_shade = new SdfShadeSlots(slots: context.InFlightFrames, generation: context.Generation);
        m_portGlass = new bool[context.InFlightFrames];
        m_portGlassImage = new IGpuBuffer?[context.InFlightFrames];
        m_readsGlass = m_fragmentPass.Inputs.Any(predicate: static input => SdfGlassTilesRecorder.IsTilesVersion(name: input.Name));
        m_skyViewTables = new SdfWorldTables?[context.InFlightFrames];
        m_skyViewImages = new nint[context.InFlightFrames][];
        for (var slot = 0; (slot < m_skyViewImages.Length); slot++) { m_skyViewImages[slot] = new nint[SdfWorldPackage.SkyViewCount]; }
        m_screens = new nint[context.InFlightFrames][];
        for (var slot = 0; (slot < m_screens.Length); slot++) {
            m_screens[slot] = new nint[SdfWorldTables.MaxScreenSurfaces];
        }
        m_sets = new RenderGraphPackageSets(context: context, groups: groups, groupLayoutHandles: tables.Pipeline(kernel: m_kernel).GroupLayoutHandles);
        m_work = new RenderGraphPackageWorkCounters(context: context, sets: m_sets);
        m_meters = [];
        m_particleLight = new IGpuBuffer?[context.InFlightFrames];
        m_particleBound = new IGpuBuffer?[context.InFlightFrames];
        if (m_kernel == SdfKernel.Composite) {
            var buffers = context.Services.BufferFactory;

            m_meters = new MeterSlot[context.InFlightFrames];
            for (var slot = 0; (slot < m_meters.Length); slot++) {
                m_meters[slot] = new MeterSlot(
                    histogram: buffers.CreateDeviceLocal(name: new GpuObjectName(detail: "exposure meter", index: slot, owner: context.Instance, part: context.Part!), sizeBytes: MeterHeaderBytes, usage: GpuBufferUsage.Storage),
                    skyArgs: buffers.CreateDeviceLocal(name: new GpuObjectName(detail: "sky fallback args", index: slot, owner: context.Instance, part: context.Part!), sizeBytes: SkyArgsBytes, usage: (GpuBufferUsage.Storage | GpuBufferUsage.Indirect)),
                    readback: buffers.CreateReadback(name: new GpuObjectName(detail: "exposure meter readback", index: slot, owner: context.Instance, part: context.Part!), sizeBytes: MeterBytes)
                );
            }
            m_meterCopies = new RenderGraphSlotResults<MeterSlot>(slots: m_meters.Length, generation: context.Generation, complete: ReadMeter);
        }
    }

    public ulong ReadbackBytes => ((ulong)m_meters.Length * MeterBytes);
    public bool TryReadback(int slot, int index, out RenderGraphBufferReadback readback) { readback = default; return false; }
    public void Submitted(int slot) {
        m_meterCopies?.Submitted(slot: slot);
        m_shade.Submitted(slot: slot);
    }
    public void Completed(int slot) {
        m_meterCopies?.Completed(slot: slot);
        m_shade.Completed(slot: slot);
    }
    public void Abandoned(int slot) {
        m_meterCopies?.Abandoned(slot: slot);
        m_shade.Abandoned(slot: slot);
    }
    private static void ReadMeter(MeterSlot slot) {
        Span<uint> words = stackalloc uint[SdfExposure.MeterWords];

        slot.Readback.Read(MemoryMarshal.AsBytes(span: words));
        slot.Exposures?.Publish(generation: slot.Generation, local: slot.Local, multiplier: slot.Multiplier, reference: slot.Reference, view: slot.View, words: words);
    }

    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        foreach (var meter in m_meters) {
            meter.Histogram.Dispose();
            meter.SkyArgs.Dispose();
            meter.Readback.Dispose();
        }
        foreach (var light in m_particleLight) { light?.Dispose(); }
        m_shade.Release(releases: m_owner.ShadeReleases);
        LeaveView();
    }
    // The sky's detail rows: its runs', then every layer label the composition's skies have packed, which only grow.
    public IReadOnlyList<string> WorkDetails(in FrameContext context) => m_view.Residency.SkyDetails.Labels;
    // Only a composite whose view holds a fitted camera-visible infinity view intersecting its frustum reads detail demand every frame.
    public bool AlwaysCountsWorkDetails(in FrameContext context) =>
        ((m_kernel == SdfKernel.Composite) && (m_view.Residency.Frame is { } frame) && (frame.Views.Count > 0) &&
            ViewHasActiveSkyView(sky: frame.Sky, view: m_view.SnapshotIn(frame: frame)));
    public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) {
        var signature = m_owner.SignatureOf(instance: m_context.Instance, part: m_context.Part!, temporal: m_temporal, context: in context, reads: reads);

        if (signature is not { } value) { return null; }
        var snapshot = m_view.SnapshotIn(frame: m_view.Residency.Frame!);
        var hash = ProbeHash.Create();

        hash.Add(value: value);
        hash.AddBits(value: snapshot.Quality.SkyFieldFraction);
        // Particles drift with the presented tick, so a composite that draws any differs every frame the tick moves.
        if ((m_kernel == SdfKernel.Composite) && (m_view.Residency.Frame is { Particles.Count: > 0 } drifting)) {
            hash.Add(value: drifting.Clock.Whole);
            hash.Add(value: BitConverter.DoubleToUInt64Bits(value: drifting.Clock.Fraction));
        }
        foreach (var binding in (snapshot.SkyViews ?? [])) {
            var parameters = binding.Parameters;

            hash.Add(value: binding.Layer);
            hash.Add(value: binding.Producer);
            hash.Add(values: MemoryMarshal.AsBytes(span: MemoryMarshal.CreateReadOnlySpan(length: 1, reference: in parameters)));
        }
        return hash.Value;
    }
    private protected override void FollowedResidency() { }
    public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
        var residency = m_view.Residency;
        var tables = residency.Staged(context: recording.Context);
        var frame = residency.Frame!;
        var index = m_owner.WriteFrameInto(recording: in recording, instance: m_context.Instance, view: in m_view, tables: tables, copies: FrameCopies, temporalEnabled: m_temporal);

        // 0 = native render grid, 1 = output-extent transport (spatial/debug), 2 = temporal final (opaque reads sampleAir, glass tiles read transport).
        var resolvedMode = ((m_resolved && (m_kernel == SdfKernel.Composite))
            ? ((m_temporal && (tables.PassValues.DebugMode == 0)) ? 2u : 1u)
            : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[ResolvedSurfaceOffset..], value: resolvedMode);
        var fieldFraction = frame.Views[index].Quality.SkyFieldFraction;
        var fieldWidth = ((fieldFraction == .5f) ? ((recording.RenderWidth + 1u) / 2u) : recording.RenderWidth);
        var fieldHeight = ((fieldFraction == .5f) ? ((recording.RenderHeight + 1u) / 2u) : recording.RenderHeight);

        BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[SkyFieldExtentOffset..], value: fieldWidth);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[(SkyFieldExtentOffset + sizeof(uint))..], value: fieldHeight);
        BinaryPrimitives.WriteSingleLittleEndian(destination: recording.PassBlock[ExposureCenterOffset..], value: Math.Clamp(value: frame.Exposure.Center, min: 0f, max: 1f));
        WriteParticleDrift(block: recording.PassBlock.Slice(start: ParticleDriftOffset, length: (SdfWorldPackage.ParticleEmitterCount * 2 * 16)), clock: frame.Clock, emitters: tables.ParticleEmitters);
        var particleTexel = (uint)frame.Views[index].Quality.ParticleLightTexelPixels;

        BinaryPrimitives.WriteUInt32LittleEndian(destination: recording.PassBlock[ParticleLightTexelOffset..], value: particleTexel);
        var set = m_sets.PassSet(slot: recording.Slot);

        m_work.Write(passSet: set, recording: recording);
        BindPorts(recording: in recording, set: set, tables: tables);
        // The shelter a falling particle is hidden by, the layer the frame block's cover camera was drawn from.
        tables.WriteShadowCover(set: set, binding: m_sets.BindingOf(member: SdfWorldPackage.MeshShadowCover), view: index);
        BindScreens(frame: frame, recording: in recording, set: set, tables: tables);
        BindInfinityViews(sky: frame.Sky, view: frame.Views[index], recording: in recording, set: set, tables: tables);
        var viewSnapshot = frame.Views[index];
        var hasVolumes = SdfWorldTables.HasActiveVolumesForView(frame: frame, view: in viewSnapshot, width: recording.Width, height: recording.Height);
        var useLeanComposite = ((m_kernel == SdfKernel.Composite)
            && !viewSnapshot.Quality.GeometryOnly
            && (BinaryPrimitives.ReadSingleLittleEndian(source: recording.PassBlock[FieldStyleZOffset..]) <= 0f)
            && (BinaryPrimitives.ReadUInt32LittleEndian(source: recording.PassBlock[DebugModeOffset..]) == 0u)
            && (BinaryPrimitives.ReadUInt32LittleEndian(source: recording.PassBlock[GridFlagsOffset..]) == 0u)
            && (BinaryPrimitives.ReadSingleLittleEndian(source: recording.PassBlock[GridCursorWOffset..]) <= 0f)
            && (BinaryPrimitives.ReadSingleLittleEndian(source: recording.PassBlock[GridMarkWOffset..]) <= 0f));
        var pipeline = tables.Pipeline(kernel: (useLeanComposite ? SdfKernel.CompositeSurface : m_kernel));
        var meter = ((m_kernel == SdfKernel.Composite) ? m_meters[recording.Slot] : null);
        if (useLeanComposite && (meter is not null)) {
            var tileCount = ((ulong)recording.Width.CeilingDivide(divisor: 8u) * (ulong)recording.Height.CeilingDivide(divisor: 8u));
            var neededBytes = (MeterHeaderBytes + (tileCount * sizeof(uint)));

            if (meter.Histogram.SizeBytes < neededBytes) {
                meter.Histogram.Dispose();
                meter.Histogram = m_context.Services.BufferFactory.CreateDeviceLocal(
                    name: new GpuObjectName(detail: "exposure meter", index: recording.Slot, owner: m_context.Instance, part: m_context.Part!),
                    sizeBytes: neededBytes, usage: GpuBufferUsage.Storage);
                tables.WriteInterfaceBuffer(buffer: meter.Histogram, layout: SdfWorldInterfaces.SkyParameters.Layout, member: SdfWorldPackage.ExposureMeterWritten, set: set);
            }
        }
        var particles = ((m_kernel == SdfKernel.Composite) ? BindParticleLight(recording: in recording, set: set, tables: tables, texel: particleTexel) : null);

        // The clears precede the bindings, as a Direct3D 12 clear sets descriptor heaps of its own. The slot's histogram
        // and particle light rest shader-readable between recordings, and their previous use completed with the slot's fence.
        if (meter is not null) {
            recording.Recorder.ClearStorageBuffer(bufferHandle: meter.Histogram.BufferHandle, commandBufferHandle: recording.CommandBuffer, sizeBytes: (useLeanComposite ? MeterHeaderBytes : MeterBytes));
            ToShader(buffer: meter.Histogram, recorder: recording.Recorder, commandBuffer: recording.CommandBuffer, source: GpuAccess.TransferWrite);
        }
        if (particles is not null) {
            recording.Recorder.ClearStorageBuffer(bufferHandle: particles.BufferHandle, commandBufferHandle: recording.CommandBuffer, sizeBytes: ParticleLightBytes(width: recording.Width, height: recording.Height, texel: particleTexel));
            ToShader(buffer: particles, recorder: recording.Recorder, commandBuffer: recording.CommandBuffer, source: GpuAccess.TransferWrite);

            // The particle pass reads the same pass and World sets as the composite, so its particles see the frame the
            // composite composes; its writes reach the composite through the barrier after it.
            DispatchParticles(recording: in recording, residency: residency, tables: tables);
            recording.Recorder.TransitionBuffer(bufferHandle: particles.BufferHandle, commandBufferHandle: recording.CommandBuffer,
                destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader);
        }
        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets);
        if (useLeanComposite && (meter is not null)) {
            var recorder = recording.Recorder;
            var commandBuffer = recording.CommandBuffer;
            // Bit 0: sky holds point/screen layers requiring CompositeFinal on uncovered pixels.
            // Bit 1: view holds active bounded volumes; CompositeSurface culls 8x8 tiles and defers hits with bit 31 set.
            var compositeFlags = ((SkyNeedsFallbackComposite(sky: frame.Sky, view: in viewSnapshot) ? 1u : 0u) | (hasVolumes ? 2u : 0u));

            recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, index: compositeFlags,
                pipelineLayoutHandle: pipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
            recorder.Dispatch(commandBufferHandle: commandBuffer, groupCountX: recording.Width.CeilingDivide(divisor: 8u), groupCountY: recording.Height.CeilingDivide(divisor: 8u), groupCountZ: 1);

            recorder.TransitionBuffer(bufferHandle: meter.Histogram.BufferHandle, commandBufferHandle: commandBuffer,
                destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(bufferHandle: meter.SkyArgs.BufferHandle, commandBufferHandle: commandBuffer,
                destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer,
                sourceAccessMask: (meter.SkyArgsReady ? GpuAccess.IndirectCommandRead : GpuAccess.None),
                sourceStageMask: (meter.SkyArgsReady ? GpuStage.DrawIndirect : GpuStage.TopOfPipe));
            recorder.CopyBuffer(commandBufferHandle: commandBuffer, destinationBufferHandle: meter.SkyArgs.BufferHandle,
                destinationOffsetBytes: 0, sizeBytes: (3u * sizeof(uint)),
                sourceBufferHandle: meter.Histogram.BufferHandle, sourceOffsetBytes: (SkyFallbackCountWord * sizeof(uint)));
            meter.SkyArgsReady = true;
            recorder.TransitionBuffer(bufferHandle: meter.SkyArgs.BufferHandle, commandBufferHandle: commandBuffer,
                destinationAccessMask: GpuAccess.IndirectCommandRead, destinationStageMask: GpuStage.DrawIndirect,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer);
            recorder.TransitionBuffer(bufferHandle: meter.Histogram.BufferHandle, commandBufferHandle: commandBuffer,
                destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader,
                sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer);

            var skyFallbackPipeline = tables.Pipeline(kernel: SdfKernel.CompositeFinal);

            BindCompute(pipeline: skyFallbackPipeline, recording: in recording, tables: tables, sets: m_sets);
            recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, index: compositeFlags,
                pipelineLayoutHandle: skyFallbackPipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
            recorder.DispatchIndirect(argumentBufferHandle: meter.SkyArgs.BufferHandle, argumentBufferOffset: 0, commandBufferHandle: commandBuffer);
        } else {
            var dispatchWidth = ((m_kernel == SdfKernel.Sky) ? fieldWidth : recording.Width);
            var dispatchHeight = ((m_kernel == SdfKernel.Sky) ? fieldHeight : recording.Height);

            recording.Recorder.Dispatch(commandBufferHandle: recording.CommandBuffer, groupCountX: dispatchWidth.CeilingDivide(divisor: 8u), groupCountY: dispatchHeight.CeilingDivide(divisor: 8u), groupCountZ: 1);
        }
        if (meter is not null) {
            var recorder = recording.Recorder;
            var commandBuffer = recording.CommandBuffer;

            GpuReadbackCopy.Record(commandBuffer: commandBuffer, destination: meter.Readback, recorder: recorder, sizeBytes: MeterBytes,
                source: meter.Histogram, sourceAccess: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
            ToShader(buffer: meter.Histogram, recorder: recorder, commandBuffer: commandBuffer, source: GpuAccess.TransferRead);
            meter.Exposures = residency.Exposures;
            meter.View = index;
            // Read after the multiplier, whose first read this frame stages the view and so starts its generation.
            meter.Multiplier = residency.Exposures.MultiplierOf(view: index);
            meter.Generation = residency.Exposures.GenerationOf(view: index);
            var reference = residency.Exposures.MeteredOf(view: index);

            meter.Reference = ((reference > 0f) ? SdfPhotometry.MeteredEv100(luminance: reference) : float.NaN);
            meter.Local = ((frame.Exposure.Mode == SdfExposureMode.Auto) ? Math.Clamp(value: frame.Exposure.Local, min: 0f, max: 1f) : 0f);
            m_meterCopies!.Record(result: meter, slot: recording.Slot);
        }
        m_recordedView = index;
        return RenderGraphPackageOutcome.Drew;
    }
    public void Submitted() {
        if (m_kernel != SdfKernel.Composite) { return; }
        m_view.Residency.MarkRendered(view: m_recordedView);
        m_owner.MarkRendered(instance: m_context.Instance, view: in m_view);
    }

    // CompositeSurface evaluates summarized field runs, analytic (non-screen) discs, and stars directly; only panels,
    // textured discs, and fitted infinity views overlapping the camera frustum defer uncovered 8x8 tiles to CompositeFinal.
    private static bool SkyNeedsFallbackComposite(SdfSky sky, in SdfViewSnapshot view) {
        var layers = sky.Layers;

        for (var index = 0; (index < layers.Length); index++) {
            ref readonly var layer = ref layers[index];

            if ((layer.Opacity <= 0f) || ((layer.Visibility & SdfSkyVisibility.Camera) == 0)) {
                continue;
            }
            if (layer.Kind == SdfSkyLayerKind.Panel) {
                return true;
            }
            if ((layer.Kind == SdfSkyLayerKind.Disc) && (sky.ScreenAt(index: index) >= 0)) {
                return true;
            }
        }
        return ViewHasActiveSkyView(sky: sky, view: in view);
    }
    private static bool ViewHasActiveSkyView(SdfSky sky, in SdfViewSnapshot view) {
        var bindings = view.SkyViews;

        if ((bindings is null) || (bindings.Count == 0)) {
            return false;
        }
        var layers = sky.Layers;

        foreach (var binding in bindings) {
            for (var index = 0; (index < layers.Length); index++) {
                ref readonly var layer = ref layers[index];

                if ((layer.Kind != SdfSkyLayerKind.View) || (layer.Opacity <= 0f) || ((layer.Visibility & SdfSkyVisibility.Camera) == 0) ||
                    !string.Equals(a: sky.LabelAt(index: index), b: binding.Layer, comparisonType: StringComparison.Ordinal)) {
                    continue;
                }
                var fitted = binding.Parameters;

                fitted.Intensity = sky.Parameters<SdfSkyView>(index: index).Intensity;
                if (SkyViewIntersectsCamera(fitted: in fitted, camera: view.Camera)) {
                    return true;
                }
                break;
            }
        }
        return false;
    }
    // Exact conservative convex check: all perspective pixel rays are positive combinations of the four frustum corner rays.
    private static bool SkyViewIntersectsCamera(in SdfSkyView fitted, in Puck.Abstractions.Cameras.CameraSnapshot camera) {
        if ((fitted.Intensity <= 0f) || (fitted.Rect.Z <= fitted.Rect.X) || (fitted.Rect.W <= fitted.Rect.Y)) {
            return false;
        }
        var halfY = camera.TanHalfFieldOfView;
        var halfX = (camera.AspectRatio * halfY);
        var offsetX = camera.FrustumOffset.X;
        var offsetY = camera.FrustumOffset.Y;
        var allBehind = true;
        var allInFront = true;
        var minX = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var minY = float.PositiveInfinity;
        var maxY = float.NegativeInfinity;

        for (var corner = 0; (corner < 4); corner++) {
            var sx = (((corner & 1) == 0) ? -halfX : halfX);
            var sy = (((corner & 2) == 0) ? -halfY : halfY);
            var ray = ((camera.Forward + ((sx + offsetX) * camera.Right)) + ((sy + offsetY) * camera.Up));
            var forward = Vector3.Dot(vector1: ray, vector2: fitted.Forward);

            if (forward > 0f) {
                allBehind = false;
                var tx = (Vector3.Dot(vector1: ray, vector2: fitted.Right) / forward);
                var ty = (Vector3.Dot(vector1: ray, vector2: fitted.Up) / forward);

                if (tx < minX) { minX = tx; }
                if (tx > maxX) { maxX = tx; }
                if (ty < minY) { minY = ty; }
                if (ty > maxY) { maxY = ty; }
            } else {
                allInFront = false;
            }
        }
        if (allBehind) {
            return false;
        }
        if (allInFront && ((maxX < fitted.Rect.X) || (minX > fitted.Rect.Z) || (maxY < fitted.Rect.Y) || (minY > fitted.Rect.W))) {
            return false;
        }
        return true;
    }
    // Returns a histogram or the particle light to the compute stage's read and write after a transfer.
    private static void ToShader(IGpuBuffer buffer, IGpuRecorder recorder, nint commandBuffer, GpuAccess source) =>
        recorder.TransitionBuffer(bufferHandle: buffer.BufferHandle, commandBufferHandle: commandBuffer,
            destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader,
            sourceAccessMask: source, sourceStageMask: GpuStage.Transfer);
    // Writes each emitter's drift at the frame's presented tick (SdfWorldPackage.ParticleDrift): the share of a crossing
    // along each axis, then the whole crossings, in the order the frame's sampled table holds the emitters.
    private static void WriteParticleDrift(Span<byte> block, PresentedTick clock, IReadOnlyList<SdfParticleEmitter> emitters) {
        var rows = MemoryMarshal.Cast<byte, Vector4>(span: block);

        rows.Clear();
        for (var index = 0; (index < Math.Min(val1: emitters.Count, val2: SdfWorldPackage.ParticleEmitterCount)); index++) {
            var (share, whole) = emitters[index].DriftOf(clock: clock);

            rows[(2 * index)] = new Vector4(value: share, w: 0f);
            rows[((2 * index) + 1)] = new Vector4(value: whole, w: 0f);
        }
    }
    // The particles in runs, a pipeline each, the run's first particle pushed (the kernel's pushedIndex.index): each
    // emitter's run with the specialized particle kernel of the published unit that holds its program, the residency's
    // particle interpreter while that unit is pending, or the plain kernel for an emitter with no program; then every
    // form band's mote with the plain kernel. The units are pinned for the recording's submission by the shade slots'
    // particle door (SdfShadeSlots.RecordParticles).
    private void DispatchParticles(in RenderGraphPackageRecording recording, SdfWorldResidency residency, SdfWorldTables tables) {
        var units = m_shade.RecordParticles(slot: recording.Slot, residency: residency, identities: tables.ParticleIdentities);

        foreach (var run in tables.ParticleRuns) {
            DispatchRun(recording: in recording, tables: tables, pipeline: ParticlePipelineOf(program: run.Program, residency: residency, units: units), first: run.First, count: run.Count);
        }
        if (tables.FormMoteTotal > 0) {
            DispatchRun(recording: in recording, tables: tables, pipeline: residency.ShadePlain(kernel: SdfKernel.Particles), first: tables.ParticleTotal, count: tables.FormMoteTotal);
        }
    }
    private void DispatchRun(in RenderGraphPackageRecording recording, SdfWorldTables tables, IGpuComputePipeline pipeline, int first, int count) {
        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets);
        recording.Recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: recording.CommandBuffer, index: (uint)first,
            pipelineLayoutHandle: pipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
        recording.Recorder.Dispatch(commandBufferHandle: recording.CommandBuffer, groupCountX: ((uint)count).CeilingDivide(divisor: 64u), groupCountY: 1, groupCountZ: 1);
    }
    // The kernel a run of an emitter's particles draws with: the plain kernel for the engine's response, a pinned unit's
    // specialization of its program, or the interpreter.
    private static IGpuComputePipeline ParticlePipelineOf(Puck.SignedDistance.SdfShadeProgram? program, SdfWorldResidency residency, SdfShadePipelines[] units) {
        if (program is null) { return residency.ShadePlain(kernel: SdfKernel.Particles); }
        foreach (var unit in units) {
            foreach (var held in unit.Request.Programs) {
                if (string.Equals(a: held.Identity, b: program.Identity, comparisonType: StringComparison.Ordinal)) { return unit.Pipeline(kernel: SdfKernel.Particles); }
            }
        }
        return residency.ShadeFallback(kernel: SdfKernel.Particles);
    }
    // The bytes of the particle light over an output extent, a texel `texel` pixels a side, rounded up: the grid the
    // particle pass and the composite agree on (sdfParticleLightGrid).
    private static ulong ParticleLightBytes(uint width, uint height, uint texel) =>
        ((ulong)(((width + (texel - 1u)) / texel) * ((height + (texel - 1u)) / texel)) * (ulong)(SdfWorldPackage.ParticleLightTexelWords * sizeof(uint)));
    // Binds the slot's particle light while the frame's emitters or form bands generate particles, made or grown to the
    // output's grid at `texel` pixels a texel, and returns it; binds the tables' dummy otherwise, which the kernels read as
    // no particles, and returns null. A slot's buffer is replaced or given back only as that slot records, after its
    // previous use completed.
    private IGpuBuffer? BindParticleLight(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables, uint texel) {
        var slot = recording.Slot;
        var bound = tables.DummyBuffer;
        IGpuBuffer? light = null;

        if ((tables.FormMoteTotal > 0) || (tables.ParticleTotal > 0)) {
            var bytes = ParticleLightBytes(width: recording.Width, height: recording.Height, texel: texel);

            m_particleIdle = 0;
            if ((m_particleLight[slot] is not { } held) || (held.SizeBytes < bytes)) {
                m_particleLight[slot]?.Dispose();
                m_particleLight[slot] = m_context.Services.BufferFactory.CreateDeviceLocal(
                    name: new GpuObjectName(detail: "particle light", index: slot, owner: m_context.Instance, part: m_context.Part!), sizeBytes: bytes, usage: GpuBufferUsage.Storage);
            }
            light = m_particleLight[slot]!;
            bound = light;
        } else if ((++m_particleIdle > ParticleIdleRecordings) && (m_particleLight[slot] is { } idle)) {
            idle.Dispose();
            m_particleLight[slot] = null;
        }
        if (!ReferenceEquals(objA: m_particleBound[slot], objB: bound)) {
            tables.WriteInterfaceBuffer(buffer: bound, layout: SdfWorldInterfaces.SkyParameters.Layout, member: SdfWorldPackage.ParticleLightWritten, set: set);
            m_particleBound[slot] = bound;
        }
        return light;
    }
    // The glass image this recording reads, or null for a pass no port of which reads it.
    private IGpuBuffer? GlassImageOf(in RenderGraphPackageRecording recording) {
        for (var port = 0; (port < m_fragmentPass.Inputs.Count); port++) {
            if (m_fragmentPass.Inputs[port].Name == SdfWorldPackage.Parts.GlassImage) {
                return recording.Inputs[port].Buffer;
            }
        }

        return null;
    }
    private nint PortImageOf(in RenderGraphPackageRecording recording, string version) {
        for (var port = 0; (port < m_fragmentPass.Inputs.Count); port++) {
            if (m_fragmentPass.Inputs[port].Name == version) {
                return recording.Inputs[port].ReadImage(latch: recording.Latch).ImageViewHandle;
            }
        }

        return 0;
    }
    // Writes, once per slot, tables and lit image, a filler at every member, then each port at the member its version
    // reads or writes it through. A slot's ports stay the same storages for the recorder's life, except the lit inputs.
    private void BindPorts(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var slot = recording.Slot;
        var glass = (m_readsGlass && m_owner.GlassSeen(instance: m_context.Instance, view: m_view, context: recording.Context));
        var historyLit = PortImageOf(recording: in recording, version: SdfWorldPackage.Parts.HistoryColor);
        var rawLit = PortImageOf(recording: in recording, version: SdfWorldPackage.Parts.Lit);
        var currentLit = PortImageOf(recording: in recording, version: SdfWorldPackage.CurrentColor);
        var opaqueLit = ((historyLit != 0) ? historyLit : ((rawLit != 0) ? rawLit : currentLit));
        var lit = (((rawLit != 0) && (glass || (historyLit == 0))) ? rawLit : opaqueLit);
        var glassImage = (glass ? GlassImageOf(recording: in recording) : null);

        if (ReferenceEquals(objA: m_portTables[slot], objB: tables) && (m_portLit[slot] == lit) && (m_portOpaqueLit[slot] == opaqueLit) && (m_portGlass[slot] == glass) && ReferenceEquals(objA: m_portGlassImage[slot], objB: glassImage)) {
            return;
        }
        m_portLit[slot] = lit;
        m_portOpaqueLit[slot] = opaqueLit;
        m_portGlass[slot] = glass;
        m_portGlassImage[slot] = glassImage;

        var bindings = m_context.Services.Bindings;
        var layout = SdfWorldInterfaces.SkyParameters.Layout;

        foreach (var member in SampledMembers) {
            bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: member), descriptorSetHandle: set, imageViewHandle: tables.SampledFiller.ImageViewHandle);
        }
        foreach (var member in StorageMembers) {
            bindings.WriteStorageImage(arrayElement: 0, binding: m_sets.BindingOf(member: member), descriptorSetHandle: set, imageViewHandle: tables.StorageFiller.ImageViewHandle);
        }
        foreach (var member in BufferMembers) {
            tables.WriteInterfaceBuffer(buffer: tables.DummyBuffer, layout: layout, member: member, set: set);
        }
        m_particleBound[slot] = tables.DummyBuffer;
        if (m_kernel == SdfKernel.Composite) {
            tables.WriteInterfaceBuffer(buffer: m_meters[slot].Histogram, layout: layout, member: SdfWorldPackage.ExposureMeterWritten, set: set);
        }
        for (var port = 0; (port < m_fragmentPass.Inputs.Count); port++) {
            // These shared environment buffers order composition after its source reductions; the sky interface
            // samples authored screen images and has no pass-group member for their reduced lighting records.
            var portName = m_fragmentPass.Inputs[port].Name;
            if (portName is SdfSkyEnvironmentGraph.Input or SdfSkyEnvironmentGraph.MapInput or SdfSkyEnvironmentGraph.ScreensInput) { continue; }
            if (portName is SdfWorldPackage.Parts.Lit or SdfWorldPackage.CurrentColor or SdfWorldPackage.Parts.HistoryColor) { continue; }
            if (!glass && IsGlassRead(name: portName)) { continue; }
            var member = ReadMemberOf(version: portName);
            var bound = recording.Inputs[port];

            if (bound.Buffer is { } buffer) {
                tables.WriteInterfaceBuffer(buffer: buffer, layout: layout, member: member, set: set);
            } else {
                bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: member), descriptorSetHandle: set, imageViewHandle: bound.ReadImage(latch: recording.Latch).ImageViewHandle);
            }
        }
        if (lit != 0) {
            bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.LitImage), descriptorSetHandle: set, imageViewHandle: lit);
        }
        if (opaqueLit != 0) {
            bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.OpaqueLitImage), descriptorSetHandle: set, imageViewHandle: opaqueLit);
        }
        for (var port = 0; (port < m_fragmentPass.Outputs.Count); port++) {
            bindings.WriteStorageImage(arrayElement: 0, binding: m_sets.BindingOf(member: WrittenMemberOf(version: m_fragmentPass.Outputs[port].Name)), descriptorSetHandle: set, imageViewHandle: recording.Outputs[port].ReadImage(latch: recording.Latch).ImageViewHandle);
        }
        Array.Clear(array: m_screens[slot]);
        m_portTables[slot] = tables;
    }
    // Writes each declared screen the frame's sky samples into the slot's pass set. The image is the one the views pass
    // binds, under the lease it already holds.
    private void BindScreens(SdfFrame frame, in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        _ = m_view.Residency.BindScreenImages(view: m_view.View, shown: tables.SlotsOfSky(sky: frame.Sky), tables: tables, recording: in recording, bindings: m_context.Services.Bindings,
            binding: m_sets.BindingOf(member: SdfWorldPackage.ScreenSources), set: set, filler: tables.SampledFiller.ImageViewHandle,
            bound: m_screens[recording.Slot]);
    }
    // Each consumer carries its own fit. Images come from the same completed graph reads and submission-held leases
    // as physical screens, without allocating a screen index or changing the residency's authored sky table.
    private void BindInfinityViews(SdfSky sky, SdfViewSnapshot view, in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var block = recording.PassBlock.Slice(length: SdfWorldPackage.SkyViewBytes, start: SkyViewsOffset);
        Span<nint> images = stackalloc nint[SdfWorldPackage.SkyViewCount];
        var occupied = 0U;

        block.Clear();
        images.Fill(value: tables.SampledFiller.ImageViewHandle);
        foreach (var binding in (view.SkyViews ?? [])) {
            var packed = -1;
            var authored = -1;
            var indices = tables.SkyAuthoredIndices;

            for (var index = 0; (index < indices.Length); index++) {
                var source = indices[index];

                if ((source >= 0) && (sky.LayerAt(index: source).Kind == SdfSkyLayerKind.View) &&
                    string.Equals(a: sky.LabelAt(index: source), b: binding.Layer, comparisonType: StringComparison.Ordinal)) {
                    (packed, authored) = (index, source);
                    break;
                }
            }
            // An audition, tier or live edit may omit an authored layer before this pass records.
            if (packed < 0) { continue; }
            var bit = (1u << packed);

            if ((occupied & bit) != 0u) {
                throw new InvalidOperationException(message: $"Sky layer {binding.Layer} has two fitted infinity images.");
            }
            occupied |= bit;
            var image = (((binding.Producer is { } producer) &&
                (recording.Reads is { } reads) &&
                (reads.IndexOf(producer: producer) is var read and >= 0) &&
                reads.TrySample(imageViewHandle: out var sampled, index: read, latch: recording.Latch, leases: recording.Leases))
                ? sampled
                : 0);
            var parameters = binding.Parameters;
            var declared = sky.Parameters<SdfSkyView>(index: authored);

            parameters.Coverage = declared.Coverage;
            parameters.Fallback = declared.Fallback;
            parameters.Intensity = declared.Intensity;
            parameters.ImageSlot = ((image != 0) ? packed : -1);
            MemoryMarshal.Write(destination: block.Slice(start: ((packed * SdfWorldPackage.SkyViewRows) * 16)), value: in parameters);
            if (image != 0) {
                images[packed] = image;
            }
        }
        var bound = m_skyViewImages[recording.Slot];
        var filler = tables.SampledFiller.ImageViewHandle;

        // A slot's set written with other tables' filler holds nothing this frame can trust.
        if (!ReferenceEquals(objA: m_skyViewTables[recording.Slot], objB: tables)) {
            bound.AsSpan().Clear();
            m_skyViewTables[recording.Slot] = tables;
        }
        for (var layer = 0; (layer < images.Length); layer++) {
            if ((images[layer] == filler) && (bound[layer] == filler)) {
                continue;
            }

            m_context.Services.Bindings.WriteSampledImage(
                arrayElement: ((uint)layer),
                binding: m_sets.BindingOf(member: SdfWorldPackage.SkyViewImages),
                descriptorSetHandle: set,
                imageViewHandle: images[layer]
            );
            bound[layer] = images[layer];
        }
    }
    // Whether a fragment version is one of the glass's, which a pass binds only in a frame whose glass passes ran.
    private static bool IsGlassRead(string name) => ((name == SdfWorldPackage.Parts.GlassImage) || SdfGlassTilesRecorder.IsTilesVersion(name: name));
    // The member a pass reads a fragment version through. A temporal composite reads the history color the resolve wrote
    // this frame as its lit image (SdfWorldPackage.TemporalFragment).
    private static string ReadMemberOf(string version) => version switch {
        SdfWorldPackage.Parts.Lit or SdfWorldPackage.CurrentColor or SdfWorldPackage.Parts.HistoryColor => SdfWorldPackage.LitImage,
        SdfWorldPackage.Parts.GlassImage => SdfWorldPackage.GlassImage,
        _ when SdfGlassTilesRecorder.IsTilesVersion(name: version) => SdfWorldPackage.GlassTiles,
        SdfWorldPackage.Parts.Visibility => SdfWorldPackage.VisibilityRecords,
        SdfWorldPackage.Parts.Transport => SdfWorldPackage.TransportRead,
        SdfWorldPackage.Parts.SampleAir => SdfWorldPackage.SampleAir,
        SdfWorldPackage.Parts.FieldColors => SdfWorldPackage.FieldColors,
        SdfWorldPackage.Parts.SkyBase => SdfWorldPackage.SkyBaseImage,
        SdfWorldPackage.Parts.SkyUpper0 or SdfWorldPackage.Parts.SkyUpper1 or SdfWorldPackage.Parts.SkyUpper2 => SdfWorldPackage.SkyUpperImages[Array.IndexOf(array: ReadParts, value: version)],
        _ => throw new InvalidOperationException(message: $"The sky interface reads no version '{version}'."),
    };
    // The member a pass writes a fragment version through.
    private static string WrittenMemberOf(string version) => version switch {
        SdfWorldPackage.Parts.SkyBase => SdfWorldPackage.SkyBaseWritten,
        SdfWorldPackage.Parts.SkyUpper0 or SdfWorldPackage.Parts.SkyUpper1 or SdfWorldPackage.Parts.SkyUpper2 => SdfWorldPackage.SkyUpperWritten[Array.IndexOf(array: ReadParts, value: version)],
        SdfWorldPackage.Color or SdfWorldPackage.SceneLight => SdfWorldPackage.Output,
        _ => throw new InvalidOperationException(message: $"The sky interface writes no version '{version}'."),
    };
}
