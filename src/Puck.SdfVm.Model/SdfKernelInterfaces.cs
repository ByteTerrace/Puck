using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The pass interfaces the SDF engine's kernels are written against for one instruction-set stamp, the one statement of every binding, register and
/// block offset they read. Each kernel includes the declarations generated from its interface
/// (<see cref="ShaderInterfaceHlsl"/>, checked in beside the kernels and owned by <c>puck generate shaders</c>), and
/// the engine creates each pipeline from its interface's layout and binds by member name, so no binding number or
/// register is written by hand on either side.
/// <para>The native pass interface is the <c>sdf.world</c> package's (<see cref="RenderGraphPackageCatalog"/>),
/// laid out as <see cref="ShaderPipelineParameterLayout.ForPackage"/> lays every package's: the standard frame group
/// (<see cref="ShaderFrameInterface.FrameGroupMembers"/>), written once a frame, then a pass block holding the extent and
/// every value in ordinal name order, so a graph document whose config names the same values reads the same block.</para>
/// <para><see cref="ResolveParameters"/> serves the optional output reconstruction pass with its own resource bindings
/// and the same frame values. Its common values copy by declared member offsets; the native pass block stays unchanged.</para>
/// <para><see cref="SkyParameters"/> serves the sky's field runs and the composite, with their own resource bindings and the
/// same frame values, copied by declared member offsets as the resolve's are.</para>
/// <para><see cref="EnvironmentParameters"/> serves the residency's shared environment producer: its map dispatch reads
/// acquired panorama images, and its reduction publishes the coefficients after the map's graph dependency.</para>
/// <para><see cref="MeshBake"/> serves the bake's mask and sampler, the one interface whose bytecode keys the stored
/// meshes: the World group <see cref="World"/> declares and a pass group of the bake's own, stamped with the field's
/// instruction set alone (<see cref="FieldStamp"/>).</para>
/// <para><see cref="World"/> serves the other native per-view dispatches: the pyramid, surface and views. Its members are the <c>sdf.world</c> package's (<see cref="SdfWorldPackage.Members"/>)
/// and the lights and sky tables (<see cref="LightAndSkyTables"/>): its World group is the residency's tables
/// (<see cref="SdfWorldPackage.Tables"/> and those), one set per upload ring slot that every pass of every view binds,
/// and its pass group one set per frame slot and pass, whose block holds the view's render extent and the frame's
/// values.</para>
/// <para><see cref="World"/> and <see cref="ResolveParameters"/> carry an instruction set's stamp
/// (<see cref="SdfIsaHlsl.StampOf"/>, <see cref="Stamp"/>) in their pass blocks' variable names, so every kernel's bytecode
/// reflects the instruction set it was compiled against, and a reload holds each kernel to its interface's layout, stamp
/// included. The interfaces are declared for any stamps: <c>puck generate shaders</c> declares them for the model's own
/// instruction set, and the engine for the one its build recorded (<c>SdfWorldInterfaces</c> in <c>Puck.SdfVm</c>).</para>
/// <para><see cref="Mesh"/> serves the mesh pass's graphics pipeline: one pass set per
/// frame slot binding the pass block the world interface lays out and the mesh region, with the view and the draw pushed
/// per draw call.</para>
/// </summary>
public sealed class SdfKernelInterfaces {
    /// <summary>Uploaded irradiance scene nodes, leaves and instance records.</summary>
    public const string ProbeScene = "sdfProbeScene";
    /// <summary>The top-level acceleration structure over the uploaded scene's draws, which a ray-query variant of the
    /// probe kernels traces in place of the software walk over <see cref="ProbeScene"/>.</summary>
    public const string ProbeStructure = "sdfProbeStructure";
    /// <summary>Probe origins and reaches, one float4 per probe.</summary>
    public const string ProbeOrigins = "sdfProbeOrigins";
    /// <summary>The CPU reference's angular directions, shared by every probe.</summary>
    public const string ProbeDirections = "sdfProbeDirections";
    /// <summary>Signed hit distance and packed normal/material words written by the trace.</summary>
    public const string ProbeHitsWritten = "sdfProbeHitsRW";
    /// <summary>Optional diagnostic instance and triangle ordinals for each traced ray.</summary>
    public const string ProbeIdentitiesWritten = "sdfProbeIdentitiesRW";
    /// <summary>Captured relighting parameters, followed by material and light records.</summary>
    public const string ProbeLighting = "sdfProbeLighting";
    /// <summary>Cached hit words and local light cubes for a relight batch.</summary>
    public const string ProbeInput = "sdfProbeInput";
    /// <summary>Relight indirect dispatch arguments followed by the selected probe ordinals.</summary>
    public const string ProbeWorkWritten = "sdfProbeWorkRW";
    /// <summary>The completed work list, read together with its indirect arguments.</summary>
    public const string ProbeWork = "sdfProbeWork";
    /// <summary>Resident hit cache, written only by the ordered upload pass.</summary>
    public const string ProbeCacheWritten = "sdfProbeCacheRW";
    /// <summary>Resident hit cache read by selection and relight.</summary>
    public const string ProbeCache = "sdfProbeCache";
    /// <summary>The occluded-light masks the views read (<see cref="SdfMeshProbeLightMasks"/>), which the mask kernel keys
    /// and writes.</summary>
    public const string ProbeLightsWritten = "sdfProbeLightsRW";
    /// <summary>The masks the World sets still bind while a grown mask buffer replaces them, which a commit writes as it
    /// writes <see cref="ProbeLightsWritten"/>, under their own keying; the same buffer where none trails.</summary>
    public const string ProbeTrailingLightsWritten = "sdfProbeTrailingLightsRW";
    /// <summary>The mask kernel's slots: the volume's slot count, then each committed probe's destination slot, negative
    /// for none.</summary>
    public const string ProbeDestinations = "sdfProbeDestinations";
    /// <summary>The bit the level of detail starts at in the index a <see cref="Mesh"/> draw call pushes, and in a counted
    /// indirect draw's identity; the bits below it name the draw. A draw of level <c>L</c> above zero draws the triangles
    /// from the one its look entry names (<see cref="SdfMeshRecord.EntryLevelTableWord"/>). The occlusion kernel's pushed index
    /// holds its step from this bit up and the pyramid level it writes below it.</summary>
    public const int MeshLevelShift = 24;
    /// <summary>The selection kernel's threads per group.</summary>
    public const uint MeshSelectionGroupSize = 64u;
    /// <summary>Early selection step.</summary>
    public const int MeshOcclusionEarlyStep = 0;
    /// <summary>Entry depth reduction step.</summary>
    public const int MeshOcclusionDepthStep = 1;
    /// <summary>Late selection step.</summary>
    public const int MeshOcclusionLateStep = 2;
    /// <summary>Portal sight step.</summary>
    public const int MeshOcclusionSightStep = 3;
    /// <summary>Clears the optical texels that an earlier raster dirtied.</summary>
    public const int MeshShadowOpticalClearStep = 6;
    /// <summary>Compaction count step: each group of candidates counts the commands a phase emitted in its slots.</summary>
    public const int MeshOcclusionCountStep = 7;
    /// <summary>Compaction step: each group copies a phase's emitted commands, in candidate order, to the phase's
    /// compact list after the counts of the groups before it, and the last group writes the phase's draw count.</summary>
    public const int MeshOcclusionCompactStep = 8;
    /// <summary>The command row: the commands each phase's compact list holds, past the one each candidate's slot holds by
    /// the clusters a view draws a draw in (<see cref="SdfMeshRecord.MostClusters"/>), then the words of one depth chain
    /// and the optional triangle and pixel survey's base word, zero without a survey.</summary>
    public const int MeshCommandRow = 14;
    /// <summary>The compaction row: the command slots a phase holds, the first word of the compact lists, the first word
    /// of the group counts and the groups a phase counts.</summary>
    public const int MeshCompactRow = 15;
    /// <summary>First portal sight query row.</summary>
    public const int MeshSightRow = 16;
    /// <summary>A cascade's back-face-culled entry lists, early then late, follow both entry lists, both exit lists and
    /// glass.</summary>
    public const int MeshShadowCulledEntryPhase = 5;
    /// <summary>The number of command phases allocated for a shadow cascade.</summary>
    public const int MeshShadowPhases = MeshShadowCulledEntryPhase + 2;
    /// <summary>First portal sight verdict after draw counts.</summary>
    public const int MeshSightCountBase = MeshShadowPhases;
    /// <summary>The first of the raster selection's vertex words, one a command phase just under the selection marks: the
    /// compaction adds each command it keeps for the phase's draw list to its phase's word, so the counts carry the
    /// vertices each phase rasterizes and a pass reads back the work it drew (a shadow entry's drawings).</summary>
    public const int MeshVertexCountBase = (MeshFoldedCountBase - MeshShadowPhases);
    /// <summary>The first of the raster selection's folded-command words, one a command phase between the vertex words and
    /// the selection marks: the compaction adds, for each instanced command it keeps for the phase, the commands its
    /// instances would have taken besides it, so a view reads back the draws it folded beside the commands it drew.</summary>
    public const int MeshFoldedCountBase = (MeshMarkBase - MeshShadowPhases);
    /// <summary>The first of a view's drawn-triangle words, one a level a selection mark names, past every portal sight
    /// verdict: on a marked frame a view's compaction adds each command it keeps to its level's word, a cluster's at the
    /// cluster's own level, so the triangles a view drew are read by level exactly.</summary>
    public const int MeshLevelTriangleBase = (MeshSightCountBase + SdfProgramBuilder.MaxScreenSurfaces);
    /// <summary>The drawn-triangle words: one for each value a selection mark holds (<see cref="MeshMarkBits"/>).</summary>
    public const int MeshLevelTriangleWords = (1 << MeshMarkBits);
    /// <summary>The widest radius, in shadow texels, the surface pass's percentage-closer filter takes: the penumbra the
    /// softest shadow edge a cascade draws spreads over, which the world's shadows weigh a held layer's lag against
    /// (<c>SdfWorldShadows</c>).</summary>
    public const float MeshShadowFilterTexels = 14f;
    /// <summary>The texels past a shadow block's own, on every side, that its bounds also hold
    /// (<see cref="SdfWorldPackage.ShadowBlockEdge"/>): a receiver's blocker search and filter read texels within
    /// <see cref="MeshShadowFilterTexels"/> of its own, and a filter tap the four texels about its point, one more, so the
    /// bounds of the one block its texel lies in answer for every texel it can read.</summary>
    public const int MeshShadowBlockApron = (((int)MeshShadowFilterTexels) + 1);
    /// <summary>The bit of the shadow block reduction's pushed index above the first block's column (bits 0 to 7) and
    /// row (bits 8 to 15) that makes a dispatch rewrite the blocks' glass flags alone, leaving their planes and bounds
    /// (<c>passes/sdf-shadow-blocks.comp.hlsl</c>).</summary>
    public const int MeshShadowBlockFlagsOnlyShift = 16;
    /// <summary>The flag of a cascade selection's third control word (<c>passes/sdf-mesh-occlusion.comp.hlsl</c>) that
    /// draws every glass draw into the cascade's depth as an opaque caster and none into an extinction: a layer of what
    /// stops falling things rather than light (the cover entry). Above the argument phases the word's low bits hold.</summary>
    public const uint MeshSelectionGlassCastsFlag = (1u << 16);
    /// <summary>The depth layer the shadow block reduction reads.</summary>
    public const string ShadowBlocksDepth = "shadowBlocksDepth";
    /// <summary>The exit layer the shadow block reduction reads.</summary>
    public const string ShadowBlocksExit = "shadowBlocksExit";
    /// <summary>The entry's glass extinction, whose tile bitmap the shadow block reduction reads; a buffer too short to
    /// hold one where the entry draws none.</summary>
    public const string ShadowBlocksOptical = "shadowBlocksOptical";
    /// <summary>The block bounds the shadow block reduction writes (<see cref="SdfWorldPackage.MeshShadowNearBlocks"/>).</summary>
    public const string ShadowBlocksWritten = "shadowBlocksRW";
    /// <summary>The texels along each side of the square of a shadow layer the shadow window copies
    /// (<c>passes/sdf-shadow-window.comp.hlsl</c>), which one group of the copy reads.</summary>
    public const int ShadowWindowEdge = 32;
    /// <summary>The bit of the shadow window's pushed index its first texel's row starts at, above the column in the
    /// bits below it: twelve bits each, so a layer of up to 4096 texels a side.</summary>
    public const int ShadowWindowRowShift = 12;
    /// <summary>The bit of the shadow window's pushed index its stride less one starts at, eight bits: the layer texels
    /// between two of the square's.</summary>
    public const int ShadowWindowStrideShift = 24;
    /// <summary>The depth layer the shadow window reads.</summary>
    public const string ShadowWindowDepth = "shadowWindowDepth";
    /// <summary>The words the shadow window writes: each texel's stored depth, as a float's bits, in row order from the
    /// window's first texel, and a negative depth for a texel past the layer's edge.</summary>
    public const string ShadowWindowWritten = "shadowWindowRW";
    /// <summary>The first selection mark word in the raster selection's counts, past every portal sight verdict (one a
    /// screen), the drawn-triangle words and the vertex words. Three words per draw hold record and entry generations
    /// and a phase mask with the shadow level above its low byte. A diagnostic view appends three more words per draw
    /// for triangles, winning pixels and subpixel hits.</summary>
    public const int MeshMarkBase = ((MeshLevelTriangleBase + MeshLevelTriangleWords) + (2 * MeshShadowPhases));
    /// <summary>The bits the level in one draw's selection mark takes, a level past the field's largest value marked
    /// as that value. Four bits name every level of a mesh's chain (<c>SdfMeshCollapse.CellShares</c>) apart.</summary>
    public const int MeshMarkBits = 4;
    /// <summary>The selection dispatch's groups per row, within both backends' per-axis limit.</summary>
    public const uint MeshSelectionGroupsPerRow = 65535u;
    /// <summary>The raster pass's GPU selection controls: one header, three level-choice rows, ten cull rows and the
    /// receiver camera's sample grid/jitter row, followed by portal sight queries.
    /// Draw bounds and mesh level metadata are retained in the shared mesh region.</summary>
    public const string MeshOcclusionCandidates = "sdfMeshOcclusionCandidates";
    /// <summary>The raster pass's per-draw retained state, two rows a draw: visibility, previous level, mesh reference
    /// identity and whether this frame's box/receiver classification kept the draw; then its clusters' (a view drawing it
    /// in clusters): their visibility and kept masks, their previous levels, the clusters the latest step emitted and
    /// whether this frame draws it in clusters. The levels survive buffer growth and reset on a mesh change.</summary>
    public const string MeshOcclusionVisibleWritten = "sdfMeshOcclusionVisibleRW";
    /// <summary>The mesh pass occlusion's indirect draws: each phase's slots, one <c>GpuDrawIndirectCommand</c> a
    /// candidate in staged order, empty where the phase draws nothing; then each phase's compact list, its emitted
    /// commands in the same order, which the counted indirect draw executes; then each phase's group counts.</summary>
    public const string MeshOcclusionDrawsWritten = "sdfMeshOcclusionDrawsRW";
    /// <summary>The indirect commands read by Vulkan vertex stages through their draw index, including the fixed-count fallback.</summary>
    public const string MeshIndirectCommands = "sdfMeshIndirectCommands";
    /// <summary>The raster selection's counts: early entry, late entry, solid exit, thin exit and optical,
    /// followed by portal sight verdicts.</summary>
    public const string MeshOcclusionCountsWritten = "sdfMeshOcclusionCountsRW";
    /// <summary>The mesh pass occlusion's depth pyramid: from level one up, each texel the farthest forward depth of its
    /// block of the first phase's target, positive infinity where any pixel of it is uncovered. A far cascade appends
    /// the current receiver occupancy hierarchy, whose parents OR their children.</summary>
    public const string MeshOcclusionDepthWritten = "sdfMeshOcclusionDepthRW";
    /// <summary>The name of the mesh bake's interface (<see cref="MeshBake"/>).</summary>
    public const string MeshBakeInterfaceName = "sdf-mesh-bake";
    /// <summary>The directory, repository-relative, the kernels' module tree lives in: the generated interface includes
    /// in its <c>isa</c> directory and the pass entry points in <c>passes</c>.</summary>
    public const string KernelDirectory = "src/Puck.SdfVm/Assets/Shaders/Sdf";
    /// <summary>Whether a deployed World carries the Vulkan mesh fragment stage. Both the host and
    /// the launcher's build check use this stage to distinguish a DXIL-only build.</summary>
    /// <param name="directory">The application's base directory.</param>
    /// <returns>Whether the Vulkan stage exists in the deployed passes.</returns>
    public static bool HasVulkanShaders(string directory) =>
        File.Exists(Path.Combine(directory, "Assets", "Shaders", "Sdf", "passes", "sdf-mesh.frag.spv"));
    /// <summary>The lights table: the frame's active <see cref="SdfLight"/> records, read by the views and glass passes.</summary>
    public const string Lights = "sdfLights";
    /// <summary>The spatial light grid (<see cref="SdfLightGrid"/>) indexing <see cref="Lights"/> for tile and cluster
    /// selection.</summary>
    public const string LightGrid = "sdfLightGrid";
    /// <summary>The analytic occluders table: <see cref="SdfOccluders.MaxOccluders"/> <see cref="SdfOccluder"/> records,
    /// read by the views and glass passes.</summary>
    public const string Occluders = "sdfOccluders";
    /// <summary>The active shadow handoffs, one generated 16-byte record per fade, which the views pass fades each
    /// outgoing light's shadow by.</summary>
    public const string ShadowHandoffs = "sdfShadowHandoffs";
    /// <summary>The sky block: one <see cref="SdfSkyBlock"/> record, read by the sky and composite passes and by the
    /// environment map's kernel (<see cref="EnvironmentParameters"/>).</summary>
    public const string Sky = "sdfSky";
    /// <summary>The sky's environment map as the composite reads it: <see cref="SdfSkyEnvironment.Texels"/> texels of two
    /// words, four half floats each (<see cref="SdfSkyEnvironment"/>), a World-group table the residency renders.</summary>
    public const string SkyEnvironment = "sdfSkyEnvironment";
    /// <summary>The sky's environment map as its kernel writes it; the reduction reads <see cref="SkyEnvironment"/>.</summary>
    public const string SkyEnvironmentWritten = "sdfSkyEnvironmentRW";
    /// <summary>The environment map's coefficients as its reduction writes them: <see cref="SdfSkyEnvironment.CoefficientCount"/>
    /// records of four floats, the three channels and a zero.</summary>
    public const string SkyCoefficientsWritten = "sdfSkyCoefficientsRW";
    /// <summary>The acquired screen images' cell and whole-image means, written by the shared environment producer.</summary>
    public const string ScreenEmissionWritten = "sdfScreenEmissionRW";
    /// <summary>The screen slots whose images were actually acquired for the reduction.</summary>
    public const string ScreenEmissionMask = "screenEmissionMask";
    /// <summary>The sky's layer table: <see cref="SdfSky.MaxLayers"/> <see cref="SdfSkyLayer"/> records, read by the sky
    /// and composite passes and the environment map's kernel.</summary>
    public const string SkyLayers = "sdfSkyLayers";
    /// <summary>The sky's nine radiance coefficients read by the views pass.</summary>
    public const string SkyCoefficients = "sdfSkyCoefficients";

    /// <summary>Initializes a new instance of the <see cref="SdfKernelInterfaces"/> class.</summary>
    /// <param name="stamp">The instruction set's stamp (<see cref="SdfIsaHlsl.StampOf"/> of
    /// <see cref="SdfIsaHlsl.DescribeFingerprint"/>).</param>
    /// <param name="fieldStamp">The field's instruction set's stamp, which the bake's interface carries
    /// (<see cref="SdfIsaHlsl.StampOf"/> of <see cref="SdfIsaHlsl.DescribeFieldFingerprint"/>).</param>
    /// <exception cref="ArgumentException"><paramref name="stamp"/> or <paramref name="fieldStamp"/> is null or
    /// empty.</exception>
    public SdfKernelInterfaces(string stamp, string fieldStamp) {
        ArgumentException.ThrowIfNullOrEmpty(argument: stamp);
        ArgumentException.ThrowIfNullOrEmpty(argument: fieldStamp);

        Stamp = stamp;
        FieldStamp = fieldStamp;
        // The probe kernels' pushed index is the scene's root word base in the probe scenes' buffer, which every
        // residency's scene shares (SdfMeshProbeScenes, sdfProbeRootWord).
        ProbeTrace = new ShaderInterface(name: "sdf-probe-trace", members: [
            Read(element: ShaderValueType.Uint, name: ProbeScene),
            Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshRegion),
            Read(element: ShaderValueType.Float4, name: ProbeOrigins),
            Read(element: ShaderValueType.Float4, name: ProbeDirections),
            Written(element: ShaderValueType.Uint, name: ProbeHitsWritten),
            Written(element: ShaderValueType.Uint2, name: ProbeIdentitiesWritten),
        ], pushesIndex: true);
        ProbeRelight = new ShaderInterface(name: "sdf-probe-relight", members: [
            Read(element: ShaderValueType.Uint, name: ProbeScene),
            Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshRegion),
            Read(element: ShaderValueType.Float4, name: ProbeOrigins),
            Read(element: ShaderValueType.Float4, name: ProbeDirections),
            Read(element: ShaderValueType.Float4, name: ProbeLighting),
            Read(element: ShaderValueType.Uint, name: ProbeInput),
            Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshIrradiance),
            Written(element: ShaderValueType.Uint, name: ProbeHitsWritten),
            Written(element: ShaderValueType.Uint, name: ProbeWorkWritten),
            Read(element: ShaderValueType.Uint, name: ProbeWork),
            Written(element: ShaderValueType.Uint, name: ProbeCacheWritten),
            Read(element: ShaderValueType.Uint, name: ProbeCache),
            Written(element: ShaderValueType.Uint, name: ProbeLightsWritten),
            Written(element: ShaderValueType.Uint, name: ProbeTrailingLightsWritten),
            Read(element: ShaderValueType.Uint, name: ProbeDestinations),
        ], pushesIndex: true);
        // The ray-query variants read the same resources at the same bindings, and the scene's top level after them; only
        // a device with ray queries lays these out.
        ProbeTraceRays = new ShaderInterface(name: "sdf-probe-trace-rays", members: [.. ProbeTrace.Members, Structure()], pushesIndex: true);
        ProbeRelightRays = new ShaderInterface(name: "sdf-probe-relight-rays", members: [.. ProbeRelight.Members, Structure()], pushesIndex: true);
        // The reduction's pushed index is its first block and whether it rewrites the glass flags alone
        // (MeshShadowBlockFlagsOnlyShift); each group is one block of the dispatch's rectangle of blocks.
        ShadowBlocks = new ShaderInterface(name: "sdf-shadow-blocks", members: [
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: ShadowBlocksDepth, type: ShaderValueType.Float4),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: ShadowBlocksExit, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: ShadowBlocksOptical),
            Written(element: ShaderValueType.Uint, name: ShadowBlocksWritten),
        ], pushesIndex: true);
        // The window's pushed index is its first texel (ShadowWindowRowShift); one group copies the whole window.
        ShadowWindow = new ShaderInterface(name: "sdf-shadow-window", members: [
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: ShadowWindowDepth, type: ShaderValueType.Float4),
            Written(element: ShaderValueType.Uint, name: ShadowWindowWritten),
        ], pushesIndex: true);
        WorldParameters = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            pushesIndex: true,
            package: RenderGraphPackageCatalog.SdfWorld,
            members: [.. SdfWorldPackage.Members, .. LightAndSkyTables]
        ).Stamped(stamp: stamp);
        // The bake's mask and sampler bind the residency's World set, so their World group is the world interface's; their
        // pass group holds only what the bake reads, and their stamp names the field's instruction set alone.
        MeshBakeParameters = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            members: [.. SdfWorldPackage.BakeMembers, .. LightAndSkyTables],
            package: MeshBakeInterfaceName
        ).Stamped(stamp: fieldStamp);
        // The resolve pass binds the residency's World set, so its World group is the world interface's, the lights
        // and sky tables included.
        ResolveParameters = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            members: [.. SdfWorldPackage.ResolveMembers, .. LightAndSkyTables],
            package: "sdf-resolve"
        ).Stamped(stamp: stamp);
        // The sky and composite passes bind the residency's World set too, the sky's block and layers among its tables. The
        // particle pass, which binds the same sets, reads its run's first particle as the pushed index.
        SkyParameters = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            members: [.. SdfWorldPackage.SkyMembers, .. LightAndSkyTables],
            package: "sdf-sky",
            pushesIndex: true
        ).Stamped(stamp: stamp);
        // The environment has no World set. Its graph passes bind the current sky records and acquired panorama images
        // beside the map and coefficients; all buffer barriers follow the fragment's declared ports.
        EnvironmentParameters = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            members: EnvironmentMembers,
            package: "sdf-sky-environment"
        ).Stamped(stamp: stamp);
        // The glass shading pass binds the residency's World set too, for the material table, the lights and the sky's
        // environment map its reflections read.
        GlassParameters = ShaderPipelineParameterLayout.ForPackage(
            config: null,
            pushesIndex: true,
            members: [.. SdfWorldPackage.GlassMembers, .. LightAndSkyTables],
            package: "sdf-glass"
        ).Stamped(stamp: stamp);
        OpticsParameters = ShaderPipelineParameterLayout.ForPackage(config: null,
            members: SdfWorldPackage.OpticsMembers, package: "sdf-optics").Stamped(stamp: stamp);
        Mesh = new(
            members: [
                .. World.Members.Where(predicate: static member => (
                    (member.Group == ShaderInterfaceGroup.Pass) &&
                    member.IsBlockMember
                )),
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshRegion),
                Read(element: ShaderValueType.Float4, name: SdfWorldPackage.DynamicTransforms),
                // The heights a height field's draw is displaced by (frame/sdf-mesh.hlsli, sdfMeshDisplaced).
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.FrameSampled),
                ShaderWorkCounters.BufferMember,
                // The glass raster pass reads each pixel's opaque hit and accumulates its faces' distances; the mesh and
                // shadow passes bind the tables' dummy at both.
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.VisibilityRecords),
                Written(element: ShaderValueType.Uint, name: SdfWorldPackage.GlassSumsWritten),
                // The same buffer as 64-bit words, which the glass raster's layer list inserts into with 64-bit atomics
                // (frame/sdf-glass.hlsli); every set binds it beside the sums through SdfWorldTables.WriteMeshAccumulation.
                Written(element: ShaderValueType.Uint64, name: SdfWorldPackage.GlassLayersWritten),
                // The glass tiles, in which the glass raster marks and lists every tile it writes sums in
                // (frame/sdf-glass-tiles.hlsli); every other raster part binds the tables' dummy.
                Written(element: ShaderValueType.Uint, name: SdfWorldPackage.GlassTilesWritten),
                // The mesh pass's occlusion kernel (passes/sdf-mesh-occlusion.comp.hlsl) reads the target its first phase
                // drew and the frame's candidates, and writes the depth pyramid, each draw's visibility and both phases'
                // indirect draws; every other raster part binds the tables' filler and dummy at them.
                ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.MeshVisibility, type: ShaderValueType.Float4),
                Read(element: ShaderValueType.Uint4, name: MeshOcclusionCandidates),
                Written(element: ShaderValueType.Uint4, name: MeshOcclusionVisibleWritten),
                Written(element: ShaderValueType.Uint, name: MeshOcclusionDrawsWritten),
                Written(element: ShaderValueType.Uint, name: MeshOcclusionCountsWritten),
                Written(element: ShaderValueType.Uint, name: MeshOcclusionDepthWritten),
                Read(element: ShaderValueType.Uint, name: MeshIndirectCommands),
                Read(element: ShaderValueType.Uint4, name: SdfWorldPackage.ProgramWords),
                // The residency's draw records, apart from the presentation's mesh region their words address.
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshDrawRecords),
                // The pose table and the posed vertices the vertex stages and the glass fragments fetch a posed draw's
                // vertices from, and the pose kernel's (passes/sdf-mesh-pose.comp.hlsl) writable binding of the latter,
                // which every other set binds the tables' dummy at.
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshPoseTable),
                Read(element: ShaderValueType.Uint2, name: SdfWorldPackage.MeshPosed),
                Written(element: ShaderValueType.Uint2, name: SdfWorldPackage.MeshPosedWritten),
                // The previous tables and the still words the still kernel (passes/sdf-mesh-still.comp.hlsl) compares the
                // records with and writes; every other set binds the tables' dummy at the still words.
                Read(element: ShaderValueType.Float4, name: SdfWorldPackage.PreviousDynamicTransforms),
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.PreviousMeshTransforms),
                Written(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshDrawStillWritten),
                // The residency's look entries the records name.
                Read(element: ShaderValueType.Uint, name: SdfWorldPackage.MeshEntries),
            ],
            name: "sdf-mesh",
            pushesIndex: true
        );
        MeshLayout = new(shaderInterface: Mesh);
        Includes = [
            (IncludePath(shaderInterface: ProbeTrace), ProbeTrace),
            (IncludePath(shaderInterface: ProbeRelight), ProbeRelight),
            (IncludePath(shaderInterface: ProbeTraceRays), ProbeTraceRays),
            (IncludePath(shaderInterface: ProbeRelightRays), ProbeRelightRays),
            (IncludePath(shaderInterface: ShadowBlocks), ShadowBlocks),
            (IncludePath(shaderInterface: ShadowWindow), ShadowWindow),
            (IncludePath(shaderInterface: OpticsParameters.Interface), OpticsParameters.Interface),
            (IncludePath(shaderInterface: World), World),
            (IncludePath(shaderInterface: MeshBake), MeshBake),
            (IncludePath(shaderInterface: Mesh), Mesh),
            (IncludePath(shaderInterface: ResolveParameters.Interface), ResolveParameters.Interface),
            (IncludePath(shaderInterface: SkyParameters.Interface), SkyParameters.Interface),
            (IncludePath(shaderInterface: GlassParameters.Interface), GlassParameters.Interface),
            (IncludePath(shaderInterface: EnvironmentParameters.Interface), EnvironmentParameters.Interface),
        ];
    }

    /// <summary>Gets the World-group tables <see cref="World"/> adds to the <c>sdf.world</c> package's members: the lights
    /// table and the sky's block and tables, each a structured buffer of a record whose declaration is generated from
    /// its C# type (<see cref="ShaderInterfaceStructure.From{T}"/>), which the residency writes as a region of its
    /// tables, the sky's environment map, which its graph producer renders, the field view's entries, which only the field
    /// pass reads, the analytic occluders, which the views and glass passes read, the light grid, the pose table and
    /// the posed vertices every reader of a mesh vertex fetches through (<see cref="SdfMeshPosed"/>), the still words
    /// every reader of a draw's motion reads (<see cref="SdfMeshStill"/>), and the look entries every reader of a draw's
    /// mesh words reads through its record (<see cref="SdfMeshRecord.EntryWord"/>). A kernel binds one
    /// only when it reads it. A table added here goes last, so no binding before it moves in the bake's interface, whose
    /// bytecode keys the stored meshes.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> LightAndSkyTables { get; } = [
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.World, name: Lights, structure: ShaderInterfaceStructure.From<SdfLight>()),
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.World, name: Sky, structure: ShaderInterfaceStructure.From<SdfSkyBlock>()),
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.World, name: SkyLayers, structure: ShaderInterfaceStructure.From<SdfSkyLayer>()),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Float4, group: ShaderInterfaceGroup.World, name: SkyCoefficients),
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.World, name: ShadowHandoffs, structure: ShaderInterfaceStructure.From<SdfShadowHandoff>()),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint2, group: ShaderInterfaceGroup.World, name: SkyEnvironment),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Float4, group: ShaderInterfaceGroup.World, name: SdfWorldPackage.FieldEntries),
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.World, name: Occluders, structure: ShaderInterfaceStructure.From<SdfOccluder>()),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint, group: ShaderInterfaceGroup.World, name: LightGrid),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint, group: ShaderInterfaceGroup.World, name: SdfWorldPackage.MeshPoseTable),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint2, group: ShaderInterfaceGroup.World, name: SdfWorldPackage.MeshPosed),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint, group: ShaderInterfaceGroup.World, name: SdfWorldPackage.MeshDrawStill),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint, group: ShaderInterfaceGroup.World, name: SdfWorldPackage.MeshEntries),
    ];
    /// <summary>Gets the shared environment producer's typed interface. The map writes through its UAV; the reduction
    /// reads the same allocation through a read-only descriptor, matching its declared graph input access. The screen
    /// reduction reads acquired image descriptors and writes its separate cell and whole-image means; for an emitter face
    /// it reads the program's materials and paints (the program words, the dynamic transforms a paint riding a slot reads,
    /// the sampled values the shape dispatch names), the face's surface row, the surface texts' glyphs in the decal table
    /// and the glyph atlas, and the world's lanes a lane-driven emissive scales by.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> EnvironmentMembers { get; } = [
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, name: ScreenEmissionMask, type: ShaderValueType.Uint4),
        ShaderInterfaceMember.Value(group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.WorldLanes, type: ShaderValueType.Float4),
        ShaderWorkCounters.RowMember,
        ShaderWorkCounters.DetailRowMember,
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.Pass, name: Sky, structure: ShaderInterfaceStructure.From<SdfSkyBlock>()),
        ShaderInterfaceMember.ReadOnlyBuffer(group: ShaderInterfaceGroup.Pass, name: SkyLayers, structure: ShaderInterfaceStructure.From<SdfSkyLayer>()),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Float4, group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.ScreenMappings),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, length: SdfWorldPackage.ScreenSourceCount, name: SdfWorldPackage.ScreenSources, type: ShaderValueType.Float4),
        ShaderInterfaceMember.Sampler(group: ShaderInterfaceGroup.Pass, length: SdfWorldPackage.SamplerCount, name: SdfWorldPackage.Samplers),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint4, group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.ProgramWords),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Float4, group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.DynamicTransforms),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint, group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.SampledValues),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Float4, group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.ScreenSurfaces),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint4, group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.DecalCells),
        ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: SdfWorldPackage.GlyphAtlas, type: ShaderValueType.Float4),
        ShaderInterfaceMember.ReadOnlyBuffer(element: ShaderValueType.Uint2, group: ShaderInterfaceGroup.Pass, name: SkyEnvironment),
        Written(element: ShaderValueType.Uint2, name: SkyEnvironmentWritten),
        Written(element: ShaderValueType.Float4, name: SkyCoefficientsWritten),
        Written(element: ShaderValueType.Float4, name: ScreenEmissionWritten),
        ShaderWorkCounters.BufferMember,
    ];

    /// <summary>Gets the instruction set's stamp the interfaces carry.</summary>
    public string Stamp { get; }
    /// <summary>Gets the software probe trace's resource interface.</summary>
    public ShaderInterface ProbeTrace { get; }
    /// <summary>Gets the software probe relight's captured input and feedback interface.</summary>
    public ShaderInterface ProbeRelight { get; }
    /// <summary>Gets the ray-query probe trace's interface: <see cref="ProbeTrace"/>'s members and the scene's top level
    /// (<see cref="ProbeStructure"/>).</summary>
    public ShaderInterface ProbeTraceRays { get; }
    /// <summary>Gets the ray-query relight's and camera sample's interface: <see cref="ProbeRelight"/>'s members and the
    /// scene's top level (<see cref="ProbeStructure"/>).</summary>
    public ShaderInterface ProbeRelightRays { get; }
    /// <summary>Gets the shadow block reduction's interface: the layer pair it reads, the entry's glass extinction and
    /// the block bounds it writes.</summary>
    public ShaderInterface ShadowBlocks { get; }
    /// <summary>Gets the shadow window's interface: the depth layer it reads and the words it copies a square of it
    /// into, for the host to read back.</summary>
    public ShaderInterface ShadowWindow { get; }
    /// <summary>The camera's optical tail: the bloom filters and the display pass, independent of scene and bake tables.</summary>
    public ShaderPipelineParameterLayout OpticsParameters { get; }
    /// <summary>Gets the field's instruction set's stamp, which <see cref="MeshBake"/> carries in place of
    /// <see cref="Stamp"/>.</summary>
    public string FieldStamp { get; }
    /// <summary>Gets the frame data of the mesh bake's mask and sampler (<c>sdf-mesh-bake-mask</c>, <c>sdf-mesh-bake</c>):
    /// the standard frame group, the World group the world interface declares, and a pass group of the bake's values
    /// and resources alone (<see cref="SdfWorldPackage.BakeMembers"/>), stamped with <see cref="FieldStamp"/>. Its
    /// declarations are all the bake kernels read beside the field's instruction set, and their bytecode keys the stored
    /// meshes, so a value, resource or define another pass gains leaves the bake kernels byte for byte as they were.</summary>
    public ShaderPipelineParameterLayout MeshBakeParameters { get; }
    /// <summary>Gets the interface the mesh bake's mask and sampler read.</summary>
    public ShaderInterface MeshBake => MeshBakeParameters.Interface;
    /// <summary>Gets the frame data of every per-view SDF dispatch: the standard frame group, the World group of the
    /// residency's tables, and a pass group whose block holds the view's render extent and the frame's values, followed by
    /// the view's own resources. Its frame block is written through
    /// <see cref="ShaderPipelineParameterLayout.WriteFrame"/>.</summary>
    public ShaderPipelineParameterLayout WorldParameters { get; }
    /// <summary>Gets the reconstruction pass's interface, with the same frame values as the traversal passes.</summary>
    public ShaderPipelineParameterLayout ResolveParameters { get; }
    /// <summary>Gets the interface the sky and composite passes read, with the same frame values as the traversal passes
    /// (<see cref="SdfWorldPackage.SkyMembers"/>).</summary>
    public ShaderPipelineParameterLayout SkyParameters { get; }
    /// <summary>Gets the interface the glass shading pass reads, with the same frame values as the traversal passes
    /// (<see cref="SdfWorldPackage.GlassMembers"/>) and the lights and sky tables.</summary>
    public ShaderPipelineParameterLayout GlassParameters { get; }
    /// <summary>Gets the interface the environment map's kernel and its reduction read: the standard frame group, and a
    /// pass group whose block holds the map's extent and the pass's work-counter rows, followed by the sky block and layer
    /// table of the upload's ring slot, acquired panorama images and their mappings, the map and coefficients, and work counters.</summary>
    public ShaderPipelineParameterLayout EnvironmentParameters { get; }
    /// <summary>Gets the interface every per-view SDF dispatch reads.</summary>
    public ShaderInterface World => WorldParameters.Interface;
    /// <summary>Gets the interface the mesh pass draws with: the pass block <see cref="World"/> declares, member for member
    /// at the same offsets, so the mesh pass binds the block its node writes for it, then the mesh region and the work
    /// counters its fragments count the texels they write into (<see cref="ShaderWorkCounters"/>); and the index
    /// each draw call pushes, whose bits from <see cref="MeshLevelShift"/> up name the level of detail and whose bits
    /// below it name the draw (<see cref="MeshPushedIndex"/>). The mesh pass's occlusion kernel reads the same interface through a
    /// compute layout, with the mesh target and the occlusion's tables (<see cref="MeshOcclusionCandidates"/> and the
    /// members after it), which the raster stages leave unread.</summary>
    public ShaderInterface Mesh { get; }
    /// <summary>Gets the layout of <see cref="World"/>.</summary>
    public ShaderInterfaceLayout WorldLayout => WorldParameters.Layout;
    /// <summary>Gets the layout of <see cref="Mesh"/>.</summary>
    public ShaderInterfaceLayout MeshLayout { get; }
    /// <summary>Gets each interface with the repository-relative path of the include generated from it.</summary>
    public IReadOnlyList<(string Path, ShaderInterface Interface)> Includes { get; }

    private static string IncludePath(ShaderInterface shaderInterface) =>
        $"{KernelDirectory}/isa/{ShaderFrameInterface.IncludeFileName(interfaceName: shaderInterface.Name)}";
    private static ShaderInterfaceMember Structure() =>
        ShaderInterfaceMember.AccelerationStructure(group: ShaderInterfaceGroup.Pass, name: ProbeStructure);
    private static ShaderInterfaceMember Read(string name, ShaderValueType element) =>
        ShaderInterfaceMember.ReadOnlyBuffer(
            element: element,
            group: ShaderInterfaceGroup.Pass,
            name: name
        );
    private static ShaderInterfaceMember Written(string name, ShaderValueType element) =>
        ShaderInterfaceMember.ReadWriteBuffer(
            element: element,
            group: ShaderInterfaceGroup.Pass,
            name: name
        );

    /// <summary>Returns the index a <see cref="Mesh"/> draw call pushes, and a counted indirect draw's identity: the level
    /// of detail from bit <see cref="MeshLevelShift"/> up, the draw below it.</summary>
    /// <param name="level">The level of detail the draw draws, zero for its mesh's own triangles.</param>
    /// <param name="draw">The draw.</param>
    /// <returns>The pushed index.</returns>
    public static uint MeshPushedIndex(uint level, uint draw) =>
        (level << MeshLevelShift) | draw;
    /// <summary>Returns the binding number, in the group that declares it, of a resource member of <see cref="World"/>,
    /// <see cref="MeshBake"/> or <see cref="Mesh"/>.</summary>
    /// <param name="layout">The interface's layout.</param>
    /// <param name="member">The member's name.</param>
    /// <returns>The binding number.</returns>
    /// <exception cref="InvalidOperationException">No group declares such a resource.</exception>
    public static uint BindingOf(ShaderInterfaceLayout layout, string member) {
        ArgumentNullException.ThrowIfNull(argument: layout);

        return ResourceOf(layout: layout, member: member).Binding;
    }
    /// <summary>Returns the resource an interface member binds, in whichever group declares it, since member names are
    /// unique across an interface. Binding updates run every frame, so this walks the immutable layout by index and
    /// allocates no predicate or enumerator.</summary>
    /// <param name="layout">The interface's layout.</param>
    /// <param name="member">The member's name.</param>
    /// <returns>The resource.</returns>
    /// <exception cref="InvalidOperationException">No group declares such a resource.</exception>
    public static ShaderInterfaceResourceLayout ResourceOf(ShaderInterfaceLayout layout, string member) {
        var groups = layout.Groups;

        for (var groupIndex = 0; (groupIndex < groups.Count); groupIndex++) {
            var resources = groups[groupIndex].Resources;

            for (var index = 0; (index < resources.Count); index++) {
                var resource = resources[index];

                if (string.Equals(a: resource.Member.Name, b: member, comparisonType: StringComparison.Ordinal)) {
                    return resource;
                }
            }
        }

        throw new InvalidOperationException(message: $"No group declares a resource '{member}'.");
    }
}
