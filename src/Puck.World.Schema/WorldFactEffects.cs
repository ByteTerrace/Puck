using Puck.Maths;
using Puck.Physics.Motion;
using Puck.State.Rules;
using CompiledCellRef = Puck.State.Rules.CompiledCellRef;
using CompiledExpressionToken = Puck.State.Rules.CompiledExpressionToken;
using CompiledValueSource = Puck.State.Rules.CompiledValueSource;
using EffectSource = Puck.State.Rules.EffectSource;
using IRuleEffect = Puck.State.Rules.IRuleEffect;

namespace Puck.World;

/// <summary>What one world document write installs.</summary>
public enum WorldDocumentWrite : byte {
    /// <summary>Upserts a HUD panel row.</summary>
    UpsertHudPanel,

    /// <summary>Removes a HUD panel row.</summary>
    RemoveHudPanel,

    /// <summary>Upserts a placement row.</summary>
    UpsertPlacement,

    /// <summary>Removes a placement row.</summary>
    RemovePlacement,

    /// <summary>Saves the world through the host's save tap.</summary>
    Save,
}
/// <summary>One compiled body action, addressed by ordinal.</summary>
/// <param name="Operation">The motion operation.</param>
/// <param name="Value">The scalar the operation takes.</param>
/// <param name="Direction">The planar impulse's unit direction or the timed move's body-frame displacement.</param>
/// <param name="DurationTicks">The engine-tick duration a timed operation takes.</param>
/// <param name="Register">The target register a designation names, or <see langword="null"/>.</param>
/// <param name="TargetKey">The literal key of the designated body or of the body whose attitude turns a planar impulse,
/// or the invalid default.</param>
/// <param name="TargetKeyFrom">That body's live indirection, or <see langword="null"/>.</param>
/// <param name="Designation">What a designation writes.</param>
/// <param name="UseMoveDirection">Whether a planar impulse prefers the normalized current movement command.</param>
/// <param name="Curve">The timed move's progress curve.</param>
/// <param name="Arc">The height a timed move's path stands off the straight line at its middle.</param>
/// <param name="Exclusive">Whether a timed move owns the body's translation while it runs.</param>
/// <param name="Point">The point a <see cref="WorldBodyDesignationKind.Point"/> designation writes or a timed move ends at, or
/// <see langword="null"/> for any other operation.</param>
/// <param name="Headed">Whether a planar impulse is turned by the attitude of the body <paramref name="TargetKey"/>
/// names rather than the pushed body's own.</param>
public readonly record struct WorldBodyAction(BodyMotionOp Operation, FixedQ4816 Value, FixedVector3 Direction, ulong DurationTicks, string? Register = null, CellKey TargetKey = default, CompiledCellRef? TargetKeyFrom = null, WorldBodyDesignationKind Designation = WorldBodyDesignationKind.Body, bool UseMoveDirection = false, BodyMotionCurve Curve = BodyMotionCurve.Linear, WorldPointTarget? Point = null, FixedQ4816 Arc = default, bool Exclusive = false, bool Headed = false);
/// <summary>The world point a rule's point designation writes: a base (the origin, or a placement's document position,
/// read when the effect fires) plus an offset that is either a literal or three fixed-point expressions evaluated when
/// it fires.</summary>
/// <param name="Placement">The placement whose position is the base, or <see langword="null"/> for the origin.</param>
/// <param name="Offset">The literal offset from the base; zero when the offset is computed.</param>
/// <param name="X">The program of the offset's x axis, or <see langword="null"/> when the offset is the literal.</param>
/// <param name="Y">The program of the offset's y axis, present exactly when <paramref name="X"/> is.</param>
/// <param name="Z">The program of the offset's z axis, present exactly when <paramref name="X"/> is.</param>
public sealed record WorldPointTarget(string? Placement, FixedVector3 Offset, CompiledProgram? X = null, CompiledProgram? Y = null, CompiledProgram? Z = null) {
    /// <summary>Gets a value indicating whether the offset is three programs evaluated at firing.</summary>
    public bool IsComputed => (X is not null);
}
/// <summary>The effect facts only a world fires. The facet is the type argument, so firing receives
/// <see cref="IWorldFacts"/> as an argument.</summary>
/// <remarks>Every world effect but the identity-fact write lands outside the arena, so it declares
/// <see cref="EffectNeeds.Irreversible"/> and the compiler defers it to after the firing's scope commits.</remarks>
public abstract class WorldFactEffect : EffectFact<IWorldFacts>, IRuleEffect, IWorldDisclosedFact {
    /// <summary>Initializes the effect with its read-back spelling and what whether it lands depends on.</summary>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="reach">What whether the firing lands depends on beyond the rows it reads: an arm that refuses on an
    /// inactive body declares <see cref="WorldDisclosureReach.Bodies"/>, and one that paints a field
    /// <see cref="WorldDisclosureReach.Fields"/>.</param>
    private protected WorldFactEffect(string describe, WorldDisclosureReach reach) : base(describe: describe) => Reach = reach;

    /// <summary>Gets what whether the firing lands depends on beyond the rows it reads.</summary>
    public WorldDisclosureReach Reach { get; }

    /// <inheritdoc/>
    public void CollectDisclosure(WorldDisclosureNeeds into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(reach: Reach);
    }

    /// <inheritdoc/>
    public IReadOnlyList<IRuleEffect[]> Arms => [];
    /// <inheritdoc/>
    public override EffectNeeds Needs => EffectNeeds.Irreversible;
    /// <inheritdoc/>
    public virtual EffectSource[] Sources => [];

    // The sources of an arm that writes a value to an addressed body: the body's index, then the value unless it is a
    // literal, which the arm reads as the source's raw value (see the ValueSource positions of its subclasses).
    private protected static EffectSource[] BodyValueSources(CellKey key, CompiledCellRef? keyFrom, in CompiledValueSource source, CellKind kind) =>
        ((source.AsEffectSource(kind: kind) is { } value)
            ? [EffectSource.Key(keyFrom: keyFrom, literal: key), value]
            : [EffectSource.Key(keyFrom: keyFrom, literal: key)]);

    /// <inheritdoc/>
    public override bool TryFire(IEffectHost host, IWorldFacts facet, in EffectFiring firing, out EffectRefusal refusal) {
        ArgumentNullException.ThrowIfNull(argument: host);

        return host.Fire(
            effect: this,
            firing: in firing,
            refusal: out refusal
        );
    }

    // The facet is the host, resolved by a type test: a host that serves no world facet reaches its own arm door,
    // whose default refuses the arm by name rather than throwing.
    bool IRuleEffect.TryFire(IEffectHost host, in EffectFiring firing, out EffectRefusal refusal) {
        ArgumentNullException.ThrowIfNull(argument: host);

        return ((host is IWorldFacts facts)
            ? TryFire(
                facet: facts,
                firing: in firing,
                host: host,
                refusal: out refusal
            )
            : host.Fire(
                effect: this,
                firing: in firing,
                refusal: out refusal
            )
        );
    }
}
/// <summary>Writes one world document row, or saves the world.</summary>
public sealed class WorldDocumentEffect : WorldFactEffect {
    private readonly RuleWork m_cost;

    /// <summary>Initializes the effect.</summary>
    /// <param name="write">What the effect installs.</param>
    /// <param name="id">The row id the write addresses.</param>
    /// <param name="panel">The HUD panel the write installs, or <see langword="null"/>.</param>
    /// <param name="placement">The placement the write installs, or <see langword="null"/>.</param>
    /// <param name="cost">The conservative work units one firing costs.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldDocumentEffect(WorldDocumentWrite write, string id, WorldHudPanel? panel, WorldPlacement? placement, RuleWork cost, string describe)
        // A placement write reconciles the population inside its transaction and refuses when the reconcile cannot hold.
        : base(describe: describe, reach: (write is WorldDocumentWrite.UpsertPlacement or WorldDocumentWrite.RemovePlacement) ? WorldDisclosureReach.Bodies : WorldDisclosureReach.None) {
        HudPanel = panel;
        Id = id;
        Placement = placement;
        Write = write;
        m_cost = cost;
    }

    /// <summary>Gets the HUD panel the write installs, or <see langword="null"/>.</summary>
    public WorldHudPanel? HudPanel { get; }
    /// <summary>Gets the row id the write addresses.</summary>
    public string Id { get; }
    /// <summary>Gets the placement the write installs, or <see langword="null"/>.</summary>
    public WorldPlacement? Placement { get; }
    /// <summary>Gets what firing needs: a document row is committed with the firing, as one unit with the firing's
    /// other rows; a save is delivered after it.</summary>
    public override EffectNeeds Needs => ((Write == WorldDocumentWrite.Save)
        ? EffectNeeds.Irreversible
        : EffectNeeds.Irreversible | EffectNeeds.Transactional
    );
    /// <inheritdoc/>
    public override bool SubmitsMutation => (Write != WorldDocumentWrite.Save);
    /// <summary>Gets what the effect installs.</summary>
    public WorldDocumentWrite Write { get; }

    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => m_cost;
}
/// <summary>What an aim's edit does.</summary>
public enum WorldAimEdit : byte {
    /// <summary>Puts down what the aim rests (<see cref="WorldEffect.AimPlace"/>).</summary>
    Place,
    /// <summary>Removes a placement the aim names (<see cref="WorldEffect.AimRemove"/>).</summary>
    Remove,
    /// <summary>Moves, turns or scales a placement the aim names (<see cref="WorldEffect.AimMove"/>).</summary>
    Move,
}
/// <summary>An aim's edit of the document as a body's own: the row it writes is derived when the firing preflights,
/// from the aim the body's seat sent with that tick's input, and is admitted and journaled under the principal that
/// drives the body, as one unit with the firing's other document rows.</summary>
public sealed class WorldAimEditEffect : WorldFactEffect {
    private readonly EffectSource[] m_sources;

    /// <summary>The position of the body's index among the sources.</summary>
    public const int BodySource = 0;

    /// <summary>Initializes the effect.</summary>
    /// <param name="edit">What the edit does.</param>
    /// <param name="aim">The aim's index in the document's <c>aims</c>.</param>
    /// <param name="target">Which placement a removal or move acts on.</param>
    /// <param name="body">The body's literal key, or the live indirection that computes it.</param>
    /// <param name="members">A move's new x, y, z, yaw and scale, each compiled or <see langword="null"/> to keep the
    /// placement's own.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldAimEditEffect(WorldAimEdit edit, int aim, WorldAimTarget target, (CellKey Key, CompiledCellRef? KeyFrom) body, IReadOnlyList<CompiledProgram?> members, string describe)
        : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        ArgumentNullException.ThrowIfNull(argument: members);

        Aim = aim;
        Edit = edit;
        Target = target;

        var sources = new List<EffectSource> { EffectSource.Key(keyFrom: body.KeyFrom, literal: body.Key) };
        var positions = new int[members.Count];

        for (var index = 0; (index < members.Count); index++) {
            positions[index] = ((members[index] is { } program) ? sources.Count : -1);
            if (members[index] is { } member) { sources.Add(item: EffectSource.Expression(kind: CellKind.Fixed, program: member)); }
        }
        MemberSources = positions;
        m_sources = [.. sources];
    }

    /// <summary>Gets the aim's index in the document's <c>aims</c>.</summary>
    public int Aim { get; }
    /// <summary>Gets what the edit does.</summary>
    public WorldAimEdit Edit { get; }
    /// <summary>Gets the position among the sources of each of a move's x, y, z, yaw and scale, or -1 for one kept.</summary>
    public IReadOnlyList<int> MemberSources { get; }
    /// <summary>Gets which placement a removal or move acts on.</summary>
    public WorldAimTarget Target { get; }
    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets what firing needs: the row is committed with the firing, as one unit with its other rows.</summary>
    public override EffectNeeds Needs => (EffectNeeds.Irreversible | EffectNeeds.Transactional);
    /// <inheritdoc/>
    public override bool SubmitsMutation => true;

    /// <inheritdoc/>
    // The document write every mutation pays, a held creation's solid at a few shapes' scale, and the aim's solve.
    public override RuleWork Cost(IRuleCostContext context) => ((WorldPlacementEffectCost.DocumentCost + 512L) + WorldAimFacts.SolveCost);
}
/// <summary>Writes one cell of a state row as a body's own edit (<see cref="WorldEffect.EditState"/>): the server submits
/// the write as a mutation under the principal that drives the body, with the firing's other document rows, so the
/// principal's grant over the row admits it and its <c>world.undo</c> takes it back.</summary>
public sealed class WorldStateEditEffect : WorldFactEffect {
    private readonly EffectSource[] m_sources;

    /// <summary>The position of the body's index among the sources.</summary>
    public const int BodySource = 0;
    /// <summary>The position of the written value among the sources.</summary>
    public const int ValueSource = 1;

    /// <summary>Initializes the effect.</summary>
    /// <param name="row">The written row's name.</param>
    /// <param name="rowOrdinal">The written row's catalog ordinal.</param>
    /// <param name="cell">The written cell's key.</param>
    /// <param name="kind">The row's kind, which the value is encoded in.</param>
    /// <param name="body">The body's literal key, or the live indirection that computes it.</param>
    /// <param name="value">The compiled value.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldStateEditEffect(string row, int rowOrdinal, string cell, CellKind kind, (CellKey Key, CompiledCellRef? KeyFrom) body, CompiledProgram value, string describe)
        : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        ArgumentNullException.ThrowIfNull(argument: value);

        Cell = cell;
        Kind = kind;
        Row = row;
        RowOrdinal = rowOrdinal;
        m_sources = [EffectSource.Key(keyFrom: body.KeyFrom, literal: body.Key), EffectSource.Expression(kind: ((kind == CellKind.Bool) ? CellKind.Int : kind), program: value)];
    }

    /// <summary>Gets the written cell's key.</summary>
    public string Cell { get; }
    /// <summary>Gets the row's kind, which the value is encoded in.</summary>
    public CellKind Kind { get; }
    /// <summary>Gets the written row's name.</summary>
    public string Row { get; }
    /// <summary>Gets the written row's catalog ordinal.</summary>
    public int RowOrdinal { get; }
    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <inheritdoc/>
    /// <remarks>The write lands with the firing's commit, through the row's own write door, whose refusal rewinds the
    /// firing, so the row is written by the firing as any state effect's is.</remarks>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(IsSet: true, Key: default, RowOrdinal: RowOrdinal));
    }
    /// <summary>Gets what firing needs: the write is committed with the firing, as one unit with its other rows.</summary>
    public override EffectNeeds Needs => (EffectNeeds.Irreversible | EffectNeeds.Transactional);
    /// <inheritdoc/>
    public override bool SubmitsMutation => true;

    /// <inheritdoc/>
    // The document write every mutation pays and the one cell it carries.
    public override RuleWork Cost(IRuleCostContext context) => (WorldPlacementEffectCost.DocumentCost + 1L);
}
/// <summary>Emits a gameplay cue.</summary>
public sealed class WorldCueEffect : WorldFactEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="cue">The cue name.</param>
    /// <param name="payload">The cue payload, or <see langword="null"/>.</param>
    /// <param name="body">The addressed body — its literal key, or the live indirection that computes it — or
    /// <see langword="null"/> for a cue about no body.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="argument">The optional compiled integer argument.</param>
    public WorldCueEffect(string cue, string? payload, (CellKey Key, CompiledCellRef? KeyFrom)? body, string describe, CompiledProgram? argument = null)
        // A cue whose body is absent is not emitted and refuses nothing; the delivery admits a body cue only to a
        // recipient whose snapshot carries the body.
        : base(describe: describe, reach: WorldDisclosureReach.None) {
        Body = body;
        Cue = cue;
        Payload = payload;
        Argument = argument;
        m_sources = [.. (body is { } address ? new[] { EffectSource.Key(keyFrom: address.KeyFrom, literal: address.Key) } : []),
            .. (argument is null ? [] : new[] { EffectSource.Expression(program: argument, kind: CellKind.Int) })];
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the addressed body's index among the sources, present only when the cue names a
    /// body.</summary>
    public const int BodySource = 0;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the cue name.</summary>
    public string Cue { get; }
    /// <summary>Gets the addressed body, or <see langword="null"/> for a cue about no body. One value carries both
    /// spellings, so a live key is resolved exactly when a literal one is.</summary>
    public (CellKey Key, CompiledCellRef? KeyFrom)? Body { get; }
    /// <summary>Gets the cue payload, or <see langword="null"/>.</summary>
    public string? Payload { get; }
    /// <summary>Gets the optional argument program.</summary>
    public CompiledProgram? Argument { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        CompiledCellRef.CollectReference(into: into, reference: Body?.KeyFrom);
        RuleDataflow.CollectExpression(into: into, tokens: Argument);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => Argument is { } argument
        ? 1L + RuleWorkBudget.ExpressionCost(argument, context) : 1L;
}
/// <summary>Teleports a body to a spawn point or a literal pose.</summary>
public sealed class WorldPoseEffect : WorldFactEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="spawnPoint">The spawn point's id, or empty for a literal pose.</param>
    /// <param name="index">The addressed body's literal index, or <c>-1</c>.</param>
    /// <param name="keyFrom">The addressed body's live indirection, or <see langword="null"/>.</param>
    /// <param name="pose">The literal pose, or <see langword="null"/>.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="keepVelocity">Whether the body keeps its velocity through the jump rather than arriving at
    /// rest.</param>
    public WorldPoseEffect(string spawnPoint, int index, CompiledCellRef? keyFrom, CompiledWorldPose? pose, string describe, bool keepVelocity = false) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        KeepVelocity = keepVelocity;
        Index = index;
        KeyFrom = keyFrom;
        Pose = pose;
        SpawnPoint = spawnPoint;
        m_sources = ((keyFrom is null)
            ? []
            : [EffectSource.Key(keyFrom: keyFrom, literal: default)]);
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the addressed body's index among the sources, present only for a live key.</summary>
    public const int BodySource = 0;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the addressed body's literal index, or <c>-1</c>.</summary>
    public int Index { get; }
    /// <summary>Gets the addressed body's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets the literal pose, or <see langword="null"/>.</summary>
    public CompiledWorldPose? Pose { get; }
    /// <summary>Gets the spawn point's id, or empty for a literal pose.</summary>
    public string SpawnPoint { get; }
    /// <summary>Gets whether the body keeps its velocity through the jump; by default it arrives at rest.</summary>
    public bool KeepVelocity { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;


    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => CompiledCellRef.CollectReference(
        into: into,
        reference: KeyFrom
    );
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
}
/// <summary>Applies a body motion operation to a world-addressed body.</summary>
public sealed class WorldBodyMotionEffect : WorldFactEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="key">The addressed body's literal key, or the invalid default.</param>
    /// <param name="keyFrom">The addressed body's live indirection, or <see langword="null"/>.</param>
    /// <param name="action">The compiled action.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldBodyMotionEffect(CellKey key, CompiledCellRef? keyFrom, WorldBodyAction action, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        Action = action;
        Key = key;
        KeyFrom = keyFrom;
        m_sources = (DesignatesBody(action: action)
            ? [EffectSource.Key(keyFrom: keyFrom, literal: key), EffectSource.Key(keyFrom: action.TargetKeyFrom, literal: action.TargetKey)]
            : (action.Point is { IsComputed: true } point)
                ? [
                    EffectSource.Key(keyFrom: keyFrom, literal: key),
                    EffectSource.Expression(kind: CellKind.Fixed, program: point.X!),
                    EffectSource.Expression(kind: CellKind.Fixed, program: point.Y!),
                    EffectSource.Expression(kind: CellKind.Fixed, program: point.Z!),
                ]
                : [EffectSource.Key(keyFrom: keyFrom, literal: key)]);
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the addressed body's index among the sources.</summary>
    public const int BodySource = 0;
    /// <summary>The position of the designated body's index among the sources, present only for a designation of a
    /// body or a headed planar impulse, whose heading body it is.</summary>
    public const int TargetSource = 1;
    /// <summary>The position of the computed point's x axis among the sources, present only for a point designation
    /// whose offset is computed; its y and z axes follow.</summary>
    public const int PointSource = 1;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;

    // A designation of a body and a headed planar impulse each name a second body.
    private static bool DesignatesBody(WorldBodyAction action) => (((action.Operation == BodyMotionOp.Designate) && (action.Designation == WorldBodyDesignationKind.Body)) || action.Headed);

    /// <summary>Gets the compiled action.</summary>
    public WorldBodyAction Action { get; }
    /// <summary>Gets the addressed body's literal key, or the invalid default.</summary>
    public CellKey Key { get; }
    /// <summary>Gets the addressed body's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
        CompiledCellRef.CollectReference(
            into: into,
            reference: Action.TargetKeyFrom
        );
        if (Action.Point is { IsComputed: true } point) {
            RuleDataflow.CollectExpression(into: into, tokens: point.X);
            RuleDataflow.CollectExpression(into: into, tokens: point.Y);
            RuleDataflow.CollectExpression(into: into, tokens: point.Z);
        }
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => ((Action.Point is { IsComputed: true } point)
        ? (1L
            + RuleWorkBudget.ExpressionCost(point.X!, context)
            + RuleWorkBudget.ExpressionCost(point.Y!, context)
            + RuleWorkBudget.ExpressionCost(point.Z!, context))
        : 1L);
}
/// <summary>Holds or releases a world-addressed body's producer (<see cref="WorldEffect.HoldProducer"/>,
/// <see cref="WorldEffect.ReleaseProducer"/>).</summary>
public sealed class WorldProducerHoldEffect : WorldFactEffect {
    /// <summary>Initializes a new instance of the <see cref="WorldProducerHoldEffect"/> class.</summary>
    /// <param name="key">The addressed body's literal key, or the invalid default.</param>
    /// <param name="keyFrom">The addressed body's live indirection, or <see langword="null"/>.</param>
    /// <param name="hold">Whether the effect holds the producer (<see langword="true"/>) or releases it.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldProducerHoldEffect(CellKey key, CompiledCellRef? keyFrom, bool hold, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        Hold = hold;
        KeyFrom = keyFrom;
        m_sources = [EffectSource.Key(keyFrom: keyFrom, literal: key)];
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the addressed body's index among the sources.</summary>
    public const int BodySource = 0;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets whether the effect holds the producer (<see langword="true"/>) or releases it.</summary>
    public bool Hold { get; }
    /// <summary>Gets the addressed body's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => CompiledCellRef.CollectReference(into: into, reference: KeyFrom);
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
}
/// <summary>Begins a carry between two world-addressed bodies (<see cref="WorldEffect.CarryBody"/>).</summary>
public sealed class WorldCarryEffect : WorldFactEffect {
    /// <summary>Initializes a new instance of the <see cref="WorldCarryEffect"/> class.</summary>
    /// <param name="carrier">The carrier's literal key, or the invalid default.</param>
    /// <param name="carrierFrom">The carrier's live indirection, or <see langword="null"/>.</param>
    /// <param name="target">The target's literal key, or the invalid default.</param>
    /// <param name="targetFrom">The target's live indirection, or <see langword="null"/>.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldCarryEffect(CellKey carrier, CompiledCellRef? carrierFrom, CellKey target, CompiledCellRef? targetFrom, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        CarrierFrom = carrierFrom;
        TargetFrom = targetFrom;
        m_sources = [EffectSource.Key(keyFrom: carrierFrom, literal: carrier), EffectSource.Key(keyFrom: targetFrom, literal: target)];
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the carrier's index among the sources.</summary>
    public const int CarrierSource = 0;
    /// <summary>The position of the target's index among the sources.</summary>
    public const int TargetSource = 1;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the carrier's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? CarrierFrom { get; }
    /// <summary>Gets the target's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? TargetFrom { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        CompiledCellRef.CollectReference(into: into, reference: CarrierFrom);
        CompiledCellRef.CollectReference(into: into, reference: TargetFrom);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 2L;
}
/// <summary>Releases what a world-addressed body carries and launches it in one operation
/// (<see cref="WorldEffect.ReleaseCarried"/>).</summary>
public sealed class WorldReleaseEffect : WorldFactEffect {
    /// <summary>Initializes a new instance of the <see cref="WorldReleaseEffect"/> class.</summary>
    /// <param name="key">The carrier's literal key, or the invalid default.</param>
    /// <param name="keyFrom">The carrier's live indirection, or <see langword="null"/>.</param>
    /// <param name="launch">The launch velocity in the carrier's frame, in metres a second.</param>
    /// <param name="launchTicks">How long a kinematic target's planar launch rides, in engine ticks.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldReleaseEffect(CellKey key, CompiledCellRef? keyFrom, FixedVector3 launch, ulong launchTicks, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        KeyFrom = keyFrom;
        Launch = launch;
        LaunchTicks = launchTicks;
        m_sources = [EffectSource.Key(keyFrom: keyFrom, literal: key)];
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the carrier's index among the sources.</summary>
    public const int BodySource = 0;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the carrier's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets the launch velocity in the carrier's frame, in metres a second.</summary>
    public FixedVector3 Launch { get; }
    /// <summary>Gets how long a kinematic target's planar launch rides, in engine ticks.</summary>
    public ulong LaunchTicks { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => CompiledCellRef.CollectReference(into: into, reference: KeyFrom);
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 2L;
}
/// <summary>Applies a rigid-body impulse to a live-resolved struck body, along a second live-resolved heading body's
/// own forward facing, scaled by a live state cell.</summary>
public sealed class WorldRigidImpulseEffect : WorldFactEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="target">The struck body.</param>
    /// <param name="heading">The heading body.</param>
    /// <param name="magnitude">The live magnitude operand.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldRigidImpulseEffect(WorldBodyRef target, WorldBodyRef heading, CompiledValueSource magnitude, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        Heading = heading;
        Magnitude = magnitude;
        Target = target;
        m_sources = [magnitude.AsEffectSource(CellKind.Fixed) ?? EffectSource.Expression([new CompiledExpressionToken(ExpressionOp.Constant, Constant: magnitude.RawValue)], CellKind.Fixed)];
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the impulse magnitude among the sources.</summary>
    public const int MagnitudeSource = 0;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the heading body.</summary>
    public WorldBodyRef Heading { get; }
    /// <summary>Gets the live magnitude operand.</summary>
    public CompiledValueSource Magnitude { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;
    /// <summary>Gets the struck body.</summary>
    public WorldBodyRef Target { get; }


    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        Magnitude.CollectReads(into: into);
        foreach (var body in (ReadOnlySpan<WorldBodyRef>)[Target, Heading]) {
            if ((body.Kind is CompiledBodyRefKind.Cell or CompiledBodyRefKind.ArgMax or CompiledBodyRefKind.ArgMin) && (body.RowOrdinal >= 0)) {
                into.Add(item: new CellAccess(Key: default, RowOrdinal: body.RowOrdinal));
            }
        }
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (1L + Magnitude.Cost(context: context));
}
/// <summary>Paints a lattice field cell or the cube around it.</summary>
public sealed class WorldPaintFieldEffect : WorldFactEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="paint">The compiled paint.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldPaintFieldEffect(CompiledWorldFieldPaint paint, string describe) : base(describe: describe, reach: WorldDisclosureReach.Fields) => Paint = paint;

    /// <summary>Gets the compiled paint.</summary>
    public CompiledWorldFieldPaint Paint { get; }
    /// <inheritdoc/>
    public override bool SubmitsMutation => false;


    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) {
        var diameter = ((2L * Paint.Radius) + 1L);

        return (1L + ((diameter * diameter) * diameter));
    }
}
/// <summary>Writes one <c>state.body</c> counter of a world-addressed body, in the arena's participant lane.</summary>
/// <remarks>The lane cell is an arena row, so this arm is rewound by the firing's own scope and declares nothing. A
/// <c>bodyState</c> read is a fact rather than a row read, so the write declares no row either.</remarks>
public sealed class WorldBodyStateEffect : WorldFactEffect, IValueSourcedEffect, IFactSettingEffect {
    /// <summary>Initializes a new instance of the <see cref="WorldBodyStateEffect"/> class.</summary>
    /// <param name="key">The addressed body's literal key, or the invalid default.</param>
    /// <param name="keyFrom">The addressed body's live indirection, or <see langword="null"/>.</param>
    /// <param name="slot">The register's slot in the world's action-state register file.</param>
    /// <param name="source">The compiled value source, in raw <see cref="FixedQ4816"/> bits.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldBodyStateEffect(CellKey key, CompiledCellRef? keyFrom, int slot, in CompiledValueSource source, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        Key = key;
        KeyFrom = keyFrom;
        Slot = slot;
        Source = source;
        m_sources = BodyValueSources(key: key, keyFrom: keyFrom, kind: CellKind.Fixed, source: in source);
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the addressed body's index among the sources.</summary>
    public const int BodySource = 0;
    /// <summary>The position of the value among the sources, present only for a value that is not a literal.</summary>
    public const int ValueSource = 1;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the addressed body's literal key, or the invalid default.</summary>
    public CellKey Key { get; }
    /// <summary>Gets the addressed body's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets what firing needs: the lane cell it writes is an arena row the firing's scope rewinds.</summary>
    public override EffectNeeds Needs => EffectNeeds.None;
    /// <summary>Gets the register's slot in the world's action-state register file.</summary>
    public int Slot { get; }
    /// <summary>Gets the compiled value source.</summary>
    public CompiledValueSource Source { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        Source.CollectReads(into: into);
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
    }
    /// <inheritdoc/>
    /// <remarks>Against a world document, a register the firing's commit derives from adds what that commit spends: an
    /// input-selection register (an input mode family's body-state selector, or the kit assignment's selector)
    /// revalidates and resynchronizes the written body's routing owner, one pass over the input families and the kit
    /// selection each, and a register the population derives a body's scale, kit or look from resyncs the written
    /// body.</remarks>
    public override RuleWork Cost(IRuleCostContext context) => ((1L + Source.Cost(context: context)) + CommitCost(context: context));
    /// <inheritdoc/>
    public bool Writes(ICompiledFact fact) => (fact is WorldBodyFactOperand { Payload: BodyStateOperand state } && (state.Slot == Slot));
    /// <inheritdoc/>
    /// <remarks>Exact for a counter written to the body bound to <c>$each</c> and read for that body, when every
    /// value the source can answer lies inside what the register keeps (<see cref="WorldBodyStateReads.TryCounterBounds"/>,
    /// against <see cref="RuleBounds"/> of the source): <c>WorldBody.ApplyRuleState</c> stores a counter's value as
    /// written unless its envelope clamps or replaces it, and a timer's presented value ages with time.</remarks>
    public bool SetsExactly(ICompiledFact fact, RuleCompileContext context) {
        if ((fact is not WorldBodyFactOperand { Payload: BodyStateOperand state }) || (state.Slot != Slot) || (KeyFrom is not { IsEach: true }) || (context is not WorldFactsCompileContext { Definition: var definition })) { return false; }
        if ((state.Kind != ActionStateKind.Counter) || (state.Body.Kind != CompiledBodyRefKind.Binding) || (((BoundKey)state.Body.Index) != BoundKey.Each)) { return false; }

        return (WorldBodyStateReads.TryCounterBounds(definition: definition, keeps: out var keeps, reads: out _, slot: Slot) &&
            (keeps.IsUnbounded || RuleBounds.Of(context: context, kind: CellKind.Fixed, source: Source).Within(envelope: in keeps)));
    }

    private long CommitCost(IRuleCostContext context) {
        if (context is not WorldFactsCompileContext { Definition: var definition }) { return 0L; }
        var bodyState = definition.BodyState;
        var identityState = definition.IdentityState;

        if ((Slot < 0) || (Slot >= (bodyState.Count + identityState.Count))) { return 0L; }
        var name = ((Slot < bodyState.Count) ? bodyState[Slot].Name : identityState[(Slot - bodyState.Count)].Name);
        var kit = Names(selectors: definition.Assignment.Selectors, name: name);
        var catalog = WorldInputCatalog.For(definition: definition);
        var selects = kit;

        foreach (var selector in catalog.Selectors) {
            selects |= ((selector.Kind == WorldInputModeSelectorKind.BodyState) && (selector.Name == name));
        }
        var cost = (selects ? (2L * (catalog.Selectors.Length + 1L)) : 0L);

        if (kit || (definition.Population.Scale == name) || Names(selectors: definition.LookAssignment.Selectors, name: name)) {
            // The commit resyncs the written body alone (WorldPopulation.SyncBodyCells): its size, and for each
            // assignment a walk of every selector's cases and of the row table the matching case names.
            cost += ((1L + SelectCost(rows: definition.Kits.Count, selectors: definition.Assignment.Selectors)) + SelectCost(rows: definition.Looks.Count, selectors: definition.LookAssignment.Selectors));
        }
        return cost;

        static bool Names(IReadOnlyList<WorldRowSelector> selectors, string name) {
            foreach (var selector in selectors) {
                if (selector.BodyState == name) { return true; }
            }
            return false;
        }
        static long SelectCost(IReadOnlyList<WorldRowSelector> selectors, int rows) {
            var cases = 0L;

            foreach (var selector in selectors) { cases += selector.Cases.Count; }
            return ((selectors.Count == 0) ? 0L : (cases + rows));
        }
    }
}
/// <summary>Writes one fact on the identity a world-addressed body drives under — the body's lane cell and the
/// identity's persisted row together.</summary>
/// <remarks>The lane cell is an arena row, so this arm is rewound by the firing's own scope and declares
/// nothing.</remarks>
public sealed class WorldIdentityFactEffect : WorldFactEffect, IValueSourcedEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="key">The addressed body's literal key, or the invalid default.</param>
    /// <param name="keyFrom">The addressed body's live indirection, or <see langword="null"/>.</param>
    /// <param name="fact">The fact key on the identity's row.</param>
    /// <param name="laneOrdinal">The identity lane row's catalog ordinal.</param>
    /// <param name="source">The compiled value source.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public WorldIdentityFactEffect(CellKey key, CompiledCellRef? keyFrom, CellName fact, int laneOrdinal, in CompiledValueSource source, string describe) : base(describe: describe, reach: WorldDisclosureReach.Bodies) {
        Fact = fact;
        Key = key;
        KeyFrom = keyFrom;
        LaneOrdinal = laneOrdinal;
        Source = source;
        m_sources = BodyValueSources(key: key, keyFrom: keyFrom, kind: CellKind.Int, source: in source);
    }

    private readonly EffectSource[] m_sources;

    /// <summary>The position of the addressed body's index among the sources.</summary>
    public const int BodySource = 0;
    /// <summary>The position of the value among the sources, present only for a value that is not a literal.</summary>
    public const int ValueSource = 1;

    /// <inheritdoc/>
    public override EffectSource[] Sources => m_sources;
    /// <summary>Gets the fact key on the identity's row.</summary>
    public CellName Fact { get; }
    /// <summary>Gets the addressed body's literal key, or the invalid default.</summary>
    public CellKey Key { get; }
    /// <summary>Gets the addressed body's live indirection, or <see langword="null"/>.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets the identity lane row's catalog ordinal.</summary>
    public int LaneOrdinal { get; }
    /// <summary>Gets what firing needs: the lane cell it writes is an arena row the firing's scope rewinds.</summary>
    public override EffectNeeds Needs => EffectNeeds.None;
    /// <summary>Gets the compiled value source.</summary>
    public CompiledValueSource Source { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        Source.CollectReads(into: into);
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            IsSet: true,
            Key: default,
            RowOrdinal: LaneOrdinal
        ));
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (512L + Source.Cost(context: context));
}
