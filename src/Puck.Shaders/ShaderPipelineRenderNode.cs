using Puck.Abstractions.Collections;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Maths;

namespace Puck.Shaders;

/// <summary>The handles, extent, format, layout and publication unlocked from a
/// <see cref="ShaderPipelineExternalImage"/> at a <see cref="DeliveryLatch"/>.</summary>
/// <param name="ImageHandle">The device image handle.</param>
/// <param name="ImageViewHandle">The sampled or storage image-view handle.</param>
/// <param name="Width">The image width, in pixels.</param>
/// <param name="Height">The image height, in pixels.</param>
/// <param name="Format">The image pixel format.</param>
/// <param name="Layout">The layout the image rests in between its owner's submissions.</param>
/// <param name="Publication">The image publication acquired with its lease and fence, retained when a pass forwards
/// the image without drawing.</param>
public readonly record struct ShaderPipelineResolvedImage(
    nint ImageHandle,
    nint ImageViewHandle,
    uint Width,
    uint Height,
    GpuPixelFormat Format,
    GpuImageLayout Layout = GpuImageLayout.ShaderReadOnly,
    ReferenceRevision Publication = default
);

/// <summary>Describes a host-owned same-device image supplied to a pipeline, paired with its
/// <see cref="DeliveryLabel"/> so its handles can be obtained only through <see cref="TryRead"/>.
/// <see langword="default"/> is unclassified and is refused at every bind.</summary>
public readonly struct ShaderPipelineExternalImage {
    private readonly DeliveryContent<ShaderPipelineResolvedImage> m_content;
    private readonly bool m_hasHandles;
    private readonly bool m_hasLeasePublication;
    private readonly ReferenceRevision m_leasePublication;

    private ShaderPipelineExternalImage(
        DeliveryContent<ShaderPipelineResolvedImage> content,
        bool hasHandles,
        ReferenceRevision leasePublication
    ) {
        m_content = content;
        m_hasHandles = hasHandles;
        m_hasLeasePublication = true;
        m_leasePublication = leasePublication;
    }

    /// <summary>Initializes a new instance of the <see cref="ShaderPipelineExternalImage"/> struct.</summary>
    /// <param name="ImageHandle">The device image handle.</param>
    /// <param name="ImageViewHandle">The image-view handle.</param>
    /// <param name="Width">The image width, in pixels.</param>
    /// <param name="Height">The image height, in pixels.</param>
    /// <param name="Format">The image pixel format.</param>
    /// <param name="Label">The image's provenance and external-content classification.</param>
    /// <param name="Layout">The layout the image rests in between its owner's submissions.</param>
    /// <param name="Publication">The image's publication identity, when known.</param>
    public ShaderPipelineExternalImage(
        nint ImageHandle,
        nint ImageViewHandle,
        uint Width,
        uint Height,
        GpuPixelFormat Format,
        DeliveryLabel Label,
        GpuImageLayout Layout = GpuImageLayout.ShaderReadOnly,
        ReferenceRevision Publication = default
    ) {
        m_hasHandles = ((ImageHandle != 0) && (ImageViewHandle != 0));
        m_content = new DeliveryContent<ShaderPipelineResolvedImage>(
            label: Label,
            value: new ShaderPipelineResolvedImage(
                Format: Format,
                Height: Height,
                ImageHandle: ImageHandle,
                ImageViewHandle: ImageViewHandle,
                Layout: Layout,
                Publication: Publication,
                Width: Width
            )
        );
    }

    /// <summary>Gets the image's provenance and external-content classification.</summary>
    public DeliveryLabel Label => m_content.Label;
    /// <summary>Gets whether the image carries a classified label.</summary>
    public bool IsClassified => m_content.IsClassified;
    internal bool HasHandles => m_hasHandles;

    internal ShaderPipelineExternalImage WithLeasePublication(ReferenceRevision publication) => new(
        content: m_content,
        hasHandles: m_hasHandles,
        leasePublication: publication
    );

    /// <summary>Reads the image handles, extent, format, layout and publication when <see cref="Label"/> allows
    /// <paramref name="latch"/>.</summary>
    /// <param name="latch">The frame's latch.</param>
    /// <param name="image">The resolved image when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when <see cref="Label"/> is classified and every span in it is current at
    /// <paramref name="latch"/>.</returns>
    public bool TryRead(in DeliveryLatch latch, out ShaderPipelineResolvedImage image) {
        if (!m_content.TryRead(latch: in latch, value: out image)) {
            return false;
        }
        if (m_hasLeasePublication) {
            image = (image with { Publication = m_leasePublication });
        }

        return true;
    }
}

/// <summary>The buffer and publication unlocked from a <see cref="ShaderPipelineExternalBuffer"/> at a
/// <see cref="DeliveryLatch"/>.</summary>
/// <param name="Buffer">The acquired buffer.</param>
/// <param name="Publication">Its actual produced content identity, or unknown when the host cannot supply one.</param>
public readonly record struct ShaderPipelineResolvedBuffer(IGpuBuffer Buffer, ReferenceRevision Publication = default);

/// <summary>Describes a host-owned buffer supplied to a pipeline, paired with its <see cref="DeliveryLabel"/> so the
/// buffer can be obtained only through <see cref="TryRead"/>. <see langword="default"/> is unclassified and is refused
/// at every bind.</summary>
public readonly struct ShaderPipelineExternalBuffer {
    private readonly DeliveryContent<ShaderPipelineResolvedBuffer> m_content;

    /// <summary>Initializes a new instance of the <see cref="ShaderPipelineExternalBuffer"/> struct.</summary>
    /// <param name="buffer">The acquired buffer.</param>
    /// <param name="label">The buffer's provenance and external-content classification.</param>
    /// <param name="publication">Its actual produced content identity, or unknown when the host cannot supply one.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
    public ShaderPipelineExternalBuffer(IGpuBuffer buffer, DeliveryLabel label, ReferenceRevision publication = default) {
        ArgumentNullException.ThrowIfNull(argument: buffer);
        m_content = new DeliveryContent<ShaderPipelineResolvedBuffer>(
            label: label,
            value: new ShaderPipelineResolvedBuffer(
                Buffer: buffer,
                Publication: publication
            )
        );
    }

    /// <summary>Gets the buffer's provenance and external-content classification.</summary>
    public DeliveryLabel Label => m_content.Label;
    /// <summary>Gets whether the buffer carries a classified label.</summary>
    public bool IsClassified => m_content.IsClassified;

    /// <summary>Reads the buffer and publication when <see cref="Label"/> allows <paramref name="latch"/>.</summary>
    /// <param name="latch">The frame's latch.</param>
    /// <param name="resolved">The resolved buffer and publication when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when <see cref="Label"/> is classified and every span in it is current at
    /// <paramref name="latch"/>.</returns>
    public bool TryRead(in DeliveryLatch latch, out ShaderPipelineResolvedBuffer resolved) =>
        m_content.TryRead(latch: in latch, value: out resolved);
}
/// <summary>
/// The node that renders one render graph instance: an ordered multi-pass shader graph and its package passes. All passes are recorded before one queue submission;
/// frame-slot fences protect command buffers and descriptors, and every inter-pass image transition is explicit.
/// A compiled candidate's pipelines and shader modules are built on the thread pool, never on the frame thread; its
/// resources are allocated and it installs at the first frame boundary after. The graph it replaces retires once the
/// node's latest submission has completed, at once when it already has; the images behind the two most recently
/// published surfaces are held until a newer publication displaces them and the node's second submission after that
/// has completed. An install neither waits for a build nor drains the device.
/// </summary>
public sealed partial class ShaderPipelineRenderNode : ICaptureRequestTarget, IDisposable {
    private readonly string m_name;
    private readonly IGpuDeviceContext m_device;
    private readonly GpuPassPipelineCache m_pipelines;
    private readonly bool m_directX;
    private readonly GpuDeviceServices m_gpu;
    private readonly uint m_inFlight;
    private readonly GpuImageLayout m_outputLayout;

    // The layout the published image is in between submissions: the output layout, or an external input's own when a
    // package that drew nothing publishes it in its output's place.
    private GpuImageLayout m_publishedLayout;
    // The external image whose bound image the latest presentation publishes in the output's place, or null when it
    // publishes an image of the node's own.
    private string? m_publishedBinding;

    private readonly FrameSlot[] m_slots;

    private ulong m_allocationBytes;
    private bool m_disposed;
    private ulong m_frame;
    private uint m_height;
    // Whether the installed graph has rendered no frame since it installed. A paused instance installs a replacement
    // without rendering, so until that graph renders, the replaced graph's last image stays published.
    private bool m_installedUnrendered;
    private Surface m_lastSurface;
    // The simulation tick the host named for the frame that rendered the published image (ShaderFrameValues.StateTick),
    // which a capture served from that image records, however many paused frames republish it; null while nothing
    // rendered is published.
    private ulong? m_publishedStateTick;
    // The frame counter as the render that published the current image left it, which a capture of it records.
    private ulong? m_publishedFrame;
    private Exception? m_lastSwapError;
    // Whether a device loss destroyed the published image. Nothing is published then, but no initialization frame is
    // owed: a paused node presents nothing, and refuses a capture, until its next step, resume or reset renders.
    private bool m_publicationLost;
    private bool m_outputRefreshRequested;
    private CompiledShaderPipeline? m_pending;
    private CompiledShaderPipeline? m_pipeline;
    private PreviewPass? m_preview;
    private IGpuSurfaceReadback? m_readback;
    // The capture of an output a surface cannot carry (a float working image): the display encode's SDR, read back.
    private SurfaceEncoder? m_encoder;
    private bool m_ready;
    private uint m_requestedHeight;
    private uint m_requestedWidth;
    private bool m_resizePending;
    private string? m_selectedOutput;
    private int m_steps;
    private uint m_width;

    private readonly Dictionary<string, BoundExternalImage> m_externalImages = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, ExternalBuffer> m_externalBuffers = new(comparer: StringComparer.Ordinal);
    private DeliveryLatch m_frameLatch;
    private DeliveryLabel m_publishedLabel;
    private RenderGraphStandIns? m_ownedStandIns;

    internal RenderGraphStandIns? SharedStandIns { get; init; }
    internal DeliveryLabel PublishedLabel => m_publishedLabel;
    // The route the node renders under, which every frame it publishes carries with the labels it bound. The runtime
    // sets it before each recording (RenderGraphRuntime.Bind); a node no runtime drives renders public content.
    internal DeliveryLabel Route { get; set; } = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);
    private readonly DeliveryLabelUnion m_bindingUnion = new();

    private readonly record struct BoundExternalImage(ShaderPipelineExternalImage Image);
    private RuntimeResource[] m_resources = [];
    private IReadOnlyDictionary<string, RuntimeResource> m_resourceLookup = new Dictionary<string, RuntimeResource>(comparer: StringComparer.Ordinal);
    private RuntimePass[] m_passes = [];

    // The installed graph's frame group layout and region, null when no pass binds groups, and the region while it waits
    // for the grouped pass that owns it to install.
    private ShaderPipelineParameterLayout? m_frameLayout;
    private GpuRegion? m_frameRegion;
    private GpuRegion? m_frameRegionOwner;

    private readonly CaptureRequestSlot m_capture = new();
    private readonly CapturePngWriter m_capturePng = new();
    private bool m_initializationPending = true;
    private string[] m_passLabels = [];
    private WorkClass[] m_passClasses = [];
    // The ledger pass the graph's region flushes and staged copies count under, or -1 for a graph that declares no region.
    private int m_regionCopyPass = -1;
    private readonly List<nint> m_commands = [];

    /// <summary>Creates an initially empty node that records through <paramref name="deviceContext"/>'s services. The
    /// first valid <see cref="Swap"/> installs a graph. Every pass pipeline the node installs, its package passes' and
    /// preview's included, is leased from <paramref name="pipelines"/>, which counts what it creates; the node's
    /// own ledger counts none of it. A graph's package passes are recorded by <paramref name="packages"/>' recorders, one
    /// per pass, created when the graph installs and disposed with it; a node without recorders refuses a graph that has
    /// any. With <paramref name="images"/>, every image the node creates is one of that table's, which a reader leases and
    /// which outlives the node's own disposal of it until the last lease retires.</summary>
    public ShaderPipelineRenderNode(string name, IGpuDeviceContext deviceContext, GpuPassPipelineCache pipelines, bool hostsOnDirectX, uint width, uint height, uint inFlightFrames = 3, GpuImageLayout outputLayout = GpuImageLayout.General, RenderGraphPackageRecorders? packages = null, GpuImageLeases? images = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(deviceContext);
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentOutOfRangeException.ThrowIfZero(width);
        ArgumentOutOfRangeException.ThrowIfZero(height);
        ArgumentOutOfRangeException.ThrowIfZero(inFlightFrames);
        m_name = name;
        m_work = new GpuWorkLedger(
            framesInFlight: ((int)inFlightFrames),
            name: "gpu.shader-pipeline"
        );
        m_gpu = GpuWorkCounting.Wrap(
            ledger: m_work,
            services: (images?.Wrap(services: deviceContext.Services) ?? deviceContext.Services)
        );
        m_images = images;
        m_device = deviceContext;
        // Everything the node creates is read every frame, so a full device demotes the rest of its memory first.
        deviceContext.PrioritizeMemory(owner: MemoryOwner, priority: GpuResidencyPriority.High);
        m_pipelines = pipelines;
        m_directX = hostsOnDirectX;
        m_inFlight = inFlightFrames;
        if (outputLayout is not GpuImageLayout.General and not GpuImageLayout.ShaderReadOnly) {
            throw new ArgumentOutOfRangeException(
                nameof(outputLayout),
                outputLayout,
                "Pipeline outputs must be General or ShaderReadOnly."
            );
        }
        m_outputLayout = outputLayout;
        m_publishedLayout = outputLayout;
        m_packages = (packages ?? new RenderGraphPackageRecorders());
        m_slots = new FrameSlot[inFlightFrames];
        for (var i = 0; (i < m_slots.Length); i++) { m_slots[i] = new FrameSlot(); }
        m_width = width;
        m_height = height;
        m_requestedWidth = width;
        m_requestedHeight = height;
    }
    /// <summary>Creates a node with an already compiled candidate.</summary>
    public ShaderPipelineRenderNode(CompiledShaderPipeline pipeline, IGpuDeviceContext deviceContext, GpuPassPipelineCache pipelines, bool hostsOnDirectX, uint width, uint height, uint inFlightFrames = 3, GpuImageLayout outputLayout = GpuImageLayout.General)
        : this(
        pipeline.Plan.Definition.Name,
        deviceContext,
        pipelines,
        hostsOnDirectX,
        width,
        height,
        inFlightFrames,
        outputLayout
    ) => Swap(pipeline: pipeline);

    /// <summary>Gets the bytes the installed graph owns: every frame slot's resources and its preview. It is the
    /// installed graph's <see cref="ShaderPipelineMemoryAccount.SteadyBytes"/>.</summary>
    public ulong AllocationBytes => checked((m_allocationBytes + PreviewBytes(
        extent: ((m_preview is { } preview)
            ? (preview.Width, preview.Height)
            : null
        ),
        inFlight: m_inFlight
    )));
    /// <summary>Gets the frame extent, in pixels, the installed graph's frame-relative resources were built for.</summary>
    public (uint Width, uint Height) Extent => (m_width, m_height);
    /// <summary>Gets whether a compiled candidate is queued and not yet installed.</summary>
    public bool HasPendingCandidate => (m_pending is not null);
    /// <summary>Gets the frame extent, in pixels, most recently requested through <see cref="Resize"/>. It differs from
    /// <see cref="Extent"/> while a resize builds, paused or running, and after a resize whose candidate was
    /// refused.</summary>
    public (uint Width, uint Height) RequestedExtent => (m_requestedWidth, m_requestedHeight);
    /// <summary>Gets the submitted frame count.</summary>
    public ulong FrameCounter => m_frame;
    /// <summary>Gets or sets the frame values the host supplies to every pass's frame block, the presented tick and
    /// presentation time among them; the node writes them whole each frame it renders and derives none of them.</summary>
    public ShaderFrameValues Frame { get; set; }
    /// <summary>Gets whether a compiled graph has allocated all of its GPU resources.</summary>
    public bool IsReady => ((m_pipeline is not null) && m_ready);
    /// <summary>Gets the last deferred candidate creation failure, if any.</summary>
    public Exception? LastSwapError => m_lastSwapError;
    /// <summary>Gets the number of passes in the installed graph.</summary>
    public int PassCount => m_passes.Length;
    /// <summary>Gets the labels the installed graph's work counts are reported under: its pass names, in execution order,
    /// then <see cref="RegionCopiesPass"/> when the graph declares a host-written region.</summary>
    public ReadOnlySpan<string> PassLabels => m_passLabels;
    /// <summary>Gets or sets whether rendering is paused.</summary>
    public bool Paused { get; set; }
    /// <summary>Gets or sets whether every pass's frame block holds its echo sentinels
    /// (<see cref="ShaderInterfaceEcho.WriteSentinels"/>) in place of the frame values and config, so an echo pass can
    /// hold what it reads to what was written.</summary>
    public bool Sentinels { get; set; }
    /// <inheritdoc/>
    public string? PendingCapturePath => m_capture.PendingPath;
    /// <summary>Gets the active immutable execution plan.</summary>
    public ShaderPipelinePlan? Plan => m_pipeline?.Plan;
    /// <summary>Gets the layout the published image is in between the node's submissions: the node's output layout, or
    /// an external input's own layout while a package pass that drew nothing
    /// (<see cref="RenderGraphPackageOutcome.DrewNothing"/>) publishes that input in its output's place.</summary>
    public GpuImageLayout PublishedLayout => m_publishedLayout;
    /// <summary>Gets the latest successfully submitted surface, including when a later export handoff fails.</summary>
    public Surface PublishedSurface => m_lastSurface;
    /// <summary>Gets the name of the external image the latest presentation published in its output's place, because a
    /// package pass that drew nothing (<see cref="RenderGraphPackageOutcome.DrewNothing"/>) stands for it, or
    /// <see langword="null"/> when the node published an image of its own. The published image is then whatever the host
    /// bound to that name for the frame, and lives only as long as its owner keeps it.</summary>
    public string? PublishedBinding => m_publishedBinding;
    /// <summary>Gets resource allocation and extent information for the active graph.</summary>
    public IReadOnlyList<ShaderPipelineResourceStatus> ResourceStatus => m_resources.Select(selector: StatusOf).ToArray();
    /// <summary>Gets or sets whether a step is pending.</summary>
    public bool StepRequested {
        get => (m_steps != 0); set => m_steps = (value
        ? Math.Max(
            val1: 1,
            val2: m_steps
        )
        : 0
    );
    }

    // A fullscreen pass records its barriers before its render pass; the render pass leaves its color attachment
    // shader-readable, which the plan already accounts for, so nothing follows it.
    private void RecordPreBarriers(RuntimePass pass, int slot, nint command) {
        var recorder = m_gpu.Recorder;

        InitializeResources(
            command: command,
            recorder: recorder
        );
        RecordAccesses(
            command: command,
            pass: pass,
            recorder: recorder,
            slot: slot
        );
    }
    // Puts one pass of a finished build into service: takes its modules, pipeline and render pass from the build, then
    // allocates what the frame thread owns — the geometry buffer, the framebuffer binding each frame slot's attachments,
    // and the per-slot descriptor and command objects, its sets from the graph's one descriptor pool.
    private void InstallPass(ShaderPipelinePlannedPass planned, IReadOnlyDictionary<string, RuntimeResource> map, GraphBuild built, IReadOnlyDictionary<int, CarriedStorage> carried, GpuDescriptorPoolSizes? graphPool, ref nint descriptorPool) {
        var declaration = planned.Declaration;
        var runtime = new RuntimePass(
            planned,
            $"{m_name}/{planned.Name}",
            m_pipeline!.Shaders.GetValueOrDefault(key: planned.Name),
            ((int)m_inFlight),
            built.Passes[planned.Index]!.Extent
        );

        m_passes[planned.Index] = runtime;

        if (declaration is not null) {
            runtime.PortBindings = PortBindingsOf(planned: planned);
            runtime.FrameSets = new nint[m_inFlight];
        }
        if (m_frameRegionOwner is { } frameRegion) {
            runtime.FrameRegion = frameRegion;
            m_frameRegionOwner = null;
        }
        TakeRowRegions(pass: runtime);
        if (m_regionCopiesOwner is { } regionCopies) {
            runtime.RegionCopySets = regionCopies;
            m_regionCopiesOwner = null;
        }

        var objects = built.TakePass(index: planned.Index);

        runtime.Pipeline = objects.Pipeline;
        objects.Pipeline = null;
        runtime.Compute = runtime.Pipeline?.Current!.Compute;
        runtime.Graphics = runtime.Pipeline?.Current!.Graphics;
        runtime.RenderPass = runtime.Pipeline?.Current!.RenderPass;

        if (declaration is not (null or { Kind: ShaderPipelineDocumentPassKind.Compute })) {
            // Geometry buffers are created through the device's buffer factory, not the node's counted one, so they count
            // as no created storage buffer and no written bytes.
            if (declaration.Geometry is { } geometry) {
                runtime.GeometryBuffer = m_device.Services.BufferFactory.CreateHostVisible(
                    data: geometry.BufferData(),
                    name: new GpuObjectName(
                        detail: "geometry",
                        owner: m_name,
                        part: runtime.Name
                    ),
                    usage: GpuBufferUsage.Vertex | GpuBufferUsage.Index
                );
            } else if (declaration.Vertex == ShaderPipelineVertexInput.Position) {
                runtime.GeometryBuffer = m_device.Services.BufferFactory.CreateHostVisible(
                    data: FullscreenTriangle.CreateVertexData(),
                    name: new GpuObjectName(
                        detail: "geometry",
                        owner: m_name,
                        part: runtime.Name
                    ),
                    usage: GpuBufferUsage.Vertex
                );
            }
            runtime.Framebuffers = new IGpuFramebuffer[m_inFlight];

            // A framebuffer owns no image, so one over storage the install carries binds the replaced graph's instances,
            // which move into this graph only once nothing else can fail.
            IGpuImage ImageOf(ShaderPipelineAttachment attachment, int slot) {
                var resource = map[attachment.Version];
                var previous = (carried.TryGetValue(key: resource.Storage.Index, value: out var carry) ? carry.Old : resource);
                // Shader graphics writes every submission. Offset its prebuilt framebuffer ring to the carried
                // history cursor; ordinary attachments, including depth, keep their submission slot.
                var instance = (resource.History
                    ? (((((previous.HistoryLatest + 1) + slot) + resource.Count) - ((int)(m_frame % ((ulong)resource.Count)))) % resource.Count)
                    : InstanceAt(index: slot, resource: previous));

                return previous.Images![instance];
            }
            var colors = planned.Attachments.Where(predicate: static attachment => !attachment.Depth).ToArray();
            var depth = planned.Attachments.FirstOrDefault(predicate: static attachment => attachment.Depth);

            for (var slot = 0; (slot < m_inFlight); slot++) {
                runtime.Framebuffers[slot] = m_gpu.RenderPassFactory.CreateFramebuffer(
                    runtime.RenderPass!,
                    [.. colors.Select(selector: attachment => ImageOf(attachment: attachment, slot: slot))],
                    ((depth is null) ? null : ImageOf(attachment: depth, slot: slot))
                );
            }
        }
        runtime.Sets = new nint[m_inFlight];
        runtime.Samplers = new nint[m_inFlight];
        try {
            AllocateSlotObjects(
                built: built,
                descriptorPool: ref descriptorPool,
                graphPool: graphPool,
                pass: runtime
            );
            InstallPackage(
                copyPipeline: built.CopyPipeline,
                descriptorPool: descriptorPool,
                objects: objects,
                outputImages: PackageOutputImages(
                    carried: carried,
                    map: map,
                    pass: runtime
                ),
                planned: planned,
                runtime: runtime
            );
        } catch {
            // A package's build belongs to no pass until its recorder takes it.
            objects.PackageBuilt?.Dispose();
            objects.PackageBuilt = null;

            throw;
        }
    }
    // Whether storage built for the installed graph's frame extent carries into a candidate planned at another unchanged:
    // same declaration shape, and, for an image or depth, the same resolved extent, each resolved against the frame
    // extent it was built for.
    private static bool CompatibleStorage(ShaderPipelineResource old, ShaderPipelineResource current, ShaderPipelineStorageCounts previousCounts, ShaderPipelineStorageCounts counts) {
        if (
            (old.Kind != current.Kind) ||
            !string.Equals(
            a: old.Format,
            b: current.Format,
            comparisonType: StringComparison.OrdinalIgnoreCase
        ) ||
            (old.History != current.History) ||
            (
                (current.Kind != ShaderPipelineResourceKind.Buffer) &&
                ((old.Dimensions?.Resolve(
                    frameHeight: previousCounts.Height,
                    frameWidth: previousCounts.Width,
                    renderWidth: previousCounts.RenderWidth,
                    renderHeight: previousCounts.RenderHeight
                ) ?? (previousCounts.Width, previousCounts.Height)) != (current.Dimensions?.Resolve(
                    frameHeight: counts.Height,
                    frameWidth: counts.Width,
                    renderWidth: counts.RenderWidth,
                    renderHeight: counts.RenderHeight
                ) ?? (counts.Width, counts.Height)))
            ) ||
            (
                (current.Kind == ShaderPipelineResourceKind.Buffer) &&
                (
                    (old.ElementBytes != current.ElementBytes) ||
                    (old.ResolveSizeBytes(counts: previousCounts) != current.ResolveSizeBytes(counts: counts))
                )
            ) ||
            (old.SizeBytes != current.SizeBytes) ||
            (old.Initialization != current.Initialization)
        ) {
            return false;
        }
        return true;
    }
    // Disposes a buffer or region of a graph no submission reads any more through the image table, which does so on its
    // worker when it disposes in the background (GpuImageLeases.DisposeLater), so retiring a graph costs the frame
    // nothing; a node with no table disposes at once.
    private void DisposeLater(IDisposable? disposable) {
        if (m_images is { } images) {
            images.DisposeLater(disposable: disposable);
        } else {
            disposable?.Dispose();
        }
    }
    private void DisposeGraph(RuntimePass[] passes, RuntimeResource[] resources) {
        foreach (var pass in passes) {
            if (pass is not null) {
                pass.Dispose(
                    device: m_device,
                    gpu: m_gpu,
                    later: DisposeLater
                );
            }
        }
        foreach (var resource in resources) {
            if (resource is not null) {
                resource.Dispose(later: DisposeLater);
            }
        }
    }
    // Allocates the installed pipeline's resources on the frame thread, its arrays bound to rows, and takes the built
    // pipeline and module set into them. The budget was checked against the plan and the rows before the build started. A
    // storage whose instances carry over from the replaced graph gets none of its own; PreserveCarriedStorages moves the
    // carried ones in.
    // Creates an owned image storage's images at the extent its declaration resolves against the frame and render
    // extents, storing each as it is made so a failure leaves every created image where its owner disposes it.
    private static void CreateStorageImages(GpuDeviceServices gpu, string owner, ShaderPipelinePlan plan, ShaderPipelinePlannedStorage planned, (uint Width, uint Height) frame, ShaderPipelineStorageCounts counts, IGpuImage[] images) {
        var declaration = planned.Declaration;
        var extent = (declaration.Dimensions?.Resolve(
            frameHeight: frame.Height,
            frameWidth: frame.Width,
            renderWidth: counts.RenderWidth,
            renderHeight: counts.RenderHeight
        ) ?? frame);
        var usage = UsageOf(
            plan: plan,
            storage: planned
        );
        var format = ParseFormat(format: declaration.Format);
        // A depth storage's images are created for the depth attachment a pass draws it as: a graphics pass's planned
        // attachment, or the one a package pass drawing it through its own render pass declares.
        GpuDepthAttachment? depth = (((usage & GpuImageUsage.DepthAttachment) != 0)
            ? DepthOf(
                format: format,
                plan: plan,
                storage: planned
            )
            : null);

        for (var i = 0; (i < images.Length); i++) {
            var name = new GpuObjectName(
                index: i,
                owner: owner,
                part: declaration.Name
            );

            images[i] = ((depth is { } attachment)
                ? gpu.ImageFactory.CreateDepth(
                    attachment: in attachment,
                    height: extent.Height,
                    name: in name,
                    sampled: ((usage & GpuImageUsage.Sampled) != 0),
                    width: extent.Width
                )
                : gpu.ImageFactory.Create(
                    format: format,
                    height: extent.Height,
                    name: in name,
                    usage: usage,
                    width: extent.Width
                ));
        }
    }
    private void Allocate(GraphBuild built, IReadOnlyDictionary<int, CarriedStorage> carried, RowBindings rows, ShaderPipelineStorageCounts counts) {
        var plan = m_pipeline!.Plan;
        var map = new Dictionary<string, RuntimeResource>(comparer: StringComparer.Ordinal);
        PreviewPass? preview = null;

        var storages = new RuntimeResource[plan.Storages.Count];

        try {
            foreach (var planned in plan.Storages) {
                var declaration = planned.Declaration;
                var shared = m_packages.OwnsBuffer(plan: plan, storage: planned);
                var resource = new RuntimeResource(
                    count: (shared ? 1 : InstancesOf(
                        inFlight: m_inFlight,
                        plan: plan,
                        storage: planned
                    )),
                    storage: planned,
                    shared: shared
                );

                storages[planned.Index] = resource;
                if (IsExported(
                    plan: plan,
                    storage: planned
                )) {
                    CreateExportImage(
                        extent: (declaration.Dimensions?.Resolve(
                            frameHeight: m_height,
                            frameWidth: m_width,
                            renderWidth: counts.RenderWidth,
                            renderHeight: counts.RenderHeight
                        ) ?? (m_width, m_height)),
                        resource: resource
                    );
                }
                foreach (var version in planned.Versions) {
                    map.Add(
                        key: version,
                        value: resource
                    );
                }
                if (carried.ContainsKey(key: planned.Index)) {
                    continue;
                }
                if (
                    (declaration.Kind != ShaderPipelineResourceKind.Buffer) &&
                    !declaration.IsExternal
                ) {
                    // The build created them off the frame thread at this extent (GraphBuild.CreateImages).
                    if (built.TakeImages(storage: planned.Index) is { } prebuilt) {
                        resource.Images = prebuilt;
                    } else {
                        resource.Images = new IGpuImage[resource.Count];
                        CreateStorageImages(
                            counts: counts,
                            frame: (m_width, m_height),
                            gpu: m_gpu,
                            images: resource.Images,
                            owner: m_name,
                            plan: plan,
                            planned: planned
                        );
                    }
                } else if (
                    (declaration.Kind == ShaderPipelineResourceKind.Buffer) &&
                    !declaration.IsExternal
                ) {
                    var sizeBytes = declaration.ResolveSizeBytes(counts: counts);

                    if (sizeBytes == 0UL) {
                        throw new InvalidDataException(message: $"Buffer '{declaration.Name}' has no positive size.");
                    }

                    var bufferUsage = BufferUsageOf(
                        plan: plan,
                        storage: planned
                    );

                    resource.Buffers = new IGpuBuffer[resource.Count];
                    RenderGraphBorrowedBuffer? borrowed = null;

                    foreach (var pass in built.Passes) {
                        if ((pass?.PackageContext is { } context) && context.Outputs.Any(predicate: output => planned.Versions.Contains(value: output.Name))) {
                            borrowed = pass.PackageFactory!.BorrowedBuffer(built: pass.PackageBuilt, context: context, previous: null, resource: declaration);
                            if (borrowed is not null) {
                                resource.BorrowedFactory = pass.PackageFactory;
                                resource.BorrowedContext = context;
                                break;
                            }
                        }
                    }
                    if (borrowed is { } acquisition) {
                        if (acquisition.Buffer.SizeBytes < sizeBytes) {
                            throw new InvalidDataException(message: $"Borrowed buffer '{declaration.Name}' holds {acquisition.Buffer.SizeBytes} bytes, requires {sizeBytes}.");
                        }
                        resource.BorrowedOwnership = acquisition.Buffer.Lend();
                        resource.Borrowed = true;
                        resource.BorrowedRequiredBytes = sizeBytes;
                        Array.Fill(array: resource.Buffers, value: acquisition.Buffer);
                        continue;
                    }
                    if (m_packages.OwnsBuffer(plan: plan, storage: planned)) {
                        throw new InvalidDataException(message: $"Package-owned buffer '{declaration.Name}' has no allocation.");
                    }
                    // The build created them off the frame thread at this size (GraphBuild.CreateImages).
                    if (built.TakeBuffers(storage: planned.Index) is { } prebuilt) {
                        prebuilt.CopyTo(array: resource.Buffers, index: 0);
                        continue;
                    }
                    for (var i = 0; (i < resource.Count); i++) {
                        resource.Buffers[i] = m_gpu.BufferFactory.CreateDeviceLocal(
                            name: new GpuObjectName(
                                index: i,
                                owner: m_name,
                                part: declaration.Name
                            ),
                            sizeBytes: sizeBytes,
                            usage: bufferUsage
                        );
                    }
                }
            }
            m_installingRows = RowPlan.Of(
                plan: plan,
                rows: rows
            );
            m_regionBytes = RegionBytesOf(
                extent: (m_width, m_height),
                plan: plan,
                rows: rows
            );
            m_allocationBytes = checked(((GraphBytes(
                counts: counts,
                inFlight: m_inFlight,
                plan: plan
            ) + ExportBytes(plan: plan)) + m_regionBytes));
            m_resourceLookup = map;
            m_resources = storages;
            m_regionCopyPass = (DeclaresRegions(
                built: built,
                plan: plan
            )
                ? plan.Passes.Count
                : -1);
            m_exportCopyPass = ((ExportBytes(plan: plan) > 0UL)
                ? (plan.Passes.Count + ((m_regionCopyPass >= 0)
                    ? 1
                    : 0))
                : -1);
            m_passLabels = [
                .. plan.Passes.Select(selector: static pass => pass.Name),
                .. ((m_regionCopyPass >= 0)
                    ? [RegionCopiesPass]
                    : Array.Empty<string>()),
                .. ((m_exportCopyPass >= 0)
                    ? [ExportCopyPass]
                    : Array.Empty<string>()),
            ];
            m_passClasses = [
                .. plan.Passes.Select(selector: static _ => WorkClass.Deterministic),
                .. ((m_regionCopyPass >= 0)
                    ? [WorkClass.PerBackendDeterministic]
                    : Array.Empty<WorkClass>()),
                .. ((m_exportCopyPass >= 0)
                    ? [WorkClass.Deterministic]
                    : Array.Empty<WorkClass>()),
            ];
            m_passes = new RuntimePass[plan.Passes.Count];

            var graphPool = GraphDescriptorPool(
                inFlight: m_inFlight,
                plan: plan
            );
            var descriptorPool = ((nint)0);

            // The frame group block every pass binds at set 0, held by the graph's leading pass.
            // The build made it, and the row regions, port regions and kernel counters, off the frame thread.
            m_frameLayout = plan.Passes.FirstOrDefault()?.Parameters;
            m_frameRegion = ((m_frameLayout is { } frameLayout)
                ? (built.TakeFrameRegion() ?? FrameRegionOf(
                    blockBytes: frameLayout.FrameBlockSizeBytes,
                    device: m_device,
                    gpu: m_gpu,
                    inFlight: m_inFlight,
                    owner: m_name
                ))
                : null);
            m_frameRegionOwner = m_frameRegion;
            CreateRegionCopies(
                built: built,
                plan: plan
            );
            CreateRowRegions(
                built: built,
                copyPipeline: built.CopyPipeline
            );
            ReleasePreparedPorts();
            m_preparedPorts = built.TakePortRegions();

            for (var i = 0; (i < plan.Passes.Count); i++) {
                InstallPass(
                    built: built,
                    carried: carried,
                    descriptorPool: ref descriptorPool,
                    graphPool: graphPool,
                    map: map,
                    planned: plan.Passes[i]
                );
            }
            if (plan.CountsKernelWork) {
                m_passes[0].KernelCounters = (built.TakeKernelCounters() ?? KernelCountersOf(
                    buffers: m_gpu.BufferFactory,
                    inFlight: m_inFlight,
                    owner: m_name,
                    rows: plan.Passes.Count
                ));
            }
            // The preview the selected output publishes through is part of the graph: an external selection
            // was built with its targets and pipelines, and gets its descriptors and command pools here, before the
            // installed graph retires.
            var selected = (map.TryGetValue(
                key: (m_selectedOutput ?? plan.DefaultOutput),
                value: out var chosen
            )
                ? chosen
                : map[plan.DefaultOutput]
            );

            if (NeedsPreview(spec: selected.Spec)) {
                var objects = (built.Preview ?? throw new InvalidOperationException(message: "The candidate was built without the preview its selected output needs."));

                built.Preview = null;
                preview = CreatePreview(objects: objects);
            }
            for (var index = 0; (index < m_slots.Length); index++) {
                var slot = m_slots[index];

                // A node's first build made them off the frame thread.
                slot.Fence ??= (built.TakeFence(slot: index) ?? m_gpu.QueueSubmitter.CreateSubmissionFence());
                slot.Commands ??= (built.TakeCommands(slot: index) ?? CommandsOf(
                    gpu: m_gpu,
                    owner: m_name,
                    slot: index
                ));
            }
            if (built.StagedRegions > 0) {
                EnsureCopyPools();
            }
            m_preview = preview;
            m_initializationPending = true;
            m_installingRows = null;
            m_ready = true;
        } catch {
            preview?.Dispose();
            DisposeGraph(
                passes: m_passes,
                resources: m_resources
            );
            // A frame region no grouped pass took yet is the node's alone to dispose.
            m_frameRegionOwner?.Dispose();
            m_frameRegionOwner = null;
            m_frameRegion = null;
            m_frameLayout = null;
            // So is a copy pool no pass took yet, and are the row regions.
            m_regionCopiesOwner?.Dispose();
            m_regionCopiesOwner = null;
            foreach (var region in (m_rowRegionsOwner ?? [])) {
                region?.Region.Dispose();
            }
            m_rowRegionsOwner = null;
            m_installingRows = null;
            if (m_resources.Length == 0) {
                foreach (var resource in storages) {
                    resource?.Dispose(later: DisposeLater);
                }
            }
            m_passes = [];
            m_resources = [];
            m_resourceLookup = new Dictionary<string, RuntimeResource>(comparer: StringComparer.Ordinal);
            m_allocationBytes = 0;
            m_regionBytes = 0;
            throw;
        }
    }
    // Begins the slot's first command list, which the frame's passes record into until a lane's list or a later serial list
    // takes over (ShaderPipelineRenderNode.Emission.cs); the region copies, which the passes' recordings owe, record in a
    // list of their own, submitted first. The recording that begins it owns it until SubmitCounted hands it over or
    // AbandonRecording gives it up. The
    // borrowed buffers it records against are refreshed first (PrepareFrameCommands), by the caller's preparation.
    private nint BeginFrameCommands(int slot) {
        BeginRecording(slot: slot);
        var command = m_slots[slot].Commands!.CommandBufferHandle;

        m_gpu.Recorder.BeginCommandBuffer(commandBufferHandle: command);
        m_recording.Frame = command;
        return command;
    }
    // Takes each borrowed buffer's current allocation and its host state, before the cadence checkpoint of a frame, so
    // an abandoned recording rolls back to the allocation it would have recorded against.
    private void PrepareFrameCommands() {
        RefreshBorrowedBuffers();
        ReacquireBorrowedBuffers();
    }
    // Records the export's copy and the selected output's presentation at the end of the frame's list.
    private void FinalizeOutputs(int slot, nint command, IGpuExportableImage? exported) {
        var recorder = m_gpu.Recorder;

        if (exported is not null) {
            RecordExportCopy(
                command: command,
                recorder: recorder,
                slot: slot,
                target: exported
            );
        }
        RecordPresentation(
            command: command,
            recorder: recorder,
            selected: m_resourceLookup[(m_selectedOutput ?? m_pipeline!.Plan.DefaultOutput)],
            slot: slot
        );
    }
    // Writes this frame's ports into the pass group's set for the slot. The sets, samplers and constant buffers were
    // allocated with the graph, from its one pool (AllocateSlotObjects).
    private void WritePorts(RuntimePass pass, int slot) {
        var set = pass.Sets![slot];

        var ports = pass.PortBindings!;
        var port = 0;

        foreach (var input in pass.Inputs) {
            var resource = m_resourceLookup[input.Name];
            var index = HistoryIndex(
                resource,
                slot,
                input.PreviousFrame
            );
            var binding = ports[port].Binding;

            port++;

            if (resource.Spec.Kind == ShaderPipelineResourceKind.Image) {
                var view = ResolveImage(
                    resource,
                    input.Name,
                    index
                ).ImageViewHandle;

                m_gpu.Bindings.WriteSampledImage(
                    arrayElement: 0,
                    binding: binding,
                    descriptorSetHandle: set,
                    imageViewHandle: view
                );
            } else {
                // Pipeline buffers are raw (ByteAddressBuffer), so the element stride is zero.
                m_gpu.Bindings.WriteBuffer(
                    binding: binding,
                    bufferHandle: ResolveBuffer(
                        resource,
                        input.Name,
                        index
                    ).BufferHandle,
                    bufferSize: (resource.Spec.SizeBytes ?? 0),
                    descriptorSetHandle: set,
                    elementStride: 0,
                    kind: GpuBindingKind.ReadOnlyBuffer
                );
            }
        }
        if (pass.Kind != ShaderPipelinePassKind.Compute) {
            return;
        }
        foreach (var output in pass.Outputs) {
            var resource = m_resourceLookup[output.Name];
            var binding = ports[port++].Binding;

            if (resource.Spec.Kind == ShaderPipelineResourceKind.Image) {
                m_gpu.Bindings.WriteStorageImage(
                    arrayElement: 0,
                    binding: binding,
                    descriptorSetHandle: set,
                    imageViewHandle: ResolveImage(
                        resource,
                        output.Name,
                        HistoryIndex(previous: false, resource: resource, slot: slot)
                    ).ImageViewHandle
                );
            } else {
                m_gpu.Bindings.WriteBuffer(
                    binding: binding,
                    bufferHandle: ResolveBuffer(
                        resource,
                        output.Name,
                        HistoryIndex(previous: false, resource: resource, slot: slot)
                    ).BufferHandle,
                    bufferSize: (resource.Spec.SizeBytes ?? 0),
                    descriptorSetHandle: set,
                    elementStride: 0,
                    kind: GpuBindingKind.ReadWriteBuffer
                );
            }
        }
    }
    private static int HistoryIndex(RuntimeResource resource, int slot, bool previous) {
        if (resource.History) {
            return ((!previous && resource.HistoryWriting)
                ? ((resource.HistoryLatest + 1) % resource.Count)
                : resource.HistoryLatest);
        }
        if (previous) { throw new InvalidDataException(message: $"Resource '{resource.Spec.Name}' is not declared as history."); }
        return InstanceAt(index: slot, resource: resource);
    }
    // Installs a finished build beside the installed graph: allocates its resources, carries compatible storage and live
    // parameters over, and retires the replaced graph once its readers' submissions complete. An allocation
    // failure leaves the installed graph, its extent, its preview and its feedback images intact, and releases exactly
    // what the candidate created.
    private void Install(GraphBuild built, BuildKey key) {
        var next = key.Pipeline!;

        // An install carries history cursors and replaces the checkpoint a rollback restores, so a frame still owed its
        // hand-over's result is settled against the installed graph first.
        SettleHandOver();

        // A candidate's descriptor pools are admitted into the device's heaps before it allocates anything; one that
        // does not fit is refused by name, the installed graph keeps presenting, and nothing grows.
        if (
            key.Candidate &&
            !m_gpu.Bindings.CanAdmit(
                owner: $"shader pipeline {m_name}",
                pools: DescriptorPools(
                    inFlight: m_inFlight,
                    plan: next.Plan,
                    preview: key.Preview.HasValue,
                    stagedRegions: built.StagedRegions
                ),
                refusal: out var refusal
            )
        ) {
            built.Dispose();
            Refuse(
                candidate: true,
                error: new GpuDescriptorHeapRefusalException(message: $"{refusal}; the installed graph keeps running.")
            );

            return;
        }

        var previousPipeline = m_pipeline;
        var previousResources = m_resources;
        var previousLookup = m_resourceLookup;
        var previousAllocation = m_allocationBytes;
        var previousRegionBytes = m_regionBytes;
        var previousPasses = m_passes;
        var previousLabels = m_passLabels;
        var previousClasses = m_passClasses;
        var previousRegionCopyPass = m_regionCopyPass;
        var previousExportCopyPass = m_exportCopyPass;
        var previousReady = m_ready;
        var previousPreview = m_preview;
        var previousSelectedOutput = m_selectedOutput;
        var nextSelectedOutput = DesiredSelection;
        var previousExtent = (m_width, m_height);
        var previousFrameLayout = m_frameLayout;
        var previousFrameRegion = m_frameRegion;
        var previousRegionCopies = m_regionCopies;
        var previousPortShares = m_portShares;
        var previousRowRegions = m_rowRegions;
        var previousCadenceResources = m_cadenceResources;
        var previousCadenceVersions = m_cadenceVersions;
        var previousBufferScratch = m_bufferPublicationScratch;
        var previousBufferSecondScratch = m_bufferPublicationSecondScratch;
        var hadFences = m_slots.Any(predicate: static slot => (slot.Fence is not null));
        var carried = CarriedStoragesOf(
            extent: (key.Width, key.Height),
            plan: next.Plan
        );

        m_pipeline = next;
        m_width = key.Width;
        m_height = key.Height;
        m_selectedOutput = (IsDeclaredImageOutput(
            plan: next.Plan,
            resourceName: nextSelectedOutput
        )
            ? nextSelectedOutput
            : null
        );
        m_preview = null;
        m_resources = [];
        m_resourceLookup = new Dictionary<string, RuntimeResource>(comparer: StringComparer.Ordinal);
        m_passes = [];
        m_ready = false;
        try {
            // A candidate replacing a graph that keeps rendering can be done without: inside the scope an allocation
            // the pool has no room for is refused instead of admitted past the limit, here as in its build
            // (BuildRequest.GivesWay). A first graph, the installed one rebuilt after a device loss, and the replacement
            // of a graph that can no longer render are the instance's least and allocate outside it.
            using (GpuMemoryAdmissionScope.Enter(givesWay: (key.GivesWay && previousReady))) {
                Allocate(
                    built: built,
                    carried: carried,
                    counts: key.Counts,
                    rows: key.Rows
                );
            }
            PreserveLiveParameters(
                next: m_passes,
                previous: previousPasses
            );
            SeedPassRegions();
            ConfigureCadence();
            PrepareBufferPublications(count: next.Plan.Outputs.Count);
            // What an install counts belongs to no submission, whether it installs, fails partway or rebuilds after a
            // device loss.
            m_work.Discard();
            m_installedUnrendered = true;
            // A rebuild of the installed pipeline after a device loss keeps its revision: the loss already withdrew the
            // sample, and the passes are the ones it had.
            m_installedRows = key.Rows;
            m_installedCounts = key.Counts;
            m_installedCounter = CounterOf(plan: key.Pipeline!.Plan);
            m_installedCountRevision = key.CountRevision;
            m_installedPreferredRevision = key.PreferredRevision;
            m_installedRenderExtent = RenderExtentOf(plan: key.Pipeline.Plan);
            m_installedRenderRevision = key.RenderRevision;
            if (key.Candidate) {
                m_pending = null;
                m_resizePending = false;
                m_rebindPending = false;
                m_recountPending = false;
                ConfigureWork();
                ReleaseUndeclaredBindingHolds();
            }
            // Last, once nothing else can fail: a failed install restores the replaced graph whole.
            PreserveCarriedStorages(
                carried: carried,
                previousPlan: previousPipeline?.Plan,
                previous: previousResources
            );
        } catch (Exception error) {
            m_work.Discard();
            m_preview?.Dispose();
            DisposeGraph(
                passes: m_passes,
                resources: m_resources
            );
            built.Dispose();
            m_pipeline = previousPipeline;
            m_resources = previousResources;
            m_resourceLookup = previousLookup;
            m_passes = previousPasses;
            m_passLabels = previousLabels;
            m_passClasses = previousClasses;
            m_regionCopyPass = previousRegionCopyPass;
            m_exportCopyPass = previousExportCopyPass;
            m_ready = previousReady;
            m_allocationBytes = previousAllocation;
            m_regionBytes = previousRegionBytes;
            m_preview = previousPreview;
            m_selectedOutput = previousSelectedOutput;
            (m_width, m_height) = previousExtent;
            m_frameLayout = previousFrameLayout;
            m_frameRegion = previousFrameRegion;
            m_regionCopies = previousRegionCopies;
            m_portShares = previousPortShares;
            m_rowRegions = previousRowRegions;
            m_cadenceResources = previousCadenceResources;
            m_cadenceVersions = previousCadenceVersions;
            m_bufferPublicationScratch = previousBufferScratch;
            m_bufferPublicationSecondScratch = previousBufferSecondScratch;
            if (!hadFences) {
                foreach (var slot in m_slots) { slot.Fence?.Dispose(); slot.Fence = null; slot.DisposeCommands(); }
            }
            if (!key.Candidate || error is DeviceLostException) {
                throw;
            }
            Refuse(
                candidate: true,
                error: ((error is GpuMemoryRefusedException refused) ? AllocationRefusal(refusal: refused) : error)
            );

            return;
        }
        AdoptRegionCopy(built: built);
        built.DisposeUntaken(later: DisposeLater);
        MovePortRegions();
        // The graph installed with the desired selection's preview, so no separate preview is wanted; a preview build
        // still running for it is disposed when it is taken.
        m_previewRequest = null;
        Retire(
            passes: previousPasses,
            preview: previousPreview,
            resources: previousResources
        );
    }
    private static bool IsDeclaredImageOutput(ShaderPipelinePlan plan, string? resourceName) {
        if (resourceName is null) {
            return false;
        }
        return ((plan.FindResource(name: resourceName) is { Declaration.Kind: ShaderPipelineResourceKind.Image, IsConsumed: false } version) &&
            (plan.Storages[version.Storage].Declaration is { Retained: false, Transient: false }));
    }
    // Whether a selected output publishes through the preview: an external image, which the node does not own, is
    // encoded into an RGBA8 image it does. Every other image output publishes itself, a float one included.
    private static bool NeedsPreview(ShaderPipelineResource spec) => ((spec.Kind == ShaderPipelineResourceKind.Image) && spec.IsExternal);
    // Publish the handle, forwarded binding and layout together. A discarded recording leaves the
    // last publication intact, including the metadata a paused capture needs to read it.
    private string PublishSelectedOutput(RuntimeResource selected, int slot) {
        var surface = SelectedPublication(binding: out var binding, layout: out var layout, name: out var name, predicted: false, selected: selected, slot: slot);

        m_publishedBinding = binding;
        m_publishedLayout = layout;
        Publish(surface: surface);
        return name;
    }
    // The selected output's publication at a slot: its surface, the external binding it forwards (null for an image of the
    // node's own) and the layout it rests in. The one routine a commit publishes by and a preparation reserves by
    // (ReserveOutputs), which predicts each pass's outcome from its last.
    private Surface SelectedPublication(RuntimeResource selected, int slot, bool predicted, out string? binding, out GpuImageLayout layout, out string name) {
        (var resource, name, var instance) = PublicationOf(predicted: predicted, selected: selected, slot: slot);
        var surface = Output(selectedResource: selected, published: resource, publishedName: name, instance: instance, slot: slot);

        // An external image selected directly is encoded into the node's own preview target.
        // Only a forwarded image keeps its producer's binding and layout.
        binding = (((selected.Alias.Target is not null) && resource.Spec.IsExternal && surface.IsSameDeviceImage) ? name : null);
        layout = ((binding is null) ? m_outputLayout : ResolveExternalLayout(name: binding));
        return surface;
    }
    private Surface Output(RuntimeResource selectedResource, RuntimeResource published, string publishedName, int instance, int slot) {
        // A buffer output publishes no image; a graph instance's consumers bind the buffer itself (LatestOutputBuffer).
        if (selectedResource.Spec.Kind == ShaderPipelineResourceKind.Buffer) {
            return default;
        }
        if (
            (selectedResource.Alias.Target is null) &&
            NeedsPreview(spec: selectedResource.Spec)
        ) {
            var target = (m_preview?.GetTarget(slot: slot) ?? throw new InvalidOperationException(message: "The preview target is not ready."));

            return Surface.SameDeviceImage(
                target.ImageHandle,
                target.ImageViewHandle,
                target.Width,
                target.Height,
                SurfaceEncoder.CaptureFormat
            );
        }
        var resolved = ResolveImage(
            index: instance,
            name: publishedName,
            resource: published
        );
        var imageHandle = resolved.ImageHandle;
        var imageView = resolved.ImageViewHandle;
        var width = resolved.Width;
        var height = resolved.Height;
        var format = resolved.Format;

        if (!Surface.IsImageFormat(format: format)) {
            throw new InvalidDataException(message: $"The selected output is {format}, which no surface carries.");
        }

        return Surface.SameDeviceImage(
            format: format,
            height: height,
            imageHandle: imageHandle,
            imageViewHandle: imageView,
            width: width
        );
    }

    // The format of the image a node publishes for an image output: an external output through the RGBA8 preview, any
    // other in its own format (Output).
    internal static GpuPixelFormat PublishedFormat(ShaderPipelineResource output) => (NeedsPreview(spec: output)
        ? SurfaceEncoder.CaptureFormat
        : ParseFormat(format: output.Format));

    /// <summary>Parses a resource declaration's format, as every graph image is created and bound by.</summary>
    /// <param name="format">The declared format's name, such as <c>R8G8B8A8Unorm</c>, in any case.</param>
    /// <returns>The format.</returns>
    /// <exception cref="InvalidDataException"><paramref name="format"/> names no <see cref="GpuPixelFormat"/>.</exception>
    public static GpuPixelFormat ParseFormat(string? format) {
        if (Enum.TryParse<GpuPixelFormat>(
            ignoreCase: true,
            result: out var parsed,
            value: format
        )) {
            return parsed;
        }
        throw new InvalidDataException(message: $"Unknown shader pipeline format '{format}'.");
    }

    // Moves the carried storages' instances out of the replaced graph into the installed one, in the states the replaced
    // graph left them in. Contents that persist across frames (history with its ring's cursor, and storage updated in
    // place) keep them; other storage counts as holding nothing, so the installed graph clears it where its plan says a
    // pass reads it before any writes it. Persistent contents are kept only as a set: when one the replaced graph held
    // under the same name is not carried, none is kept, so every one is cleared and a reader of them (a temporal resolve
    // reading its history beside its stationary window) restarts as a unit rather than pairing old parts with new zeros.
    private void PreserveCarriedStorages(IReadOnlyDictionary<int, CarriedStorage> carried, ShaderPipelinePlan? previousPlan, RuntimeResource[] previous) {
        var keepsContents = m_resources.All(predicate: current => (!current.Storage.PersistsContents || carried.ContainsKey(key: current.Storage.Index) ||
            !previous.Any(predicate: old => (old.Storage.PersistsContents && string.Equals(a: old.Spec.Name, b: current.Spec.Name, comparisonType: StringComparison.Ordinal)))));

        foreach (var (index, carry) in carried) {
            var current = m_resources[index];
            var old = carry.Old;

            if (keepsContents && current.Storage.PersistsContents && (old.Storage.PersistsContents == current.Storage.PersistsContents) && (old.History == current.History)) {
                if (current.History) { current.HistoryLatest = old.HistoryLatest; }
                Array.Copy(
                    destinationArray: current.Initialized,
                    length: current.Count,
                    sourceArray: old.Initialized
                );
            }
            CarryStates(
                current: current,
                old: old,
                oldPlan: previousPlan!
            );
            if (old.Images is not null) {
                current.Images = old.Images;
                old.Images = null;
            } else {
                current.Buffers = old.Buffers;
                old.Buffers = null;
            }
        }
    }
    private static void PreserveLiveParameters(RuntimePass[] previous, RuntimePass[] next) {
        var oldByName = previous.ToDictionary(
            pass => pass.Name,
            StringComparer.Ordinal
        );

        foreach (var current in next) {
            if (!oldByName.TryGetValue(key: current.Name, value: out var old)) { continue; }
            // The values are immutable (a write replaces the record, TrySetConfig), so the new pass shares the old
            // pass's. A plan that kept the pass's layout keeps them whole; only a replaced layout is compared.
            if (ReferenceEquals(objA: old.ParametersLayout, objB: current.ParametersLayout)) {
                current.Parameters = old.Parameters;
                continue;
            }
            if (
                (old.ParametersLayout.SizeBytes != current.ParametersLayout.SizeBytes) ||
                (old.ParametersLayout.Slots.Count != current.ParametersLayout.Slots.Count)
            ) {
                continue;
            }
            var compatible = true;

            for (var i = 0; (i < current.ParametersLayout.Slots.Count); i++) {
                var oldSlot = old.ParametersLayout.Slots[i];
                var currentSlot = current.ParametersLayout.Slots[i];

                if (
                    (oldSlot.Name != currentSlot.Name) ||
                    (oldSlot.Type != currentSlot.Type) ||
                    (oldSlot.Offset != currentSlot.Offset)
                ) {
                    compatible = false;
                    break;
                }
            }
            if (
                compatible &&
                System.Text.Json.Nodes.JsonNode.DeepEquals(
                node1: old.ParametersLayout.JsonSchema(),
                node2: current.ParametersLayout.JsonSchema()
            )
            ) {
                current.Parameters = old.Parameters;
            }
        }
    }
    private void Record(RuntimePass pass, int slot, in FrameContext context, nint command) {
        if (pass.Package is not null) {
            RecordPackage(
                command: command,
                context: in context,
                pass: pass,
                slot: slot
            );
            return;
        }
        WritePorts(
            pass: pass,
            slot: slot
        );

        var spec = pass.Spec!;

        if (pass.Kind == ShaderPipelinePassKind.Compute) {
            var handle = command;
            var recorder = m_gpu.Recorder;

            InitializeResources(
                command: handle,
                recorder: recorder
            );
            RecordAccesses(
                command: handle,
                pass: pass,
                recorder: recorder,
                slot: slot
            );
            recorder.BindPipeline(
                bindPoint: GpuBindPoint.Compute,
                commandBufferHandle: handle,
                pipelineHandle: pass.Compute!.Handle
            );
            var extent = (pass.Width, pass.Height);

            BindGroupSets(
                bindPoint: GpuBindPoint.Compute,
                command: handle,
                layout: pass.Compute.LayoutHandle,
                pass: pass,
                slot: slot
            );
            recorder.Dispatch(
                commandBufferHandle: handle,
                groupCountX: extent.Width.CeilingDivide(divisor: spec.GroupSizeX),
                groupCountY: extent.Height.CeilingDivide(divisor: spec.GroupSizeY),
                groupCountZ: 1U.CeilingDivide(divisor: spec.GroupSizeZ)
            );
            return;
        }

        RecordPreBarriers(
            command: command,
            pass: pass,
            slot: slot
        );
        var framebuffer = pass.Framebuffers![slot];
        var recorderGraphics = m_gpu.Recorder;
        var pipeline = pass.Graphics!;

        recorderGraphics.BeginRenderPass(
            command,
            framebuffer
        );
        recorderGraphics.BindPipeline(
            bindPoint: GpuBindPoint.Graphics,
            commandBufferHandle: command,
            pipelineHandle: pipeline.Handle
        );
        var geometry = spec.Geometry;

        if (pass.GeometryBuffer is { } buffer) {
            recorderGraphics.BindVertexBuffer(
                command,
                buffer.BufferHandle,
                (geometry?.VertexBytes ?? buffer.SizeBytes),
                (geometry?.StrideBytes ?? FullscreenTriangle.StrideBytes)
            );
            if (geometry is not null) {
                recorderGraphics.BindIndexBuffer(
                    command,
                    buffer.BufferHandle,
                    geometry.VertexBytes,
                    (geometry.SizeBytes - geometry.VertexBytes),
                    ((geometry.IndexFormat == ShaderPipelineIndexFormat.UInt32)
                        ? GpuIndexFormat.UInt32
                        : GpuIndexFormat.UInt16)
                );
            }
        }
        BindGroupSets(
            bindPoint: GpuBindPoint.Graphics,
            command: command,
            layout: pipeline.LayoutHandle,
            pass: pass,
            slot: slot
        );
        if (geometry is not null) {
            recorderGraphics.DrawIndexed(
                commandBufferHandle: command,
                indexCount: ((uint)geometry.Indices.Count)
            );
        } else {
            recorderGraphics.Draw(
                commandBufferHandle: command,
                parameters: new GpuDrawParameters(
                    3,
                    1
                )
            );
        }
        recorderGraphics.EndRenderPass(
            commandBufferHandle: command
        );
    }
    private void Release(bool wait) {
        CancelBuilds();
        // A node that never allocated submitted nothing, so it drains nothing and touches no device context.
        if (
            wait &&
            HoldsDeviceObjects
        ) {
            WaitAll();
            m_device.WaitIdle();
        }
        ReleaseGraph();
        RetireBindingHolds();
        m_ownedStandIns?.Release(wait: wait);
        ReleaseRegions();
        ReleaseRegionCopy();
    }
    // A build in flight creates objects on the device, so it never outlives the device: a node whose runtime has an image
    // table retires it there, discarded on the pool as it finishes, and the runtime waits it out before the device is
    // recreated or destroyed (GpuImageLeases.DrainDisposals); a node on its own waits it out here.
    private void CancelBuilds() {
        m_build.Retire(discard: built => built.Discard(later: DisposeLater), retired: m_images?.RetiredBuilds);
        m_buildKey = default;
        CancelPreviewBuild();
    }
    // Disposes the installed graph and everything that follows it: timing, cadence recovery, objects waiting to retire,
    // frame leases, the preview, readback and encoder, and the frame slots. Persistent binding holds, regions and the
    // region-copy pipeline the host's bindings rest on are the caller's to release.
    private void ReleaseGraph() {
        ReleaseTiming();
        ReleaseCadenceRecovery();
        DisposeGraph(
            passes: m_passes,
            resources: m_resources
        );
        ReleasePreparedPorts();
        ReleaseRetired();
        RetireAllLeases();
        // The installed graph's copy pool went with its first pass, and the copies a frame owed with its slots.
        m_regionCopies = null;
        m_copyRecording = null;
        // Published images and buffers belonged to the released graph or were held from one; neither stays published.
        m_lastSurface = default;
        ClearBufferPublications();
        m_publishedStateTick = null;
        m_publishedFrame = null;
        m_previousSurface = default;
        m_preview?.Dispose();
        m_preview = null;
        m_readback?.Dispose();
        m_readback = null;
        m_encoder?.Dispose();
        m_encoder = null;
        m_readbackBytes = 0UL;
        foreach (var slot in m_slots) {
            slot.DisposeCommands();
            slot.Fence?.Dispose();
            slot.Fence = null;
            slot.ReadbacksOwed = false;
        }
        Array.Clear(array: m_pendingRenders);
        m_passes = [];
        m_resources = [];
        m_resourceLookup = new Dictionary<string, RuntimeResource>(comparer: StringComparer.Ordinal);
        m_allocationBytes = 0;
        m_regionBytes = 0;
        m_passLabels = [];
        m_passClasses = [];
        m_regionCopyPass = -1;
        m_exportCopyPass = -1;
        m_frameLayout = null;
        m_frameRegion = null;
        m_rowRegions = [];
        m_ready = false;
        m_work.Invalidate();
    }
    private ShaderPipelineExternalImage StandInFor(GpuPixelFormat format) =>
        (SharedStandIns ?? (m_ownedStandIns ??= new RenderGraphStandIns())).ImageFor(
            format: format,
            gpu: m_device.Services
        );
    // Validates every bound external resource against the frame's latch before a frame or output re-presentation
    // records: an external image whose span ended releases its hold and is replaced by its declared format's stand-in;
    // an external buffer whose span ended releases its hold and withholds the render, since buffers have no stand-in.
    private bool ValidateBindingsForRecord(in DeliveryLatch latch) {
        var ready = true;

        foreach (var resource in m_resources) {
            var declaration = resource.Spec;

            if (!declaration.IsExternal) {
                continue;
            }
            if (declaration.Kind == ShaderPipelineResourceKind.Image) {
                if (
                    m_externalImages.TryGetValue(key: declaration.Name, value: out var bound) &&
                    !bound.Image.TryRead(latch: in latch, image: out _)
                ) {
                    ClearLease(name: declaration.Name);
                    ReleaseBindingHold(name: declaration.Name);
                    m_externalImages[declaration.Name] = new BoundExternalImage(
                        Image: StandInFor(format: ParseFormat(format: declaration.Format))
                    );
                }
            } else if (
                !declaration.IsHostBuffer &&
                m_externalBuffers.TryGetValue(key: declaration.Name, value: out var boundBuffer) &&
                !boundBuffer.Binding.TryRead(latch: in latch, resolved: out _)
            ) {
                // The binding stays, unreadable, so every frame until the host binds the buffer again is held back here
                // rather than refused later as unbound.
                ReleaseBindingHold(name: declaration.Name);
                ready = false;
            }
        }

        return ready;
    }
    // The label of the frame the node commits: its route, every external binding and every unbound read.
    private DeliveryLabel FrameBindingLabel() {
        var union = m_bindingUnion;

        union.Clear();
        union.Add(label: Route);
        foreach (var resource in m_resources) {
            var declaration = resource.Spec;

            if (!declaration.IsExternal) {
                continue;
            }
            if (declaration.Kind == ShaderPipelineResourceKind.Image) {
                if (m_externalImages.TryGetValue(key: declaration.Name, value: out var bound)) {
                    union.Add(label: bound.Image.Label);
                }
            } else if (
                !declaration.IsHostBuffer &&
                m_externalBuffers.TryGetValue(key: declaration.Name, value: out var boundBuffer)
            ) {
                union.Add(label: boundBuffer.Binding.Label);
            }
        }
        if (Reads is { } reads) {
            union.Add(label: reads.Label);
        }

        return union.Build();
    }
    private bool TryResolveExternalImage(string name, out ShaderPipelineResolvedImage resolved, out DeliveryLabel label) {
        if (
            m_externalImages.TryGetValue(key: name, value: out var bound) &&
            bound.Image.TryRead(latch: in m_frameLatch, image: out resolved)
        ) {
            label = bound.Image.Label;

            return true;
        }

        resolved = default;
        label = DeliveryLabel.Unclassified;

        return false;
    }
    private GpuImageLayout ResolveExternalLayout(string name) =>
        (TryResolveExternalImage(label: out _, name: name, resolved: out var resolved)
            ? resolved.Layout
            : throw new InvalidDataException(message: $"External image '{name}' is not readable at the frame's latch."));
    private IGpuBuffer ResolveBuffer(RuntimeResource resource, string name, int index) {
        if (resource.Buffers is not null) {
            return resource.Buffers[InstanceAt(
                index: index,
                resource: resource
            )];
        }
        if (
            m_externalBuffers.TryGetValue(
                key: name,
                value: out var buffer
            ) &&
            buffer.Binding.TryRead(latch: in m_frameLatch, resolved: out var resolved)
        ) {
            return resolved.Buffer;
        }
        throw new InvalidDataException(message: $"External buffer '{name}' is not bound.");
    }
    private ShaderPipelineResolvedImage ResolveImage(RuntimeResource resource, string name, int index) =>
        ResolveImage(index: index, label: out _, name: name, resource: resource);
    private ShaderPipelineResolvedImage ResolveImage(RuntimeResource resource, string name, int index, out DeliveryLabel label) {
        if (
            resource.Spec.IsExternal &&
            TryResolveExternalImage(label: out label, name: name, resolved: out var external)
        ) {
            return external;
        }
        if (resource.Images is not null) {
            var image = resource.Images[InstanceAt(
                index: index,
                resource: resource
            )];

            label = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);

            return new ShaderPipelineResolvedImage(
                image.ImageHandle,
                image.ImageViewHandle,
                image.Width,
                image.Height,
                ParseFormat(format: resource.Spec.Format),
                GpuImageLayout.Undefined
            );
        }
        throw new InvalidDataException(message: $"External image '{name}' is not bound.");
    }
    // The candidate graph's declaration of a named external resource of the kind, or null when no graph is queued or
    // installed.
    private ShaderPipelineResource? ValidateExternalBinding(string name, ShaderPipelineResourceKind kind) {
        var plan = (m_pending?.Plan ?? m_pipeline?.Plan);

        if (plan is null) {
            return null;
        }
        // An indexed loop, not a predicate or an interface enumerator: a graph instance binds its inputs on every frame,
        // and either would allocate.
        var resources = plan.Resources;

        for (var index = 0; (index < resources.Count); index++) {
            var resource = resources[index];

            if (
                string.Equals(
                    a: resource.Name,
                    b: name,
                    comparisonType: StringComparison.Ordinal
                ) &&
                resource.Declaration.IsExternal &&
                (resource.Declaration.Kind == kind)
            ) {
                return resource.Declaration;
            }
        }

        throw new ArgumentException(
            message: $"Resource '{name}' is not a declared external {kind} in the candidate graph.",
            paramName: nameof(name)
        );
    }
    private void ValidateExternalResources() {
        foreach (var resource in m_resources) {
            var declaration = resource.Spec;

            if (!declaration.IsExternal) {
                continue;
            }
            if (declaration.Kind == ShaderPipelineResourceKind.Image) {
                if (!TryResolveExternalImage(
                    label: out _,
                    name: declaration.Name,
                    resolved: out var image
                )) {
                    throw new InvalidDataException(message: $"External image '{declaration.Name}' has not been bound.");
                }
                // A bound image carries its binder's extent and format, such as another graph instance's output rendered at
                // its own footprint's extent, in RGBA8 or the float working format: a pass only ever samples an external
                // image, whole, so its declared dimensions only size the passes that resolve their extent from it and its
                // declared format only the stand-in's.
                if (!Surface.IsImageFormat(format: image.Format)) {
                    throw new InvalidDataException(message: $"External image '{declaration.Name}' has format {image.Format}, which no pass samples.");
                }
            } else if (
                !m_externalBuffers.TryGetValue(
                    key: declaration.Name,
                    value: out var buffer
                ) ||
                !buffer.Binding.TryRead(latch: in m_frameLatch, resolved: out var resolvedBuffer)
            ) {
                throw new InvalidDataException(message: $"External buffer '{declaration.Name}' has not been bound.");
            } else if (resolvedBuffer.Buffer.SizeBytes < declaration.SizeBytes.GetValueOrDefault()) {
                throw new InvalidDataException(message: $"External buffer '{declaration.Name}' is {resolvedBuffer.Buffer.SizeBytes} bytes; expected at least {declaration.SizeBytes}.");
            }
        }
    }
    private static void ValidatePlan(ShaderPipelinePlan plan) {
        if (
            (plan.Passes.Count == 0) ||
            (plan.Resources.Count == 0)
        ) {
            throw new InvalidDataException(message: "A shader pipeline needs resources and passes.");
        }
        var resources = plan.Resources.ToDictionary(
            item => item.Name,
            StringComparer.Ordinal
        );

        foreach (var pass in plan.Passes.Where(predicate: static pass => (pass.Declaration?.IsGraphics == true))) {
            if (pass.Declaration!.InputReferences.Any(predicate: input => (resources[input.Name].Declaration.Kind == ShaderPipelineResourceKind.Buffer))) {
                throw new InvalidDataException(message: $"Graphics pass '{pass.Name}' cannot consume a storage buffer through the graphics binding contract.");
            }
        }
    }
    private void WaitAll() {
        for (var index = 0; (index < m_slots.Length); index++) {
            if (m_slots[index].Fence is not null) {
                WaitSlot(slot: index);
            }
            m_slots[index].Leases.RetireAll();
        }
    }
    // The one door a slot's fence is waited through before the slot is reused or released. A wait that returns proves
    // the slot's previous submission completed, which the node's completions and every readback pass then retire; a lost
    // device throws here, so nothing is retired for an interrupted submission. A submission that never reached the queue
    // proves nothing: its readbacks are dropped and the node's other slots settled (AbandonSlot).
    private void WaitSlot(int slot) {
        var fence = m_slots[slot].Fence!;

        try {
            fence.Wait();
        } catch (GpuSubmissionAbandonedException) {
            AbandonSlot(slot: slot);

            return;
        }
        NoteWaited(fence: fence);
        if (m_slots[slot].Settled != m_slots[slot].Submission) {
            m_slots[slot].Settled = m_slots[slot].Submission;
            CompletePackageReadbacks(slot: slot);
        }
        m_completedSubmissions = Math.Max(m_completedSubmissions, m_slots[slot].Submission);
    }

    /// <summary>Binds a host-owned buffer for a named external resource other than a host buffer port, which binds a
    /// region the node owns (<see cref="BindRegion"/>). The node never disposes it.</summary>
    /// <param name="name">The external buffer resource.</param>
    /// <param name="buffer">The classified external buffer and its optional content publication.</param>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or names no declared external buffer, or
    /// <paramref name="buffer"/> is unclassified.</exception>
    public void BindBuffer(string name, ShaderPipelineExternalBuffer buffer) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!buffer.IsClassified) {
            throw new ArgumentException(
                message: $"External buffer '{name}' has an unclassified delivery label.",
                paramName: nameof(buffer)
            );
        }
        if (ValidateExternalBinding(
            kind: ShaderPipelineResourceKind.Buffer,
            name: name
        ) is { IsHostBuffer: true }) {
            throw new ArgumentException(
                message: $"Resource '{name}' is a host buffer port, which binds a region the node owns (BindRegion).",
                paramName: nameof(name)
            );
        }
        ReleaseBindingHold(name: name);
        _ = m_externalBuffers.TryGetValue(key: name, value: out var previous);
        m_externalBuffers[name] = new ExternalBuffer(
            Binding: buffer,
            Generation: previous.Generation,
            LastBuffer: previous.LastBuffer,
            LastPublication: previous.LastPublication
        );
    }
    /// <summary>Binds a host-owned image for a named external resource. The node never disposes it. The image must be
    /// classified, have non-zero handles, and may have any extent: a pass samples it whole.</summary>
    /// <param name="name">The declared external image resource.</param>
    /// <param name="image">The classified external image.</param>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or names no declared external image, or
    /// <paramref name="image"/> is unclassified or has a zero handle.</exception>
    public void BindImage(string name, ShaderPipelineExternalImage image) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!image.IsClassified) {
            throw new ArgumentException(
                message: $"External image '{name}' has an unclassified delivery label.",
                paramName: nameof(image)
            );
        }
        if (!image.HasHandles) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(image),
                message: "External image handles must be non-zero."
            );
        }
        _ = ValidateExternalBinding(
            kind: ShaderPipelineResourceKind.Image,
            name: name
        );
        ClearLease(name: name);
        ReleaseBindingHold(name: name);
        m_externalImages[name] = new BoundExternalImage(Image: image);
    }
    /// <summary>Releases every graph, recorder and GPU object the node holds, waiting for its submissions, and refuses a
    /// capture still armed on it.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        m_capture.Refuse(error: new ObjectDisposedException(objectName: nameof(ShaderPipelineRenderNode)));
        Release(wait: true);
    }
    /// <summary>Releases the node's device-derived GPU resources after the device was lost, so the next
    /// <see cref="ProduceFrame"/> rebuilds them against the replacement device. The published image is destroyed with the
    /// device, and a capture armed at the loss is refused (<see cref="CaptureRequestSlot.RefuseForDeviceLoss"/>). A paused
    /// node presents nothing after the rebuild, and a capture of it reports that no completed output exists, until a
    /// step, resume or reset renders.</summary>
    public void OnDeviceLost() {
        Release(wait: false);
        // The replacement device is a new build input, including for a first candidate that never installed.
        m_pending ??= m_refusedPending;
        ForgetRefusal();
        m_lastSwapError = null;
        m_publicationLost = true;
        m_capture.RefuseForDeviceLoss();
    }
    /// <summary>Renders one frame of the installed graph and returns its published surface. A lease bound for this frame
    /// that no submission of it samples is retired before this returns.</summary>
    /// <param name="context">The frame's fixed-step and presentation context.</param>
    /// <returns>The latest published surface, or an empty surface before the node has published one or once it is
    /// disposed.</returns>
    public Surface ProduceFrame(in FrameContext context) {
        if (BeginFrame(context: in context)) {
            RecordPendingFrame();
        }
        return EndFrame();
    }

    private Surface Produce(in FrameContext context) {
        if (m_disposed) {
            return default;
        }
        // A node no runtime drives decides its own withdrawal here; under a runtime, its generation pass at the same latch
        // already did (RenderGraphRuntime.ApplyGenerations), and this finds nothing ended.
        _ = WithdrawIfRetainedEnded(latch: in m_frameLatch);
        // Publishes the newest finished submission's counts, paused or not, so a held frame still completes them.
        PollReadbacks();
        // A node with nothing published (never rendered, or reset) owes an initialization frame. That frame is its own
        // obligation: a step requested before it renders stays pending and advances one submission beyond it. A device
        // loss withdraws the output without owing one. A buffer publishes a frame without a display surface.
        var published = (m_publishedFrame.HasValue || !m_lastSurface.IsEmpty || m_publicationLost);
        var stepping = (
            Paused &&
            (m_steps != 0) &&
            published
        );

        RetireCompleted();
        CheckCounts();
        // A reload, a row upsert, a resize or a recount replaces the graph; it is not a step, so a paused frame builds and
        // installs it too, rendering nothing.
        m_advances++;
        EnsureBuild();
        InstallPending();
        InstallPendingPreview();
        // Nothing is installed yet: the first graph, or the installed pipeline rebuilt after a device loss, is building.
        if (
            (m_pipeline is null) ||
            !m_ready
        ) {
            return default;
        }
        // A growing package may already have packed data for the new counts. Keep the last image until matching
        // scratch and recorders install, including when their build was refused.
        if (CountsChanged) {
            return m_lastSurface;
        }
        // A step renders the candidate it was requested after, so it waits while that candidate builds.
        if (
            stepping &&
            ((m_pending is not null) || m_resizePending)
        ) {
            if (m_frame != 0) {
                PinStandingCaptureIfOffered();
                CaptureIfPending();
            }
            return m_lastSurface;
        }
        // A paused frame with no step owed presents the last image. A selection re-publishes the last rendered frame,
        // so on a graph that has not rendered since a paused install it waits for that graph's first frame. After a device
        // loss the last image is empty, and a capture served here reports that no completed output exists.
        if (
            Paused &&
            (m_steps == 0) &&
            m_ready &&
            published &&
            (!m_outputRefreshRequested || m_installedUnrendered || m_publicationLost)
        ) {
            if (m_frame != 0) {
                PinStandingCaptureIfOffered();
                CaptureIfPending();
            }
            return m_lastSurface;
        }
        if (
            Paused &&
            (m_steps == 0) &&
            m_ready &&
            m_outputRefreshRequested &&
            (m_frame != 0)
        ) {
            if (ValidateBindingsForRecord(latch: in m_frameLatch)) {
                PresentSelectedOutput();
                CaptureIfPending();
            }
            return m_lastSurface;
        }
        // A node shown at its own extent presents no frame rendered at an extent it was not asked for.
        if (ShownAtItsExtent && RendersAnotherExtent) {
            return m_lastSurface;
        }
        if (!ValidateBindingsForRecord(latch: in m_frameLatch)) {
            return m_lastSurface;
        }
        if (stepping) {
            m_steps--;
        }
        ValidateExternalResources();
        ValidateLeases();

        // An exported output is copied only on a frame its reader has released it, and every write begun is ended
        // (CloseFrame).
        var exported = ExportedImage;

        if (
            (exported is not null) &&
            !m_export!.TryBeginWrite()
        ) {
            exported = null;
        }

        m_open.Exported = exported;
        m_open.Context = context;
        m_open.Job = PrepareFrame(exported: exported);
        m_open.Pending = true;
        return default;
    }

    // What preparation reserved for one frame's recording.
    private readonly record struct FrameJob(int Slot, RuntimeResource Selected, bool Previewed, IGpuExportableImage? Exported, DeliveryLabel BindingLabel);

    // Reserves the next slot: its previous submission retired, its leases retired, its regions bound, this frame's leases
    // held and the cadence checkpointed, so a failed recording can roll back.
    private FrameJob PrepareFrame(IGpuExportableImage? exported) {
        m_recording.PreparedAt = Stopwatch.GetTimestamp();
        UpdateRenderExtents();

        var selectedResource = m_resourceLookup[(m_selectedOutput ?? m_pipeline!.Plan.DefaultOutput)];
        var slotIndex = ((int)(m_frame % m_inFlight));
        var slot = m_slots[slotIndex];

        WaitSlot(slot: slotIndex);
        m_latestSlot = slotIndex;
        PrepareTiming(slot: slotIndex);
        slot.Leases.RetireAll();
        BindRegionBuffers(slot: slotIndex);
        HoldLeases();
        PrepareFrameCommands();
        m_commands.Clear();
        m_stoodExternal.Clear();
        BeginCadenceFrame(slot: slotIndex);
        m_open.RecordingFault = (m_device.Services.Faults?.TakeRecordingDue() ?? 0L);
        // What a pass's recording would change outside the instance is changed here, on the frame thread, so the
        // recording itself may run on any thread (IRenderGraphPackageRecorder.PrepareRecord). A preparation that fails
        // fails the recording, which then abandons the frame as any failed recording does.
        try {
            foreach (var pass in m_passes) {
                pass.Package?.PrepareRecord(context: in m_open.Context);
            }
        } catch (Exception error) when (error is not DeviceLostException) {
            m_open.PrepareFailure = ExceptionDispatchInfo.Capture(source: error);
        }
        m_recording.PrepareEndedAt = Stopwatch.GetTimestamp();
        return new FrameJob(
            BindingLabel: FrameBindingLabel(),
            Exported: exported,
            Previewed: NeedsPreview(spec: selectedResource.Spec),
            Selected: selectedResource,
            Slot: slotIndex
        );
    }
    // Records the slot's lists: every pass, or its decision for a lane, the region copies, the preview, the export copy and
    // the presentation, which the frame's last list records after its passes.
    private void RecordFrame(in FrameContext context, in FrameJob job) {
        m_recording.RecordedAt = Stopwatch.GetTimestamp();

        var slotIndex = job.Slot;
        var commands = m_commands;
        var command = BeginFrameCommands(slot: slotIndex);

        m_open.PrepareFailure?.Throw();
        command = RecordPasses(
            command: command,
            commands: commands,
            context: context,
            slot: slotIndex
        );
        if (m_open.RecordingFault is > 0L and var fault) {
            throw new GpuRecordingFaultException(recording: fault);
        }
        RecordRegionCopies(
            commands: commands,
            slot: slotIndex
        );
        if (job.Previewed) {
            var selectedResource = job.Selected;

            m_preview!.Record(
                PreviewSource(
                    selected: selectedResource,
                    slot: slotIndex
                ),
                ResolveImage(
                    selectedResource,
                    selectedResource.Spec.Name,
                    HistoryIndex(previous: false, resource: selectedResource, slot: slotIndex)
                ),
                slotIndex,
                command
            );
        }
        FinalizeOutputs(
            command: command,
            exported: job.Exported,
            slot: slotIndex
        );
        // The region copies' list runs first in the submission, so the frame's list resolves its timestamps too.
        ResolveTimings(command: command, slot: slotIndex);
        EndRecordedList(command: command);
        m_recording.RecordEndedAt = Stopwatch.GetTimestamp();
    }
    // Submits the recorded lists and publishes what they write. From the submission on the queue owns the write: a
    // later export or readback failure must not reuse this submission slot or roll the committed history back.
    private Surface CommitFrame(in FrameJob job, out ulong exportValue, out bool exportWritten) {
        m_recording.CommittedAt = Stopwatch.GetTimestamp();
        exportValue = 0UL;
        exportWritten = false;

        var slotIndex = job.Slot;
        var slot = m_slots[slotIndex];
        var exported = job.Exported;

        exported?.BeginWrite();
        SubmitCounted(
            commands: m_commands,
            slot: slotIndex
        );
        if (job.Previewed) { m_preview!.Submitted(slot: slotIndex); }
        CommitCadenceFrame(fence: slot.Fence!);
        m_frame++;
        m_frameLeases.MoveTo(destination: slot.Leases);
        NoteRenderGrid();
        NoteRenderCompletion(fence: slot.Fence!, slot: slotIndex);
        PublishBuffers(slot: slotIndex);
        _ = PublishSelectedOutput(selected: job.Selected, slot: slotIndex);
        m_publishedLabel = job.BindingLabel;
        Retain(label: in job.BindingLabel);
        m_publishedStateTick = Frame.StateTick;
        m_publishedAtRequestedExtent = !RendersAnotherExtent;
        m_outputRefreshRequested = false;
        m_installedUnrendered = false;
        m_publishedFrame = m_frame;
        OwePackageCommits();
        SubmitPackageReadbacks(slot: slotIndex);
        SubmitTiming(fence: slot.Fence!, slot: slotIndex);
        if (exported is not null) {
            if (DefersExportCompletion) {
                OweExportCompletion(image: exported);
            } else {
                exportValue = exported.CompleteWrite();
                exportWritten = true;
            }
        }
        CaptureIfPending();
        NoteCommitted();
        return m_lastSurface;
    }

    // Invoked after a capture request arms on this node so an owning RenderGraphRuntime observes direct captures
    // without scanning every node on each frame.
    internal Action? CaptureArmed { get; set; }

    /// <summary>Requests a capture of the next completed output frame, an image no surface carries through the display
    /// encode's SDR (<see cref="SurfaceEncoder"/>).</summary>
    public void RequestCapture(FrameCaptureRequest request) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        m_capture.Arm(
            request,
            PendingCapturePath
        );
        CaptureArmed?.Invoke();
    }
    /// <summary>Withdraws the node's published image and buffers, as a device loss does, without releasing its graph:
    /// it publishes nothing until it renders again, a paused node presents nothing and owes no initialization frame, a
    /// selected output is not presented again from the graph's images, and a capture served without rendering reports
    /// that no completed output exists. The runtime calls it when a host withdraws what the instance published
    /// (<see cref="IRenderGraphInstances.Withdraw"/>).</summary>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    public void WithdrawPublication() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        Unpublish();
        m_publicationLost = true;
    }
    // Publishes no image and no buffer, the state a reset and a withdrawal both leave the publication in.
    private void Unpublish() {
        ClearBufferPublications();
        m_publishedBinding = null;
        Publish(surface: default);
        m_publishedLabel = default;
        m_publishedStateTick = null;
        m_publishedFrame = null;
    }
    /// <summary>Clears all history state and resets the presentation counter. Submissions in flight complete first; the
    /// completed work sample is then withdrawn, and <see cref="ResetSubmission"/> marks where counting since this reset
    /// begins. Every slot holds each pass's current block again, so what the first frame after a reset uploads
    /// never depends on how many frames ran before it.</summary>
    public void Reset() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        WaitAll();
        DiscardInstances();
        m_frame = 0;
        m_steps = 0;
        m_outputRefreshRequested = false;
        Unpublish();
        SeedPassRegions();
        ResetWork();
    }
    /// <summary>Requests a new frame extent. The pipeline is rebuilt at the new extent as a candidate beside the
    /// installed graph, exactly like a reload: its pipelines build on the thread pool while the installed graph keeps
    /// producing at its current extent, unless the node is <see cref="ShownAtItsExtent"/>, and it installs at the first
    /// frame boundary after. No capture reads a frame rendered meanwhile. History whose resolved
    /// extent is unchanged carries over with its contents, history whose extent changes starts again from its declared
    /// initialization, and the old graph retires like any replaced graph. A resize replaces the graph and is not a step:
    /// a paused instance builds and installs it too, renders nothing, and keeps publishing its last image until its next
    /// step, resume or reset. A refused candidate leaves the installed graph at its old extent, records
    /// <see cref="LastSwapError"/>, and is retried when a different extent is requested or when something it was refused
    /// on changes (the operator's GPU faults, heap space for a heap refusal, or room in the budget for a budget refusal).
    /// Requesting the extent already requested does nothing.</summary>
    /// <param name="width">The requested frame width, in pixels.</param>
    /// <param name="height">The requested frame height, in pixels.</param>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is zero.</exception>
    public void Resize(uint width, uint height) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        ArgumentOutOfRangeException.ThrowIfZero(width);
        ArgumentOutOfRangeException.ThrowIfZero(height);
        // An exported output is the export's extent, whatever extent the node is asked for.
        if (m_export is { } export) {
            (width, height) = (export.Width, export.Height);
        }
        if (
            (width == m_requestedWidth) &&
            (height == m_requestedHeight)
        ) {
            return;
        }
        m_requestedWidth = width;
        m_requestedHeight = height;
        ForgetRefusal();
        if (
            !m_ready ||
            (m_pipeline is null)
        ) {
            // Nothing is allocated, so the next graph built is simply built at the new extent.
            m_width = width;
            m_height = height;
            m_resizePending = false;
            return;
        }
        m_resizePending = (
            (width != m_width) ||
            (height != m_height)
        );
    }
    /// <summary>Publishes a declared image output by name. A float or external output is published through a float
    /// preview, which is allocated here for an installed graph (or built with the graph that installs next), so a frame
    /// never creates one; the previous preview retires like a replaced graph. A selection is neither a replacement nor a
    /// step: a paused instance re-publishes its last rendered frame through the new selection without rendering, and on
    /// a graph installed while paused that has not rendered yet, the selection is published with that graph's first
    /// frame.</summary>
    /// <param name="name">The name of a live image version: a public output or an intermediate one.</param>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> names no live image version, or names a version its
    /// successor overwrites within the frame, or names transient or retained intermediate storage shared by every
    /// frame slot, whose contents cannot be leased as a public output.</exception>
    /// <exception cref="InvalidOperationException">No pipeline is installed or queued, or the preview for the selection
    /// could not be allocated or would take the node's owned bytes past <see cref="BudgetBytes"/>; the previous selection
    /// stays published.</exception>
    public void SelectOutput(string name) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var pipeline = (m_pipeline ?? (m_pending ?? throw new InvalidOperationException(message: "No shader pipeline is installed.")));
        var resourceName = name;
        var version = pipeline.Plan.FindResource(name: name);

        if (version is not { Declaration.Kind: ShaderPipelineResourceKind.Image }) {
            throw new ArgumentException(
                message: $"Output {name} is not a declared image resource.",
                paramName: nameof(name)
            );
        }
        if ((pipeline.Plan.Storages[version.Storage].Declaration is { } storage) && (storage.Retained || storage.Transient)) {
            throw new ArgumentException(message: $"Output '{name}' uses {(storage.Retained ? "retained" : "transient")} intermediate storage shared by every frame slot, so it cannot be published.", paramName: nameof(name));
        }
        if (version.IsConsumed) {
            throw new ArgumentException(
                message: $"Output {name} is overwritten by '{version.Successor}' within the frame, so its contents are discarded before publication.",
                paramName: nameof(name)
            );
        }
        if (
            m_ready &&
            ReferenceEquals(
            objA: pipeline,
            objB: m_pipeline
        ) &&
            !RequestPreview(
            name: resourceName,
            selected: m_resourceLookup[resourceName]
        )
        ) {
            return;
        }
        m_selectedOutput = resourceName;
        m_outputRefreshRequested = true;
    }
    /// <summary>Checks, changing nothing, that <see cref="Swap"/> would accept a candidate, so a caller changing more than
    /// one node can check every candidate before swapping any.</summary>
    /// <param name="pipeline">The candidate.</param>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="pipeline"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">The candidate's compilation failed, its plan is not one a node runs, it
    /// names a package no recorder serves, it keeps history on a node with fewer than two frame slots, or it does not
    /// declare a bound host buffer port (<see cref="BindRegion"/>) as a host buffer port of the bound region's
    /// size.</exception>
    public void RequireSwappable(CompiledShaderPipeline pipeline) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        ArgumentNullException.ThrowIfNull(pipeline);
        if (!pipeline.IsSuccess) {
            throw new InvalidDataException(message: "A failed shader compilation cannot be installed.");
        }
        ValidatePlan(plan: pipeline.Plan);
        ValidatePackages(plan: pipeline.Plan);
        foreach (var (name, region) in m_externalRegions) {
            if ((pipeline.Plan.FindResource(name: name)?.Declaration is not { IsHostBuffer: true } port) || (port.SizeBytes != ((ulong)region.ByteCount))) {
                throw new InvalidDataException(message: $"Host buffer port '{name}' is bound; the candidate must declare it at its {region.ByteCount} bytes, since a name takes another region only after a device loss.");
            }
        }
        if (
            (m_inFlight < 2) &&
            pipeline.Plan.Resources.Any(predicate: static resource => resource.Declaration.History)
        ) {
            throw new InvalidDataException(message: "History requires at least two frame slots.");
        }
    }
    /// <summary>Requests one render while <see cref="Paused"/>. The initialization frame a paused node owes after a
    /// <see cref="Reset"/> never consumes a step, so a step requested before that frame renders one frame beyond it. A
    /// step taken while a candidate or resize builds waits until it installs, then renders once through it.</summary>
    public void Step() => m_steps = checked((m_steps + 1));
    /// <summary>Queues an atomic compiled candidate. The next produced frame starts building its pipelines and shader
    /// modules on the thread pool, so a resize or selection requested before that frame is built with it. The installed
    /// graph keeps presenting until the build finishes; the candidate's resources are then allocated and it installs at
    /// that frame boundary. A swap replaces the graph and is not a step: a paused instance builds and installs the
    /// candidate too, without rendering or consuming a step, and keeps publishing the replaced graph's last image until
    /// its next step, resume or reset renders the candidate. A newer candidate replaces a queued one; one whose build is
    /// already running is discarded when that build is taken.</summary>
    /// <param name="pipeline">The candidate.</param>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="pipeline"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">The candidate cannot be installed on this node
    /// (<see cref="RequireSwappable"/>).</exception>
    public void Swap(CompiledShaderPipeline pipeline) {
        RequireSwappable(pipeline: pipeline);
        m_lastSwapError = null;
        m_pending = pipeline;
        ForgetRefusal();
    }
}
