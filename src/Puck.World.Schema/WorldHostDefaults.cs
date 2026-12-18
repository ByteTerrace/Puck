using System.Text.Json.Serialization;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Gpu;

namespace Puck.World;

/// <summary>
/// The world's storage host-section defaults: an explicit user-id override, authored as data so durable configuration
/// lives in the world file (never a <c>PUCK_*</c> env var; World has no such surface). The store itself is deployment
/// configuration, never document content: the host's <c>--storage-config-file</c> selects an installed storage
/// provider and its settings, since a document travels and a store's settings can carry an account secret. A store
/// plus a resolved identity wires the owned-world sync engine (<c>storage.push</c> / <c>storage.pull</c>); anything
/// less leaves the catalog local-only. A <c>--user-id</c> CLI reflection overrides the user-id at boot.
/// <c>storage.status</c> echoes the resolved values.
/// </summary>
/// <param name="UserId">An explicit user-id override (a UUID string for a dev box or agent), or
/// <see langword="null"/> to decline identity (local-only). Fed to the identity resolver's explicit-override source.</param>
// The member is optional and null-meaningful — see None below. The explicit default is what tells the loader so, since
// a parameter without one is required of the document.
public sealed record WorldStorageDefaults([property: DocumentText("a principal identifier")] string? UserId = null) {
    /// <summary>Gets the built-in default: no user-id (identity declined — local-only).</summary>
    public static WorldStorageDefaults None { get; } = new WorldStorageDefaults(UserId: null);
}
/// <summary>
/// World-varying editor/authoring policy values, authored as data rather than compile-time constants. The whole
/// section is optional: an unauthored <c>placements.policy</c> resolves through <see cref="DeriveFrom"/> — no editor
/// candidate ring, a scale envelope spanning exactly the placement rows' authored scales — so a world of only
/// static placement rows authors no policy block at all, while a world wanting editor candidates declares the block
/// deliberately and whole (every member is required of an authored block; a partial one refuses at parse naming
/// the missing member). Two
/// consumption classes share this one row (whole-row mutable like every other section — never split into two
/// sections for a consumption nuance that consumers already handle honestly):
/// <list type="bullet">
/// <item><description><b>Boot-consumed</b> (<see cref="AuthoringHeadroomScreens"/>,
/// <see cref="AuthoringHeadroomInstances"/>): read exactly once, at boot
/// (<c>Client.WorldSceneEnvelope</c>), into the initial render-capacity reserve. Live edits to these
/// reservation fields apply at the next boot; actual program and instance buffers grow with live content regardless
/// of the initial headroom. The validator still gates the new values against engine caps immediately.</description></item>
/// <item><description><b>Live-consumed</b> (<see cref="MinPlacementScale"/>, <see cref="MaxPlacementScale"/>,
/// <see cref="CandidateRadius"/>, <see cref="CandidateCap"/>,
/// <see cref="PreviewDeadlineFrames"/>): read fresh from the delivered definition at each use site (a candidate
/// gather, a layout resolve, a drag-freeze tick) — a mutation takes effect at the very next tick/frame, no restart.
/// </description></item>
/// </list>
/// </summary>
/// <param name="AuthoringHeadroomScreens">Boot-consumed. The extra screen indices the probe reserves, bounded only by the
/// screen index's format (<see cref="Puck.SignedDistance.SdfProgramBuilder.MaxScreenIdentities"/>).</param>
/// <param name="AuthoringHeadroomInstances">Boot-consumed. The instances the probe reserves beyond the boot scene, so
/// live editing grows into buffers already sized for it; clamped to what the engine's instance ceiling leaves above the
/// boot scene. It is no quota: buffers grow past it, and only the engine ceiling refuses a candidate.</param>
/// <param name="MinPlacementScale">Live-consumed. The placement uniform-scale envelope's floor — a pure validator
/// bound, revalidated on every placement mutation.</param>
/// <param name="MaxPlacementScale">Live-consumed. The placement uniform-scale envelope's ceiling — also the worst-case
/// scale <c>Client.WorldCreationInstances</c>'s probe bound-radius reads (bound radius is spatial-cull metadata,
/// never a word-capacity term, so re-reading it live every build cannot desync the frozen capacity floor).</param>
/// <param name="CandidateRadius">Live-consumed. The proximity-candidate radius (world units) around a seat's editor
/// focus point — cycling never walks the whole world (the explicit candidate policy).</param>
/// <param name="CandidateCap">Live-consumed. The candidate-count cap: at most this many nearest in-radius rows enter
/// the cycle ring.</param>
/// <param name="PreviewDeadlineFrames">Live-consumed. The drag preview channel's missing-response fallback: a
/// released overlay with no definition delivery after this many produced frames drops honestly.</param>
public sealed record WorldPlacementPolicyDefaults(
    int AuthoringHeadroomScreens,
    int AuthoringHeadroomInstances,
    float MinPlacementScale,
    float MaxPlacementScale,
    float CandidateRadius,
    int CandidateCap,
    int PreviewDeadlineFrames
) {
    /// <summary>Gets the inert base — zero headroom, a zero-width scale envelope, no candidates, no preview
    /// deadline. What an unauthored policy resolves to when the world also authors no placement
    /// rows (see <see cref="DeriveFrom"/>); a world reading this cannot author placements or edit.</summary>
    public static WorldPlacementPolicyDefaults Absent { get; } = new WorldPlacementPolicyDefaults(
        AuthoringHeadroomInstances: 0,
        AuthoringHeadroomScreens: 0,
        CandidateCap: 0,
        CandidateRadius: 0f,
        MaxPlacementScale: 0f,
        MinPlacementScale: 0f,
        PreviewDeadlineFrames: 0
    );

    /// <summary>Derives what an unauthored <c>placements.policy</c> means: zero initial
    /// headroom (instances and screens), no candidate ring, no preview deadline — and a scale
    /// envelope spanning exactly the placement rows' authored scales, so a static world validates exactly what it
    /// authored (a row's scale is admitted because it is authored, never against a guessed envelope) and the
    /// envelope's ceiling keeps <c>Client.WorldCreationInstances</c>'s probe bound radius covering the largest authored
    /// row. A non-finite or non-positive scale contributes nothing (the validator refuses it by name before the
    /// envelope is consulted); no contributing row resolves to <see cref="Absent"/>. Zero headroom does not prevent
    /// console mutations: the renderer grows program and instance buffers when admitted content requires it.</summary>
    /// <param name="placements">The world's placement rows.</param>
    public static WorldPlacementPolicyDefaults DeriveFrom(IReadOnlyList<WorldPlacement> placements) {
        ArgumentNullException.ThrowIfNull(argument: placements);

        var maxScale = 0f;
        var minScale = float.PositiveInfinity;

        for (var index = 0; (index < placements.Count); index++) {
            var scale = placements[index].Scale;

            if (
                !float.IsFinite(f: scale) ||
                (scale <= 0f)
            ) {
                continue;
            }

            if (scale < minScale) {
                minScale = scale;
            }

            if (scale > maxScale) {
                maxScale = scale;
            }
        }

        return ((maxScale > 0f)
            ? (Absent with {
                MaxPlacementScale = maxScale,
                MinPlacementScale = minScale,
            })
            : Absent
        );
    }
}
/// <summary>
/// The world's simulation rate — how many fixed steps the authoritative server advances per second. It is simulation
/// state, unlike <see cref="WorldHostDefaults"/> (presentation-only, never simulation state): the rate is
/// simulation input (rule 4) — it is what <c>Puck.Maths.FixedTickConversion.PerRate</c> turns into the exact fixed-point
/// step width every kit tuning, motion program, and physics constant is authored against, so two worlds authoring
/// different rates are two different, equally deterministic simulations, never a presentation preference.
/// </summary>
/// <param name="RateHz">The simulation rate in Hz. Zero is a legal, distinct rate: a resident, non-stepping
/// world — a static diorama the authoritative server never advances a fixed step for, though it still applies
/// ordered submissions (mutations, session requests, connects/disconnects) through the administrative drain, so a
/// rate-0 world can accept the very write that revives it. At rate 0, a simulation-tick duration authored as a
/// positive value means never — not zero and not "already expired" — since there is no tick mapping for a world
/// that never advances (see <see cref="CompiledTickDuration"/>, <see cref="WorldDefinition.PopulationReconnectGraceTicks"/>).
/// A positive rate must be a divisor of <see cref="Puck.Maths.FixedTickConversion.TicksPerSecond"/> (50400)
/// exactly, so <c>Puck.Maths.FixedTickConversion.PerRate</c> always derives a whole engine-tick step width — never
/// truncated, never remainder-carried (<see cref="WorldDefinitionValidator"/> refuses a non-divisor, naming the
/// nearest valid rates; a negative rate is refused outright, at any magnitude). 45 and 90 Hz — Steam Deck OLED's
/// two refresh rates — both divide 50400 exactly (1120 and 560 engine ticks per step). The engine holds no rate of
/// its own: an authored section states its rate, and a world authoring no <c>simulation</c> section runs at
/// <see cref="WorldDefinition.UnauthoredSimulationRateHz"/> — the distinct rate-0 resident world is reached only
/// by authoring <c>rateHz</c> 0 by name.
/// <para><b>The derived-floor seam.</b> This record is deliberately the one place a follow-on validation pass adds
/// the physics floor (from body size/speed), the interactivity floor (from input latency), and the representable
/// band; these floors are not built yet. The rigid solver already clamps authored contact frequency to
/// <c>RateHz * n / 8</c> at substep count <c>n</c>, supplied by <c>collision.bodyContacts.rigidSubstepCeiling</c>.
/// It coincides with <c>RateHz / 4</c> only at <c>n</c> = 2. A derived
/// floor belongs here, beside the rate it constrains, never as a second section.</para></param>
/// <param name="StepsAt">The least attention the world steps at (<see cref="WorldAttention"/>). Below it the host
/// that runs the world does not step it: the world lapses, and when attention returns its clocks jump the whole
/// lapsed span in one closed-form move before it steps again, so nothing in it ran while nobody looked and no tick is
/// replayed. Absent is <see cref="WorldAttention.Unobserved"/>: the world steps whoever observes it, and its state
/// never depends on attention. A lapse is authority input, so a world that authors a higher value states that
/// observation may decide what happens in it.</param>
/// <param name="RulePercent">The percent of the tick period the world's rules may take at worst on the slowest device
/// it authors (<see cref="WorldRuleTimePricing"/>), 1 to 100. Absent is <see cref="DefaultRulePercent"/>.</param>
public sealed record WorldSimulationDefaults(
    int RateHz,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldAttention StepsAt = WorldAttention.Unobserved,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RulePercent = null
) {
    /// <summary>The percent of the tick period a world's rules may take when it authors none: a quarter, leaving the
    /// rest of the tick to motion, contact, fields, delivery and the machines.</summary>
    public const int DefaultRulePercent = 25;
}
/// <summary>
/// How the world boots its presentation shell — the closed vocabulary <see cref="WorldHostDefaults.Presentation"/> and
/// the <c>--headless</c> CLI reflection resolve to (see <c>Puck.World.WorldHostSettings.Headless</c>/<c>.Offscreen</c>).
/// Deciding this before any other registration is the boot-shape split's own precondition: <see cref="None"/> composes
/// <c>AddWorldAuthoritativeCore</c> alone (no GPU device, no swapchain, no window), <see cref="Offscreen"/> composes it
/// plus a real GPU device and the composed-frame render pipeline with NO window and NO swapchain (so
/// <c>world.screenshot</c> works), and <see cref="Windowed"/> composes it plus <c>AddWorldPresentation</c> (a native
/// window and swapchain).
/// </summary>
[JsonConverter(typeof(StrictEnumConverter<WorldHostPresentation>))]
public enum WorldHostPresentation : byte {
    /// <summary>Boot a native window, GPU device, and swapchain — World's original, still-default shape.</summary>
    Windowed,

    /// <summary>Boot the authoritative server, console, and tape only — no window, no GPU device, no swapchain, no
    /// audio device. Every presentation-only console verb (<c>world.fps</c>, the render levers, <c>view*</c>/
    /// <c>.screenshot</c>, <c>screen.*</c>, audio, editor) refuses as unknown — the honest reflection of the composed
    /// set, not a special-cased denial.</summary>
    None,

    /// <summary>Boot the authoritative server plus a real GPU device and the composed-frame render pipeline (the
    /// world render — no unified overlay/console-mirror/binding-bar, no audio device, no gamepad/pointer input), with
    /// NO window and NO swapchain ever created: <c>world.screenshot</c> writes real PNGs of the composed world, the
    /// render levers (<c>world.cadence</c>, <c>world.shadows</c>, <c>world.render-scale</c>, <c>world.quality</c> and the
    /// rest) apply exactly as windowed, and every other presentation-only console verb (audio, HUD levers, recording,
    /// gamepads) still refuses as unknown.
    /// See <c>Puck.World.WorldBootComposition.AddWorldOffscreenPresentation</c> for the exact composition and the
    /// per-backend device bring-up (Direct3D 12 is genuinely surfaceless; Vulkan uses a never-shown native window
    /// solely to obtain the device — see its remarks for why).</summary>
    Offscreen,
}
/// <summary>
/// The world's host defaults — how the world asks to be presented, independent of what it contains. presentation-only
/// throughout (never simulation state). Two consumption classes share this one row, named per field:
/// <list type="bullet">
/// <item><description><b>boot-only</b> (<see cref="Presentation"/>, <see cref="Backend"/>, <see cref="Width"/>,
/// <see cref="Height"/>, <see cref="SurfaceFormat"/>, <see cref="Fullscreen"/>, <see cref="PresentMode"/>,
/// <see cref="ExitAfterSeconds"/>, <see cref="Genlock"/>): read once at composition; a live edit is journaled and
/// validated immediately but takes effect next boot.</description></item>
/// <item><description><b>Boot-default with a live lever</b> (<see cref="TargetHertz"/> via <c>world.target</c>):
/// the value the session wakes on; <c>world.save</c> folds a moved lever back into an authored <c>host</c> section
/// (<c>WorldSessionLevers.Fold</c>).</description></item>
/// </list>
/// A world authors its windowed boot (the island does) or inherits its basis's; absence reads
/// <see cref="Absent"/> (no presentation).
/// </summary>
/// <param name="Presentation">Which boot shape the world composes — see <see cref="WorldHostPresentation"/>. Defaults
/// to <see cref="WorldHostPresentation.Windowed"/> within a host section. The <c>--headless</c> CLI flag reflects <see cref="WorldHostPresentation.None"/> for a single run
/// without editing the document.</param>
/// <param name="BackendRow">A scalar kind=Text state row whose slot names the backend token, read at boot after
/// state first-fills. Declaring this beside a literal <paramref name="Backend"/> is refused. This boot-only site
/// (<see cref="WorldDrawSites.HostBackend"/>) writes the settled preference into <paramref name="Backend"/>, clears
/// this facet, and narrates the settlement on stderr. The source row retains its value and draw bookkeeping.
/// <para>Its natural spelling is a weighted text source over the backend tokens (<c>auto</c>/<c>directx</c>/
/// <c>vulkan</c> — a one-context Markov table with <c>bound</c> 1, the degenerate flat weighted draw), parsed through
/// <see cref="WorldBackendTokens.Parse"/> at settle. A token naming no backend refuses by name. Drawing the name
/// rather than an ordinal is deliberate: an ordinal draw over an enum silently re-points itself the day a member is
/// inserted, and reads at the authoring site as a number nothing explains.</para>
/// <para>Declared together with <paramref name="Backend"/> it is refused by name — this record is a class, so
/// presence is honestly observable here, unlike <c>bodies.capacityRow</c>'s struct-typed
/// site.</para></param>
/// <param name="Width">The window client width in pixels. Omit both dimensions to let the display choose.</param>
/// <param name="Height">The window client height in pixels. Omit both dimensions to let the display choose.</param>
/// <param name="SurfaceFormat">The preferred swapchain format: <see cref="GpuPixelFormat.R8G8B8A8Unorm"/> or
/// <see cref="GpuPixelFormat.B8G8R8A8Unorm"/>, authored as <c>r8g8b8a8</c> or <c>b8g8r8a8</c>.</param>
/// <param name="Fullscreen">Whether the window enters borderless fullscreen when first shown.</param>
/// <param name="PresentMode">The swapchain presentation algorithm.</param>
/// <param name="TargetHertz">The boot present-pacing target in Hz; <c>0</c> selects automatic display pacing. The
/// <c>world.target</c> live lever owns "now" thereafter.</param>
/// <param name="ExitAfterSeconds">Seconds before the world auto-exits; <c>0</c> runs until the window is closed.</param>
/// <param name="Genlock">The external-clock election policy, consumed at boot by the clock registry (which tolerates an
/// unknown source id): <see langword="null"/> for the launcher's automatic election, or a non-whitespace source id /
/// <c>off</c>. Shape-only validation (null or non-whitespace); the registry, not the validator, interprets the id.</param>
/// <param name="Listen">The QUIC listen endpoint (<c>ip:port</c>) this world asks the authoritative host to bind for remote peer
/// admission, or <see langword="null"/> to ask for none. It is a request: the person allows one with <c>--listen</c>, or
/// a silo document's row does, and a host nobody allowed one runs the world with no socket and says what it asked.
/// Shape-only validation (null or a non-whitespace <c>host:port</c> pair with a port 0..65535, where 0 binds any free
/// port and the <c>[world.listen: bound …]</c> narration names the one bound); <c>Server.WorldPeerHost</c> is what
/// actually parses and binds it.</param>
/// <param name="Authority">The QUIC endpoint at which this world's authority is reached when another world resolves
/// it as a destination, or <see langword="null"/> when the authority is colocated with the resolver. Colocation
/// short-circuits the authority transport; it does not select a separate transfer path.</param>
/// <param name="AuthorityNamespace">The authenticated federation subject expected at <paramref name="Authority"/>.
/// Authored independently of its transport endpoint; required when resolving a remote destination.</param>
/// <param name="Backend">The preferred graphics backend (<see cref="WorldBackendPreference.Auto"/> is OS-portable), or
/// <see langword="null"/> when <paramref name="BackendRow"/> reads it from a row — omitting both reads as
/// <see cref="WorldBackendPreference.Auto"/>.</param>
/// <param name="Title">The window title the OS shows in the caption bar, the taskbar, and Alt+Tab, or
/// <see langword="null"/> for the engine's own. Shape-only validation (null or non-whitespace).</param>
/// <param name="Icon">The window and taskbar icon: a <c>.ico</c> path resolved against the world document's own
/// directory, or an absolute path taken as-is, so an author's icon travels beside their world file.
/// <see langword="null"/> — and equally a path naming a file this OS cannot read as an icon — wears the host
/// executable's own icon resource instead, which no world has to ship. Shape-only validation (null or
/// non-whitespace); the platform window backend is what reads the file.</param>
/// <param name="JournalDepth">The undo horizon, in journal entries: <c>world.undo</c> can never reach past this many
/// trailing entries. Omission uses the bounded <see cref="DefaultJournalDepth"/>. Explicit <c>0</c> opts into
/// unbounded history. At a positive depth, once the journal holds more than this
/// many entries, the oldest ones fold forward into the base the journal already keeps (the same document-level
/// replay <c>world.undo</c> performs, run forward), so a checkpoint restore and a replay from the new base
/// plus the retained tail still reproduce the live definition bit-identically. The World's own entries ahead of the
/// journal's first edit fold into the base at the end of the tick that edit lands on. <c>world.status</c> echoes the
/// authored value; <c>world.undo</c> names it when a requested count reaches past what the horizon has kept.</param>
/// <param name="ColorSpace">The color space the swapchain asks the display for (boot-only):
/// <see cref="DisplayColorSpace.Srgb"/>, the default, or an HDR one (<see cref="DisplayColorSpace.Hdr10"/>,
/// <see cref="DisplayColorSpace.ScRgb"/>), which the swapchain takes only when the display reports it, falling back
/// to SDR. The display encode writes the frame in the color space taken.</param>
/// <param name="PaperWhiteNits">The luminance, in nits, SDR white shows at in an HDR output, the HUD included
/// (boot-only), from <see cref="DisplayOutput.SdrWhiteNits"/> to <see cref="DisplayOutput.MaxPaperWhiteNits"/>, or
/// <see langword="null"/> for <see cref="DisplayOutput.SdrWhiteNits"/>. An SDR output shows white at its own white
/// level whatever this is.</param>
public sealed record WorldHostDefaults(
    WorldHostPresentation Presentation = WorldHostPresentation.Windowed,
    int Width = 0,
    int Height = 0,
    GpuPixelFormat SurfaceFormat = GpuPixelFormat.R8G8B8A8Unorm,
    bool Fullscreen = false,
    PresentMode PresentMode = PresentMode.Vsync,
    double TargetHertz = 0,
    int ExitAfterSeconds = 0,
    // OPTIONAL: both are documented as null-by-default (loopback-only, no genlock), so absence is the ordinary
    // case and saying so with a default is what keeps a world document from spelling the absence out.
    [property: DocumentText("a clock election policy")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Genlock = null,
    [property: DocumentText("a network endpoint")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Listen = null,
    [property: DocumentText("a network endpoint")] string? Authority = null,
    [property: DocumentText("an authority namespace")] string? AuthorityNamespace = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldBackendPreference? Backend = null,
    // OPTIONAL — the authored-randomness facet over Backend above (see the param docs). XOR-BY-PRESENCE against it:
    // WorldHostDefaults is a CLASS, so a null Backend is honestly distinguishable from an authored one and declaring
    // both is refused BY NAME. (the capacity-row site needs no such guard — see its own remarks.)
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)]
    [property: JsonPropertyName("backendRow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BackendRow = null,
    int JournalDepth = WorldHostDefaults.DefaultJournalDepth,
    [property: DocumentText("literal text")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: DocumentText("a path or document locator")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] DisplayColorSpace ColorSpace = DisplayColorSpace.Srgb,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? PaperWhiteNits = null
) {
    /// <summary>Gets the size for offscreen composition and the restored desktop window. With no authored
    /// dimensions the visible window starts maximized and the display supplies its actual extent.</summary>
    [JsonIgnore]
    public (int Width, int Height) InitialExtent => ((Width, Height) == (0, 0))
        ? (Puck.Abstractions.Windowing.NativeWindowOptions.DefaultWidth, Puck.Abstractions.Windowing.NativeWindowOptions.DefaultHeight)
        : (Width, Height);

    /// <summary>The default number of document edits retained for undo.</summary>
    public const int DefaultJournalDepth = 128;

    /// <summary>The largest display width or height, in pixels, a host document or a live resize may name: the
    /// largest two-dimensional texture Direct3D 12 holds.</summary>
    public const int MaxDisplayExtent = 16384;

    /// <summary>Gets the inert absence — no presentation (<see cref="WorldHostPresentation.None"/>: no window, no
    /// GPU device), zero extent, no pacing, no listener. The engine holds no boot shape of its own: a world
    /// AUTHORS its windowed boot or inherits it from its basis.</summary>
    public static WorldHostDefaults Absent { get; } = new WorldHostDefaults(
        Presentation: WorldHostPresentation.None,
        Backend: WorldBackendPreference.Auto,
        Width: 0,
        Height: 0,
        SurfaceFormat: GpuPixelFormat.R8G8B8A8Unorm,
        Fullscreen: false,
        PresentMode: PresentMode.Immediate,
        TargetHertz: 0.0,
        ExitAfterSeconds: 0,
        Genlock: null,
        Listen: null,
        Authority: null,
        Title: null,
        Icon: null
    );
}
/// <summary>
/// A world's self-update OPERATIONAL configuration — the deployment-facet fields <c>Puck.Launcher.AddSelfUpdate</c>
/// needs from a document field, matching <see cref="WorldHostDefaults"/>'s own posture for fields carrying no
/// simulation-state weight. The SECURITY-CRITICAL trust anchor and the durable replay high-water mark are never
/// document fields — a synced <c>puck.world.definition.v1</c> a user's own storage container could rewrite is not a trust
/// anchor; the composition root compiles the anchor in as a constant.
/// </summary>
/// <param name="Channel">The release channel this install tracks (e.g. <c>stable</c>, <c>beta</c>). Null = the app's own default channel.</param>
/// <param name="CacheRoot">A portable relative subdirectory under the host's updates directory. Null uses that directory itself.
/// An absolute install root belongs in trusted local update configuration, never in a world document.</param>
/// <param name="CheckIntervalSeconds">Seconds between automatic <c>update.check</c> attempts. Null = the app's own
/// default; <c>0</c> disables automatic checking (a manual <c>update.check</c> still works).</param>
/// <param name="KeepVersions">The number of most recently installed versions the launcher keeps beyond the current,
/// rollback target, pending and running ones. Null = the app's own default.</param>
public sealed record WorldUpdateDefaults(
    [property: DocumentText("an update channel")] string? Channel = null,
    [property: DocumentText("a path or document locator")] string? CacheRoot = null,
    int? CheckIntervalSeconds = null,
    int? KeepVersions = null
) {
    /// <summary>Gets the built-in update defaults — every field unauthored, so a world declaring no update section runs its app's own hardcoded defaults.</summary>
    public static WorldUpdateDefaults Default { get; } = new WorldUpdateDefaults();

    /// <summary>Whether an authored update cache stays below the host's updates directory on every platform.</summary>
    /// <param name="path">The authored path, or null for the host default.</param>
    public static bool IsConfinedCachePath(string? path) => ((path is null) || Puck.Confinement.PortablePath.IsRelative(path: path));
}
