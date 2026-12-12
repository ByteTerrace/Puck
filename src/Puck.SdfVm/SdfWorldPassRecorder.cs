using Puck.Hosting;
using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.Maths;

namespace Puck.SdfVm;

// One pass of an sdf.world instance (SdfWorldPasses): a part of the package's fragment, recorded into the instance's
// command buffer for the pass. Every part writes its pass block (SdfFrameBlock): the view's camera, the frame's levers,
// light count and curvature shading, the world's shared shadow cascades, the irradiance volume and the world values. Every
// compute part binds the residency's World set of the ring slot the frame's upload wrote, which holds its tables (the
// lights and the sky among them), and the world interface's pass group: the fragment storages its ports bind, the world's
// shadow layers (SdfWorldShadows, drawn by the residency's upload, never by a view) and, at every member nothing binds, a
// dummy of the residency's; the node's work counters for the frame slot, whose row it writes into its pass block; and the
// screens, whose host images are rewritten every frame. The mesh part draws the frame's mesh draws into its target through
// the mesh pipeline, with a set of its own per frame slot binding its pass block. A recorder records no barrier on the graph's resources:
// the planner's are the instance's, and the node's orders the work counters. The one exception is the mesh part's
// occlusion (SdfMeshOcclusion), which orders its own buffers and moves the mesh target between its two phases, leaving it
// in its attachment layout as the planner expects.
//
// The recording splits in two (IRenderGraphPackageEmitter): Decide changes, in pass order, whatever another pass of the
// instance, its commit or its residency reads, and keeps the values the draw needs in m_decided; Emit records them and may
// run beside the instance's other passes' emissions, so it reads only m_decided, the recorder's own state and the
// residency's staged tables and frame, and writes only the recorder's own state, its own sets and the command buffer.
internal sealed class SdfWorldPassRecorder : SdfViewRecorder, IRenderGraphPackageEmitter, IRenderGraphPackageReadback {
    // Views attribute analytic sky lighting by layer; the bins pass counts each bin's tiles (sdf-world-views-bins.comp.hlsl),
    // a row for every bin a plan gives a width (SdfShadeDispatch.PlanBins), so the quarter bins' rows count the tiles
    // whose rate qualified (sdf-views-rate.hlsli); the probe lookup counts what its slots gave up
    // (sdf-world-views-probes.comp.hlsl): in
    // `lights-rounded` the lights a slot's list had no room for, as steps, and in `groups-without-extras` the groups of
    // cells the pool had no room for, as steps, with the extra gathers they asked for, as texels; the reflection pass
    // counts each mirror ray, as a texel with its reads as steps, by what it answered, and the pixels it answers from them
    // with their re-aimed reads (SdfWorldPackage.ReflectionOutcomes).
    public IReadOnlyList<string> WorkDetails(in FrameContext context) => m_part switch {
        SdfWorldPackage.Parts.Views => ViewDetails(),
        SdfWorldPackage.Parts.Surface => SurfaceDetails,
        SdfWorldPackage.Parts.ViewsProbes => ProbeDetails,
        SdfWorldPackage.Parts.ViewsReflections => SdfWorldPackage.ReflectionOutcomes,
        SdfWorldPackage.Parts.GlassProbes => GlassProbeDetails,
        SdfWorldPackage.Parts.ViewsFilter => FilterDetails,
        SdfWorldPackage.Parts.ViewsBins => BinDetails,
        _ => [],
    };

    // Views counts reflected sky layers at their normal indices but never draws a sky field run.
    // Its first three rows count binned probe queries and scans, as steps in sdf-pixel-entry.
    private IReadOnlyList<string>? m_skyLabels;
    private string[] m_viewDetails = [];
    private IReadOnlyList<string> ViewDetails() {
        var labels = m_view.Residency.SkyDetails.Labels;

        if (!ReferenceEquals(labels, m_skyLabels)) {
            m_viewDetails = [.. labels];
            m_viewDetails[0] = "shared-rank-hits";
            m_viewDetails[1] = "slot-fallbacks";
            m_viewDetails[2] = "repeated-list-scans";
            m_skyLabels = labels;
        }
        return m_viewDetails;
    }

    // The surface pass's rate survey (SdfSurfaceRateDetail, sdf-views-rate.hlsli): the tiles it surveyed as steps and the hit
    // pixels that read the history as texels; then its occlusion jobs and its shadow jobs (SdfSurfaceAmbientDetail and
    // SdfSurfaceShadowDetail, sdf-surface-stage.hlsli): those a cell's representative took as steps and those a pixel no
    // cell matched took as texels, and for the shadows the jobs that searched and filtered a penumbra as sky evaluations.
    // Each shadow class reports its jobs as steps and lanes as texels. Filter lanes include wave padding.
    private static readonly string[] SurfaceDetails = ["rate-survey", "ambient-jobs", "shadow-jobs", "lit", "umbra", "opaque-filter", "optical-filter",
        "rate-miss", "rate-surface", "rate-moved", "rate-screen", "rate-lobe", "rate-history", "rate-still"];
    private static readonly string[] ProbeDetails = ["lights-rounded", "groups-without-extras"];
    private static readonly string[] GlassProbeDetails = [
        .. ProbeDetails, "near-gathers-reused", "near-gathers", "history-store-incomplete", "history-store-empty",
        "history-no-camera-grid", "history-geometry", "history-reach", "history-plane", "history-facing",
        "history-window", "history-empty", "history-projection", "glass-bounds",
    ];
    // In the order sdf-views-lights.hlsli names them (SdfViewsFilterDroppedDetail and the three after it); `rate-tiles`
    // counts the tiles that decided their rate as steps and those whose own survey qualified as texels. The remaining
    // rows partition surveyed tiles by verdict, with the tiles that carry a shading program as texels.
    private static readonly string[] FilterDetails = ["lights-dropped", "cluster-lights", "tiles-unpooled", "rate-tiles",
        "rate-plan", "rate-border", "rate-turn", "rate-own-miss", "rate-own-surface", "rate-own-moved",
        "rate-own-screen", "rate-own-lobe", "rate-own-history", "rate-neighbours", "rate-quarter"];
    // In bin order (SdfWorldPackage.ShadeBins): full rate, then the quarter twins (SdfWorldPackage.ShadeBinQuarter).
    private static readonly string[] BinDetails = ["no-program", "program", "no-program-quarter", "program-quarter"];
    // The world interface's scratch buffer members, each bound to the dummy unless a port binds it.
    private static readonly string[] ScratchMembers = [
        SdfWorldPackage.VisibilityRecords,
        SdfWorldPackage.VisibilityRecordsWritten,
        SdfWorldPackage.DrawThinning,
        SdfWorldPackage.DrawThinningWritten,
        SdfWorldPackage.ReactivityWritten,
        SdfWorldPackage.SampleAirWritten,
        SdfWorldPackage.MeshPyramid,
        SdfWorldPackage.MeshPyramidWritten,
        SdfWorldPackage.MeshShadowNearOptical,
        SdfWorldPackage.MeshShadowFarOptical,
        SdfWorldPackage.MeshShadowSecondOptical,
        SdfWorldPackage.MeshShadowNearBlocks,
        SdfWorldPackage.MeshShadowFarBlocks,
        SdfWorldPackage.MeshShadowSecondBlocks,
        SdfWorldPackage.MeshShadowDistantBlocks,
        SdfWorldPackage.ViewsFilterRecords,
        SdfWorldPackage.ViewsFilterRecordsWritten,
        SdfWorldPackage.ViewsProbeRecords,
        SdfWorldPackage.ViewsProbeRecordsWritten,
        SdfWorldPackage.ShadeTiles,
        SdfWorldPackage.ShadeTilesWritten,
        SdfWorldPackage.ShadeArgumentsWritten,
        SdfWorldPackage.HistorySurface,
        SdfWorldPackage.ViewsRateTiles,
        SdfWorldPackage.ViewsRateTilesWritten,
        SdfWorldPackage.ViewsProbeHistory,
        SdfWorldPackage.ViewsProbeHistoryWritten,
        SdfWorldPackage.ViewsReflections,
        SdfWorldPackage.ViewsReflectionsWritten,
        SdfWorldPackage.ReflectionPixels,
        SdfWorldPackage.ReflectionPixelsWritten,
        SdfWorldPackage.ReflectionDepth,
        SdfWorldPackage.ReflectionDepthWritten,
        SdfWorldPackage.ReflectionColorWritten,
        SdfWorldPackage.FieldColorsWritten,
        SdfWorldPackage.GlassSums,
        SdfWorldPackage.GlassTiles,
    ];
    // Each layer of the world's shared shadows (SdfWorldShadows) a compute pass samples: its entry, whether it is the exit
    // layer, and the binding.
    private static readonly (int Entry, bool Exit, uint Binding)[] CascadeBindings = [
        (SdfMeshShadowCascades.NearEntry, false, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowNear)),
        (SdfMeshShadowCascades.FarEntry, false, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowFar)),
        (SdfMeshShadowCascades.SecondEntry, false, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowSecond)),
        (SdfMeshShadowCascades.NearEntry, true, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowNearExit)),
        (SdfMeshShadowCascades.FarEntry, true, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowFarExit)),
        (SdfMeshShadowCascades.SecondEntry, true, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowSecondExit)),
        (SdfMeshShadowCascades.DistantEntry, false, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowDistant)),
        (SdfMeshShadowCascades.DistantEntry, true, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowDistantExit)),
        (SdfMeshShadowCascades.CoverEntry, false, SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshShadowCover)),
    ];
    // Each entry's glass extinction and the member a compute pass reads it through.
    private static readonly (int Entry, string Member)[] OpticalBindings = [
        (SdfMeshShadowCascades.NearEntry, SdfWorldPackage.MeshShadowNearOptical),
        (SdfMeshShadowCascades.FarEntry, SdfWorldPackage.MeshShadowFarOptical),
        (SdfMeshShadowCascades.SecondEntry, SdfWorldPackage.MeshShadowSecondOptical),
    ];
    // Each entry's block bounds, of the layers CascadeBindings binds, and the member a compute pass reads them through.
    private static readonly (int Entry, string Member)[] BlocksBindings = [
        (SdfMeshShadowCascades.NearEntry, SdfWorldPackage.MeshShadowNearBlocks),
        (SdfMeshShadowCascades.FarEntry, SdfWorldPackage.MeshShadowFarBlocks),
        (SdfMeshShadowCascades.SecondEntry, SdfWorldPackage.MeshShadowSecondBlocks),
        (SdfMeshShadowCascades.DistantEntry, SdfWorldPackage.MeshShadowDistantBlocks),
    ];
    private static readonly uint OutputBinding = SdfWorldTables.WorldBinding(member: SdfWorldPackage.Output);
    private static readonly uint MeshVisibilityBinding = SdfWorldTables.WorldBinding(member: SdfWorldPackage.MeshVisibility);
    private static readonly uint ScreenSourcesBinding = SdfWorldTables.WorldBinding(member: SdfWorldPackage.ScreenSources);
    private static readonly uint ReflectionHistoryBinding = SdfWorldTables.WorldBinding(member: SdfWorldPackage.ReflectionHistory);

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly string[] m_inputs;
    private readonly string[] m_outputs;
    // Whether the part reads the preceding resolve's history surface (SdfWorldPackage.WithRate's surface pass, the
    // reflection pass), whose planes follow the output extent, or the rate tiles a surface pass surveyed from it (the
    // views filter); its pass block then carries the output extent in viewsRate.zw, which sdfViewsRateDecides reads in both
    // the surface pass and the filter, so the two agree.
    private readonly bool m_readsRateHistory;
    // The cell edge of the reflection records the part reads or writes (SdfWorldPackage.WithReflections's views and
    // reflection passes), read from the records the graph allocated, which its pass block then carries
    // (SdfWorldPackage.ScreenReflections); zero for a part that touches none.
    private readonly uint m_reflectionCell;
    // The reflection tracing kernel's pushed index for each of its steps (SdfReflectTraceStep and the prefilter's in
    // sdf-world-views-reflections.comp.hlsl).
    private const uint ReflectionTraceStep = 0u;
    private const uint ReflectionPrefilterListedStep = 1u;
    private const uint ReflectionPrefilterAlwaysStep = 2u;
    // Whether the part is the pyramid pass of a fragment that reflects, which writes the reflection pyramid's levels above
    // a group's by atomics into words it clears first.
    private readonly bool m_writesReflectionDepth;
    // The history buffers the part reads or writes through members (SdfHistoryPorts).
    private readonly SdfHistoryPorts m_history;
    private readonly SdfWorldPasses m_owner;
    private readonly string m_part;
    private readonly bool m_resolved;
    // Whether the views pass's graph shades in bins (SdfWorldPasses.ShadesInBins); it records unsplit on a frame whose
    // plan does not bin.
    private readonly bool m_binned;

    // Which screen indices the residency binds.

    // A compute part's frame and pass sets, one of each per frame slot.
    private readonly RenderGraphPackageSets? m_sets;
    // Per frame slot: the tables the pass set's ports and dummies were written for, and each screen element's last written
    // view.
    private readonly SdfWorldTables?[] m_portTables;
    // Per frame slot, the shared shadows' binding revision the slot's pass set was written at.
    private readonly long[] m_portShadows;
    // Per frame slot, the counter buffer the slot's pass set binds: the node replaces a slot's buffer when its detail rows
    // grow, so the binding follows the buffer the recording names rather than the one the ports were first written with.
    private readonly IGpuBuffer?[] m_boundCounters;
    private readonly nint[][] m_screens;
    // The mesh part's pool, its set per frame slot and tables ring slot (MeshSetOf), and a framebuffer over each instance
    // of its target and depth.
    private readonly nint m_meshPool;

    private readonly nint[] m_meshSets = [];
    // The buffers each mesh set binds now: its mesh region, its dynamic transforms, its work counters, and the
    // visibility records, glass sums and glass tiles the glass pass reads, accumulates and marks (the dummy in every other
    // raster part).
    private readonly IGpuBuffer?[][] m_meshSetBuffers = [];

    // The glass raster pass's outputs by position (SdfWorldPackage.WithGlass): the glass sums, then the glass tiles.
    private const int GlassSumsOutput = 0;
    private const int GlassTilesOutput = 1;
    private const int OcclusionSetsPerMesh = 2;

    private readonly IReadOnlyList<IGpuImage> m_meshTargets = [];
    private readonly IGpuFramebuffer[] m_framebuffers = [];

    // The mesh part's occlusion (SdfMeshOcclusion): its state, the render pass its second phase draws in, loading what
    // the first drew, and per mesh set the occlusion's buffers and the target view the set binds.
    private readonly SdfMeshOcclusion? m_occlusion;
    private readonly IGpuRenderPass? m_lateRenderPass;

    // The framebuffers the mesh part's occlusion phase draws in, one per instance of its target, over the target and depth.
    private readonly IGpuFramebuffer[] m_lateFramebuffers = [];
    private readonly IGpuBuffer?[][] m_meshSetOcclusion = [];
    private readonly nint[] m_meshSetTargets = [];
    // Early and late compute sets beside each mesh set. Early binds a sampled filler while the target is an attachment;
    // late binds the target that RecordLate transitions for sampling. A descriptor remains valid even on a branch that
    // does not read it, and rewriting one shared set would change both recorded dispatches.
    private readonly nint[] m_occlusionSets = [];
    private readonly IGpuBuffer?[][] m_occlusionSetBuffers = [];
    private readonly nint[] m_occlusionSetTargets = [];
    // Whether each instance of the mesh part's target has been drawn or cleared once: a target drawn in no submitted frame
    // of this graph has no contents.
    private readonly bool[] m_targetsWritten = [];
    // Whether each instance's target last recorded a frame holding none of the part's draws, so it holds that recording's
    // clear and no hit a later frame's draw records could misname (PartDrawCount).
    private readonly bool[] m_targetsClear = [];

    // The target instance the latest recording writes, with whether it writes the clear of a frame holding none of the
    // part's draws. Only Submitted applies it to the two arrays above, and the node calls Submitted only once the
    // recording's submission reached the queue, so a recording whose submission never ran marks no target written or clear.
    private (int Index, bool Clear)? m_recordedTarget;
    private bool m_disposed;
    // What made the latest views render read external content, or null when nothing did.
    private string? m_sourceTaint;
    private bool m_readsHistory;
    private bool m_drawThinningInitialized;

    private readonly SdfWorldPickReadback? m_pick;
    private readonly SdfWorldPickReadback? m_diagnosticPick;
    // The field pass's band of tiles a frame, sized by its evaluations read back.
    private readonly SdfFieldBands? m_fieldBands;
    // The views filter pass's light-pool cursor, read back to fit the pool it allocates from.
    private readonly RenderGraphSlotReadback<(uint Width, uint Height)>? m_lightDemand;

    private SdfShadeDispatch? m_shadePlan;

    private readonly SdfShadeSlots m_shade;
    // Every per-slot holder above the part keeps (the shade selections, its readbacks, the occlusion's), each told of
    // every slot the node submits, completes or abandons.
    private readonly IRenderGraphSlotObserver[] m_slotObservers;

    // What the frame's decision chose for its emission.
    private struct Decided {
        public SdfWorldTables? Tables;
        // A raster part's draw.
        public bool Occlude;
        // Whether the mesh pass draws with its early-depth stage (SdfMeshRasterPass.SolidShaderStem): no fragment it draws
        // can be discarded.
        public bool Solid;
        public SdfMeshCull Cull;
        public SdfMeshDetail Detail;
        // The views pass's kernels, pinned for the recording's submission.
        public SdfShadeSelection Selection;
        public bool ComparesThinning;
    }
    private Decided m_decided;
    // The image each screen index samples this frame, which a compute part's decision took, or zero.
    private readonly nint[] m_screenImages = new nint[SdfWorldTables.MaxScreenSurfaces];

    public SdfWorldPassRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups, SdfWorldPasses owner, SdfWorldTables tables, SdfWorldView view) : base(owner: owner, instance: context.Instance, view: view) {
        m_context = context;
        m_shade = new SdfShadeSlots(slots: context.InFlightFrames, generation: context.Generation);
        m_owner = owner;
        m_part = (context.Part ?? throw new ArgumentException(message: $"Pass '{context.Pass}' runs no part of '{RenderGraphPackageCatalog.SdfWorld}'.", paramName: nameof(context)));
        // Port declarations are captured by graph planning, before the asynchronous build. The live frame may already
        // request another fade capacity when this recorder installs or follows a view.
        m_inputs = LocalNames(pass: context.Pass, part: m_part, ports: context.Inputs);
        m_outputs = LocalNames(pass: context.Pass, part: m_part, ports: context.Outputs);
        m_readsRateHistory = (m_inputs.Contains(value: SdfWorldPackage.Parts.HistorySurface) || m_inputs.Contains(value: SdfWorldPackage.Parts.RateTiles));
        m_reflectionCell = ReflectionCellOf(names: m_inputs, ports: context.Inputs) ?? ReflectionCellOf(names: m_outputs, ports: context.Outputs) ?? 0u;
        m_writesReflectionDepth = m_outputs.Contains(value: SdfWorldPackage.Parts.ReflectionDepth);
        m_history = new SdfHistoryPorts(inputs: m_inputs, outputs: m_outputs, slots: context.InFlightFrames);
        RefuseUnboundPorts(context: context);

        m_resolved = m_outputs.Contains(value: SdfWorldPackage.CurrentColor);
        m_binned = SdfWorldPasses.ShadesInBins(context: context);

        var slots = context.InFlightFrames;

        m_portTables = new SdfWorldTables?[slots];
        m_portShadows = new long[slots];
        m_boundCounters = new IGpuBuffer?[slots];
        m_screens = new nint[slots][];

        for (var slot = 0; (slot < slots); slot++) {
            m_screens[slot] = new nint[SdfWorldTables.MaxScreenSurfaces];
        }

        if (!IsMesh) {
            m_sets = new RenderGraphPackageSets(
                context: context,
                groupLayoutHandles: tables.Pipeline(kernel: SdfKernel.Surface).GroupLayoutHandles,
                groups: groups
            );

            if (string.Equals(a: m_part, b: SdfWorldPackage.Parts.Views, comparisonType: StringComparison.Ordinal)) {
                m_pick = new SdfWorldPickReadback(picker: owner.PickerOf(instance: context.Instance), context: context);
                m_diagnosticPick = new SdfWorldPickReadback(picker: owner.DiagnosticPickerOf(instance: context.Instance), context: context);
            }
            if (string.Equals(a: m_part, b: SdfWorldPackage.Parts.Field, comparisonType: StringComparison.Ordinal)) {
                m_fieldBands = new SdfFieldBands(context: context, view: view.Residency.FieldView);
            }
            if (string.Equals(a: m_part, b: SdfWorldPackage.Parts.ViewsFilter, comparisonType: StringComparison.Ordinal)) {
                m_lightDemand = owner.LightPoolOf(instance: context.Instance).DemandReadback(context: context);
            }
            m_slotObservers = [.. new IRenderGraphSlotObserver?[] { m_shade, m_pick, m_diagnosticPick, m_fieldBands, m_lightDemand }.OfType<IRenderGraphSlotObserver>()];

            return;
        }

        // The mesh and glass parts draw through the mesh interface's layout, whose one pass group holds the pass block the
        // world interface lays out and the mesh region: a set per frame slot and tables ring slot from a pool of its own,
        // its block bound to the frame slot's pass block buffer, two selection sets beside each, and a framebuffer over each
        // instance of its target and depth.
        var bindings = context.Services.Bindings;
        var sizes = default(GpuDescriptorPoolSizes);
        var sets = (slots * SdfWorldTables.FrameRingSize);

        for (var set = 0; (set < sets); set++) {
            sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.Mesh.Groups);
            for (var phase = 0; (phase < OcclusionSetsPerMesh); phase++) {
                sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.MeshOcclusion.Groups);
            }
        }

        m_meshPool = bindings.CreatePool(
            name: new GpuObjectName(
                owner: context.Instance,
                part: context.Pass
            ),
            sizes: sizes
        );

        try {
            m_meshSets = new nint[sets];
            m_meshSetBuffers = new IGpuBuffer?[sets][];
            m_meshSetOcclusion = new IGpuBuffer?[sets][];
            m_meshSetTargets = new nint[sets];
            m_occlusionSets = new nint[sets * OcclusionSetsPerMesh];
            m_occlusionSetBuffers = new IGpuBuffer?[sets * OcclusionSetsPerMesh][];
            m_occlusionSetTargets = new nint[sets * OcclusionSetsPerMesh];

            for (var set = 0; (set < sets); set++) {
                var slot = (set / SdfWorldTables.FrameRingSize);

                m_meshSetBuffers[set] = new IGpuBuffer?[SdfWorldTables.MeshSetBuffers];
                m_meshSetOcclusion[set] = new IGpuBuffer?[SdfWorldTables.MeshSetOcclusionBuffers];
                for (var phase = 0; (phase < OcclusionSetsPerMesh); phase++) {
                    var occlusionSet = ((set * OcclusionSetsPerMesh) + phase);

                    m_occlusionSetBuffers[occlusionSet] = new IGpuBuffer?[(SdfWorldTables.MeshSetBuffers + SdfWorldTables.MeshSetOcclusionBuffers)];
                    m_occlusionSets[occlusionSet] = bindings.AllocateSet(
                        descriptorSetLayoutHandle: tables.OcclusionPipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)],
                        name: new GpuObjectName(
                            detail: "occlusion group",
                            index: occlusionSet,
                            owner: context.Instance,
                            part: context.Pass
                        ),
                        poolHandle: m_meshPool
                    );
                    bindings.WriteConstantBuffer(
                        arrayElement: 0,
                        binding: 0,
                        bufferHandle: groups.PassBlocks[slot].BufferHandle,
                        bufferSize: groups.PassBlocks[slot].SizeBytes,
                        descriptorSetHandle: m_occlusionSets[occlusionSet]
                    );
                }

                m_meshSets[set] = bindings.AllocateSet(
                    descriptorSetLayoutHandle: tables.MeshPipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)],
                    name: new GpuObjectName(
                        detail: "mesh group",
                        index: set,
                        owner: context.Instance,
                        part: context.Pass
                    ),
                    poolHandle: m_meshPool
                );
                bindings.WriteConstantBuffer(
                    arrayElement: 0,
                    binding: 0,
                    bufferHandle: groups.PassBlocks[slot].BufferHandle,
                    bufferSize: groups.PassBlocks[slot].SizeBytes,
                    descriptorSetHandle: m_meshSets[set]
                );
            }

            if (IsGlass) {
                // The glass pass draws with no attachment, over the render extent the graph allocates at, which every
                // grid the pass records at lies inside (SdfMeshRasterPass.GlassRenderPass).
                m_framebuffers = [context.Services.RenderPassFactory.CreateFramebuffer(
                    colors: [],
                    depth: null,
                    extent: (context.Width, context.Height),
                    renderPass: tables.GlassRenderPass
                )];
            } else {
                m_meshTargets = groups.OutputImages[0];
                m_framebuffers = new IGpuFramebuffer[m_meshTargets.Count];
                m_targetsWritten = new bool[m_meshTargets.Count];
                m_targetsClear = new bool[m_meshTargets.Count];

                for (var index = 0; (index < m_framebuffers.Length); index++) {
                    m_framebuffers[index] = context.Services.RenderPassFactory.CreateFramebuffer(
                        colors: [m_meshTargets[index]],
                        depth: groups.OutputImages[1][index],
                        renderPass: tables.MeshRenderPass
                    );
                }
            }
            if (m_part == SdfWorldPackage.Parts.Mesh) {
                m_lateRenderPass = context.Services.RenderPassFactory.Create(
                    description: SdfMeshRasterPass.LateRenderPass,
                    name: new GpuObjectName(detail: "occlusion", owner: context.Instance, part: context.Pass)
                );
                m_lateFramebuffers = new IGpuFramebuffer[m_meshTargets.Count];

                for (var index = 0; (index < m_lateFramebuffers.Length); index++) {
                    m_lateFramebuffers[index] = context.Services.RenderPassFactory.CreateFramebuffer(
                        colors: [m_meshTargets[index]],
                        depth: groups.OutputImages[1][index],
                        renderPass: m_lateRenderPass
                    );
                }
            }
            m_occlusion = new SdfMeshOcclusion(buffers: context.Services.BufferFactory, owner: context.Instance, part: context.Pass, slots: slots, cascade: false, generation: context.Generation,
                sight: ((m_part == SdfWorldPackage.Parts.Mesh) ? owner.PortalSightOf(instance: context.Instance) : null));
            m_slotObservers = [m_shade, m_occlusion];
        } catch {
            foreach (var framebuffer in m_framebuffers) {
                framebuffer?.Dispose();
            }
            foreach (var framebuffer in m_lateFramebuffers) {
                framebuffer?.Dispose();
            }

            m_occlusion?.Dispose();
            m_lateRenderPass?.Dispose();

            bindings.DestroyPool(poolHandle: m_meshPool);

            throw;
        }
    }

    // Whether the part rasterizes the frame's mesh draws through the mesh pipeline: the mesh pass, or the glass pass, which
    // draws the glass draws alone. The shadows are the residency's, drawn by its upload (SdfWorldShadows).
    private bool IsMesh => (m_part is SdfWorldPackage.Parts.Mesh or SdfWorldPackage.Parts.Glass);
    // Whether the part reads each pixel's visibility record, its one input, and accumulates into the buffer that is its
    // third output: the glass pass.
    private bool IsGlass => (m_part is SdfWorldPackage.Parts.Glass);
    // Whether no fragment the mesh pass draws for a view can be discarded, so it draws with early depth: the frame holds no
    // preview copy (which a view whose preview range leaves it out discards, sdfStampFade) and no form band (whose front
    // cuts its run's draws, sdfMeshFormBandClip), and the view fades no slot below opaque (sdfStampFade) and clips no
    // volume (sdfViewClip), each read from what the pass block writes for the view. A frame that did not count its
    // previews may hold some.
    private static bool SolidMeshes(SdfFrame frame, SdfViewSnapshot view) =>
        ((frame.MeshPreviewCount == 0) && (frame.FormBands.Count == 0) &&
            ((view.StampFade.SlotCount <= 0) || (view.StampFade.Opacity >= 1f)) && (view.Clip.Depth <= 0f));
    // The interface every compute part's pass set is laid out by.
    private static ShaderInterfaceLayout PassLayout => SdfWorldInterfaces.WorldLayout;

    // The draws the part rasterizes: the glass draws for the glass pass, the opaque ones for the mesh pass.
    private uint PartDrawCount(SdfWorldTables tables) => (IsGlass ? tables.GlassDrawCount : tables.OpaqueDrawCount);

    // Whether a mesh frame holding none of the part's draws may skip: every target instance already holds the clear such a
    // frame records. A target that last drew hits keeps them when its part skips, and the surface pass reads a hit's draw
    // and triangle against draw records that may no longer hold their meshes. The glass passes skip by their own answer
    // instead (SdfWorldPasses.GlassSeen), which skips the shading pass that reads their target with them.
    private bool TargetsHoldClear => Array.TrueForAll(array: m_targetsClear, match: static clear => clear);

    // The index of the target instance a recording binds among the part's instances, or -1 for none of them.
    private int TargetIndexOf(IGpuImage? target) {
        for (var index = 0; (index < m_meshTargets.Count); index++) {
            if (ReferenceEquals(objA: m_meshTargets[index], objB: target)) {
                return index;
            }
        }

        return -1;
    }

    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;
        m_pick?.Dispose();
        m_diagnosticPick?.Dispose();
        m_fieldBands?.Dispose();
        m_lightDemand?.Dispose();
        foreach (var framebuffer in m_framebuffers) {
            framebuffer.Dispose();
        }
        foreach (var framebuffer in m_lateFramebuffers) {
            framebuffer.Dispose();
        }

        m_lateRenderPass?.Dispose();
        m_occlusion?.Dispose();

        if (m_meshPool != 0) {
            m_context.Services.Bindings.DestroyPool(poolHandle: m_meshPool);
        }

        m_shade.Release(releases: m_owner.ShadeReleases);
        LeaveView();
    }
    // A part skips a frame whose work it would not do, recording neither its work nor its planned barriers: the mesh part
    // a frame that draws no opaque mesh, and the glass passes one whose view sees no glass draw. The mesh part with no draws
    // still records until every instance of its target holds the clear such a frame records (TargetsHoldClear): before the
    // first bake lands, and after a frame that drew, whose hits a skipped frame would leave for the surface pass to read. No
    // part walks the field: the bake samples it as the residency's background GPU work (SdfMeshBakeGpuWork).
    public bool Skips(in FrameContext context) {
        switch (m_part) {
            case SdfWorldPackage.Parts.Mesh: {
                    var staged = m_view.Residency.Staged(context: in context);
                    var skips = ((PartDrawCount(tables: staged) == 0) && TargetsHoldClear);

                    if (skips) { m_owner.SkippedClearMeshTarget(instance: m_context.Instance, tables: staged); }
                    return skips;
                }
            // The glass raster skips a frame in which no glass draw meets the view's frustum (SdfWorldPasses.GlassSeen),
            // with the clear and the tiles pass; the shading pass, which reads their sums and target, then draws nothing.
            case SdfWorldPackage.Parts.Glass:
            case SdfWorldPackage.Parts.GlassProbes: {
                    return !m_owner.GlassSeen(instance: m_context.Instance, view: m_view, context: in context);
                }
            // The surface pass reads the pyramid only for a pixel the mesh covers, which a frame with no draws has none of.
            case SdfWorldPackage.Parts.Pyramid: {
                    return (m_view.Residency.Staged(context: in context).MeshDrawCount == 0);
                }
            // The filter and bins passes skip a frame whose views do not shade in bins (SdfWorldResidency.ShadesInBins).
            case SdfWorldPackage.Parts.ViewsFilter:
            case SdfWorldPackage.Parts.ViewsBins: {
                    return !m_view.Residency.ShadesInBins;
                }
            default:
                return false;
        }
    }
    public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) {
        var signature = m_owner.SignatureOf(instance: m_context.Instance, part: m_part, temporal: m_temporal, context: in context, reads: reads);

        return ((m_fieldBands is null) ? signature : m_fieldBands.Signature(signature: signature));
    }
    public ulong? InputSignature(string input, long generation) => unchecked((ulong)generation);
    public void Stood() { }

    private SdfMeshRowStamp m_previousMeshRows;
    private bool m_notedMeshRows;

    public void Submitted() {
        m_notedMeshRows = false;
        if (m_recordedTarget is { } recorded) {
            m_targetsWritten[recorded.Index] = true;
            m_targetsClear[recorded.Index] = recorded.Clear;
            m_recordedTarget = null;
        }
        if (m_part == SdfWorldPackage.Parts.Views) {
            m_owner.SubmittedTaint(m_context.Instance, m_sourceTaint, m_readsHistory);
        }
        if (m_part == SdfWorldPackage.Parts.Surface) { m_drawThinningInitialized = true; }
        if ((m_part == SdfWorldPackage.Parts.Views) && !m_resolved) { m_owner.MarkSampleRendered(instance: m_context.Instance); }
        m_fieldBands?.Recorded();
    }
    // Decides the pass's frame: everything the instance's later passes, its commit or its residency read (the rows and hits
    // it notes, the view's history, the shading plan it commits, the screens' leases) changes here, in pass order, and the
    // values the emission draws by are kept in m_decided.
    public RenderGraphPackageOutcome Decide(in RenderGraphPackageRecording recording) {
        m_recordedTarget = null;

        var residency = m_view.Residency;
        var tables = residency.Staged(context: recording.Context);

        // Cleared in place and given its one reference, rather than assigned a new struct, which copies every field with a
        // write barrier.
        m_decided = default;
        m_decided.Tables = tables;

        if (m_part == SdfWorldPackage.Parts.Mesh) {
            m_previousMeshRows = m_owner.NoteMeshRows(instance: m_context.Instance, stamp: tables.RowStamp);
            m_notedMeshRows = true;
        }

        m_owner.RecordHits(instance: m_context.Instance, part: m_part, tables: tables);
        var frame = residency.Frame!;
        var view = m_view.IndexIn(frame: frame);
        var width = recording.Width;
        var height = recording.Height;

        // The opaque mesh pass records every frame the view renders, so the glass decision counts the grid the view renders
        // now whether or not the frame sees glass.
        if ((m_part == SdfWorldPackage.Parts.Mesh) || IsGlass) {
            m_owner.NoteGlassExtent(instance: m_context.Instance, width: width, height: height);
        }
        residency.RequestExtent(height: recording.FrameHeight, width: recording.FrameWidth);
        SdfFrameBlock.Write(
            block: recording.PassBlock,
            frame: frame,
            height: height,
            selection: tables.ViewLightsOf(frame: frame, view: view),
            tables: tables.PassValues,
            view: view,
            width: width
        );
        var temporal = m_owner.TemporalOf(
            instance: m_context.Instance, tables: tables, view: m_view, width: recording.FrameWidth, height: recording.FrameHeight, debug: tables.PassValues.DebugMode, temporal: m_temporal, unread: recording.UnreadFrames, renderWidth: recording.RenderWidth, renderHeight: recording.RenderHeight
        );

        if (m_part == SdfWorldPackage.Parts.Views) {
            m_sourceTaint = (SdfWorldPasses.SourceTaintOf(frame: frame, packageFrame: residency.PackageFrame, tables: tables) ??SdfWorldPasses.ReadTaintOf(latch: recording.Latch, reads: recording.Reads));
            m_readsHistory = (m_temporal && temporal.HasPreviousView);
        }

        Span<System.Numerics.Vector4> windows = stackalloc System.Numerics.Vector4[SdfWorldPackage.ScreenSourceCount];

        m_owner.ScreenWindowsOf(residency: residency, tables: tables, view: view, windows: windows);
        SdfFrameBlock.WriteScreenWindows(block: recording.PassBlock, windows: windows);
        SdfFrameBlock.WriteTemporal(block: recording.PassBlock, jitter: temporal.Jitter, historyFrames: temporal.Frames, temporal: m_temporal, moved: temporal.Moving, trail: temporal.TrailOf(trail: frame.Views[view].Trail));
        var previousView = temporal.PreviousView;

        SdfFrameBlock.WritePreviousView(block: recording.PassBlock, view: previousView, valid: temporal.HasPreviousView);
        SdfFrameBlock.WriteDrawThinningFrame(block: recording.PassBlock, frame: m_owner.DrawThinningFrame);
        m_decided.ComparesThinning = ((m_part == SdfWorldPackage.Parts.Surface) && tables.HasThinnedDraws &&
            (frame.Views[view].Camera.Position != (temporal.HasPreviousView ? previousView.Camera.Position : default)));
        SdfFrameBlock.WriteScreenReflections(block: recording.PassBlock, cell: m_reflectionCell, steps: (uint)(frame.Settings.Reflections?.Steps ?? 0));

        if (m_readsRateHistory) {
            // The history planes follow the output extent. The visibility and probe cells follow the render grid.
            ShaderParameterWriter.WriteUInt32(recording.PassBlock, SdfFrameBlock.ViewsRate + 2 * sizeof(uint), recording.FrameWidth);
            ShaderParameterWriter.WriteUInt32(recording.PassBlock, SdfFrameBlock.ViewsRate + 3 * sizeof(uint), recording.FrameHeight);
        }
        SdfFrameBlock.WriteWorkCounterRow(
            block: recording.PassBlock,
            row: WorkCountersOf(recording: in recording).Row
        );
        SdfFrameBlock.WriteWorkCounterDetailRow(block: recording.PassBlock, row: recording.WorkDetailRow);

        if (m_pick is not null) {
            // Build ports carry the storage declaration; the recording carries the version this pass reads.
            m_pick.Prepare(slot: recording.Slot, width: width, height: height, frame: frame, heldVolumes: tables.HeldVolumesOf(frame: frame),
                visibility: recording.Inputs[InputIndexOf(member: SdfWorldPackage.VisibilityRecords)].Version,
                sample: new SdfReprojectionView(Camera: frame.Views[view].Camera, Jitter: temporal.Jitter, Width: width, Height: height),
                cut: frame.Views[view].CutRevision, rowStamp: m_owner.MeshRowsOf(instance: m_context.Instance));
            m_diagnosticPick?.Prepare(slot: recording.Slot, width: width, height: height, frame: frame, heldVolumes: tables.HeldVolumesOf(frame: frame),
                visibility: recording.Inputs[InputIndexOf(member: SdfWorldPackage.VisibilityRecords)].Version,
                sample: new SdfReprojectionView(Camera: frame.Views[view].Camera, Jitter: temporal.Jitter, Width: width, Height: height),
                cut: frame.Views[view].CutRevision, rowStamp: m_owner.MeshRowsOf(instance: m_context.Instance));
        }

        SdfFrameBlock.WriteMeshIrradiance(block: recording.PassBlock, volume: residency.MeshIrradianceParameters);
        // The world's shared cascades, each through the camera its layers were drawn from (SdfWorldShadows).
        SdfFrameBlock.WriteMeshShadows(block: recording.PassBlock, cascades: tables.CascadesOf(frame: frame, view: view));
        if (IsMesh) {
            m_owner.NoteDrawn(height: height, instance: m_context.Instance, part: m_part, width: width);
            m_decided.Occlude = (frame.MeshCull is SdfMeshCullLevel.Occlusion or SdfMeshCullLevel.Camera);
            m_decided.Solid = (!IsGlass && SolidMeshes(frame: frame, view: frame.Views[view]));
            m_decided.Cull = SdfWorldPasses.CullOf(frame: frame, height: height, view: view, width: width);
            // The glass pass's thickness is the sums of its own triangles' ray distances, so glass draws its own.
            m_decided.Detail = (IsGlass
                ? SdfMeshDetail.Finest
                : (frame.MeshDetail switch {
                    SdfMeshDetailLevel.Auto => SdfMeshDetail.Of(camera: frame.Views[view].Camera, displayHeight: recording.FrameHeight),
                    _ => SdfMeshDetail.Forced(level: (((int)frame.MeshDetail) - 1)),
                }));
        } else {
            DecideCompute(recording: in recording, tables: tables);
        }

        return RenderGraphPackageOutcome.Drew;
    }
    // Records what the frame's decision chose (Decide): only the recorder's own state, its own sets and the command buffer
    // change here, and the residency's staged tables and frame are only read, so the instance's passes emit side by side.
    public void Emit(in RenderGraphPackageRecording recording) {
        var tables = m_decided.Tables!;

        if (IsMesh) {
            RecordMesh(
                cull: in m_decided.Cull,
                detail: in m_decided.Detail,
                occlude: m_decided.Occlude,
                recording: in recording,
                tables: tables
            );
        } else {
            RecordCompute(
                recording: in recording,
                tables: tables
            );
        }
    }
    public bool TryReadback(int slot, int index, out RenderGraphBufferReadback readback) {
        // Each index takes the next prepared copy: the pick's, then the diagnostic pick's, or the field band's count, or
        // the views filter's light-pool cursor.
        readback = default;
        return ((m_pick is not null)
            ? (m_pick.Take(readback: out readback, slot: slot) || m_diagnosticPick!.Take(readback: out readback, slot: slot))
            : (((m_fieldBands is not null) && m_fieldBands.TakeReadback(readback: out readback, slot: slot))
                || ((m_lightDemand is not null) && m_lightDemand.Take(readback: out readback, slot: slot))));
    }

    public ulong ReadbackBytes => ((m_pick?.ReadbackBytes ?? 0UL) + (m_diagnosticPick?.ReadbackBytes ?? 0UL) + (m_fieldBands?.ReadbackBytes ?? 0UL)
        + (m_lightDemand?.ReadbackBytes ?? 0UL));

    public void Submitted(int slot) {
        foreach (var observer in m_slotObservers) { observer.Submitted(slot: slot); }
    }
    public void Completed(int slot) {
        foreach (var observer in m_slotObservers) { observer.Completed(slot: slot); }
    }
    public void Abandoned(int slot) {
        if (m_notedMeshRows) { _ = m_owner.NoteMeshRows(instance: m_context.Instance, stamp: m_previousMeshRows); m_notedMeshRows = false; }
        foreach (var observer in m_slotObservers) { observer.Abandoned(slot: slot); }
    }

    private int OutputIndexOf(string member) {
        for (var index = 0; (index < m_outputs.Length); index++) {
            if (WrittenMemberOf(version: m_outputs[index]) == member) {
                return index;
            }
        }
        throw new InvalidOperationException(message: $"Pass '{m_context.Pass}' has no output written through '{member}'.");
    }
    private int InputIndexOf(string member) {
        for (var index = 0; (index < m_inputs.Length); index++) {
            if (ReadMemberOf(version: m_inputs[index]) == member) {
                return index;
            }
        }
        throw new InvalidOperationException(message: $"Pass '{m_context.Pass}' has no input read through '{member}'.");
    }
    // The view follows the one the instance resolved this frame in place when its passes can record it
    // (SdfWorldPasses.CanFollow); one they cannot record rebuilds them instead. A counter change holds recording until
    // matching passes install. The ports and screens rebind for another residency's tables on this recording.
    private protected override void FollowedResidency() {
        foreach (var screens in m_screens) {
            Array.Clear(array: screens);
        }
    }
    // Decides a compute part's frame: the screens' images it samples (taking their leases), the views' and filter's
    // shading plans and the kernels they record with, the bins' committed plan in the pass block, and the tables' World
    // set, written now so the emission only binds it.
    private void DecideCompute(in RenderGraphPackageRecording recording, SdfWorldTables tables) {
        var residency = m_view.Residency;

        _ = residency.TakeScreenImages(images: m_screenImages, recording: in recording, shown: tables.ResidentScreens, tables: tables, view: m_view.View);
        switch (m_part) {
            case SdfWorldPackage.Parts.Views: {
                    // The views kernels are the residency's shading selection, pinned for this recording's submission. A
                    // binned graph's plan is the one whose arguments its bins pass last wrote (ShadePlanOf).
                    var selectedLights = tables.SelectedLightCountOf(frame: residency.Frame!, view: m_view.View);

                    m_shadePlan = (m_binned
                        ? m_owner.ShadePlanOf(instance: m_context.Instance, frame: residency.Frame!, width: recording.Width, height: recording.Height, tableLights: tables.Lights.Count, selectedLights: selectedLights)
                        : SdfShadeDispatch.For(previous: m_shadePlan, frame: residency.Frame!, view: m_view.IndexIn(frame: residency.Frame!), width: recording.Width, height: recording.Height,
                            tableLights: tables.Lights.Count, selectedLights: selectedLights, glass: false, tier: residency.ShadeTierOf(binned: false)));
                    m_decided.Selection = m_shade.RecordSelection(plan: m_shadePlan, residency: residency, slot: recording.Slot, tables: tables);
                    break;
                }
            case SdfWorldPackage.Parts.ViewsFilter: {
                    // The filter runs no program: one job of views' groups, whose pushed ordinal its entry remaps as views'
                    // does.
                    m_shadePlan = SdfShadeDispatch.ForEngine(previous: m_shadePlan, width: recording.Width, height: recording.Height);
                    m_lightDemand!.Prepare(slot: recording.Slot, sourceOffsetBytes: SdfShadeLightPool.CursorOffsetBytes,
                        state: (recording.Width, recording.Height), version: recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ShadeTilesWritten)].Version);
                    WriteCommittedBins(recording: in recording, residency: residency, tables: tables);
                    break;
                }
            case SdfWorldPackage.Parts.Field: {
                    var colours = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.FieldColorsWritten)];

                    m_fieldBands!.Decide(slot: recording.Slot,
                        tiles: checked((int)(recording.Width.CeilingDivide(divisor: SdfWorldPackage.FieldTileEdge) * recording.Height.CeilingDivide(divisor: SdfWorldPackage.FieldTileEdge))),
                        colours: colours.Version, colourBytes: colours.Buffer!.SizeBytes);
                    break;
                }
            case SdfWorldPackage.Parts.ViewsBins: {
                    WriteCommittedBins(recording: in recording, residency: residency, tables: tables);
                    break;
                }
        }
        _ = tables.WorldSet(slot: tables.CurrentSlot);
    }
    // Commits the view's plan for this frame (SdfWorldPasses.CommitShadePlan) and writes its bins' widths into the pass
    // block. The filter pass and the bins pass both write them from the one plan, so a quarter bin has a job whenever the
    // filter rates a tile into it: the filter rates a tile only while the plan records the quarter bins
    // (sdfViewsRateOpens), and the bins pass writes those bins' jobs at the same widths. A filter that records re-records
    // the bins pass, which reads what the filter wrote, so the two never record with different plans.
    private void WriteCommittedBins(in RenderGraphPackageRecording recording, SdfWorldResidency residency, SdfWorldTables tables) {
        var plan = m_owner.CommitShadePlan(instance: m_context.Instance, frame: residency.Frame!, width: recording.Width, height: recording.Height, tableLights: tables.Lights.Count,
            selectedLights: tables.SelectedLightCountOf(frame: residency.Frame!, view: m_view.View));

        SdfFrameBlock.WriteShadeBins(block: recording.PassBlock, plan: plan);
    }
    // Binds the pass set and dispatches the part's kernel: the pyramid one invocation a texel of its first level, and the
    // surface and views passes one invocation a pixel of the render extent.
    private void RecordCompute(in RenderGraphPackageRecording recording, SdfWorldTables tables) {
        var slot = recording.Slot;
        var set = m_sets!.PassSet(slot: slot);
        var recorder = recording.Recorder;
        var commandBuffer = recording.CommandBuffer;

        BindPorts(
            recording: in recording,
            set: set,
            tables: tables
        );
        m_history.Bind(
            layout: PassLayout,
            pass: m_context.Pass,
            recording: in recording,
            set: set,
            tables: tables
        );
        BindCounters(
            recording: in recording,
            set: set,
            tables: tables
        );
        BindScreens(
            recording: in recording,
            set: set,
            tables: tables
        );

        switch (m_part) {
            case SdfWorldPackage.Parts.Views: {
                    var selection = m_decided.Selection;

                    // A binned view's pixels each have one owner (sdfShadeOwnsBinned): the plain kernel every pixel no
                    // program shades, in every bin; the fixed interpreter only pending programs, so it is dispatched only
                    // while one is (SdfShadeSelection.Interprets); each ready permutation only pixels of its own identity.
                    // A plan priced below the residency's tier has the plain kernel own every pixel of the shaded bins
                    // instead (SdfShadeDispatch.OwnsAllBit), before its priced units overwrite theirs. Every kernel walks
                    // the bins' tile lists and skips a tile whose program word holds no pixel of its own before reading
                    // its visibility.
                    if (!m_shadePlan!.Binned) {
                        for (var unit = -1; unit < selection.Programs.Count; unit++) {
                            var pipeline = unit < 0 ? selection.Pipeline(SdfKernel.Views) : selection.Programs[unit].Pipeline(SdfKernel.Views);
                            BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
                            m_shadePlan.Record(pipeline: pipeline, recording: in recording);
                        }
                        return;
                    }
                    for (var unit = -2; unit < selection.Programs.Count; unit++) {
                        if ((unit == -1) && !selection.Interprets) { continue; }
                        var pipeline = (unit == -2) ? selection.Plain(SdfKernel.ViewsShade)
                            : (unit == -1) ? selection.Pipeline(SdfKernel.ViewsShade) : selection.Programs[unit].Pipeline(SdfKernel.ViewsShade);
                        // The owner whose tiles of the shaded bins the kernel walks (SdfWorldPackage.ShadeOwners): the
                        // plain kernel's and the interpreter's bits of a tile's program mask, or the unit's identity bit.
                        var owner = (unit == -2) ? System.Numerics.BitOperations.TrailingZeroCount(value: SdfShadeHlsl.TilePlain)
                            : (unit == -1) ? System.Numerics.BitOperations.TrailingZeroCount(value: SdfShadeHlsl.TileInterpreted) : selection.Programs[unit].Request.TileOwner;
                        var bound = false;

                        for (var bin = 0; bin < m_shadePlan.Bins.Count; bin++) {
                            var plain = SdfShadeDispatch.IsPlainBin(bin: bin);
                            // A plain bin holds no programmed pixel, so the plain kernel alone walks it.
                            if ((m_shadePlan.Bins[bin].Jobs == 0) || (plain && (unit != -2))) { continue; }
                            if (!bound) {
                                BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
                                bound = true;
                            }
                            m_shadePlan.RecordBin(bin: bin, owner: owner, pipeline: pipeline, recording: in recording, ownsAll: ((unit == -2) && !plain && selection.PlainOnly));
                        }
                    }
                    return;
                }
            case SdfWorldPackage.Parts.ViewsFilter: {
                    // The bins' counts and the light pool's cursor, which groups add to, start from zero: the view's header is
                    // cleared and nothing past it (SdfWorldPackage.ShadeTiles holds why every other word is written before
                    // it is read). The residency counts one viewport a view (SdfWorldResidency.CountsFor).
                    var bins = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ShadeTilesWritten)].Buffer!;
                    var pipeline = tables.Pipeline(kernel: SdfKernel.ViewsFilter);
                    var cleared = Math.Min(val1: bins.SizeBytes, val2: (SdfWorldPackage.ShadeTileHeaderWords * (ulong)sizeof(uint)));

                    recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: bins.BufferHandle, sizeBytes: cleared);
                    BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
                    m_shadePlan!.Record(pipeline: pipeline, recording: in recording);
                    return;
                }
            case SdfWorldPackage.Parts.ViewsReflections: {
                    // The tile survey (a group a render tile) lists the tiles any pixel of which may reflect, from a header
                    // cleared first; the tracing kernel's prefilter step (a group a 32 by 32 block of the history colour,
                    // which follows the output extent) writes the preceding frame's history colour into every level of the
                    // reflection colour where anything reads it; its tracing step (an invocation a cell of the records)
                    // traces one mirror ray a listed cell once every level is written; the answering kernel (an invocation
                    // a render pixel) answers each listed pixel from the cells about it once every record is written
                    // (sdf-views-reflections-stage.hlsli says why three kernels).
                    var colour = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ReflectionColorWritten)].Buffer!;
                    var records = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ViewsReflectionsWritten)].Buffer!;
                    var listed = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ReflectionTilesWritten)].Buffer!;
                    var survey = tables.Pipeline(kernel: SdfKernel.ViewsReflectionsTiles);
                    var trace = tables.Pipeline(kernel: SdfKernel.ViewsReflections);
                    var answer = tables.Pipeline(kernel: SdfKernel.ViewsReflectionsAnswer);
                    var block = (1u << (int)SdfWorldPackage.ReflectionColorLevels);

                    // The header of the one view a residency's view counts (SdfWorldResidency.CountsFor).
                    recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: listed.BufferHandle, sizeBytes: sizeof(uint));
                    BindCompute(pipeline: survey, recording: in recording, tables: tables, sets: m_sets!);
                    recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: survey.LayoutHandle, index: 0u,
                        groupCountX: recording.Width.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels),
                        groupCountY: recording.Height.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels));
                    recorder.OrderComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: listed.BufferHandle);
                    // The glass shading pass of a program that holds glass reads the levels too (SdfWorldPackage.WithGlass),
                    // whatever the views' tiles list, so its prefilter runs whatever the survey found.
                    var glassReads = (m_view.Residency.Frame?.Program.HasGlass ?? true);

                    BindCompute(pipeline: trace, recording: in recording, tables: tables, sets: m_sets!);
                    recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: trace.LayoutHandle,
                        index: (glassReads ? ReflectionPrefilterAlwaysStep : ReflectionPrefilterListedStep),
                        groupCountX: recording.FrameWidth.CeilingDivide(divisor: block), groupCountY: recording.FrameHeight.CeilingDivide(divisor: block));
                    recorder.OrderComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: colour.BufferHandle);
                    recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: trace.LayoutHandle, index: ReflectionTraceStep,
                        groupCountX: recording.Width.CeilingDivide(divisor: m_reflectionCell).CeilingDivide(divisor: SdfVisibility.GroupEdgePixels),
                        groupCountY: recording.Height.CeilingDivide(divisor: m_reflectionCell).CeilingDivide(divisor: SdfVisibility.GroupEdgePixels));
                    recorder.OrderComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: records.BufferHandle);
                    BindCompute(pipeline: answer, recording: in recording, tables: tables, sets: m_sets!);
                    recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: answer.LayoutHandle, index: 0u,
                        groupCountX: recording.Width.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels),
                        groupCountY: recording.Height.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels));
                    return;
                }
            case SdfWorldPackage.Parts.ViewsBins: {
                    // Step zero (one group) turns the counts into offsets and writes every job's arguments at the plan's
                    // widths (the pass block the decision wrote); step one (an invocation a tile) scatters the tiles once
                    // every offset is written.
                    var bins = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ShadeTilesWritten)].Buffer!;
                    var pipeline = tables.Pipeline(kernel: SdfKernel.ViewsBins);
                    var tiles = (recording.Width.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels) * recording.Height.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels));
                    BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
                    recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: 0u, groupCountX: 1u);
                    recorder.OrderComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: bins.BufferHandle);
                    recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: 1u,
                        groupCountX: Math.Clamp(tiles.CeilingDivide(divisor: 64u), 1u, 65535u));
                    return;
                }
            default: {
                    var pipeline = tables.Pipeline(kernel: m_part switch {
                        SdfWorldPackage.Parts.Pyramid => SdfKernel.MeshPyramid,
                        SdfWorldPackage.Parts.ViewsProbes => SdfKernel.ViewsProbes,
                        SdfWorldPackage.Parts.GlassProbes => SdfKernel.GlassProbes,
                        SdfWorldPackage.Parts.Field => SdfKernel.FieldView,
                        _ => SdfKernel.Surface,
                    });

                    var (x, y) = m_part switch {
                        // One invocation a texel of the pyramid's first level, half the extent rounded up.
                        SdfWorldPackage.Parts.Pyramid => (recording.Width.CeilingDivide(divisor: 2u).CeilingDivide(divisor: 8u), recording.Height.CeilingDivide(divisor: 2u).CeilingDivide(divisor: 8u)),
                        // One invocation a cell of the probe lookup, the extent over its rate rounded up.
                        SdfWorldPackage.Parts.ViewsProbes or SdfWorldPackage.Parts.GlassProbes => (recording.Width.CeilingDivide(divisor: SdfWorldPackage.ViewsProbeRate).CeilingDivide(divisor: SdfVisibility.GroupEdgePixels), recording.Height.CeilingDivide(divisor: SdfWorldPackage.ViewsProbeRate).CeilingDivide(divisor: SdfVisibility.GroupEdgePixels)),
                        // One invocation a render pixel, a group a tile of the field pass.
                        SdfWorldPackage.Parts.Field => (recording.Width.CeilingDivide(divisor: SdfWorldPackage.FieldTileEdge), recording.Height.CeilingDivide(divisor: SdfWorldPackage.FieldTileEdge)),
                        _ => (recording.Width.CeilingDivide(divisor: SdfWorldPackage.SurfaceTileEdge), recording.Height.CeilingDivide(divisor: SdfWorldPackage.SurfaceTileEdge)),
                    };

                    if (m_writesReflectionDepth) {
                        // The levels above a group's own and their planes start from zero, the nearest of nothing and no
                        // child, before any group gathers into them (sdf-mesh-pyramid.comp.hlsl).
                        var depth = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ReflectionDepthWritten)].Buffer!;
                        var (first, end) = SdfWorldPackage.ReflectionDepthGathered(width: recording.Width, height: recording.Height);

                        recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: depth.BufferHandle, sizeBytes: ((end - first) * sizeof(uint)), offsetBytes: (first * sizeof(uint)));
                    }
                    if (m_part is SdfWorldPackage.Parts.ViewsProbes or SdfWorldPackage.Parts.GlassProbes) {
                        // The pool's count of extra slots starts from zero before any group takes one, and so does the
                        // count of misses before any group lists one; each follows the records' planes
                        // (sdfViewsProbePoolWord and sdfViewsProbeMissWord in sdf-views-probes.hlsli).
                        var records = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ViewsProbeRecordsWritten)].Buffer!;
                        var plane = ((records.SizeBytes / sizeof(uint)) / SdfWorldPackage.ViewsProbeWords);
                        var misses = (plane * ((SdfWorldPackage.ViewsProbeRecordWords + SdfWorldPackage.ViewsProbePoolWords) + SdfWorldPackage.ViewsProbeMixWords));

                        recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: records.BufferHandle, sizeBytes: sizeof(uint), offsetBytes: ((plane * SdfWorldPackage.ViewsProbeRecordWords) * sizeof(uint)));
                        recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: records.BufferHandle, sizeBytes: sizeof(uint), offsetBytes: (misses * sizeof(uint)));
                    }
                    if (m_fieldBands is not null) {
                        // The band's evaluation count starts from zero, and the whole of the colours with it on the band
                        // that first writes them, so a tile not yet swept shows nothing (SdfFieldBands).
                        var colours = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.FieldColorsWritten)].Buffer!;
                        var band = m_fieldBands.Band;
                        var counterBytes = (ulong)(SdfWorldPackage.FieldCounterWords * sizeof(uint));

                        if (band.Tiles == 0) { return; }
                        recorder.ClearComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: colours.BufferHandle,
                            sizeBytes: (band.Clear ? colours.SizeBytes : counterBytes), offsetBytes: (band.Clear ? 0UL : (colours.SizeBytes - counterBytes)));
                        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
                        recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: band.First, groupCountX: band.Tiles);
                        return;
                    }
                    if (m_part == SdfWorldPackage.Parts.Surface) {
                        RecordDrawThinning(recording: in recording, tables: tables);
                    }
                    BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
                    if (m_part == SdfWorldPackage.Parts.GlassProbes) {
                        // A group for each block of tiles the glass tiles pass listed, from the arguments' last record
                        // (passes/sdf-glass-tiles.comp.hlsl).
                        var arguments = (recording.Arguments ?? throw new InvalidOperationException(message: "The glass probe lookup records with no indirect arguments."));
                        var records = (arguments.SizeBytes / ShaderPipelineDispatch.ArgumentBytes);

                        recorder.DispatchIndirect(commandBufferHandle: commandBuffer, argumentBufferHandle: arguments.BufferHandle,
                            argumentBufferOffset: ((records - SdfWorldPackage.GlassProbeArgumentsRecord) * ShaderPipelineDispatch.ArgumentBytes));
                    } else {
                        recorder.Dispatch(
                            commandBufferHandle: commandBuffer,
                            groupCountX: x,
                            groupCountY: y,
                            groupCountZ: 1
                        );
                    }
                    if (m_part is SdfWorldPackage.Parts.ViewsProbes or SdfWorldPackage.Parts.GlassProbes) {
                        RecordProbeGathers(commandBuffer: commandBuffer, recording: in recording, recorder: recorder, tables: tables);
                    }
                    return;
                }
        }
    }
    private void RecordDrawThinning(in RenderGraphPackageRecording recording, SdfWorldTables tables) {
        var buffer = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.DrawThinningWritten)].Buffer!;
        var recorder = recording.Recorder;
        var command = recording.CommandBuffer;

        if (!m_decided.ComparesThinning) {
            if (!m_drawThinningInitialized) {
                recorder.ClearComputeBuffer(commandBufferHandle: command, bufferHandle: buffer.BufferHandle,
                    sizeBytes: ((ulong)SdfWorldPackage.DrawThinningHeaderWords * sizeof(uint)));
            }
            return;
        }

        var pipeline = tables.Pipeline(kernel: SdfKernel.DrawThinning);
        var words = ((buffer.SizeBytes / sizeof(uint)) - SdfWorldPackage.DrawThinningHeaderWords);
        var draws = (uint)Math.Min(val1: ((ulong)tables.MeshDrawCount), val2: (words * 32UL));
        var groups = Math.Max(val1: 1u, val2: draws.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupSize));

        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
        recorder.Dispatch(commandBufferHandle: command, groupCountX: Math.Min(val1: groups, val2: SdfKernelInterfaces.MeshSelectionGroupsPerRow),
            groupCountY: groups.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupsPerRow), groupCountZ: 1u);
        recorder.OrderComputeBuffer(commandBufferHandle: command, bufferHandle: buffer.BufferHandle);
    }
    // The mesh set a frame slot draws through while the tables upload into their current ring slot. The tables' ring and
    // the frame slots' turn at different lengths, so a set per pair keeps each set's buffers those of one ring slot, and
    // a set never rewrites what it binds once written.
    private static int MeshSetOf(int slot, SdfWorldTables tables) =>
        ((slot * SdfWorldTables.FrameRingSize) + tables.CurrentSlot);
    // Selects draws and levels on the GPU, then draws one indirect phase (two for opaque occlusion), pulling triangles
    // from the shared mesh region. A frame with no draws records the render pass alone, which clears the target; the glass
    // pass has no target, and draws over the recording's grid inside its framebuffer.
    // The probe lookup's second step: the gathers kernel, groups whose lanes stride the misses the lookup listed, each
    // gathered, kept in the history and resolved into its slot (passes/sdf-probe-lookup-stage.hlsli). It reads the
    // misses and the extra slots each cell's record names, which the lookup wrote, so the records are ordered between the
    // two. The history needs no order: the gathers kernel writes only the entries of the representatives the lookup
    // listed, which the lookup wrote nothing to, and neither step reads the history it writes. The history is bound
    // through the pass's history ports (SdfHistoryPorts), not found among the outputs by member.
    private void RecordProbeGathers(nint commandBuffer, in RenderGraphPackageRecording recording, IGpuRecorder recorder, SdfWorldTables tables) {
        var pipeline = tables.Pipeline(kernel: ((m_part == SdfWorldPackage.Parts.GlassProbes) ? SdfKernel.GlassProbeGathers : SdfKernel.ViewsProbeGathers));
        var records = recording.Outputs[OutputIndexOf(member: SdfWorldPackage.ViewsProbeRecordsWritten)].Buffer!;

        recorder.OrderComputeBuffer(commandBufferHandle: commandBuffer, bufferHandle: records.BufferHandle);
        BindCompute(pipeline: pipeline, recording: in recording, tables: tables, sets: m_sets!);
        recorder.Dispatch(commandBufferHandle: commandBuffer, groupCountX: SdfWorldPackage.ViewsProbeGatherGroupsOf(recordsWords: (records.SizeBytes / sizeof(uint))), groupCountY: 1, groupCountZ: 1);
    }
    private void RecordMesh(in RenderGraphPackageRecording recording, SdfWorldTables tables, in SdfMeshCull cull, in SdfMeshDetail detail, bool occlude) {
        var count = tables.MeshDrawCount;
        var slot = recording.Slot;
        var recorder = recording.Recorder;
        var commandBuffer = recording.CommandBuffer;
        var pipeline = (IsGlass ? tables.GlassPipeline : (m_decided.Solid ? tables.MeshSolidPipeline : tables.MeshPipeline));
        var meshSet = MeshSetOf(slot: slot, tables: tables);
        var target = (IsGlass ? null : recording.Outputs[0].Owned!);
        var framebuffer = m_framebuffers[0];
        var lateFramebuffer = ((m_lateFramebuffers.Length > 0) ? m_lateFramebuffers[0] : null);
        var occlusion = ((count > 0) ? m_occlusion : null);
        // Only the mesh pass culls by occlusion: the glass pass draws what lies before the opaque hit.
        var twoPhase = (occlude && (m_part == SdfWorldPackage.Parts.Mesh));
        var targetIndex = TargetIndexOf(target: target);

        if (targetIndex >= 0) {
            framebuffer = m_framebuffers[targetIndex];
            lateFramebuffer = ((m_lateFramebuffers.Length > 0) ? m_lateFramebuffers[targetIndex] : null);
            m_recordedTarget = (targetIndex, (PartDrawCount(tables: tables) == 0));
        }

        // A frame holding none of the part's draws certifies its target clear (m_recordedTarget), so later empty frames
        // skip: it clears the whole allocation, since the render grid can later grow within it and a render pass clears
        // only its area.
        var area = (((target is not null) && (PartDrawCount(tables: tables) == 0))
            ? new GpuPixelRect(Height: target.Height, Width: target.Width, X: 0, Y: 0)
            : new GpuPixelRect(Height: recording.Height, Width: recording.Width, X: 0, Y: 0));

        SelectDraws(cull: in cull, detail: in detail, meshSet: meshSet, occlusion: occlusion, recording: in recording, tables: tables, target: target, twoPhase: twoPhase);

        var set = m_meshSets[meshSet];

        recorder.BeginRenderPass(area: area, commandBufferHandle: commandBuffer, framebuffer: framebuffer);
        if (occlusion is not null) {
            // The first phase: what the previous frame found visible, and every draw no host box bounds.
            RecordMeshPhase(commandBuffer: commandBuffer, phase: 0, pipeline: pipeline, recorder: recorder, selection: occlusion, set: set);
        }
        recorder.EndRenderPass(commandBufferHandle: commandBuffer);

        // Only the mesh pass, which has a target, draws in two phases.
        if (twoPhase && (target is not null) && (occlusion is not null) && (occlusion.CandidateCount > 0)) {
            occlusion.RecordLate(commandBuffer: commandBuffer, pipeline: tables.OcclusionPipeline, recorder: recorder, set: m_occlusionSets[((meshSet * OcclusionSetsPerMesh) + 1)], target: target.ImageHandle);
            recorder.BeginRenderPass(area: area, commandBufferHandle: commandBuffer, framebuffer: lateFramebuffer!);
            RecordMeshPhase(commandBuffer: commandBuffer, phase: 1, pipeline: pipeline, recorder: recorder, selection: occlusion, set: set);
            recorder.EndRenderPass(commandBufferHandle: commandBuffer);
        }
    }
    // Writes a mesh set's tables and counters, stages the selection's draws into it and records the selection's first
    // step: the set and its two selection sets are one group's (meshSet), and `target` is the image the selection's second
    // phase samples, none for the glass pass, which draws in one phase.
    private void SelectDraws(in RenderGraphPackageRecording recording, SdfWorldTables tables, SdfMeshOcclusion? occlusion, int meshSet, IGpuImage? target, in SdfMeshCull cull,
        in SdfMeshDetail detail, bool twoPhase) {
        if (tables.MeshDrawCount == 0) {
            return;
        }

        var set = m_meshSets[meshSet];

        tables.WriteMeshTables(
            bound: m_meshSetBuffers[meshSet],
            set: set,
            slot: tables.CurrentSlot
        );
        tables.WriteMeshWorkCounters(
            bound: ref m_meshSetBuffers[meshSet][SdfWorldTables.MeshSetCounters],
            counters: WorkCountersOf(recording: in recording).Buffer,
            set: set
        );
        // The glass pass reads each pixel's opaque hit, its one input, and accumulates into the glass sums, its first
        // output, through the raster accumulation binding; the mesh pass binds the dummy at both.
        tables.WriteMeshBuffer(
            bound: ref m_meshSetBuffers[meshSet][SdfWorldTables.MeshSetVisibility],
            buffer: (IsGlass ? recording.Inputs[0].Buffer! : tables.DummyBuffer),
            member: SdfWorldPackage.VisibilityRecords,
            set: set
        );
        tables.WriteMeshAccumulation(
            bound: ref m_meshSetBuffers[meshSet][SdfWorldTables.MeshSetGlassSums],
            buffer: (IsGlass ? recording.Outputs[GlassSumsOutput].Buffer! : tables.DummyBuffer),
            set: set
        );
        // The glass pass marks every tile it accumulates into in the glass tiles, its second output, and writes the slot
        // it claims for the tile there.
        tables.WriteMeshBuffer(
            bound: ref m_meshSetBuffers[meshSet][SdfWorldTables.MeshSetGlassTiles],
            buffer: (IsGlass ? recording.Outputs[GlassTilesOutput].Buffer! : tables.DummyBuffer),
            member: SdfWorldPackage.GlassTilesWritten,
            set: set
        );

        // The raster set binds dummies at the compute-only members and reads the command identity alias. The
        // selection kernel's own sets bind its writable state and each phase's sampled target.
        SdfMeshOcclusion.Unbind(bound: m_meshSetOcclusion[meshSet], boundTarget: ref m_meshSetTargets[meshSet], first: 0, set: set, tables: tables);

        if (occlusion is null) {
            return;
        }

        var frame = m_view.Residency.Frame!;
        var view = m_view.SnapshotIn(frame: frame);

        occlusion.Stage(tables: tables, count: tables.MeshDrawCount, height: recording.RenderHeight, width: recording.RenderWidth, slot: recording.Slot, cull: in cull, detail: in detail, held: tables.HoldsFrame, glass: IsGlass, occlude: twoPhase,
            audience: view.Audience, camera: view.Camera);
        occlusion.BindDraws(tables: tables, set: set, bound: m_meshSetOcclusion[meshSet]);
        for (var phase = 0; (phase < OcclusionSetsPerMesh); phase++) {
            var index = ((meshSet * OcclusionSetsPerMesh) + phase);
            var occlusionSet = m_occlusionSets[index];
            var bound = m_occlusionSetBuffers[index];

            tables.WriteMeshTables(bound: bound, set: occlusionSet, slot: tables.CurrentSlot);
            tables.WriteMeshWorkCounters(bound: ref bound[SdfWorldTables.MeshSetCounters], counters: WorkCountersOf(recording: in recording).Buffer, set: occlusionSet);
            tables.WriteMeshBuffer(bound: ref bound[SdfWorldTables.MeshSetVisibility], buffer: tables.DummyBuffer, member: SdfWorldPackage.VisibilityRecords, set: occlusionSet);
            tables.WriteMeshAccumulation(bound: ref bound[SdfWorldTables.MeshSetGlassSums], buffer: tables.DummyBuffer, set: occlusionSet);
            tables.WriteMeshBuffer(bound: ref bound[SdfWorldTables.MeshSetGlassTiles], buffer: tables.DummyBuffer, member: SdfWorldPackage.GlassTilesWritten, set: occlusionSet);
            occlusion.Bind(bound: bound, boundTarget: ref m_occlusionSetTargets[index], first: SdfWorldTables.MeshSetBuffers, set: occlusionSet, tables: tables,
                target: ((twoPhase && (phase != 0) && (target is not null)) ? target.ImageViewHandle : tables.SampledFiller.ImageViewHandle));
        }
        occlusion.RecordEarly(commandBuffer: recording.CommandBuffer, pipeline: tables.OcclusionPipeline, recorder: recording.Recorder, set: m_occlusionSets[(meshSet * OcclusionSetsPerMesh)]);
    }
    // Binds one raster phase and consumes its existing counted arguments.
    private static void RecordMeshPhase(IGpuPipeline pipeline, IGpuRecorder recorder, nint commandBuffer, nint set, SdfMeshOcclusion selection, int phase) {
        recorder.BindPipeline(
            bindPoint: GpuBindPoint.Graphics,
            commandBufferHandle: commandBuffer,
            pipelineHandle: pipeline.Handle
        );
        recorder.BindDescriptorSet(
            bindPoint: GpuBindPoint.Graphics,
            commandBufferHandle: commandBuffer,
            descriptorSetHandle: set,
            group: ((uint)ShaderInterfaceGroup.Pass),
            pipelineLayoutHandle: pipeline.LayoutHandle
        );
        selection.RecordDraws(commandBuffer: commandBuffer, phase: phase, pipeline: pipeline, recorder: recorder);
    }
    private void BindCounters(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var counters = WorkCountersOf(recording: in recording).Buffer;

        if (ReferenceEquals(objA: m_boundCounters[recording.Slot], objB: counters)) {
            return;
        }

        tables.WriteInterfaceBuffer(buffer: counters, layout: PassLayout, member: ShaderWorkCounters.Buffer, set: set);
        m_boundCounters[recording.Slot] = counters;
    }
    // Writes, once per slot, every storage the pass's ports bind at the member its access reads or writes it through, the
    // world's shared shadow layers (SdfWorldShadows) at theirs, and the tables' dummy and fillers at every member nothing
    // binds. The storages a slot resolves stay the instance's for the recorder's life; the shadow layers are written again
    // whenever the shadows allocate anew or the view reads another anchor (SdfWorldShadows.BindingRevisionOf).
    private void BindPorts(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) {
        var slot = recording.Slot;
        var shadows = tables.Shadows;
        var view = m_view.View;
        var shadowRevision = (shadows?.BindingRevisionOf(view: view) ?? -1L);

        if (ReferenceEquals(objA: m_portTables[slot], objB: tables) && (m_portShadows[slot] == shadowRevision)) {
            return;
        }

        var bindings = tables.Bindings;
        var layout = PassLayout;
        var output = tables.StorageFiller.ImageViewHandle;
        var meshVisibility = tables.SampledFiller.ImageViewHandle;

        foreach (var member in ScratchMembers) {
            tables.WriteInterfaceBuffer(buffer: tables.DummyBuffer, layout: layout, member: member, set: set);
        }

        for (var port = 0; (port < m_inputs.Length); port++) {
            var name = m_inputs[port];
            var bound = recording.Inputs[port];

            if (bound.Buffer is { } buffer) {
                if (!SdfHistoryPorts.IsHistory(version: name) && (ReadMemberOf(version: name) is { } member)) {
                    tables.WriteInterfaceBuffer(buffer: buffer, layout: layout, member: member, set: set);
                }
            } else if (name is SdfWorldPackage.Parts.MeshTarget) {
                meshVisibility = bound.ReadImage(latch: recording.Latch).ImageViewHandle;
            }
        }
        for (var port = 0; (port < m_outputs.Length); port++) {
            var name = m_outputs[port];
            var bound = recording.Outputs[port];

            if (bound.Buffer is { } buffer) {
                if (!SdfHistoryPorts.IsHistory(version: name) && (WrittenMemberOf(version: name) is { } member)) {
                    tables.WriteInterfaceBuffer(buffer: buffer, layout: layout, member: member, set: set);
                }
            } else if (bound.Kind == ShaderPipelineResourceKind.Image) {
                output = bound.ReadImage(latch: recording.Latch).ImageViewHandle;
            }
        }
        foreach (var (entry, member) in OpticalBindings) {
            if (shadows?.OpticalOf(view: view, entry: entry) is { } optical) {
                tables.WriteInterfaceBuffer(buffer: optical, layout: layout, member: member, set: set);
            }
        }
        foreach (var (entry, member) in BlocksBindings) {
            if (shadows?.BlocksOf(view: view, entry: entry) is { } blocks) {
                tables.WriteInterfaceBuffer(buffer: blocks, layout: layout, member: member, set: set);
            }
        }

        m_boundCounters[slot] = null;
        m_history.Forget(slot: slot);
        m_portTables[slot] = tables;
        m_portShadows[slot] = shadowRevision;

        bindings.WriteStorageImage(
            arrayElement: 0,
            binding: OutputBinding,
            descriptorSetHandle: set,
            imageViewHandle: output
        );
        bindings.WriteSampledImage(
            arrayElement: 0,
            binding: MeshVisibilityBinding,
            descriptorSetHandle: set,
            imageViewHandle: meshVisibility
        );
        // The reflection pass's history colour is a history port (SdfHistoryPorts), bound after this; every other part
        // samples nothing there.
        bindings.WriteSampledImage(arrayElement: 0, binding: ReflectionHistoryBinding, descriptorSetHandle: set, imageViewHandle: tables.SampledFiller.ImageViewHandle);
        foreach (var (entry, exit, binding) in CascadeBindings) {
            bindings.WriteSampledImage(arrayElement: 0, binding: binding, descriptorSetHandle: set,
                imageViewHandle: (shadows?.ViewOf(view: view, entry: entry, exit: exit, filler: tables.SampledFiller.ImageViewHandle) ?? tables.SampledFiller.ImageViewHandle));
        }
        Array.Clear(array: m_screens[slot]);
    }
    // Writes each declared screen's image, which the decision took (DecideCompute), into the slot's pass set.
    private void BindScreens(in RenderGraphPackageRecording recording, nint set, SdfWorldTables tables) =>
        SdfWorldResidency.WriteScreenImages(images: m_screenImages, bindings: tables.Bindings,
            binding: ScreenSourcesBinding, set: set, filler: tables.SampledFiller.ImageViewHandle, bound: m_screens[recording.Slot]);
    // Where a part counts its march steps and texels written: every one counts
    // (RenderGraphFragmentPass.CountsKernelWork), so its node always hands it a row.
    private GpuKernelCounterRow WorkCountersOf(in RenderGraphPackageRecording recording) =>
        (recording.WorkCounters ?? throw new InvalidOperationException(message: $"Pass '{m_context.Pass}' counts its kernels' work, but its recording carries no work counters."));
    // Refuses, as the graph builds, a buffer port its pass would leave at the tables' filler: BindPorts writes the filler at
    // every scratch member first and the ports over it, so a port whose name reaches no member (ReadMemberOf,
    // WrittenMemberOf) would leave the kernel reading the filler in place of a storage its pass declares. The ports other
    // doors bind are the history (SdfHistoryPorts), the environment's buffers the graph orders the views after, which
    // the World set binds, and the glass raster's sums and tiles (RecordMesh, WriteMeshAccumulation).
    private void RefuseUnboundPorts(RenderGraphPackageRecorderContext context) {
        for (var port = 0; (port < m_inputs.Length); port++) {
            var name = m_inputs[port];

            if ((context.Inputs[port].Kind == ShaderPipelineResourceKind.Buffer) && !SdfHistoryPorts.IsHistory(version: name) &&
                (name is not (SdfSkyEnvironmentGraph.Input or SdfSkyEnvironmentGraph.MapInput or SdfSkyEnvironmentGraph.ScreensInput)) &&
                (ReadMemberOf(version: name) is null)) {
                throw new InvalidOperationException(message: $"Pass '{context.Pass}' reads the buffer '{name}' through no member of its interface, so its kernel would read the tables' filler in its place.");
            }
        }
        if (IsGlass) {
            return;
        }
        for (var port = 0; (port < m_outputs.Length); port++) {
            var name = m_outputs[port];

            if ((context.Outputs[port].Kind == ShaderPipelineResourceKind.Buffer) && !SdfHistoryPorts.IsHistory(version: name) &&
                (WrittenMemberOf(version: name) is null)) {
                throw new InvalidOperationException(message: $"Pass '{context.Pass}' writes the buffer '{name}' through no member of its interface, so its kernel would write the tables' filler in its place.");
            }
        }
    }
    // The member a pass reads a fragment buffer through, or null for one it reads through no member.
    private static string? ReadMemberOf(string version) => version switch {
        SdfWorldPackage.Parts.Visibility => SdfWorldPackage.VisibilityRecords,
        SdfWorldPackage.Parts.DrawThinning => SdfWorldPackage.DrawThinning,
        SdfWorldPackage.Parts.MeshPyramid => SdfWorldPackage.MeshPyramid,
        SdfWorldPackage.Parts.Filter => SdfWorldPackage.ViewsFilterRecords,
        SdfWorldPackage.Parts.RateTiles => SdfWorldPackage.ViewsRateTiles,
        SdfWorldPackage.Parts.Probes or SdfWorldPackage.Parts.GlassProbes => SdfWorldPackage.ViewsProbeRecords,
        SdfWorldPackage.Parts.Reflections => SdfWorldPackage.ViewsReflections,
        SdfWorldPackage.Parts.ReflectionPixels => SdfWorldPackage.ReflectionPixels,
        SdfWorldPackage.Parts.ReflectionDepth => SdfWorldPackage.ReflectionDepth,
        SdfWorldPackage.Parts.ShadeTiles or SdfWorldPackage.Parts.ShadeBinned => SdfWorldPackage.ShadeTiles,
        SdfWorldPackage.Parts.GlassSumsResolved => SdfWorldPackage.GlassSums,
        _ when SdfGlassTilesRecorder.IsTilesVersion(name: version) => SdfWorldPackage.GlassTiles,
        _ => null,
    };
    // The cell edge of the reflection records among a pass's ports, read from the allocation the graph declares for them
    // (SdfWorldPackage.ReflectionCellOf); one for a pass that reads the per-pixel reflections alone (views), whose answers
    // are a pixel's each; or null where the ports hold neither.
    private static uint? ReflectionCellOf(string[] names, IReadOnlyList<ShaderPipelineResource> ports) {
        var index = Array.IndexOf(array: names, value: SdfWorldPackage.Parts.Reflections);

        return ((index >= 0)
            ? SdfWorldPackage.ReflectionCellOf(records: ports[index])
            : (names.Contains(value: SdfWorldPackage.Parts.ReflectionPixels) ? 1u : null));
    }
    // The member a pass writes a fragment buffer through, or null for one it writes through no member.
    private static string? WrittenMemberOf(string version) => version switch {
        SdfWorldPackage.Parts.Visibility => SdfWorldPackage.VisibilityRecordsWritten,
        SdfWorldPackage.Parts.DrawThinning => SdfWorldPackage.DrawThinningWritten,
        SdfWorldPackage.Parts.Reactivity => SdfWorldPackage.ReactivityWritten,
        SdfWorldPackage.Parts.SampleAir => SdfWorldPackage.SampleAirWritten,
        SdfWorldPackage.Parts.MeshPyramid => SdfWorldPackage.MeshPyramidWritten,
        SdfWorldPackage.Parts.Filter => SdfWorldPackage.ViewsFilterRecordsWritten,
        SdfWorldPackage.Parts.RateTiles => SdfWorldPackage.ViewsRateTilesWritten,
        SdfWorldPackage.Parts.Probes or SdfWorldPackage.Parts.GlassProbes => SdfWorldPackage.ViewsProbeRecordsWritten,
        SdfWorldPackage.Parts.Reflections => SdfWorldPackage.ViewsReflectionsWritten,
        SdfWorldPackage.Parts.ReflectionPixels => SdfWorldPackage.ReflectionPixelsWritten,
        SdfWorldPackage.Parts.ReflectionDepth => SdfWorldPackage.ReflectionDepthWritten,
        SdfWorldPackage.Parts.ReflectionColor => SdfWorldPackage.ReflectionColorWritten,
        SdfWorldPackage.Parts.ReflectionTiles => SdfWorldPackage.ReflectionTilesWritten,
        SdfWorldPackage.Parts.ShadeTiles or SdfWorldPackage.Parts.ShadeBinned => SdfWorldPackage.ShadeTilesWritten,
        SdfWorldPackage.Parts.ShadeArguments => SdfWorldPackage.ShadeArgumentsWritten,
        SdfWorldPackage.Parts.FieldColors => SdfWorldPackage.FieldColorsWritten,
        _ => null,
    };
}
