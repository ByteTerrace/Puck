using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.Text;

namespace Puck.World.Client;

/// <summary>
/// The session projection's content half: composes a destination world's static authored placement geometry, its
/// stamp pool (animated, inhabited and attached creations) and its live mirrored avatars (see
/// <see cref="WorldSessionMirror"/>'s own remarks) into an <see cref="SdfProgramBuilder"/>, and dresses the result
/// into one <see cref="SdfFrame"/> framed through the destination's chosen camera — the
/// <see cref="ISdfSceneEmitter"/>/<see cref="ISdfFrameDresser"/> split <c>WorldFramePresenter</c> and
/// <c>WorldSceneEmitter</c> already establish, collapsed into one type here because a session
/// projection has exactly one content source and needs no second host to own presentation separately. The destination's
/// text screens draw their lines through the destination's own font catalog, resolved beside its own document
/// (<see cref="GlyphAtlas"/>, <see cref="ScreenDecals"/>), and every camera of the destination a screen shows is filmed
/// into the frame after the session's own view (<see cref="Film"/>).
/// </summary>
/// <remarks>
/// <para>
/// Reuses <see cref="WorldPlacementStamper"/> directly — the same static-stamp compiler
/// <c>WorldSceneEmitter</c> calls for the boot world's own decoration placements — a <see cref="WorldCreationInstances"/>
/// of its own, rooted on the destination through <see cref="WorldSessionStampSource"/> with its census kept by a
/// <see cref="WorldBodyStampCensus"/>. The destination's own screens are drawn too, its declared rows and its creations'
/// derived faces, as <c>WorldSceneEmitter</c> draws the boot world's (<c>WorldStaticSceneEmit</c>): what each one
/// shows is bound per view by whoever renders the frame (<c>WorldScreenBinder</c>'s nested screens), so a portal inside
/// the destination shows its own destination to the presentation's nesting depth. No editor overlay.
/// </para>
/// <para>
/// <b>The interpolation timebase.</b> A session's view calls <c>ISdfFrameSource.CaptureFrame</c> with its own
/// produced-frame interval and a zero alpha on every frame it renders, never through the host's own clock — so
/// neither <see cref="Dress"/>'s <c>interpolationAlpha</c> parameter nor <see cref="SdfEmitContext.InterpolationAlpha"/>
/// ever carries anything but 0 for this emitter. <see cref="WorldSessionMirror.InterpolationAlpha"/> derives its own honest
/// fraction instead, purely from the mirror's (tick, pose) pairs plus this call's own wall-clock arrival: real elapsed
/// time since <see cref="WorldSessionMirror.SnapshotArrivalTimestamp"/>, normalized by
/// <see cref="WorldSessionMirror.StepSeconds"/>. The destination's tick thread and the thread that calls
/// <see cref="PackDynamicTransforms"/> are the same process (frequently the same thread — see
/// <see cref="WorldSessionMirror"/>'s own threading remarks), so a real-time read between them is an honest
/// presentation-only measure, not a cross-machine clock assumption; it is the floor the task brief calls out
/// explicitly: interpolating between the two most recent mirrored snapshots is the honest ceiling of what a session
/// view — which is handed no simulation clock at all — can ever do.
/// </para>
/// </remarks>
public sealed class WorldSessionSceneEmitter : ISdfSceneEmitter, ISdfFrameDresser, IDisposable {
    /// <summary>Releases the environment's delivered-tick subscription and the claim its frame holds on its program
    /// (<see cref="SdfFrame.Writer.Release"/>).</summary>
    public void Dispose() {
        lock (m_queryFieldGate) { m_published.Publish(null); }
        m_shadowObservation.Dispose();
        m_environment.Dispose();
        m_frameWriter.Release();
    }
    /// <summary>Reads the last presented slot census of this session when it presents the queried authority, matched by
    /// the delivered version's activation.</summary>
    /// <param name="authority">The queried authority's document version.</param>
    /// <returns>The census, or <see langword="null"/> for another authority or before a frame.</returns>
    public string? DescribeShadowSlots(Puck.World.Protocol.WorldDocumentVersion authority) =>
        ((m_mirror.Document.Version.Activation == authority.Activation) ? m_environment.DescribeShadowSlots() : null);

    // The BIND-time resolved camera choice: a validated, currently-present camera NAME, or null for "use the
    // destination's default projection" (its first declared camera, else the spawn-centroid overview) — see this
    // type's own construction site in WorldScreenBinder.ResolveSession, which is where the "unknown camera refuses at
    // bind with a loud note, falling back to the default projection" decision is made and narrated.
    private readonly string? m_effectiveCameraName;
    private readonly float m_fieldOfViewRadians;
    private WorldSessionMirror m_mirror;

    // The frame's views: the session's own, then the destination's cameras Film adds.
    private readonly List<SdfViewSnapshot> m_views = [];
    private readonly SdfFrame.Writer m_frameWriter = new();
    // The destination's own font catalog and its text screens' decals, followed from its delivered definition (FollowText):
    // the rows, its screens then its seated faces, a text screen's lines are read from.
    private readonly WorldTextCatalog m_text = new();

    private WorldScreenDecals m_decals;
    private WorldSurfaceTexts? m_surfaceTexts;
    private WorldStateMirror? m_surfaceMirror;

    private WorldDefinition? m_textDefinition;

    private IReadOnlyList<WorldScreen> m_textRows = [];

    // The prototypes a far scene holds (see the constructor), or null for a scene of the whole world.
    private readonly IReadOnlySet<string>? m_onlyPrototypes;

    // The static placements' palettes, reused across rebuilds (WorldPlacementStamper.EmitStatic).
    private readonly WorldStaticPalettes m_palettes = new();

    // The bound colors the static build bakes and the mirror they read (BakedColors), and the revision component a
    // moved baked color bumps (WriteRevision).
    private WorldBakedColors? m_bakedColors;
    private WorldStateMirror? m_bakedColorsMirror;
    private int m_bakedColorRevision;
    private readonly WorldBodyStampCensus m_census;

    private readonly WorldSceneMeshDraws m_meshDraws;

    private readonly WorldPickMapBuilder m_picks = new();

    /// <inheritdoc/>
    public ISdfPickMap? PickMap => m_picks.Snapshot(pool: m_pool.PickMeshTargets);

    private readonly WorldCreationInstances m_pool;
    private readonly WorldScreenSlots m_screenSlots;
    private IReadOnlyList<WorldScreen> m_faces = [];

    /// <summary>The scene's body presentation registrations, shared by routed rig reads and animation reseeding.</summary>
    public WorldCreationInstances BodyStamps => m_pool;
    /// <summary>Gets the destination read as the world the scene's stamps are rooted on: its definition, each body's pose,
    /// look and collider, and its presentation query field.</summary>
    public IWorldStampSource Source => m_source;

    private readonly WorldSessionStampSource m_source;

    private SdfProgram? m_lastProgram;
    private WorldPresentationStep m_worldClock;
    // The WINDOW projection's per-produced-frame override — set by WorldScreenBinder.Publish (the one place with access
    // to both the local eye and the border pair's two face rows) before the render graph renders this view.
    // Null (the default, and every non-window session's steady state) leaves Dress on the ordinary camera path below.
    private Func<WorldWindowFit?>? m_windowFit;
    // The camera the last dressed frame renders from, which a hit on the session's image continues through.
    private CameraSnapshot? m_dressedCamera;
    // The far distance a pick marches the query field to, from the last dressed frame.
    private float m_dressedFarDistance;
    // The destination's presentation query field (QueryField), the definition revision and faces it was last followed
    // to, and the gate its callers on the frame and pick threads share.
    private readonly WorldFieldSlot m_published = new();
    private readonly WorldPresentationField m_queryField;
    private int m_queryFieldDefinition = -1;
    private IReadOnlyList<WorldScreen>? m_queryFieldFaces;
    private readonly Lock m_queryFieldGate = new();

    // The mirrored world's environment, resolved each dressed frame. The track double-buffers its output, so the frame
    // the residency holds keeps its environment through the next dress, as the boot presentation's does.
    private readonly WorldValueDomainGuard m_domains;
    private readonly WorldEnvironmentResolve m_environment;
    private readonly WorldShadeFields m_shadeFields = new();
    private readonly Func<WorldShadowSettings>? m_shadowSettings;

    /// <inheritdoc/>
    public float FarDistance => WorldRenderFarDistance.Resolve(defaults: m_mirror.Definition.Render);
    /// <summary>The presentation's session-only layer audition.</summary>
    public WorldSkyAudition? SkyLayers { get; set; }

    private readonly WorldShadowSelection m_deliveredShadows = new();

    private WorldSessionMirror.DeliveredStateObservation m_shadowObservation;

    /// <summary>Initializes the emitter over a resolved session mirror and a bind-time-resolved camera choice.</summary>
    /// <param name="mirror">The destination's client-side mirror this emitter reads static geometry from.</param>
    /// <param name="effectiveCameraName">A validated, currently-declared camera name, or <see langword="null"/> for
    /// the destination's default projection.</param>
    /// <param name="fieldOfViewRadians">The vertical field of view used only by the spawn-centroid overview fallback
    /// (a named camera row carries its own lens).</param>
    /// <param name="shadowSettings">The routed view's live policy, or its own boot policy when absent.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound value and reports its transitions.</param>
    /// <param name="onlyPrototypes">The prototypes the scene holds, or <see langword="null"/> for the whole world: far
    /// geometry (<c>Puck.SdfVm.Views.InfinityViewKind.Far</c>) emits the placements of these prototypes alone, with no
    /// screen, no avatar and no body stamp, so its cost scales with what it shows.</param>
    /// <param name="jobs">The pool the scene's stamp pool forks its poses across and its query field builds on, or
    /// <see langword="null"/> to pose them on the calling thread and build on the process's offline pool.</param>
    public WorldSessionSceneEmitter(WorldSessionMirror mirror, string? effectiveCameraName, WorldValueDomainGuard domains, float fieldOfViewRadians = (MathF.PI / 3f), Func<WorldShadowSettings>? shadowSettings = null, IReadOnlySet<string>? onlyPrototypes = null, Puck.Hosting.Jobs.JobPool? jobs = null) {
        m_pool = new WorldCreationInstances(jobs: jobs);
        m_census = new WorldBodyStampCensus(jobs: jobs);
        m_screenSlots = new WorldScreenSlots(seats: m_pool.Seats);
        ArgumentNullException.ThrowIfNull(argument: mirror);
        ArgumentNullException.ThrowIfNull(argument: domains);

        m_domains = domains;
        m_environment = new WorldEnvironmentResolve(domains: domains);

        m_mirror = mirror;
        m_onlyPrototypes = onlyPrototypes;
        m_shadowSettings = shadowSettings;
        m_effectiveCameraName = effectiveCameraName;
        m_fieldOfViewRadians = fieldOfViewRadians;
        m_meshDraws = new WorldSceneMeshDraws(pool: m_pool);
        m_queryField = new WorldPresentationField(publish: m_published.Publish, jobs: jobs, world: mirror.Definition.DocumentId);
        m_source = new WorldSessionStampSource(mirror: mirror) { Field = m_published.Read };
        var initial = Scoped(mirror.Definition);
        m_faces = WorldPrototypeFacets.Seated(initial);
        m_screenSlots.Reconcile(initial.ScreenFrames, m_faces);
        m_deliveredShadows.SetSettings(settings: (shadowSettings?.Invoke() ?? WorldShadowSettings.From(render: mirror.Definition.Render)));
        m_shadowObservation = ObserveShadows(mirror);
        m_decals = DecalsOf(mirror);
    }

    internal void FollowMirror(WorldSessionMirror mirror) {
        lock (m_queryFieldGate) { m_published.Publish(null); }
        m_shadowObservation.Dispose();
        m_mirror = mirror;
        m_source.FollowMirror(mirror);
        m_preparedFrames = null;
        m_textDefinition = null;
        m_surfaceMirror = null;
        m_surfaceTexts = null;
        m_shadowObservation = ObserveShadows(mirror);
        m_decals = DecalsOf(mirror);
    }

    private WorldSessionMirror.DeliveredStateObservation ObserveShadows(WorldSessionMirror mirror) =>
        mirror.ObserveDeliveredState(observer: (definition, revision, state) => {
            if (m_shadowSettings is null) { m_deliveredShadows.SetSettings(settings: WorldShadowSettings.From(render: definition.Render)); }
            m_deliveredShadows.Advance(definition: definition, mirror: state, revision: revision);
        });

    private WorldScreenDecals DecalsOf(WorldSessionMirror mirror) => new(
        catalog: TextCatalog,
        colors: new WorldBakedColors(mirror: mirror.FollowState()),
        screens: WorldPlacementPolicy.ScreenSpan(definition: mirror.Definition),
        textAt: TextAt
    );

    /// <summary>Gets or sets what films the destination's cameras into each dressed frame: handed the frame's views, the
    /// session's own first, it adds a view of each camera of the destination a screen shows, at an index the caller
    /// records. <see langword="null"/>, the default, films none.</summary>
    public Action<List<SdfViewSnapshot>>? Film { get; set; }
    /// <summary>Gets or sets what reads the display pixels a metre covers one metre in front of the presentation's
    /// viewer (<see cref="WorldSeatViewports.ViewerPixelsPerMetre"/>), which a fitted window's mesh demand measures by
    /// (<see cref="WorldWindowFrustumFit.ShownHeight"/>). <see langword="null"/>, the default, or a reading of zero
    /// measures the view in its own image.</summary>
    public Func<float>? ViewerPixelsPerMetre { get; set; }
    /// <summary>The host's live render levers that reach this world (its cel-shading override and exposure pin), or
    /// <see langword="null"/> to follow this world's document alone.</summary>
    public WorldRenderSettings? Session { get; init; }
    /// <summary>Gets the render-graph instance name the emitter's own view is presented under, whose share of the display
    /// selects what the nested-view table gives up for it (<see cref="WorldRenderSettings.NestedViewQuality"/>), or
    /// <see langword="null"/> for a view presented under no name of its own, which counts as filling the display.</summary>
    public string? ViewName { get; init; }
    /// <summary>Gets or sets what fits the named sky layers to the final consuming views. The callback receives the
    /// destination's resolved sky and the frame dimensions after its cameras have been dressed.</summary>
    public Action<List<SdfViewSnapshot>, SdfSky, uint, uint>? FitSkyViews { get; set; }
    /// <inheritdoc/>
    /// <remarks>The destination's own font atlas, resolved beside its own document.</remarks>
    public SdfGlyphAtlas? GlyphAtlas {
        get {
            FollowText();

            return ((TextFault is null) ? m_text.GlyphAtlas : null);
        }
    }
    /// <inheritdoc/>
    /// <remarks>The destination's text screens', drawn through its own font catalog.</remarks>
    public IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>>? ScreenDecals {
        get {
            // An initially undisclosed scene has no providers to call
            // TextAt until the first delivered span has been installed.
            FollowText();
            return m_decals.Providers;
        }
    }

    /// <inheritdoc/>
    public ISdfSurfaceTexts SurfaceTexts {
        get {
            var state = m_mirror.FollowState();
            if (m_surfaceTexts is null || !ReferenceEquals(state, m_surfaceMirror)) {
                m_surfaceMirror = state;
                m_surfaceTexts = new WorldSurfaceTexts(state, TextCatalog);
            }
            m_surfaceTexts.Advance(m_mirror.PresentationSeconds);
            return m_surfaceTexts;
        }
    }
    /// <summary>Gets why the destination's font catalog does not resolve, which leaves its text screens blank: a font
    /// of a world delivered from a remote authority that this process does not hold, a font
    /// asset that fails its pin, or text its fonts cannot draw; <see langword="null"/> while it resolves or the
    /// destination declares no text.</summary>
    public string? TextFault { get; private set; }

    // The destination's font catalog, followed from its delivered definition.
    private PackedFontAtlasCatalog? TextCatalog() {
        FollowText();

        return ((TextFault is null) ? m_text.Catalog : null);
    }
    // The text a screen of the destination shows, or null.
    private WorldScreenSource.Text? TextAt(int screen) {
        FollowText();

        return (WorldScreen.Find(index: screen, screens: m_textRows)?.Source as WorldScreenSource.Text);
    }
    // Follows the destination's delivered definition: its text rows and its font catalog, which every decal rebakes
    // against. A catalog that does not resolve leaves the text blank and says why (TextFault), never stopping the frame.
    private void FollowText() {
        var definition = m_mirror.Definition;

        if (ReferenceEquals(
            objA: definition,
            objB: m_textDefinition
        )) {
            return;
        }

        m_textDefinition = definition;
        m_textRows = [
            .. definition.Screens,
            .. WorldPrototypeFacets.Seated(definition: definition),
        ];
        m_decals.Reconcile(WorldPlacementPolicy.ScreenSpan(definition));
        m_surfaceTexts?.Invalidate();

        try {
            m_text.Reconcile(definition: definition);
            TextFault = null;
        } catch (Exception exception) when ((exception is ArgumentException or InvalidDataException or IOException or KeyNotFoundException or UnauthorizedAccessException or NotSupportedException or OverflowException)) {
            TextFault = exception.Message.ReplaceLineEndings(replacementText: " ");
        }
    }
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldSessionMirror, SessionCameras> Cameras = new();

    private sealed class SessionCameras : IOverlayPredicateEvaluator {
        public SessionCameras(WorldSessionMirror mirror) {
            Source = new WorldSessionStampSource(mirror: mirror);
            Anchors = WorldAnchorPoses.Over(source: Source);
        }

        // The bodies a camera's anchors read, a frame opened at each resolution so one camera reads one delivery.
        public WorldSessionStampSource Source { get; }
        public WorldAnchorResolver Anchors { get; }
        public Puck.Abstractions.CodeDerivedTable<WorldCamera, WorldNamedCameraFramer> Framers { get; } = new();
        public WorldStateMirror State { get; set; } = null!;
        private Func<int, OverlayPredicate, bool>? m_fact;

        public bool Evaluate(int slot, OverlayPredicate? predicate) =>
            OverlayPredicateLogic.Evaluate(slot: slot, predicate: predicate, fact: m_fact ??= EvaluateFact);
        public bool EvaluateAnySeat(OverlayPredicate? predicate) => Evaluate(slot: 0, predicate: predicate);

        private bool EvaluateFact(int slot, OverlayPredicate predicate) =>
            (predicate is OverlayPredicate.State state) && OverlayStateComparison.Holds(mirror: State, state: state);
    }

    /// <summary>Resolves the camera a session's ordinary projection renders a destination through this frame: the named
    /// camera if the destination still declares it, else the destination's first declared camera, else a fixed overview
    /// over its spawn points. It is resolved from the live mirrored definition every time, so a live edit of the
    /// destination's camera row shows at once.</summary>
    /// <param name="mirror">The destination's mirror.</param>
    /// <param name="cameraName">The camera the session names, or <see langword="null"/> for the destination's
    /// default projection.</param>
    /// <param name="width">The view's width, in pixels.</param>
    /// <param name="height">The view's height, in pixels.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound camera operand and reports its transitions.</param>
    /// <returns>The camera, in the destination's space.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public static CameraSnapshot ResolveCamera(WorldSessionMirror mirror, string? cameraName, uint width, uint height, WorldValueDomainGuard domains) {
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: mirror);

        var definition = mirror.Definition;
        var row = ResolveCameraRow(
            definition: definition,
            name: cameraName
        );

        if (row is { } cameraRow) {
            var cameras = Cameras.GetValue(key: mirror, derive: static held => new SessionCameras(mirror: held));
            var worldSeconds = mirror.PresentationSeconds;
            WorldNamedCameraPose pose;

            lock (cameras) {
                cameras.State = mirror.FollowCamera(cameraRow);
                cameras.Source.Present();
                var framer = cameras.Framers.GetValue(key: cameraRow, derive: static _ => new WorldNamedCameraFramer());

                pose = framer.Resolve(
                    anchors: cameras.Anchors,
                    aspect: (((float)Math.Max(1u, width)) / Math.Max(1u, height)),
                    camera: cameraRow,
                    client: null,
                    definition: definition,
                    domains: domains,
                    facts: cameras,
                    mirror: cameras.State,
                    slot: 0,
                    worldSeconds: worldSeconds
                );
            }

            return pose.Project(width: Math.Max(1u, width), height: Math.Max(1u, height));
        }

        return WorldOverviewCamera.Resolve(
            height: height,
            width: width
        );
    }

    private static WorldCamera? ResolveCameraRow(WorldDefinition definition, string? name) {
        if (FindCamera(cameras: definition.Cameras, name: name) is { } named) {
            return named;
        }
        if (FindCamera(cameras: definition.Cameras, name: definition.Views.DefaultCamera) is { } authoredDefault) {
            return authoredDefault;
        }

        return ((definition.Cameras.Count > 0)
            ? definition.Cameras[0]
            : null
        );

        static WorldCamera? FindCamera(IReadOnlyList<WorldCamera> cameras, string? name) {
            if (name is null) {
                return null;
            }
            foreach (var camera in cameras) {
                if (string.Equals(
                    a: camera.Name,
                    b: name,
                    comparisonType: StringComparison.Ordinal
                )) {
                    return camera;
                }
            }
            return null;
        }
    }
    /// <inheritdoc/>
    public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved, SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha) {
        var programChanged = !ReferenceEquals(
            objA: program,
            objB: m_lastProgram
        );

        m_lastProgram = program;
        // The pool's animation advances on the destination's presentation clock, as the destination's own local view's
        // does (WorldFramePresenter), so it stops while that world is paused; the host frame's interval moves nothing
        // of the world.
        var worldSeconds = m_mirror.PresentationSeconds;

        m_pool.Tick(deltaSeconds: m_worldClock.Advance(seconds: worldSeconds));

        var fitted = m_windowFit?.Invoke();
        var camera = (fitted?.Camera ?? ResolveCamera(
            cameraName: m_effectiveCameraName,
            domains: m_domains,
            height: height,
            mirror: m_mirror,
            width: width
        ));

        m_dressedCamera = camera;
        m_dressedFarDistance = WorldRenderFarDistance.Resolve(defaults: m_mirror.Definition.Render);
        float? display = m_windowFit is null ? null :
            WorldWindowFrustumFit.DisplayDemand(fitted, ViewerPixelsPerMetre?.Invoke() ?? 0f, null);
        m_views.Clear();
        m_views.Add(item: new SdfViewSnapshot(
            Camera: camera,
            Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
        ) {
            DisplayHeight = display,
            DemandHeight = display ?? height,
            ImageWindow = (fitted?.Window ?? default),
            Quality = (Session?.NestedViewQuality(view: ViewName) ?? default),
            RenderScale = (((Session is { } settings) && (ViewName is { } name)) ? settings.Ceiling(view: name) : 1f),
            // A window shows the luminance beyond its glass, which the view looking through it exposes.
            Unexposed = (m_windowFit is not null),
            WindowAdaptation = ((m_windowFit is not null) ? WindowAdaptation : 0f),
        });
        Film?.Invoke(obj: m_views);

        // The mirrored world's own sky and lighting, its keys on the mirrored world's own clocks; a view clock of it
        // measures the camera this scene is drawn from, in the mirrored world's coordinates.
        m_mirror.FollowState().ViewPoint = (ViewPointOf?.Invoke() ?? camera.Position);

        var environment = m_environment.Resolve(
            definition: m_mirror.Definition,
            mirror: m_mirror.FollowState(),
            revision: m_mirror.DefinitionRevision,
            shadows: m_shadowSettings?.Invoke(),
            layers: SkyLayers,
            shadowSelection: m_deliveredShadows
        );

        FitSkyViews?.Invoke(m_views, environment.Sky, width, height);

        // The session's one frame, written again for each capture: a residency renders its own copy of it.
        var frame = m_frameWriter.Write(
            content: new SdfFrameContent(
                Program: program,
                ProgramChanged: programChanged,
                Time: ((float)worldSeconds),
                Views: m_views
            ) {
                // The destination's own presented tick, never the viewer's, so its sky and media show its authority's time.
                Clock = m_mirror.FollowState().Presented,
                WorldLanes = environment.Lanes,
                Particles = environment.Particles,
                // The destination's lattice rows its shade programs read, at its presented state.
                ShadeFields = m_shadeFields.Follow(definition: m_mirror.Definition, mirror: m_mirror.FollowState()),
                LaneKeys = WorldShadeFields.LaneKeysOf(definition: m_mirror.Definition),
                DynamicTransforms = transforms,
                MovedTransforms = moved,
                Lights = environment.Lights,
                Occluders = environment.Occluders,
                Exposure = WorldRenderSettings.Pinned(exposure: environment.Exposure, pin: Session?.ExposurePin),
                Sky = environment.Sky,
                // The mirrored world's static placements' meshes, then its stamp pool's.
                MeshDraws = meshDraws.Draws,
                MeshDrawsRevision = meshDraws.Revision,
                MeshDrawChanges = meshDraws.Changes,
                MeshDrawChangesSerial = meshDraws.Serial,
            },
            // The mirrored world's own document under the presenting session's levers: a device's row (the rays, the shadow
            // map, the reflections, the indirect budget) is the presenting device's, never the destination document's.
            // Its tier is the destination's own: its views read its own irradiance volume, which also meters its
            // exposure and occludes its fixtures, as a seat presented there would.
            settings: WorldRenderSettings.FrameSettingsOf(definition: m_mirror.Definition, environment: in environment, levers: Session,
                indirectTier: (m_mirror.Definition.Render.Indirect?.Tier ?? SdfIndirectTier.Off),
                shadeDefault: WorldRenderSettings.CompileShade(Session?.ShadeOverride ?? m_mirror.Definition.Render.Shade?.Definition)) with {
                // The far plane the panel was dressed at, which its field surface queries end at too.
                FarDistance = m_dressedFarDistance,
                // What the presenting session's nested-view table keeps of the volume at the glass's presented size, and
                // the share of the display the glass covers, which weighs this world's background work against the
                // others'.
                IndirectLevels = (Session?.NestedIndirectLevels(view: ViewName) ?? 0),
                DisplayAreaShare = (Session?.NestedDisplayAreaShare(view: ViewName) ?? 1f),
            }
        );

        return HostFrame is { } host ? TakeLevers(frame: m_frameWriter, host: host()) : frame;
    }
    /// <summary>Gets or sets the authored window exposure adaptation share for an opening view, in [0, 1].</summary>
    public float WindowAdaptation { get; set; }
    /// <summary>Gets or sets the frame the presentation dressed this frame, whose levers the frames of a session rendered
    /// through a residency of its own take (<see cref="TakeLevers"/>), or <see langword="null"/> for an emitter whose scene
    /// takes them itself (<see cref="WorldRoutedScene"/>).</summary>
    public Func<SdfFrame?>? HostFrame { get; set; }
    /// <summary>Gets or sets what hands the stamp pool this frame's presentation rate and update rates before it packs
    /// (<see cref="WorldFramePresenter.PresentStamps"/>), or <see langword="null"/> for an emitter whose scene does.</summary>
    public Action<WorldCreationInstances>? PresentStamps { get; set; }
    /// <summary>Puts a frame under the presentation's levers (its cadence gate, cull and detail levels, update rates,
    /// rate counters and intervals), and rates the stamp pool by the views and shadow cascades the frame renders its world
    /// through, so its next pack holds a body or animated placement none of them, nor a shadow of them, may show. Each
    /// view counts its region of the frame's height, as the presentation counts a view it has no display share for.</summary>
    /// <param name="frame">The writer of the frame dressed for the session or scene, which holds its final views.</param>
    /// <param name="host">The frame the presentation dressed this frame, or <see langword="null"/> before it has dressed
    /// one, when the frame keeps its own levers.</param>
    /// <exception cref="InvalidOperationException"><paramref name="frame"/> has written no frame yet.</exception>
    public SdfFrame TakeLevers(SdfFrame.Writer frame, SdfFrame? host) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        var written = (frame.Frame ?? throw new InvalidOperationException(message: "A frame takes the presentation's levers only once it is written."));
        var dressed = ((host is null) ? written : frame.Write(settings: (written.Settings with {
            EnableCadenceGate = host.EnableCadenceGate,
            MeshCull = host.MeshCull,
            MeshDetail = host.MeshDetail,
            UpdateRates = host.UpdateRates,
            RateCounts = host.RateCounts,
            RateIntervals = host.RateIntervals,
        })));

        return dressed;
    }

    /// <summary>Rates body poses by the frame's final fitted display demand.</summary>
    public void RateBy(SdfFrame frame) {
        m_pool.RateBy(counts: frame.RateCounts, intervals: frame.RateIntervals, demand: frame.DisplayDemand);
        m_pool.ShadowBy(frame: frame);
    }
    /// <inheritdoc/>
    /// <remarks>The stamp pool's static templates, lettered from the destination's own font catalog
    /// (<see cref="WorldCreationInstances.TryPrepareStatic"/>).</remarks>
    public bool TryPrepareEmission() => m_pool.TryPrepareStatic(textCatalog: TextCatalog());
    /// <inheritdoc/>
    public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) {
        var definition = Scoped(definition: m_mirror.Definition);

        m_picks.Clear();
        var colors = BakedColors();

        colors.Begin();
        // The destination's creations' lettering is emitted from its own font catalog, as the World's scene emits its own;
        // its text screens draw as decals (ScreenDecals).
        var meshDraws = new List<SdfMeshDraw>();

        WorldPlacementStamper.EmitStatic(
            builder: builder,
            textCatalog: TextCatalog(),
            colors: colors,
            definition: definition,
            creations: definition.Creations,
            placements: definition.Placements,
            palettes: m_palettes,
            meshDraws: meshDraws,
            picks: m_picks,
            sharedAssets: m_pool.Rigid,
            jobs: m_pool.Jobs
        );
        m_meshDraws.Static = meshDraws;

        // The destination's screens: its rows, then the faces its creations seat at the reserved band, within what
        // the probe reserves (WorldSessionRenderEnvelope). The band's unseated placeholders are left out, so a world
        // with no screen keeps a program that may stand unchanged between frames.
        WorldStaticSceneEmit.Emit(
            builder: builder,
            derivedFaces: m_faces,
            slots: m_screenSlots,
            screens: definition.ScreenFrames
        );
        m_pool.Emit(
            builder: builder,
            colors: colors,
            picks: m_picks
        );

    }

    // Whether the scene draws a body's avatar: the mirror's active bodies, none in far geometry.
    // The definition the scene emits: the whole of it, or, for far geometry, its placements of the named prototypes alone and
    // none of its screens.
    private readonly WorldDocumentDerivedTable<WorldDefinition> m_scoped = new();
    private WorldDefinition Scoped(WorldDefinition definition) => (m_onlyPrototypes is null)
        ? definition
        : m_scoped.GetValue(definition, source => source with {
            PlacementRowsRaw = [.. source.Placements.Where(predicate: placement => m_onlyPrototypes.Contains(item: placement.PrototypeId))],
            ScreensRaw = null,
        });

    /// <summary>Counts what a proposed destination definition costs this view's composed program: its scene as this
    /// view draws it, without the adjacency bands a session never reserves.</summary>
    /// <param name="candidate">The candidate destination definition.</param>
    /// <returns>The cost.</returns>
    public WorldRenderCost MeasureCandidate(WorldDefinition candidate) => WorldSceneEnvelope.Of(
        adjacency: false,
        candidate: Scoped(definition: candidate)
    ).Cost;
    /// <inheritdoc/>
    public void PackDynamicTransforms(DynamicTransform[] slots, in SdfEmitContext context, SdfMovedTransforms moved) {

        if (m_preparedFrames is { } frames) { m_screenSlots.Pack(frames, slots, moved); }
        if (m_onlyPrototypes is null) { m_pool.PresentCues(m_mirror.CueFrames, m_source); }
        m_pool.PackTransforms(
            client: m_source,
            moved: moved,
            parkPosition: context.ParkPosition,
            transforms: slots
        );
    }
    /// <summary>Sets (or clears) the fit a window session renders through: asked once as each frame is dressed, it returns
    /// the off-axis frustum fit against the border pair's two face rows and the part of the glass the viewer sees in that
    /// same frame (<see cref="WorldWindowFit.Window"/>, which the view carries as its image window), its shear carried as <see cref="CameraSnapshot.FrustumOffset"/>. A fit returning <see langword="null"/> (no eye or
    /// aperture yet, or the fit refused — see <c>SdfAsymmetricFrustum.TryFit</c>) falls back to
    /// <see cref="ResolveCamera"/>'s ordinary named/default projection for that frame.</summary>
    /// <param name="fit">The window's fit, or <see langword="null"/> for a session that is not a window.</param>
    public void SetWindowFit(Func<WorldWindowFit?>? fit) => m_windowFit = fit;
    /// <summary>Gets or sets what answers the point the mirrored world's view clocks measure from, for a scene whose frames
    /// are rendered from cameras other than the one it resolves (an infinity view's fitted cameras), in the mirrored world's
    /// coordinates; it answers <see langword="null"/> while it has none. <see langword="null"/>, the default, measures
    /// from the camera the scene resolves, so a view clock of the height reads where its viewer stands.</summary>
    public Func<Vector3?>? ViewPointOf { get; set; }
    /// <summary>Finds the camera the last frame <see cref="Dress"/> dressed renders from, in the destination's own
    /// space: a window's fitted camera, its shear included, or the named or default projection. A hit on the session's
    /// image continues through it into the destination.</summary>
    /// <param name="camera">The camera when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> once a frame has been dressed.</returns>
    public bool TryCamera(out CameraSnapshot camera) {
        camera = m_dressedCamera.GetValueOrDefault();

        return m_dressedCamera.HasValue;
    }
    /// <summary>Finds the surface a ray meets among the destination's static placements a session view shows, marched in
    /// fixed point (<see cref="SdfFieldEvaluator.Raycast"/>) out to the last dressed frame's far distance, measured from
    /// the dressed camera's position as the view pass measures it: a ray that starts on the camera's near plane (a
    /// window's glass) has only the far distance less its distance from the camera's position left to march. The field
    /// is the static placements alone, emitted once per dressed program: the fixed-point evaluator takes no dynamic
    /// transforms, so neither a mirrored avatar nor a creation the stamp pool draws is a surface a pick lands on.</summary>
    /// <param name="ray">The ray, in the destination's space: one cast through the dressed camera's image
    /// (<see cref="TryCamera"/>, <see cref="SourceRay.Through"/>).</param>
    /// <param name="point">The point the ray meets, in the destination's space, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a frame has been dressed, the evaluator admits the static placements'
    /// program, and the ray proves a surface within the far distance; a bounded, non-converged march answers nothing.</returns>
    public bool TrySurface(SourceRay ray, out FixedVector3 point) => TrySurface(
        from: m_dressedCamera.GetValueOrDefault().Position,
        point: out point,
        ray: ray
    );
    /// <summary>Finds the surface a ray meets among the destination's static placements, as <see cref="TrySurface(SourceRay, out FixedVector3)"/>
    /// does, with the far distance measured from the position of the camera the ray was cast through: one view of a frame
    /// that several views share (<see cref="WorldRoutedScene.TrySurface(int, SourceRay, out FixedVector3)"/>).</summary>
    /// <param name="ray">The ray, in the destination's space.</param>
    /// <param name="from">The position of the camera the ray was cast through, which the far distance is measured from.</param>
    /// <param name="point">The point the ray meets, in the destination's space, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a frame has been dressed, the evaluator admits the static placements'
    /// program, and the ray proves a surface within the far distance.</returns>
    public bool TrySurface(SourceRay ray, Vector3 from, out FixedVector3 point) => TrySurface(
        from: from,
        normal: out _,
        point: out point,
        ray: ray
    );
    /// <summary>Finds the surface a ray meets among the destination's static placements, as
    /// <see cref="TrySurface(SourceRay, Vector3, out FixedVector3)"/> does, with the surface's unit normal there: the
    /// static field's gradient, or zero where the field gives none.</summary>
    /// <param name="ray">The ray, in the destination's space.</param>
    /// <param name="from">The position of the camera the ray was cast through, which the far distance is measured from.</param>
    /// <param name="point">The point the ray meets, in the destination's space, when this returns <see langword="true"/>.</param>
    /// <param name="normal">The surface's unit normal at the point, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a frame has been dressed, the evaluator admits the static placements'
    /// program, and the ray proves a surface within the far distance.</returns>
    public bool TrySurface(SourceRay ray, Vector3 from, out FixedVector3 point, out Vector3 normal) {
        point = default;
        normal = Vector3.Zero;

        using var read = QueryField(wait: true);
        if (
            (read.Field is not { } field) ||
            !WorldFieldSurface.TryMeet(farDistance: m_dressedFarDistance, field: field, from: from, point: out var met, ray: ray)
        ) {
            return false;
        }

        point = (met - FixedPosition.Zero);
        normal = WorldFieldSurface.NormalAt(field: field, point: met);

        return true;
    }
    /// <summary>Returns the destination's presentation query field (<see cref="WorldPresentationField"/>): its solid
    /// placements and screens, the field a seat presented in this world clears its chase camera against and walks its
    /// cut through, as a seat at home does against its own world's (<see cref="WorldClient.StaticField"/>). Asking follows
    /// the mirror's latest delivered definition: a delivery that moved what the field read starts a rebuild as a
    /// background job on the scene's pool, and the field it replaces answers until a later ask adopts it. The stamp pool's
    /// limb probes read the field the last ask adopted (<see cref="WorldSessionStampSource.StaticField"/>).</summary>
    /// <param name="wait">Whether to finish a running build on the calling thread while no field has been published yet,
    /// as a pick that must answer from the first field does.</param>
    /// <returns>The field, or <see langword="null"/> before the scene has dressed a frame, while the first build runs, or
    /// after a build that left none.</returns>
    public WorldFieldRead QueryField(bool wait = false) {
        // The scene's first program read the placements' live bound values, which the destination's state delivers; until
        // it has dressed one, a build would find them missing.
        if (m_lastProgram is null) {
            return default;
        }

        lock (m_queryFieldGate) {
            m_queryField.Adopt();
            // The revision first: the definition read after it is at least as new.
            var revision = m_mirror.DefinitionRevision;
            var faces = m_faces;

            if ((revision != m_queryFieldDefinition) || !ReferenceEquals(objA: faces, objB: m_queryFieldFaces)) {
                var definition = Scoped(definition: m_mirror.Definition);

                if (!m_queryField.Stands(definition: definition, faces: faces)) {
                    m_queryField.Rebuild(definition: definition, faces: faces);
                }
                m_queryFieldDefinition = revision;
                m_queryFieldFaces = faces;
            }

            // A pick that must answer from the first field finishes its build here rather than wait for a worker.
            if (wait && (m_queryField.Field is null)) {
                m_queryField.Adopt(finish: true);
            }

            return m_published.Read();
        }
    }

    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_preparedFrames;
    private int m_preparedDefinition = int.MinValue;
    private int m_preparedComposing = int.MinValue;
    private int m_preparedSnapshot = int.MinValue;

    public void PrepareFrame() {
        // The frame's bodies, every one read from one coherent copy of the mirror's body table: a delivery that lands while
        // the frame is prepared, dressed and packed reaches the next frame whole, never a part of this one.
        m_source.Present();
        // The pool packs during the capture that follows, so it rates its bodies by this frame's presentation rate.
        PresentStamps?.Invoke(obj: m_pool);
        PrepareRegistrations();
        m_pool.PrepareGuess(source: m_source);
    }
    /// <summary>Gets or sets what offers the presenting client's guess to this scene's guess layer
    /// (<see cref="WorldSessionStampSource.Guess"/>): set only on the scene a seat may be presented in.</summary>
    public Func<IWorldSeatGuess?>? SeatGuess {
        get => m_source.Guess;
        set => m_source.Guess = value;
    }
    private void PrepareRegistrations() {
        // Read every frame: it also wakes the forms whose drawn flag the bake moved.
        var formsMoved = m_pool.TryTakeFormsMove();

        if (formsMoved) { m_formsRevision++; }
        var definition = Scoped(m_mirror.Definition);
        var frames = definition.PlacementFrames;
        var standing = (ReferenceEquals(frames, m_preparedFrames) && !formsMoved && (m_preparedSnapshot == m_mirror.SnapshotRevision) && (m_preparedComposing == m_mirror.ComposingRevision) && !m_census.TryTakeMove());

        if (standing && (m_preparedDefinition == m_mirror.DefinitionRevision)) { return; }
        if (!ReferenceEquals(frames, m_preparedFrames) || m_preparedComposing != m_mirror.ComposingRevision || m_preparedDefinition != m_mirror.DefinitionRevision) {
            m_faces = WorldPrototypeFacets.Seated(definition);
            m_screenSlots.Reconcile(definition.ScreenFrames, m_faces);
        }
        m_preparedDefinition = m_mirror.DefinitionRevision;
        m_preparedSnapshot = m_mirror.SnapshotRevision;
        m_preparedComposing = m_mirror.ComposingRevision;
        m_preparedFrames = frames;

        // A delivery that moved holdings alone, on rows the rigid catalog copies, moves those copies and nothing else.
        if (standing && m_pool.Rigid.TryPresentHoldingsAlone(definition: definition)) { return; }

        m_census.Refresh(m_source);
        m_pool.CountReconcile(amount: m_census.BodiesRead, kind: WorldCreationWork.ReconciledBodies);
        var stamps = (m_onlyPrototypes is null) ? m_census.Stamps : [];
        m_pool.Rigid.ReconcileStatic(definition, definition.Placements, riding: true);
        m_pool.Reconcile(definition.PlacementFrames, definition.Placements, definition.Creations, definition.Dynamics, stamps, definition.Looks, definition.LookAssignment);
        m_pool.Rigid.PresentHoldings(placements: definition.Placements);
    }

    public IReadOnlyList<int> MeshAssetSlots => m_pool.Rigid.Slots;
    public IReadOnlyList<SdfMeshInstance> MeshInstances => m_pool.Rigid.Copies;
    /// <inheritdoc/>
    public int MeshPreviewCount => m_pool.Rigid.PreviewCount;
    /// <inheritdoc/>
    public IReadOnlyList<SdfMeshTemplateRange> MeshTemplateRanges => m_pool.Rigid.TemplateRanges;
    /// <inheritdoc/>
    public IReadOnlyList<SdfMeshFormRange> MeshForms => m_pool.MeshForms;
    /// <inheritdoc/>
    public IReadOnlyList<SdfFormBand> FormBands => m_pool.FormBands;
    /// <inheritdoc/>
    public IReadOnlyList<int> MeshInstanceChanges => m_pool.Rigid.ChangedCopies;
    /// <inheritdoc/>
    public long MeshInstancesRevision => m_pool.Rigid.CopiesRevision;

    /// <summary>Writes each rebuild revision independently so opposing moves cannot mask a change.</summary>
    public void WriteRevision(Span<int> destination) {
        destination[0] = m_mirror.ComposingRevision;
        // What the pool's body forms emit, which a switch between forms the pool keeps leaves standing.
        destination[1] = m_pool.EmissionRevision;

        if (BakedColors().TryTakeMove()) {
            m_bakedColorRevision++;
        }

        destination[2] = m_bakedColorRevision;

        destination[3] = m_pool.Rigid.HoldingComposeRevision;
        destination[4] = m_pool.Rigid.StaticTemplateRevision;
        destination[5] = m_formsRevision;
        // The rows the screens ride, which the slabs the program holds address.
        destination[6] = m_screenSlots.Revision;
    }
    // One more each time the stamp pool asked for its bodies' forms to be reconciled (WorldCreationInstances.TryTakeFormsMove).
    private int m_formsRevision;

    // The bound colors the static build bakes, over the session's own followed state mirror: the one path the local
    // scene emitter reads its colors through (WorldBakedColors over WorldClient.StateMirror). Following first brings
    // the mirror up to the latest delivery, so a state-cell write reaches TryTakeMove.
    private WorldBakedColors BakedColors() {
        var mirror = m_mirror.FollowState();

        if (
            (m_bakedColors is null) ||
            !ReferenceEquals(
                objA: m_bakedColorsMirror,
                objB: mirror
            )
        ) {
            m_bakedColors = new WorldBakedColors(mirror: mirror);
            m_bakedColorsMirror = mirror;
        }

        return m_bakedColors;
    }

    /// <inheritdoc/>
    /// <remarks>The scene's stamp pool's, which its screens take their rows from too.</remarks>
    public SdfSlotSeats Seats => m_pool.Seats;
    /// <inheritdoc/>
    public int RevisionComponentCount => 7;
    /// <inheritdoc/>
    /// <remarks>The mirrored world's static placements' meshes, fixed by each live <see cref="Emit"/>, then its stamp
    /// pool's (<see cref="WorldCreationInstances.MeshDraws"/>).</remarks>
    public IReadOnlyList<SdfMeshDraw> MeshDraws => m_meshDraws.Draws;
    /// <inheritdoc/>
    public long MeshDrawsRevision => m_meshDraws.Revision;
    /// <inheritdoc/>
    public Puck.Abstractions.Gpu.GpuRowChanges? MeshDrawChanges => m_meshDraws.Changes;
    /// <inheritdoc/>
    public long MeshDrawChangesSerial => m_meshDraws.Serial;
}
