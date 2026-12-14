namespace Puck.State.Rules;

public sealed partial class RuleEvaluator {
    private readonly RuleLatch[] m_additionalFamilies;
    private readonly RuleDueList?[] m_dueLists;
    // The step span each family's due list last walked at.
    private readonly ulong[] m_dueSteps;
    private readonly List<FactRead> m_movedFacts = [];

    // A drain consumes the host feed. Deliver it to every installed pass, including families already visited this tick.
    internal void DrainFactMoves() {
        m_movedFacts.Clear();
        var all = m_host.DrainFactMoves(into: m_movedFacts);
        if (!all && (m_movedFacts.Count == 0)) { return; }
        foreach (var family in m_dueLists) { family?.ApplyFactMoves(all: all, moves: m_movedFacts); }
    }

    private readonly List<int> m_dueLive = [];
    private int m_groupPasses;

    /// <summary>Gets or sets the tick's firing allowance, or <see langword="null"/> for none. The host opens each tick's
    /// account (<see cref="RuleTickAllowance.BeginTick"/>) before its rule pass; once a tick passes it, the rest of the
    /// tick's due work carries to the next ticks, identically whether schedules are on or off.</summary>
    public RuleTickAllowance? Allowance { get; set; }

    // Whether the tick has passed its allowance and so leaves this rule's remaining work for a later tick: never a rule
    // whose work a later tick could not do (RuleTickAllowance.Transient), and never inside a group pass, which is one
    // unit of its group's progress.
    private bool Carries(CompiledRule rule) => (
        (Allowance is { Exhausted: true } allowance) &&
        (m_groupPasses == 0) &&
        !allowance.Transient(rule: rule)
    );

    private Puck.Abstractions.Counting.WorkCount m_due;
    private Puck.Abstractions.Counting.WorkCount m_elided;

    /// <summary>Evaluates one family of compiled rules in array order, visiting only the rules that are due: a rule
    /// whose schedule cannot name what it reads, one whose last verdict must be judged again (a Level gate that
    /// held, a refusal), and one a row or host fact it reads moved since its last verdict. The arena's moved-row feed
    /// and the host's moved-fact feed push the readers onto the list as they move, so a firing earlier in document
    /// order marks a later reader due in the same tick, and an earlier reader the next tick, exactly where the
    /// version check would have found the move. A rule that is not due is not visited: its in-place evaluation
    /// would reproduce its last verdict bit for bit. A keyed sweep (a keyed row's, the live bodies') due for some of
    /// its bindings judges only theirs.</summary>
    /// <param name="rules">The family, snapshotted by the caller.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <returns><see langword="true"/> when any firing moved the arena.</returns>
    /// <remarks>With <see cref="SchedulingEnabled"/> off it is <see cref="Evaluate(CompiledRule[], RuleLatch, ulong)"/>: every rule, every tick.</remarks>
    [Replaces(root: typeof(StateArena))]
    public bool EvaluateDue(CompiledRule[] rules, RuleLatch latch, ulong stepTicks) {
        ArgumentNullException.ThrowIfNull(argument: latch);
        ArgumentNullException.ThrowIfNull(argument: rules);

        var slot = Array.IndexOf(m_additionalFamilies, latch) + 1;
        if (!SchedulingEnabled) {
            m_dueLists[slot]?.Dispose();
            m_dueLists[slot] = null;

            return Evaluate(latch: latch, rules: rules, stepTicks: stepTicks);
        }

        m_host.RefreshFacts();

        var list = m_dueLists[slot];

        if ((list is null) || !list.Covers(epoch: m_host.FactScheduleEpoch, latch: latch, rules: rules)) {
            list?.SettleElided();
            // A list whose schedules all stand under the new epoch starts over in place rather than being built again.
            if ((list is null) || !list.TryRestart(epoch: m_host.FactScheduleEpoch, latch: latch, rules: rules)) {
                list?.Dispose();
                m_dueLists[slot] = list = new RuleDueList(evaluator: this, latch: latch, rules: rules);
            }
        }

        MarkTraced(list: list);
        // A clock row's wake was converted to a simulation tick at the step's span (ClockWake), so a new span (a rate
        // change) leaves those wakes naming the wrong ticks: every rule is judged again under the new one.
        if (m_dueSteps[slot] != stepTicks) {
            m_dueSteps[slot] = stepTicks;
            list.MarkAll();
        }
        list.Wake(tick: m_host.Tick);
        list.Drain();

        var applied = false;
        var visited = 0;

        for (var index = list.NextDue(from: 0); (index >= 0); index = list.NextDue(from: (index + 1))) {
            // A tick past its allowance leaves the rule due, unvisited, for a later tick.
            if (Carries(rule: rules[index])) {
                continue;
            }
            list.BeginVisit(index: index);
            visited++;
            m_due.Increment();
            m_anyRerun = false;
            m_minWake = ulong.MaxValue;

            var moved = VisitDue(index: index, latch: latch, list: list, stepTicks: stepTicks, whole: out var whole);

            applied |= moved;
            list.Settle(index: index, rerun: m_anyRerun);
            list.RecordWake(index: index, wake: m_minWake, whole: whole);
            list.Drain();
        }

        var elided = list.CountElided();

        m_elided.Add(amount: elided);

        return applied;
    }

    // One due rule's visit, through the door every visit enters: a keyed sweep the list holds per binding runs under the
    // fence EvaluateRule puts any other visit under, and a refusal outside a binding ends it, leaving the rule due in
    // full, since the sweep reached only some of its bindings.
    [Replaces(root: typeof(StateArena))]
    private bool VisitDue(RuleDueList list, int index, RuleLatch latch, ulong stepTicks, out bool whole) {
        var rule = list.Rules[index];
        var kind = list.KindOf(index: index);

        whole = true;
        if (kind is not (RuleDueList.Visit.BodySweep or RuleDueList.Visit.RowSweep or RuleDueList.Visit.FamilySweep)) {
            return ((EvaluateRule(applied: out var ruleMoved, bindings: list.States[index], latch: latch, rule: rule, stepTicks: stepTicks) != RuleOutcome.Idle) | ruleMoved);
        }

        var fence = FenceOf(rule: rule, member: -1L);

        if (fence is null) {
            return Sweep(index: index, kind: kind, list: list, stepTicks: stepTicks, whole: out whole);
        }

        var sweep = (List: list, Index: index, Kind: kind, StepTicks: stepTicks, Whole: true);
        var moved = UnderFence(
            fence: fence,
            refusal: out var refusal,
            state: ref sweep,
            unanswered: false,
            withheld: out var withheld,
            work: static (RuleEvaluator evaluator, ref (RuleDueList List, int Index, RuleDueList.Visit Kind, ulong StepTicks, bool Whole) held) =>
                evaluator.Sweep(index: held.Index, kind: held.Kind, list: held.List, stepTicks: held.StepTicks, whole: out held.Whole)
        );

        whole = sweep.Whole;
        if (withheld) {
            NoteWithheldVisit(refusal: refusal, rule: rule);
            list.MarkNamed(name: rule.Name);
            whole = true;
        }

        return moved;
    }
    private bool Sweep(RuleDueList list, int index, RuleDueList.Visit kind, ulong stepTicks, out bool whole) => (kind switch {
        RuleDueList.Visit.BodySweep => SweepBodies(index: index, list: list, stepTicks: stepTicks, whole: out whole),
        RuleDueList.Visit.RowSweep => SweepRow(index: index, list: list, stepTicks: stepTicks, whole: out whole),
        _ => SweepFamily(index: index, list: list, stepTicks: stepTicks, whole: out whole),
    });

    // A traced rule is judged in full on every tick its trace wants evaluations: a trace wants every binding
    // computed fresh, and a rule that is not due would capture nothing.
    private void MarkTraced(RuleDueList list) {
        if (m_traceAll && (m_traceCaptured.Count < m_traceWanted)) {
            list.MarkAll();

            return;
        }
        if ((m_traceRule is { } traced) && (m_traceCaptured.Count < m_traceWanted)) {
            list.MarkNamed(name: traced);
        }
    }
    // One visit of a body sweep the list holds per body: every body the sweep binds when the rule is due in full (a row
    // every binding reads moved, or its list was just built), otherwise only the bodies due, which include every body
    // that joined or left the set since the last visit bound it (RuleDueList.SnapshotLive). Each binding still passes
    // the version door, so a due body whose own facts did not move keeps its verdict.
    private bool SweepBodies(int index, RuleDueList list, ulong stepTicks, out bool whole) {
        var state = list.States[index];
        var latch = list.Latch;
        var keys = m_host.Arena.Keys;
        var applied = false;
        var full = list.TakeFull(index: index);

        whole = full;

        state.Spent.Visits++;
        state.Spent.Sweeps++;
        CollectSweptBodies(into: m_dueLive, rule: list.Rules[index]);
        list.SnapshotLive(full: full, index: index, live: m_dueLive);
        if (full && (m_dueLive.Count > 0)) {
            state.EnsureBindingCapacity(capacity: m_dueLive.Count);
        }
        latch.BeginSweep();

        var cap = new FiringCap(limit: list.Rules[index].MaxFirings);

        foreach (var body in m_dueLive) {
            if (!full && !list.IsFull(index: index) && !list.IsBodyDue(body: body, index: index)) {
                continue;
            }

            if (!keys.TryResolveIndex(index: body, key: out var key)) {
                list.ClearBinding(binding: body, index: index);

                continue;
            }
            if (cap.Spent || Carries(rule: list.Rules[index])) {
                Defer(binding: body, index: index, key: key, list: list);

                continue;
            }
            applied |= SweepBinding(binding: body, cap: ref cap, full: full, index: index, key: key, list: list, stepTicks: stepTicks);
        }

        m_host.BoundEachKey = default;
        if (full) {
            latch.EndSweep(journal: m_host.Arena.Journal, state: state);
        }
        list.ForgetUnswept(index: index, journal: m_host.Arena.Journal, keys: keys, latch: latch, state: state, swept: full);

        return applied;
    }
    // The bodies a body sweep binds now, in ascending index order: the live bodies for `forEach: $bodies`, or the body
    // index each key of a body-binding iteration spells (RuleIteration.BindsBodies). An in-place sweep binds the same
    // keys through EachKeys, so the scheduled and the in-place sweep judge one set.
    private void CollectSweptBodies(CompiledRule rule, List<int> into) {
        into.Clear();
        if (rule.Iteration is not { BindsBodies: true } iteration) {
            ((ILiveBodies)m_host).CollectLiveBodies(into: into);

            return;
        }
        m_sweptKeyScratch.Clear();
        iteration.Collect(host: m_host, into: m_sweptKeyScratch);

        var keys = m_host.Arena.Keys;

        foreach (var key in m_sweptKeyScratch) {
            if (keys.TryCandidateIndex(index: out var body, key: key)) {
                into.Add(item: body);
            }
        }
    }

    private readonly List<CellKey> m_sweptKeyScratch = [];

    // The latch entry of one binding of a keyed sweep, the one every path that judges or forgets a binding names: the
    // bound key, with the lifetime a host iteration gives it (RuleIteration.Generation).
    internal LatchKey SweepLatchKey(CompiledRule rule, CellKey key, int member = -1) => new(
        Left: key.Ordinal,
        Right: ((member >= 0) ? member : -1),
        LeftGeneration: (rule.Iteration?.Generation(host: m_host, key: key) ?? 0)
    );
    // The index key $member binds for a member's family index, or the invalid key outside a family sweep. The compiler
    // interned every index the swept family carries.
    private CellKey MemberKey(int member) => (((member >= 0) && m_host.Arena.Keys.TryResolveIndex(index: member, key: out var key)) ? key : default);
    // One binding of a keyed sweep the list holds per binding (a body's index, or a row sweep's snapshot position),
    // judged under its key. A verdict that must be judged again keeps the binding due, and so does an outcome that
    // spends the sweep's firing ceiling (FiringCap.Count); a binding a partial sweep could not evaluate is closed
    // exactly as a full sweep's end closes it; and a firing's moves are drained at once, so a binding later in the
    // order that the firing reaches is judged this tick.
    private bool SweepBinding(RuleDueList list, int index, int binding, CellKey key, bool full, ulong stepTicks, ref FiringCap cap, int member = -1) {
        var state = list.States[index];
        var latch = list.Latch;
        var bound = SweepLatchKey(key: key, member: member, rule: list.Rules[index]);
        var firingsRun = m_firingsRun;

        list.ClearBinding(binding: binding, index: index);
        m_host.BoundEachKey = key;
        m_host.BoundMemberKey = MemberKey(member: member);

        // The binding's own deadline, apart from the visit's earliest, so a deadline coming due wakes this binding.
        var visitWake = m_minWake;

        m_minWake = ulong.MaxValue;

        var outcome = EvaluateOnce(
            applied: out var moved,
            binding: bound,
            latch: latch,
            rule: list.Rules[index],
            state: state,
            stepTicks: stepTicks
        );

        list.RecordBindingWake(binding: binding, index: index, wake: m_minWake);
        m_minWake = Math.Min(val1: visitWake, val2: m_minWake);

        if (cap.Count(outcome: outcome) | m_rerun) {
            list.MarkBindingNext(binding: binding, index: index);
        }
        if (!full && !latch.TouchedInSweep(binding: bound, state: state)) {
            latch.Forget(binding: bound, journal: m_host.Arena.Journal, state: state);
        }
        if ((outcome == RuleOutcome.Fired) && (m_firingsRun != firingsRun)) {
            DrainLifted(list: list);
        }

        return moved;
    }
    // A sweep's firing ceiling (CompiledRule.MaxFirings): the evaluations that did not answer idle, counted in the order
    // the sweep judges its bindings, as an in-place sweep counts them. A limit of zero never spends. The ceiling
    // couples a sweep's bindings: whether a binding is judged this tick depends on what every binding before it
    // answered. A visit of the due bindings counts what an in-place sweep counts only while every binding it leaves
    // alone answers idle, so Count answers whether an outcome spent under a ceiling, and a binding that did stays due
    // (SweepBinding): a settled Level firing, which answers fired without running, is met and counted every tick.
    private struct FiringCap(int limit) {
        private int m_spent;

        public readonly bool Spent => ((limit > 0) && (m_spent >= limit));

        public bool Count(RuleOutcome outcome) {
            if (outcome == RuleOutcome.Idle) {
                return false;
            }
            m_spent++;

            return (limit > 0);
        }
    }
    // A binding a sweep reached after its firings were spent, its own cap's or the tick's allowance: left as it stands,
    // its latch entry kept as an in-place sweep keeps it, and due on the next tick, when the sweep reaches it again. The
    // due list remembers it exactly, so the work spreads over ticks instead of being judged again in full.
    private void Defer(RuleDueList list, int index, int binding, CellKey key, int member = -1) {
        list.Latch.Touch(binding: SweepLatchKey(key: key, member: member, rule: list.Rules[index]), state: list.States[index]);
        list.MarkBindingNext(binding: binding, index: index);
    }
    // One visit of a keyed row's sweep the list holds per key. Due in full (a cell every binding reads, the swept
    // row's structure or a deadline moved, or its list was just built), it snapshots the row's keys and judges each
    // in cell order, as an in-place sweep does. Otherwise it judges only the due keys, in the same order, over the
    // snapshot its last full visit took: the row's structure has not moved since (RuleDueList.SnapshotStands), so
    // the snapshot is the one an in-place sweep would take now, and it costs the due keys rather than the row. A
    // firing's moves are drained at once, so a key later in the order that the firing reaches is judged this tick
    // and an earlier one next tick; when a firing makes the whole rule due, every later key is judged, over the same
    // snapshot, since a sweep binds the keys the row held as it began.
    private bool SweepRow(int index, RuleDueList list, ulong stepTicks, out bool whole) {
        var rule = list.Rules[index];
        var state = list.States[index];
        var snapshot = list.SnapshotOf(index: index);
        var structure = m_host.Arena.RowStructureVersion(rowOrdinal: rule.ForEachOrdinal);
        var full = list.TakeFull(force: !list.SnapshotStands(index: index, structure: structure), index: index);

        whole = full;
        state.Spent.Visits++;
        if (full) {
            state.Spent.Sweeps++;
            if (snapshot.Structure != structure) {
                EachKeys(rule: rule);
                snapshot.Take(keys: m_eachKeyScratch, structure: structure);
            }
            list.NoteSwept(index: index, structure: structure);
        }

        return SweepPositions(count: snapshot.Count, full: full, index: index, ordinals: snapshot.KeyOrdinals, list: list, members: [], stepTicks: stepTicks);
    }
    // Judges a positional sweep's bindings in order over the snapshot its visit stands on: every one from the start of
    // a full sweep, otherwise the due positions alone until a firing makes the rule due in full, from which every
    // later position is judged.
    private bool SweepPositions(int index, RuleDueList list, bool full, int count, ReadOnlySpan<int> ordinals, ReadOnlySpan<int> members, ulong stepTicks) {
        var state = list.States[index];
        var latch = list.Latch;
        var applied = false;
        var every = full;

        var cap = new FiringCap(limit: list.Rules[index].MaxFirings);

        if (full && (count > 0)) {
            state.EnsureBindingCapacity(capacity: count);
        }

        latch.BeginSweep();
        for (var position = 0; (position < count); position++) {
            every |= list.IsFull(index: index);
            if (!every) {
                position = list.NextBindingDue(from: position, index: index);
                if ((position < 0) || (position >= count)) {
                    break;
                }
            }

            var key = m_host.Arena.Keys.KeyAt(ordinal: ordinals[position]);
            var member = (members.IsEmpty ? -1 : members[position]);

            if (cap.Spent || Carries(rule: list.Rules[index])) {
                Defer(binding: position, index: index, key: key, list: list, member: member);

                continue;
            }
            applied |= SweepBinding(binding: position, cap: ref cap, full: full, index: index, key: key, list: list, member: member, stepTicks: stepTicks);
        }

        m_host.BoundEachKey = default;
        m_host.BoundMemberKey = default;
        if (full) {
            latch.EndSweep(journal: m_host.Arena.Journal, state: state);
        }

        return applied;
    }

    // One visit of a sweep over a row family the list holds per (member, key), as SweepRow is for one row: due in
    // full, it snapshots every member's keys and judges each binding in order; otherwise it judges the due positions
    // over the snapshot its last full visit took, which stands while every member's structure does.
    private bool SweepFamily(int index, RuleDueList list, ulong stepTicks, out bool whole) {
        var rule = list.Rules[index];
        var state = list.States[index];
        var snapshot = list.FamilySnapshotOf(index: index);
        var family = rule.ForEachFamily!.Value;
        // Whether the snapshot stands is the schedule's question of every member's row at once, asked lifted
        // (LiftFence); the keys themselves are read member by member, each under its own readers' fence (FamilyKeys).
        var lifted = LiftFence();
        bool full;
        bool stands;

        try {
            full = list.TakeFull(force: !list.FamilySnapshotStands(index: index), index: index);
            stands = (!full || snapshot.Stands(arena: m_host.Arena, family: family));
        } finally {
            RestoreFence(lifted: lifted);
        }

        whole = full;
        state.Spent.Visits++;
        if (full) {
            state.Spent.Sweeps++;
            if (!stands) {
                EachKeys(rule: rule);
                lifted = LiftFence();
                try {
                    snapshot.Take(arena: m_host.Arena, family: family, keys: m_eachKeyScratch, members: m_eachMemberScratch, span: RuleCompiler.FamilySpan(family: family));
                } finally {
                    RestoreFence(lifted: lifted);
                }
            }
            list.NoteFamilySwept(index: index);
        }

        return SweepPositions(count: snapshot.Count, full: full, index: index, ordinals: snapshot.KeyOrdinals, list: list, members: snapshot.Members, stepTicks: stepTicks);
    }

    internal bool Owns(CompiledRule rule) => ((m_owner is { } owner) && owner.Owns(rule: rule));

    internal RuleSchedule ScheduleOf(CompiledRule rule, RuleLatch.RuleState state) => Schedule(rule: rule, state: state);

    /// <summary>Brings every rule's elided count (<see cref="RuleLatch.RuleSpent.Elided"/>) up to date. A due list
    /// counts a rule's elided ticks when the rule is next visited, so a reader of the spent counts calls this
    /// first.</summary>
    public void SettleSpent() {
        foreach (var list in m_dueLists) {
            list?.SettleElided();
        }
    }
}
