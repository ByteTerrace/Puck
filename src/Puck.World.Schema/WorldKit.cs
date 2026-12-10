using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>One locomotion kit — a world-definition row naming a way of moving: the body motion program it runs under,
/// the motion tuning its
/// bodies compile, its producer arguments, and its action-lane bindings. Every game-flavored movement noun is a
/// row of this data, never an engine enum; the census echo prints these names. <see cref="Name"/> is the kit's
/// kebab-case name (the census echo token); <see cref="BodyMotionProgram"/> names the body motion program the
/// kit's bodies execute; <see cref="Motion"/> is the locomotion tuning the kit's bodies compile (a seat's profile
/// speeds still override its speed fields) — see <see cref="WorldMotion"/>.</summary>
/// <remarks><see cref="Collider"/> is the kit's body volume solved against the world contact field, or
/// <see langword="null"/> for a kit with no volume (never solved against the field), omitted from the wire when
/// null. <see cref="BodyContact"/> is whether bodies wearing this kit overlap one another or participate in
/// physical depenetration — world geometry still uses <see cref="Collider"/> in either mode. <see cref="Mass"/> is the
/// body's gravitational mass in the same units a <c>gravity.attractors</c> row uses; zero (the default) makes a body a
/// target that is pulled but pulls nothing. <see cref="Rigid"/> is a distinct facet: presence hands the kit's bodies
/// to the rigid solver instead of a locomotion motion program, requires <see cref="Collider"/> (sphere/capsule/box)
/// and <see cref="BodyContact"/> <see cref="WorldBodyContactMode.Solid"/>, and derives its own inertial mass from that
/// collider's shape — it never reads <see cref="Mass"/>. <see cref="Tether"/> is a further distinct facet: presence
/// admits the kit's bodies to <c>body.attach</c>/<c>body.detach</c>/<c>body.reel</c>, an aimed distance-cap rope
/// anchored through <see cref="Puck.Physics.IContactField.TryNearestSurfaceAlongDirection"/> and
/// <see cref="Puck.Physics.FixedTetherConstraint"/>. <see cref="Mount"/> is where the participant driving a body of
/// this kit rides (<see cref="WorldMount"/>); absent, a driven body carries no one. <see cref="PushCompliance"/> is how
/// readily a <see cref="WorldBodyContactMode.Solid"/> locomotion body of this kit gives way to another one it overlaps:
/// a pair's depenetration is shared in proportion to the two compliances, so equal compliances (the default, 1, on
/// both) split it evenly, and 0 makes the body immovable by other locomotion bodies (a stationed guard, a turret, a
/// boss). Two bodies of compliance 0 keep their overlap. Non-negative; rigid bodies take their contacts from the rigid
/// solver and never read it. <see cref="InertialMass"/> is a locomotion body's own mass, in the units
/// <see cref="WorldRigid.Mass"/> uses: what it weighs against the ceiling of a carrier that picks it up, and what its own
/// <see cref="Carry"/> ceiling is a fraction of. Zero (the default) weighs nothing and carries only what weighs
/// nothing; a rigid kit's mass is its rigid facet's, and it authors none here.</remarks>
public sealed record WorldKit(
    [property: DocumentText("a kit name")] string Name,
    [property: DocumentText("a body motion program name")] string BodyMotionProgram,
    WorldMotion Motion,
    [property: JsonPropertyName("producers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, BodyProgramParameters>? ProducersRaw = null,
    [property: JsonPropertyName("actions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, ActionSpec>? ActionsRaw = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCollider? Collider = null,
    WorldBodyContactMode BodyContact = WorldBodyContactMode.Overlap,
    float Mass = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldRigid? Rigid = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCarry? Carry = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldTether? Tether = null,
    [property: JsonPropertyName("pad"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, WorldPadElement>? PadRaw = null,
    [property: JsonPropertyName("autonomy"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldAutonomyCadence? AutonomyRaw = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldMount? Mount = null,
    float PushCompliance = 1f,
    float InertialMass = 0f
) {
    /// <summary>Gets the kit's composition bindings, keyed by declared channel name (validated against the world's
    /// channel table — a kit naming an undeclared channel is a dead name; a declared composition channel with no
    /// entry here stays legal and inert per body). Compositions key off channel name, never a lane ordinal. ABSENT
    /// resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, ActionSpec> Actions => (ActionsRaw ?? EmptyActions);
    /// <summary>Gets the body's own mass at scale one, in the units <see cref="WorldRigid.Mass"/> uses: its rigid facet's
    /// mass, or its <see cref="InertialMass"/> for a locomotion kit. A <see cref="Carry"/> ceiling is a fraction of
    /// it.</summary>
    [JsonIgnore]
    public float OwnMass => (Rigid?.Mass ?? InertialMass);
    /// <summary>Gets the cadence policy for locally simulated, non-human bodies wearing this kit. ABSENT preserves
    /// full-rate motion and producer steering.</summary>
    [JsonIgnore]
    public WorldAutonomyCadence Autonomy => (AutonomyRaw ?? WorldAutonomyCadence.FullRate);
    /// <summary>Gets the kit's machine-pad bindings, keyed by the same declared channel names <see cref="Actions"/>
    /// keys off — what a channel MEANS when this kit is worn by a control application whose target is a screen's
    /// booted machine, rather than by a body. One vocabulary, two destinations: a kit binding <c>jump</c> to a body
    /// action and to <see cref="WorldPadElement.South"/> answers both. A kit carrying no pad map cannot be named by
    /// a <see cref="WorldScreenRoute.Kit"/>; ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, WorldPadElement> Pad => (PadRaw ?? EmptyPad);
    /// <summary>Gets the producer parameter maps keyed by authored producer-program name — ABSENT resolves to
    /// none.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, BodyProgramParameters> Producers => (ProducersRaw ?? EmptyProducers);

    private static readonly IReadOnlyDictionary<string, BodyProgramParameters> EmptyProducers = new Dictionary<string, BodyProgramParameters>(comparer: StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, ActionSpec> EmptyActions = new Dictionary<string, ActionSpec>(comparer: StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, WorldPadElement> EmptyPad = new Dictionary<string, WorldPadElement>(comparer: StringComparer.Ordinal);
}
/// <summary>Independent deterministic update cadences for non-human bodies. Human-occupied peers and local seats
/// always run at the authority's full rate. A zero value means every authority tick; a positive interval batches
/// elapsed engine time and phases bodies across that interval, preserving rates while trading response granularity
/// for crowd scale. Submitted input and command-side channel presses immediately promote a body to full-rate steps,
/// and a timed press keeps it there through release. Motion batching is only valid for overlap bodies; solid-body
/// kits must advance every authority tick so dynamic contact remains exact.</summary>
/// <param name="MotionSeconds">How often the body's physics/motion program advances.</param>
/// <param name="SteeringSeconds">How often its selected producer refreshes steering. The most recent image is reused
/// between refreshes.</param>
/// <param name="Far">The cadences a body takes while it stands far from everyone (<see cref="WorldAutonomyFar"/>), or
/// <see langword="null"/> for a kit whose bodies keep one cadence wherever anyone stands.</param>
public sealed record WorldAutonomyCadence(
    float MotionSeconds = 0f,
    float SteeringSeconds = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldAutonomyFar? Far = null
) {
    /// <summary>The greatest supported autonomous update interval.</summary>
    public const float MaximumSeconds = 1f;

    /// <summary>Full authority-rate motion and steering.</summary>
    public static WorldAutonomyCadence FullRate { get; } = new();
}
/// <summary>The coarser cadences a non-human body takes while every body a human occupies in its world stands farther
/// from it than <paramref name="Beyond"/>, and while nobody stands in the world at all. The distance is read in fixed
/// point from the bodies' own positions each time one of the body's cadences comes due, so which cadence a body
/// keeps is a function of the world's state and replays with it.</summary>
/// <param name="Beyond">The distance in metres to the nearest body a human occupies beyond which the body is far.</param>
/// <param name="MotionSeconds">How often a far body's motion program advances; at least the kit's
/// <see cref="WorldAutonomyCadence.MotionSeconds"/>.</param>
/// <param name="SteeringSeconds">How often a far body's producer refreshes steering; at least the kit's
/// <see cref="WorldAutonomyCadence.SteeringSeconds"/>.</param>
public sealed record WorldAutonomyFar(float Beyond, float MotionSeconds = 0f, float SteeringSeconds = 0f);
/// <summary>A kit's compiled far cadences (<see cref="WorldAutonomyFar"/>).</summary>
/// <param name="Beyond">The distance beyond which a body is far.</param>
/// <param name="MotionTicks">The far motion cadence in engine ticks; zero means every authority tick.</param>
/// <param name="SteeringTicks">The far producer cadence in engine ticks; zero means every authority tick.</param>
public readonly record struct FixedAutonomyFar(FixedQ4816 Beyond, ulong MotionTicks, ulong SteeringTicks) {
    /// <summary>Compiles an authored far tier.</summary>
    /// <param name="far">The authored tier.</param>
    /// <returns>The compiled tier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="far"/> is <see langword="null"/>.</exception>
    public static FixedAutonomyFar Compile(WorldAutonomyFar far) {
        ArgumentNullException.ThrowIfNull(argument: far);

        return new FixedAutonomyFar(
            Beyond: FixedQ4816.FromDouble(value: far.Beyond),
            MotionTicks: Ticks(seconds: far.MotionSeconds),
            SteeringTicks: Ticks(seconds: far.SteeringSeconds)
        );
    }

    /// <summary>Converts an authored autonomy interval to engine ticks.</summary>
    /// <param name="seconds">The interval in seconds; zero or less means every authority tick.</param>
    /// <returns>The interval in engine ticks, or zero for every authority tick.</returns>
    public static ulong Ticks(float seconds) => ((seconds > 0f)
        ? FixedTickConversion.DurationEngineTicks(seconds: DecimalSpelling.Of(value: seconds))
        : 0UL);
}
/// <summary>Declares how a kit responds to other dynamic bodies. Interactions and targeting remain available in
/// both modes; only <see cref="Solid"/> authorizes physical depenetration.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldBodyContactMode>))]
public enum WorldBodyContactMode : byte {
    /// <summary>Bodies may overlap. This is the default; the engine never introduces crowd shoving implicitly.</summary>
    Overlap,

    /// <summary>Two bodies physically depenetrate only when both of their kits select this mode.</summary>
    Solid,
}
/// <summary>A <see cref="WorldKit"/>'s compiled motion program, producer bindings, and action bindings.</summary>
/// <param name="BodyMotionProgram">The compiled body motion program the kit's bodies execute.</param>
/// <param name="Producers">The kit's producer bindings keyed by authored program name.</param>
/// <param name="Actions">The kit's compiled composition bindings, indexed by channel ordinal
/// (<see cref="ChannelLimits.MaxChannels"/> slots; unbound ordinals are <see langword="null"/>) — the channel-name map
/// resolved once against the world's <see cref="WorldChannelTable"/>.</param>
/// <param name="ActionThresholds">The world's declared binary crossing threshold for every ordinal (not just where
/// a binding exists) — the one array every held read, action edge, engage-channel probe, and previous-bit image
/// compares against.</param>
/// <param name="ActionShapes">The world's declared channel shape for every ordinal (not just where a binding
/// exists) — the held-image composition (<c>Puck.World.Server.WorldBody.NextIntent</c>) needs a composition
/// ordinal's shape whether or not this kit binds an action to it.</param>
/// <param name="Collider">The kit's compiled body volumes, or <see langword="null"/> for a volumeless kit.</param>
/// <param name="BodyContact">The authored dynamic-body contact mode.</param>
/// <param name="Mass">The compiled gravitational mass.</param>
/// <param name="RoleOrdinals">The authored ordinals resolved for engine motion roles.</param>
/// <param name="RoleMask">The compiled per-ordinal role predicate.</param>
/// <param name="ActionState">The kit's compiled named action-state register file.</param>
/// <param name="Holds">The kit's compiled ordered hold list (<see cref="WorldMotion.Holds"/>), empty
/// for a kit authoring none.</param>
/// <param name="Tuning">The kit's compiled locomotion tuning — speed, turn, and the shaping table — resolved
/// against the world's channel table and <c>dynamics</c> rows here, once, rather than per body.</param>
/// <param name="AutonomousMotionTicks">The non-human motion cadence in engine ticks; zero means every authority tick.</param>
/// <param name="AutonomousSteeringTicks">The non-human producer cadence in engine ticks; zero means every authority tick.</param>
/// <param name="PushCompliance">The compiled <see cref="WorldKit.PushCompliance"/>.</param>
/// <param name="Rigid">The kit's compiled rigid-dynamics facet, or <see langword="null"/> for a locomotion kit.</param>
/// <param name="Carry">The kit's compiled carry facet, or <see langword="null"/> for a kit that cannot pick up
/// another body.</param>
/// <param name="Channels">The compiled typed input table.</param>
/// <param name="Tether">The kit's compiled tether facet, or <see langword="null"/> for a kit that carries no rope.</param>
/// <param name="Mount">The kit's compiled mount facet, or <see langword="null"/> for a kit whose bodies carry no rider.</param>
/// <param name="AutonomousFar">The cadences a non-human body takes while it stands far from everyone, or
/// <see langword="null"/> for a kit that authors none.</param>
/// <param name="InertialMass">The compiled <see cref="WorldKit.InertialMass"/>, at scale one.</param>
public readonly record struct FixedWorldKit(
    CompiledBodyMotionProgram BodyMotionProgram,
    IReadOnlyDictionary<string, CompiledBodyProducer> Producers,
    CompiledActionSpec?[] Actions,
    FixedQ4816[] ActionThresholds,
    ChannelShape[] ActionShapes,
    FixedWorldCollider? Collider,
    WorldBodyContactMode BodyContact,
    FixedQ4816 Mass,
    RoleChannelOrdinals RoleOrdinals,
    bool[] RoleMask,
    CompiledActionStateSlot[] ActionState,
    FixedBodyHoldList Holds,
    FixedMotionTuning Tuning,
    ulong AutonomousMotionTicks,
    ulong AutonomousSteeringTicks,
    FixedQ4816 PushCompliance,
    FixedWorldRigid? Rigid = null,
    FixedWorldCarry? Carry = null,
    FixedWorldTether? Tether = null,
    WorldChannelTable? Channels = null,
    FixedWorldMount? Mount = null,
    FixedAutonomyFar? AutonomousFar = null,
    FixedQ4816 InertialMass = default
) {
    /// <summary>Compiles the world's named action-state register file: every <c>state.body</c> declaration in
    /// document order, then every <c>state.identity</c> one.</summary>
    /// <param name="bodyState">The body-owned ephemeral declarations.</param>
    /// <param name="identityState">The identity-owned durable declarations.</param>
    /// <returns>The register file, in slot order.</returns>
    /// <remarks>The file is a world-wide product of the two declaration lists, so every kit compiles the same one
    /// and a slot ordinal means the same thing on every body.</remarks>
    public static CompiledActionStateSlot[] CompileActionStateFile(IReadOnlyList<ActionStateSlot> bodyState, IReadOnlyList<ActionStateSlot> identityState) {
        ArgumentNullException.ThrowIfNull(argument: bodyState);
        ArgumentNullException.ThrowIfNull(argument: identityState);

        var slots = new List<CompiledActionStateSlot>();

        void Add(IReadOnlyList<ActionStateSlot> declarations, ActionStateLifetime lifetime) {
            foreach (var state in declarations) {
                slots.Add(item: new CompiledActionStateSlot(
                    Name: state.Name,
                    Kind: state.Kind,
                    InitialValue: ((state.Kind == ActionStateKind.Counter)
                    ? FixedQ4816.FromDouble(value: state.Initial)
                    : FixedQ4816.Zero),
                    InitialTicks: ((state.Kind == ActionStateKind.Timer)
                    ? FixedTickConversion.DurationEngineTicks(seconds: DecimalSpelling.Of(value: state.Initial))
                    : 0UL),
                    ResetFact: state.ResetFact,
                    Lifetime: lifetime,
                    PlayerWritable: state.PlayerWritable,
                    Envelope: CompileEnvelope(state: state)
                ));
            }
        }

        Add(
            declarations: bodyState,
            lifetime: ActionStateLifetime.Ephemeral
        );
        Add(
            declarations: identityState,
            lifetime: ActionStateLifetime.Durable
        );

        return slots.ToArray();
    }

    // The one compile of a declared envelope into the slot's raw encoding, which the register file and the rule
    // analysis's bounds (WorldBodyStateReads.TryCounterBounds) both read.
    internal static CompiledActionStateEnvelope? CompileEnvelope(ActionStateSlot state) {
        long Compile(float value) => ((state.Kind == ActionStateKind.Counter)
            ? FixedQ4816.FromDouble(value: value).Value
            : checked((long)FixedTickConversion.DurationEngineTicks(seconds: DecimalSpelling.Of(value: value)))
        );

        return state.Envelope switch {
            null => null,
            ActionStateEnvelope.Range range => new CompiledActionStateEnvelope(
            Minimum: Compile(value: range.Minimum),
            Maximum: Compile(value: range.Maximum),
            Values: null
        ),
            ActionStateEnvelope.Set set => new CompiledActionStateEnvelope(
            Minimum: 0L,
            Maximum: 0L,
            Values: set.Values.Select(selector: Compile).ToArray()
        ),
            _ => throw new InvalidOperationException(message: $"Unknown action-state envelope '{state.Envelope.GetType().Name}'."),
        };
    }
    private static void RequireProgramRoles(string kitName, CompiledBodyMotionProgram program, WorldChannelTable channels) {
        foreach (var role in Enum.GetValues<ChannelRole>()) {
            if (
                program.RequiresRole(role: role) &&
                !channels.DeclaresRole(role: role)
            ) {
                throw new InvalidOperationException(message: $"Kit '{kitName}' body motion program '{program.Name}' requires channel role '{role}', but no declared channel claims it.");
            }
        }
    }

    /// <summary>Compiles a kit row's authored floats to fixed point (the once-at-the-boundary rule), resolving its
    /// channel-name-keyed <see cref="WorldKit.Actions"/> and producer maps against the
    /// world's compiled channel table. Validation (<see cref="WorldDefinitionValidator"/>) has already rejected a dead
    /// channel name by the time this runs.</summary>
    /// <param name="kit">The authored kit row.</param>
    /// <param name="channels">The world's compiled channel table.</param>
    /// <param name="targets">The world's compiled target-register table.</param>
    /// <param name="curves">The world's compiled curves-row table — a producer's curve-follow target resolves
    /// against it the same way <paramref name="targets"/> resolves a designated register.</param>
    /// <param name="navigation">The world's compiled navigation-domain table.</param>
    /// <param name="programs">The world's compiled body motion programs keyed by stable name.</param>
    /// <param name="programRows">The world's authored body motion program rows keyed by the same names — the target
    /// source a producer senses is authored vocabulary, so it is read here rather than carried on the compiled
    /// instruction form.</param>
    /// <param name="creations">The creation rows a <see cref="WorldCollider.FromCreation"/> may reference.</param>
    /// <param name="bodyState">The world's body-owned ephemeral state declarations.</param>
    /// <param name="identityState">The world's identity-owned durable state declarations.</param>
    /// <param name="dynamics">The world's declared <c>dynamics</c> rows, resolved against <paramref name="kit"/>'s
    /// motion row's own declared dynamics row name (validation has already refused a dangling name).</param>
    /// <param name="simulationRateHz">The world's own simulation rate — the step width a resolved dynamics row's
    /// propagator compiles against (validation has already refused a resolved name at rate 0).</param>
    public static FixedWorldKit Compile(WorldKit kit, WorldChannelTable channels, WorldTargetRegisterTable targets, WorldCurveTable curves, WorldNavigationDomainTable navigation, IReadOnlyDictionary<string, CompiledBodyMotionProgram> programs, IReadOnlyDictionary<string, BodyMotionProgram> programRows, IReadOnlyList<WorldPrototype> creations, IReadOnlyList<ActionStateSlot> bodyState, IReadOnlyList<ActionStateSlot> identityState, IReadOnlyList<DynamicsRow> dynamics, int simulationRateHz) {
        var actions = new CompiledActionSpec?[ChannelLimits.MaxChannels];
        var thresholds = new FixedQ4816[ChannelLimits.MaxChannels];
        // Every ordinal, not just bound ones — a composition channel's shape is a WORLD property, not a per-kit one,
        // and the held-image overlay composes it whether or not this kit binds an action there.
        var shapes = new ChannelShape[ChannelLimits.MaxChannels];
        var roleMask = new bool[ChannelLimits.MaxChannels];
        var program = programs[kit.BodyMotionProgram];

        var actionState = CompileActionStateFile(
            bodyState: bodyState,
            identityState: identityState
        );
        var stateSlots = new Dictionary<string, int>(
            capacity: actionState.Length,
            comparer: StringComparer.Ordinal
        );

        for (var slot = 0; (slot < actionState.Length); slot++) {
            stateSlots.Add(
                key: actionState[slot].Name,
                value: slot
            );
        }

        // Every ordinal carries the world's own declared threshold, bound or not: the held reads (a speed modifier,
        // a shaping gate), the engage-channel probe, and the previous-bit image all compare against this array, and
        // an unbound ordinal left at zero would read as held, and as crossed, whenever the channel rests at zero.
        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            shapes[ordinal] = channels.Shape(ordinal: ordinal);
            roleMask[ordinal] = channels.IsRole(ordinal: ordinal);
            thresholds[ordinal] = channels.Threshold(ordinal: ordinal);
        }

        foreach (var (name, spec) in kit.Actions) {
            if (!channels.TryGetOrdinal(
                name: name,
                ordinal: out var ordinal
            )) {
                continue;
            }

            actions[ordinal] = BodyActionSpecFactory.Compile(
                spec: spec,
                stateSlots: stateSlots,
                program: program,
                actionName: $"{kit.Name}.{name}",
                channels: channels
            );
        }

        var roleOrdinals = channels.RoleOrdinals;
        var producers = new Dictionary<string, CompiledBodyProducer>(
            capacity: kit.Producers.Count,
            comparer: StringComparer.Ordinal
        );

        foreach (var (name, parameters) in kit.Producers) {
            producers.Add(
                key: name,
                value: CompiledBodyProducer.Compile(
                    program: programs[name],
                    source: programRows[name].Target,
                    parameters: parameters,
                    channels: channels,
                    targets: targets,
                    curves: curves,
                    navigation: navigation
                )
            );
        }

        RequireProgramRoles(
            kitName: kit.Name,
            program: program,
            channels: channels
        );

        var collider = FixedWorldCollider.Compile(
            collider: kit.Collider,
            creations: creations
        );
        var rigid = ((kit.Rigid is { } rigidRow)
            ? FixedWorldRigid.Compile(
                rigid: rigidRow,
                collider: collider!.Value
            )
            : (FixedWorldRigid?)null
        );
        var carry = ((kit.Carry is { } carryRow)
            ? FixedWorldCarry.Compile(carry: carryRow, ownMass: kit.OwnMass)
            : (FixedWorldCarry?)null
        );
        var tether = FixedWorldTether.Compile(
            channels: channels,
            stateOrdinals: stateSlots,
            tether: kit.Tether
        );

        var tuning = WorldMotionTuningFactory.Compile(
            channels: channels,
            dynamics: dynamics,
            simulationRateHz: simulationRateHz,
            stateSlots: stateSlots,
            tuning: kit.Motion
        );

        return new FixedWorldKit(
            BodyMotionProgram: program,
            Producers: producers,
            Actions: actions,
            ActionThresholds: thresholds,
            ActionShapes: shapes,
            Channels: channels,
            Collider: collider,
            BodyContact: kit.BodyContact,
            Mass: FixedQ4816.FromDouble(value: kit.Mass),
            RoleOrdinals: roleOrdinals,
            RoleMask: roleMask,
            ActionState: actionState,
            Holds: WorldHoldFactory.Compile(
                channels: channels,
                holds: kit.Motion.Holds
            ),
            Tuning: tuning,
            AutonomousMotionTicks: FixedAutonomyFar.Ticks(seconds: kit.Autonomy.MotionSeconds),
            AutonomousSteeringTicks: FixedAutonomyFar.Ticks(seconds: kit.Autonomy.SteeringSeconds),
            AutonomousFar: ((kit.Autonomy.Far is { } far) ? FixedAutonomyFar.Compile(far: far) : (FixedAutonomyFar?)null),
            Rigid: rigid,
            Carry: carry,
            Tether: tether,
            Mount: ((kit.Mount is { } mountRow)
            ? FixedWorldMount.Compile(mount: mountRow)
            : (FixedWorldMount?)null),
            PushCompliance: FixedQ4816.FromDouble(value: kit.PushCompliance),
            InertialMass: FixedQ4816.FromDouble(value: kit.InertialMass)
        );
    }
}
