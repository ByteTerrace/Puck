using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.Physics.Motion;
using Puck.Physics.Navigation;

namespace Puck.World.Server;


/// <summary>What a <see cref="WorldPopulation"/> entry stands for — the local seats driven by client-submitted intents,
/// and the peer slice that hosts every other joined body: remote-human peers and the loopback-joined inhabitants alike.
/// Every entry is an authoritative body advanced from a <see cref="PlayerIntent"/>; a driver (a client seat, a network
/// peer, AI, an inhabitant's sensing steering producer, a replay tape) may only produce intents, never write a pose. An inhabitant
/// is not a separate kind — it is a <see cref="NetworkPeer"/> whose body is bound to a placement (see
/// <see cref="WorldPopulation"/>), joined over the loopback link exactly as a peer is. The render path is driven by kind,
/// so it never learns who is driving an entry.</summary>
internal enum PopulationKind {
    /// <summary>Slots 0..3 — a local roster seat: its body is minted by a session join and advanced from the client's
    /// per-tick submitted intent.</summary>
    LocalSeat,

    /// <summary>Slots 4 through capacity minus one — a joined peer body. A remote-human peer owns its own <see cref="WorldBody"/> state and,
    /// until a transport supplies its intent stream, runs its authored default producer; an inhabited peer (its
    /// entry carries a placement back-reference) is driven by its authored source. Admitted while a slot is free,
    /// bounded only by the entity table itself.</summary>
    NetworkPeer,
}

/// <summary>
/// The server's entity table — up to <see cref="Capacity"/> authoritative bodies advanced as one unified system.
/// Slots <c>0..3</c> are the local seats, minted by session joins and driven by client-submitted intents. Slots
/// <c>4..</c><see cref="Capacity"/> host the network-human peers (see <see cref="PopulationKind"/>).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Revision"/> bumps whenever the declared set or palette changes — a seat joining, leaving, or recoloring,
/// or the simulated count moving — never on a per-tick pose write, so the client rebuilds the avatar program exactly
/// when the declared set moves. The simulated
/// palette and producer seeds are baked once at construction (index-derived, no RNG), so activating an entry only flips
/// its <c>Active</c> flag and creates its own <see cref="WorldBody"/> within the frozen render envelope.
/// </para>
/// <para>
/// <b>Simulation authority.</b> Every entry is an authoritative body: an entry owns its own <see cref="WorldBody"/>
/// (created on activation, dropped on deactivation) and is advanced from an intent.
/// <see cref="AdvanceSimulated"/> shapes each peer's producer output into a submitted intent
/// (<see cref="WorldBody.SubmitIntent"/>) and calls <see cref="WorldBody.Advance"/>;
/// <see cref="AdvanceSeats"/> advances the seat bodies from the intents the client submitted this tick. Poses flow out
/// of the sim, never in: the only outside writes into a body are the server-authoritative spawn at activation and the
/// command wire (<c>body.pose</c> / <c>fly</c> / <c>stop</c>). A live <c>body.fly</c> tape overrides
/// the submitted intent (tape &gt; submitted in the intent merge).
/// </para>
/// <para>
/// Single-threaded: <see cref="WorldServer.Step"/> drives everything on host ticks on the window-pump thread. No lock
/// guards this state.
/// </para>
/// </remarks>
public sealed partial class WorldPopulation : IWorldCarriers {
    /// <summary>The 0-based entity index for a 1-based display number — the body-axis peer of
    /// <c>Client.PlayerRoster.SlotFromDisplay</c>, for a console verb that addresses an instance-targeted body by its
    /// 1-based token.</summary>
    /// <param name="number">The 1-based display number.</param>
    /// <returns>The 0-based entity index.</returns>
    public static int EntityFromDisplay(int number) => (number - 1);

    /// <summary>The authored entity-table capacity allocated at world load.</summary>
    public int Capacity => m_entries.Length;
    /// <summary>Gets the doors standing closed, which the host's door scan writes and this population's contact field
    /// reads, so a closed door's wall holds a body back.</summary>
    public WorldPortalClosures PortalClosures { get; } = new();
    /// <summary>The world's compiled channel table (name→ordinal, per-ordinal shape/threshold) — the co-driving
    /// fold's one source of per-channel shape/threshold (<see cref="Server.WorldServer"/>'s fold phase reads it
    /// directly rather than re-deriving it).</summary>
    public WorldChannelTable Channels => m_channels;

    /// <summary>Logical input names and every admitted storage mapping.</summary>
    public WorldInputCatalog InputCatalog { get; private set; } = WorldInputCatalog.Compile(declarations: [], modes: null);

    private FixedWorldKit[][] m_inputKits = [];

    private WorldColliderSet? MovingSolids => m_baseContactField switch { WorldColliderSet set => set, WorldSolidField solidField => solidField.MovingSolids, _ => null };

    /// <summary>The authority-sampled moving-solid sizes for the current contact step, in storage each call rewrites
    /// and returns again (<see cref="WorldColliderSet.SampledScales"/>), borrowed until the next call.</summary>
    public WorldSolidScale[] SolidScales() => (MovingSolids?.SampledScales() ?? []);

    /// <summary>The live definition's analytic collider census, including placement-derived colliders even when the
    /// selected provider is the SDF field or collision is disabled, measured on first ask after the definition moved.</summary>
    public WorldContactCensus ContactCensus => (m_contactCensus ??= WorldColliderSet.Measure(definition: m_censusDefinition!));
    /// <summary>The stored peer intent-source default — a template, not an
    /// aggregate, which is why it stays observable at zero peers: newly activated peers take it, and an explicit
    /// population source command sets it and sweeps every peer. Render-inert: it reshapes only the intent
    /// producers, never the declared set or palette, so it does not bump the <see cref="Revision"/>.</summary>
    public IntentSource DefaultPeerSource => m_defaultPeerSource;
    /// <summary>The authored designation submissions emitted during the most recently completed tick.</summary>
    public IReadOnlyList<WorldDesignation> DesignationOutputs => m_outputs.Designations;
    /// <summary>The durable writes emitted by the most recently completed tick.</summary>
    public IReadOnlyList<DurableStateOutput> DurableStateOutputs => m_durableStateOutputs;
    /// <summary>Number of pairs admitted to narrow phase by the most recently completed broadphase.</summary>
    public int DynamicContactNarrowPairs { get; private set; }
    /// <summary>Number of box-overlapping sweep candidates inspected by the latest dynamic-body solve.</summary>
    public int DynamicContactCandidates { get; private set; }
    /// <summary>Raw body-pair visits before Y/Z rejection or candidate limits, summed over every pass in the latest
    /// dynamic-body solve.</summary>
    public long DynamicContactPairVisits { get; private set; }
    /// <summary>Number of solid bodies whose latest sweep search exhausted its candidate budget.</summary>
    public int DynamicContactLimitedBodies { get; private set; }
    /// <summary>Number of solid-body pairs before broadphase pruning in the most recently completed solve.</summary>
    public int DynamicContactPotentialPairs { get; private set; }
    /// <summary>Number of overlaps the most recently completed dynamic-body solve found.</summary>
    public int DynamicContactResolvedPairs { get; private set; }
    /// <summary>The <c>generate</c> effect firings staged by the most recently completed tick's advance — drained and
    /// enqueued through the ordinary mutation pipeline by <c>WorldServer.Step</c>, mirroring
    /// <see cref="DesignationOutputs"/>'s own shape.</summary>
    public IReadOnlyList<WorldGeneratorInvocation> GeneratorInvocationOutputs => m_outputs.Generators;
    /// <summary>The live look rows (the authored rows, or the implicit single catalog look) the census resolves against.</summary>
    public IReadOnlyList<WorldLook> LookRows => m_lookRows;
    /// <summary>The number of entity-table slots currently eligible for destination-authored census bodies. Inhabitants,
    /// connected humans, and authority-transferred entities are excluded wherever they sit; mapped handoff makes a
    /// low-index exclusion ordinary, so no packing-order or contiguous-floor assumption is valid.</summary>
    public int MaxSimulated => AvailableCensusSlots();
    /// <summary>The authored peer slice behind the reserved local seats.</summary>
    public int PeerCapacity => (Capacity - LocalSeatCount);
    /// <summary>A monotonically increasing counter bumped whenever the declared set or palette changes (a seat joining,
    /// leaving, or recoloring, or the simulated count moving), never on a per-frame pose write. The frame source combines
    /// it with the roster's revision to decide when to rebuild the avatar program.</summary>
    public int Revision => m_revision;
    /// <summary>The largest census <see cref="SetSimulatedCount"/> will actually grant right now: the eligible slots
    /// (<see cref="MaxSimulated"/>). The <c>networkPlayers</c> admission cap counts remote humans only, so a census bot
    /// never spends it. A request above the ceiling is clamped to it, so the <c>world.population</c> echo names both the
    /// granted count and this ceiling rather than letting a script read a success for a crowd it never got.</summary>
    public int SimulatedCeiling => MaxSimulated;
    /// <summary>The number of active simulated stand-ins (indices <c>4..</c>).</summary>
    public int SimulatedCount => m_simulatedCount;
    /// <summary>Gets the authored solid field used by the world's contact and geometry queries, when compiled.
    /// The server adopts the boot-built field and passes it back on live rebuilds.</summary>
    public WorldSolidField? SolidField { get; private set; }
    /// <summary>The static collider inputs actually held by the analytic solver, with authored provenance.</summary>
    public IReadOnlyList<WorldDiagnosticCollider> DiagnosticColliders =>
        (MovingSolids?.DiagnosticColliders ?? []);

    /// <summary>The moving solid rows held by either solver at the pose and size its latest refresh sampled, with their
    /// colliders and authored provenance (<see cref="WorldColliderSet.DiagnosticAttached"/>).</summary>
    /// <returns>The posed rows.</returns>
    public IReadOnlyList<WorldAttachedDiagnostic> DiagnosticAttached() =>
        (MovingSolids?.DiagnosticAttached() ?? []);

    /// <summary>Gets or sets the hub this population narrates through, the owning server's own; <see langword="null"/>
    /// narrates nothing.</summary>
    public WorldOutputHub? NarrationHub { get; set; }
    /// <summary>Gets a counter a sleeping body compares against the value it last observed to decide whether the
    /// contact surface it sleeps against, or the medium it floats in, could now answer differently — an install (a
    /// document rebuild or an adjacency source (re)configured), an attached solid row RefreshAttached found at a new pose
    /// (<see cref="WorldColliderSet.AttachedRevision"/>), or a field-lattice cell a body reads
    /// (<see cref="FieldLattice.BodyReadRevision"/>: a medium cell, and a solid cell when the contact provider unions the
    /// lattices' solids). A lattice cell no body reads (a store, a solid under the analytic provider) never moves it.
    /// The counter advances on every read that finds any of those terms
    /// different from the previous read and never moves backward, so an unchanged value proves none of them changed
    /// since it was last observed, across a rebuild that restarts the attached revision. Equality with a body's last
    /// observation is what a checkpoint keeps; the absolute value is process-local.</summary>
    public ulong ContactFieldVersion {
        get {
            var terms = (m_contactFieldInstallVersion, (MovingSolids?.AttachedRevision ?? 0UL), FieldRegionsRevision());

            if (terms != m_contactFieldTerms) {
                m_contactFieldTerms = terms;
                m_contactFieldVersion++;
            }
            return m_contactFieldVersion;
        }
    }
    /// <summary>The world's compiled target-register table sharing the Drive reach-mask ordinal space.</summary>
    public WorldTargetRegisterTable TargetRegisters => m_targets;
    /// <summary>Gets this world's reserved local-seat count — the document's own <c>population.localSeats</c>
    /// declaration, always at the front of the entity table, up to the host's seat ceiling
    /// (<see cref="WorldBodiesLimits.LocalSeatCount"/>).</summary>
    public int LocalSeatCount { get; private set; }

    private readonly Entry[] m_entries;

    // The placement:<id> body-reference token's ordinal table — index-aligned with the document's OWN
    // definition.Placements order (a placement's ordinal IS its position in that list), rebuilt whenever
    // ReconcileInhabitants runs (boot, and every mutation apply) so the tick-path rule read
    // (WorldServer.ResolveBodyRef) is one array index, never a string lookup. -1 marks an uninhabited/unbound
    // placement, the same convention an inactive body already reads as. Derived, never checkpointed — see its own
    // rebuild site.
    private int[] m_placementOrdinalToBody = [];
    // The same table by placement id, its lowest inhabiting body: what an attach facet naming a placement resolves
    // through (TryInhabitantBody). Rebuilt with m_placementOrdinalToBody.
    private readonly Dictionary<string, int> m_placementToBody = new(comparer: StringComparer.Ordinal);

    // Reused broadphase scratch, sized to the authored census so a tick allocates nothing. The contact sweep's
    // travel is indexed by population slot: the grid's spheres carry only slot, centre and radius.
    private readonly FixedSweepSphere[] m_dynamicContactSpheres;
    private readonly FixedQ4816[] m_dynamicContactTravel;
    private readonly bool[] m_dynamicContactIncluded;
    private readonly byte[] m_dynamicContactDegrees;
    private readonly FixedSweepGrid m_dynamicContactGrid;
    // Active carry relationships, sorted by carrier index. The backing store is population-sized and reused so the
    // per-tick attachment pass visits only actual relationships and allocates nothing; it never scans Capacity.
    private readonly CarryRelationship[] m_activeCarries;

    private int m_activeCarryCount;
    private CarryNeighbourhood? m_carryNeighbourhood;
    private string? m_adjacencyAuthority;
    private WorldDefinition? m_adjacencyDefinition;
    // The world contact field derived from the definition's solid geometry and collision tuning. Built by
    // CompileFixedTables and handed to every live body, so a live solid-geometry or collision-tuning edit takes
    // effect on the next tick with no restart. Grounded bodies solve their swept position against it.
    // m_contactField is the EFFECTIVE field a body resolves against — m_baseContactField wrapped by
    // WorldPortalHoleContactField when the live definition declares a portal face, then by WorldAdjacencyContactField
    // when an adjacency resolver is configured AND the definition authors an edge band, or m_baseContactField
    // unwrapped otherwise. Composed by ComposeContactField, the ONE place any input changes; a provider's own members are read
    // through m_baseContactField.
    private IContactField? m_baseContactField;
    // Bumped once per ComposeContactField call — every document rebuild and every adjacency-source (re)configure,
    // regardless of whether the resulting reference actually differs. Folds into ContactFieldVersion.
    private ulong m_contactFieldInstallVersion;
    // The contact-field terms ContactFieldVersion last read and the count of reads that found them changed. A rebuilt
    // collider set starts its attached revision at zero, so a sum of the terms can return to a value it held before
    // the rebuild.
    private (ulong Install, ulong Attached, ulong Fields) m_contactFieldTerms;
    private ulong m_contactFieldVersion;
    // The compiled bodies.sleepAfterSeconds, in engine ticks — see ContactFieldVersion's own remarks and CompileFixedTables.
    private ulong m_sleepAfterTicks;
    // The authoritative body-frame policy compiled from the collision requirements. Contact providers report
    // geometric facts; every body receives this policy separately so provider composition (including adjacency)
    // never decides how those facts orient simulation state.
    private WorldBodyUpPolicy m_bodyUpPolicy;

    // The world's compiled cos(collision.maxSlopeDegrees), handed to every body on the same terms as the frame
    // policy above so a hold and the ground it ends on cannot disagree about which faces are walkable.
    private FixedQ4816 m_walkableThreshold = FixedQ4816.One;

    // The compiled collision tuning's ContactReach, compiled with the solid consumers: how far past a body's surface a
    // contact-field change can act on it, whichever provider holds the field.
    private FixedQ4816 m_contactReach;
    // The compiled collision tuning's ContactSkin, compiled with the walkable threshold and handed to every body with it:
    // the gap every static query keeps, which a rigid body's static volume is inset by (WorldBody.StaticContactVolumes).
    private FixedQ4816 m_contactSkin;
    // The census of the definition the contact field was last compiled from, measured when read (ContactCensus).
    private WorldContactCensus? m_contactCensus;
    private WorldDefinition? m_censusDefinition;
    private IContactField? m_contactField;
    // The compiled population distribution (fixed point). SIM-AFFECTING: SeedSimulated reads only this, never the authored floats.
    // Live for FUTURE activations, inert for bodies already standing (resetPhase: false keeps the running crowd put).
    private FixedWorldDistribution m_distribution;
    // The compiled bodies.arrivals policy, neutral when none is authored. Read only by TryChooseArrival.
    private FixedWorldArrivals m_arrivals = FixedWorldArrivals.Neutral;
    // TryChooseArrival's spread workspace, made at the first spread arrival: the standing bodies' feet and the broadphase
    // over them.
    private FixedSweepGrid? m_arrivalGrid;
    private FixedSweepSphere[] m_arrivalStanding = [];
    private int[] m_arrivalHits = [];

    private WorldBodyContactPolicy m_bodyContactPolicy = WorldBodyContactPolicy.Default;
    // WorldBodyContactPolicy's rigid-specific fields, converted to fixed point/engine ticks once here (Resolve's own
    // recompile) rather than every rigid step — the same "authored float, compiled once" split every other
    // per-document tunable in this file already keeps.
    private RigidContactPolicy m_rigidContactPolicy = RigidContactPolicy.FromAuthored(policy: WorldBodyContactPolicy.Default);

    // The document-derived speed ceiling (WorldFacePortalPolicy.SpeedCeiling) a rigid impulse's resulting velocity
    // is refused past — see RigidVelocityCeiling.
    private FixedQ4816 m_rigidVelocityCeiling;
    // The fixed-point derived tables — recompiled in place by Rebuild when a sim-affecting section mutates (a live kit
    // tune, motion/producer retune, seat-kit or assignment change), so they are no longer readonly.
    private FixedMotionDefaults m_fixedMotion;
    private ushort[]? m_lookAssignmentRows;
    // The compiled population.reconnectGraceSeconds (see WorldDefinition.PopulationReconnectGraceTicks' own
    // remarks) — how long a disconnected body stays PARKED before ReclaimExpiredParks tears it down, or NEVER (a
    // positive authored grace compiled against simulation.rateHz 0 has no tick mapping — see CompiledTickDuration).
    // Refreshed by CompileFixedTables on a swap/rebuild, on the SAME "boot-time constant, live for future
    // disconnects only" terms the rest of this section already reads under.
    private CompiledTickDuration m_reconnectGraceTicks;
    // The authored bodies.reconnect: what a matching reconnect resumes and what a lapsed park does. Read at each
    // disconnect, resume and expiry, on the same "live for future events only" terms as the grace above.
    private WorldReconnect m_reconnect = WorldReconnect.Neutral;
    // The remote-human admission cap (the document's networkPlayers): the most remote humans the instance admits. It
    // counts humans only, never a census bot, inhabitant or companion, and is a CEILING, never a boot reservation.
    // Refreshed by CompileFixedTables on a swap/rebuild.
    private int m_remoteCap;
    // Which body an arrival takes, compiled from bodies.arrivals.bodies by CompileFixedTables on every build: the body
    // indices a visitor takes in order (the declared list, or every peer index ascending when none is declared), the
    // indices anything else arriving takes (every peer index not held for visitors, ascending), the local seats' for a
    // seat-door traveler, and the mask of bodies held for visitors (null when none is declared). Every door that picks
    // a body reads these, through ArrivalOrder, SeatOrder and HoldsFor.
    private int[] m_visitorOrder = [];
    private int[] m_autonomousOrder = [];
    private int[] m_seatOrder = [];
    private bool[]? m_heldForVisitors;
    private int m_revision;
    private byte m_seatKit;
    // Where each seat's body spawns, from the definition — staggered around the origin,
    // all facing -Z, so a fresh join never lands on top of another avatar. Order maps slots (seat n → [n]).
    private FixedSpawnPoint[] m_seatSpawns;
    private int m_simulatedCount;
    private WorldSolidField? m_targetField;

    private WorldFieldRegion[] m_fieldRegions = [];

    private bool m_fieldsCompiled;

    /// <summary>Gets the field lattice, when the world declares a <c>fields</c> section.</summary>
    public IReadOnlyList<WorldFieldRegion> FieldRegions => m_fieldRegions;
    /// <summary>Gets the catalog the snapshot's lattice runs name fields by: every field of every region, region by
    /// region, made by the first field install and standing as long as the regions, which no later install changes.</summary>
    public Puck.World.Protocol.WorldFieldCatalog FieldCatalog { get; private set; } = Puck.World.Protocol.WorldFieldCatalog.Empty;
    /// <summary>Gives <see cref="FieldCatalog"/> a fresh identity naming the same fields, under which no reader shares a
    /// row it shared before: what a delivery's take counters start over under.</summary>
    public void RenewFieldCatalog() => FieldCatalog = new Puck.World.Protocol.WorldFieldCatalog(addresses: FieldCatalog.Addresses);
    /// <summary>Gets each region's lattice, in region order, whose fields <see cref="FieldCatalog"/> lists one after
    /// another.</summary>
    public ReadOnlySpan<FieldLattice> FieldLattices => m_fieldLattices;
    private FieldLattice[] m_fieldLattices = [];
    /// <summary>Gets the compiled gravity declaration for read-back.</summary>
    public FixedWorldGravity CompiledGravity => (m_gravityField?.Compiled ?? FixedWorldGravity.Inert);
    /// <summary>Gets the last gravity solve's deterministic structural work counters.</summary>
    public GravitySolveStatistics GravityStatistics => (m_gravityField?.Statistics ?? default);
    /// <summary>Gets the last bounded-local-gravity evaluation counters.</summary>
    public WorldGravityAreaStatistics GravityAreaStatistics => (m_gravityField?.AreaStatistics ?? default);
    /// <summary>Gets the far sources' tide as the last gravity solve formed it, or <see langword="null"/> before the world resolves.</summary>
    public WorldGravityTides? GravityTides => m_gravityField?.Tides;
    /// <summary>Gets the world's orbits as the last step placed them, or <see langword="null"/> before the world resolves.</summary>
    public WorldOrbitField? Orbits => m_orbitField;

    private WorldPlayerDefaults m_playerDefaults = null!;
    private WorldPopulationVariation m_peerVariation = null!;
    private WorldPopulationVariation m_seatVariation = null!;
    private WorldSequence m_peerColors = null!;

    // Scratch the continuation hash encodes its entry views through (AppendContinuationHash), reused from one fold to
    // the next.
    private WireWriter? m_continuationWriter;
    private List<(WorldCapability, GrantSubject)>? m_viewRevokedKeys;
    private int[] m_viewRoute = [];

    // The definition's kit rows: the authored rows (body construction reads a row's tuning) and their fixed-point
    // compilations (producer programs read their parameter maps), plus the resolved seat row. Assigned by CompileFixedTables from
    // the constructor (the empty seeds satisfy definite-assignment across that helper call).
    private IReadOnlyList<WorldKit> m_kitRows = [];

    private WorldGravityField? m_gravityField;
    private WorldOrbitField? m_orbitField;

    // Reused across ticks: a steady-state population allocates nothing to solve its field.
    private readonly List<WorldGravityTarget> m_gravityTargets = [];
    private FixedWorldKit[] m_kits = [];
    private IReadOnlyDictionary<string, CompiledBodyMotionProgram> m_bodyMotionPrograms = new Dictionary<string, CompiledBodyMotionProgram>();
    // The world's compiled channel table — kit Actions/PressChannel name resolution reads it once per compile pass.
    private WorldChannelTable m_channels = WorldChannelTable.Empty;
    private IReadOnlyList<WorldTargetRegister> m_targetRows = [];
    private WorldTargetRegisterTable m_targets = WorldTargetRegisterTable.Empty;
    // The LIVE curves-row list a curve-follow producer's per-tick Evaluate reads through — see CompileFixedTables'
    // own remarks on why this is the definition's own reference, never a copy.
    private IReadOnlyList<WorldCurveRow> m_curveRows = [];
    private WorldCurveTable m_curves = WorldCurveTable.Empty;
    private WorldNavigationDomainTable m_navigationTable = WorldNavigationDomainTable.Empty;
    // The area types and cost profiles a navigated target's FixedBodyTargetSource.NavigationProfileIndex selects from.
    private WorldNavigationAreas? m_navigationAreas;
    private NavigationRuntime m_navigation = null!;
    // The pool every navigation runtime the population compiles bakes and derives on ahead of its reads, or null.
    private readonly IBackgroundJobs? m_navigationJobs;
    // The definition's LOOK rows (empty ⇒ the implicit single catalog look), resolved by CompileFixedTables. Each
    // entry's LookIndex points into this list. PRESENTATION-ONLY — the snapshot carries it to the client's renderer.
    private IReadOnlyList<WorldLook> m_lookRows = [WorldLook.Implicit];
    private WorldRowAssignment m_lookAssignment = null!;
    private IntentSource m_defaultPeerSource = IntentSource.Live;
    private readonly WorldBody.StepOutputs m_outputs = new();
    // The one scratch every serial body step this population runs captures into and restores a refused sweep from
    // (WorldBody.StepScratch). Serial bodies step one at a time, so one serves them all; a kit partition keeps one per
    // body it steps.
    private readonly WorldBody.StepScratch m_stepScratch = new();
    private readonly List<DurableStateOutput> m_durableStateOutputs = [];
    private readonly WorldActionStateLane m_actionStateLane = new();
    private static readonly FixedVector3 LocalForward = new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.Zero,
        Z: -FixedQ4816.One
    );
    private static readonly FixedVector3 LocalSightOffset = new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.One,
        Z: FixedQ4816.Zero
    );
    private static IReadOnlySet<(WorldCapability Capability, GrantSubject Subject)> EmptyAdmissionRevokedKeys { get; } = new HashSet<(WorldCapability Capability, GrantSubject Subject)>();

    /// <summary>Initializes a new instance of the <see cref="WorldPopulation"/> class: the four local slots reserved for
    /// session joins, every peer slot seeded with its deterministic color, kit, activity phase, and spawn pose. The census
    /// stands at zero at boot — <c>networkPlayers</c> is the remote-human admission cap, not a static reservation, so the
    /// whole peer slice is free for inhabitants and later <c>world.population</c> raises. The color must be valid for every
    /// from frame 1, since the program's material capacity is probed from a worst-case all-avatars build. An entry
    /// receives its <see cref="WorldBody"/> when activated.</summary>
    /// <param name="definition">The world definition supplying the kit rows, producer parameters, and the profileless
    /// locomotion feel.</param>
    /// <param name="fields">Whether the population installs the document's field lattices. A client's prediction of its
    /// own body builds from a document an authority disclosed, whose field reactions may read rows withheld from it, and
    /// installs none: a predicted body meets no field's resistance.</param>
    /// <param name="navigationJobs">The job pool the population's navigation bakes its domains and derives requested goal
    /// fields on, ahead of their read (<see cref="NavigationRuntime"/>), or <see langword="null"/> for none: the bakes and
    /// derivations then run on the thread that asks for them, as a browser's single thread does. Which runs them never
    /// changes what the tick reads.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public WorldPopulation(WorldDefinition definition, bool fields = true, IBackgroundJobs? navigationJobs = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        m_navigationJobs = navigationJobs;

        m_entries = new Entry[definition.Population.Capacity];
        m_slotNotes = new SlotNotes(count: m_entries.Length, partitionSlots: HashSegmentSlots);
        m_awakeBodies = new BodyWorkSet(capacity: m_entries.Length);
        m_sleepingBodies = new BodyWorkSet(capacity: m_entries.Length);
        m_eventBodies = new BodyWorkSet(capacity: m_entries.Length);
        m_dynamicContactSpheres = new FixedSweepSphere[m_entries.Length];
        m_dynamicContactTravel = new FixedQ4816[m_entries.Length];
        m_dynamicContactIncluded = new bool[m_entries.Length];
        m_stepBodies = new int[m_entries.Length];
        m_curveOrder = new CurveOrderedIndex(capacity: m_entries.Length);
        m_curveCellX = new long[m_entries.Length];
        m_curveCellY = new long[m_entries.Length];
        m_planBodies = new int[m_entries.Length];
        m_sleepQueries = new int[m_entries.Length];
        m_sleepSpheres = new FixedSweepSphere[m_entries.Length];
        m_sleepIndex = new FixedSweepGrid(capacity: m_entries.Length);
        m_eventBodyImage = new int[m_entries.Length];
        m_dynamicContactDegrees = new byte[m_entries.Length];
        m_dynamicContactGrid = new FixedSweepGrid(capacity: m_entries.Length);
        m_activeCarries = new CarryRelationship[m_entries.Length];

        // The field lattices are their own product, installed again by every full install; the population's build
        // reads the installed lattices, not the state section they compile from.
        if (fields) { InstallFields(definition: definition); }

        // Recorded as Rebuild records its own build, so the population answers what it was built from whichever door
        // built it.
        var recording = WorldDocumentReads.Begin();

        try {
            Build(definition: definition);
        } finally {
            BuiltFrom = recording.End();
        }
    }

    /// <summary>Gets the parts of the document the population was last built from (<see cref="WorldDocumentReads"/>):
    /// its construction or its last <see cref="Rebuild"/>, and the reconcile of the inhabited placements after it.
    /// An install that changes none of them keeps the population.</summary>
    public WorldDocumentInputs BuiltFrom { get; private set; } = WorldDocumentInputs.All;

    // The construction's build from the document, after the boot-sized tables are allocated.
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(m_seatSpawns))]
    private void Build(WorldDefinition definition) {
        m_seatSpawns = CompileSeatSpawns(definition: definition);
        // Boot the live peer-source default from the document (the session write-back home). A live retune/swap keeps the
        // running session value — this seeds only at construction, so a saved world's authored default is honored at boot.
        m_defaultPeerSource = definition.Population.DefaultPeerSource;

        // The boot contact field: analytic is derived here; the field provider is compiled once (a bad-op world fails
        // LOUDLY at boot, which is the honest boot-time counterpart of the live apply-time rejection). A live rebuild
        // instead receives the server's pre-built field so a runtime edit never rebuilds it twice.
        CompileFixedTables(
            definition: definition,
            solids: null
        );

        // Resolve the definition's kit→entity assignment ONCE into every entry's fixed kit index.
        var assignmentRows = ResolveRows(
            assignment: definition.Assignment,
            resolve: ResolveKit
        );

        for (var index = 0; (index < Capacity); index++) {
            m_entries[index] = new Entry {
                Owner = this,
                Index = index,
                Lane = m_actionStateLane,
                KitIndex = SelectRow(
                index: index,
                assignment: definition.Assignment,
                rows: assignmentRows,
                rowCount: m_kits.Length
            ),
                Kind = ((index < LocalSeatCount)
                ? PopulationKind.LocalSeat
                : PopulationKind.NetworkPeer),
                Designations = NewDesignations(),
            };
            m_entries[index].Bind(notes: m_slotNotes);
        }

        // The look table resolves after the entries exist (it writes each entry's LookIndex).
        ResolveLookIndices(definition: definition);
        ResolveSelections(definition: definition);

        for (var index = LocalSeatCount; (index < Capacity); index++) {
            SeedSimulated(index: index);
        }

        // No boot census: the peer slice stays free until world.population raises it or an inhabitant joins;
        // m_simulatedCount stays 0.
    }

    // One entity-table entry. A mutable class; Kind and KitIndex are fixed at construction. SpawnYaw is the
    // index-seeded heading a fresh activation faces the new body toward. Body is the entry's own sim — null while
    // inactive, minted on activation (a session join for a seat, the census or an inhabitant join for a peer).
    [SectionOwner]
    private sealed class Entry {
        [NotSection(NotSectionKind.Binding)]
        public required WorldPopulation Owner { get; init; }
        // The arena slot lanes' roster is this flag, by construction rather than by convention at every caller:
        // occupying a slot admits its lane ordinal and births every register at its authored initial, and releasing
        // one clears what it answered, so the next occupant can never inherit what the last one left. Both halves
        // are idempotent, so a caller that also binds a body's lane (WorldPopulation.BuildBodyForKit, which must,
        // because a body restored from a capture writes its registers before it is marked active) costs nothing.
        [NotSection(NotSectionKind.Door)]
        public bool Active {
            get;
            set {
                if (field == value) {
                    return;
                }

                // A slot going inactive releases its body: the discontinuity door runs first, while the slot still
                // holds it, and the strike stage keeps the path it took this tick.
                if (field) {
                    if (Body is { } leaving) { Owner.NoteStrikeDeparture(body: leaving, index: Index); }
                    Owner.DisturbBody(index: Index);
                }

                field = value;

                if (value) {
                    Lane.Join(ordinal: Index);
                    Owner.NoteStrikeArrival(index: Index);
                } else {
                    Lane.Leave(ordinal: Index);
                }
                Owner.BodyEntryChanged(index: Index);
            }
        }
        [NotSection(NotSectionKind.Door)]
        public WorldBody? Body {
            get;
            set {
                if (ReferenceEquals(objA: field, objB: value)) { return; }
                // The outgoing body passes the discontinuity door while the slot still holds it, so the door wakes
                // what rests on it and forgets its contacts before the slot forgets the body.
                if (field is { } previous) {
                    if (Active) { Owner.NoteStrikeDeparture(body: previous, index: Index); }
                    Owner.DisturbBody(index: Index);
                    previous.BindPopulation(index: Index, population: null);
                }
                field = value;
                value?.BindPopulation(index: Index, population: Owner);
                if (value is not null) { Owner.NoteStrikeArrival(index: Index); }
                Owner.BodyEntryChanged(index: Index);
            }
        }
        [NotSection(NotSectionKind.Configuration)]
        public Vector3 BodyColor { get; set; }
        // The producer the body's source named in its kit's producer table, or null when the table holds none by that
        // name, kept beside the table and name it was looked up in (by reference): a derived cache StageProducer reads
        // instead of a lookup while neither changes.
        [NotSection(NotSectionKind.Derived)]
        public IReadOnlyDictionary<string, CompiledBodyProducer>? ProducerLookupTable;
        [NotSection(NotSectionKind.Derived)]
        public string? ProducerLookupName;
        [NotSection(NotSectionKind.Derived)]
        public CompiledBodyProducer? ProducerLookup;
        // The goal field this tick's kit plan resolved for the body's shared navigated producer (PrepareGoalField), the
        // only field its kit partition reads; derived scratch, never state.
        [NotSection(NotSectionKind.Scratch)]
        public Puck.Physics.Navigation.NavigationGoalField? PreparedGoalField;
        // The cell the plan located the body on for that field's read.
        [NotSection(NotSectionKind.Scratch)]
        public (int Domain, int Cell) PreparedGoalFrom;
        // The goal the plan located for that read, whose field it requested and resolves once every due body has asked
        // (ResolveGoalFields), or none.
        [NotSection(NotSectionKind.Scratch)]
        public (int Domain, int Cell, Puck.Physics.Navigation.NavigationCostProfile? Profile) PreparedGoal;
        // The goal whose field the plan last requested ahead for a body not due to steer (PrefetchGoalField).
        [NotSection(NotSectionKind.Scratch)]
        public FixedVector3? PrefetchedGoal;
        [NotSection(NotSectionKind.Binding)]
        public required int Index { get; init; }
        [NotSection(NotSectionKind.Binding)]
        public required WorldActionStateLane Lane { get; init; }
        [NotSection(NotSectionKind.Door)]
        public required WorldTargetDesignation[] Designations { get; set { field = value; Note(); } }
        // How the occupant was admitted: the one value a peer event and a checkpoint carry, so neither copies it field
        // by field. Its generation is bumped every time the slot turns active and never reset. RemoteHuman marks a
        // slot bound to a remote-admitted human connection (Server.WorldPeerHost's Hello door) rather than a census
        // stand-in, which SetSimulatedCount skips exactly like an inhabited one, so a world.population edit never
        // reassigns or deactivates a connected human's body. PlacementId is the placement row a peer inhabits (null for
        // a plain census peer or an empty slot): the back-reference the frame source and anchor resolver look up by,
        // set and cleared by ReconcileInhabitants. AuthorityTransferred marks an occupant that arrived from another
        // authority, which population edits never reseed. IdentityDomain, IdentitySubject and Trust are the verified
        // admission identity ReauthorizePeers re-authorizes against, cleared everywhere the installed
        // baseline is.
        [NotSection(NotSectionKind.Door)]
        public WorldAdmissionFacts Admission {
            get => m_admission.Read.Facts;
            set => m_admission.Write = (m_admission.Read with { Facts = value });
        }
        // The admission facts, the installed grant templates and the revoked keys, behind one record holder.
        private readonly VersionedRecord<EntryAdmissionHeld> m_admission;
        // Kind is fixed at construction (LocalSeat for slots 0..3, NetworkPeer thereafter) and never changes: an
        // inhabitant is a NetworkPeer distinguished by its PlacementId, not a kind flip.
        [NotSection(NotSectionKind.Binding)]
        public required PopulationKind Kind { get; init; }
        // Reassigned in place by Rebuild when the kit-assignment policy (or kit set) mutates; set at construction.
        [NotSection(NotSectionKind.Door)]
        public required byte KitIndex { get; set { field = value; Note(); } }
        // The resolved LOOK row index (PRESENTATION-ONLY; carried out on the snapshot). Reassigned by ResolveLookIndices
        // on construction and on every Rebuild.
        [NotSection(NotSectionKind.Derived)]
        public ushort LookIndex { get; set; }

        // The kit and look rows this body's own cell of an assignment selector picks, or -1 where none does. They
        // outrank KitIndex/LookIndex and the seat kit, and are derived from state (ResolveSelections). An inactive
        // entry selects nothing, so Retire clears both: a checkpoint captures only active entries, and a selection
        // left on a retired slot would make the next ResolveSelections move (and bump the revision) on a restored
        // authority where the recorded one did not.
        [NotSection(NotSectionKind.Door)]
        public int SelectedKit { get; set { field = value; Note(); } } = -1;
        [NotSection(NotSectionKind.Derived)]
        public int SelectedLook { get; set; } = -1;
        // The attachment cases this body's look composes it with, one a choice of the look, read from its registers
        // where its selections are (SelectBody) and carried out on the snapshot; empty for a look with no choices.
        [NotSection(NotSectionKind.Derived)]
        public short[] Wears { get; set; } = [];

        // Empties the slot: no body, no occupant, no park, no placement and no selection. A remote human's admission
        // (grant templates, revoked keys, identity and trust) is cleared with it when clearAdmission says so; a local
        // seat's identity outlives its body. Every retirement goes through here, so a field added to what an
        // occupied slot holds is cleared in one place.
        public void Retire(bool clearAdmission) {
            Body = null;
            Active = false;
            Parked = false;
            ParkedUntilTick = null;
            ParkStands = false;
            ParkedGrants = [];
            SelectedKit = -1;
            SelectedLook = -1;
            Wears = [];
            // The generation, turn and tier outlive the occupant.
            Admission = (clearAdmission
                ? (Admission with { AuthorityTransferred = false, ArrivalPlaced = false, PlacementId = null, RemoteHuman = false, IdentityDomain = string.Empty, IdentitySubject = string.Empty, Trust = null })
                : (Admission with { AuthorityTransferred = false, ArrivalPlaced = false, PlacementId = null }));
            if (!clearAdmission) { return; }
            AdmissionInstalledGrantTemplates = [];
            ClearAdmissionRevokedKeys();
        }

        // The stable cross-authority incarnation/epoch and the local generation whose occupant owns it. The stamp
        // makes ordinary slot reuse invalidate stale mobility without comparing the foreign origin generation.
        [NotSection(NotSectionKind.Door)]
        public WorldMobilityIdentity? Mobility { get; set { field = value; Note(); } }
        [NotSection(NotSectionKind.Door)]
        public int MobilityGeneration { get; set { field = value; Note(); } }
        // Whether this generation's occupant was spawned as an owned traveller (an inhabitant of a placement whose role
        // this authority holds the title of): the incarnation minted for it carries the title mark. Fixed when the
        // occupant spawns, so an install that later removes the role never changes the identity its title names.
        [NotSection(NotSectionKind.Door)]
        public bool Titled { get; set { field = value; Note(); } }
        // PARK-WITH-GRACE: set by DeactivateSeat/ApplyPeerDisconnected instead of tearing the entry down immediately.
        // While Parked, Active (and, for a peer, Admission.RemoteHuman) STAY true
        // and Body stays retained (pose/state intact, still in the sim/collider set) — a disconnected body reads
        // IsHumanOccupied exactly as an occupied one does (the owner's occupancy ruling: parked stays targetable,
        // CC continues offline). Cleared by TryResumeParkedSeat on a matching re-Join, or by ReclaimExpiredParks
        // once ParkedUntilTick passes with no reconnect — see both their own remarks.
        [NotSection(NotSectionKind.Door)]
        public bool Parked { get; set { field = value; Note(); } }
        // The tick AT OR AFTER which ReclaimExpiredParks tears this entry down — the SAME "DeadlineTick" shape
        // OwnershipEscrow already uses for its own tick-driven sweep. Meaningless while !Parked. NULL means parked
        // FOREVER (a positive reconnect grace compiled at simulation.rateHz 0 has no tick mapping — see
        // CompiledTickDuration): deliberately NOT a numeric sentinel (e.g. long.MaxValue). This field is stamped by
        // `unchecked((long)tick + grace)` and read by subtraction in ParkedRemainingTicks, so a sentinel large
        // enough to mean "forever" would be exactly the value most likely to wrap under that addition, or to
        // silently produce a plausible-but-wrong remaining count under that subtraction. A nullable never
        // participates in that arithmetic at all — the NEVER case is assigned directly, with no addition performed,
        // and every reader must unwrap it explicitly before doing arithmetic.
        [NotSection(NotSectionKind.Door)]
        public long? ParkedUntilTick { get; set { field = value; Note(); } }
        // Whether this park's grace already ran out and bodies.reconnect's expiry left the body standing (Stand, or
        // Arrival once it moved): ParkedUntilTick stays null and no sweep re-stamps it, unlike a park whose null deadline
        // is a rate-0 world's never. Cleared with the park.
        [NotSection(NotSectionKind.Door)]
        public bool ParkStands { get; set { field = value; Note(); } }
        // The rows this parked generation held when it disconnected, kept as templates over its own index when
        // bodies.reconnect resumes Grants, and granted again when it resumes. Empty under every other policy.
        [NotSection(NotSectionKind.Door)]
        public IReadOnlyList<WorldAdmissionGrant> ParkedGrants { get; set { field = value; Note(); } } = [];
        [NotSection(NotSectionKind.Diagnostic)]
        public PressOutcome PressOutcome { get; set; }
        [NotSection(NotSectionKind.Door)]
        public FixedVector3 SpawnPosition { get; set { field = value; Note(); } }
        [NotSection(NotSectionKind.Door)]
        public FixedQ4816 SpawnYaw { get; set { field = value; Note(); } }
        [NotSection(NotSectionKind.Diagnostic)]
        public StopOutcome StopOutcome { get; set; }

        // Admission templates that ACTUALLY reached the live table for THIS connection (empty for a plain census/
        // inhabitant activation, which never carries a verified remote identity). Updated after initial admission
        // and every re-authorization from successful grant-door outcomes only; an authored-but-rejected row
        // is not a revocation candidate. Read back only by WorldGrants' re-authorization (PeerAdmissionRemovals and
        // ReauthorizePeers) when an admission change or a reset re-decides the peer. Cleared alongside Admission.RemoteHuman on every teardown path.
        // The held array is boxed once per array the holder holds, not once per read: a fold's view reads it on every
        // fold of the slot.
        public IReadOnlyList<WorldAdmissionGrant> AdmissionInstalledGrantTemplates {
            get {
                var templates = m_admission.Read.GrantTemplates;

                if ((m_templatesView is not System.Collections.Immutable.ImmutableArray<WorldAdmissionGrant> held) || (held != templates)) {
                    m_templatesView = templates;
                }
                return m_templatesView;
            }
            set => m_admission.Write = (m_admission.Read with { GrantTemplates = [.. value] });
        }
        [NotSection(NotSectionKind.Derived)]
        private IReadOnlyList<WorldAdmissionGrant>? m_templatesView;
        // Explicit runtime revocations inferred at each rebuild from baseline templates absent in the live table.
        // Kept separately from the moving installed-row baseline so temporarily removing/re-adding a policy row does not
        // forget a revocation, and cleared when a later live snapshot shows the row was explicitly granted back. Held
        // as an immutable array behind the admission holder; read as a set rebuilt when the holder moves.
        public IReadOnlySet<(WorldCapability Capability, GrantSubject Subject)> AdmissionRevokedKeys {
            get {
                if ((m_revokedView is null) || (m_revokedViewVersion != m_admission.Version)) {
                    m_revokedView = [.. m_admission.Read.RevokedKeys.Select(selector: static key => (key.Capability, key.Subject))];
                    m_revokedViewVersion = m_admission.Version;
                }
                return m_revokedView;
            }
        }
        [NotSection(NotSectionKind.Derived)]
        private HashSet<(WorldCapability Capability, GrantSubject Subject)>? m_revokedView;
        [NotSection(NotSectionKind.Derived)]
        private ulong m_revokedViewVersion;
        public void SetAdmissionRevokedKeys(IEnumerable<(WorldCapability Capability, GrantSubject Subject)> keys) =>
            m_admission.Write = (m_admission.Read with { RevokedKeys = [.. keys.Select(selector: static key => new EntryRevokedGrant(Capability: key.Capability, Subject: key.Subject))] });
        public bool AddAdmissionRevokedKey((WorldCapability Capability, GrantSubject Subject) key) {
            if (AdmissionRevokedKeys.Contains(item: key)) { return false; }
            m_admission.Write = (m_admission.Read with { RevokedKeys = m_admission.Read.RevokedKeys.Add(item: new EntryRevokedGrant(Capability: key.Capability, Subject: key.Subject)) });
            return true;
        }
        public bool RemoveAdmissionRevokedKey((WorldCapability Capability, GrantSubject Subject) key) {
            if (!AdmissionRevokedKeys.Contains(item: key)) { return false; }
            m_admission.Write = (m_admission.Read with { RevokedKeys = m_admission.Read.RevokedKeys.Remove(item: new EntryRevokedGrant(Capability: key.Capability, Subject: key.Subject)) });
            return true;
        }
        public void ClearAdmissionRevokedKeys() {
            if (!m_admission.Read.RevokedKeys.IsEmpty) { m_admission.Write = (m_admission.Read with { RevokedKeys = [] }); }
        }

        [NotSection(NotSectionKind.Diagnostic)]
        public string DesignationRefusal { get; set; } = string.Empty;
        // The most recent body.motion refusal reason (empty on the last switch's success) — the synchronous
        // submitter's read-back so an honest immediate echo never has to guess the outcome.
        [NotSection(NotSectionKind.Diagnostic)]
        public string MotionRefusal { get; set; } = string.Empty;
        // The most recent body.stop refusal reason (empty on success) and outcome (released/cleared counts) —
        // ALWAYS written together (see NoteStopOutcome/NoteStopRefusal) so the pair can never desync into a
        // refusal note pointing at stale success counts or vice versa.
        [NotSection(NotSectionKind.Diagnostic)]
        public string StopRefusal { get; set; } = string.Empty;
        // The most recent body.press refusal reason (empty on success — timed or untimed alike, they share this
        // one slot) and the timed path's outcome (effective hold + which cap decided it) — ALWAYS written together,
        // the same pairing discipline as StopRefusal/StopOutcome above.
        [NotSection(NotSectionKind.Diagnostic)]
        public string PressRefusal { get; set; } = string.Empty;
        [NotSection(NotSectionKind.Door)]
        public BodyNavigationState NavigationState { get; }

        // The slot's own state, behind Puck.State holders on a binding of the slot's own, as a body's sections are: the
        // occupant's producer (a record holder: it names its producer), its cadences and steering, its route and its
        // admission. Each write moves its holder's version and notes the slot. A body's step never puts these back (its
        // restore point is the body's binding), so they keep what the producer wrote. A slot nothing noted since its
        // last fold is folded from its cached digest.
        [NotSection(NotSectionKind.Binding)]
        private readonly SlotBinding m_binding = new();
        private readonly VersionedRecord<BodyProducerState> m_producer;
        private readonly Versioned<BodyAutonomyState> m_autonomy;
        // The compiled producer the flock perception last ran under: derived from the kit's producer table and the
        // active producer's name, restored with the checkpoint's kit and producer names, never simulation state.
        [NotSection(NotSectionKind.Derived)]
        public CompiledBodyProducer? FlockBinding;

        public Entry() {
            m_producer = new VersionedRecord<BodyProducerState>(binding: m_binding, value: BodyProducerState.Fresh);
            m_autonomy = new Versioned<BodyAutonomyState>(binding: m_binding);
            m_admission = new VersionedRecord<EntryAdmissionHeld>(binding: m_binding, value: EntryAdmissionHeld.Empty);
            NavigationState = new(binding: m_binding);
        }

        public ref readonly BodyProducerState Producer => ref m_producer.Read;
        public ref BodyProducerState ProducerEdit => ref m_producer.Write;
        public ref readonly BodyAutonomyState Autonomy => ref m_autonomy.Read;
        public ref BodyAutonomyState AutonomyEdit => ref m_autonomy.Write;

        // Binds the slot's state to the population's notes: a write to it notes the slot, as a body's holders do.
        public void Bind(SlotNotes notes) => m_binding.Bind(notes: notes, slot: Index);
        // Notes the slot for a write to its state that no holder door saw (an admission or designation change).
        public void Note() => m_binding.NoteWritten();
    }
}
