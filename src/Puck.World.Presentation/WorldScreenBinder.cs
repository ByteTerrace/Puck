using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Platform;
using Puck.Platform.Probes;
using Puck.Hosting;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Client;

namespace Puck.World;

/// <summary>
/// Binds the world's declared <see cref="WorldScreen"/>s to their live GPU sources — the seam between the pure screen
/// data and the engine's per-index provider maps. Each declared screen owns a slot that can carry a registered image
/// producer's feed (<see cref="WorldImageProducers"/>: the test pattern, a QR code, the shared webcam, a desktop
/// capture, or any producer the host registers), a machine output, a camera view, a probe output, a session view,
/// or nothing. Every external image resolves through the capture gate
/// (<see cref="WorldCaptureGate"/>), so a capture shows its declared fill and never its pixels. A row's producer, machine
/// or probe source is a render-graph source instance (<see cref="WorldSourceInstances"/>), opened and published by the
/// runtime, and a camera view or a session is a view instance (<see cref="WorldViewInstances"/>) the binder resolves
/// (<see cref="TryResolveView"/>): cameras share the world's residency, and sessions have their own. Each view's passes
/// bind every screen's image from the reads the graph hands them (<see cref="ISdfScreenSources.ReadOf"/>). They bind every
/// screen declared at boot each frame, and a screen
/// reading nothing is unbound, so a runtime <c>screen.source &lt;index&gt; camera</c>/<c>capture</c> binds without
/// rebuilding anything. A shared singleton so the render factory, the screen verbs, and <c>world.screens</c> read one instance.
/// </summary>
/// <remarks>
/// This type reads the authority only through what each collect publishes (<see cref="WorldPresentationFeed"/>): a machine
/// source instance's upload (<see cref="MachineSource"/>) writes the output its world's machine table names into its
/// region, and the residency reduces the acquired GPU image for lighting. Machine lifecycle mutation (select/link/unlink)
/// routes through <c>ScreenCommandModule</c> submitting a <c>WorldScreenOp</c> through
/// <c>IServerLink.SubmitScreenOp</c>, landing in the ordered submission domain (see <c>WorldScreenOp</c>'s
/// own remarks). Producer, jumbotron-view and probe feeds belong to presentation. Session feeds render the
/// authority-owned observations the instance host admits and releases, from the table each collect publishes (<see cref="WorldObservationTable"/>).
/// <para>An unbound slot (a <see cref="WorldScreenSource.None"/> screen, or a live feed with no signal) binds 0, so the
/// engine leaves its surface unbound. One webcam session is opened engine-wide per sensor and shared by every camera screen
/// naming that sensor. A capture device may expose both streams while supporting only one at a time; a dual open must
/// prove both streams live before it replaces the established feed. Thus N camera screens sample at most two feeds. Single-threaded:
/// <see cref="Publish"/> and simulation-routed screen mutations all run on the launcher's window-pump thread, so no
/// lock guards this state.</para>
/// <para>The binder's device work, what needs a GPU device or its shared resources, the frame presenter, the render
/// graph's running instances, or a camera or capture handing over frames, lives in the <c>WorldScreenBinder.Device.*</c>
/// files, which <c>build/CoverageHardwareOnly.txt</c> leaves out of the CPU suites' line coverage; every other line is reached
/// by a CPU test.</para>
/// </remarks>
public sealed partial class WorldScreenBinder : IDisposable, IWorldScreenPresenter, IWorldViewHost {
    public WorldSkyAudition? SkyLayers { get; init; }
    /// <summary>The observer's live render levers: the optical settings, applied only to actual filmed cameras, and the
    /// cel-shading override and exposure pin, which reach nested worlds.</summary>
    public WorldRenderSettings? Settings { get; init; }

    // The quiet zone a live screen.source <index> qr uses when the verb names none.
    private const int QrDefaultQuietZoneModules = 4;
    // The seat a screen row, a probe export, or a console bind resolves a seat-relative camera against: none of
    // them carries an enclosing seat, so they film seat 1's view.
    private const int DefaultViewSeat = 1;

    // The anchor source for anchored cameras (the client's snapshot-fed entity view). Anchor ids are entity indices,
    // so an Anchored view follows the same interpolated render pose the main world draws without reaching into
    // simulation state or duplicating pose math here.
    private readonly ISdfAnchorSource m_anchors;
    private readonly ICameraCaptureService m_cameraCapture;
    private readonly IProbeKernelHostService m_probeKernelHosts;
    // The D3D12-host GPU capture transport: on the Direct3D 12 host, window/monitor captures AND the shared webcam
    // publish GPU-side into shared simultaneous-access textures the screens sample directly (no CPU round trip); the
    // Vulkan host keeps the CPU path.
    // The factory is non-null only on the D3D12 host, and the render adapter LUID is resolved once from the render device
    // context at the first publish (the device does not exist at construction), so capture feeds open on the render GPU.
    private readonly bool m_hostsOnDirectX;
    // The host's paper-white level, which an HDR capture's room glow is measured against.
    private readonly double m_paperWhiteNits;
    private readonly WorldValueDomainGuard m_domains;
    // The values the authority published at the last collect: every screen's machine output and clock, and every
    // session a screen or an infinity layer observes, are read from them, never from a machine host or the instance host.
    private readonly WorldPresentationFeed m_feed;
    // The client whose delivered definition is the boot world's, as the frame draws it.
    private readonly WorldClient m_client;
    // The boot world's machine instance revision the last published frame saw: a move re-reads every machine screen's
    // extent and tells the audio director to rebind.
    private ulong m_machineRevision;
    private readonly WorldCreationInstances m_stamps;
    private readonly WorldPerceptionAnchor m_perception;
    // Resolved lazily: the facts read the input router, which the composition root registers after this binder.
    private readonly Func<IOverlayPredicateEvaluator> m_facts;
    private readonly WorldSpeechClock m_speech;
    // Keeps external images out of captures; see WorldCaptureGate.
    private readonly WorldCaptureGate m_captureGate;
    // The one delegate the gate resolves fills through (cached so a resolve allocates nothing), and the static converted
    // 1x1 image per capture-fill color a filled external source resolves to.
    private readonly Func<uint, GpuImageLease> m_fillImage;
    private readonly WorldCaptureFills m_fills;

    // The producers every producer source opens through: the five the engine ships, then any the host registers.
    private readonly WorldImageProducers m_producers = new();

    /// <summary>Gets the image producers the binder opens screen sources through, which the render root registers with its
    /// render-graph packages so a source instance opens through the same producers.</summary>
    public WorldImageProducers Producers => m_producers;

    // Whether the host exports shared Direct3D 12 surfaces, on either backend (a Direct3D 12 host samples them directly, a
    // Vulkan host imports them), on a platform that has them. A capture rides the GPU transport only where this holds, and
    // a probe kernel runs on a device of its own only where this holds; otherwise on the render device.
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows10.0.10240")]
    private readonly bool m_exportsSurfaces;
    // The backend-neutral surface-transfer factory — the Vulkan host's camera GPU tier imports its shared camera
    // targets through it (the D3D12 host samples its own resources directly and never calls it for the camera).
    // Null on a headless boot, which composes no presenter and never publishes.
    private readonly INativeImageCaptureService m_windowCapture;

    // On the Vulkan host, the camera GPU tier's headless Direct3D 12 device the targets are allocated on — pinned to the render adapter's LUID so the
    // platform's D3D11 decode device and the Vulkan render device both reach the same physical memory. Each target set
    // made on it is a dependent, so retiring it disposes the device only once the last of their images is released.
    private DisposeAfterDependents<IDisposable>? m_cameraTargetDevice;
    // The exporter over m_cameraTargetDevice, made with it.
    private IGpuSurfaceExporter? m_cameraTargetExporter;
    // The host's shared-surface exporters, or null on a platform with none.
    private readonly IGpuSurfaceExportProvider? m_surfaceExports;

    // The player roster — resolves a seat to its bound camera device (TryGetSeatDevice) and mints the camera<N>
    // tokens screen.camera/probe.status echo. A camera is an input device seated like a gamepad; this binder never
    // opens hardware by device identity, only by (seat, sensor).
    private readonly PlayerRoster m_roster;

    // Every physical camera device seen since boot, by its reconnect-stable InputDeviceId, plus a stable first-seen
    // order for DescribeCamera. A device vanishing (unplugged) drops out of both; a later reconnect (the SAME
    // content-addressed id) re-enumerates fresh.
    private readonly Dictionary<InputDeviceId, CameraDevice> m_cameraDevices = new();
    private readonly List<CameraDevice> m_cameraDeviceOrder = new();
    // One feed per (device, sensor) a consumer has resolved — shared by every screen/probe/HUD source landing on the
    // same device and sensor.
    private readonly Dictionary<(InputDeviceId Device, WorldCameraSensor Sensor), CameraFeed> m_cameraFeeds = new();
    // The live (seat, sensor) demand set, fully recomputed every publish (ReconcileCameraDemand) from the actual
    // consumers — camera-bound screen slots, retained probe sockets, retained HUD frame sources — the richest
    // profile any of them requests for the same pair, then synced against the roster's current seating
    // (ReconcileCameraFeedsToDemand). Never mutated incrementally outside that pair of methods.
    private readonly Dictionary<(int Seat, WorldCameraSensor Sensor), WorldFeedProfile> m_cameraDemand = new();
    // The authored control state per seat (the first camera row authoring controls for a given seat wins, per
    // ResolveSeatCameraControls) — resolved at boot and re-resolved by ReconcileScreens, so an UpsertScreen mutation
    // moves the seat's device live through the per-frame service path.
    private Dictionary<int, WorldCameraControls?> m_seatCameraControls = new();

    private readonly CameraDeviceScanner m_cameraDeviceScanner;

    // Narrates a scan failure once per failure episode (ServiceCameraDevices) rather than every ~2s retry; cleared
    // the moment a scan succeeds again.
    private bool m_cameraDeviceScanFailed;
    // The world's placeable-camera rows — booted from the definition and REPLACED by ReconcileCameras when a camera
    // mutation delivers, so a runtime screen.source <index> view (and every later resolve) reads the LIVE rows.
    private IReadOnlyList<WorldCamera> m_cameras;
    // The screen materials the rows ReconcileScreens last applied name.
    private IReadOnlyList<WorldScreenMaterial> m_screenMaterials;
    private bool m_disposed;
    private long? m_renderAdapterLuid;
    // What every view's engine is built with, stashed by ConfigureViews once the render envelope is known, so a runtime
    // screen.source <index> view registers against the same envelope; the pipelines stay null until then.
    private int m_viewDynamicTransformCapacity;
    private bool m_viewHostsOnDirectX;
    private int m_viewInstanceCapacity;
    private int m_viewProgramWordCapacity;
    private SdfWorldPipelineCatalog? m_viewPipelines;

    /// <summary>Gets the library every residency rendering a world of the presentation shares its baked meshes through:
    /// the world's own, each routed scene's, each session's and each infinity view's. The boot gives it the store of
    /// meshes kept between runs (<c>WorldCacheRoots.Meshes</c>); without one it keeps them for the run.</summary>
    public SdfMeshLibrary MeshLibrary { get; init; } = new();

    // The host's shared-surface exporters; reached only on a route m_exportsSurfaces or a Windows check admitted.
    private IGpuSurfaceExportProvider SurfaceExports => (m_surfaceExports ?? throw new InvalidOperationException(message: "this host exports no shared surfaces"));
    // The exporter over the binder's headless export device on the render adapter, opened on first use and held until
    // its last dependent retires.
    private IGpuSurfaceExporter TargetExporter(long adapterLuid) {
        if ((m_cameraTargetDevice is null) || (m_cameraTargetExporter is null)) {
            m_cameraTargetDevice = new DisposeAfterDependents<IDisposable>(resource: SurfaceExports.OpenExportDevice(adapterLuid: adapterLuid, exporter: out var exporter));
            m_cameraTargetExporter = exporter;
        }

        return m_cameraTargetExporter;
    }

    private DynamicTransform[] m_viewTransforms = [];
    private readonly Dictionary<int, ScreenSlot> m_slots = new();
    // The screen indices declared at boot (construction): the screens the world's views bind, fixed for their lifetime.
    // Distinct from m_slots.Keys, which shrinks and grows as ReconcileScreens removes and recreates entries: an index in
    // this set can always have its slot recreated after removal, while a genuinely new index (never in this set) cannot
    // bind live.
    private readonly HashSet<int> m_bootScreenIndices = new();

    // The boot indices in ascending order, the screens the world's views bind every frame.
    private readonly int[] m_screenIndices;

    // Reused scratch for ReconcileScreens' removal pass, so a screen mutation collects the vanished indices without
    // allocating and never mutates m_slots while enumerating it.
    private readonly List<int> m_reconcileRemovals = new();
    // Camera-view registrations by registration name — each holds the WorldCamera row it was built from and the rig
    // that poses it, so a re-point reuses the same registration and a camera mutation diffs against the row the live view
    // embodies. The render graph runs each as a view instance of that name.
    private readonly Dictionary<string, CameraRegistration> m_cameraViews = new(comparer: StringComparer.Ordinal);
    // The registration name each camera renders under per seat, resolved once, so a probe polling a seat-relative
    // camera's view every frame allocates no name.
    private readonly WorldViewRegistrationNames m_registrationNames = new();
    private readonly HashSet<string> m_parkedViews = new(comparer: StringComparer.Ordinal);
    // Reused scratch for ReconcileCameras (the registered names snapshot walked while m_cameraViews mutates).
    private readonly List<string> m_cameraReconcileScratch = new();
    // A camera screen is a diegetic 160x144 display, not another full-rate player view, so a view refreshes once every N
    // produced frames and its consumers read its latest completed image in between. Frame-count cadence is deterministic
    // and introduces no wall clock.
    private int m_viewRefreshDivisor = 4;

    /// <summary>Initializes the binder over the world's declared screens. A producer, machine or probe row opens nothing
    /// here: it is a source instance the render graph's runtime opens through the registered producers (an absent
    /// camera or an unopenable window leaves the screen unbound and the fault visible in
    /// <c>world.screens</c>/<c>screen.state</c> — loud data, no crash), and a machine's
    /// <c>WorldMachineHost</c> (a peer singleton, already booted by the time this constructor runs) owns
    /// the machine itself.</summary>
    /// <param name="screens">The world's diegetic screens (<see cref="WorldDefinition.Screens"/>).</param>
    /// <param name="cameraCapture">The platform webcam service (CPU tier) the camera screens share one session of.</param>
    /// <param name="windowCapture">The platform compositor window-capture service.</param>
    /// <param name="probeKernels">The platform service that opens the render adapter's probe kernel host, which runs a
    /// probe whose trigger reads a rendered source.</param>
    /// <param name="cameras">The world's placeable cameras a View (jumbotron) screen resolves its camera name against.</param>
    /// <param name="anchors">The entity anchor source used by anchored cameras (the client's snapshot-fed view).</param>
    /// <param name="stamps">The compiled creation-look pool supplying authored entity parts.</param>
    /// <param name="perception">The per-seat perception anchor a seat-relative camera anchor resolves through.</param>
    /// <param name="facts">The overlay facts a ranked camera anchor list selects through (resolved on first use).</param>
    /// <param name="speech">The speech clock a seat-relative camera anchor resolves a speaker's pose through.</param>
    /// <param name="hostsOnDirectX">Whether the host backend is Direct3D 12. Window and monitor captures and the shared
    /// camera ride their GPU tier on both hosts; this flag picks how the shared targets are allocated and sampled, and
    /// that only the Direct3D 12 host converts an HDR display's half-float copies on the device (a Vulkan host reads an
    /// HDR display through the CPU route).</param>
    /// <param name="roster">The player roster — resolves a seat to its bound camera device.</param>
    /// <param name="renderProbe">The render probe each offscreen view's GPU work is registered with while the view
    /// is registered, so <c>world.counters gpu</c> reports it; <see langword="null"/> when nothing reads it (a headless
    /// boot).</param>
    /// <param name="alwaysFillsCaptures">Whether every frame is a capture frame: an offscreen host, which serves
    /// captures and <c>puck parity</c>, so external content never reaches any frame it produces.</param>
    /// <param name="producers">The image producers the host registers beside the four the engine ships, or
    /// <see langword="null"/> for none; each must match a shape in <see cref="WorldImageProducerVocabulary"/>.</param>
    /// <param name="paperWhiteNits">The host's paper-white level, in cd/m², the luminance a working value of one shows at,
    /// which an HDR capture's room glow is measured against.</param>
    /// <param name="domains">The guard that holds the last valid value of a session view's bound value and reports its
    /// transitions.</param>
    /// <param name="screenMaterials">The boot definition's screen materials, which the screens name; absent is none.</param>
    /// <param name="surfaceExports">The host's shared-surface exporters, which the camera, capture and view-export GPU
    /// routes allocate through, or <see langword="null"/> on a platform with none.</param>
    /// <param name="feed">The published values every screen's machine output and clock, and every session a screen or an
    /// infinity layer observes, are read from.</param>
    /// <param name="client">The client whose delivered definition is the boot world's.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldScreenBinder(IReadOnlyList<WorldScreen> screens, WorldPresentationFeed feed, WorldClient client, ICameraCaptureService cameraCapture, INativeImageCaptureService windowCapture, IProbeKernelHostService probeKernels, IReadOnlyList<WorldCamera> cameras, ISdfAnchorSource anchors, WorldCreationInstances stamps, WorldPerceptionAnchor perception, Func<IOverlayPredicateEvaluator> facts, WorldSpeechClock speech, bool hostsOnDirectX, PlayerRoster roster, WorldValueDomainGuard domains, WorldRenderProbe? renderProbe = null, bool alwaysFillsCaptures = false, IReadOnlyList<IWorldImageProducer>? producers = null, double paperWhiteNits = DisplayOutput.SdrWhiteNits, IReadOnlyList<WorldScreenMaterial>? screenMaterials = null, IGpuSurfaceExportProvider? surfaceExports = null) {
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: screens);
        m_domains = domains;
        m_renderProbe = renderProbe;
        ArgumentNullException.ThrowIfNull(argument: feed);
        ArgumentNullException.ThrowIfNull(argument: client);
        ArgumentNullException.ThrowIfNull(argument: cameraCapture);
        ArgumentNullException.ThrowIfNull(argument: windowCapture);
        ArgumentNullException.ThrowIfNull(argument: probeKernels);
        ArgumentNullException.ThrowIfNull(argument: cameras);
        ArgumentNullException.ThrowIfNull(argument: anchors);
        ArgumentNullException.ThrowIfNull(argument: stamps);
        ArgumentNullException.ThrowIfNull(argument: perception);
        ArgumentNullException.ThrowIfNull(argument: facts);
        ArgumentNullException.ThrowIfNull(argument: speech);
        ArgumentNullException.ThrowIfNull(argument: roster);

        m_feed = feed;
        m_client = client;
        m_cameraCapture = cameraCapture;
        m_cameraDeviceScanner = new CameraDeviceScanner(
            cameraCapture,
            TimeSpan.FromSeconds(seconds: 2)
        );
        m_windowCapture = windowCapture;
        m_probeKernelHosts = probeKernels;
        m_cameras = cameras;
        m_screenMaterials = (screenMaterials ?? []);
        m_anchors = anchors;
        m_stamps = stamps;
        m_perception = perception;
        m_facts = facts;
        m_speech = speech;
        m_hostsOnDirectX = hostsOnDirectX;
        m_paperWhiteNits = DisplayOutput.RequirePaperWhite(nits: paperWhiteNits);
        m_roster = roster;
        m_surfaceExports = surfaceExports;
        // Windows-10240 guarded because the shared surfaces are (the composition root hands none below it).
        m_exportsSurfaces = ((surfaceExports is not null) && OperatingSystem.IsWindowsVersionAtLeast(
            major: 10,
            minor: 0,
            build: 10240
        ));
        m_seatCameraControls = ResolveSeatCameraControls(screens: screens);
        m_captureGate = new WorldCaptureGate(
            alwaysFills: alwaysFillsCaptures,
            captureArmed: CaptureArmed
        );
        m_fills = new WorldCaptureFills(consumesExternal: ConsumesExternal);
        m_fillImage = m_fills.Acquire;
        m_producers.Register(producer: new WorldTestPatternProducer());
        m_producers.Register(producer: new WorldQrProducer());
        m_producers.Register(producer: new WorldColorProducer());
        m_producers.Register(producer: new CameraProducer(binder: this));
        m_producers.Register(producer: new CaptureProducer(binder: this));

        foreach (var producer in (producers ?? [])) {
            m_producers.Register(producer: producer);
        }

        foreach (var screen in screens) {
            _ = m_bootScreenIndices.Add(item: screen.Index);

            var slot = new ScreenSlot { DeclaredSource = screen.Source, Index = screen.Index };

            switch (screen.Source) {
                case WorldScreenSource.Producer:
                case WorldScreenSource.Machine:
                    // A source instance the render graph opens and publishes; WorldMachineHost already booted a machine
                    // row's index (if it could) at its own construction.
                    break;
                case WorldScreenSource.View view:
                    // The declared camera screen: resolve its camera name against the world's placeable cameras. An
                    // unknown name is a loud fault (unbound); a known one holds a ViewFeed whose registration is deferred
                    // to ConfigureViews (the render envelope is not known until the frame source has probed it).
                    if (ResolveCamera(name: view.CameraName) is { } camera) {
                        slot.View = new ViewFeed(Name: m_registrationNames.Of(
                            camera: camera,
                            seat: DefaultViewSeat
                        ));
                    } else {
                        slot.DeclaredFault = $"camera '{view.CameraName}' not declared";
                    }

                    break;
                case WorldScreenSource.Session session:
                    // Resolution/attachment is headless-safe (no GPU) and runs NOW, at boot, in every shape — the
                    // observation lease and the destination instance exist regardless of presentation. The view
                    // registration is deferred to ConfigureViews, exactly like a declared View camera's. A fresh slot
                    // has no previous feed to preserve, so a direct assignment
                    // (null on refusal, the resolved feed on success) is the whole job here.
                    slot.Session = ResolveSession(
                        session: session,
                        slot: slot
                    );

                    break;
                case WorldScreenSource.Text text:
                    // No image producer: the decal tier bypasses the source table entirely — the frame source's
                    // ScreenDecals providers read this record back through TextSourceAt each produced frame.
                    slot.Text = text;

                    break;
                case WorldScreenSource.Probe probe:
                    // The declared probe output, a source instance: the feed exists from here on, dark until the probes
                    // host declares the probe writes a texture and its kernel publishes a first frame.
                    _ = GetOrAddProbeFeed(id: probe.Id);

                    break;
                default:
                    // None: no producer — the screen binds 0.
                    break;
            }

            m_slots[screen.Index] = slot;
        }

        m_screenIndices = [.. m_bootScreenIndices.Order()];
        ReconcileMappings(screens: screens);
    }

    /// <summary>Gets the number of camera views registered right now, each an instance the render graph runs. Removing the
    /// last screen wired to a camera releases its view, so this count drops (the pipe-observable witness that a removed
    /// View screen's render stopped).</summary>
    public int ActiveCameraViewCount => m_cameraViews.Count;
    /// <summary>Gets the current produced-frame divisor for camera and session views.</summary>
    public int ViewRefreshDivisor => m_viewRefreshDivisor;

    // Apply one NON-MACHINE source through the runtime machinery — shared by the reconcile-side declared-source
    // change and ApplyNonMachineSource (screen.select's non-machine branch). A Machine source drops any local
    // presentation producer (Server.WorldMachineHost owns the machine itself) but is otherwise a no-op arm.
    //
    // Every transition away from View clears the slot's jumbotron reference and releases the camera registration
    // when no surviving slot films it; a View->View re-point releases the previously-registered camera inside
    // TryView. A producer or probe source is a source instance the render graph opens, so the slot only drops what it
    // shows locally.
    private (bool Ok, string Message) ApplySource(int index, ScreenSlot slot, WorldScreenSource source) {
        slot.DeclaredFault = null;

        var outcome = source switch {
            WorldScreenSource.Machine => (Ok: true, Message: $"screen {index} machine (host-owned)"),
            WorldScreenSource.Producer producer => (Ok: true, Message: $"screen {index} showing producer '{producer.Id}'"),
            WorldScreenSource.Probe probe => ApplyProbeSource(
            index: index,
            probe: probe
        ),
            WorldScreenSource.View view => ApplyViewChange(
            index: index,
            slot: slot,
            view: view
        ),
            // The document's own authored session record, verbatim, projection and resolution included.
            WorldScreenSource.Session session => ApplySessionSource(
            index: index,
            session: session,
            slot: slot
        ),
            WorldScreenSource.Text text => ApplyTextSource(
            index: index,
            slot: slot,
            text: text
        ),
            _ => (Ok: true, Message: $"screen {index} unbound"),
        };

        if (source is not WorldScreenSource.View) {
            ReleaseSlotView(slot: slot);
        }

        if (source is not WorldScreenSource.Session) {
            ReleaseSlotSession(slot: slot);
        }

        if (source is not WorldScreenSource.Text) {
            slot.Text = null;
        }

        ReconcileViews();

        return outcome;
    }
    // Apply one screen's changed source through the runtime machinery and narrate it. The releases the change implies
    // live in ApplySource itself, so every caller gets them.
    private void ApplySourceChange(int index, ScreenSlot slot, WorldScreenSource source) {
        var outcome = ApplySource(
            index: index,
            slot: slot,
            source: source
        );

        if (outcome.Ok || source is not WorldScreenSource.Session || slot.RefusedSession is null) {
            EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.screen: {outcome.Message}]");
        }
    }
    // A probe source's feed exists from here on, as a declared probe's does from boot.
    private (bool Ok, string Message) ApplyProbeSource(int index, WorldScreenSource.Probe probe) {
        _ = GetOrAddProbeFeed(id: probe.Id);

        return (Ok: true, Message: $"screen {index} showing probe '{probe.Id}'");
    }
    // The reconcile/verb-side text bind: record the text for the frame source's decal providers (the decal shades instead
    // of an image). The engine change-detects the resulting cells, so re-applying identical text uploads nothing.
    private static (bool Ok, string Message) ApplyTextSource(int index, ScreenSlot slot, WorldScreenSource.Text text) {
        slot.Text = text;

        return (Ok: true, Message: $"screen {index} text ({text.Lines.Count} line(s))");
    }
    // Retires the Vulkan camera route's headless device after the feeds retired their target sets: it is disposed once
    // the last image made on it is released, which a submitted frame's lease can defer.
    private void RetireCameraTargetDevice() {
        m_cameraTargetDevice?.Retire();
        m_cameraTargetDevice = null;
        m_cameraTargetExporter = null;
    }

    /// <summary>Applies a non-machine magazine entry (a producer, a view, a probe, a session, text, or none) as a screen's live
    /// source, through the same dispatch <see cref="ReconcileScreens"/>'s declared-source-change path uses.
    /// <c>ScreenCommandModule.SelectHandler</c> calls this directly, client-side, immediately after submitting the
    /// entry's selector move through the ordered domain (<c>WorldScreenOp.Select</c>) — the selector is
    /// authoritative server state; applying a non-machine entry's actual producer is genuinely presentation (see
    /// this type's own remarks). A <see cref="WorldScreenSource.Machine"/> entry is refused here — the caller must
    /// route it through <c>WorldScreenOp.Select</c> instead, which <c>WorldMachineHost</c> boots
    /// authoritatively.</summary>
    /// <param name="index">The engine screen-surface index.</param>
    /// <param name="source">The non-machine entry to apply.</param>
    /// <returns>Whether the apply succeeded, and a message describing the outcome.</returns>
    public (bool Ok, string Message) ApplyNonMachineSource(int index, WorldScreenSource source) {
        if (source is WorldScreenSource.Machine) {
            return (Ok: false, Message: $"screen {index}: a Machine entry boots through WorldMachineHost, not the binder");
        }

        if (m_slots.TryGetValue(
            key: index,
            value: out var slot
        ) is false) {
            return (Ok: false, Message: $"no screen {index} declared");
        }

        ShowLive(
            index: index,
            source: source
        );

        return ApplySource(
            index: index,
            slot: slot,
            source: source
        );
    }
    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;

        EnsureFeeds();

        foreach (var feed in m_feeds) {
            feed.Dispose();
        }

        m_fills.Dispose();

        DisposeCamera();
        ReleaseProbeFeeds();
        DisposeViewExports();
        DisposeFrameCaptures();
        DisposeParkedCaptures();
        RetireCameraTargetDevice();
        ReleaseViewResidencies();
        UnregisterAllViewWork();
        DisposeFarProducts();
        MeshLibrary.Dispose();
    }
    /// <summary>Drops every device-owned upload and shared target ring while preserving CPU sessions, machine simulation,
    /// declarations, probe requests and view registrations; the render graph releases the views' engines itself. The next
    /// publish/render recreates resources on the replacement device.</summary>
    public void NotifyDeviceLost() {
        if (m_disposed) {
            return;
        }

        m_fills.OnDeviceLost();

        CameraDeviceLost();
        ReleaseProbeFeeds();

        // The Vulkan camera route's headless D3D12 device and the cached render LUID describe the old render adapter; the
        // next Publish reads the replacement renderer's LUID, which may identify a different physical adapter.
        RetireCameraTargetDevice();
        m_renderAdapterLuid = null;

        NotifyFrameCapturesDeviceLost();
        DisposeParkedCaptures();
    }
    /// <summary>Reconciles the binder's runtime source machinery to a mutated screen list — the live-application half of
    /// an <c>UpsertScreen</c>/<c>RemoveScreen</c> world mutation, called by the frame source when the definition
    /// revision moves. Removals are reconciled first: a slot whose index is no longer declared has any engaged player
    /// disengaged (their avatar resumes normal intent), its owned machine/pattern/capture state disposed, and its slot
    /// dropped — so a removed screen stops advancing, publishing, and answering screen commands, and its source instance
    /// leaves the render graph's set (the shared webcam session is not disposed here — the binder owns its lifetime). A
    /// removed <c>View</c> screen additionally releases its camera's view when no surviving slot, export or HUD frame still
    /// shows that camera, so its instance leaves the render graph, while a camera two screens share stays live for the
    /// survivor. Then, for a declared index whose source changed, it re-applies
    /// the new source through the same insert/eject/camera/capture/view machinery a <c>screen.*</c> verb uses
    /// (best-effort — a failed bind logs a loud line, never throws). Screen slab geometry (adds/moves/removes) rides the
    /// program rebuild in the frame source, not this method. Capacity honesty, precisely: an index that was declared
    /// at boot (<see cref="m_bootScreenIndices"/>) always gets its slot recreated on re-declaration after a removal — the
    /// render node still binds it, so this is safe. A genuinely new index (never in the boot set) still cannot bind
    /// live — its slab stays unbound until the next boot, since the screens the node binds are fixed
    /// at boot.
    /// Not migrated onto <c>Puck.World.Client.KeyedReconciler</c> — the removal, source-change, and boot-index
    /// re-declaration passes interleave lifetime rules the generic shape cannot express.</summary>
    /// <param name="screens">The mutated screen list (the live definition's screens).</param>
    /// <param name="materials">The live definition's screen materials, which the screens name.</param>
    public void ReconcileScreens(IReadOnlyList<WorldScreen> screens, IReadOnlyList<WorldScreenMaterial> materials) {
        if (m_disposed) {
            return;
        }

        ArgumentNullException.ThrowIfNull(argument: materials);
        m_screenMaterials = materials;

        // Removal pass FIRST: collect every slot whose index vanished from the incoming set (never mutating m_slots mid
        // -enumeration), then disengage + dispose + drop each. The incoming screen list is tiny, so the containment
        // scan stays allocation-free (no set built per reconcile).
        m_reconcileRemovals.Clear();

        foreach (var index in m_slots.Keys) {
            if (WorldScreen.Find(index: index, screens: screens) is null) {
                m_reconcileRemovals.Add(item: index);
            }
        }

        // Camera names a removed View screen referenced — collected during the removal pass, reconciled after it so a
        // camera view no remaining slot references is released. Null (the common case) when no View screen was
        // removed, so a plain screen removal allocates nothing.
        HashSet<string>? removedViewCameras = null;

        foreach (var index in m_reconcileRemovals) {
            // Machine disposal and its own admin cleanup (engagement disengage, link teardown) happen server-side
            // now, inside WorldServer.Install (Server.WorldMachineHost.ReconcileScreens + WorldEngagement.
            // DissolveScreen) — see this type's own remarks. This pass only drops the presentation-side slot.
            if (m_slots.Remove(
                key: index,
                value: out var slot
            )) {
                // Note the camera a removed View screen filmed BEFORE DisposeOwned drops the reference, so its offscreen
                // render can be released once the whole removal pass has updated m_slots (a name shared by another
                // surviving jumbotron must NOT be released).
                if (slot.View is { } view) {
                    (removedViewCameras ??= new HashSet<string>(comparer: StringComparer.Ordinal)).Add(item: view.Name);
                }

                if (slot.Session is { } session) {
                    ReleaseSession(
                        feed: session,
                        index: index,
                        reason: "screen removed"
                    );
                }

                slot.DisposeOwned();
            }

            _ = m_live.Remove(key: index);
            EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.screen: {index} removed — slot disposed]");
        }

        if (removedViewCameras is not null) {
            ReleaseOrphanedCameraViews(candidates: removedViewCameras);
        }

        foreach (var screen in screens) {
            if (m_slots.TryGetValue(
                key: screen.Index,
                value: out var slot
            ) is false) {
                if (!m_bootScreenIndices.Contains(item: screen.Index)) {
                    EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.screen: {screen.Index} added — its source applies at next boot (the render node binds the screens declared at boot)]");

                    continue;
                }

                // A boot-declared index that was removed and is now re-declared — recreate the slot; safe because the
                // render node still binds this index. DeclaredSource starts null so the Equals check below never
                // short-circuits a fresh slot.
                slot = new ScreenSlot { DeclaredSource = null, Index = screen.Index };
                m_slots[screen.Index] = slot;
            }

            // The magazine and its live selector are authoritative server state now (Server.WorldMachineHost owns
            // both) — nothing to refresh here.
            if (Equals(
                objA: slot.DeclaredSource,
                objB: screen.Source
            )) {
                continue;
            }

            ApplySourceChange(
                index: screen.Index,
                slot: slot,
                source: screen.Source
            );
            slot.DeclaredSource = screen.Source;
            _ = m_live.Remove(key: screen.Index);
        }

        ReconcileMappings(screens: screens);

        // One physical camera has one authored control state. Re-resolve it from the mutated list; the per-frame service
        // path lands it on the device at the next live frame (vendor writes are firmware-ignored on an idle stream).
        m_seatCameraControls = ResolveSeatCameraControls(screens: screens);
    }
    /// <summary>Blanks a screen showing external content (a camera, a capture, a probe output) — the runtime
    /// <c>screen.eject</c> path. Ejecting a machine is <c>ScreenCommandModule</c>'s <c>WorldScreenOp.Eject</c> submission
    /// instead (see this type's own remarks). The screen reverts to its row's source when that is a producer whose
    /// content is not external (a test pattern, a QR code), or to unbound. Fails for an
    /// undeclared screen or a screen showing no external content.</summary>
    /// <param name="index">The engine screen-surface index.</param>
    /// <returns>Whether the eject succeeded, and a message describing the outcome.</returns>
    public (bool Ok, string Message) TryEject(int index) {
        if (m_slots.TryGetValue(
            key: index,
            value: out var slot
        ) is false) {
            return (Ok: false, Message: $"no screen {index} declared");
        }

        if (!ShowsExternal(source: ShownOf(screen: index))) {
            return (Ok: false, Message: $"screen {index} has no source to eject");
        }

        if (
            (slot.DeclaredSource is WorldScreenSource.Producer declared) &&
            !ShowsExternal(source: declared)
        ) {
            ShowRow(index: index);
        } else {
            ShowLive(
                index: index,
                source: new WorldScreenSource.None()
            );
        }

        return (Ok: true, Message: $"screen {index} ejected");
    }

    // One declared screen's slot: what it shows locally — the view, session and text paths — and the row it reflects. A
    // producer, machine or probe source is no local state: it is a source instance the render graph runs, which the
    // screen reads while it shows it. A mutable class so the references flip in place with no engine rebuild.
    private sealed class ScreenSlot {
        // The bind-time fault of a view or session the slot could not show (an unknown view camera, a refused session).
        // Machine faults are Machines.State's concern, and a source instance's its producer's.
        public string? DeclaredFault { get; set; }
        public (string Fault, WorldScreenSource.Text Text)? FaultText { get; set; }
        // The WorldScreenSource this slot currently reflects — set at construction and updated by ReconcileScreens, so a
        // live UpsertScreen only re-applies its source through the runtime machinery when the source actually changed.
        public WorldScreenSource? DeclaredSource { get; set; }
        public required int Index { get; init; }
        public SessionFeed? Session { get; set; }
        // ResolveSession logs a refusal once per authority token, source and cause; an admitted observation clears it.
        public (object Token, WorldScreenSource.Session Source, string? Refusal)? RefusedSession { get; set; }
        // The live decal-text source (declared row or a live source change) — no producer, no handle: the decal tier
        // reads it back through TextSourceAt instead of the source table.
        public WorldScreenSource.Text? Text { get; set; }
        public ViewFeed? View { get; set; }

        // Drops what this slot references when the slot is removed entirely (a RemoveScreen mutation).
        public void DisposeOwned() => View = null;

        // The name of the view instance the slot shows: its camera view's registration, or its session's view name.
        public string? ViewInstance => (View?.Name ?? Session?.RegistrationName);
    }
}
