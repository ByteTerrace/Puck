using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Commands;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>
/// The scene of one endpoint's world as this presentation renders it: the endpoint's own static scene, stamp pool and
/// population, drawn from its delivered definition and state mirror by a <see cref="WorldSessionSceneEmitter"/> over
/// <see cref="WorldAuthorityEndpoint.Mirror"/>, the same emitter a session screen draws a destination with, which lights it
/// under the destination's own sky and lighting, its keys read on the destination's own clocks. Every view of the world is a view of
/// the scene's one frame, so they share one program and one residency, each with its own camera and quality
/// (<see cref="SdfViewSnapshot.Quality"/>):
/// <list type="bullet">
/// <item>each seat presented in the world (<see cref="WorldContinuum.PresentedElsewhere"/>), framed by the camera
/// <see cref="WorldFramePresenter"/> resolved for it this frame at the presentation's quality, latched afresh every frame
/// (<see cref="AddView"/>);</item>
/// <item>each window onto the world attached through <see cref="WorldFramePresenter.AttachWindow"/>, whose view its
/// holder sets (<see cref="WorldRoutedWindow.View"/>), after the seats;</item>
/// <item>each camera of the world a screen shows, which <see cref="Film"/> adds after the windows.</item>
/// </list>
/// The world's text screens draw through its own font catalog (<see cref="GlyphAtlas"/>, <see cref="ScreenDecals"/>).
/// </summary>
public sealed class WorldRoutedScene : ISdfFrameDresser, ISdfRefitDresser, IDisposable {
    /// <summary>Releases this scene's delivered-tick subscription, and the claims its composition and its frame hold on
    /// the programs they carry (<see cref="SdfProgram.Exchange"/>).</summary>
    public void Dispose() {
        m_emitter.Dispose();
        FrameSource.Dispose();
        m_frameWriter.Release();
        m_overlay.Dispose();
    }
    /// <summary>Reads this authority's last presented shadow slots.</summary>
    /// <param name="authority">The queried authority's document version.</param>
    /// <returns>The census, or <see langword="null"/> for another authority or before a frame.</returns>
    public string? DescribeShadowSlots(Puck.World.Protocol.WorldDocumentVersion authority) => m_emitter.DescribeShadowSlots(authority: authority);

    private readonly WorldSessionSceneEmitter m_emitter;
    private readonly WorldFarOverlay m_overlay = new();
    /// <summary>The body presentation registrations of this routed authority.</summary>
    public WorldCreationInstances BodyStamps => m_emitter.BodyStamps;
    /// <summary>Gets the world read as the source its stamps are rooted on (<see cref="WorldSessionSceneEmitter.Source"/>).</summary>
    public IWorldStampSource Source => m_emitter.Source;
    private readonly Func<SdfFrame?> m_hostFrame;
    private readonly List<SdfViewSnapshot> m_views = [];
    // The roster slot selects the guess overlay. Only the destination knows the transform range for the framed body.
    private readonly List<(int Slot, int FadeBody, float Opacity)> m_viewSeats = [];
    private readonly List<WorldRoutedWindow> m_windows = [];
    // The seats and windows the presenter latched last (EndViews), which membership changes wait for, and the views the
    // last dressed frame rendered, kept for a frame with neither: a frame always carries a view.
    private readonly List<WorldRoutedWindow> m_latchedWindows = [];
    private readonly List<SdfViewSnapshot> m_dressedViews = [];
    // The views the last dressed frame carries: the seats' and windows', then the cameras Film added.
    private readonly List<SdfViewSnapshot> m_frameViews = [];

    private int m_latchedSeatCount;

    /// <summary>Initializes the scene of one endpoint.</summary>
    /// <param name="endpoint">The authority the scene draws.</param>
    /// <param name="hostFrame">The frame the boot presentation dressed this frame, whose presentation clock and cadence the
    /// scene's frame takes; <see langword="null"/> before the first.</param>
    /// <param name="shadowSettings">The presentation's live slot policy.</param>
    /// <param name="skyLayers">The presentation's session-only layer audition.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound value and reports its transitions.</param>
    /// <param name="session">The host's live render levers that reach the destination (its cel-shading override and
    /// exposure pin); absent follows the destination's document.</param>
    public WorldRoutedScene(WorldAuthorityEndpoint endpoint, Func<SdfFrame?> hostFrame, WorldValueDomainGuard domains, Func<WorldShadowSettings>? shadowSettings = null, WorldSkyAudition? skyLayers = null, WorldRenderSettings? session = null)
        : this(authority: endpoint?.Identity!, domains: domains, endpoint: endpoint, hostFrame: hostFrame,
            key: endpoint!, mirror: endpoint?.Mirror!, name: endpoint?.Identity!, session: session, shadowSettings: shadowSettings, skyLayers: skyLayers) { }
    /// <summary>Initializes the scene several session screens share: one session's mirror, drawn for every session whose
    /// stream its authority proved is handed the same scene inputs. It holds no endpoint, so no seat is presented in
    /// it.</summary>
    /// <param name="mirror">The mirror of the session whose stream the scene draws.</param>
    /// <param name="authority">The identity of the world the session observes, whose screens the scene's views
    /// show.</param>
    /// <param name="name">The scene's own name, unique among the presentation's scenes, which its views are named by.</param>
    /// <param name="hostFrame">The frame the boot presentation dressed this frame, whose presentation clock and cadence the
    /// scene's frame takes; <see langword="null"/> before the first.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound value and reports its transitions.</param>
    /// <param name="shadowSettings">The presentation's live slot policy.</param>
    /// <param name="skyLayers">The presentation's session-only layer audition.</param>
    /// <param name="session">The host's live render levers that reach the destination.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public WorldRoutedScene(WorldSessionMirror mirror, string authority, string name, Func<SdfFrame?> hostFrame, WorldValueDomainGuard domains, Func<WorldShadowSettings>? shadowSettings = null, WorldSkyAudition? skyLayers = null, WorldRenderSettings? session = null)
        : this(authority: authority, domains: domains, endpoint: null, hostFrame: hostFrame,
            key: mirror, mirror: mirror, name: name, session: session, shadowSettings: shadowSettings, skyLayers: skyLayers) { }
    // The one constructor both scene kinds and the presenter build through: what the scene is keyed by, the endpoint a
    // seat may be presented through (none for a shared scene), and the mirror it draws.
    internal WorldRoutedScene(object key, WorldAuthorityEndpoint? endpoint, WorldSessionMirror mirror, string authority, string name, Func<SdfFrame?> hostFrame, WorldValueDomainGuard domains, Func<WorldShadowSettings>? shadowSettings, WorldSkyAudition? skyLayers, WorldRenderSettings? session, Puck.Hosting.Jobs.JobPool? jobs = null, WorldPresentationClock? clock = null) {
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: key);
        ArgumentNullException.ThrowIfNull(argument: mirror);
        ArgumentException.ThrowIfNullOrEmpty(argument: authority);
        ArgumentException.ThrowIfNullOrEmpty(argument: name);
        ArgumentNullException.ThrowIfNull(argument: hostFrame);

        Key = key;
        Endpoint = endpoint;
        Mirror = mirror;
        Authority = authority;
        Name = name;
        m_hostFrame = hostFrame;
        m_emitter = new WorldSessionSceneEmitter(
            clock: clock,
            shadowSettings: shadowSettings,
            domains: domains,
            effectiveCameraName: null,
            mirror: mirror,
            jobs: jobs
        ) { SkyLayers = skyLayers, Session = session };
        FrameSource = new SdfCompositionFrameSource(
            dresser: this,
            emitters: endpoint is null ? [m_emitter] : [m_emitter, m_overlay],
            jobs: jobs,
            storage: SdfCompositionFrameSource.ProcessStorage
        );
        m_overlay.Source = FrameSource;
        m_stamper = new WorldFrameStamper(read: () => (Mirror.Span, Mirror.Tick, Mirror.Revision), source: FrameSource);
    }

    // Names the deliveries of the mirror each of the scene's frames was composed from.
    private readonly WorldFrameStamper m_stamper;

    /// <summary>Gets what the presentation keys the scene by: its endpoint, or the mirror a shared scene draws.</summary>
    public object Key { get; }
    /// <summary>Gets the authority the scene draws, or <see langword="null"/> for a scene several session screens share,
    /// which no seat is presented in.</summary>
    public WorldAuthorityEndpoint? Endpoint { get; }
    /// <summary>Gets the mirror the scene draws from.</summary>
    public WorldSessionMirror Mirror { get; private set; }

    internal void FollowMirror(WorldSessionMirror mirror) {
        if (ReferenceEquals(Mirror, mirror)) { return; }
        m_emitter.FollowMirror(mirror);
        Mirror = mirror;
        m_dressedDocument = null;
    }
    /// <summary>Gets the identity of the world the scene draws.</summary>
    public string Authority { get; }
    /// <summary>Gets the scene's name, unique among the presentation's scenes: the endpoint's identity, or a shared
    /// scene's own.</summary>
    public string Name { get; }
    /// <summary>Gets the definition the scene's mirror holds.</summary>
    public WorldDefinition Definition => Mirror.Definition;
    /// <summary>Gets the frame source a residency renders the scene through.</summary>
    public SdfCompositionFrameSource FrameSource { get; }
    /// <inheritdoc/>
    public bool TickLocked => (m_hostFrame()?.TickLocked ?? false);
    /// <summary>Gets how many seat views the presenter latched into the scene this frame.</summary>
    public int ViewCount => m_views.Count;
    /// <summary>Gets how many windows are attached to the scene.</summary>
    public int WindowCount => m_windows.Count;
    /// <summary>Checks the scene inputs a settled layer cannot use. The product shares the world's authored
    /// lights. A light following a live slot, a face light, analytic occluders, volumes or particles require its own scene.</summary>
    /// <param name="frame">The authority's delivered frame.</param>
    /// <returns>Whether the product can read this frame's environment.</returns>
    public static bool CanOverlayProduct(SdfFrame frame) {
        ArgumentNullException.ThrowIfNull(frame);
        // Geometry-only composition still integrates a medium over the covered part of a ray. Even a shadowless
        // product would otherwise see volumes positioned by live bodies and lit from the shared probe table.
        if (frame.Volumes.Count != 0 || frame.Particles.Count != 0 || frame.Occluders.Count != 0) { return false; }
        foreach (ref readonly var light in frame.Lights.Records) {
            if (light.RidesSlot || light.Kind == SdfLightKind.Face) { return false; }
        }
        return true;
    }
    private SdfDisplayDemand m_displayDemand = SdfDisplayDemand.Empty;
    /// <summary>Gets or sets what films the world's cameras into each dressed frame: handed the frame's views, the seats'
    /// and windows' first, it adds a view of each camera of the world a screen shows, at an index the caller records.
    /// <see langword="null"/>, the default, films none.</summary>
    public Action<List<SdfViewSnapshot>>? Film { get; set; }
    /// <summary>Gets or sets what fits the named sky layers to the final consuming views. The callback receives this
    /// authority's resolved sky and the frame dimensions after seat, window and camera views have been dressed.</summary>
    public Action<List<SdfViewSnapshot>, SdfSky, uint, uint>? FitSkyViews { get; set; }
    /// <inheritdoc/>
    /// <remarks>The world's own font atlas (<see cref="WorldSessionSceneEmitter.GlyphAtlas"/>).</remarks>
    public SdfGlyphAtlas? GlyphAtlas => m_emitter.GlyphAtlas;
    /// <inheritdoc/>
    public ISdfSurfaceTexts SurfaceTexts => m_emitter.SurfaceTexts;
    /// <inheritdoc/>
    /// <remarks>The world's text screens' (<see cref="WorldSessionSceneEmitter.ScreenDecals"/>).</remarks>
    public IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>>? ScreenDecals => m_emitter.ScreenDecals;
    /// <summary>Gets why the world's font catalog does not resolve, which leaves its text screens blank, or
    /// <see langword="null"/> (<see cref="WorldSessionSceneEmitter.TextFault"/>).</summary>
    public string? TextFault => m_emitter.TextFault;

    /// <summary>Gets or sets what offers the presenting client's guess to this scene's guess layer: the guess for this
    /// scene's endpoint (<see cref="WorldClient.SeatGuessAt"/>), drawn in the guessing seat's own view alone
    /// (<see cref="Dress"/>). <see langword="null"/>, the default and a shared session scene's, offers none.</summary>
    public Func<IWorldSeatGuess?>? SeatGuess {
        get => m_emitter.SeatGuess;
        set => m_emitter.SeatGuess = value;
    }
    /// <summary>Clears the views the presenter latched, before it latches this frame's.</summary>
    public void BeginViews() {
        m_views.Clear();
        m_viewSeats.Clear();
    }
    /// <summary>Latches a seat's view of this world for the frame.</summary>
    /// <param name="view">The seat's view, framed in this world's own coordinates; this scene's residency renders it,
    /// whatever its boot frame's copy says (<see cref="SdfViewSnapshot.Elsewhere"/>).</param>
    /// <param name="seat">The roster slot whose view it is, which takes this scene's guess overlay when the guess is that
    /// seat's (<see cref="WorldCreationInstances.GuessSlot"/>); -1 for none.</param>
    /// <param name="fadeBody">The body framed by this seat in the destination population, or -1 for none.</param>
    /// <param name="opacity">The body's visibility in this seat's view.</param>
    /// <returns>The view's index in the scene's frames.</returns>
    public int AddView(in SdfViewSnapshot view, int seat = -1, int fadeBody = -1, float opacity = 1f) {
        m_views.Add(item: (view with { Elsewhere = false }));
        m_viewSeats.Add((seat, fadeBody, opacity));

        return (m_views.Count - 1);
    }
    /// <summary>Finishes the presenter's view latch. Windows attached after this call enter the next latch; disposing
    /// a window leaves its slot reserved until then, so resolved indices stay valid through the scene's dress.</summary>
    public void EndViews() {
        m_latchedSeatCount = m_views.Count;
        foreach (var window in m_latchedWindows) { window.LatchedOrder = -1; }
        m_latchedWindows.Clear();
        m_latchedWindows.AddRange(collection: m_windows);
        SdfFarProduct? overlay = null;
        for (var order = 0; (order < m_latchedWindows.Count); order++) {
            var window = m_latchedWindows[order];
            window.LatchedOrder = order;
            overlay ??= window.View?.FarOverlay;
        }
        // Only an authority has a product. If a new product supplants one still latched, the old view is withheld
        // by its frame proof until the next latch. It can never read another product's rows.
        m_overlay.Set(Endpoint is null ? null : overlay);
    }
    /// <inheritdoc/>
    /// <remarks>The session emitter dresses first, so its stamp pool advances and its dressed definition is retained
    /// exactly as a session screen's; the frame then takes the seats' views and the windows' after them and the host
    /// frame's cadence. The time, the sky, its clock and the environment stay the emitter's: this world's own.</remarks>
    public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved, SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha) {
        var frame = m_emitter.Dress(
            deltaSeconds: deltaSeconds,
            height: height,
            interpolationAlpha: interpolationAlpha,
            meshDraws: meshDraws,
            moved: moved,
            program: program,
            transforms: transforms,
            width: width
        );

        if ((m_latchedSeatCount + m_latchedWindows.Count) != 0) {
            m_dressedViews.Clear();

            // The pool packed before this dress, so its guess overlay is this frame's; only the guessing seat's own view
            // reads it, and every window, filmed camera and other seat reads the shared pose.
            var guessSlot = m_emitter.BodyStamps.GuessSlot;

            for (var seat = 0; (seat < m_latchedSeatCount); seat++) {
                var (slot, body, opacity) = m_viewSeats[seat];
                var view = m_views[seat];
                m_dressedViews.Add(view with {
                    StampFade = BodyStamps.FadeForBody(body, opacity),
                    PoseOverlay = (guessSlot >= 0 && slot == guessSlot) ? BodyStamps.GuessOverlay : view.PoseOverlay,
                });
            }

            // The emitter's own view frames the world's default projection at a session screen's quality.
            foreach (var window in m_latchedWindows) {
                m_dressedViews.Add(item: (window.View ?? ((window.FallbackResolution is { } resolve) ? resolve(frame.Views[0]) : frame.Views[0])));
            }
        } else {
            // Keep a projection for the frame writer without reviving an old reader.
            m_dressedViews.Clear();
            m_dressedViews.Add(frame.Views[0] with { DisplayHeight = 0f });
        }

        m_frameViews.Clear();
        m_frameViews.AddRange(collection: m_dressedViews);
        Film?.Invoke(obj: m_frameViews);
        FitSkyViews?.Invoke(m_frameViews, frame.Sky, width, height);

        // The scene's stamp pool takes the boot presentation's levers (the presenter's PresentStamps), so its next pack
        // rates its bodies by the views and shadow cascades this frame renders the world through, as the boot world's pool
        // is rated by its own. The scene also takes the boot presentation's lockstep; its time stays the emitter's, the
        // presentation time of the world it shows.
        var host = m_hostFrame();
        var content = frame.WithViews(m_frameViews);

        if (host is not null) {
            content = (content with {
                TickLocked = host.TickLocked,
                ConvergesLighting = host.ConvergesLighting,
            });
        }
        // The document version a diagnostic or the edit-loop clock compares the scene's frames by, as the boot
        // presentation's frames carry theirs (WorldFramePresenter), boxed once for each version rather than every frame.
        var version = Mirror.Document.Version;

        if ((m_diagnosticSource is null) || (m_diagnosticVersion != version)) {
            m_diagnosticVersion = version;
            m_diagnosticSource = version;
        }
        // The scene's one frame, written again for each capture from the emitter's, which the emitter writes again too.
        _ = m_frameWriter.Write(content: in content, settings: (Interest(settings: frame.Settings) with { DiagnosticSource = m_diagnosticSource, Delivery = m_stamper.Dress() }));

        var dressed = m_emitter.TakeLevers(frame: m_frameWriter, host: host);
        m_displayDemand = dressed.CaptureDisplayDemand(height, m_displayDemand);
        m_emitter.RateBy(dressed);

        // The world as the capture found it when it began (Follow), so a delivery that arrived while it packed or dressed
        // differs from the record and the next frame captures it.
        m_dressRecord = m_followRecord;
        m_dressedDocument = m_followDocument;
        return dressed;
    }

    /// <inheritdoc/>
    /// <remarks>Answers only for a scene shown through windows alone, each with the view its holder fitted this frame
    /// (<see cref="WorldRoutedWindow.View"/>), whose world has not moved since its latest dress: no definition, composition
    /// or state delivery changed a value, no body moved or is left moving (<see cref="WorldSessionMirror.BodyRevision"/>,
    /// <see cref="WorldSessionMirror.MovingBodyCount"/>), the stamp pool rests past one period of the hold
    /// (<see cref="WorldCreationInstances.Rests(double)"/>), the presentation's levers stand, and the presentation is neither
    /// tick-locked nor converging. The views are the windows' then the cameras <see cref="Film"/> adds, with the sky layers
    /// fitted to them (<see cref="FitSkyViews"/>) against the held sky; the settings are the held frame's under this
    /// frame's interest. A scene a seat is presented in never answers.</remarks>
    public bool TryRefit(SdfFrame held, uint width, uint height, out IReadOnlyList<SdfViewSnapshot> views, out SdfFrameSettings settings) {
        ArgumentNullException.ThrowIfNull(argument: held);

        views = m_frameViews;
        settings = held.Settings;
        if ((m_latchedSeatCount != 0) || (m_latchedWindows.Count == 0) || (m_hostFrame() is not { TickLocked: false, ConvergesLighting: false } host) ||
            !ReferenceEquals(objA: Mirror.Document, objB: m_dressedDocument) || (RecordOf() != m_dressRecord) || (Mirror.MovingBodyCount != 0) ||
            !BodyStamps.Rests(seconds: (1d / Puck.SdfVm.SdfWorldResidency.ContentHoldHertz)) ||
            (host.EnableCadenceGate != held.EnableCadenceGate) || (host.MeshCull != held.MeshCull) || (host.MeshDetail != held.MeshDetail) ||
            (host.UpdateRates != held.UpdateRates) || !ReferenceEquals(objA: host.RateCounts, objB: held.RateCounts) ||
            !ReferenceEquals(objA: host.RateIntervals, objB: held.RateIntervals)) {
            return false;
        }
        foreach (var window in m_latchedWindows) {
            if (window.View is null) { return false; }
        }

        m_frameViews.Clear();
        foreach (var window in m_latchedWindows) { m_frameViews.Add(item: window.View!.Value); }
        Film?.Invoke(obj: m_frameViews);
        FitSkyViews?.Invoke(m_frameViews, held.Sky, width, height);
        settings = Interest(settings: held.Settings);
        // Nothing the held frame's content reads has moved, so it is what a dress now would compose.
        m_stamper.Refit(held: held.Settings.Delivery);
        return true;
    }

    // What a dress of the scene reads that can start a change in its world, beside the views and the presentation's
    // levers: the delivered document (by reference, m_dressedDocument) and its revisions, the state mirror's counters, the
    // bodies' delivery counter and the session's levers. The latest dress's (m_dressRecord) is compared by value with this
    // frame's (TryRefit); a record struct, so a value it gains is compared with it. The state mirror is a class compared by
    // reference.
    private readonly record struct DressRecord(
        bool Dressed, int Definition, int Composing, int Snapshot, int Bodies,
        WorldStateMirror? State, int StateRevision, int StateColors, int StateGeneration, int Session, int Sky,
        SdfFarProduct? Overlay);

    private DressRecord m_dressRecord;
    private Puck.World.Protocol.WorldDeliveredDocument? m_dressedDocument;
    // The record Follow took as this frame's capture began, which a dress keeps as its own.
    private DressRecord m_followRecord;
    private Puck.World.Protocol.WorldDeliveredDocument? m_followDocument;

    /// <summary>Brings the scene's state mirror up to the latest delivery as a residency's capture of the scene begins, and
    /// notes what the capture is about to read of the world, which a later frame's <see cref="TryRefit"/> compares with.
    /// The composition's packers can follow the mirror on a worker, so the state they read is published here. Called on the
    /// frame thread, from the residency's film gate, once a frame.</summary>
    public void Follow() {
        m_stamper.Follow();
        _ = Mirror.FollowState();
        m_followDocument = Mirror.Document;
        m_followRecord = RecordOf();
    }

    private DressRecord RecordOf() {
        var state = Mirror.FollowState();

        return new DressRecord(
            Bodies: Mirror.BodyRevision,
            Composing: Mirror.ComposingRevision,
            Definition: Mirror.DefinitionRevision,
            Dressed: true,
            Overlay: m_overlay.Product,
            Session: (m_emitter.Session?.Revision ?? 0),
            Sky: (m_emitter.SkyLayers?.Revision ?? 0),
            Snapshot: Mirror.SnapshotRevision,
            State: state,
            StateColors: state.ColorRevision,
            StateGeneration: state.Generation,
            StateRevision: state.Revision
        );
    }

    // Puts the frame under the interest its views show: a scene a seat is presented in fills the display, and one shown
    // through windows alone is weighed by the largest window and measures the irradiance levels the window reading the
    // most reads, so a world behind a small or unseen glass draws on the presentation's background work and lights
    // itself by that glass, never as though it filled the display.
    private SdfFrameSettings Interest(SdfFrameSettings settings) {
        if ((m_latchedSeatCount != 0) || (m_latchedWindows.Count == 0)) { return settings; }

        var share = 0f;
        var levels = -1;

        foreach (var window in m_latchedWindows) {
            share = MathF.Max(x: share, y: window.DisplayAreaShare);
            if (window.View?.FarOverlay is not null) { continue; }
            levels = (((window.IndirectLevels <= 0) || (levels == 0)) ? 0 : Math.Max(val1: levels, val2: window.IndirectLevels));
        }

        return (settings with { DisplayAreaShare = share, IndirectLevels = Math.Max(0, levels) });
    }

    private readonly SdfFrame.Writer m_frameWriter = new();
    private object? m_diagnosticSource;
    private Puck.World.Protocol.WorldDocumentVersion m_diagnosticVersion;
    /// <summary>Finds the camera the first seat presented in the world renders with this frame, as the presenter latched
    /// it: the eye every window a screen of this world shows fits to, as the boot world's windows fit to its viewer.</summary>
    /// <param name="camera">The camera, in the scene world's own coordinates, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the presenter latched a seat's view into the scene this frame.</returns>
    public bool TrySeatCamera(out CameraSnapshot camera) {
        if (m_views.Count != 0) {
            camera = m_views[0].Camera;

            return true;
        }

        camera = default;

        return false;
    }

    /// <summary>Gets how many of the views the scene's last dressed frame carries are its seats', the views before its
    /// windows.</summary>
    public int SeatViewCount => m_latchedSeatCount;

    /// <summary>Finds the camera a view of the scene's last dressed frame rendered from, in the scene world's own
    /// coordinates: a seat's, or a window's (its <see cref="WorldRoutedWindow.View"/>, or the default projection).</summary>
    /// <param name="view">The view's index in the scene's frames (<see cref="WorldRoutedWindow.Index"/>).</param>
    /// <param name="camera">The camera, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the last dressed frame carries the view.</returns>
    public bool TryCamera(int view, out CameraSnapshot camera) {
        if (((uint)view) < ((uint)m_frameViews.Count)) {
            camera = m_frameViews[view].Camera;

            return true;
        }

        camera = default;

        return false;
    }
    /// <summary>Finds the surface a ray cast through a view of the scene meets among the world's static placements, marched
    /// in fixed point out to the frame's far distance measured from that view's camera (<see cref="WorldSessionSceneEmitter.TrySurface(SourceRay, Vector3, out FixedVector3)"/>),
    /// so a pick through a window onto the world lands on the surface the window shows.</summary>
    /// <param name="view">The view's index in the scene's frames.</param>
    /// <param name="ray">The ray, in the scene world's own coordinates, cast through that view's camera.</param>
    /// <param name="point">The point the ray meets, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the last dressed frame carries the view and the ray proves a surface.</returns>
    public bool TrySurface(int view, SourceRay ray, out FixedVector3 point) => TrySurface(
        normal: out _,
        point: out point,
        ray: ray,
        view: view
    );
    /// <summary>Finds the surface a ray cast through a view of the scene meets, as
    /// <see cref="TrySurface(int, SourceRay, out FixedVector3)"/> does, with the surface's unit normal there, or zero
    /// where the static field gives none.</summary>
    /// <param name="view">The view's index in the scene's frames.</param>
    /// <param name="ray">The ray, in the scene world's own coordinates, cast through that view's camera.</param>
    /// <param name="point">The point the ray meets, when this returns <see langword="true"/>.</param>
    /// <param name="normal">The surface's unit normal at the point, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the last dressed frame carries the view and the ray proves a surface.</returns>
    public bool TrySurface(int view, SourceRay ray, out FixedVector3 point, out Vector3 normal) {
        if (!TryCamera(
            camera: out var camera,
            view: view
        )) {
            point = default;
            normal = Vector3.Zero;

            return false;
        }

        return m_emitter.TrySurface(
            from: camera.Position,
            normal: out normal,
            point: out point,
            ray: ray
        );
    }
    /// <summary>Returns the world's presentation query field, which a seat presented in it clears its chase camera
    /// against and walks its cut through (<see cref="WorldSessionSceneEmitter.QueryField"/>).</summary>
    /// <returns>The field, or <see langword="null"/> while its first build runs or after a build that left none.</returns>
    public WorldFieldRead QueryField() => m_emitter.QueryField();

    // Attaches a window after every window already attached.
    internal WorldRoutedWindow Attach() {
        var window = new WorldRoutedWindow(scene: this);

        m_windows.Add(item: window);

        return window;
    }
    // Detaches a window from the next latch; the current frame retains its slot.
    internal void Detach(WorldRoutedWindow window) => _ = m_windows.Remove(item: window);
    // A window's index in the scene's frames: after this frame's seats, in the order the windows attached.
    internal int IndexOf(WorldRoutedWindow window) => ((window.LatchedOrder < 0)
        ? -1
        : (m_latchedSeatCount + window.LatchedOrder)
    );
}
/// <summary>
/// A window onto an endpoint's world, attached to the scene the presentation renders that world with
/// (<see cref="WorldFramePresenter.AttachWindow"/>): a view of the scene's frame beside its seats' views, so it renders
/// from the residency they render from, with its own camera and quality. Its holder sets <see cref="View"/> before the
/// scene dresses each frame, and disposes the window when it closes.
/// </summary>
public sealed class WorldRoutedWindow : IDisposable {
    private WorldRoutedScene? m_scene;

    internal WorldRoutedWindow(WorldRoutedScene scene) => m_scene = scene;

    // The window's place among its scene's latched windows (WorldRoutedScene.EndViews), or -1 while it holds none.
    internal int LatchedOrder { get; set; } = -1;

    /// <summary>Gets the scene the window is a view of.</summary>
    /// <exception cref="ObjectDisposedException">The window is disposed.</exception>
    public WorldRoutedScene Scene => (m_scene ?? throw new ObjectDisposedException(objectName: nameof(WorldRoutedWindow)));
    /// <summary>Gets the window's index in its scene's frames as the presenter latched this frame, after the seats'
    /// views; -1 before its first latch or once the window is disposed.</summary>
    public int Index => (m_scene?.IndexOf(window: this) ?? -1);
    /// <summary>Checks that this window's slot and the overlay at the end of the composed draw list both name
    /// the requested product. While a latch or material build is pending the window stays withheld.</summary>
    /// <param name="frame">The capture or packed frame the view may draw.</param>
    /// <param name="product">The current product of this authority.</param>
    /// <returns>Whether the view in this frame draws the requested product.</returns>
    public bool DrawsProduct(SdfFrame frame, SdfFarProduct product) {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(product);
        var index = Index;
        if ((uint)index >= (uint)frame.Views.Count || View is not { } requested || frame.MeshDraws.Count == 0) { return false; }
        ref readonly var held = ref frame.ViewAt(index);
        if (!ReferenceEquals(requested.FarOverlay, product) || !ReferenceEquals(held.FarOverlay, product) ||
            !ReferenceEquals(held.Source, requested.Source) || held.Audience != requested.Audience) { return false; }
        var last = frame.MeshDraws[^1];
        return last.FarOverlay && ReferenceEquals(last.Identity, product) &&
            last.Material + product.Materials.Count <= frame.Program.Appearance.Materials.Count;
    }
    /// <summary>Gets or sets the view the window renders: its camera, framed in the scene world's own coordinates, and its
    /// quality. <see langword="null"/>, the default, renders the world's default projection at a nested view's quality
    /// (<see cref="Puck.World.WorldRenderSettings.NestedViewQuality"/>).</summary>
    public SdfViewSnapshot? View { get; set; }
    /// <summary>Gets or sets how the window dresses the world's default projection it renders while <see cref="View"/> is
    /// <see langword="null"/>, or <see langword="null"/> to render it as the emitter framed it.</summary>
    public Func<SdfViewSnapshot, SdfViewSnapshot>? FallbackResolution { get; set; }
    /// <summary>Gets or sets the share of the display's pixels the window is presented over, in [0, 1]: zero for one no
    /// view shows, and one, the default, while unmeasured. Its holder sets it with <see cref="View"/>; a scene shown
    /// through windows alone is weighed by the largest (<see cref="SdfFrame.DisplayAreaShare"/>).</summary>
    public float DisplayAreaShare { get; set; } = 1f;
    /// <summary>Gets or sets how many of the world's irradiance-volume levels the window's view reads, counted from the
    /// coarsest (<see cref="SdfFrame.IndirectLevels"/>); zero, the default, reads every level.</summary>
    public int IndirectLevels { get; set; }

    /// <summary>Detaches the window from its scene; the scene's later windows move down at the next presenter latch.</summary>
    public void Dispose() {
        m_scene?.Detach(window: this);
        m_scene = null;
    }
}
