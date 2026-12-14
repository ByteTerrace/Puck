using System.Runtime.InteropServices;

namespace Puck.State.Rules;

/// <summary>What one evaluation of one rule did.</summary>
public enum RuleOutcome : byte {
    /// <summary>The gate closed, the edge was already held, or the firing moved nothing.</summary>
    Idle,

    /// <summary>The firing committed, or a Level firing proven to change nothing was not run again.</summary>
    Fired,

    /// <summary>An effect refused, so the firing's scope rewound and one refusal was counted.</summary>
    Refused,

    /// <summary>A step of the evaluation faulted, so the firing's scope rewound and its latch held. Distinct from
    /// <see cref="Refused"/>: a group's Skip policy skips a refusal and holds on a fault.</summary>
    Faulted,
}
/// <summary>What evaluating a rule's bound values answered. The zero value is <see cref="Faulted"/>, so a result nothing
/// set refuses.</summary>
public enum BindingsResult : byte {
    /// <summary>A binding overflowed, divided by zero or read a fact with no number: the evaluation decided nothing.</summary>
    Faulted = 0,

    /// <summary>A binding read an absence: this evaluation is closed, and nothing was decided.</summary>
    Absent,

    /// <summary>Every binding evaluated.</summary>
    Bound,
}
/// <summary>What a host implements to claim a rule kind only it can evaluate — a compiled record that widened
/// <see cref="CompiledRule"/> with a host concept. The host runs each evaluation back through
/// <see cref="RuleEvaluator.EvaluateOnce"/> under the latch bindings it chooses, so the edge latch, the trace and
/// the refusal ledger stay one mechanism.</summary>
public interface IRuleOwner {
    /// <summary>Evaluates a rule kind only the host understands.</summary>
    /// <param name="evaluator">The evaluator driving the family.</param>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="bindings">The already resolved state of this rule.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <param name="applied">Whether any effect moved the arena.</param>
    /// <param name="outcome">What the host's evaluations did as a whole, by the precedence
    /// <see cref="RuleEvaluator.Evaluate(CompiledRule[], RuleLatch, ulong, out bool)"/> aggregates by.</param>
    /// <returns><see langword="true"/> when the host evaluated the rule; <see langword="false"/> hands it to the
    /// library's own iterate-or-once evaluation.</returns>
    [Replaces(root: typeof(StateArena))]
    bool TryEvaluateOwn(RuleEvaluator evaluator, CompiledRule rule, RuleLatch latch, RuleLatch.RuleState bindings, ulong stepTicks, out bool applied, out RuleOutcome outcome);
    /// <summary>Returns whether <see cref="TryEvaluateOwn"/> claims a rule: the same answer it gives for that rule on
    /// every tick. The owner declares what its bindings depend on through <see cref="TryScheduleSet"/>.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <returns><see langword="true"/> when the host evaluates the rule itself.</returns>
    bool Owns(CompiledRule rule);
    /// <summary>Declares everything <see cref="TryEvaluateOwn"/> reads to choose the bindings it evaluates a rule
    /// under, so a due list can leave the rule unvisited while none of it moves.</summary>
    /// <param name="rule">A compiled rule the host owns.</param>
    /// <param name="set">The rule's binding set, declared into: each row at the reach the host reads it with, each
    /// host fact for the scope it reads.</param>
    /// <returns><see langword="true"/> when what was declared names every change to the bindings;
    /// <see langword="false"/>, the default, for a rule the host evaluates every tick.</returns>
    bool TryScheduleSet(CompiledRule rule, SweepSet.Builder set) => false;
}
/// <summary>Evaluates compiled rules over a host: gates in document order, edge latching per binding, bindings
/// computed before the gate, and one arena journal scope per firing. The evaluator is the evaluation in flight —
/// the bound iteration key and the rule's bound values — which it writes onto the host every operand reads
/// through.</summary>
/// <remarks>
/// <para>Rules in one tick are a sequence, not a simultaneous snapshot: a committed firing is visible to the next
/// rule's gate. Document order is what makes that deterministic.</para>
/// <para>The tick pair every read answers as of is the host's, never the evaluator's: a caller advances its host to
/// the tick it wants and then evaluates.</para>
/// </remarks>
public sealed partial class RuleEvaluator : Puck.Abstractions.Counting.IWorkCounterSource, ILocalBinder {
    private readonly IEffectHost m_host;
    private readonly IRuleOwner? m_owner;

    // The evaluation whose judged locals its gate computes on first read (PendLocals), and the first refusal one met.
    private CompiledRule? m_lazyRule;
    private RuleLatch? m_lazyLatch;
    private int m_lazyEntryIndex = -1;
    private bool m_lazyUseMemos;
    private RuleSchedule[]? m_lazySchedules;
    private long[]? m_lazyLocalTokens;
    private ulong m_lazyTick;
    private BindingsResult m_lazyRefusal;

    private Puck.Abstractions.Counting.WorkCount m_evaluations;
    private Puck.Abstractions.Counting.WorkCount m_firings;
    private Puck.Abstractions.Counting.WorkCount m_skips;
    // Whether the evaluation EvaluateOnceCore last ran must be judged again next tick whatever moves: a volatile
    // schedule, a Level gate that held, a refusal, or a trace. A due list keeps such a binding due.
    private bool m_rerun;
    // Whether any evaluation since a due list's visit began must be judged again next tick.
    private bool m_anyRerun;

    // The earliest deadline any verdict a due list's visit kept or captured must be judged again at.
    private ulong m_minWake = ulong.MaxValue;
    // Pure row membership depends only on the declared ordinals. Reuse the set
    // across rules over the same row or family, leaving host facts to the host.
    private readonly Dictionary<int, SweepSet> m_rowSets = [];
    private readonly Dictionary<RowFamily, SweepSet> m_familySets = [];
    private readonly List<int> m_bodyIndexScratch = [];
    private readonly List<CellKey> m_eachKeyScratch = [];
    // For a sweep over a row family, the family index of the member each key of m_eachKeyScratch was bound from.
    private readonly List<int> m_eachMemberScratch = [];
    private readonly List<StateInstanceHandle>?[] m_poolHandleScratch = new List<StateInstanceHandle>[StateCapacity.MaxInstanceBindings];
    private readonly List<CellAccess> m_readScratch = [];
    private readonly HashSet<CellAccess> m_readSeen = [];
    private readonly RuleNeedsBuilder m_needsScratch = new();
    private readonly List<int> m_writtenRows = [];

    private Puck.Abstractions.Counting.WorkCount m_settled;
    private Puck.Abstractions.Counting.WorkCount m_armed;
    // How many firings committed through this evaluator, by whichever door: what tells a firing that ran from one a
    // schedule answered for.
    private long m_firingsRun;
    // Whether the commit Commit last made did nothing on the host but close the arena's scope.
    private bool m_commitArenaOnly;
    // Whether the firing Commit last committed had queued an arm.
    private bool m_commitArmed;
    private bool[] m_writtenFlags = [];

    /// <summary>Initializes a new evaluator over a host.</summary>
    /// <param name="host">The host every read and write goes through.</param>
    /// <param name="additionalFamilies">Latches for additional due-list passes sharing this host's moved-fact feed.</param>
    public RuleEvaluator(IEffectHost host, params RuleLatch[] additionalFamilies) {
        ArgumentNullException.ThrowIfNull(argument: host);

        m_host = host;
        m_owner = (host as IRuleOwner);
        m_additionalFamilies = additionalFamilies;
        m_dueLists = new RuleDueList?[additionalFamilies.Length + 1];
        m_dueSteps = new ulong[additionalFamilies.Length + 1];
    }

    /// <inheritdoc/>
    string Puck.Abstractions.Counting.IWorkCounterSource.Name =>
        RuleWorkKinds.SourceName;
    /// <inheritdoc/>
    ReadOnlySpan<Puck.Abstractions.Counting.WorkKind> Puck.Abstractions.Counting.IWorkCounterSource.WorkKinds =>
        RuleWorkKinds.Kinds;

    /// <summary>Gets the cell key bound to <see cref="BoundKey.Each"/> for the evaluation in flight.</summary>
    public CellKey BoundEachKey => m_host.BoundEachKey;
    /// <summary>Gets the host every read and write goes through.</summary>
    public IEffectHost Host => m_host;

    /// <summary>Sets one public lexical instance register for a host-owned evaluation such as an interaction. The
    /// caller keeps it live through <see cref="EvaluateOnce"/> and clears it in a <see langword="finally"/> block.</summary>
    public bool TrySetInstanceBinding(int register, StateInstanceHandle handle) {
        var bindings = m_host.InstanceBindings;

        if (((uint)register) >= ((uint)bindings.Length)) {
            return false;
        }
        bindings[register] = handle;
        return true;
    }

    /// <inheritdoc/>
    bool Puck.Abstractions.Counting.IWorkCounterSource.TryRead(Puck.Abstractions.Counting.WorkKind kind, out long value) {
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Evaluations)) {
            value = m_evaluations.Value;

            return true;
        }
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Skips)) {
            value = m_skips.Value;

            return true;
        }
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Settled)) {
            value = m_settled.Value;

            return true;
        }
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Firings)) {
            value = m_firings.Value;

            return true;
        }
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Armed)) {
            value = m_armed.Value;

            return true;
        }
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Due)) {
            value = m_due.Value;

            return true;
        }
        if (ReferenceEquals(objA: kind, objB: RuleWorkKinds.Elided)) {
            value = m_elided.Value;

            return true;
        }

        value = 0L;

        return false;
    }

    /// <summary>Clears one lexical instance register after its owner finishes evaluating.</summary>
    public void ClearInstanceBinding(int register) {
        var bindings = m_host.InstanceBindings;

        if (((uint)register) < ((uint)bindings.Length)) {
            bindings[register] = default;
        }
    }

    /// <summary>Gets or sets whether a verdict whose schedule names every dependency, each at the version it was
    /// captured at, may stand without running again: a closed gate or a held Edge keeps its verdict without its
    /// bindings and gate, a Level firing that changed nothing is not fired again, an unchanged binding reuses its
    /// memoized value, and a due list visits only the rules and bindings something reached. Defaults to
    /// <see langword="true"/>. Off, every rule judges every binding in place every tick, which is the evaluation
    /// every one of those stands for: a replay or a law runs both and compares the state, so a kept verdict or an
    /// unvisited binding that would have answered otherwise shows as a difference.</summary>
    public bool SchedulingEnabled { get => (m_schedulingEnabled && (MemberScope is null)); set => m_schedulingEnabled = value; }
    private bool m_schedulingEnabled = true;
    /// <summary>Gets or sets the one family index a sweep over a row family binds, or <see langword="null"/> to bind every
    /// member: a search job for one member of a set of rules judges that member's bindings alone. A scope judges every
    /// binding it keeps in place (<see cref="SchedulingEnabled"/> reads <see langword="false"/>), since a due list
    /// visits every member's.</summary>
    public int? MemberScope { get; set; }

    /// <summary>Returns the read schedule this evaluator holds for a rule, deriving it when the rule has not been
    /// scheduled yet: what the measured sheet and <c>--why</c> print beside a rule's counts.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="latch">The family's edge latch, which holds the rule's state.</param>
    /// <returns>The schedule.</returns>
    public RuleSchedule ScheduleOf(CompiledRule rule, RuleLatch latch) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: latch);

        return Schedule(rule: rule, state: latch.Rule(name: rule.Name));
    }

    /// <summary>Returns the schedule a Level firing of a rule stands on once it has changed nothing: every row the
    /// firing reads or writes and every host fact it observes.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="latch">The family's edge latch, which holds the rule's state.</param>
    /// <returns>The schedule, or <see langword="null"/> for a rule whose firing is never taken as settled: an Edge,
    /// or a group rewind.</returns>
    public RuleSchedule? FiringScheduleOf(CompiledRule rule, RuleLatch latch) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: latch);

        var state = latch.Rule(name: rule.Name);

        _ = Schedule(rule: rule, state: state);

        return state.FiringSchedule;
    }

    // The program determines the reads. Only their interpretation (host fact addresses,
    // row traits and host-selected binding sets) can change while the program stands.
    internal readonly record struct Observations(CellAccess[] Reads, RuleNeeds Needs) {
        internal RuleSchedule Bind(IStateReader host, RuleSchedule? held, RuleDeadline? deadline = null, SweepSet? set = null, RuleSchedule? shareFrom = null) =>
            RuleSchedule.BuildCore(reads: Reads.AsSpan(), readsTick: Needs.ReadsTick, readsSearchPly: Needs.ReadsSearchPly, hostOwnedRows: Needs.HostOwnedRows, facts: Needs.FacetFacts, reader: host, hostDependent: out _, set: set, deadline: deadline, held: held, shareFrom: shareFrom);
    }

    internal sealed record ScheduleInputs(Observations? Check, Observations? Fire, Observations?[]? Locals);

    /// <summary>Gets the number of compiled rules walked to collect scheduling dependencies.</summary>
    public long ScheduleWalks { get; private set; }
    /// <summary>Gets the number of sweep declarations resolved for this evaluator.</summary>
    public long SweepBindings { get; private set; }

    private CellAccess[] DistinctScratch(CellAccess[]? existing = null) {
        var count = 0;

        for (var index = 0; (index < m_readScratch.Count); index++) {
            var access = m_readScratch[index];

            if (m_readSeen.Add(item: access)) {
                m_readScratch[count++] = access;
            }
        }
        m_readSeen.Clear();
        if (count == 0) { return []; }
        var span = CollectionsMarshal.AsSpan(list: m_readScratch)[..count];

        return (((existing is not null) && span.SequenceEqual(other: existing)) ? existing : span.ToArray());
    }

    private RuleSchedule Schedule(CompiledRule rule, RuleLatch.RuleState state) {
        var sameRule = ReferenceEquals(state.ScheduleRule, rule);
        var again = sameRule && ReferenceEquals(state.ScheduleEvaluator, this);
        var epoch = m_host.FactScheduleEpoch;

        if (again && state.ScheduleEpoch == epoch) { return state.Schedule!; }

        var sweepEpoch = m_host.SweepSetEpoch;

        if (again && state.FactInvariant) {
            var keptSet = ((state.SweepEpoch == sweepEpoch || (rule.Iteration is null && !rule.ForEachBodies && m_owner?.Owns(rule) != true))
                ? state.Schedule!.Set
                : SetOf(rule));
            var rebound = state.Schedule!.WithSet(set: keptSet);

            if (!ReferenceEquals(objA: rebound, objB: state.Schedule)) {
                state.Schedule = rebound;
                state.ScheduleToken = state.NextToken();
            }
            state.ScheduleEpoch = epoch;
            state.SweepEpoch = sweepEpoch;
            return rebound;
        }
        if (!sameRule || (state.Inputs is null)) {
            return WalkAndBindSchedule(again: again, epoch: epoch, rule: rule, state: state, sweepEpoch: sweepEpoch);
        }

        var inputs = state.Inputs;
        var deadline = rule.Gate.Deadline;
        var prevSchedule = (again ? state.Schedule : null);
        var set = again && (state.SweepEpoch == sweepEpoch ||
            (rule.Iteration is null && !rule.ForEachBodies && m_owner?.Owns(rule) != true))
            ? state.Schedule!.Set : SetOf(rule);
        var schedule = (inputs.Check is { } check
            ? check.Bind(m_host, prevSchedule, deadline, set)
            : prevSchedule!.WithSet(set: set));

        if (!ReferenceEquals(objA: schedule, objB: prevSchedule) || (state.ScheduleToken == 0L)) {
            state.ScheduleToken = state.NextToken();
        }

        var ruleLocals = rule.Locals;
        RuleSchedule[] locals;
        long[] localTokens;

        if (ruleLocals is not { Length: > 0 }) {
            locals = [];
            localTokens = [];
        } else {
            locals = (again ? state.LocalSchedules : new RuleSchedule[ruleLocals.Length]);
            localTokens = ((again && (state.LocalTokens.Length == locals.Length)) ? state.LocalTokens : new long[locals.Length]);
            for (var ordinal = 0; ordinal < locals.Length; ordinal++) {
                if (inputs.Locals?[ordinal] is not { } localInput) { continue; }
                var previousLocal = locals[ordinal];
                var boundLocal = localInput.Bind(m_host, previousLocal, shareFrom: schedule);

                locals[ordinal] = boundLocal;
                if (!ReferenceEquals(objA: boundLocal, objB: previousLocal) || (localTokens[ordinal] == 0L)) {
                    localTokens[ordinal] = state.NextToken();
                }
            }
        }

        var prevFiring = (again ? state.FiringSchedule : null);
        var firingSchedule = ((inputs.Fire is { } fire) ? fire.Bind(m_host, prevFiring, deadline, shareFrom: schedule) : prevFiring);

        if (firingSchedule is null) {
            state.FiringToken = 0L;
        } else if (!ReferenceEquals(objA: firingSchedule, objB: prevFiring) || (state.FiringToken == 0L)) {
            state.FiringToken = state.NextToken();
        }
        state.FiringSchedule = firingSchedule;
        state.Schedule = schedule;
        state.LocalSchedules = locals;
        state.LocalTokens = localTokens;
        state.ScheduleRule = rule;
        state.ScheduleEvaluator = this;
        state.ScheduleEpoch = epoch;
        state.SweepEpoch = sweepEpoch;
        return schedule;
    }

    private RuleSchedule WalkAndBindSchedule(CompiledRule rule, RuleLatch.RuleState state, bool again, int epoch, int sweepEpoch) {
        ScheduleWalks++;
        var needs = m_needsScratch;
        var deadline = rule.Gate.Deadline;
        var prevSchedule = (again ? state.Schedule : null);
        var set = again && (state.SweepEpoch == sweepEpoch ||
            (rule.Iteration is null && !rule.ForEachBodies && m_owner?.Owns(rule) != true))
            ? state.Schedule!.Set : SetOf(rule);

        needs.Clear();
        m_readScratch.Clear();
        try {
            RuleDataflow.CollectJudgement(rule, m_readScratch, needs, deadline);
            var schedule = RuleSchedule.BuildCore(
                deadline: deadline,
                facts: needs.FacetFacts,
                held: prevSchedule,
                hostDependent: out var checkHostDependent,
                hostOwnedRows: needs.HostOwnedRows,
                reader: m_host,
                reads: CollectionsMarshal.AsSpan(list: m_readScratch),
                readsSearchPly: needs.ReadsSearchPly,
                readsTick: needs.ReadsTick,
                set: set
            );
            Observations? checkObs = (checkHostDependent ? new Observations(DistinctScratch(), needs.Build()) : null);

            if (!ReferenceEquals(objA: schedule, objB: prevSchedule) || (state.ScheduleToken == 0L)) {
                state.ScheduleToken = state.NextToken();
            }

            var ruleLocals = rule.Locals;
            RuleSchedule[] locals;
            long[] localTokens;
            Observations?[]? localObs = null;

            if (ruleLocals is not { Length: > 0 }) {
                locals = [];
                localTokens = [];
            } else {
                locals = ((again && (state.LocalSchedules.Length == ruleLocals.Length)) ? state.LocalSchedules : new RuleSchedule[ruleLocals.Length]);
                localTokens = ((again && (state.LocalTokens.Length == locals.Length)) ? state.LocalTokens : new long[locals.Length]);
                for (var ordinal = 0; ordinal < ruleLocals.Length; ordinal++) {
                    var local = ruleLocals[ordinal];
                    var previousLocal = locals[ordinal];

                    needs.Clear();
                    RuleDataflow.CollectExpressionSchedulingFacts(local.Expression, needs);
                    var boundLocal = RuleSchedule.BuildCore(
                        facts: needs.FacetFacts,
                        held: previousLocal,
                        hostDependent: out var localHostDependent,
                        hostOwnedRows: needs.HostOwnedRows,
                        reader: m_host,
                        reads: local.Reads,
                        readsSearchPly: needs.ReadsSearchPly,
                        readsTick: needs.ReadsTick,
                        shareFrom: schedule
                    );

                    locals[ordinal] = boundLocal;
                    if (!ReferenceEquals(objA: boundLocal, objB: previousLocal) || (localTokens[ordinal] == 0L)) {
                        localTokens[ordinal] = state.NextToken();
                    }
                    if (localHostDependent) {
                        localObs ??= new Observations?[ruleLocals.Length];
                        localObs[ordinal] = new Observations(local.Reads, needs.Build());
                    }
                }
            }

            var prevFiring = (again ? state.FiringSchedule : null);
            RuleSchedule? firingSchedule = null;
            Observations? fireObs = null;

            if (rule.Mode != ActionTriggerMode.Edge && rule.Effects is not [RewindGroupEffect]) {
                m_readScratch.Clear();
                needs.Clear();
                RuleDataflow.CollectFiring(rule: rule, reads: m_readScratch, facts: needs, deadline: deadline);
                firingSchedule = RuleSchedule.BuildCore(
                    deadline: deadline,
                    facts: needs.FacetFacts,
                    held: prevFiring,
                    hostDependent: out var fireHostDependent,
                    hostOwnedRows: needs.HostOwnedRows,
                    reader: m_host,
                    reads: CollectionsMarshal.AsSpan(list: m_readScratch),
                    readsSearchPly: needs.ReadsSearchPly,
                    readsTick: needs.ReadsTick,
                    shareFrom: schedule
                );
                if (fireHostDependent) {
                    fireObs = new Observations(DistinctScratch(existing: checkObs?.Reads), needs.Build());
                }
            }

            if (firingSchedule is null) {
                state.FiringToken = 0L;
            } else if (!ReferenceEquals(objA: firingSchedule, objB: prevFiring) || (state.FiringToken == 0L)) {
                state.FiringToken = state.NextToken();
            }

            state.FiringSchedule = firingSchedule;
            state.Schedule = schedule;
            state.LocalSchedules = locals;
            state.LocalTokens = localTokens;
            if (!checkHostDependent && (localObs is null) && (fireObs is null)) {
                state.FactInvariant = true;
                state.Inputs = null;
            } else {
                state.FactInvariant = false;
                state.Inputs = new ScheduleInputs(checkObs, fireObs, localObs);
            }
            state.ScheduleRule = rule;
            state.ScheduleEvaluator = this;
            state.ScheduleEpoch = epoch;
            state.SweepEpoch = sweepEpoch;
            return schedule;
        } finally {
            needs.Clear();
            m_readScratch.Clear();
        }
    }
    // What decides the bindings a rule's visit holds, by the kind of sweep it is: the one place a sweep's set is
    // declared, so each kind names its dependencies beside the code that binds it (VisitRule, EachKeys). Whoever
    // chooses the bindings declares them: a host that evaluates the rule itself, a host iteration, or the evaluator for
    // the kinds it binds. A kind that declares nothing is swept every tick.
    private SweepSet SetOf(CompiledRule rule) {
        SweepBindings++;
        if ((m_owner is { } owner) && owner.Owns(rule: rule)) {
            var set = new SweepSet.Builder();
            return (owner.TryScheduleSet(rule: rule, set: set) ? set.Build() : SweepSet.Unversioned);
        }
        if (rule.Iteration is { } iteration) {
            var set = new SweepSet.Builder();
            return (iteration.TrySchedule(reader: m_host, set: set) ? set.Build() : SweepSet.Unversioned);
        }
        if (rule.EvaluatesOnce) { return SweepSet.None; }
        if ((rule.PoolForEach is not null) || rule.ForEachZones) { return SweepSet.Unversioned; }
        if (rule.ForEachBodies) {
            var set = new SweepSet.Builder();
            return (m_host.TryScheduleLiveBodies(set: set) ? set.Build() : SweepSet.Unversioned);
        }
        if (rule.ForEachFamily is { } family) {
            if (m_familySets.TryGetValue(key: family, value: out var held)) { return held; }
            var set = new SweepSet.Builder();
            foreach (var member in family.Ordinals()) { set.Members(rowOrdinal: member); }
            return m_familySets[family] = set.Build();
        }
        var row = rule.ForEachOrdinal;
        if (m_rowSets.TryGetValue(key: row, value: out var rows)) { return rows; }
        var single = new SweepSet.Builder();
        single.Members(rowOrdinal: row);
        return m_rowSets[row] = single.Build();
    }
    // The one door every elision and reuse passes: whether every dependency a schedule names — each row, then each
    // host fact, read for the body bound now where the fact is read for $each — reports the version it did when the
    // cache was captured. A row answers the number that names its content (StateArena.RowContent), which is its
    // version unless a commit put its numbers back as they recently stood. A volatile schedule, a mismatch, or a dependency the host cannot answer for all count as
    // unproven, which is the safe default. `rows` is the schedule's rows the binding in flight depends on
    // in schedule order, so the length of the captured span also identifies the projection.
    private bool VersionsMatch(RuleSchedule schedule, BindingRows rows, ReadOnlySpan<ulong> cached) {
        if (schedule.Volatile) { return false; }
        var position = 0;
        var offset = 0;
        while (rows.Next(position: ref position) is { IsEmpty: false } run) {
            if ((run.Length > (cached.Length - offset)) || !m_host.Arena.ContentMatches(captured: cached[offset..], rows: run)) {
                return false;
            }
            offset += run.Length;
        }
        if ((cached.Length - offset) != schedule.Facts.Length) { return false; }

        for (var index = 0; (index < schedule.Facts.Length); index++) {
            if (!TryFactVersion(fact: schedule.Facts[index], version: out var version) || (version != cached[(offset + index)])) {
                return false;
            }
        }

        return true;
    }
    // Overwrites a cached version slice in the latch's native slab, reusing it in place when its length already matches
    // the binding's dependency count; a dependency the host cannot answer for is recorded as zero, which VersionsMatch
    // never trusts on its own.
    private void CaptureVersions(RuleLatch latch, RuleSchedule schedule, BindingRows rows, ref int slot, ref int length) {
        var into = latch.WriteVersions(slot: ref slot, length: ref length, required: (rows.Count + schedule.Facts.Length));

        var position = 0;
        var offset = 0;
        while (rows.Next(position: ref position) is { IsEmpty: false } run) {
            m_host.Arena.CaptureContent(into: into[offset..], rows: run);
            offset += run.Length;
        }
        for (var index = 0; (index < schedule.Facts.Length); index++) {
            into[(offset + index)] = (TryFactVersion(fact: schedule.Facts[index], version: out var version) ? version : 0UL);
        }
    }
    // The earliest tick a verdict captured now over a schedule's clock rows can no longer stand by its versions: the
    // first engine tick one of them moves by itself (StateArena.NextLiveChange), and the simulation tick a due list
    // wakes the binding at, no later than that engine tick reaches. A step's span is fixed per rate, so the tick is
    // `tick + (engineWake - now) / stepTicks`, floored and at least one tick on; the stand itself checks the engine
    // tick exactly, so a wake that comes early only judges again.
    private ulong ClockWake(RuleSchedule schedule, ulong tick, ulong stepTicks, out ulong engineWake) {
        engineWake = ulong.MaxValue;
        if (schedule.ClockRows.Length == 0) {
            return ulong.MaxValue;
        }

        var arena = m_host.Arena;
        var time = m_host.Time;

        foreach (var row in schedule.ClockRows) {
            engineWake = Math.Min(val1: engineWake, val2: arena.NextLiveChange(rowOrdinal: row, time: in time));
        }
        if (engineWake == ulong.MaxValue) {
            return ulong.MaxValue;
        }

        var ahead = ((engineWake > time.EngineTick) ? (engineWake - time.EngineTick) : 0UL);

        return (tick + Math.Max(val1: 1UL, val2: ((stepTicks == 0UL) ? 1UL : (ahead / stepTicks))));
    }
    // Walk the selected runs in schedule order. An untagged schedule or an unbound
    // key always yields the original span, including when the schedule is shared.
    private readonly struct BindingRows(RuleSchedule schedule, long? own) {
        private bool Includes(int index) => (
            !own.HasValue || (index >= schedule.MemberIndices.Length) ||
            (schedule.MemberIndices[index] < 0) || (schedule.MemberIndices[index] == own.Value)
        );

        public bool Contains(int row) {
            var index = Array.BinarySearch(array: schedule.Rows, value: row);
            return ((index >= 0) && Includes(index: index));
        }

        public int Count {
            get {
                if (!own.HasValue) { return schedule.Rows.Length; }
                var count = 0;
                for (var index = 0; (index < schedule.Rows.Length); index++) {
                    if (Includes(index: index)) { count++; }
                }
                return count;
            }
        }

        public ReadOnlySpan<int> Next(ref int position) {
            var rows = schedule.Rows;
            if (position == rows.Length) { return []; }
            if (!own.HasValue) {
                position = rows.Length;
                return rows;
            }
            while ((position < rows.Length) && !Includes(index: position)) { position++; }
            var start = position;
            while ((position < rows.Length) && Includes(index: position)) { position++; }
            return rows.AsSpan(start: start, length: (position - start));
        }
    }

    private BindingRows RowsOf(RuleSchedule schedule) => new(
        schedule: schedule,
        own: (schedule.HasMemberRows ? RuleReads.BoundOwnIndex(reader: m_host) : null)
    );

    private bool TryFactVersion(FactRead fact, out ulong version) => m_host.TryFactVersion(
        body: fact.Body,
        source: fact.Source,
        version: out version
    );
    // Open when every live row the rule spells selects a row, Closed when one selects none, Faulted when an index
    // faulted.
    private Verdict RowsSelected(CompiledRule rule, List<string>? trace) {
        if (rule.Zones is not { References.Count: > 0 } zones) {
            return Verdict.Open;
        }

        var selected = true;
        var faulted = false;

        foreach (var reference in zones.References) {
            // A faulted index selects no row, so the rule is not for this evaluation either way; the trace names
            // the fault apart from an index that selects none.
            var resolved = reference.Resolve(reader: m_host);
            var found = resolved.TryNamed(value: out var ordinal);

            if (resolved.Case == FaultCase.Faulted) {
                faulted = true;
                ReportRefusal(
                    detail: $"{RuleReads.KeyFaultReason}; '{reference.Spelling}' selects no row, and the gate decided nothing",
                    effect: "gate",
                    refusal: RuleEffectRefusal.Arithmetic,
                    ruleName: rule.Name,
                    tick: m_host.Tick
                );
            }
            selected &= found;
            trace?.Add(item: $"{reference.Spelling} -> {(found
                ? m_host.Catalog.Descriptors[ordinal].Name
                : ((resolved.Case == FaultCase.Faulted) ? "fault" : "none"))}");
            if (
                !found &&
                (trace is null)
            ) {
                return (faulted
                    ? Verdict.Faulted
                    : Verdict.Closed);
            }
        }

        return (faulted
            ? Verdict.Faulted
            : (selected
                ? Verdict.Open
                : Verdict.Closed));
    }
    // Snapshots the iterated row's cell keys in cell order before a sweep. Cells minted during the sweep join the
    // next sweep; removals and reordering do not change what this sweep binds.
    private void EachKeys(CompiledRule rule) {
        m_eachKeyScratch.Clear();
        m_eachMemberScratch.Clear();

        if (rule.ForEachFamily is { } family) {
            FamilyKeys(family: family, rule: rule);

            return;
        }

        if (rule.Iteration is { } iteration) { iteration.Collect(host: m_host, into: m_eachKeyScratch); return; }

        if (rule.ForEachZones) {
            if (rule.Zones is { } zones) {
                m_eachKeyScratch.AddRange(collection: zones.Indices);
            }

            return;
        }
        if (rule.ForEachBodies) {
            BodyKeys(rule: rule);

            return;
        }

        var arena = m_host.Arena;
        var cursor = 0;

        while (arena.TryNextCell(
            cursor: ref cursor,
            key: out var key,
            rowOrdinal: rule.ForEachOrdinal
        )) {
            m_eachKeyScratch.Add(item: key);
        }
    }
    // A family sweep binds every key of every member, members in family index order and each member's keys in cell
    // order, the bindings the due list's snapshot positions name.
    private void FamilyKeys(RowFamily family, CompiledRule rule) {
        var arena = m_host.Arena;

        for (var member = 0; (member <= RuleCompiler.FamilySpan(family: family)); member++) {
            if (((MemberScope is { } scope) && (scope != member)) || !family.TryGetOrdinal(index: member, ordinal: out var ordinal)) {
                continue;
            }

            // A member's key set is read for that member's bindings alone, so under that member's readers' fence.
            var fence = FenceOf(rule: rule, member: member);
            var outer = ((fence is null) ? null : m_host.Arena.ExchangeFence(fence: fence));
            var cursor = 0;

            try {
                while (arena.TryNextCell(cursor: ref cursor, key: out var key, rowOrdinal: ordinal)) {
                    m_eachKeyScratch.Add(item: key);
                    m_eachMemberScratch.Add(item: member);
                }
            } finally {
                if (fence is not null) {
                    // A refusal here leaves as its exception, which the visit's door takes.
                    _ = m_host.Arena.ExchangeFence(fence: outer);
                }
            }
        }
    }
    // A body sweep binds each live body's index key in ascending index order, the set the due list's visit binds
    // (CollectSweptBodies). The compiler interned every index the body capacity admits, so a live body always
    // resolves; RuleNeeds.Admit already refused a host that is not an ILiveBodies, which the rule's needs name.
    private void BodyKeys(CompiledRule rule) {
        CollectSweptBodies(into: m_bodyIndexScratch, rule: rule);

        var keys = m_host.Arena.Keys;

        foreach (var index in m_bodyIndexScratch) {
            if (keys.TryResolveIndex(
                index: index,
                key: out var key
            )) {
                m_eachKeyScratch.Add(item: key);
            }
        }
    }
    private List<StateInstanceHandle> PoolHandles(StatePoolDescriptor pool, int bindingSlot) {
        var scratch = (m_poolHandleScratch[bindingSlot] ??= []);
        var arena = m_host.Arena;

        CollectionsMarshal.SetCount(list: scratch, count: arena.CellCount(rowOrdinal: pool.DomainRowOrdinal));
        _ = arena.CopyPoolSnapshot(poolOrdinal: pool.Ordinal, destination: CollectionsMarshal.AsSpan(list: scratch));
        return scratch;
    }

    /// <summary>Evaluates one family of compiled rules in array order, each under its own latch bindings. A rule the
    /// host claims through <see cref="IRuleOwner.TryEvaluateOwn"/> is the host's; every other evaluates once, or
    /// once per key of the row it iterates.</summary>
    /// <param name="rules">The family, snapshotted by the caller — an effect that recompiles the family does not
    /// change what this tick evaluates.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <returns><see langword="true"/> when any firing moved the arena.</returns>
    [Replaces(root: typeof(StateArena))]
    public bool Evaluate(CompiledRule[] rules, RuleLatch latch, ulong stepTicks) {
        _ = Evaluate(
            applied: out var applied,
            latch: latch,
            rules: rules,
            stepTicks: stepTicks
        );

        return applied;
    }
    /// <summary>Evaluates one family of compiled rules in array order and reports what the family did as a whole:
    /// faulted when any evaluation faulted, else refused when any rewound, else fired when any committed, and idle
    /// otherwise.</summary>
    /// <param name="rules">The family, snapshotted by the caller.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <param name="applied">Whether any firing moved the arena.</param>
    /// <returns>The aggregate outcome.</returns>
    [Replaces(root: typeof(StateArena))]
    public RuleOutcome Evaluate(CompiledRule[] rules, RuleLatch latch, ulong stepTicks, out bool applied) {
        ArgumentNullException.ThrowIfNull(argument: latch);
        ArgumentNullException.ThrowIfNull(argument: rules);

        applied = false;

        var aggregate = RuleOutcome.Idle;
        var states = latch.States(rules: rules);

        m_host.RefreshFacts();

        for (var index = 0; (index < rules.Length); index++) {
            // A tick past its allowance visits no further rule, as a due list's walk leaves it due.
            if (Carries(rule: rules[index])) {
                continue;
            }

            var outcome = EvaluateRule(
                applied: out var moved,
                bindings: states[index],
                latch: latch,
                rule: rules[index],
                stepTicks: stepTicks
            );

            applied |= moved;
            aggregate = Aggregate(
                left: aggregate,
                right: outcome
            );
        }

        return aggregate;
    }
    // Faulted over refused over fired over idle: the enum's own order is the precedence.
    public static RuleOutcome Aggregate(RuleOutcome left, RuleOutcome right) => ((right > left)
        ? right
        : left);
    /// <summary>Evaluates one compiled rule: once, once per key of the row it iterates, or through the host when the
    /// host claims the rule kind.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <returns><see langword="true"/> when any firing moved the arena.</returns>
    [Replaces(root: typeof(StateArena))]
    public bool EvaluateRule(CompiledRule rule, RuleLatch latch, ulong stepTicks) {
        _ = EvaluateRule(
            applied: out var applied,
            latch: latch,
            rule: rule,
            stepTicks: stepTicks
        );

        return applied;
    }
    /// <summary>Evaluates one compiled rule and reports what its evaluations did as a whole: refused when any
    /// evaluation rewound, fired when any committed, and idle otherwise.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <param name="applied">Whether any firing moved the arena.</param>
    /// <returns>The aggregate outcome.</returns>
    [Replaces(root: typeof(StateArena))]
    public RuleOutcome EvaluateRule(CompiledRule rule, RuleLatch latch, ulong stepTicks, out bool applied) {
        ArgumentNullException.ThrowIfNull(argument: latch);
        ArgumentNullException.ThrowIfNull(argument: rule);

        return EvaluateRule(
            applied: out applied,
            bindings: latch.Rule(name: rule.Name),
            latch: latch,
            rule: rule,
            stepTicks: stepTicks
        );
    }

    // The one door a rule's visit enters, whoever asks for it (an in-place walk, a due list, a group pass, a search's
    // judge): the visit runs under the fence every binding of the rule rests on (FenceOf), which covers the sweep's key
    // set, a bounded source's keys and a host's own evaluation of a rule kind it claims, and each binding then runs
    // under its own readers' fence (EvaluateOnce). A refusal outside a binding ends the visit.
    [Replaces(root: typeof(StateArena))]
    private RuleOutcome EvaluateRule(CompiledRule rule, RuleLatch latch, RuleLatch.RuleState bindings, ulong stepTicks, out bool applied) {
        applied = false;

        var fence = FenceOf(rule: rule, member: -1L);

        if ((fence is null) && (m_groupFence is null)) {
            return VisitRule(applied: out applied, bindings: bindings, latch: latch, rule: rule, stepTicks: stepTicks);
        }

        var visit = (Rule: rule, Latch: latch, Bindings: bindings, StepTicks: stepTicks, Applied: false);
        var outcome = UnderFence(
            fence: fence,
            refusal: out var refusal,
            state: ref visit,
            unanswered: RuleOutcome.Faulted,
            withheld: out var withheld,
            work: static (RuleEvaluator evaluator, ref (CompiledRule Rule, RuleLatch Latch, RuleLatch.RuleState Bindings, ulong StepTicks, bool Applied) held) =>
                evaluator.VisitRule(applied: out held.Applied, bindings: held.Bindings, latch: held.Latch, rule: held.Rule, stepTicks: held.StepTicks)
        );

        applied = visit.Applied;
        if (withheld) {
            NoteWithheldVisit(refusal: refusal, rule: rule);
            outcome = RuleOutcome.Faulted;
        }

        return outcome;
    }
    [Replaces(root: typeof(StateArena))]
    private RuleOutcome VisitRule(CompiledRule rule, RuleLatch latch, RuleLatch.RuleState bindings, ulong stepTicks, out bool applied) {
        applied = false;
        // A search judges each candidate afresh, and a candidate that moved nothing may follow one that did.
        m_guardRule = null;
        bindings.Spent.Visits++;

        var firingsRun = m_firingsRun;

        if (
            (m_owner is { } owner) &&
            owner.TryEvaluateOwn(
            bindings: bindings,
            applied: out var own,
            evaluator: this,
            latch: latch,
            outcome: out var ownOutcome,
            rule: rule,
            stepTicks: stepTicks
        )
        ) {
            applied = own;
            // A firing may change a later pair's inputs and another firing restore them before the next drain.
            m_anyRerun |= (m_firingsRun != firingsRun);

            return ownOutcome;
        }
        if (rule.EvaluatesOnce) {
            // A rule evaluated once snapshots nothing, and its one visit is priced with its check.
            return EvaluateOnce(
                applied: out applied,
                binding: LatchKey.None,
                latch: latch,
                rule: rule,
                state: bindings,
                stepTicks: stepTicks
            );
        }

        bindings.Spent.Sweeps++;
        if (rule.PoolForEach is { } pool) {
            var snapshot = PoolHandles(pool: pool, bindingSlot: rule.PoolBindingSlot);

            latch.BeginSweep();
            var poolAggregate = RuleOutcome.Idle;
            var bindingsSpan = m_host.InstanceBindings;
            var poolFirings = 0;

            foreach (var handle in snapshot) {
                if (
                    (((uint)rule.PoolBindingSlot) >= ((uint)bindingsSpan.Length)) ||
                    !m_host.Arena.TryResolve(handle: handle, position: out _) ||
                    !m_host.Arena.TryPoolKey(slot: handle.Slot, key: out var slotKey)
                ) {
                    continue;
                }

                var poolBinding = new LatchKey(Left: slotKey.Ordinal, Right: -1, LeftGeneration: handle.Generation);

                if (((rule.MaxFirings > 0) && (poolFirings >= rule.MaxFirings)) || Carries(rule: rule)) {
                    latch.Touch(binding: poolBinding, state: bindings);
                    // The bindings the cap or the tick's allowance left are judged on a later tick, so a due list
                    // visits the rule again.
                    m_anyRerun = true;
                    continue;
                }
                bindingsSpan[rule.PoolBindingSlot] = handle;
                var outcome = EvaluateOnce(applied: out var moved, binding: poolBinding, latch: latch, rule: rule, state: bindings, stepTicks: stepTicks);

                applied |= moved;
                if (outcome != RuleOutcome.Idle) {
                    poolFirings++;
                }
                poolAggregate = Aggregate(left: poolAggregate, right: outcome);
            }
            if (((uint)rule.PoolBindingSlot) < ((uint)bindingsSpan.Length)) {
                bindingsSpan[rule.PoolBindingSlot] = default;
            }
            latch.EndSweep(journal: m_host.Arena.Journal, state: bindings);
            return poolAggregate;
        }

        EachKeys(rule: rule);
        latch.BeginSweep();

        var aggregate = RuleOutcome.Idle;
        var firings = 0;

        for (var position = 0; (position < m_eachKeyScratch.Count); position++) {
            var key = m_eachKeyScratch[position];
            var member = ((position < m_eachMemberScratch.Count) ? m_eachMemberScratch[position] : -1);

            if (((position == 0) || (member != MemberAt(position: (position - 1)))) &&
                ((rule.MaxFirings <= 0) || (firings < rule.MaxFirings)) && !Carries(rule: rule) &&
                (RunEnd(position: position, member: member) is var runEnd) &&
                ClosesRun(latch: latch, member: member, rule: rule, length: (runEnd - position))) {
                bindings.Spent.Evaluations += (runEnd - position);
                m_evaluations.Add(amount: (runEnd - position));
                position = (runEnd - 1);
                continue;
            }

            var eachBinding = SweepLatchKey(key: key, member: member, rule: rule);

            // A sweep that has spent its firings leaves its remaining bindings as they stand, so an open edge waits for
            // the tick that reaches it instead of being closed by the sweep's end.
            if (((rule.MaxFirings > 0) && (firings >= rule.MaxFirings)) || Carries(rule: rule)) {
                latch.Touch(binding: eachBinding, state: bindings);
                // The bindings the cap or the tick's allowance left are judged on a later tick, so a due list visits
                // the rule again.
                m_anyRerun = true;
                continue;
            }
            m_host.BoundEachKey = key;
            m_host.BoundMemberKey = MemberKey(member: member);

            var outcome = EvaluateOnce(
                applied: out var moved,
                binding: eachBinding,
                latch: latch,
                rule: rule,
                state: bindings,
                stepTicks: stepTicks
            );

            applied |= moved;
            if (outcome != RuleOutcome.Idle) {
                firings++;
            }
            aggregate = Aggregate(
                left: aggregate,
                right: outcome
            );
        }

        m_host.BoundEachKey = default;
        m_host.BoundMemberKey = default;
        latch.EndSweep(journal: m_host.Arena.Journal, state: bindings);

        return aggregate;
    }

    /// <summary>Runs one gate-and-fire under the bindings already in place, inside a fault scope of its own. Edge fires
    /// on the crossing alone and re-arms only when the gate closes again; Level fires every tick the gate holds. The
    /// latch entry is per binding, never per rule alone; an entry the enclosing sweep does not touch is closed by the
    /// sweep. An evaluation whose bindings, live rows or gate fault decides nothing: the entry keeps the verdict it
    /// last held, so an Edge rule neither fires nor re-arms on a fault tick.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="state">The rule's latch state (<see cref="RuleLatch.Rule"/>).</param>
    /// <param name="binding">The binding this evaluation runs under.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <param name="applied">Whether the firing moved the arena or emitted through the host.</param>
    /// <returns>What the evaluation did.</returns>
    /// <remarks>This is the one door a binding is evaluated through, so it is where a rule deciding for an audience
    /// (<see cref="CompiledRule.Audience"/>) is fenced: the arena serves the evaluation only rows the binding's readers
    /// may read (<see cref="ArenaFence"/>) from before its first read until its firing's arms are delivered. A row the
    /// arena refuses decides nothing: the firing rewinds, the latch entry keeps its verdict, and the refusal is
    /// counted (<see cref="RuleEffectRefusal.WithheldFromAudience"/>).</remarks>
    [Replaces(root: typeof(StateArena))]
    public RuleOutcome EvaluateOnce(CompiledRule rule, RuleLatch latch, RuleLatch.RuleState state, LatchKey binding, ulong stepTicks, out bool applied) {
        ArgumentNullException.ThrowIfNull(argument: rule);

        // A rule that decides for no audience, outside a group that does, pays nothing here.
        var fence = (((rule.Audience is null) || (m_groupFence is not null)) ? null : FenceOf(rule: rule, member: BoundMember(rule: rule)));

        if ((fence is null) && (m_groupFence is null)) {
            return JudgeOnce(applied: out applied, binding: binding, latch: latch, rule: rule, state: state, stepTicks: stepTicks);
        }

        var once = (Rule: rule, Latch: latch, State: state, Binding: binding, StepTicks: stepTicks, Applied: false);
        var outcome = UnderFence(
            fence: fence,
            refusal: out var refusal,
            state: ref once,
            unanswered: RuleOutcome.Faulted,
            withheld: out var withheld,
            work: static (RuleEvaluator evaluator, ref (CompiledRule Rule, RuleLatch Latch, RuleLatch.RuleState State, LatchKey Binding, ulong StepTicks, bool Applied) held) =>
                evaluator.JudgeOnce(applied: out held.Applied, binding: held.Binding, latch: held.Latch, rule: held.Rule, state: held.State, stepTicks: held.StepTicks)
        );

        applied = (!withheld && once.Applied);

        return (withheld ? Withheld(binding: binding, latch: latch, refusal: refusal, rule: rule, state: state) : outcome);
    }
    // One binding's evaluation as the host's rule evaluation it is, whatever ends it.
    [Replaces(root: typeof(StateArena))]
    private RuleOutcome JudgeOnce(CompiledRule rule, RuleLatch latch, RuleLatch.RuleState state, LatchKey binding, ulong stepTicks, out bool applied) {
        m_host.BeginRuleEvaluation();
        try {
            return EvaluateOnceCore(applied: out applied, binding: binding, latch: latch, rule: rule, state: state, stepTicks: stepTicks);
        } finally {
            m_host.EndRuleEvaluation();
            m_anyRerun |= m_rerun;
        }
    }

    // The last sweep guard read: the rule, the member it was read under, the arena and the place in its moves it was
    // read at, and the tick. A guard reads no $each, so it answers the same for every binding until one of those moves.
    private CompiledRule? m_guardRule;
    private CellKey m_guardMember;
    private StateArena? m_guardArena;
    private long m_guardMoves;
    private ulong m_guardTick;
    private bool m_guardRead;
    private bool m_guardClosed;

    // Whether a sweep's guard (CompiledGate.SweepGuard) reads closed for the binding in flight, so its gate reads closed
    // at the same conjunct and need not run, nor its judged locals (RuleSweepGuard.ForRule says which rules take one: a
    // rule with a live row to select decides from that too). The guard's reads are the gate's own, so the
    // read set, the versions a verdict captures and the latch bookkeeping are those of a judged closed verdict. A guard
    // that faults or reads open leaves the binding to its gate, which reports the fault as it always does.
    private bool GuardCloses(CompiledRule rule) {
        if (RuleSweepGuard.ForRule(rule) is not { } guard) {
            return false;
        }

        var arena = m_host.Arena;
        var member = m_host.BoundMemberKey;
        var tick = m_host.Tick;
        var moves = arena.MoveSequence;

        if (!ReferenceEquals(objA: m_guardRule, objB: rule) || !ReferenceEquals(objA: m_guardArena, objB: arena) ||
            (m_guardMoves != moves) || (m_guardTick != tick) || !m_guardMember.Equals(other: member)) {
            // The first binding under these inputs judges its own gate, so a member with one key (a sweep over a
            // family of single-cell rows) never reads its guard beside its gate; the next binding reads the guard. A
            // rule judging locals before its gate reads the guard first even so, since the guard spares the locals.
            m_guardRule = rule;
            m_guardArena = arena;
            m_guardMoves = moves;
            m_guardTick = tick;
            m_guardMember = member;
            m_guardRead = false;
            m_guardClosed = false;

            if (!JudgesLocals(rule: rule)) {
                return false;
            }
        }
        if (!m_guardRead) {
            var frame = new EvaluationFrame(reader: m_host);

            m_guardClosed = (RuleEvaluation.Decide(frame: ref frame, gate: guard) switch {
                Verdict.Closed => true,
                Verdict.Open or Verdict.Faulted => false,
                _ => throw new System.Diagnostics.UnreachableException(),
            });
            m_guardRead = true;
        }

        return m_guardClosed;
    }

    // Whether a rule binds any local before its gate (one not deferred to the firing).
    private static bool JudgesLocals(CompiledRule rule) {
        for (var ordinal = 0; (ordinal < (rule.Locals?.Length ?? 0)); ordinal++) {
            if (!rule.IsDeferred(ordinal: ordinal)) {
                return true;
            }
        }

        return false;
    }
    // The member a sweep position binds, or -1 outside a family sweep.
    private int MemberAt(int position) => ((position < m_eachMemberScratch.Count) ? m_eachMemberScratch[position] : -1);
    // The position after a member's run of keys, which EachKeys lays out contiguously.
    private int RunEnd(int position, int member) {
        var end = (position + 1);

        while ((end < m_eachKeyScratch.Count) && (MemberAt(position: end) == member)) {
            end++;
        }

        return end;
    }

    // Whether one member's whole run of a sweep closes without visiting its bindings. This is the one place that
    // holds the member-run invariant: a run closed here records exactly what each of its bindings' closed verdicts
    // would record (the latch Touch, the edge-bit change, CaptureVersions), which is nothing exactly when the latch
    // keeps no edge bit (RuleLatch.Fresh) and the evaluator keeps no schedule (SchedulingEnabled off), as a search
    // judge's are: a closed verdict over a fresh latch opens no scope, and a schedule cache nothing captures leaves
    // EndSweep only scheduler entries to forget. Over any other latch the run is judged binding by binding, where
    // GuardCloses still spares the gate. The guard is read once with $member bound and no $each, and a run of one
    // key judges its own gate instead.
    private bool ClosesRun(CompiledRule rule, RuleLatch latch, int member, int length) {
        if ((length < 2) || !latch.Fresh || SchedulingEnabled || RuleSweepGuard.ForRule(rule) is not { } guard) {
            return false;
        }

        m_host.BoundEachKey = default;
        m_host.BoundMemberKey = MemberKey(member: member);

        // The guard is the gate's own conjunct read for the run's member, so it is read under that member's fence.
        var fence = FenceOf(rule: rule, member: member);
        Verdict verdict;

        if ((fence is null) && (m_groupFence is null)) {
            verdict = DecideGuard(guard: guard);
        } else {
            verdict = UnderFence(
                fence: fence,
                refusal: out _,
                state: ref guard,
                unanswered: Verdict.Faulted,
                withheld: out var withheld,
                work: static (RuleEvaluator evaluator, ref CompiledGate held) => evaluator.DecideGuard(guard: held)
            );
            // A guard the arena refused a row decided nothing: the run is judged binding by binding, where each
            // binding's own door meets the refusal and counts it.
            if (withheld) {
                verdict = Verdict.Faulted;
            }
        }

        // A judged binding over a schedule-less evaluation asks to be judged again (EvaluateOnceCore's m_rerun).
        m_anyRerun = true;

        return (verdict switch {
            Verdict.Closed => true,
            Verdict.Open or Verdict.Faulted => false,
            _ => throw new System.Diagnostics.UnreachableException(),
        });
    }
    // A sweep guard's verdict under the member bound now, read as the host's rule evaluation it is.
    private Verdict DecideGuard(CompiledGate guard) {
        m_host.BeginRuleEvaluation();
        try {
            var frame = new EvaluationFrame(reader: m_host);

            return RuleEvaluation.Decide(frame: ref frame, gate: guard);
        } finally {
            m_host.EndRuleEvaluation();
        }
    }
    // What judging one binding decided: the gate's verdict, or that its bindings could not evaluate, and whether a fault
    // decided nothing.
    private readonly record struct Judgement(bool Open, bool Decided, bool Faulted, ulong WakeTick);

    // Runs the judged bindings, the live-row selection and the gate, then, when the open gate fires, the bindings
    // deferred to the firing (CompiledRule.Deferred). Judging fires nothing, so nothing in it can replace the arena;
    // what each step answered is what the judgement decides from. A deferred binding that cannot evaluate decides
    // nothing, exactly as it would have before the gate.
    private Judgement Judge(CompiledRule rule, RuleLatch latch, RuleLatch.RuleState state, int entryIndex, bool useMemos, ulong tick, RuleTraceEvaluation? trace, bool firesWhenOpen) {
        // A Level gate computes its judged locals on first read, so one that closes before it reads a local never
        // computes it: `local x = e` costs what `e` written in the gate does.
        var lazy = PendLocals(
            entryIndex: entryIndex,
            latch: latch,
            localSchedules: state.LocalSchedules,
            localTokens: state.LocalTokens,
            pending: PendingLocals(rule: rule, trace: trace),
            rule: rule,
            tick: tick,
            useMemos: useMemos
        );
        var bound = (lazy
            ? BindingsResult.Bound
            : EvaluateBindings(
                deferred: false,
                entryIndex: entryIndex,
                latch: latch,
                localSchedules: state.LocalSchedules,
                localTokens: state.LocalTokens,
                rule: rule,
                tick: tick,
                trace: trace,
                useMemos: useMemos
            ));

        if (bound != BindingsResult.Bound) {
            return new Judgement(Decided: false, Faulted: (bound == BindingsResult.Faulted), Open: false, WakeTick: 0UL);
        }

        bool faulted;
        bool opens;
        ulong wake;
        // Whether the host still computes locals through this evaluation: a throw before SettleLocals ends it there, so
        // no later rule on the host reads a pending slot through a binder that no longer judges it.
        var pending = lazy;

        try {
            // Every live row the rule spells must select a row, or this evaluation is simply not for these indices:
            // the gate reads closed, nothing is refused, and the trace names what each spelling selected.
            var rows = RowsSelected(
                rule: rule,
                trace: trace?.Zones
            );
            var verdict = (rows switch {
                Verdict.Open => Decide(
                    gate: rule.Gate,
                    ruleName: rule.Name,
                    trace: trace?.Conjuncts
                ),
                _ => rows,
            });

            faulted = (verdict == Verdict.Faulted);
            opens = (verdict switch {
                Verdict.Open => true,
                Verdict.Closed => false,
                Verdict.Faulted => false,
                _ => throw new System.Diagnostics.UnreachableException(),
            });
            // The deadline is read while the locals are still computed on first read, since its comparison may read
            // one.
            wake = ((!faulted && useMemos && (state.Schedule?.Deadline is { } deadline)) ? WakeTick(deadline: deadline, gate: rule.Gate, tick: tick) : ulong.MaxValue);
            if (lazy) {
                pending = false;

                // A local the gate read that could not evaluate answers as it did when every local was computed first.
                var settled = SettleLocals(open: opens);

                if (settled != BindingsResult.Bound) {
                    return new Judgement(Decided: false, Faulted: (settled == BindingsResult.Faulted), Open: false, WakeTick: 0UL);
                }
            }
        } finally {
            if (pending) {
                _ = m_host.SettleLocals();
            }
        }
        if (opens && firesWhenOpen && (rule.Deferred is not null)) {
            var firing = EvaluateBindings(
                deferred: true,
                entryIndex: entryIndex,
                latch: latch,
                localSchedules: state.LocalSchedules,
                localTokens: state.LocalTokens,
                rule: rule,
                tick: tick,
                trace: trace,
                useMemos: useMemos
            );

            if (firing != BindingsResult.Bound) {
                return new Judgement(Decided: false, Faulted: (firing == BindingsResult.Faulted), Open: false, WakeTick: 0UL);
            }
        }

        return new Judgement(
            Decided: !faulted,
            Faulted: faulted,
            Open: opens,
            WakeTick: wake
        );
    }
    private ulong WakeTick(RuleDeadline deadline, CompiledGate gate, ulong tick) {
        var frame = new EvaluationFrame(m_host);
        return deadline.Wake(ref frame, gate, tick);
    }
    // The deadline of a binding its sweep's guard closed, whose judged locals never ran: one its comparison reads is
    // computed on that read, and one that cannot evaluate judges the binding again next tick.
    private ulong GuardedWake(CompiledRule rule, RuleDeadline deadline, RuleLatch latch, RuleLatch.RuleState state, int entryIndex, bool useMemos, ulong tick) {
        var lazy = PendLocals(
            entryIndex: entryIndex,
            latch: latch,
            localSchedules: state.LocalSchedules,
            localTokens: state.LocalTokens,
            pending: PendingLocals(rule: rule, trace: null),
            rule: rule,
            tick: tick,
            useMemos: useMemos
        );
        ulong wake;

        try {
            wake = WakeTick(deadline: deadline, gate: rule.Gate, tick: tick);
        } catch {
            if (lazy) {
                _ = m_host.SettleLocals();
            }
            throw;
        }

        return ((lazy && (SettleLocals(open: false) != BindingsResult.Bound)) ? (tick + 1UL) : wake);
    }
    private RuleOutcome EvaluateOnceCore(CompiledRule rule, RuleLatch latch, RuleLatch.RuleState state, LatchKey binding, ulong stepTicks, out bool applied) {
        ArgumentNullException.ThrowIfNull(argument: state);
        ArgumentNullException.ThrowIfNull(argument: latch);
        ArgumentNullException.ThrowIfNull(argument: rule);

        applied = false;
        m_rerun = true;
        m_evaluations.Increment();
        state.Spent.Evaluations++;

        var tick = m_host.Tick;
        var trace = BeginTrace(
            rule: rule,
            tick: tick
        );
        var entryIndex = state.Binding(binding: binding);
        // Scheduling never runs under a trace: a traced evaluation wants every binding and conjunct computed fresh. A
        // fresh latch keeps no verdict to stand on (every binding reads as never judged, and shares one entry,
        // RuleLatch.RuleState.SharedIndex), so nothing is captured over one.
        var schedule = ((SchedulingEnabled && (trace is null) && !latch.Fresh)
            ? Schedule(rule: rule, state: state)
            : null
        );
        var level = (rule.Mode != ActionTriggerMode.Edge);
        bool existed;
        bool wasOpen;
        bool stands;
        ulong standingWake;
        {
            ref readonly var entry = ref latch.EntryAt(entryIndex: entryIndex);

            existed = (entry.HeldState != 0);
            wasOpen = (entry.HeldState == 2);

            // A Level gate that held fires again, so the verdict it stands on is its whole firing; every other verdict
            // fires nothing while it stands, and is the judgement alone.
            var refires = (wasOpen && level);
            var standing = ((schedule is null) ? null : (refires ? state.FiringSchedule : schedule));
            var standingToken = ((schedule is null) ? 0L : (refires ? state.FiringToken : state.ScheduleToken));

            standingWake = entry.WakeTick;
            stands = (
                existed &&
                (standing is { Volatile: false }) &&
                (standingToken != 0L) &&
                (entry.OwnerToken == standingToken) &&
                (tick < standingWake) &&
                (m_host.EngineTick < entry.EngineWake) &&
                (!refires || (entry.StepTicks == stepTicks)) &&
                VersionsMatch(
                    cached: latch.ReadVersions(slot: entry.VersionSlot, length: entry.VersionLength),
                    rows: RowsOf(schedule: standing),
                    schedule: standing
                )
            );
            if (stands) {
                // Nothing the verdict stands on has changed since it was captured, it stands on nothing a version cannot
                // see through, and its deadline (if it has one) is still ahead. A closed gate or a held Edge fires
                // nothing, so bindings and gate need not run; a Level firing that changed nothing would read what it read
                // and write what is already there, so it need not fire, and answers what its firing answered.
                m_skips.Increment();
                state.Spent.Skips++;
                if (refires) {
                    m_settled.Increment();
                    state.Spent.Settled++;
                }
                latch.Touch(entryIndex: entryIndex);
                EndTrace(entry: trace);
                m_rerun = false;
                m_minWake = Math.Min(val1: m_minWake, val2: standingWake);

                return (refires ? RuleOutcome.Fired : RuleOutcome.Idle);
            }
        }

        var guarded = ((trace is null) && GuardCloses(rule: rule));

        if (guarded) {
            state.Spent.Guarded++;
        }

        var useMemos = (schedule is not null);
        var judged = (guarded
            ? new Judgement(Decided: true, Faulted: false, Open: false, WakeTick: ((schedule?.Deadline is { } guardDeadline)
                ? GuardedWake(deadline: guardDeadline, entryIndex: entryIndex, latch: latch, rule: rule, state: state, tick: tick, useMemos: useMemos)
                : ulong.MaxValue))
            : Judge(
                entryIndex: entryIndex,
                firesWhenOpen: ((rule.Mode != ActionTriggerMode.Edge) || !wasOpen),
                latch: latch,
                rule: rule,
                state: state,
                tick: tick,
                trace: trace,
                useMemos: useMemos
            ));

        if (!judged.Decided) {
            // A binding that could not evaluate refused (and was reported) this tick, so the next tick judges it again.
            m_rerun = true;

            return HoldOnFault(entryIndex: entryIndex, faulted: judged.Faulted, latch: latch, trace: trace);
        }

        var open = judged.Open;

        latch.Touch(entryIndex: entryIndex);

        if (
            (schedule is { } reads) &&
            (!open || !level)
        ) {
            // A verdict that fires nothing while its reads hold — closed, or an Edge that is held once it crosses —
            // remembers what its reads looked like, so an unchanged read next time skips. A crossing's own firing may
            // move what it read, and then the versions differ and the next tick judges again.
            ref var initial = ref latch.EntryAt(entryIndex: entryIndex);
            var versionSlot = initial.VersionSlot;
            var versionLength = initial.VersionLength;

            CaptureVersions(
                latch: latch,
                length: ref versionLength,
                rows: RowsOf(schedule: reads),
                schedule: reads,
                slot: ref versionSlot
            );

            var clockWake = ClockWake(engineWake: out var engineWake, schedule: reads, stepTicks: stepTicks, tick: tick);
            ref var entry = ref latch.EntryAt(entryIndex: entryIndex);

            entry.VersionSlot = versionSlot;
            entry.VersionLength = versionLength;
            entry.OwnerToken = state.ScheduleToken;
            entry.WakeTick = Math.Min(val1: judged.WakeTick, val2: clockWake);
            entry.EngineWake = engineWake;
            m_minWake = Math.Min(val1: m_minWake, val2: entry.WakeTick);
        }

        // A Level gate that holds fires again next tick, unless its firing below proves it changes nothing.
        m_rerun = ((schedule is not { Volatile: false }) || (open && level));

        var fires = (open && (level || !wasOpen));

        if (trace is not null) {
            trace.EdgeHeld = (open && !fires);
            trace.GateOpen = open;
        }

        // Whether the edge bit moves. A fresh latch keeps no bit (every binding reads as never judged, so every crossing
        // is a first one), so a closed gate over it writes nothing and opens no scope, and an open one fires its
        // effects without the bookkeeping.
        var changed = (!latch.Fresh && (!existed || (wasOpen != open)));

        if (!changed && !fires) {
            EndTrace(entry: trace);

            return RuleOutcome.Idle;
        }

        // A Level firing over a bit that already reads open writes no bookkeeping, so the firing is all its scope
        // holds: the one a versioned firing schedule can take as settled.
        var settles = ((fires && !changed && (schedule is not null) && (state.FiringSchedule is { Volatile: false } firingSchedule))
            ? firingSchedule
            : null
        );
        var settled = false;

        m_commitArmed = false;
        // A rewind's firing opens no commit, so the previous firing's answer must not stand for it.
        m_commitArenaOnly = true;

        // Held as identities alone, to tell afterwards whether the firing moved anything.
        object arenaBefore = m_host.Arena;
        var movesBefore = m_host.Arena.MoveSequence;
        var outcome = ((fires && (rule.Effects is [RewindGroupEffect]))
            ? FireRewind(
                applied: out applied,
                binding: binding,
                latch: latch,
                open: open,
                rule: rule,
                stepTicks: stepTicks,
                tick: tick
            )
            : FireProposal(
                applied: out applied,
                binding: binding,
                changed: changed,
                fires: fires,
                latch: latch,
                open: open,
                rule: rule,
                settled: out settled,
                settles: settles,
                state: state,
                stepTicks: stepTicks,
                tick: tick
            ));

        if (settled) {
            // The firing moved no row, queued no arm, refused nothing and left the host as it was, and everything it
            // read or wrote is named and versioned: fired again over the same versions it reads the same values and
            // writes what is already there. The verdict stands until a version it names moves.
            ref var initial = ref latch.EntryAt(entryIndex: entryIndex);
            var versionSlot = initial.VersionSlot;
            var versionLength = initial.VersionLength;

            CaptureVersions(
                latch: latch,
                length: ref versionLength,
                rows: RowsOf(schedule: settles!),
                schedule: settles!,
                slot: ref versionSlot
            );

            var clockWake = ClockWake(engineWake: out var engineWake, schedule: settles!, stepTicks: stepTicks, tick: tick);
            ref var entry = ref latch.EntryAt(entryIndex: entryIndex);

            entry.VersionSlot = versionSlot;
            entry.VersionLength = versionLength;
            entry.OwnerToken = state.FiringToken;
            entry.StepTicks = stepTicks;
            entry.WakeTick = Math.Min(val1: judged.WakeTick, val2: clockWake);
            entry.EngineWake = engineWake;
            m_minWake = Math.Min(val1: m_minWake, val2: entry.WakeTick);
            m_rerun = false;
        } else if (fires && level) {
            latch.EntryAt(entryIndex: entryIndex).OwnerToken = 0L;
        }

        if (outcome is RuleOutcome.Faulted or RuleOutcome.Refused) {
            // The scope rewound the edge bit, so the verdict the schedule cached against it is stale, and the next tick
            // judges the binding again.
            latch.EntryAt(entryIndex: entryIndex).OwnerToken = 0L;
            m_rerun = true;
        }
        // The tick's allowance is charged for every firing that ran its effects and moved something, or refused or
        // faulted: exactly the firings an in-place evaluation runs too, since a firing that moved nothing is one a due
        // list may skip as settled.
        if ((Allowance is { } allowance) && (outcome != RuleOutcome.Idle) && ((outcome != RuleOutcome.Fired) ||
            !ReferenceEquals(objA: arenaBefore, objB: m_host.Arena) || (m_host.Arena.MoveSequence != movesBefore) || m_commitArmed || !m_commitArenaOnly)) {
            allowance.Charge(rule: rule);
        }
        if (outcome == RuleOutcome.Fired) {
            m_firings.Increment();
            state.Spent.Firings++;
            if (m_commitArmed) {
                state.Spent.Armed++;
            }

            if (rule.Effects is [RewindGroupEffect]) {
                latch.InvalidateScheduler();
            }
        }

        EndTrace(entry: trace);

        return outcome;
    }
    // One evaluation's proposal: the edge bit and the firing's effects written into one journal scope, which the one
    // door (Commit) then commits or rewinds together.
    // `settles` is the firing schedule a firing that changes nothing may stand on, or null; `settled` answers whether
    // this one did. The proof is the firing's own: its scope is the outermost one, so its commit settles every row
    // version; no version moved across it (StateArena.MoveSequence moves exactly when one does); every row it wrote,
    // changed or not, is one the schedule names (the journal's own entries, so no effect's declared write set is
    // trusted for the rows it did write); it queued no arm, reported no refusal, and the host's commit closed the
    // arena's scope and nothing else (IEffectHost.CommitStateTransaction).
    private RuleOutcome FireProposal(CompiledRule rule, RuleLatch.RuleState state, LatchKey binding, RuleLatch latch, bool changed, bool fires, bool open, ulong tick, ulong stepTicks, out bool applied, RuleSchedule? settles, out bool settled) {
        applied = false;
        settled = false;

        var firing = new EffectFiring(
            EngineTick: m_host.EngineTick,
            RuleName: rule.Name,
            StepTicks: stepTicks,
            Tick: tick
        );
        // Held as an identity alone: after the commit, which may install another arena, it is compared with the live
        // arena's journal and never read through.
        object opened = m_host.Arena.Journal;
        var moves = m_host.Arena.MoveSequence;
        var refusals = m_refusalSerial;
        var outermost = !m_host.Arena.Journal.ScopeOpen;
        var mark = m_host.BeginStateTransaction();
        var queued = m_deferred.Count;
        Step step;

        try {
            if (changed) {
                latch.SetHeld(
                    binding: binding,
                    held: open,
                    journal: m_host.Arena.Journal,
                    state: state
                );
            }

            step = (fires
                ? ProposeEffects(
                    applied: ref applied,
                    effects: rule.Effects,
                    firing: in firing,
                    queued: queued,
                    ruleName: rule.Name
                )
                : Step.Done);
        } catch {
            _ = Commit(
                applied: ref applied,
                firing: in firing,
                proposal: new Proposal(
                    Decision: FiringDecision.Faulted,
                    Mark: mark,
                    Queued: queued
                )
            );

            throw;
        }

        var quiet = (
            (settles is not null) &&
            outermost &&
            (step == Step.Done) &&
            (m_deferred.Count == queued) &&
            (m_refusalSerial == refusals) &&
            WritesWithin(arena: m_host.Arena, rows: RowsOf(schedule: settles))
        );

        m_commitArenaOnly = false;
        // A row the arena refused while the firing proposed decides nothing, even where a handler swallowed the
        // refusal's exception: the proposal rewinds.
        if (m_host.Arena.FenceFaulted) {
            step = Step.Faulted;
        }

        var outcome = Commit(
            applied: ref applied,
            firing: in firing,
            proposal: new Proposal(
                Decision: ((step == Step.Done)
                    ? (fires
                        ? FiringDecision.Fires
                        : (open
                            ? FiringDecision.Held
                            : FiringDecision.Closed))
                    : ((step == Step.Faulted)
                        ? FiringDecision.Faulted
                        : FiringDecision.Refused)),
                Mark: mark,
                Queued: queued
            )
        );

        settled = (
            quiet &&
            (outcome == RuleOutcome.Fired) &&
            m_commitArenaOnly &&
            ReferenceEquals(objA: m_host.Arena.Journal, objB: opened) &&
            (m_host.Arena.MoveSequence == moves)
        );

        return outcome;
    }
    // Whether every row the open scopes wrote, whether or not a value moved, is a row the binding's schedule names
    // (ascending, RuleSchedule.RowsFor).
    private bool WritesWithin(StateArena arena, BindingRows rows) {
        if (m_writtenFlags.Length < arena.Layout.RowCount) {
            m_writtenFlags = new bool[arena.Layout.RowCount];
        }

        m_writtenRows.Clear();
        arena.FlagOpenRows(rows: m_writtenFlags, written: m_writtenRows);

        var within = true;

        foreach (var row in m_writtenRows) {
            m_writtenFlags[row] = false;
            within &= rows.Contains(row: row);
        }

        return within;
    }
    // A rule whose whole effect is rewinding its group restores the world to a turn boundary the undo arena holds, which
    // no scope can enclose, so the edge bit cannot ride a scope: it is written after the restore, and only when the
    // restore landed. A rewind that refuses has not crossed its Edge, so the next tick tries again.
    private RuleOutcome FireRewind(CompiledRule rule, RuleLatch latch, LatchKey binding, bool open, ulong tick, ulong stepTicks, out bool applied) {
        var outcome = FireRule(
            applied: out applied,
            rule: rule,
            stepTicks: stepTicks,
            tick: tick
        );

        if (outcome == RuleOutcome.Fired) {
            latch.Restore(
                binding: binding,
                held: open,
                journal: m_host.Arena.Journal,
                name: rule.Name
            );
        }

        return outcome;
    }
    // A fault decided nothing. A binding that merely could not evaluate (an absence) leaves its entry for the sweep to
    // close, as a closed gate would; one that faulted touches it, so the sweep keeps the verdict the entry last held.
    private RuleOutcome HoldOnFault(bool faulted, RuleLatch latch, int entryIndex, RuleTraceEvaluation? trace) {
        if (faulted) {
            latch.Touch(entryIndex: entryIndex);
        }
        EndTrace(entry: trace);

        return (faulted
            ? RuleOutcome.Faulted
            : RuleOutcome.Idle);
    }

    /// <summary>Decides a compiled gate for the evaluation in flight. A conjunct that overflows, leaves a function's
    /// domain or reads a fact with no number leaves the gate <see cref="Verdict.Faulted"/>: it decided nothing, so a
    /// rule keeps its last verdict, a decision its choice, and an <c>if</c> effect's condition runs neither branch and
    /// refuses its firing. The fault is reported against the rule in flight.</summary>
    /// <param name="gate">The compiled gate.</param>
    /// <param name="ruleName">The rule the gate belongs to, for the refusal ledger.</param>
    /// <param name="trace">An optional per-conjunct narration sink.</param>
    /// <returns>What the gate decided.</returns>
    public Verdict Decide(CompiledGate gate, string ruleName, List<string>? trace = null) {
        var frame = new EvaluationFrame(reader: m_host);
        var verdict = RuleEvaluation.Decide(
            frame: ref frame,
            gate: gate,
            trace: trace
        );

        if (verdict == Verdict.Faulted) {
            ReportRefusal(
                detail: $"{RuleEvaluation.GateFaultReason}; the gate decided nothing",
                effect: "gate",
                refusal: RuleEffectRefusal.Arithmetic,
                ruleName: ruleName,
                tick: m_host.Tick
            );
        }

        return verdict;
    }
    /// <summary>Populates locals for a host-owned evaluation under its current binding before any gate or score
    /// reads them. Each value is evaluated afresh so timers cannot retain another binding's locals.</summary>
    /// <param name="rule">The compiled rule whose locals are evaluated in declaration order.</param>
    /// <returns>What the bindings answered; a binding that did not evaluate is reported and closes this
    /// evaluation.</returns>
    public BindingsResult EvaluateBindings(CompiledRule rule) {
        ArgumentNullException.ThrowIfNull(argument: rule);

        var judged = EvaluateBindings(deferred: false, entryIndex: -1, latch: null, localSchedules: [], localTokens: [], rule: rule, tick: m_host.Tick, trace: null, useMemos: false);

        return (((judged != BindingsResult.Bound) || (rule.Deferred is null))
            ? judged
            : EvaluateBindings(deferred: true, entryIndex: -1, latch: null, localSchedules: [], localTokens: [], rule: rule, tick: m_host.Tick, trace: null, useMemos: false));
    }

    /// <summary>Populates one phase for a host-owned evaluation. Checked bindings also select the rule's live zones.</summary>
    /// <param name="rule">The compiled rule under the current binding.</param>
    /// <param name="deferred">Whether this is the firing phase.</param>
    /// <returns>Whether the phase bound successfully.</returns>
    public BindingsResult EvaluateBindings(CompiledRule rule, bool deferred) {
        ArgumentNullException.ThrowIfNull(rule);
        if (deferred && rule.Deferred is null) { return BindingsResult.Bound; }

        var result = EvaluateBindings(deferred: deferred, entryIndex: -1, latch: null, localSchedules: [], localTokens: [], rule: rule, tick: m_host.Tick, trace: null, useMemos: false);
        if (deferred || result != BindingsResult.Bound) { return result; }

        return RowsSelected(rule, trace: null) switch {
            Verdict.Open => BindingsResult.Bound,
            Verdict.Closed => BindingsResult.Absent,
            Verdict.Faulted => BindingsResult.Faulted,
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    // One binding evaluated into its slot of the host's bound values. One that cannot evaluate is reported once per
    // category like any effect's arithmetic refusal: an absence closes the evaluation, a fault decides nothing.
    private BindingsResult EvaluateLocal(CompiledRuleLocal bound, int ordinal, string ruleName, ulong tick, out long value) {
        var frame = new EvaluationFrame(reader: m_host);
        var evaluated = RuleExpressions.Evaluate(
            frame: ref frame,
            kind: bound.CarrierKind,
            program: bound.Expression
        );

        if (!evaluated.TryFinite(raw: out value)) {
            ReportRefusal(
                detail: RuleEvaluation.DescribeOutcome(outcome: evaluated),
                effect: bound.Describe,
                refusal: RuleEffectRefusal.Arithmetic,
                ruleName: ruleName,
                tick: tick
            );

            return ((evaluated.Case == FaultCase.Faulted)
                ? BindingsResult.Faulted
                : BindingsResult.Absent);
        }

        m_host.Locals[ordinal] = value;

        return BindingsResult.Bound;
    }
    // Bound values in declared order, each visible to the ones after it and to the gate and effects: the judged ones
    // (deferred false), or the ones deferred to the firing (deferred true), which read only judged ones and earlier
    // deferred ones. A binding that cannot evaluate closes the gate for this evaluation and is reported once per
    // category like any effect's arithmetic refusal. With memos enabled, localSchedules holds each local's read schedule.
    private BindingsResult EvaluateBindings(CompiledRule rule, bool deferred, RuleLatch? latch, int entryIndex, bool useMemos, RuleSchedule[] localSchedules, long[] localTokens, ulong tick, RuleTraceEvaluation? trace) {
        var declared = (rule.Locals ?? []);

        if (declared.Length == 0) {
            return BindingsResult.Bound;
        }
        m_host.ReserveLocals(declared.Length);

        for (var ordinal = 0; (ordinal < declared.Length); ordinal++) {
            if (rule.IsDeferred(ordinal: ordinal) != deferred) {
                continue;
            }

            var local = BindLocal(
                entryIndex: entryIndex,
                latch: latch,
                localSchedules: localSchedules,
                localTokens: localTokens,
                ordinal: ordinal,
                rule: rule,
                tick: tick,
                trace: trace,
                useMemos: useMemos
            );

            if (local != BindingsResult.Bound) {
                return local;
            }
        }

        return BindingsResult.Bound;
    }
    // One local into its slot: its memo's value while every version the memo captured stands, computed afresh
    // otherwise.
    private BindingsResult BindLocal(CompiledRule rule, int ordinal, RuleLatch? latch, int entryIndex, bool useMemos, RuleSchedule[] localSchedules, long[] localTokens, ulong tick, RuleTraceEvaluation? trace) {
        var bound = rule.Locals![ordinal];

        if ((latch is not null) && useMemos && (entryIndex >= 0)) {
            var bindingSchedule = localSchedules[ordinal];
            var ownerToken = localTokens[ordinal];
            ref readonly var entry = ref latch.EntryAt(entryIndex: entryIndex);

            if ((entry.MemoSlot > 0) && (ordinal < entry.MemoLength)) {
                ref readonly var memo = ref latch.MemoAt(memoSlot: entry.MemoSlot, ordinal: ordinal);

                // A local reading a clock row is computed afresh: a memo keeps no wake of its own.
                if (
                    !bindingSchedule.Volatile &&
                    (bindingSchedule.ClockRows.Length == 0) &&
                    (ownerToken != 0L) &&
                    (memo.OwnerToken == ownerToken) &&
                    VersionsMatch(
                        cached: latch.ReadVersions(slot: memo.VersionSlot, length: memo.VersionLength),
                        rows: RowsOf(schedule: bindingSchedule),
                        schedule: bindingSchedule
                    )
                ) {
                    m_host.Locals[ordinal] = memo.Value;
                    trace?.Locals.Add(item: $"{bound.Name}={RuleEvaluation.DescribeFact(
                        isForever: false,
                        kind: bound.Kind,
                        value: memo.Value
                    )}");

                    return BindingsResult.Bound;
                }
            }
        }

        var local = EvaluateLocal(
            bound: bound,
            ordinal: ordinal,
            ruleName: rule.Name,
            tick: tick,
            value: out var value
        );

        if (local != BindingsResult.Bound) {
            trace?.Locals.Add(item: $"{bound.Name}=refused");

            return local;
        }

        if ((latch is not null) && useMemos && (entryIndex >= 0)) {
            var bindingSchedule = localSchedules[ordinal];
            var ownerToken = localTokens[ordinal];

            if (!bindingSchedule.Volatile && (bindingSchedule.ClockRows.Length == 0) && (ownerToken != 0L)) {
                var memoSlot = latch.EnsureMemos(entryIndex: entryIndex, count: rule.Locals!.Length);
                int versionSlot;
                int versionLength;
                {
                    ref readonly var existingMemo = ref latch.MemoAt(memoSlot: memoSlot, ordinal: ordinal);

                    versionSlot = existingMemo.VersionSlot;
                    versionLength = existingMemo.VersionLength;
                }
                CaptureVersions(
                    latch: latch,
                    length: ref versionLength,
                    rows: RowsOf(schedule: bindingSchedule),
                    schedule: bindingSchedule,
                    slot: ref versionSlot
                );

                ref var memo = ref latch.MemoAt(memoSlot: memoSlot, ordinal: ordinal);

                memo.VersionSlot = versionSlot;
                memo.VersionLength = versionLength;
                memo.OwnerToken = ownerToken;
                memo.Value = value;
            }
        }

        trace?.Locals.Add(item: $"{bound.Name}={RuleEvaluation.DescribeFact(
            isForever: false,
            kind: bound.Kind,
            value: value
        )}");

        return BindingsResult.Bound;
    }

    // The judged locals a Level rule's gate computes on their first read (ILocalBinder), one bit an ordinal, or 0 for a
    // rule that computes them first: an Edge rule, whose local that cannot evaluate holds its edge where a closed gate
    // would reset it; a rule with more locals than the mask holds; and a traced evaluation, which wants every local.
    private static ulong PendingLocals(CompiledRule rule, RuleTraceEvaluation? trace) {
        if ((trace is not null) || (rule.Mode == ActionTriggerMode.Edge) || (rule.Locals is not { Length: > 0 and <= 64 } locals)) {
            return 0UL;
        }

        var pending = 0UL;

        for (var ordinal = 0; (ordinal < locals.Length); ordinal++) {
            if (!rule.IsDeferred(ordinal: ordinal)) {
                pending |= (1UL << ordinal);
            }
        }

        return pending;
    }
    // Takes a rule's judged locals as computed on first read for the evaluation in flight, or returns false for a host
    // that computes them first.
    private bool PendLocals(CompiledRule rule, ulong pending, RuleLatch latch, int entryIndex, bool useMemos, RuleSchedule[] localSchedules, long[] localTokens, ulong tick) {
        if ((pending == 0UL) || !m_host.PendLocals(binder: this, pending: pending)) {
            return false;
        }

        m_host.ReserveLocals(rule.Locals!.Length);
        m_lazyRule = rule;
        m_lazyLatch = latch;
        m_lazyEntryIndex = entryIndex;
        m_lazyUseMemos = useMemos;
        m_lazySchedules = localSchedules;
        m_lazyLocalTokens = localTokens;
        m_lazyTick = tick;
        m_lazyRefusal = BindingsResult.Bound;

        return true;
    }
    // Ends PendLocals: an open gate fires over every judged local, so the ones it did not read are computed now, in
    // declared order, as they would have been before it. Answers the first refusal any read or computed local met.
    private BindingsResult SettleLocals(bool open) {
        var left = m_host.SettleLocals();
        var rule = m_lazyRule!;

        while (open && (left != 0UL) && (m_lazyRefusal == BindingsResult.Bound)) {
            var ordinal = System.Numerics.BitOperations.TrailingZeroCount(value: left);

            left &= (left - 1UL);
            m_lazyRefusal = BindLocal(
                entryIndex: m_lazyEntryIndex,
                latch: m_lazyLatch,
                localSchedules: m_lazySchedules!,
                localTokens: m_lazyLocalTokens!,
                ordinal: ordinal,
                rule: rule,
                tick: m_lazyTick,
                trace: null,
                useMemos: m_lazyUseMemos
            );
        }

        var refusal = m_lazyRefusal;

        m_lazyRule = null;
        m_lazyLatch = null;
        m_lazyEntryIndex = -1;
        m_lazyUseMemos = false;
        m_lazySchedules = null;
        m_lazyLocalTokens = null;

        return refusal;
    }
    void ILocalBinder.Bind(int ordinal) {
        var bound = BindLocal(
            entryIndex: m_lazyEntryIndex,
            latch: m_lazyLatch,
            localSchedules: m_lazySchedules!,
            localTokens: m_lazyLocalTokens!,
            ordinal: ordinal,
            rule: m_lazyRule!,
            tick: m_lazyTick,
            trace: null,
            useMemos: m_lazyUseMemos
        );

        if (m_lazyRefusal == BindingsResult.Bound) {
            m_lazyRefusal = bound;
        }
    }
}
