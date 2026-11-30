using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Shaders;

namespace Puck.SdfVm;

// The glass shading pass (SdfWorldPackage.Parts.GlassShade), which reads the glass interface
// (SdfWorldInterfaces.GlassParameters): a group for each tile the glass raster listed, dispatched indirectly at the
// widths of the glass plan the glass tiles pass wrote its arguments for (SdfWorldPasses.ShadePlanOf with glass), writing the glass
// image and the sky filter of each tile that shows glass. It binds the residency's World set, whose tables hold the
// material table, the lights and the sky's environment map, and a pass group binding the lit image and the glass target
// as sampled images, the visibility records and the glass sums as buffers, the reactivity a temporal view's resolve reads
// (the tables' dummy in any other view), the image it writes, the glass tiles it reads, marks and writes the filter into,
// and the resolved slots of the glass probe lookup. Its block holds the frame's common values, copied by
// name from the world layout, the temporal ones every part of a frame writes alike among them. In a fragment that reflects
// it first dispatches the glass reflections over the same tiles (SdfKernel.GlassReflections), the views' mirror ray off
// each pixel's nearest pane face, reading the mesh target, the reflection pyramid, the prefiltered colour and the preceding
// history colour and surface, and the shading reads their answers.
internal sealed class SdfGlassRecorder : SdfViewRecorder, IRenderGraphPackageRecorder, IRenderGraphPackageReadback {
    private static readonly SdfFrameBlock.Copy[] FrameCopies = SdfFrameBlock.CopiesInto(layout: SdfWorldInterfaces.GlassParameters);
    // The pass's inputs by position: the lit image, visibility records, glass target, glass sums and resolved slots, then
    // the environment's buffers the graph orders the pass after, which the World set already binds.
    private const int LitInput = 0;
    private const int VisibilityInput = 1;
    private const int GlassTargetInput = 2;
    private const int GlassSumsInput = 3;
    private const int ProbesInput = 4;

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly SdfWorldPasses m_owner;
    private readonly RenderGraphPackageSets m_sets;
    private readonly RenderGraphPackageWorkCounters m_work;
    // Per frame slot, the tables the slot's pass set was written against.
    private readonly SdfWorldTables?[] m_portTables;
    // The output position of the glass tiles the pass marks and writes the sky filter into (SdfWorldPackage.GlassTiles).
    private readonly int m_tilesOutput;
    // The positions of what a pane's mirror ray reads and writes in a fragment that reflects (SdfWorldPackage.WithGlass),
    // each negative in one that does not: the glass reflections the pass writes, and the mesh target, the reflection
    // pyramid and the prefiltered history colour it reads.
    private readonly int m_reflectionsOutput;
    // The edge, in render pixels, of the cell one of the pass's mirror rays serves, the views' own; zero where it traces
    // none.
    private readonly uint m_reflectionCell;
    private readonly int m_meshTargetInput;
    private readonly int m_reflectionDepthInput;
    private readonly int m_reflectionColorInput;
    // The preceding history colour and surface the mirror ray reads its hit from, whose allocations alternate.
    private readonly SdfHistoryPorts m_history;
    private static readonly int ScreenReflectionsOffset = (int)SdfWorldInterfaces.GlassParameters.BlockOffsetOf(member: SdfWorldPackage.ScreenReflections);
    private static readonly int ReflectionStepsOffset = (int)SdfWorldInterfaces.GlassParameters.BlockOffsetOf(member: SdfWorldPackage.ReflectionSteps);
    private static readonly int ViewsRateOffset = (int)SdfWorldInterfaces.GlassParameters.BlockOffsetOf(member: SdfWorldPackage.ViewsRate);

    private bool m_disposed;
    private SdfShadeDispatch? m_shadePlan;
    private readonly SdfShadeSlots m_shade;

    internal SdfGlassRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups, SdfWorldPasses owner, SdfWorldView view) : base(owner: owner, instance: context.Instance, view: view) {
        m_context = context;
        m_shade = new SdfShadeSlots(slots: context.InFlightFrames);
        m_owner = owner;
        m_portTables = new SdfWorldTables?[context.InFlightFrames];
        var outputs = LocalNames(pass: context.Pass, part: SdfWorldPackage.Parts.GlassShade, ports: context.Outputs);

        // The shaded tiles are a version of the clear's storage, so the compiled port may carry any of its names.
        m_tilesOutput = Array.FindIndex(array: outputs, match: SdfGlassTilesRecorder.IsTilesVersion);
        if (m_tilesOutput < 0) {
            throw new InvalidOperationException(message: $"The glass shading pass of '{context.Instance}' declares no glass tiles output (outputs: {string.Join(separator: ", ", values: outputs)}).");
        }
        var inputs = LocalNames(pass: context.Pass, part: SdfWorldPackage.Parts.GlassShade, ports: context.Inputs);

        m_reflectionsOutput = Array.IndexOf(array: outputs, value: SdfWorldPackage.Parts.GlassReflections);
        m_reflectionCell = ((m_reflectionsOutput >= 0) ? SdfWorldPackage.ReflectionCellOf(records: context.Outputs[m_reflectionsOutput]) : 0u);
        m_meshTargetInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.MeshTarget);
        m_reflectionDepthInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.ReflectionDepth);
        m_reflectionColorInput = Array.IndexOf(array: inputs, value: SdfWorldPackage.Parts.ReflectionColor);
        m_history = new SdfHistoryPorts(inputs: inputs, outputs: [], slots: context.InFlightFrames);
        m_sets = new RenderGraphPackageSets(context: context, groups: groups, groupLayoutHandles: view.Residency.Tables!.Pipeline(kernel: SdfKernel.Glass).GroupLayoutHandles);
        m_work = new RenderGraphPackageWorkCounters(context: context, sets: m_sets);
    }

    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        m_shade.Release(releases: m_owner.ShadeReleases);
        LeaveView();
    }
    // The pass's detail rows (passes/sdf-glass-stage.hlsli, CSMain), each counted as steps: the tiles the list dispatched a
    // group for and those of them that show glass, spatially served near pixels, far interfaces reusing the near layer's
    // probe/light state, curved/custom far interfaces that walk lights of their own, and the screen-space mirror rays the
    // nearest faces traced.
    public IReadOnlyList<string> WorkDetails(in FrameContext context) => ShadeDetails;
    private static readonly string[] ShadeDetails = ["tiles-listed", "tiles-shown", "spatial-pixels", "far-reused", "far-light-walks", "reflection-rays"];
    public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) =>
        m_owner.SignatureOf(instance: m_context.Instance, part: SdfWorldPackage.Parts.GlassShade, temporal: m_temporal, context: in context, reads: reads);
    public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
        var residency = m_view.Residency;
        var tables = residency.Staged(context: recording.Context);

        m_owner.NoteGlassExtent(instance: m_context.Instance, width: recording.RenderWidth, height: recording.RenderHeight);
        // A frame with no glass in view skipped the clear and the raster, leaving the sums and the glass target as an
        // earlier frame's glass left them, so this pass must not read them: it leaves its lit image standing for the opaque
        // one. Its fragment makes that stand-in possible, and the runtime refuses it for a graph that cannot.
        if (!m_owner.GlassSeen(instance: m_context.Instance, view: m_view, context: recording.Context)) {
            return (recording.MayStandIn
                ? RenderGraphPackageOutcome.DrewNothing
                : throw new InvalidOperationException(message: $"The glass shading pass of '{m_context.Instance}' has no glass in view and its graph cannot leave the lit image standing, so it would read sums the skipped glass passes did not clear."));
        }

        var frame = residency.Frame!;
        var index = Math.Min(val1: m_view.View, val2: (frame.Views.Count - 1));

        m_owner.RecordHits(instance: m_context.Instance, part: SdfWorldPackage.Parts.GlassShade, tables: tables);
        SdfFrameBlock.WriteInto(passBlock: recording.PassBlock, copies: FrameCopies, tables: tables.PassValues, frame: frame, view: index,
            width: recording.RenderWidth, height: recording.RenderHeight, temporal: m_owner.SkyTemporalOf(instance: m_context.Instance), temporalEnabled: m_temporal, residency: residency,
            lightMask: tables.GlassLightMaskOf(frame: frame, view: index), occluderMask: tables.OccluderMaskOf(frame: frame, view: index));
        // A pane traces the views' mirror ray only where the fragment hands it the pyramid, at the views' step budget, and
        // reads its hit from the history planes, which follow the output extent.
        var reflects = (m_reflectionsOutput >= 0);

        ShaderParameterWriter.WriteUInt32(recording.PassBlock, ScreenReflectionsOffset, m_reflectionCell);
        ShaderParameterWriter.WriteUInt32(recording.PassBlock, ReflectionStepsOffset, (reflects ? (uint)(frame.Settings.Reflections?.Steps ?? 0) : 0u));
        ShaderParameterWriter.WriteUInt32(recording.PassBlock, ViewsRateOffset + (2 * sizeof(uint)), (reflects ? recording.FrameWidth : 0u));
        ShaderParameterWriter.WriteUInt32(recording.PassBlock, ViewsRateOffset + (3 * sizeof(uint)), (reflects ? recording.FrameHeight : 0u));

        var set = m_sets.PassSet(slot: recording.Slot);

        m_work.Write(passSet: set, recording: recording);
        BindPorts(recording: in recording, set: set, tables: tables);
        if (reflects) {
            m_history.Bind(recording: in recording, set: set, tables: tables, layout: SdfWorldInterfaces.GlassParameters.Layout, pass: m_context.Pass);
        }
        // The plan whose job widths the glass tiles pass wrote this pass's arguments at.
        m_shadePlan = m_owner.ShadePlanOf(instance: m_context.Instance, frame: frame, width: recording.RenderWidth, height: recording.RenderHeight,
            tableLights: tables.Lights.Count, lightMask: tables.GlassLightMaskOf(frame: frame, view: index), glass: true);
        var selection = m_shade.RecordSelection(recording.Slot, residency, m_shadePlan, glass: true);
        var singleShade = tables.GlassSingleShade(frame: frame, selection: selection.Programs);

        SdfFrameBlock.SetGlassSingleShade(passBlock: recording.PassBlock, singleShade: singleShade);
        if (reflects) {
            // The reflections over the same listed tiles first (passes/sdf-glass-reflections.comp.hlsl), every pixel's
            // answer written before any shading group reads it.
            var trace = tables.Pipeline(kernel: SdfKernel.GlassReflections);
            var answers = recording.Outputs[m_reflectionsOutput].Buffer!;

            BindCompute(pipeline: trace, recording: in recording, tables: tables, sets: m_sets);
            m_shadePlan.RecordIndirect(in recording, trace);
            recording.Recorder.TransitionBuffer(commandBufferHandle: recording.CommandBuffer, bufferHandle: answers.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        }
        for (var unit = (singleShade ? 0 : -1); unit < selection.Programs.Count; unit++) {
            var pipeline = unit < 0 ? selection.Pipeline(SdfKernel.Glass) : selection.Programs[unit].Pipeline(SdfKernel.Glass);

            BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets);
            m_shadePlan.RecordIndirect(in recording, pipeline);
        }
        return RenderGraphPackageOutcome.Drew;
    }
    public ulong ReadbackBytes => 0;
    public bool TryReadback(int slot, int index, out RenderGraphBufferReadback readback) { readback = default; return false; }
    public void Submitted(int slot) => m_shade.Submitted(slot: slot);
    public void Completed(int slot) => m_shade.Completed(slot: slot);
    public void Abandoned(int slot) => m_shade.Abandoned(slot: slot);

    // Writes, once per slot and tables, each port at the member its version reads or writes it through, and the tables'
    // dummy at the reactivity of a view that resolves nothing over time. A slot's ports stay the same storages for the
    // recorder's life.
    private void BindPorts(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var slot = recording.Slot;

        if (ReferenceEquals(objA: m_portTables[slot], objB: tables)) {
            return;
        }

        var bindings = m_context.Services.Bindings;
        var layout = SdfWorldInterfaces.GlassParameters.Layout;

        bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.LitImage), descriptorSetHandle: set, imageViewHandle: recording.Inputs[LitInput].ReadImage(latch: recording.Latch).ImageViewHandle);
        tables.WriteInterfaceBuffer(buffer: recording.Inputs[VisibilityInput].Buffer!, layout: layout, member: SdfWorldPackage.VisibilityRecords, set: set);
        bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.GlassVisibility), descriptorSetHandle: set, imageViewHandle: recording.Inputs[GlassTargetInput].ReadImage(latch: recording.Latch).ImageViewHandle);
        tables.WriteInterfaceBuffer(buffer: recording.Inputs[GlassSumsInput].Buffer!, layout: layout, member: SdfWorldPackage.GlassSums, set: set);
        tables.WriteInterfaceBuffer(buffer: recording.Inputs[ProbesInput].Buffer!, layout: layout, member: SdfWorldPackage.ViewsProbeRecords, set: set);
        bindings.WriteStorageImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.Output), descriptorSetHandle: set, imageViewHandle: recording.Outputs[0].ReadImage(latch: recording.Latch).ImageViewHandle);
        tables.WriteInterfaceBuffer(buffer: ((m_temporal ? recording.Outputs[1].Buffer : null) ?? tables.DummyBuffer), layout: layout, member: SdfWorldPackage.ReactivityWritten, set: set);
        tables.WriteInterfaceBuffer(buffer: recording.Outputs[m_tilesOutput].Buffer!, layout: layout, member: SdfWorldPackage.GlassTilesWritten, set: set);
        // The members only the glass tiles' upkeep reads or writes.
        tables.WriteInterfaceBuffer(buffer: tables.DummyBuffer, layout: layout, member: SdfWorldPackage.GlassSumsClearWritten, set: set);
        tables.WriteInterfaceBuffer(buffer: tables.DummyBuffer, layout: layout, member: SdfWorldPackage.GlassArgumentsWritten, set: set);
        // What a pane's mirror ray reads, or the tables' fillers where the fragment does not reflect.
        var filler = tables.SampledFiller.ImageViewHandle;

        bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.MeshVisibility), descriptorSetHandle: set,
            imageViewHandle: ((m_meshTargetInput >= 0) ? recording.Inputs[m_meshTargetInput].ReadImage(latch: recording.Latch).ImageViewHandle : filler));
        tables.WriteInterfaceBuffer(buffer: ((m_reflectionDepthInput >= 0) ? recording.Inputs[m_reflectionDepthInput].Buffer! : tables.DummyBuffer), layout: layout, member: SdfWorldPackage.ReflectionDepth, set: set);
        tables.WriteInterfaceBuffer(buffer: ((m_reflectionColorInput >= 0) ? recording.Inputs[m_reflectionColorInput].Buffer! : tables.DummyBuffer), layout: layout, member: SdfWorldPackage.ReflectionColor, set: set);
        tables.WriteInterfaceBuffer(buffer: ((m_reflectionsOutput >= 0) ? recording.Outputs[m_reflectionsOutput].Buffer! : tables.DummyBuffer), layout: layout, member: SdfWorldPackage.GlassReflectionsWritten, set: set);
        if (m_reflectionDepthInput < 0) {
            bindings.WriteSampledImage(arrayElement: 0, binding: m_sets.BindingOf(member: SdfWorldPackage.ReflectionHistory), descriptorSetHandle: set, imageViewHandle: filler);
            tables.WriteInterfaceBuffer(buffer: tables.DummyBuffer, layout: layout, member: SdfWorldPackage.HistorySurface, set: set);
        }
        m_history.Forget(slot: slot);
        m_portTables[slot] = tables;
    }
}
