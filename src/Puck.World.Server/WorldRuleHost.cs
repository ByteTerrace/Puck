using Puck.Maths;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The rule facade of <see cref="WorldServer"/>, and the rule evaluator's host: the compiled rules,
/// groups, interactions and tables, their edge latches, the decision, pattern, identity-fact and influence-fact
/// runtimes, the queries, the trace and the world's own effect arms. The arena is the store every read and write
/// addresses, and the world facts only the server can answer reach a fact as the facet its declaration names.</summary>
public sealed partial class WorldRuleHost : IStateReader, IEffectHost, IArenaTransformHost, IArenaUndoHost, IRuleOwner, IRuleRefusalSink, IWorldFacts, ILiveBodies, IWorldPlayers, IWorldInputEvents, IWorldRegionOccupants {
    private readonly List<int> m_occupantScratch = [];

    /// <inheritdoc/>
    public void CollectRegionOccupants(string placementId, int priced, List<CellKey> into) {
        m_occupantScratch.Clear();

        var inside = Host.Events.CollectOccupants(into: m_occupantScratch, placementId: placementId);

        if (inside > priced) {
            WorldTickWork.Process.Add(amount: (inside - priced), kind: WorldTickWork.RegionSweepOverflow);
        }
        foreach (var body in m_occupantScratch) {
            if (Arena.Keys.TryResolveIndex(index: body, key: out var key)) { into.Add(item: key); }
        }
    }
    /// <inheritdoc/>
    public FactRead ScheduleRegionOccupancy(string placementId) => new(Body: WatchRegion(placementId: placementId), Source: OccupancySource);
    /// <inheritdoc/>
    public void CollectInputEvents(WorldInputOwnerReference reference, List<CellKey> into) {
        if (!TryInputOwner(owner: out var owner, principal: out _, reference: reference)) { return; }
        for (var index = 0; (index < owner!.Count); index++) {
            var record = owner.Record(index: index);

            if ((record.Epoch == owner.Epoch) && (record.Admission.Tick == Host.Input.Interval.Tick) && Arena.Keys.TryResolveIndex(index: index, key: out var key)) { into.Add(item: key); }
        }
    }
    /// <inheritdoc/>
    public long InputEventGeneration(WorldInputOwnerReference reference, CellKey key) {
        if (!TryInputOwner(owner: out var owner, principal: out _, reference: reference) || !Arena.Keys.TryCandidateIndex(index: out var index, key: key) || (index >= owner!.Count)) { return 0; }
        return checked((long)owner.Record(index: index).Id);
    }
    /// <inheritdoc/>
    public Fact Read(WorldInputOperand operand) {
        if (!TryInputOwner(operand.Owner, out var principal, out var owner)) {
            return ((operand.Facet is WorldInputFacet.Edge or WorldInputFacet.Match) ? Fact.Finite(kind: CellKind.Bool, value: 0) : Fact.Absent(kind: operand.ValueKind));
        }
        var policy = (Host.Document.Definition.InputHistory?.Judgement ?? WorldInputJudgement.Capture);

        if (operand.Pattern >= 0) {
            var matched = owner!.TryMatch(operand.Pattern, Host.Input.Interval, out var match);

            if (matched) {
                for (var index = 0; (index < owner.Count); index++) {
                    var matchedRecord = owner.Record(index: index);

                    if ((matchedRecord.Id >= match.First) && (matchedRecord.Id <= match.Last)) { Host.Input.ObserveActivation(principal, matchedRecord.Event.Activation); }
                }
            }
            if (operand.Facet == WorldInputFacet.Match) { return Fact.Finite(value: matched); }
            if (!matched) { return Fact.Absent(kind: operand.ValueKind); }
            return operand.Facet switch {
                WorldInputFacet.MatchFirst => Fact.Finite(checked((long)match.First), CellKind.Int),
                WorldInputFacet.MatchLast => Fact.Finite(checked((long)match.Last), CellKind.Int),
                WorldInputFacet.MatchFirstTick => Fact.Finite(checked((long)match.FirstTick), CellKind.Int),
                WorldInputFacet.MatchLastTick => Fact.Finite(checked((long)match.LastTick), CellKind.Int),
                WorldInputFacet.MatchFirstTime => Fact.Finite(value: match.FirstTime),
                WorldInputFacet.MatchLastTime => Fact.Finite(value: match.LastTime),
                _ => Fact.Absent(kind: operand.ValueKind),
            };
        }
        if (operand.Facet is WorldInputFacet.HeldSince or WorldInputFacet.HeldPress) {
            if (!owner!.TryHeld(channel: operand.Channel, hold: out var hold)) { return Fact.Absent(kind: operand.ValueKind); }
            Host.Input.ObserveActivation(principal, hold.Origin.Event.Activation);
            return ((operand.Facet == WorldInputFacet.HeldSince)
                ? Fact.Finite(value: hold.Origin.Time(policy: policy)) : Fact.Finite(checked((long)hold.Press), CellKind.Int));
        }
        var found = TryInputRecord(operand: operand, owner: owner!, record: out var record);

        if (found) { Host.Input.ObserveActivation(principal, record.Event.Activation); }
        if (operand.Facet == WorldInputFacet.Edge) { return Fact.Finite(value: found); }
        if (!found) { return Fact.Absent(kind: operand.ValueKind); }
        return operand.Facet switch {
            WorldInputFacet.Time => Fact.Finite(value: record.Time(policy: policy)),
            WorldInputFacet.Age => Fact.Finite(value: (Host.Input.Interval.Time(default) - record.Time(policy: policy))),
            WorldInputFacet.Tick => Fact.Finite(checked((long)record.Admission.Tick), CellKind.Int),
            WorldInputFacet.Value => Fact.Finite(record.Event.RawValue, operand.ValueKind),
            _ => Fact.Absent(kind: operand.ValueKind),
        };
    }

    private bool TryInputRecord(WorldInputOperand operand, WorldInputOwner owner, out WorldInputRecord record) {
        if (operand.Occurrence < 0) {
            var index = BoundEachIndex();

            record = ((((uint)index) < ((uint)owner.Count)) ? owner.Record(index: index) : default);
            return ((record.Id != 0) && (record.Epoch == owner.Epoch) && (record.Event.Channel == operand.Channel) && (record.Event.Kind == operand.Kind));
        }
        return owner.TryEvent(channel: operand.Channel, kind: operand.Kind, occurrence: operand.Occurrence, record: out record);
    }
    private bool TryInputOwner(WorldInputOwnerReference reference, out Puck.Commands.Principal principal, out WorldInputOwner? owner) {
        principal = reference.Principal;
        owner = null;
        if ((reference.Body is { } body) && !Host.Input.TryGetBodyOwner(body: ResolveBodyRef(bodyRef: body), principal: out principal)) { return false; }
        return Host.Input.TryGet(input: out owner, principal: principal);
    }

    // The compiled `rules` section, adopted by Install on every recompile from the same WorldFactsCompiler path the
    // validator already ran over the candidate. Recomputed unconditionally: rules and state rows are both
    // small-capacity sections, so there is no AffectsRules classification predicate earning its keep here.
    private CompiledRule[] m_rules = [];
    private CompiledRuleGroup[] m_groups = [];
    // The members of m_rules no group of m_groups claims. A claimed rule runs only under its group's pass or
    // cursor, so the direct evaluation pass walks this array and the group pass walks m_groups; walking m_rules
    // in both would fire every member twice per tick. m_rules stays whole because a group's Members index it,
    // and because admission, the latch prune, the trace and the decision freeze all speak of every rule.
    private CompiledRule[] m_ungroupedRules = [];
    private readonly RuleGroupState m_groupState = new();
    private CompiledTable[] m_tables = [];
    // The EDGE latch, keyed by rule name and deliberately OUTSIDE m_rules: a rule's own effect installs a new
    // definition, which recompiles m_rules, so a latch living in the compiled record would clear itself every time it
    // fired — which is exactly the 503-entries-in-500-ticks shape edge mode exists to close. Surviving names keep
    // their bit across an edit's install (ContinueLatches); vanished names are dropped.
    private readonly RuleLatch m_ruleGateHeld = new();
    // The compiled `interactions` section — a SECOND compiled array, evaluated after m_rules (see
    // EvaluateWorldRules), never merged into it: an interaction desugars into a synthesized WorldRule and rides the
    // SAME per-rule evaluation, but interactions occupy their OWN name namespace (WorldInteraction.Name), so a
    // shared latch dictionary would risk aliasing a rule and an interaction that happen to share a name.
    private CompiledRule[] m_interactions = [];
    // The interaction family's own EDGE latch — the SAME shape m_ruleGateHeld is, kept separate for the identical
    // aliasing reason m_interactions itself is kept separate from m_rules.
    private readonly RuleLatch m_interactionGateHeld = new();

    // The state library's evaluator over this server as its host : the loop, the edge
    // latching, the trace, the refusal ledger, and every state-neutral effect's firing.
    private readonly RuleEvaluator m_evaluator;

    // Reused carrier/key scratch for rule evaluation: left (and forEach keys) and right, both live during one
    // distance interaction.
    private readonly List<int> m_carrierScratchLeft = [];
    private readonly List<int> m_carrierScratchRight = [];
    // A distance interaction's nearest-neighbour selection, ascending by distance then index (WorldInteraction.Neighbours).
    private readonly FixedQ4816[] m_neighbourDistance = new FixedQ4816[WorldInteractionCapacity.MaxNeighbours];
    private readonly int[] m_neighbourIndex = new int[WorldInteractionCapacity.MaxNeighbours];
    // The engine's largest representable magnitude — the DELIBERATELY-INVERTED sentinel WorldRuleFacts.DistancePrefix's
    // own remarks explain: unlike $machine:/$region:, where zero is a correct neutral count for "nothing there",
    // distance's neutral-for-absence value must never read as "close", or a within-range gate (compareState against
    // lessOrEqual) would spuriously OPEN for a body reference that resolved to nothing.
    private static readonly FixedQ4816 NoBodyDistance = FixedQ4816.MaxValue;
    // WorldRuleFacts.UprightPrefix's rotated axis: a body's own local +Y before FixedOrientation is applied.
    private static readonly FixedVector3 LocalUp = new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.One,
        Z: FixedQ4816.Zero
    );
    // WorldRuleFacts.TargetPrefix's forward axis: a body's own local -Z, the advance direction, before its orientation.
    private static readonly FixedVector3 LocalForward = new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.Zero,
        Z: -FixedQ4816.One
    );

    private readonly WorldServer m_host;

    /// <inheritdoc/>
    public StateArena Arena => m_host.Arena;

    /// <summary>Gets the compiled rule groups.</summary>
    internal CompiledRuleGroup[] Groups => m_groups;

    /// <summary>Gets each open group's pass or step progress, the simulation state the checkpoint and the hash carry
    /// beside the latch.</summary>
    public RuleGroupState GroupState => m_groupState;
    /// <summary>Gets the counts of the work this host's rule evaluator has done, under the
    /// <see cref="RuleWorkKinds"/> kinds.</summary>
    public Puck.Abstractions.Counting.IWorkCounterSource RuleWork => m_evaluator;

    /// <summary>Gets the compiled <c>interactions</c> section — a second array evaluated after the rules, never
    /// merged into them: an interaction occupies its own name namespace.</summary>
    internal CompiledRule[] Interactions => m_interactions;
    /// <summary>Gets the interaction family's own edge latch.</summary>
    internal RuleLatch InteractionGateHeld => m_interactionGateHeld;
    /// <summary>Gets the edge latch keyed by rule name, deliberately outside the compiled rules so an install that
    /// recompiles them cannot clear it.</summary>
    internal RuleLatch RuleGateHeld => m_ruleGateHeld;

    /// <summary>Invalidates observations captured against a replaced arena while preserving edge latch state.</summary>
    internal void InvalidateArenaScheduling() {
        ConfigureGrowthAdmission();
        ForgetValueFacts();
        m_ruleGateHeld.InvalidateScheduler();
        m_interactionGateHeld.InvalidateScheduler();
    }

    /// <summary>Gets the compiled <c>rules</c> section, including every member a group claims.</summary>
    internal CompiledRule[] Rules => m_rules;

    /// <summary>Gets the server whose document, arena, entity table and narration every rule read and effect arm
    /// addresses.</summary>
    private WorldServer Host => m_host;

    private readonly RuleLocalScratch m_localValues = new();
    private readonly long[] m_hostPatternWord = new long[PatternCapacity.MaxWord];
    private readonly StateInstanceHandle[] m_instanceBindings = new StateInstanceHandle[StateCapacity.MaxInstanceBindings];

    private ulong m_hostEngineTick;
    private ulong m_hostTick;

    private int m_boundLeft = -1;
    private int m_boundRight = -1;

    /// <inheritdoc/>
    public Span<long> Locals => m_localValues.Values;
    /// <inheritdoc/>
    public void ReserveLocals(int count) => m_localValues.Reserve(count);
    /// <inheritdoc/>
    public long LocalValue(int ordinal) => m_localValues.Value(ordinal: ordinal);
    /// <inheritdoc/>
    public bool PendLocals(ulong pending, ILocalBinder binder) => m_localValues.Pend(binder: binder, pending: pending);
    /// <inheritdoc/>
    public ulong SettleLocals() => m_localValues.Settle();
    /// <inheritdoc/>
    public Span<StateInstanceHandle> InstanceBindings => m_instanceBindings;
    /// <inheritdoc/>
    public CellKey BoundEachKey { get; set; }
    /// <inheritdoc/>
    public CellKey BoundMemberKey { get; set; }
    /// <inheritdoc/>
    public CellKey BoundPreviousKey { get; set; }
    /// <inheritdoc/>
    public CellKey BoundTokenKey { get; set; }
    /// <inheritdoc/>
    public ulong EngineTick => m_hostEngineTick;
    /// <inheritdoc/>
    public Span<long> PatternWord => m_hostPatternWord;
    /// <inheritdoc/>
    public ulong Tick => m_hostTick;
    // IStateReader.Time carries a default body, so a narrower accessibility here rebinds silently to it and loses
    // this world's dynamics and rate.
    /// <inheritdoc/>
    public ArenaTime Time => new(
        Dynamics: Host.Configuration.Dynamics,
        EngineTick: m_hostEngineTick,
        Tick: m_hostTick,
        TicksPerSecond: Host.Configuration.SimulationRateHz
    );

    // Moves the tick pair every read answers as of, on this host and on the arena host that shares its arena.
    private void AdvanceHost(ulong tick, ulong engineTick) {
        BeginGrowthTick(engineTick: engineTick);
        m_hostEngineTick = engineTick;
        m_hostTick = tick;
        Host.ArenaHost.Advance(
            engineTick: engineTick,
            tick: tick
        );
    }

    /// <inheritdoc/>
    public int BoundIndex(BoundKey key) => (key switch {
        BoundKey.Each => BoundEachIndex(),
        BoundKey.Left => m_boundLeft,
        BoundKey.Right => m_boundRight,
        _ => -1,
    });

    /// <inheritdoc/>
    void IRuleRefusalSink.RefusalRecorded(in RuleRuntimeDiagnostic diagnostic) {
        var recorded = diagnostic;

        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(
                channel: "world.rule",
                text: $"[world.rule: effect refused ({recorded.Refusal}) — rule '{recorded.Rule}', '{recorded.Effect}': {recorded.Detail}; world.rule.failures carries the running count]"
            );
        }
    }
    // A decision evaluates on its own timers; an interaction evaluates once per bound carrier or pair, each through
    // the evaluator's own gate-and-fire under the latch binding the sweep chooses.
    bool IRuleOwner.TryEvaluateOwn(Puck.State.Rules.RuleEvaluator evaluator, CompiledRule rule, RuleLatch latch, RuleLatch.RuleState bindings, ulong stepTicks, out bool applied, out RuleOutcome outcome) {
        var world = ((CompiledWorldFactsRule)rule);

        if (world.Decision is not null) {
            outcome = EvaluateDecisionRule(
                applied: out applied,
                rule: world,
                stepTicks: stepTicks
            );

            return true;
        }
        if (world.Interaction is { } interaction) {
            outcome = EvaluateInteraction(
                applied: out applied,
                bindings: bindings,
                interaction: interaction,
                latch: latch,
                rule: world,
                stepTicks: stepTicks
            );

            return true;
        }

        applied = false;
        outcome = RuleOutcome.Idle;

        return false;
    }
    /// <inheritdoc/>
    bool IRuleOwner.Owns(CompiledRule rule) => (rule is CompiledWorldFactsRule { Decision: not null } or CompiledWorldFactsRule { Interaction: not null });

    /// <inheritdoc/>
    /// <remarks>A live body is one the population holds active, the same bodies <c>$population</c> counts.</remarks>
    public void CollectLiveBodies(List<int> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        var population = Host.Population;

        for (var index = 0; (index < population.Capacity); index++) {
            if (population.IsActive(index: index)) {
                into.Add(item: index);
            }
        }
    }
    /// <inheritdoc/>
    /// <remarks>A player's body is one <c>$channel:</c> reads input for (<see cref="WorldPopulation.IsHumanOccupied"/>).</remarks>
    public void CollectPlayers(List<CellKey> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        var population = Host.Population;

        for (var index = 0; (index < population.Capacity); index++) {
            if (population.IsHumanOccupied(bodyIndex: index) && Arena.Keys.TryResolveIndex(index: index, key: out var key)) {
                into.Add(item: key);
            }
        }
    }
    /// <inheritdoc/>
    public Fact Read(PopulationOperand operand) => Fact.Finite(
        kind: CellKind.Int,
        value: Host.Population.ActiveCount()
    );
    /// <inheritdoc/>
    public Fact Read(PhysicsQuiescentOperand operand) => Fact.Finite(
        kind: CellKind.Bool,
        value: (((operand.PlacementOrdinals is { } ordinals)
        ? Host.Population.RigidPlacementsQuiescent(placementOrdinals: ordinals)
        : Host.Population.RigidBodiesQuiescent(bodies: operand.Bodies))
        ? 1L
        : 0L)
    );
    /// <inheritdoc/>
    public Fact Read(ClockOperand operand) {
        if (operand.Input is not { } input) { return Fact.Finite(Host.ReadClock(facet: operand.Facet), CellKind.Int); }
        if (!TryInputOwner(input.Owner, out _, out var owner) || !TryInputRecord(operand: input, owner: owner!, record: out var record)) {
            return Fact.Absent(kind: CellKind.Fixed);
        }
        var capture = ((Host.Document.Definition.InputHistory?.Judgement ?? WorldInputJudgement.Capture) == WorldInputJudgement.Capture);
        var interval = (capture ? record.Capture : record.Admission);

        if (interval.Music is not { } music) { return Fact.Absent(kind: operand.ValueKind); }

        var offset = (capture ? record.Event.Offset : default);
        var calibration = (capture ? record.Calibration : default);

        return operand.Facet switch {
            ClockFacet.Beat => Fact.Finite(kind: CellKind.Int, value: music.NearestBeat(calibration: calibration, offset: offset)),
            ClockFacet.Bar => Fact.Finite(kind: CellKind.Int, value: music.NearestBar(calibration: calibration, offset: offset)),
            ClockFacet.BeatInBar => Fact.Finite(kind: CellKind.Int, value: music.NearestBeatInBar(calibration: calibration, offset: offset)),
            _ => Fact.Finite(value: music.PhaseError(calibration: calibration, offset: offset)),
        };
    }
    /// <inheritdoc/>
    public Fact Read(RegionOccupancyOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: Host.Events.OccupantCount(placementId: operand.PlacementId)
        );
    }
    /// <inheritdoc/>
    public Fact Read(MachineMemoryOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: (Host.Machines.TryPeek(
                address: operand.Address,
                screen: operand.Screen,
                value: out var raw
            )
                ? raw
                : (byte)0)
        );
    }
    /// <inheritdoc/>
    public Fact Read(ArgBodyOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: Host.ResolveArgBodyOrdinal(
                filterRowOrdinal: ((operand.FilterRow is not null)
                    ? OrdinalOf(handle: operand.FilterHandle)
                    : -1),
                op: operand.Reduce,
                rowOrdinal: OrdinalOf(handle: operand.StateHandle)
            )
        );
    }
    /// <inheritdoc/>
    public Fact Read(BodyDistanceOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(value: ReadBodyDistance(
            bodyA: ResolveBodyRef(bodyRef: operand.BodyA),
            bodyB: ResolveBodyRef(bodyRef: operand.BodyB)
        ));
    }
    /// <inheritdoc/>
    public Fact Read(LineOfSightOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Bool,
            value: (ReadBodyLineOfSight(
                indexA: ResolveBodyRef(bodyRef: operand.BodyA),
                indexB: ResolveBodyRef(bodyRef: operand.BodyB)
            )
                ? 1L
                : 0L)
        );
    }
    /// <inheritdoc/>
    public Fact Read(ParkedOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return ((Host.Population.ParkedRemainingTicks(
            index: ResolveBodyRef(bodyRef: operand.BodyA),
            tick: Tick
        ) is { } remaining)
            ? Fact.Finite(
                kind: CellKind.Int,
                value: remaining
            )
            : Fact.Forever(kind: CellKind.Int)
        );
    }
    /// <inheritdoc/>
    public Fact Read(UprightOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(value: ReadBodyUpright(index: ResolveBodyRef(bodyRef: operand.BodyA)));
    }
    /// <inheritdoc/>
    public Fact Read(BodyFactOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: (((Host.Body(index: ResolveBodyRef(bodyRef: operand.Body)) is { } factBody) && BodyFactVocabulary.Holds(
                facts: factBody.Facts,
                gate: operand.Fact
            ))
                ? 1L
                : 0L)
        );
    }
    /// <inheritdoc/>
    public Fact Read(BodyPositionOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        if (Host.Body(index: ResolveBodyRef(bodyRef: operand.Body)) is not { } body) {
            return Fact.Finite(value: FixedQ4816.Zero);
        }

        var vector = ((operand.Axis >= BodyPositionOperand.ForwardAxis)
            ? body.FixedOrientation.Rotate(vector: LocalForward)
            : body.FixedPosition);

        return Fact.Finite(value: (operand.Axis % BodyPositionOperand.ForwardAxis) switch {
            0 => vector.X,
            1 => vector.Y,
            _ => vector.Z,
        });
    }
    /// <inheritdoc/>
    public Fact Read(BodyKinematicsOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: operand.ValueKind,
            value: ((Host.Body(index: ResolveBodyRef(bodyRef: operand.Body)) is { } body) ? body.Kinematics.CellValue(witness: operand.Witness) : 0L)
        );
    }
    /// <inheritdoc/>
    /// <remarks>The firing is the body's step's own record (<see cref="WorldBody.TryReadFiring"/>), as that step left it
    /// this tick.</remarks>
    public Fact Read(BodyFiringOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var tick = 0UL;
        var fraction = FixedQ4816.Zero;
        var fired = ((Host.Body(index: ResolveBodyRef(bodyRef: operand.Body)) is { } body) &&
            body.TryReadFiring(channel: operand.Channel, fraction: out fraction, tick: out tick));

        return Fact.Finite(
            kind: operand.ValueKind,
            value: (operand.Time ? (fired ? fraction.Value : 0L) : (fired ? checked((long)tick) : -1L))
        );
    }
    /// <inheritdoc/>
    /// <remarks>The store read is the identity's as it stands: a record a firing earlier in this pass committed is
    /// already installed (<see cref="Committed"/>), as the version a schedule names for it says.</remarks>
    public Fact Read(IdentityRecordOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return operand.Answer(
            identity: Host.Body(index: ResolveBodyRef(bodyRef: operand.Body))?.Profile,
            slot: ((operand.Slot == IdentityRecordOperand.EachSlot) ? BoundEachIndex() : operand.Slot)
        );
    }
    /// <inheritdoc/>
    /// <remarks>Membership is read from the live document's <c>groups</c> section, under the principal the body's
    /// index stands for (<see cref="WorldPopulation.OccupantPrincipal"/>).</remarks>
    public Fact Read(GroupMemberOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var index = ResolveBodyRef(bodyRef: operand.Body);
        var member = (
            (index >= 0) &&
            Host.Population.IsActive(index: index) &&
            (Host.Document.Definition.Groups is { } section) &&
            (WorldGroup.Find(groups: section.Groups, id: operand.Group) is { } group) &&
            WorldGroup.HoldsLocal(members: group.Members, principal: Host.Population.OccupantPrincipal(index: index))
        );

        return Fact.Finite(kind: CellKind.Int, value: (member ? 1L : 0L));
    }
    /// <inheritdoc/>
    public Fact Read(NetOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var value = 0L;

        if (Host.Population.Nets.TryPanel(id: operand.PlacementId, panel: out var panel)) {
            value = operand.Reading switch {
                WorldNetReading.Deflection => panel.Net.MaxDeflection.Value,
                WorldNetReading.Awake => (panel.Net.Awake ? 1L : 0L),
                WorldNetReading.Holders => panel.Holders,
                WorldNetReading.Openness => panel.Net.Openness.Value,
                _ => panel.Pushers,
            };
        }
        return Fact.Finite(kind: operand.ValueKind, value: value);
    }
    /// <inheritdoc/>
    public Fact Read(EngagedOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: (Host.Engagement.Applies(
                bodyIndex: ResolveBodyRef(bodyRef: operand.Body),
                target: GrantSubject.Screen(index: operand.Screen)
            )
                ? 1L
                : 0L)
        );
    }
    /// <inheritdoc/>
    public Fact Read(BodyStateOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Fixed,
            value: WorldBodyStateReads.Presented(
                kind: operand.Kind,
                raw: Host.Population.ActionStateLane.Read(
                ordinal: ResolveBodyRef(bodyRef: operand.Body),
                slot: operand.Slot
            )
            )
        );
    }
    /// <inheritdoc/>
    public Fact Read(LinkStalenessOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: Host.Events.LinkStalenessTicks(adjacencyName: operand.AdjacencyName)
        );
    }
    /// <inheritdoc/>
    public Fact Read(ChannelOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(value: ReadChannelValue(
            bodyIndex: ResolveBodyRef(bodyRef: operand.Body),
            ordinal: operand.ChannelOrdinal
        ));
    }
    /// <inheritdoc/>
    public Fact Read(PointerOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: operand.ValueKind,
            value: ReadPointer(operand: operand)
        );
    }
    /// <inheritdoc/>
    public Fact Read(NearestOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: ResolveNearestBody(
                current: ((operand.Envelope?.Current is { } current) ? ResolveBodyRef(bodyRef: current) : -1),
                envelope: operand.Envelope,
                origin: ResolveBodyRef(bodyRef: operand.BodyA),
                tagRowOrdinal: OrdinalOf(handle: operand.StateHandle)
            )
        );
    }
    /// <inheritdoc/>
    public Fact Read(NavigationOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: Host.Population.NavigationFact(
                facet: operand.Facet,
                index: ResolveBodyRef(bodyRef: operand.BodyA)
            )
        );
    }
    /// <inheritdoc/>
    public Fact Read(ProducerOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: (((Host.Population.ProducerStandDown(index: ResolveBodyRef(bodyRef: operand.BodyA)) & operand.Reasons) != BodyProducerStandDown.None) ? 1L : 0L)
        );
    }
    /// <inheritdoc/>
    public Fact Read(CarryOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var party = ((Host.Body(index: ResolveBodyRef(bodyRef: operand.Body)) is { } body)
            ? ((operand.Party == CarryParty.Carrying) ? body.Carrying : body.CarriedBy)
            : null);

        return Fact.Finite(kind: CellKind.Int, value: (party ?? -1));
    }
    /// <inheritdoc/>
    public Fact Read(BoardCellOfOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var index = ResolveBodyRef(bodyRef: operand.BodyA);

        return Fact.Finite(
            kind: CellKind.Int,
            value: (((Host.Body(index: index) is { } body) && (WorldTopologyCompilation.Find(definition: Host.Definition, name: operand.Topology) is { } topology) && topology.TryCellOf(
                cell: out var cell,
                position: body.FixedPosition
            ))
                ? cell
                : -1)
        );
    }
    /// <inheritdoc/>
    public Fact Read(BoardSeatOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        return Fact.Finite(
            kind: CellKind.Int,
            value: ReadBoardSeat(operand: operand)
        );
    }
    /// <inheritdoc/>
    public int ResolveBody(in CompiledBodyRef bodyRef) => ResolveBodyRef(bodyRef: in bodyRef);
    /// <inheritdoc/>
    public CellKey PairKey(PairKeyFact key) {
        ArgumentNullException.ThrowIfNull(argument: key);

        var a = ResolveBodyRef(bodyRef: key.BodyA);
        var b = ResolveBodyRef(bodyRef: key.BodyB);

        return (((a < 0) || (b < 0))
            ? default
            : ResolvePairKey(a: a, b: b)
        );
    }
    /// <inheritdoc/>
    public bool TryReadHostOwnedCell(int rowOrdinal, int cell, out long value) {
        value = 0L;

        if (
            !TryHostOwnedField(
            field: out var field,
            rowOrdinal: rowOrdinal
        ) ||
            !Host.Population.TryFieldForRow(field: out var index, name: field, region: out var region) ||
            (((uint)cell) >= ((uint)region!.Lattice.CellCount))
        ) {
            return false;
        }

        value = region!.Lattice.Value(
            cell: cell,
            field: index
        ).Value;

        return true;
    }
    /// <inheritdoc/>
    public bool TryReadHostOwnedSlot(int rowOrdinal, out CellValue value) {
        value = default;

        return false;
    }

    // The field a host-owned row names, or null when the ordinal is not one this host serves.
    private bool TryHostOwnedField(int rowOrdinal, out string field) {
        field = string.Empty;

        if (
            (((uint)rowOrdinal) >= ((uint)Host.Arena.Catalog.Count)) ||
            !Host.Arena.Catalog.Descriptors[rowOrdinal].HostOwned
        ) {
            return false;
        }

        var descriptor = Host.Arena.Catalog.Descriptors[rowOrdinal];

        if (
            descriptor.Lane != StateLane.Document
        ) {
            return false;
        }

        field = descriptor.Name;

        return true;
    }
    // The participant index bound to $each: the iterated key spelled as a body index, or -1 when it is not one.
    private int BoundEachIndex() => (Host.Arena.Keys.TryCandidateIndex(
        index: out var index,
        key: BoundEachKey
    )
        ? index
        : -1
    );
    private static int OrdinalOf(StateHandle handle) => (handle.IsValid
        ? handle.Ordinal
        : -1
    );
    // A compiled reference names its cell key by text, resolved against the live key table at each read; an
    // ordinal-addressed one (WorldBodyRef) carries the key its compile interned. Both resolve through ResolveBody.
    private int ResolveBodyRef(in CompiledBodyRef bodyRef) => ResolveBody(
        index: bodyRef.Index,
        key: ((bodyRef.Kind != CompiledBodyRefKind.Cell)
            ? default
            : ((bodyRef.KeyBinding != BoundKey.None)
                ? Puck.State.Rules.RuleReads.KeyOf(binding: bodyRef.KeyBinding, keys: Host.Arena.Keys, reader: this)
                : (Host.Arena.Keys.TryResolve(
                    key: out var cellKey,
                    name: CellName.Parse(candidate: bodyRef.Key!)
                )
                    ? cellKey
                    : default))),
        kind: bodyRef.Kind,
        placementOrdinals: bodyRef.PlacementOrdinals,
        rowOrdinal: OrdinalOf(handle: bodyRef.Handle)
    );
    private int ResolveWorldBodyRef(WorldBodyRef bodyRef) => ResolveBody(
        index: bodyRef.Index,
        key: ((bodyRef.KeyBinding != BoundKey.None)
            ? Puck.State.Rules.RuleReads.KeyOf(binding: bodyRef.KeyBinding, keys: Host.Arena.Keys, reader: this)
            : bodyRef.Key),
        kind: bodyRef.Kind,
        placementOrdinals: bodyRef.PlacementOrdinals,
        rowOrdinal: bodyRef.RowOrdinal
    );
    // The one resolution of a body reference for the evaluation in flight, or -1. A cell reference whose key names
    // no interned key or no live value resolves no body.
    private int ResolveBody(CompiledBodyRefKind kind, int index, int rowOrdinal, CellKey key, IReadOnlyList<int>? placementOrdinals) => (kind switch {
        CompiledBodyRefKind.Literal => index,
        CompiledBodyRefKind.Binding => BoundIndex(key: ((BoundKey)index)),
        CompiledBodyRefKind.Cell => ((key.IsValid && Host.ReadArenaCell(
            key: key,
            rowOrdinal: rowOrdinal
        ).TryFinite(raw: out var raw))
        ? WorldBodiesLimits.BodyOfCell(capacity: Host.Population.Capacity, whole: (raw >> FixedQ4816.FractionBitCount))
        : -1),
        // 'placement:$each' names the placement whose id is the iterated key, which is what the compile-time
        // ordinal list is keyed by; a key naming no declared placement resolves no body.
        CompiledBodyRefKind.Placement => ((placementOrdinals is not null)
        ? Host.Population.BodyForPlacementOrdinal(ordinal: Host.PlacementOrdinalOf(id: (Host.Arena.Keys.TryGetName(
            key: BoundEachKey,
            name: out var placementName
        )
            ? placementName.Value
            : string.Empty)))
        : Host.Population.BodyForPlacementOrdinal(ordinal: index)),
        CompiledBodyRefKind.Chair => Host.Engagement.ChairHolder(chair: index),
        CompiledBodyRefKind.Strike => StrikeParty(party: ((StrikeParty)index)),
        _ => Host.ResolveArgBodyOrdinal(
        filterRowOrdinal: -1,
        op: ((kind == CompiledBodyRefKind.ArgMax)
        ? StateReduceOp.Max
        : StateReduceOp.Min),
        rowOrdinal: rowOrdinal
    ),
    });

    /// <summary>Initializes the rule host over the server it evaluates against.</summary>
    /// <param name="host">The owning server.</param>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> is <see langword="null"/>.</exception>
    internal WorldRuleHost(WorldServer host) {
        ArgumentNullException.ThrowIfNull(argument: host);

        m_host = host;
        m_evaluator = new RuleEvaluator(this, m_interactionGateHeld);
    }

    /// <summary>Adopts a fresh rule compilation — the rules, the ungrouped subset, the interactions, the groups and
    /// the tables — leaving the edge latches alone, and admits every adopted rule, interaction and group trigger
    /// against this host.</summary>
    /// <param name="compilation">The compilation to adopt.</param>
    /// <exception cref="ArgumentNullException"><paramref name="compilation"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">An adopted rule, interaction or group names a need this host
    /// cannot answer.</exception>
    internal void Install(WorldRuleCompilation compilation) {
        ArgumentNullException.ThrowIfNull(argument: compilation);
        m_growthCompilation = compilation;
        ConfigureGrowthAdmission();

        m_groups = compilation.Groups;
        m_interactions = compilation.Interactions;
        m_rules = compilation.Rules;
        m_tables = compilation.Tables;
        m_ungroupedRules = compilation.Ungrouped;
        m_allowance = Allowance(compilation: compilation);
        ForgetValueFacts();
        CompileCueReads();

        AdmitRules(
            rules: m_rules,
            subject: "rule"
        );
        AdmitRules(
            rules: m_interactions,
            subject: "interaction"
        );
        AdmitGroups(groups: m_groups);
    }
    /// <summary>Carries the edge latches across an arena install by its continuity: an edit keeps every entry, moving a
    /// rule binding to the ordinal its key name holds in <paramref name="arena"/>, and a load empties both latches, since
    /// the document's state replaced the state they judged.</summary>
    /// <param name="previous">The arena the entries were judged beside.</param>
    /// <param name="arena">The arena about to be live, which may be <paramref name="previous"/>.</param>
    /// <param name="continuity">The installing door's continuity.</param>
    internal void ContinueLatches(StateArena previous, StateArena arena, WorldArenaContinuity continuity) {
        if (continuity == WorldArenaContinuity.Load) {
            m_ruleGateHeld.Clear(journal: arena.Journal);
            m_interactionGateHeld.Clear(journal: arena.Journal);
            return;
        }

        m_ruleGateHeld.RemapKeys(from: previous.Keys, journal: arena.Journal, to: arena.Keys);
    }
    /// <summary>Drops every latched edge and group cursor whose compiled name the current compilation no longer
    /// carries. A surviving name keeps its bit.</summary>
    internal void PruneLatches() {
        m_groupState.Prune(compiled: m_groups);
        m_interactionGateHeld.Prune(compiled: m_interactions, journal: Arena.Journal);
        m_ruleGateHeld.Prune(compiled: m_rules, journal: Arena.Journal);
    }
}
