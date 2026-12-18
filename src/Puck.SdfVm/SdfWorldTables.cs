using Puck.Commands;
using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The device-resident half of one SDF frame source (<see cref="SdfWorldResidency"/>): every table the
/// <c>sdf.world</c> kernels read that the frame source writes — the program words, dynamic transforms, screen surfaces,
/// screen mappings, screen lights, bounded volumes, glyph decals and mesh draws, each a <see cref="GpuRegion"/> — with
/// the glyph atlas, the samplers and the pipelines a view's
/// passes record with. A view's scratch and output are its render-graph instance's (<see cref="SdfWorldPasses"/>); the
/// tables are shared by every view of the frame source. Fully backend-neutral through its device's
/// <see cref="IGpuDeviceContext.Services"/>.
/// <para>
/// Each frame the residency packs the frame's rows into the regions host-side (<see cref="Pack"/>), and its staging,
/// before any pass records, submits one upload (<see cref="SubmitUpload"/>): the owed words of every region, fenced, into
/// the next of <see cref="FrameRingSize"/> upload slots, whose
/// buffers every pass of the frame binds. Before an upload rewrites a slot it waits the previous upload's fence, which
/// signals once every submission queued before it has finished, the views that read the slot two uploads earlier among
/// them. What every slot shares and a rewrite replaces (a grown program, a grown mesh region, a reloaded kernel) waits
/// in a <see cref="GpuRetirementQueue{T}"/> behind a timeline checkpoint, since other nodes' submissions read it. The
/// owner disposes the tables only once no submission reads them or after a device loss: <see cref="Dispose"/> waits for
/// nothing.
/// </para>
/// </summary>
public sealed partial class SdfWorldTables : IDisposable {
    private const int DecalBufferCells = (SurfaceTextBase + SdfSurfaceTextLayout.PoolEntries);
    // The decal buffer's leading DESCRIPTOR band (one uint4 per screen slot, then one per surface text slot) precedes the
    // screens' cell pool, from which a screen holding a glyph grid claims a run of its grid's cells (m_decalRuns), and the
    // surface texts' pool, from which a slot holding glyphs claims a run of its glyphs and their grid (m_textRuns). Each
    // descriptor carries its run's first entry, which is all the kernels read of this layout (sdfSampleGlyphDecal,
    // sdfSurfaceTextInk).
    private const int DecalDescriptorCount = (MaxScreenSurfaces + SdfSurfaceTextLayout.MaxTexts);
    // The screens' cell pool: room for MaxScreenDecalScreens grids at the per-screen budget at once, whatever the screen
    // count, so the pool's bytes do not grow with MaxScreenSurfaces.
    private const int ScreenDecalPoolCells = (MaxScreenDecalScreens * MaxScreenDecalCells);
    private const int SurfaceTextBase = (DecalDescriptorCount + ScreenDecalPoolCells);
    private const int DecalWordsPerCell = 4; // one uint4 per cell/descriptor (KEEP IN SYNC with shade/sdf-environment.hlsli's sdfDecalCells)
    private const int DynamicTransformByteLength = ((sizeof(float) * 4) * 3); // 48-byte rigid transform: float4 position (xyz + .w = the slot's SdfUpdateRateCode while a tier view shows, zero otherwise) + float4 orientation quaternion + float4 anonymous Lanes (DynamicTransform.Lanes) (KEEP IN SYNC with isa/sdf-world.interface.hlsli sdfDynamicTransforms: position.w is read by sdfRateCode in debug/sdf-debug-views.hlsli, the third row by sdfFieldLane for erosion and morphs and by shading for slot-driven appearance)
    // The fillers' format: the views' color format, which the storage image they stand in for declares.
    private const GpuPixelFormat Format = RenderGraphPackageCatalog.WorkingFormat;
    // The glyph atlas's format: RGBA8 coverage and color, as the host rasterizes it.
    private const GpuPixelFormat GlyphAtlasFormat = GpuPixelFormat.R8G8B8A8Unorm;
    private const int ScreenMappingByteLength = ((sizeof(float) * 4) * 10);
    // A screen's record in the mapping region: its ScreenMappingByteLength mapping, then its ripple record, which the
    // emission and sky-environment change checks leave out because it moves every frame and lights nothing. KEEP IN SYNC
    // with WorldScreenMappingRows in frame/sdf-screen-mapping.hlsli.
    private const int ScreenMappingStride = (ScreenMappingByteLength + ScreenRippleByteLength);
    private const int ScreenRippleOffset = ScreenMappingByteLength;
    private const int ScreenRippleByteLength = ((sizeof(float) * 4) * SdfScreenRipple.Rows);
    // The ripple record's first row's third float: the screen's SdfUpdateRateCode while a tier view shows. KEEP IN SYNC
    // with sdfRateCode in debug/sdf-debug-views.hlsli.
    private const int ScreenRateOffset = (ScreenRippleOffset + (sizeof(float) * 2));
    // The seventh ScreenMappingData row: bound, sampler and emission flags in its first three floats, the face in its
    // fourth.
    private const int ScreenBoundOffset = ((sizeof(float) * 4) * 6);
    private const int ScreenSamplerOffset = (ScreenBoundOffset + sizeof(float));
    // The seventh row's fourth float: the screen's SdfScreenFace. KEEP IN SYNC with ScreenMappingData.state.w in
    // frame/sdf-screen-mapping.hlsli.
    private const int ScreenFaceOffset = (ScreenBoundOffset + (sizeof(float) * 3));
    private const int ScreenStateFloats = 4;
    // The eighth and ninth ScreenMappingData rows: the display treatment (SdfScreenTreatment). KEEP IN SYNC with
    // ScreenMappingData.treatment and .treatmentShape in frame/sdf-screen-mapping.hlsli.
    private const int ScreenTreatmentOffset = ((sizeof(float) * 4) * 7);
    private const int ScreenTreatmentFloats = 8;
    // The tenth ScreenMappingData row: the display's adaptation (SdfScreenBrightness.Adaptation) in its first float, the
    // rest zero. KEEP IN SYNC with ScreenMappingData.display in frame/sdf-screen-mapping.hlsli.
    private const int ScreenDisplayOffset = ((sizeof(float) * 4) * 9);
    private const int ScreenSurfaceByteLength = ((sizeof(float) * 4) * 3); // 48-byte ScreenSurfaceData: right.xyz+halfWidth, up.xyz+halfHeight, origin.xyz+range (KEEP IN SYNC with frame/sdf-environment.hlsli)
    // Packed flow/cloud volume stride; paired with shade-volumes.hlsli.
    private const int VolumeByteLength = ((sizeof(float) * 4) * SdfVolume.VectorsPerEntry);
    // The bytes of the dummy buffer a pass binds at a member whose storage it does not touch: one element of the widest
    // member.
    private const ulong DummyBufferBytes = (sizeof(uint) * 4);
    // The largest shared lighting buffer's size; the coefficient table is smaller than either.
    private const int NeutralLightingBytes = ((SdfSkyEnvironment.MapBytes >= SdfScreenEmission.Bytes) ? SdfSkyEnvironment.MapBytes : SdfScreenEmission.Bytes);

    /// <summary>The upload ring's depth: how many uploads' regions are resident at once. Each region keeps one buffer per
    /// slot, the frame's passes read the slot its upload wrote, and an upload waits the previous upload's fence before it
    /// rewrites a slot, so the views of the frame before the previous are done with it.</summary>
    public const int FrameRingSize = 2;
    /// <summary>The per-screen glyph decal cell budget: the most glyph cells one screen slot's decal grid may carry
    /// (columns × rows). The authoritative ceiling lives in <see cref="SdfScreenDecalLayout"/>; the decal buffer
    /// pool holds <see cref="MaxScreenDecalScreens"/> grids of this size, from which each resident screen's grid claims a
    /// run of its own, so a decal on one screen never collides with another's cells.</summary>
    public const int MaxScreenDecalCells = SdfScreenDecalLayout.MaxScreenDecalCells;
    /// <summary>The screens that may hold a glyph grid of <see cref="MaxScreenDecalCells"/> cells at once: the size of the
    /// shared cell pool every screen's grid claims its run from, so smaller grids fit more screens.</summary>
    public const int MaxScreenDecalScreens = 32;
    /// <summary>The kernels' screen count: the most screen surfaces one program may declare, the same ceiling as
    /// <see cref="Puck.SignedDistance.SdfProgramBuilder.MaxScreenSurfaces"/>, which this reads. It is the length of the
    /// <see cref="SdfWorldPackage.ScreenSources"/> array of <see cref="SdfWorldInterfaces.World"/> and of every
    /// per-screen table, and the kernels read it as the generated <c>SDF_MAX_SCREEN_SURFACES</c>, so it is stated once.
    /// Each screen samples its source through the <see cref="SdfWorldPackage.Samplers"/> element its row's filter
    /// names.</summary>
    public const int MaxScreenSurfaces = Puck.SignedDistance.SdfProgramBuilder.MaxScreenSurfaces;
    /// <summary>The entries of the volume table: the most bounded media (<see cref="Puck.SignedDistance.SdfVolume"/>) the
    /// views integrate at once, selected from a frame's any number (<see cref="HeldVolumesOf"/>); the same value as
    /// <see cref="Puck.SignedDistance.SdfProgramBuilder.MaxVolumes"/>, which this reads rather than hand-syncing a second
    /// literal.</summary>
    public const int MaxVolumes = Puck.SignedDistance.SdfProgramBuilder.MaxVolumes;

    // The device's region-copy pipeline, leased from the pass-pipeline cache's GpuRegionCopyPass, which every staged
    // region records its copy with; the tables never own it.
    private readonly IGpuComputePipeline m_regionCopyPipeline;

    // The region-copy pipeline, which the probe service's scatters record with too (SdfMeshProbeGpuWork).
    internal IGpuComputePipeline RegionCopyPipeline => m_regionCopyPipeline;

    private readonly IGpuBindings m_bindings;
    private readonly IGpuDeviceContext m_deviceContext;

    internal long PendingRetiredBytes => m_deviceContext.Services.Retirement.PendingDeviceBytes;

    // What a pass binds at a member whose storage it does not touch: a tiny buffer, a 1x1 storage image resting General,
    // and a 1x1 sampled image resting shader-readable, which also stands for an unset glyph atlas.
    private readonly IGpuBuffer m_dummyBuffer;
    // Zeros a view binds in place of a shared lighting publication that does not stand (LightingBuffer): as large as the
    // largest of them, so every slot, texel and coefficient a kernel reads is in range and reads as no light.
    private readonly IGpuBuffer m_neutralLighting;

    // The pass block each ring slot's own mesh-interface kernels (the still words, the posed vertices) bind at the
    // interface's pass group (set 3, binding 0): its work counter row disabled (GpuKernelCounters.DisabledRow), so their
    // counting branches out, and the mesh counts the slot's upload staged (WriteTablePassBlock), which bound every
    // look-entry and draw word the mesh helpers they share with the views read (sdfMeshEntryWord answers zero past
    // passGroup.meshEntries). Every other member is zero. A block per slot, so an upload writes only the block of a slot
    // whose earlier upload has completed.
    private readonly IGpuStorageBuffer[] m_tablePassBlocks = new IGpuStorageBuffer[FrameRingSize];

    private readonly byte[] m_tablePassBytes;

    private readonly (uint Draws, uint Entries)[] m_tablePassCounts = new (uint Draws, uint Entries)[FrameRingSize];

    private readonly IGpuImage m_storageFiller;
    private readonly IGpuImage m_sampledFiller;

    private int m_dynamicTransformCapacity;

    private readonly GpuDeviceServices m_gpu;
    private readonly SdfGpuWork m_gpuWork;
    private readonly SdfLightingHold m_lighting;

    /// <summary>Gets the tables' background GPU work: work that is not a frame's, submitted on completion of the last
    /// rather than once a frame, which binds the latest upload's World set (the mesh bake's sampling among it).</summary>
    public SdfGpuWork GpuWork => m_gpuWork;

    // The device's own services, which the background GPU work's clients create their objects through.
    internal GpuDeviceServices Gpu => m_deviceContext.Services;

    private int m_instanceCapacity;

    // The tables' descriptor pool: the World sets and the bake sets.
    private readonly nint m_pool;

    // The program region's words, and the words the options provisioned for, which ProgramWordCapacity reports when
    // larger.
    private int m_programWordCapacity;

    private readonly int m_programWordReserve;

    // One sampler per filter, indexed by the filter's value, as SdfWorldPackage.Samplers binds them.
    private readonly nint[] m_samplers = new nint[SdfWorldPackage.SamplerCount];
    private int m_currentSlot = -1;

    private ulong m_decalRevision;
    private bool m_disposed;
    private bool m_fillersInitialized;
    // The SDF_SHAPE_GLYPH font atlas: a STATIC texture uploaded once via SetGlyphAtlas (a re-set re-uploads). Held as an
    // IGpuSurfaceUpload (owns the image + staging + the returned view), and the current sampleable view, or 0 until set:
    // the glyph binding then samples the neutral sampled filler, and every SDF_SHAPE_GLYPH reads the saturated band, so a
    // glyph-free program with no atlas is safe.
    private IGpuSurfaceUpload? m_glyphAtlasUpload;
    private nint m_glyphAtlasView;
    private int m_liveInstanceMaskWordCount;
    // Monotonic revisions folded into the signature so a change to a resource NOT re-hashed each frame still invalidates
    // it: program revision covers every changed packed program; geometry revision excludes only palette values.
    // Decal revision covers SetScreenDecal/ClearScreenDecal calls that actually change the stored bytes.
    private ulong m_programRevision;
    private ulong m_programGeometryRevision;
    private int m_requiredDynamicTransformCapacity;
    // The uploads submitted, which selects each upload's ring slot.
    private ulong m_uploads;

    /// <summary>Gets how many uploads the tables have submitted: it moves with every frame, program and World set the
    /// background work may bind, which wakes the service on its next <see cref="SdfGpuWork.Pump"/>.</summary>
    public ulong Uploads => m_uploads;

    private readonly SdfCadenceMoves m_cadenceMoves;

    /// <summary>Gets the residency's per-residency change ledger (<see cref="SdfCadenceMoves"/>).</summary>
    public SdfCadenceMoves CadenceMoves => m_cadenceMoves;

    private readonly IGpuCommandPool[] m_commandPools = new IGpuCommandPool[FrameRingSize];
    // One per-upload fence per ring slot: an upload waits the previous upload's fence before it rewrites its slot.
    private readonly IGpuSubmissionFence[] m_frameFences = new IGpuSubmissionFence[FrameRingSize];
    // The mapping each screen was last drawn from, compared by reference: a published mapping is republished unchanged
    // while its handle and extent hold, so an unchanged screen packs nothing.
    private readonly SourceMapping?[] m_screenMappings = new SourceMapping?[MaxScreenSurfaces];
    private readonly SdfScreenFace[] m_screenFaces = new SdfScreenFace[MaxScreenSurfaces];
    private readonly SdfScreenTreatment[] m_screenTreatments = new SdfScreenTreatment[MaxScreenSurfaces];

    // The slots whose screen's source is bound (SetScreenBound), a bit a slot (BitWords).
    private UInt128 m_screenBound;

    // Each screen's SdfUpdateRateCode as SetScreenRate wrote it, which SetScreenRipple's rewrite of the record keeps.
    private readonly float[] m_screenRates = new float[MaxScreenSurfaces];
    // The screens' glyph-cell pool (ScreenDecalPoolCells) and the run each screen holds in it, in pool cells; a zero
    // length holds none.
    private readonly GpuRangeAllocator m_decalPool = new(size: ScreenDecalPoolCells);
    private readonly (int Start, int Length)[] m_decalRuns = new (int Start, int Length)[MaxScreenSurfaces];
    // The surface texts' pool (SdfSurfaceTextLayout.PoolEntries) and the run each slot holds in it, in pool entries; a
    // zero length holds none.
    private readonly GpuRangeAllocator m_textPool = new(size: SdfSurfaceTextLayout.PoolEntries);
    private readonly (int Start, int Length)[] m_textRuns = new (int Start, int Length)[SdfSurfaceTextLayout.MaxTexts];
    // The bounded-volume table (views and sky), packed here every frame and written into its region.
    private readonly byte[] m_volumeScratch = new byte[(MaxVolumes * VolumeByteLength)];

    // The program the tables uploaded, and the one their last published upload bound (BackgroundProgram), each under the
    // tables' claim (SdfProgram.Exchange): the next upload compares its words with them, and background work reads it.
    private SdfProgram? m_liveProgram;

    internal uint[] CopyLiveProgramWords() => m_liveProgram!.CopyWords();

    /// <summary>Gets or sets the debug-group label wrapping each upload the tables record — the outer scope a GPU capture
    /// (RenderDoc / PIX / Nsight) shows around its copies. Presentation-only; defaults to
    /// <c>world</c> and never affects rendered output.</summary>
    public string DebugLabel { get; set; } = "world";

    /// <summary>Initializes a new instance of the <see cref="SdfWorldTables"/> class: builds every table and the samplers against pipelines already built, and uploads the scene program. Creates no pipeline, so it never waits on the driver's pipeline compiler. A
    /// construction that throws partway has released every object it created before the exception leaves the
    /// constructor.</summary>
    /// <param name="device">The GPU device the tables live on; they record through its services, unwrapped.</param>
    /// <param name="pipelines">The pipelines the views' passes record with, leased for <paramref name="device"/>
    /// (<see cref="SdfWorldPipelines.Acquire"/>) and ready (<see cref="SdfWorldPipelines.Poll"/>). The caller keeps
    /// ownership and disposes them after the tables; one set may outlive several tables built from it, but serves one
    /// live residency at a time, since a kernel reload swaps its leases.</param>
    /// <param name="regionCopy">The device's region-copy pipeline, created from <see cref="GpuRegion.CopyPipeline"/> on
    /// <paramref name="device"/>, which the uploads record with. The caller keeps ownership and disposes it after the
    /// tables.</param>
    /// <param name="meshRaster">The device's mesh pass pipeline (<see cref="SdfMeshRasterPass"/>), built on
    /// <paramref name="device"/> with the render pass it draws in, which a view's mesh pass records with. The caller keeps
    /// ownership and disposes it after the tables.</param>
    /// <param name="shadowRaster">The device's shadow cascade pipeline, built on <paramref name="device"/> with the mesh
    /// pass's layout and the depth-only render pass a view's cascades draw in. The caller keeps ownership and disposes it
    /// after the tables.</param>
    /// <param name="shadowEntryRaster">The depth pipeline for casters whose back faces can be culled.</param>
    /// <param name="shadowExitRaster">The device's shadow cascade exit-layer pipeline
    /// (<see cref="SdfMeshRasterPass.ShadowExitKey"/>), built on <paramref name="device"/> with the shadow
    /// pipeline's layout and render pass. The caller keeps ownership and disposes it after the tables.</param>
    /// <param name="glassRaster">The device's glass raster pipeline, built on <paramref name="device"/> with the mesh
    /// pass's layout and render pass, which a view's glass pass draws the glass draws with. The caller keeps ownership
    /// and disposes it after the tables.</param>
    /// <param name="occlusion">The device's mesh pass occlusion kernel (<see cref="SdfMeshRasterPass.OcclusionKey"/>),
    /// built on <paramref name="device"/> with the mesh pass's layout. The caller keeps ownership and disposes it after
    /// the tables.</param>
    /// <param name="options">The construction options (scene program, capacities, work ledger).</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The mesh pass pipeline is no graphics pipeline with a render pass, or the occlusion kernel is no compute pipeline.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="pipelines"/> has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The device's descriptor heap cannot admit the tables' pools
    /// (<see cref="CheckAdmission"/>, checked before anything is allocated).</exception>
    /// <param name="shadowGlassRaster">The cascade glass extinction pipeline.</param>
    public SdfWorldTables(IGpuDeviceContext device, SdfWorldPipelines pipelines, IGpuComputePipeline regionCopy, GpuPassPipeline meshRaster, GpuPassPipeline shadowRaster, GpuPassPipeline shadowEntryRaster, GpuPassPipeline shadowExitRaster, GpuPassPipeline shadowGlassRaster, GpuPassPipeline glassRaster, GpuPassPipeline occlusion, SdfWorldTablesOptions options)
        : this(device: device, options: options, passes: new SdfWorldPassPipelines(
            RegionCopy: regionCopy,
            MeshRaster: BuiltSlot(name: nameof(meshRaster), pipeline: meshRaster, graphics: true),
            MeshSolidRaster: BuiltSlot(name: nameof(meshRaster), pipeline: meshRaster, graphics: true),
            ShadowRaster: BuiltSlot(name: nameof(shadowRaster), pipeline: shadowRaster, graphics: true),
            ShadowEntryRaster: BuiltSlot(name: nameof(shadowEntryRaster), pipeline: shadowEntryRaster, graphics: true),
            ShadowExitRaster: BuiltSlot(name: nameof(shadowExitRaster), pipeline: shadowExitRaster, graphics: true),
            ShadowGlassRaster: BuiltSlot(name: nameof(shadowGlassRaster), pipeline: shadowGlassRaster, graphics: true),
            GlassRaster: BuiltSlot(name: nameof(glassRaster), pipeline: glassRaster, graphics: true),
            Occlusion: BuiltSlot(name: nameof(occlusion), pipeline: occlusion, graphics: false)
        ), pipelines: pipelines) { }

    // Wraps a built pass pipeline as a slot, refusing one of the wrong kind before anything is allocated.
    private static SdfPassPipelineSlot BuiltSlot(string name, GpuPassPipeline pipeline, bool graphics) {
        ArgumentNullException.ThrowIfNull(argument: pipeline, paramName: name);
        if (graphics && ((pipeline.Graphics is null) || (pipeline.RenderPass is null))) { throw new ArgumentException(message: "The pass pipeline is not a graphics pipeline with a render pass.", paramName: name); }
        if (!graphics && (pipeline.Compute is null)) { throw new ArgumentException(message: "The pass pipeline is not a compute pipeline.", paramName: name); }
        return new SdfPassPipelineSlot(built: pipeline, name: name);
    }

    // The construction every table is built through: its pass pipelines as slots, which may still be building
    // (SdfPassPipelineSlot), since the tables need none of them until a view records, and a frame waits for each
    // (FrameWaiting). Its region copy and the set's tables' kernels (SdfWorldPipelines.TableKernels) are built.
    internal SdfWorldTables(IGpuDeviceContext device, SdfWorldPipelines pipelines, SdfWorldPassPipelines passes, SdfWorldTablesOptions options) {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentNullException.ThrowIfNull(passes.RegionCopy);
        ObjectDisposedException.ThrowIf(
            condition: pipelines.IsDisposed,
            instance: pipelines
        );
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Program);

        // Before anything is allocated, so tables the device's descriptor heap cannot hold are refused with nothing to
        // release, and a holder building through SdfWorldPipelineSource.TryBuild records it as a named refusal.
        CheckAdmission(
            device: device,
            options: options
        );

        m_cadenceMoves = (options.CadenceMoves ?? new SdfCadenceMoves());
        m_work = (options.WorkLedger ?? new GpuWorkLedger(
            framesInFlight: FrameRingSize,
            name: "gpu.sdf-tables"
        ));
        m_skyDetails = (options.SkyDetails ?? new SdfSkyDetails());

        var gpu = GpuWorkCounting.Wrap(
            ledger: m_work,
            services: device.Services
        );

        m_bindings = gpu.Bindings;
        m_deviceContext = device;
        m_dynamicTransformCapacity = Math.Max(
            val1: Math.Max(
                val1: 1,
                val2: options.DynamicTransformCapacity
            ),
            val2: options.Program.RequiredDynamicTransformCapacity
        );
        m_gpu = gpu;
        m_instanceCapacity = Math.Max(
            val1: options.Program.Instances.Count,
            val2: options.InstanceCapacity
        );

        // Every object the construction creates joins this scope, so a creation or the program upload that throws releases exactly what was created before it, newest first. Nothing is in flight to drain
        // first: every submission construction makes waits for its completion.
        using var scope = new GpuCreationScope();

        m_pipelines = pipelines;
        m_meshRaster = passes.MeshRaster;
        m_meshSolidRaster = passes.MeshSolidRaster;
        m_shadowRaster = passes.ShadowRaster;
        m_shadowEntryRaster = passes.ShadowEntryRaster;
        m_shadowExitRaster = passes.ShadowExitRaster;
        m_shadowGlassRaster = passes.ShadowGlassRaster;
        m_glassRaster = passes.GlassRaster;
        m_occlusion = passes.Occlusion;
        m_regionCopyPipeline = passes.RegionCopy;
        m_regionCopies = new GpuRegionCopyRecording(
            begin: BeginUpload,
            readers: RegionReaders,
            recorder: gpu.Recorder
        );

        // What a pass binds at a member it does not use: a sampled image must be shader-readable and a storage image
        // General, which no view's own image can stand in for; both are transitioned once, by the first upload, and never
        // written again.
        m_sampledFiller = scope.Own(created: gpu.ImageFactory.Create(
            name: NameOf(part: "sampled-filler"),
            format: Format,
            height: 1,
            usage: GpuImageUsage.Sampled | GpuImageUsage.Storage,
            width: 1
        ));
        m_storageFiller = scope.Own(created: gpu.ImageFactory.Create(
            name: NameOf(part: "storage-filler"),
            format: Format,
            height: 1,
            usage: GpuImageUsage.Sampled | GpuImageUsage.Storage,
            width: 1
        ));
        m_dummyBuffer = scope.Own(created: gpu.BufferFactory.CreateDeviceLocal(
            name: NameOf(part: "unused-member"),
            sizeBytes: DummyBufferBytes,
            usage: GpuBufferUsage.Storage
        ));
        m_neutralLighting = scope.Own(created: gpu.BufferFactory.CreateHostVisible(
            data: new byte[NeutralLightingBytes],
            name: NameOf(part: "neutral-lighting"),
            usage: GpuBufferUsage.Storage
        ));

        // The buffer is bound whole as a constant buffer, so it is created at the block's size in whole views.
        var tablePass = new byte[IGpuBindings.ConstantBufferBytes(blockBytes: ((uint)SdfFrameBlock.SizeBytes))];

        SdfFrameBlock.WriteWorkCounterRow(block: tablePass, row: GpuKernelCounters.DisabledRow);
        m_tablePassBytes = tablePass;
        for (var slot = 0; (slot < FrameRingSize); slot++) {
            m_tablePassBlocks[slot] = scope.Own(created: gpu.BufferFactory.CreateHostVisible(
                data: tablePass,
                name: NameOf(index: slot, part: "table-pass-block"),
                usage: GpuBufferUsage.Uniform
            ));
        }

        // The program region holds the live program and the default shade program packed after it, not the options'
        // reserve: a probed worst case can run to hundreds of megabytes, which a ring holds once per slot. A larger program
        // grows the region by half again.
        m_programWordReserve = options.ProgramWordCapacity;
        m_programWordCapacity = ProgramRegionWords(program: options.Program, tailWords: DefaultTailWords(program: options.Program, shadeDefault: options.ShadeDefault));
        // Every region's copy sets, before any region writes them: the copy pool the admission states.
        m_regionCopyPool = ReserveRegionCopyPool(scope: scope);
        // The host-written tables, each a region the kernels bind through its slot's buffer (SdfWorldTables.Regions.cs).
        // The screen-surface table is always MaxScreenSurfaces entries, indexed by slot (SettleScreenSlots), so Stage 1's
        // binding stays valid for a program with none: an all-zero undeclared entry is never addressed.
        m_programRegion = scope.Own(created: CreateRegion(
            byteCount: checked((m_programWordCapacity * sizeof(uint))),
            region: ProgramRegionIndex
        ));
        m_dynamicTransformRegion = scope.Own(created: CreateRegion(
            byteCount: checked((m_dynamicTransformCapacity * DynamicTransformByteLength)),
            region: DynamicTransformRegionIndex
        ));
        m_screenSurfaceRegion = scope.Own(created: CreateRegion(
            byteCount: (MaxScreenSurfaces * ScreenSurfaceByteLength),
            region: ScreenSurfaceRegionIndex
        ));
        m_screenMappingRegion = scope.Own(created: CreateRegion(
            byteCount: ScreenMappingRegionBytes(identities: InitialScreenMapIdentities),
            region: ScreenMappingRegionIndex
        ));
        m_volumeRegion = scope.Own(created: CreateRegion(
            byteCount: m_volumeScratch.Length,
            region: VolumeRegionIndex
        ));
        m_decalRegion = scope.Own(created: CreateRegion(
            byteCount: ((DecalBufferCells * DecalWordsPerCell) * sizeof(uint)),
            region: DecalRegionIndex
        ));
        // The residency's draw records, which it cannot draw without: the selector names them as its floor. Its meshes
        // lie in the presentation's one mesh region, which the residency attaches to here and leaves when it is disposed.
        var selector = (options.Selector ?? SdfResidencySelector.Of(device: device));

        m_meshGrant = scope.Own(created: selector.Register(name: ObjectOwner));
        m_meshRegion = scope.Own(created: CreateRegion(
            byteCount: (MinimumDrawCapacity * SdfMeshRegion.DrawBytes),
            region: MeshRegionIndex
        ));
        m_meshDrawCapacity = MinimumDrawCapacity;
        // The look entries the records name, beside them (SdfWorldTables.MeshEntries.cs).
        m_entryRegion = scope.Own(created: CreateRegion(
            byteCount: (MinimumEntryCapacity * SdfMeshRegion.EntryBytes),
            region: MeshEntryRegionIndex
        ));
        m_entryCapacity = MinimumEntryCapacity;
        m_meshGrant.Floor(bytes: ((((long)MinimumDrawCapacity) * SdfMeshRegion.DrawBytes) + (((long)MinimumEntryCapacity) * SdfMeshRegion.EntryBytes)));
        m_meshStore = selector.AttachStore(client: this, copyPipeline: m_regionCopyPipeline, device: device);
        _ = scope.Own(created: new StoreAttachment(tables: this));
        m_lightRegion = scope.Own(created: CreateRegion(byteCount: RecordBytes(records: m_lightRecords), region: LightRegionIndex));
        m_lightGridRegion = scope.Own(created: CreateRegion(byteCount: (m_lightGrid.Words.Length * sizeof(uint)), region: LightGridRegionIndex));
        m_occluderRegion = scope.Own(created: CreateRegion(byteCount: RecordBytes(records: m_occluderRecords), region: OccluderRegionIndex));
        m_skyRegion = scope.Own(created: CreateRegion(byteCount: RecordBytes(records: m_skyRecord), region: SkyRegionIndex));
        m_skyLayerRegion = scope.Own(created: CreateRegion(byteCount: RecordBytes(records: m_skyLayerRecords), region: SkyLayerRegionIndex));
        // The frame's sampled table starts a few words long and grows to the first program with a height field.
        m_frameSampledRegion = scope.Own(created: CreateRegion(byteCount: 256, region: FrameSampledRegionIndex));
        // One entry's words until a view shows a field view, which grows it to the frame's entries (StageFieldView).
        m_fieldEntriesRegion = scope.Own(created: CreateRegion(byteCount: (SdfFieldEntries.EntryWords * sizeof(uint)), region: FieldEntriesRegionIndex));
        // A few words until a staging lays out a posed draw (LayPosedVertices).
        m_poseTableRegion = scope.Own(created: CreateRegion(byteCount: 256, region: PoseTableRegionIndex));
        m_shadowHandoffBuffer = scope.Own(created: gpu.BufferFactory.CreateDeviceLocal(
            name: RegionName(region: ShadowHandoffRegionIndex), sizeBytes: ((ulong)RecordBytes(records: m_shadowHandoffs)), usage: GpuBufferUsage.Storage));
        m_shadowHandoffRegion = scope.Own(created: new GpuRegion(
            destination: m_shadowHandoffBuffer, byteCount: RecordBytes(records: m_shadowHandoffs), slotCount: FrameRingSize,
            buffers: gpu.BufferFactory, bindings: gpu.Bindings, recorder: gpu.Recorder, copyPipeline: m_regionCopyPipeline,
            name: RegionName(region: ShadowHandoffRegionIndex), copySets: m_regionCopyPool.Region(index: ShadowHandoffRegionIndex), hostCopies: m_regionHostCopies));
        void RetireBuffer(IGpuBuffer buffer) => Retire(buffer);
        m_previousDynamicTransforms = scope.Own(created: new GpuFittedBuffer(gpu.BufferFactory, NameOf("previous-dynamic-transforms"), sizing: GpuBufferSizing.Exact));
        m_previousDynamicTransforms.Fit(((ulong)m_dynamicTransformRegion.ByteCount));
        m_previousMeshTransforms = scope.Own(created: new GpuFittedBuffer(gpu.BufferFactory, NameOf("previous-mesh-transforms"), retire: RetireBuffer));
        m_previousMeshTransforms.Fit(MeshPoseBytes);
        m_meshDrawStill = scope.Own(created: new GpuFittedBuffer(gpu.BufferFactory, NameOf("mesh-draw-still"), retire: RetireBuffer, sizing: GpuBufferSizing.Exact));
        m_meshDrawStill.Fit(sizeof(uint));
        for (var slot = 0; (slot < FrameRingSize); slot++) {
            // The posed vertices run to hundreds of megabytes where displaced meshes stand (the gallery's ground: 11.4 M
            // vertices, 183 MB a set), so they grow by an eighth rather than doubling.
            m_posed[slot] = scope.Own(created: new GpuFittedBuffer(gpu.BufferFactory, NameOf(part: "posed-vertices", index: slot), sizing: GpuBufferSizing.Eighth, retire: RetireBuffer));
        }
        // One buffer, which every slot reads, until the posed vertices change (GpuStandingRing).
        _ = m_posed[0].Fit(bytes: PosedBytes(sets: 1, vertices: 0u));
        m_meshHistoryCopies = scope.Own(created: new GpuBufferStridedCopy(buffers: gpu.BufferFactory, bindings: gpu.Bindings,
            recorder: gpu.Recorder, pipeline: m_regionCopyPipeline, frameSlotCount: FrameRingSize, recordingCount: 2,
            name: NameOf(part: "mesh-history-copy")));

        // The tables' pool: the World set per ring slot. The sets allocated from the pool are released with it.
        m_pool = m_bindings.CreatePool(
            name: NameOf(part: "descriptors"),
            sizes: DescriptorPoolSizes
        );
        _ = scope.Own(
            handle: m_pool,
            release: m_bindings.DestroyPool
        );
        ReserveShadowPools(scope: scope);

        // The World set per ring slot, which every view's compute passes bind, is allocated and written the first time
        // one is bound (WorldSet).
        // One sampler per filter; a screen samples its source through the one its row chooses and the glyph atlas through
        // the nearest one. The World sets bind them (WriteWorldSet).
        foreach (var filter in Enum.GetValues<GpuSamplerFilter>()) {
            m_samplers[((int)filter)] = scope.Own(
                handle: m_bindings.CreateSampler(filter: filter),
                release: m_bindings.DestroySampler
            );
        }

        for (var slot = 0; (slot < FrameRingSize); slot++) {
            m_commandPools[slot] = scope.Own(created: gpu.CommandPoolFactory.Create(name: NameOf(
                part: "commands",
                index: slot
            )));
            m_frameFences[slot] = scope.Own(created: gpu.QueueSubmitter.CreateSubmissionFence(name: NameOf(part: "upload", index: slot)));
        }
        CreateUploadTimestamps(scope: scope);
        // The background GPU work records and submits through the device's own services: its submissions are no upload
        // of the tables' ledger.
        m_gpuWork = scope.Own(created: new SdfGpuWork(device: device, name: ObjectOwner, selector: m_meshGrant.Selector));
        // Reserved before the bake fills the mesh region: the volume sizes it at its first staging (SdfMeshIrradiance.Stage).
        m_lighting = scope.Own(created: m_meshGrant.Selector.ReserveLighting());
        // The mesh region's owed words land through it (SdfWorldTables.MeshLanding.cs).
        m_gpuWork.Add(client: new MeshLanding(tables: this));
        m_gpuWork.Add(client: new MeshRowsReadback(entries: false, tables: this));
        m_gpuWork.Add(client: new MeshRowsReadback(entries: true, tables: this));

        // The sky's environment, which the World sets bind and the graph's shared producer renders after upload.
        // Its constructor joins each object it creates to the scope, which releases them should a later step throw.
        m_skyEnvironment = new SkyEnvironmentPass(
            gpu: gpu,
            scope: scope,
            tables: this
        );
        m_screenEmission = new ScreenEmissionPass(gpu: gpu, scope: scope, tables: this);

        // The "uploaded once" seam: the program (and its screen-surface table) is uploaded here and normally never
        // again — frames move entities by rewriting only the small dynamic-transform buffer. UploadProgram is the
        // single owner of per-program derived state (its capacity checks trivially pass for the construction program).
        UploadProgram(program: options.Program);
        scope.Complete();
    }

    // Writes a buffer at a resource of an interface whose group layouts the set was allocated against, as the kind its
    // member declares and at its element's stride (a record's or a value type's), the structured view the kernel's
    // generated declaration reads on Direct3D 12.
    internal void WriteInterfaceBuffer(nint set, ShaderInterfaceLayout layout, string member, IGpuBuffer buffer, IGpuBindings? bindings = null) {
        var resource = SdfKernelInterfaces.ResourceOf(layout: layout, member: member);

        (bindings ?? m_bindings).WriteBuffer(
            binding: resource.Binding,
            bufferHandle: buffer.BufferHandle,
            bufferSize: buffer.SizeBytes,
            descriptorSetHandle: set,
            elementStride: (resource.Member.Structure?.SizeBytes ?? resource.Member.Type!.Value.SizeBytes()),
            kind: resource.Kind
        );
    }

    // The residency's place in the presentation's mesh region, left should construction throw after it was taken.
    private sealed class StoreAttachment(SdfWorldTables tables) : IDisposable {
        public void Dispose() => tables.m_meshStore.Detach(ahead: tables.m_meshesAhead, client: tables);
    }

    /// <summary>Releases every device object the tables own, without waiting for the device: call it only once no
    /// submission reads them or after a device loss.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;

        // No idle wait: the views' submissions, which the tables' own fences cannot see, read every table, so the owner
        // disposes the tables only once they have completed (the residency through GpuDeviceRetirement) or after a loss.
        Grant.Selector.ForgetLighting(grant: Grant);
        m_gpuWork.Dispose();
        m_lighting.Dispose();
        SdfProgram.Exchange(held: ref m_backgroundProgram, next: null);
        SdfProgram.Exchange(held: ref m_liveProgram, next: null);
        // The rows' names and the names ahead leave the store with the residency; the last one to leave disposes it.
        m_meshStore.Detach(ahead: m_meshesAhead, client: this);
        m_meshClaims?.Dispose(); m_meshClaims = null;
        m_shadows?.Dispose();
        m_shadows = null;
        DestroyShadowPools();
        DisposeRetired(completed: ulong.MaxValue);
        DisposePoseAudits();

        for (var slot = 0; (slot < FrameRingSize); slot++) {
            m_frameFences[slot].Dispose();
            m_commandPools[slot].Dispose();
        }
        m_uploadTimestamps?.Dispose();

        DisposeRegions();
        m_meshGrant.Dispose();
        m_previousDynamicTransforms.Dispose();
        m_previousMeshTransforms.Dispose();
        m_meshDrawStill.Dispose();
        foreach (var posed in m_posed) { posed.Dispose(); }
        m_meshHistoryCopies.Dispose();
        m_skyEnvironment.Dispose();
        m_screenEmission.Dispose();

        foreach (var sampler in m_samplers) {
            m_bindings.DestroySampler(samplerHandle: sampler);
        }

        m_bindings.DestroyPool(poolHandle: m_pool);

        m_dummyBuffer.Dispose();
        m_neutralLighting.Dispose();
        foreach (var block in m_tablePassBlocks) { block.Dispose(); }
        m_storageFiller.Dispose();
        m_sampledFiller.Dispose();
        m_glyphAtlasUpload?.DisposeCompleted();
    }
}
