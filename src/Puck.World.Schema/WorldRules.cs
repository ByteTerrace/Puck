using System.Text.Json.Serialization;
using Puck.Maths;

namespace Puck.World;

/// <summary>A world rule: a state-library <see cref="Rule"/> plus the optional choice policy only a world evaluates.
/// Compiled by <see cref="WorldFactsCompiler"/>, which composes the rule compiler's own pieces with the world's
/// registered vocabulary (<see cref="WorldFactsVocabulary"/>).</summary>
/// <param name="Name">The rule's unique, unreserved name.</param>
/// <param name="Effects">The effects applied in order when the rule fires; with a decision, the common entry effects,
/// which may be empty.</param>
/// <param name="Gate">The predicate that must hold, or <see langword="null"/> for always.</param>
/// <param name="Mode">Level or edge; a decision requires level.</param>
/// <param name="ForEach">A keyed state row to iterate with <c>$each</c> bound to each key, or <see langword="null"/>.</param>
/// <param name="Decision">The optional choice policy; common effects run only when entering a selected option.</param>
/// <param name="Locals">The values computed once per evaluation, in declared order, read as <c>$local:&lt;name&gt;</c>.</param>
/// <param name="Zones">The rule's zone table (<see cref="Rule.Zones"/>), which every <c>$zones[&lt;index&gt;]</c> in
/// the rule selects from, or <see langword="null"/>.</param>
/// <param name="PoolForEach">A generation-aware lexical pool iteration, or none.</param>
/// <param name="MaxFirings">The most bindings of one sweep that may fire (<see cref="Rule.MaxFirings"/>), or
/// <see langword="null"/> for every binding.</param>
/// <param name="Audience">The row or family whose readers the rule decides for (<see cref="Rule.Audience"/>), or
/// <see langword="null"/> for the authority.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
[method: JsonConstructor]
public sealed record WorldRule(
    CellName Name,
    IReadOnlyList<ActionEffect> Effects,
    ActionPredicate? Gate = null,
    ActionTriggerMode Mode = ActionTriggerMode.Level,
    StateChannelRef? ForEach = null,
    [property: JsonPropertyOrder(5)][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldDecision? Decision = null,
    IReadOnlyList<RuleLocal>? Locals = null,
    IReadOnlyList<string>? Zones = null,
    RulePoolIteration? PoolForEach = null,
    int? MaxFirings = null,
    string? Audience = null
) : Rule(
    Name: Name,
    Effects: Effects,
    Gate: Gate,
    Mode: Mode,
    ForEach: ForEach,
    Locals: Locals,
    Zones: Zones,
    PoolForEach: PoolForEach,
    MaxFirings: MaxFirings,
    Audience: Audience
) {
    /// <summary>Initializes a world rule over an engine rule, adding the optional choice policy.</summary>
    /// <param name="rule">The engine rule.</param>
    /// <param name="decision">The choice policy, or <see langword="null"/>.</param>
    public WorldRule(Rule rule, WorldDecision? decision = null) : this(
        Name: rule.Name,
        Effects: rule.Effects,
        Gate: rule.Gate,
        Mode: rule.Mode,
        ForEach: rule.ForEach,
        Decision: decision,
        Locals: rule.Locals,
        Zones: rule.Zones,
        PoolForEach: rule.PoolForEach,
        MaxFirings: rule.MaxFirings,
        Audience: rule.Audience
    ) {
    }
}
/// <summary>How a body reference token resolved at compile time.</summary>
public enum CompiledBodyRefKind : byte {
    /// <summary>A literal <c>body:&lt;n&gt;</c> index.</summary>
    Literal,
    /// <summary>The body whose keyed-row cell is the maximum.</summary>
    ArgMax,
    /// <summary>The body whose keyed-row cell is the minimum.</summary>
    ArgMin,
    /// <summary>A body index read live from a state cell.</summary>
    Cell,
    /// <summary>A bound <c>each</c>/<c>left</c>/<c>right</c> participant.</summary>
    Binding,
    /// <summary>The body inhabiting a declared placement, or the placement the enclosing <c>forEach</c> key names.</summary>
    Placement,
    /// <summary>The holder of a tabletop's chair (<c>chair:&lt;boardRow&gt;:&lt;side&gt;</c>): the body whose occupant's
    /// control application holds that chair's port, a local seat's or a remote peer's alike, or none while it stands
    /// empty.</summary>
    Chair,
    /// <summary>A party to the strike meeting a <c>forEach: strikes()</c> sweep binds (<c>strike:striker</c> or
    /// <c>strike:struck</c>): <see cref="CompiledBodyRef.Index"/> is a <see cref="StrikeParty"/>.</summary>
    Strike,
}
/// <summary>One compiled body reference.</summary>
/// <param name="Kind">How the reference resolves.</param>
/// <param name="Index">The literal index, the <see cref="BoundKey"/> for a binding, the placement ordinal, or a chair's
/// ordinal (<see cref="WorldTabletopFrame.ChairOrdinal"/>).</param>
/// <param name="Row">The keyed row for an argmax/argmin or cell read.</param>
/// <param name="Key">The cell key for a cell read.</param>
/// <param name="Handle">The compiled handle of <paramref name="Row"/>.</param>
/// <param name="PlacementOrdinals">For <c>placement:$each</c>, the placement ordinal per <c>forEach</c> cell, in cell order.</param>
/// <param name="KeyBinding">For a cell read whose key is a binding (<c>cell:&lt;row&gt;:$each</c>), the binding the key
/// is read through at each evaluation; <see cref="BoundKey.None"/> for a literal <paramref name="Key"/>.</param>
public readonly record struct CompiledBodyRef(CompiledBodyRefKind Kind, int Index, string? Row, string? Key = null, StateHandle Handle = default, IReadOnlyList<int>? PlacementOrdinals = null, BoundKey KeyBinding = BoundKey.None);
/// <summary>The co-occurrence an interaction evaluates.</summary>
/// <param name="Left">The left property.</param>
/// <param name="Right">The right property, or the region placement.</param>
/// <param name="CoOccurrence">Distance or region.</param>
/// <param name="Range">The distance range.</param>
/// <param name="Neighbours">At most this many right carriers per left carrier for a distance interaction, the nearest first; 0 for every carrier in range.</param>
/// <param name="LeftPool">The logical left pool, or null for a keyed property row.</param>
/// <param name="RightPool">The logical right pool, or null for a keyed property row or region.</param>
/// <param name="LeftBinding">The left instance register, or -1.</param>
/// <param name="RightBinding">The right instance register, or -1.</param>
/// <param name="LeftCarrier">The compiled logical body mapping for the left pool.</param>
/// <param name="RightCarrier">The compiled logical body mapping for the right pool.</param>
public readonly record struct CompiledInteraction(string Left, string Right, WorldInteractionCoOccurrence CoOccurrence, FixedQ4816 Range, int Neighbours = 0,
    StatePoolDescriptor? LeftPool = null, StatePoolDescriptor? RightPool = null, int LeftBinding = -1, int RightBinding = -1,
    CompiledPoolBodyCarrier? LeftCarrier = null, CompiledPoolBodyCarrier? RightCarrier = null);
/// <summary>A compiled lattice field paint.</summary>
public readonly record struct CompiledWorldFieldPaint(string Field, int X, int Y, int Z, FixedQ4816 Value, WorldFieldWriteOp Operation, int Radius);
/// <summary>A compiled literal pose.</summary>
public readonly record struct CompiledWorldPose(FixedVector3 Position, FixedQ4816 YawRadians, FixedQ4816 PitchRadians, FixedQ4816 RollRadians);
/// <summary>Hard bounds for the world's own rule arms; representation and per-tick work limits, never gameplay tuning.
/// The library's bounds are <see cref="RuleCapacity"/>.</summary>
public static class WorldRuleCapacity {
    /// <summary>The longest cue name.</summary>
    public const int MaxCueNameLength = 64;
    /// <summary>The longest cue payload, in UTF-16 code units.</summary>
    public const int MaxCuePayloadLength = 256;
    /// <summary>Maximum one-shot cues carried to a single recipient per delivered tick.</summary>
    public const int MaxDeliveredCues = 1024;
    /// <summary>The maximum individuals retained by one parameterized decision option.</summary>
    public const int MaxDecisionCandidates = 32;
    /// <summary>The maximum options considered by one decision.</summary>
    public const int MaxDecisionOptions = 32;
    /// <summary>The largest cube radius a field paint covers.</summary>
    public const int MaxFieldPaintRadius = 8;
    /// <summary>The work units one line-of-sight test costs. The march behind it walks the baked field's cells along
    /// the segment, a count the document does not carry, so this is a flat weight rather than a traversal bound.</summary>
    public const long SightTestWork = 64L;
}
/// <summary>The compile-time refusals only a world's own arms raise; the rule compiler's own are
/// <see cref="RuleRefusal"/>. Both travel in a <see cref="RuleException"/>.</summary>
public enum WorldRuleRefusal : byte {
    [Refusal(door: "world.rule.compile", condition: "a 'body:<n>' reference names an index outside the document's declared entity-table capacity", kind: RefusalKind.Verdict)]
    BodyIndexUnknown,
    [Refusal(door: "world.rule.compile", condition: "a '$fact:' channel does not spell '$fact:<bodyRef>:<fact>' with a BodyFacts name", kind: RefusalKind.Verdict)]
    BodyFactMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$bodyState:' channel does not spell '$bodyState:<bodyRef>:<slot>' with a slot the document's state.body or state.identity declares", kind: RefusalKind.Verdict)]
    BodyStateMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'setBodyState' effect names a register state.body does not declare", kind: RefusalKind.Verdict)]
    BodyStateUnwritable,
    [Refusal(door: "world.rule.compile", condition: "a '$bodyPosition:' channel does not spell '$bodyPosition:<bodyRef>:<axis>' with an axis of x, y or z", kind: RefusalKind.Verdict)]
    BodyPositionMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$engaged:' channel does not spell '$engaged:<bodyRef>:<screen>' with the index of a screen the document declares", kind: RefusalKind.Verdict)]
    EngagedMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'setIdentityFact' effect or a '$identity:' channel names a fact that is not a cell name, or the channel does not spell '$identity:<bodyRef>:<fact>'", kind: RefusalKind.Verdict)]
    IdentityFactMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'setIdentityFact' effect or a '$identity:' channel is authored in a document declaring no 'identity' lane row in state.world", kind: RefusalKind.Verdict)]
    IdentityLaneUndeclared,
    [Refusal(door: "world.rule.compile", condition: "a 'setIdentityFact' effect or a '$identity:' channel is authored in a document whose 'identity' lane row declares an advance, dynamics or cycle trait on the row or a cell", kind: RefusalKind.Verdict)]
    IdentityLaneTraited,
    [Refusal(door: "world.rule.compile", condition: "a 'setIdentityFact' effect names a fact qualified with another package's namespace, or the executing document belongs to no package and names no document id to stand for one", kind: RefusalKind.Verdict)]
    IdentityFactForeign,
    [Refusal(door: "world.rule.compile", condition: "an identity record effect ('claimIdentityRecord', 'claimIdentityPair', 'setIdentityRecord', 'releaseIdentityRecord') names a pool or field that is not a cell name, or a write authors no field", kind: RefusalKind.Verdict)]
    IdentityRecordMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$channel:' channel does not spell '$channel:<seat>:<channelName>' with seat in 1..population.localSeats and channelName naming a declared 'channels[]' row", kind: RefusalKind.Verdict)]
    ChannelMalformed,
    [Refusal(door: "world.rule.compile", condition: "an 'upsertHudPanel'/'removeHudPanel' effect carries no panel id", kind: RefusalKind.Verdict)]
    HudPanelInvalid,
    [Refusal(door: "world.rule.compile", condition: "a '$link:' channel does not name exactly one declared 'adjacencies' row", kind: RefusalKind.Verdict)]
    LinkChannelMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$machine:' channel does not spell '$machine:<screen>:<address>' with non-negative integers", kind: RefusalKind.Verdict)]
    MachineChannelMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$pair:' key does not spell exactly two body-reference tokens ('body:<n>', 'argmax:<row>'/'argmin:<row>', 'cell:<row>:<key>', or a bound each/left/right) each", kind: RefusalKind.Verdict)]
    PairKeyMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$parked:' channel does not spell exactly one body-reference token ('body:<n>' or 'argmax:<row>'/'argmin:<row>')", kind: RefusalKind.Verdict)]
    ParkedChannelMalformed,
    [Refusal(door: "world.rule.compile", condition: "an 'upsertPlacement'/'removePlacement' effect carries no placement id", kind: RefusalKind.Verdict)]
    PlacementInvalid,
    [Refusal(door: "world.rule.compile", condition: "a '$pointer:' channel does not spell '$pointer:<seat>|any:<screenIndex>|<placement>:x|y|on|press:<channel>|region:<id>|row:<id>' with seat in 1..population.localSeats, names a screen whose route input is not Simulation, a placement carrying no pointer surface, a surface that maps no ray, or a region the surface does not declare", kind: RefusalKind.Verdict)]
    PointerMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'pose' effect authors both or neither of 'spawnPoint' and 'position'", kind: RefusalKind.Verdict)]
    PoseAmbiguous,
    [Refusal(door: "world.interaction.compile", condition: "an interaction's 'left'/'right' property reference names a value the declared 'properties' registry does not carry", kind: RefusalKind.Verdict)]
    PropertyUnknown,
    [Refusal(door: "world.rule.compile", condition: "a '$region:<placementId>' channel names no placement carrying a region facet", kind: RefusalKind.Verdict)]
    RegionUnknown,
    [Refusal(door: "world.rule.compile", condition: "a '$machine:' or '$pointer:' channel names a screen index the document does not declare", kind: RefusalKind.Verdict)]
    ScreenUnknown,
    [Refusal(door: "world.rule.compile", condition: "a '$distance:'/'$los:' channel does not spell exactly two body-reference tokens ('body:<n>' or 'argmax:<row>'/'argmin:<row>') each", kind: RefusalKind.Verdict)]
    SpatialChannelMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'pose' effect names a 'spawnPoint' the document's 'spawnPoints' section does not declare", kind: RefusalKind.Verdict)]
    SpawnPointUnknown,
    [Refusal(door: "world.rule.compile", condition: "a '$kinematics:' channel does not spell '$kinematics:<bodyRef>:<witness>' with a witness name WorldKinematicsVocabulary declares", kind: RefusalKind.Verdict)]
    KinematicsMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$fired:' channel does not spell '$fired:<bodyRef>:<channel>:tick|time' with a channel the document declares", kind: RefusalKind.Verdict)]
    FiredMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'releaseCarried' effect authors a launch that is not finite or a negative launchSeconds", kind: RefusalKind.Verdict)]
    CarryMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$record:', '$recordFind:', '$recordCount:' or '$recordFree:' channel does not spell its body reference, then a pool and the slot, key field, value and field its read names as cell names and literals", kind: RefusalKind.Verdict)]
    IdentityRecordReadMalformed,
    [Refusal(door: "world.rule.compile", condition: "an '$inGroup:' channel does not spell '$inGroup:<bodyRef>:<group>' with a group id", kind: RefusalKind.Verdict)]
    InGroupMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$bodyIndex:' channel does not spell exactly one body reference", kind: RefusalKind.Verdict)]
    BodyIndexMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$net:' channel does not spell '$net:<placementId>:<reading>' naming a placement that carries a net facet and a reading WorldNetVocabulary declares", kind: RefusalKind.Verdict)]
    NetMalformed,
    [Refusal(door: "world.rule.compile", condition: "a '$curvePoint:', '$curveDirection:', '$curveLength:' or '$curveStation:' channel does not name a declared curves row that compiles, a point or direction does not spell an axis of x, y or z and a distance expression, or a station does not name one of the curve's points by number", kind: RefusalKind.Verdict)]
    CurveMalformed,
    [Refusal(door: "world.rule.compile", condition: "a 'strike(...)' read, a 'strike:' body reference or a 'strikes()' sweep is spelled outside its shape: the read must be 'strike(each, striker|struck|tick|time|angle|speed)' or 'strike(each, name, <strike>)' naming a strike some kit's action starts, inside 'forEach: strikes()'", kind: RefusalKind.Verdict)]
    StrikeMalformed,
}
/// <summary>The runtime refusals only a world-owned effect arm can draw; the state-neutral ones are
/// <see cref="RuleEffectRefusal"/>'s, and both share the evaluator's ledger.</summary>
public enum WorldRuleEffectRefusal : byte {
    [Refusal(door: "world.rule.effect", condition: "a rule body/pose/cue effect resolves no active body", kind: RefusalKind.Verdict)]
    BodyInactive,

    [Refusal(door: "world.rule.effect", condition: "a 'setBodyState' effect's value expression names no number (a fault refuses the firing as an Arithmetic refusal before the arm runs)", kind: RefusalKind.Verdict)]
    BodyStateFaulted,

    [Refusal(door: "world.rule.effect", condition: "a rule designation resolves no valid active target body or target register", kind: RefusalKind.Verdict)]
    BodyTargetInvalid,

    [Refusal(door: "world.rule.effect", condition: "a rule field paint has no matching live lattice field", kind: RefusalKind.Verdict)]
    FieldUnavailable,

    [Refusal(door: "world.rule.effect", condition: "a rule save effect has no host persistence tap", kind: RefusalKind.Verdict)]
    SaveUnavailable,

    [Refusal(door: "world.rule.effect", condition: "a rule's 'removePlacement' effect targets a placement whose inhabited body a concrete drive grant currently possesses", kind: RefusalKind.Verdict)]
    CarrierPossessed,

    [Refusal(door: "world.rule.effect", condition: "a 'setIdentityFact' effect addresses a body driving under no identity, so nothing carries the fact", kind: RefusalKind.Verdict)]
    IdentityUnbound,

    [Refusal(door: "world.rule.effect", condition: "a 'setIdentityFact' effect finds no 'identity' lane row in the installed document, or the lane or the identity's own facts row refuses the write", kind: RefusalKind.Verdict)]
    IdentityFactUnwritable,

    [Refusal(door: "world.rule.effect", condition: "an identity record effect addresses a body whose identity holds no record store, names a pool or field the store does not hold, a slot holding no live instance, or a pool its package may not write (another package's or home-scoped), or the store's own bounds refuse the write", kind: RefusalKind.Verdict)]
    IdentityRecordUnwritable,

    [Refusal(door: "world.rule.effect", condition: "an 'applyRigidImpulse' effect's struck body carries no 'rigid' kit facet", kind: RefusalKind.Verdict)]
    RigidBodyRequired,

    [Refusal(door: "world.rule.effect", condition: "an 'applyRigidImpulse' effect's magnitude cell is absent, or the resulting impulse is not representable or exceeds the world's declared rigid speed ceiling", kind: RefusalKind.Verdict)]
    RigidImpulseOutOfRange,

    [Refusal(door: "world.rule.effect", condition: "a 'carryBody' or 'releaseCarried' effect is refused by the population's carry check (no carry facet, out of reach, already carrying, nothing carried, a released pose that penetrates, a launch over the rigid speed ceiling), or names a body another carry of the firing names", kind: RefusalKind.Verdict)]
    CarryRefused,
}
