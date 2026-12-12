using Puck.Maths;
using Puck.World.Protocol;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.Physics.Motion;

namespace Puck.World.Server;


/// <summary>
/// One authoritative entity body: a full 6DOF pose (a free position and a <see cref="System.Numerics.Quaternion"/>
/// attitude) advanced from a single merged <see cref="PlayerIntent"/> every host-owned fixed simulation step under its
/// its compiled fixed-phase body motion program. A scripted tape of
/// timed segments (a <c>body.fly</c> command) takes precedence while a segment is live; with the
/// tape empty the per-tick submitted intent drives instead (a seat's device image or an authored producer,
/// via <see cref="SubmitIntent"/>). Replaying the same tape reproduces the same run. Every entity in the server's table
/// owns its own <see cref="WorldBody"/>; a driver (client, AI, replay, console) may only produce the intent — poses
/// flow out of <see cref="Advance"/> into the tick snapshot, never in.
/// </summary>
/// <remarks>
/// <para>
/// Authoritative pose, velocity, timers, tuning, and intent are fixed-point. Floating-point values exist only at
/// authored-data, console, and presentation boundaries and never feed back from rendering into simulation.
/// </para>
/// <para>
/// Single-threaded: every mutator runs while the server drains its queues at the step boundary, and
/// <see cref="Advance"/> runs immediately after — both on the launcher's window-pump thread, in sequence. So no lock
/// guards this state.
/// </para>
/// </remarks>
[SectionOwner]
public sealed partial class WorldBody {
    // The channel-vector ceiling every per-ordinal action-track array is sized to (see ChannelLimits). A binding
    // exists only at the ordinals a kit's Actions map resolves; every other ordinal's entry stays null/zero and is
    // never touched by ProcessLaneActions, so a role ordinal is naturally always inert here.
    private const int ActionLaneCount = ChannelLimits.MaxChannels;
    private const long EngineTicksPerSecond = ((long)FixedTickConversion.TicksPerSecond);

    /// <summary>The most scripted segments one body's tape queues: a resource backstop, not an authoring limit. A tape
    /// holds segments queued one per command (<c>body.run</c>, <c>body.fly</c>) and drains as they expire, so authored
    /// play keeps a handful queued; this bounds only a runaway rule that queues a segment every tick, so one body's memory,
    /// and the transfer and checkpoint that carry its tape, cannot grow without bound. A segment queued while the tape is
    /// full is refused by name (<see cref="EnqueueRun(PlayerIntent, float, Puck.Commands.Principal)"/>). A power of two, so the ring's
    /// doublings land on it exactly.</summary>
    public const int MaxTapeSegments = (1 << 16);

    /// <summary>The engine backstop for a timed channel press, in seconds. A grant row may narrow it; a held live
    /// key/button has no timer.</summary>
    public const float MaxActionHoldSeconds = 60f;
    [NotSection(NotSectionKind.Derived)]
    private CompiledBodyMotionProgram m_bodyMotionProgram;
    [NotSection(NotSectionKind.Derived)]
    private bool m_usesLocalAttitude;
    [NotSection(NotSectionKind.Derived)]
    private bool m_usesLocalTargetVelocity;
    // The construction-validated program table and the program this body executes.
    [NotSection(NotSectionKind.Configuration)]
    private IReadOnlyDictionary<string, CompiledBodyMotionProgram> m_bodyMotionPrograms;
    // The input images that arrive and their routing, behind their write door (InputImages reads, InputImagesEdit
    // writes). Submitted and Producer are the two one-tick images below the tape, consumed by the next Advance so a
    // missed producer tick can never leave a stale entity moving: the submitted image is the live stream (a seat's
    // device image or a remote client's submission), admitted unless the source is Idle; the producer image is the
    // server-side producer's output, used only when no submission arrived and the source names it. Held is the
    // per-tick live-held device image the client submits (only composition ordinals are meaningful there: a button
    // down until its release edge; one-tick, republished each submission). TransferHeld is the last admitted fold a
    // full body restore retains until the next input publication, neutral included; a cross-authority arrival clears
    // it and starts a new input episode. Source is the intent-source axis (Live by default; a peer takes the
    // population's stored default at activation), set by body.control and the peer sweep; see IntentSource for the
    // merge rule it selects. Engaged is the screen-engagement route latch (disengaged by default), set by
    // body.engage/disengage: while engaged the resolved intent is diverted to the bound screen's machine instead of
    // the avatar, and Advance holds the avatar idle (no pose integration). Engagement is orthogonal to the source:
    // it decides where the intent goes, the source decides what fills it. The source can name a producer, so the
    // section is a record whose holder compares by value.
    private readonly VersionedRecord<BodyInputImagesSection> m_inputImages;
    // What the last advance resolved, behind its write door (InputReadbacks reads, InputReadbacksEdit writes): the
    // intent an engaged body diverts; body.channels' post-fold read-back, which is the held overlay NextIntent
    // admitted, the result after composing it with the resolved movement tier and that result's scalar projection,
    // written on the join path and retained after the one-tick input images clear; and the relative input's
    // fractions below scalar precision. Rules and a targeted impulse read the composed and scalar images.
    private readonly Versioned<BodyInputReadbacksSection> m_inputReadbacks;

    private ref readonly BodyInputImagesSection InputImages => ref m_inputImages.Read;
    private ref BodyInputImagesSection InputImagesEdit => ref m_inputImages.Write;
    private ref readonly BodyInputReadbacksSection InputReadbacks => ref m_inputReadbacks.Read;
    private ref BodyInputReadbacksSection InputReadbacksEdit => ref m_inputReadbacks.Write;
    [NotSection(NotSectionKind.Configuration)]
    private FixedWorldCollider? m_collider;
    // The kit's rigid-dynamics facet, or null for a locomotion kit — see WorldBody.Rigid.cs. Non-null routes Advance
    // through the population's rigid solve instead of the grounded/free motion program entirely.
    [NotSection(NotSectionKind.Configuration)]
    private FixedWorldRigid? m_rigid;
    // The kit's carry facet, or null for a kit that can never pick up a rigid body — see WorldBody.Carry.cs.
    [NotSection(NotSectionKind.Configuration)]
    private FixedWorldCarry? m_carry;
    // The kit's inertial mass at scale one: what a locomotion body weighs held by a carrier.
    [NotSection(NotSectionKind.Configuration)]
    private FixedQ4816 m_inertialMass;
    // The kit's tether facet, or null for a kit that carries no rope — see WorldBody.Tether.cs. Null makes
    // body.attach/body.detach/body.reel refuse by name; the runtime attach state is m_tether itself.
    [NotSection(NotSectionKind.Configuration)]
    private FixedWorldTether? m_tetherFacet;

    // The world contact field this body solves its swept grounded position against (null before a population assigns
    // the document-derived field) and the body's own capsule volume (null = a volumeless kit, never solved).
    /// <summary>The authored maximum downward snap, scaled with the body.</summary>
    private FixedQ4816 GroundSnap => (m_tuning.GroundSnap * MotionFactor(m_tuning.Factors.Reach));
    // How far below an edge the ground under the body's axis may lie for it to stand level on the edge
    // (FixedStepUp.TryFoot): the most it steps up or snaps down.
    private FixedQ4816 FootReach => FixedQ4816.Max(x: StepHeight, y: GroundSnap);
    // The half-angle rate SteerUp's rotor and its within-budget test both want, so accumulating it directly spares a
    // per-tick halving — see WorldBody.Step's SteerUp. Kit-authored (WorldMotion.UpTurn); see FixedUpTurnRates.
    private FixedQ4816 FieldUpTurnHalfRate => m_tuning.UpTurn.Field;
    // Whether a solved field of this magnitude gives the body an up, by the kit's authored floor
    // (WorldUpTurnRates.MinField): the one test the up steering, the hold cones, the ground test and the weightless
    // fact share, so none disagrees about whether a field names a direction.
    private bool FieldOrients(FixedQ4816 magnitude) => m_tuning.UpTurn.Orients(magnitude: magnitude);

    private FixedQ4816 ContactUpTurnHalfRate => m_tuning.UpTurn.Contact;

    [NotSection(NotSectionKind.Configuration)]
    private IContactField? m_contactField;

    // The population's live gravity field and this body's index into it, refreshed per Advance.
    [NotSection(NotSectionKind.Binding)]
    private int m_entityIndex = -1;

    [NotSection(NotSectionKind.Configuration)]
    private WorldGravityField? m_gravityField;

    // The last grounded Advance's standing witness for the world.contacts read-back.
    [NotSection(NotSectionKind.Diagnostic)]
    private int m_lastContactCount;
    [NotSection(NotSectionKind.Configuration)]
    private FixedQ4816 m_maxSmoothError;
    // world.contacts' obstruction witness — LATCHED, not a raw per-tick read (see UpdateObstructionWitness): the
    // last non-walkable push's normal, held across ticks while the body stays actively driven and hasn't moved
    // since, so a solver tick that happens not to re-register the push (fully depenetrated already, or a query
    // sitting exactly on a quantization boundary) can never flicker the witness back to "none" mid-obstruction.
    // Zero when nothing obstructs the body. Read-back only, exactly like m_lastContactCount above.
    [NotSection(NotSectionKind.Diagnostic)]
    private FixedVector3 m_obstructionWitness;
    // How many more ENGINE ticks (FixedTickConversion.TicksPerSecond = 50400/s — the stepTicks unit every Advance
    // call decrements this by, NOT the 240Hz simulation-step counter world.wait/console echoes count in; one fixed
    // simulation step is 210 of these) an un-refreshed latch survives a solver pass that reports no push at all — a
    // grace window absorbing ordinary
    // query noise near a surface (a gradient/quantization boundary the SDF field provider can land exactly on, or —
    // measured empirically driving a body into a world's boundary wall — a body settled into a wall/ground corner
    // under SmoothUnionContact blending, which can drift in and out of the walkable classification for many
    // consecutive simulation steps while genuinely never clearing) so that noise can never flicker the witness.
    // Reset to the full window every time a fresh push actually lands.
    [NotSection(NotSectionKind.Diagnostic)]
    private ulong m_obstructionWitnessGraceTicks;
    // The body position when m_obstructionWitness was last (re)latched — the reference point the "has it actually
    // moved clear" displacement check measures from.
    [NotSection(NotSectionKind.Diagnostic)]
    private FixedVector3 m_obstructionWitnessPosition;
    [NotSection(NotSectionKind.Configuration)]
    private RoleChannelOrdinals m_roleOrdinals;

    // The compiled locomotion feel. A seated player reads its live
    // profile's move/turn speed instead (that is what makes identity.motion real-time); a profileless stand-in falls back
    // to the tuning's speeds. Swapped in place by
    // RecompileKit when the body's kit row is retuned live (pose survives; only the compiled feel changes).
    [NotSection(NotSectionKind.Configuration)]
    private FixedMotionTuning m_tuning;
    // Sampled fresh every tick, before this body's own Advance, from the population's field lattice at this body's
    // coupled cell — never captured/restored (see WorldBody.Transfer.cs's own remarks): a pure function of this
    // body's position and the live lattice, re-derived identically the very next tick regardless of any teleport.
    // A point and the lattice's own frame normal (world +Y — the lattice carries no rotation of its own); the medium
    // hold's law projects displacement along the BODY's own resolved gravity-up, not this normal, so a tilted gravity
    // area's medium still measures depth correctly.
    [NotSection(NotSectionKind.Configuration)]
    private FixedFieldSurface? m_mediumSurface;

    [NotSection(NotSectionKind.Configuration)]
    private FixedQ4816 m_travelMultiplier = FixedQ4816.One;

    /// <summary>Installs the current region resistance, derived afresh before each motion step.</summary>
    public void SetTravelResistance(FixedQ4816 resistance) => m_travelMultiplier = (FixedQ4816.One / (FixedQ4816.One + FixedQ4816.Max(x: FixedQ4816.Zero, y: resistance)));
    private static readonly FixedQ4816 MaxActionHoldSecondsFixed = FixedQ4816.FromInteger(value: 60L);
    private static readonly FixedQ4816 NegativeOne = -FixedQ4816.One;

    // Kit-authored (WorldTurn.MaxPitch); see FixedTurn.
    private FixedQ4816 MaxDrivePitch => m_tuning.Turn.MaxPitch;

    // Every section of the body's continuation lives behind its holder, the section's one store: the first accessor
    // reads, the second (…Edit) moves the section's version and notes the body's slot, and nothing else reaches the
    // section. A write-side reference is used within one statement or handed to one call (DOOR005).
    //
    // The scripted tape: a FIFO of timed segments. While one is live it overrides the keys; a segment is consumed one
    // host tick at a time (one segment drives each Advance) and dropped once its time runs out. The table changes only
    // when a segment is enqueued, dequeued or first consumed; a tick moves the front's spent ticks alone.
    private readonly VersionedRecord<BodyTapeSection> m_tapeSection;
    // The action track's per-channel state and the lanes' latches.
    private readonly Versioned<BodyActionSection> m_action;
    // Where the body is and how it stands.
    private readonly Versioned<BodyPoseSection> m_pose;
    // How the body moves: velocities, integrators, followers, hold, tether, carry and medium state.
    private readonly VersionedRecord<BodyMotionSection> m_motion;
    // The counts and frames that tick or settle while the body idles.
    private readonly Versioned<BodyClocksSection> m_clocks;
    // The motion program by name and the pending adjacency segment.
    private readonly VersionedRecord<BodyProgramSection> m_programSection;
    // The configuration the contact phase and the facts read: not continuation, kept behind a holder so a view derived
    // from it is derived again only when it moves.
    private readonly Versioned<BodyContactConfiguration> m_configuration;

    private ref readonly BodyActionSection Action => ref m_action.Read;
    private ref BodyActionSection ActionEdit => ref m_action.Write;
    private ref readonly BodyPoseSection PoseSection => ref m_pose.Read;
    private ref BodyPoseSection PoseEdit => ref m_pose.Write;
    private ref readonly BodyMotionSection Motion => ref m_motion.Read;
    private ref BodyMotionSection MotionEdit => ref m_motion.Write;
    private ref readonly BodyClocksSection Clocks => ref m_clocks.Read;
    /// <summary>Gets the body's clocks section for reading: what the population's fold reads beside a slot's digest.</summary>
    internal ref readonly BodyClocksSection ClocksImage => ref m_clocks.Read;
    private ref BodyClocksSection ClocksEdit => ref m_clocks.Write;
    private ref readonly BodyProgramSection Program => ref m_programSection.Read;
    private ref BodyProgramSection ProgramEdit => ref m_programSection.Write;
    private ref readonly BodyTapeSection Tape => ref m_tapeSection.Read;
    private ref BodyTapeSection TapeEdit => ref m_tapeSection.Write;
    private ref readonly BodyContactConfiguration Configuration => ref m_configuration.Read;
    private ref BodyContactConfiguration ConfigurationEdit => ref m_configuration.Write;
    // The shaping table's shared recency clocks — one per Recently gate across the whole table (allocated to match the
    // compiled tuning's RecencySlots), refreshed while the fact holds and decaying otherwise. Reset by a teleport and a
    // recompile (the clocks are bound to the OLD table shape).
    private readonly VersionedArray<ulong> m_motionRecency;

    // Kit-authored (WorldMotion.Obstruction); see FixedObstructionLatch.
    private FixedQ4816 ObstructionLatchDisplacementSquared => m_tuning.Obstruction.DisplacementSquared;
    private FixedQ4816 ObstructionLatchIdleThreshold => m_tuning.Obstruction.IdleThreshold;
    private ulong ObstructionLatchGraceTicks => m_tuning.Obstruction.GraceTicks;

    // The per-channel action runtime: the compiled binding (null = unbound), its press latch and fact-edge memory (in
    // the Action section), and one recency clock per Recently-predicate instance. Named counters and timers live in the kit-wide action-state register file below.
    // A role ordinal never has a binding, so it is naturally inert here.
    [NotSection(NotSectionKind.Configuration)]
    private readonly CompiledActionSpec?[] m_laneBindings = new CompiledActionSpec?[ActionLaneCount];
    // The lanes' Recently-gate clocks behind their write door, every lane's in lane order: a lane's clocks start at
    // m_laneRecencyStart[lane] and number its binding's recency facts. The layout is configuration, laid whenever the
    // bindings are set (LayoutLaneRecency).
    private readonly VersionedArray<ulong> m_laneRecency;
    [NotSection(NotSectionKind.Derived)]
    private readonly int[] m_laneRecencyStart = new int[(ActionLaneCount + 1)];
    [NotSection(NotSectionKind.Scratch)]
    private ulong[] m_laneRecencyScratch = [];
    [NotSection(NotSectionKind.Configuration)]
    private CompiledActionStateSlot[] m_actionStateDefinitions = [];

    // Named counters and timers are stored in the arena's slot lanes, addressed by this body's own entity index —
    // the body holds the address, never the values.
    [NotSection(NotSectionKind.Binding)]
    private WorldActionStateLane? m_stateLane;

    [NotSection(NotSectionKind.Binding)]
    private int m_stateOrdinal = -1;
    [NotSection(NotSectionKind.Diagnostic)]
    private long[] m_actionStateRequested = [];
    [NotSection(NotSectionKind.Diagnostic)]
    private string[] m_actionStateLastWriter = [];
    [NotSection(NotSectionKind.Diagnostic)]
    private string[] m_actionStateLastReason = [];
    // The durable register writes staged for the profile, one row per register, behind their write door.
    private readonly VersionedArray<WorldRegisterWriteImage> m_registerWrites;
    // The incoming durable write staged for a tick, one row per register, behind its write door. A row names its
    // writer, so the table is immutable and a write replaces it.
    private readonly VersionedRecord<BodyDurableInputSection> m_durableInput;
    // The world's declared binary crossing threshold per ordinal, bound or not — resolved once from the world's
    // channel table at construction/recompile; the engage-channel probe and the previous-bit image read unbound
    // ordinals too.
    [NotSection(NotSectionKind.Configuration)]
    private readonly FixedQ4816[] m_channelThresholds = new FixedQ4816[ActionLaneCount];


    // The declared shape per ordinal — EVERY ordinal, not just bound ones: the
    // held-image overlay below composes a channel whether or not a kit binds an action to it. Resolved once from the
    // world's channel table at construction/recompile; an unpopulated slot defaults to Bipolar (ChannelShape's zero
    // value), the same fallback WorldServer uses for an undeclared ordinal.
    [NotSection(NotSectionKind.Configuration)]
    private readonly ChannelShape[] m_channelShapes = new ChannelShape[ActionLaneCount];
    [NotSection(NotSectionKind.Configuration)]
    private readonly bool[] m_roleChannels = new bool[ActionLaneCount];
    // How this tick's pose change should be presented — the snapshot's per-entity continuity hint. Hard teleports
    // (Warp/Face/Pose/SetBodyMotionProgram, and an over-ceiling Reconcile) write Teleport; a smoothed Reconcile writes Correction.
    // Last write wins within a tick; TakeContinuity consumes it at snapshot emit.
    [NotSection(NotSectionKind.Scratch)]
    private EntityContinuity m_continuity = EntityContinuity.Continuous;

    /// <summary>Initializes a new instance of the <see cref="WorldBody"/> class under a compiled locomotion tuning,
    /// its kit's per-channel action bindings, and its kit's body motion program. A <see langword="null"/> binding
    /// leaves that ordinal inert.</summary>
    /// <param name="tuning">The compiled locomotion tuning to integrate under (<see cref="FixedWorldKit.Tuning"/>).</param>
    /// <param name="program">The kit's compiled body motion program.</param>
    /// <param name="programs">The world's compiled body motion program table.</param>
    /// <param name="actions">The kit's compiled per-ordinal action bindings (<see cref="ChannelLimits.MaxChannels"/> slots).</param>
    /// <param name="actionThresholds">The kit's per-ordinal binary crossing thresholds, parallel to <paramref name="actions"/>.</param>
    /// <param name="actionShapes">The world's per-ordinal declared channel shapes (every ordinal, not just bound ones).</param>
    /// <param name="roleMask">The world's compiled per-ordinal role predicate.</param>
    /// <param name="roleOrdinals">The kit's resolved engine motion role ordinals.</param>
    /// <param name="actionState">The kit's compiled named action-state register file.</param>
    /// <param name="collider">The kit's compiled body volume, or <see langword="null"/> for a volumeless kit.</param>
    /// <param name="maxSmoothError">The compiled world-distance correction smoothing threshold.</param>
    /// <param name="holds">The kit's compiled ordered hold list (<see cref="FixedWorldKit.Holds"/>), or
    /// <see langword="null"/> for a kit authoring none.</param>
    /// <param name="rigid">The kit's compiled rigid-dynamics facet (<see cref="FixedWorldKit.Rigid"/>), or
    /// <see langword="null"/> for a locomotion kit.</param>
    /// <param name="carry">The kit's compiled carry facet (<see cref="FixedWorldKit.Carry"/>), or
    /// <see langword="null"/> for a kit that can never pick up a rigid body.</param>
    /// <param name="channels">The compiled typed input table.</param>
    /// <param name="tether">The kit's compiled tether facet (<see cref="FixedWorldKit.Tether"/>), or
    /// <see langword="null"/> for a kit that carries no rope.</param>
    /// <param name="inertialMass">The kit's compiled inertial mass at scale one (<see cref="FixedWorldKit.InertialMass"/>):
    /// what a locomotion body weighs held by a carrier.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> or <paramref name="programs"/> is <see langword="null"/>.</exception>
    public WorldBody(FixedMotionTuning tuning, CompiledBodyMotionProgram program, IReadOnlyDictionary<string, CompiledBodyMotionProgram> programs, FixedQ4816 maxSmoothError, FixedQ4816 inertialMass, CompiledActionSpec?[]? actions = null, FixedQ4816[]? actionThresholds = null, ChannelShape[]? actionShapes = null, bool[]? roleMask = null, RoleChannelOrdinals roleOrdinals = default, CompiledActionStateSlot[]? actionState = null, FixedWorldCollider? collider = null, FixedBodyHoldList? holds = null, FixedWorldRigid? rigid = null, FixedWorldCarry? carry = null, FixedWorldTether? tether = null, WorldChannelTable? channels = null) {
        // One binding for every holder of this body: a write to any of them notes the body's slot once.
        var slot = new SlotBinding();

        m_pose = new Versioned<BodyPoseSection>(binding: slot, value: BodyPoseSection.Initial);
        m_motion = new VersionedRecord<BodyMotionSection>(binding: slot, value: BodyMotionSection.Initial);
        m_clocks = new Versioned<BodyClocksSection>(binding: slot, value: BodyClocksSection.Initial);
        m_programSection = new VersionedRecord<BodyProgramSection>(binding: slot, value: BodyProgramSection.Initial);
        m_tapeSection = new VersionedRecord<BodyTapeSection>(binding: slot, value: BodyTapeSection.Empty);
        m_motionRecency = new VersionedArray<ulong>(binding: slot);
        // The contacts are the population's to write, between steps: they note the same slot through a binding of
        // their own, which no step's restore point puts back.
        m_contacts = new VersionedArray<WorldRigidContactSlot>(binding: new SlotBinding());
        m_configuration = new Versioned<BodyContactConfiguration>(binding: slot, value: BodyContactConfiguration.Initial);
        m_action = new Versioned<BodyActionSection>(binding: slot);
        m_inputImages = new VersionedRecord<BodyInputImagesSection>(binding: slot);
        m_inputReadbacks = new Versioned<BodyInputReadbacksSection>(binding: slot);
        m_laneRecency = new VersionedArray<ulong>(binding: slot);
        m_registerWrites = new VersionedArray<WorldRegisterWriteImage>(binding: slot);
        m_durableInput = new VersionedRecord<BodyDurableInputSection>(binding: slot, value: BodyDurableInputSection.Empty(registers: 0));
        m_scriptActors = new VersionedRecord<BodyScriptActorsSection>(binding: slot, value: BodyScriptActorsSection.Empty);
        SetTuning(
            holds: holds,
            tuning: tuning
        );
        m_bodyMotionProgram = (program ?? throw new ArgumentNullException(paramName: nameof(program)));
        CacheProgramTraits(program: m_bodyMotionProgram);
        m_bodyMotionPrograms = (programs ?? throw new ArgumentNullException(paramName: nameof(programs)));
        SetChannelTable(channels: channels);
        CopyChannelBindings(
            actionShapes: actionShapes,
            actionThresholds: actionThresholds,
            actions: actions,
            roleMask: roleMask
        );
        m_roleOrdinals = roleOrdinals;
        CompileActionState(state: actionState);
        m_collider = collider;
        MotionEdit.Grounded = CanBeGrounded;
        RescaleColliderVolumes();
        m_rigid = rigid;
        m_carry = carry;
        m_inertialMass = inertialMass;
        m_tetherFacet = tether;
        MarkKitLocalStale();
        m_maxSmoothError = maxSmoothError;

        LayoutLaneRecency(sources: default);

        if (m_tuning.RecencySlots > 0) {
            _ = m_motionRecency.Resize(count: m_tuning.RecencySlots);
        }
    }
}
