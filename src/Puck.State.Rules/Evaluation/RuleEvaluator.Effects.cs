using System.Globalization;
using System.Runtime.InteropServices;

namespace Puck.State.Rules;

public sealed partial class RuleEvaluator {
    private readonly List<IRuleEffect> m_deferred = [];
    // What each queued arm's declared sources read, in one buffer: the slot a queued arm owns starts at its entry in
    // m_deferredValues, and the same values answer its preflight and its delivery.
    private readonly List<int> m_deferredValues = [];
    // The host's bindings each queued arm was queued under, which its preflight and delivery run under again.
    private readonly List<long> m_deferredBindings = [];
    private Outcome[] m_armOutcomes = new Outcome[16];

    private int m_armOutcomeCount;

    // What firing one effect, or a sequence of them, answered. The zero value is a fault, so a step nothing set refuses
    // the firing as a fault does: a faulted step decides nothing, and the firing it belongs to is Faulted rather than
    // Refused.
    private enum Step : byte {
        Faulted = 0,
        Refused,
        Done,
    }
    // What one firing proposes: its scope's mark, how many arms were queued below it, and what its steps folded to.
    private readonly record struct Proposal(FiringDecision Decision, int Mark, int Queued);

    private static long ScheduleDueTick(ulong tick, long delayTicks, out ExpressionFault fault) {
        var failed = ((delayTicks < 0L) || (tick > ((ulong)(long.MaxValue - Math.Max(
            val1: 0L,
            val2: delayTicks
        )))));

        fault = (failed
            ? ExpressionFault.Domain
            : ExpressionFault.None
        );

        return (failed
            ? 0L
            : checked((((long)tick) + delayTicks))
        );
    }
    // One firing is one journal scope. Every reversible effect lands in it; an irreversible arm is queued at
    // whatever depth it sits, validated against the state the scope proposes to commit, and fired only after the
    // commit. A refusal anywhere before the commit rewinds the scope and discards the queue, and so does anything
    // thrown out of an effect, a host, or an arm's preflight: the scope never outlives the firing, whichever way
    // the firing ends. A rewound firing moved nothing, and says so.
    private RuleOutcome FireRule(CompiledRule rule, ulong tick, ulong stepTicks, out bool applied) => FireEffects(
        applied: out applied,
        effects: rule.Effects,
        ruleName: rule.Name,
        stepTicks: stepTicks,
        tick: tick
    );

    /// <summary>Fires one effect sequence as one firing: one journal scope, committed when every required effect
    /// succeeds and rewound otherwise, with each irreversible arm queued and fired after the commit.</summary>
    /// <param name="effects">The effects, in authored order.</param>
    /// <param name="ruleName">The rule a refusal names.</param>
    /// <param name="tick">The simulation tick.</param>
    /// <param name="stepTicks">The engine ticks this step advances.</param>
    /// <param name="applied">Whether the firing moved the arena.</param>
    /// <param name="prelude">What the host records into the scope the moment it opens, or <see langword="null"/>: the
    /// state its firing decided beside the cells, which then rewinds with them.</param>
    /// <param name="continuation">What the host proposes into the same scope after <paramref name="effects"/> proposed
    /// cleanly, or <see langword="null"/>: the whole is one firing, committed or rewound together with the prelude's
    /// state.</param>
    /// <returns><see cref="RuleOutcome.Fired"/> when the scope committed, <see cref="RuleOutcome.Refused"/> when an
    /// effect refused and <see cref="RuleOutcome.Faulted"/> when one faulted; either rewinds the scope.</returns>
    /// <remarks>A host evaluating a rule kind of its own — a decision's option or its no-choice arm — fires through
    /// here so its effects are one scope, exactly as a rule's own are.</remarks>
    [Replaces(root: typeof(StateArena))]
    public RuleOutcome FireEffects(IRuleEffect[] effects, string ruleName, ulong tick, ulong stepTicks, out bool applied, IFiringPrelude? prelude = null, IFiringContinuation? continuation = null) {
        ArgumentNullException.ThrowIfNull(argument: effects);

        if (effects is [RewindGroupEffect rewind]) {
            var reason = "host has no retained undo arena";

            applied = ((m_host is IArenaUndoHost undo) && undo.TryRewindGroup(group: rewind.Group, reason: out reason));
            if (!applied) {
                ReportRefusal(detail: ((m_host is IArenaUndoHost) ? reason : "host has no retained undo arena"), effect: rewind.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: ruleName, tick: tick);
                return RuleOutcome.Refused;
            }
            m_firingsRun++;
            return RuleOutcome.Fired;
        }

        var firing = new EffectFiring(
            EngineTick: m_host.EngineTick,
            RuleName: ruleName,
            StepTicks: stepTicks,
            Tick: tick
        );
        var queued = m_deferred.Count;
        var mark = m_host.BeginStateTransaction();

        applied = false;

        // An effect that meets a fault answers Faulted and one that refuses answers Refused; either rewinds the firing.
        Step proposed;

        try {
            prelude?.Record(journal: m_host.Arena.Journal);
            proposed = ProposeEffects(
                applied: ref applied,
                continuation: continuation,
                effects: effects,
                firing: in firing,
                queued: queued,
                ruleName: ruleName
            );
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

        if (m_host.Arena.FenceFaulted) {
            proposed = Step.Faulted;
        }

        return Commit(
            applied: ref applied,
            firing: in firing,
            proposal: new Proposal(
                Decision: ((proposed == Step.Done)
                    ? FiringDecision.Fires
                    : ((proposed == Step.Faulted)
                        ? FiringDecision.Faulted
                        : FiringDecision.Refused)),
                Mark: mark,
                Queued: queued
            )
        );
    }

    // The one door a firing's scope closes through, switching on what the firing decided: a faulted or refused firing
    // rewinds cells, edge bit and decision state together and discards what it queued; a gate that closed or an Edge that
    // was held commits the scope with only its bookkeeping in it; a firing that fires commits, installs the
    // transactional arms and delivers the rest.
    private RuleOutcome Commit(in Proposal proposal, in EffectFiring firing, ref bool applied) {
        var mark = proposal.Mark;
        var queued = proposal.Queued;

        switch (proposal.Decision) {
            case FiringDecision.Closed:
            case FiringDecision.Held:
                // No effect ran, so nothing but the edge bit is in the scope and no host has anything to resynchronise.
                m_host.Arena.Commit(mark: mark);

                return RuleOutcome.Idle;
            case FiringDecision.Fires:
                break;
            default: {
                    var rewinding = LiftFence();

                    try {
                        m_host.RewindStateTransaction(mark: mark);
                    } finally {
                        RestoreFence(lifted: rewinding);
                    }
                }
                DiscardQueued(from: queued);
                applied = false;

                return ((proposal.Decision == FiringDecision.Faulted)
                    ? RuleOutcome.Faulted
                    : RuleOutcome.Refused);
        }

        var ruleName = firing.RuleName;
        var tick = firing.Tick;

        m_firingsRun++;

        // The host's own books at a commit (its publication, a document it installs, its facts' versions) are kept with
        // the fence lifted (LiftFence); each arm is delivered under it, as the rule's own work.
        var lifted = LiftFence();

        try {
            m_commitArenaOnly = m_host.CommitStateTransaction(mark: mark);
        } finally {
            RestoreFence(lifted: lifted);
        }

        // An arm is the only work during rule evaluation that changes host state (a pose, a spawn, an install), so a
        // firing that queued one brings the host's fact versions up to date once its arms are delivered; arena writes
        // move row versions on their own.
        var armed = (m_deferred.Count > queued);

        m_commitArmed = armed;
        if (armed) {
            m_armed.Increment();
        }

        // The scope is closed. The transactional arms install first, as the unit the host prepared, and the rest are
        // delivered in authored order: a delivery that refuses is counted, undoes nothing, and stops no later
        // delivery. Every firing reads the queue from its own mark up, so an arm left below it would never
        // fire again and never leave: the queue is emptied however the firing ends.
        try {
            lifted = LiftFence();
            try {
                m_host.Committed(scope: mark);

                if (QueuedTransactional(from: queued)) {
                    m_host.CommitTransactional(firing: in firing);
                    applied = true;
                }
            } finally {
                RestoreFence(lifted: lifted);
            }

            for (var index = queued; (index < m_deferred.Count); index++) {
                var arm = m_deferred[index];

                if ((arm.Needs & EffectNeeds.Transactional) != EffectNeeds.None) {
                    continue;
                }

                var current = m_host.CaptureBinding();

                m_host.ApplyBinding(binding: m_deferredBindings[index]);

                bool delivered;
                EffectRefusal refusal;
                StateFenceException? withheld = null;

                try {
                    delivered = Deliver(
                        arm: arm,
                        firing: (firing with { Values = ValuesOf(index: index) }),
                        refusal: out refusal
                    );
                } catch (StateFenceException refused) {
                    delivered = false;
                    refusal = EffectRefusal.None;
                    withheld = refused;
                } finally {
                    m_host.ApplyBinding(binding: current);
                }

                // Past the commit nothing rewinds, so a delivery the arena refused a row to is one refused delivery:
                // counted here, where the latch is taken, and never the committed firing's fault.
                if (m_host.Arena.TakeFenceFault() || (withheld is not null)) {
                    ReportRefusal(
                        detail: (withheld?.Message ?? "a row is withheld from the readers the firing's rule decides for"),
                        effect: arm.Describe,
                        refusal: RuleEffectRefusal.WithheldFromAudience,
                        ruleName: ruleName,
                        tick: tick
                    );
                } else if (delivered) {
                    applied |= arm.SubmitsMutation;
                } else {
                    ReportRefusal(
                        effect: arm.Describe,
                        fallback: RuleEffectRefusal.IrreversibleArmFailed,
                        refusal: in refusal,
                        ruleName: ruleName,
                        tick: tick
                    );
                }
            }
        } finally {
            DiscardQueued(from: queued);
            if (armed) {
                lifted = LiftFence();
                try {
                    m_host.RefreshFacts();
                } finally {
                    RestoreFence(lifted: lifted);
                }
            }
        }

        return RuleOutcome.Fired;
    }
    // Delivers one irreversible arm after its firing's commit. Past the commit nothing rewinds, so an arm whose
    // evaluation faulted refuses its own delivery.
    private bool Deliver(IRuleEffect arm, in EffectFiring firing, out EffectRefusal refusal) => arm.TryDeliverAfterCommit(
        firing: in firing,
        host: m_host,
        refusal: out refusal
    );
    // Everything a firing does before its commit: the reversible effects, then each queued arm's preflight against
    // the state they propose, then the host's preparation of the transactional arms as one unit. False means
    // refused, already reported.
    private Step ProposeEffects(IRuleEffect[] effects, string ruleName, in EffectFiring firing, int queued, ref bool applied, IFiringContinuation? continuation = null) {
        var sequence = FireSequence(
            applied: ref applied,
            effects: effects,
            firing: in firing,
            strict: false
        );

        if (sequence != Step.Done) {
            return sequence;
        }

        if ((continuation is not null) && (continuation.Next(
            firing: in firing,
            queued: CollectionsMarshal.AsSpan(list: m_deferred)[queued..]
        ) is { } next)) {
            try {
                sequence = FireSequence(
                    applied: ref applied,
                    effects: next,
                    firing: in firing,
                    strict: false
                );
            } finally {
                continuation.End();
            }

            if (sequence != Step.Done) {
                return sequence;
            }
        }

        var preflight = (firing with { Preflight = true });

        if (m_deferred.Count > queued) {
            m_host.Preflighting();
        }

        for (var index = queued; (index < m_deferred.Count); index++) {
            var arm = m_deferred[index];
            var current = m_host.CaptureBinding();

            m_host.ApplyBinding(binding: m_deferredBindings[index]);

            Step read;
            bool fired;
            EffectRefusal refusal;

            try {
                read = ReadSources(
                    arm: arm,
                    firing: in firing,
                    start: m_deferredValues[index]
                );
                refusal = EffectRefusal.None;
                fired = ((read == Step.Done) && arm.TryFire(
                    firing: (preflight with { Values = ValuesOf(index: index) }),
                    host: m_host,
                    refusal: out refusal
                ));
            } finally {
                m_host.ApplyBinding(binding: current);
            }

            if (read != Step.Done) {
                return read;
            }

            if (!fired) {
                ReportRefusal(
                    effect: arm.Describe,
                    fallback: RuleEffectRefusal.MutationRejected,
                    refusal: in refusal,
                    ruleName: ruleName,
                    tick: firing.Tick
                );

                return Step.Refused;
            }
        }

        if (
            QueuedTransactional(from: queued) &&
            !m_host.PrepareTransactional(
                firing: in preflight,
                refusal: out var unitRefusal
            )
        ) {
            ReportRefusal(
                effect: "the firing's transactional arms",
                fallback: RuleEffectRefusal.MutationRejected,
                refusal: in unitRefusal,
                ruleName: ruleName,
                tick: firing.Tick
            );

            return Step.Refused;
        }

        if (!m_host.PrepareStateCommit(refusal: out var stateRefusal)) {
            ReportRefusal(effect: "the firing's state transaction", fallback: RuleEffectRefusal.MutationRejected,
                refusal: in stateRefusal, ruleName: ruleName, tick: firing.Tick);
            return Step.Refused;
        }
        return Step.Done;
    }
    private bool QueuedTransactional(int from) {
        for (var index = from; (index < m_deferred.Count); index++) {
            if ((m_deferred[index].Needs & EffectNeeds.Transactional) != EffectNeeds.None) {
                return true;
            }
        }

        return false;
    }
    private void DiscardQueued(int from) {
        if (from < m_deferred.Count) {
            m_armOutcomeCount = m_deferredValues[from];
        }

        m_deferred.RemoveRange(
            count: (m_deferred.Count - from),
            index: from
        );
        m_deferredValues.RemoveRange(
            count: (m_deferredValues.Count - from),
            index: from
        );
        m_deferredBindings.RemoveRange(
            count: (m_deferredBindings.Count - from),
            index: from
        );
    }
    private int ReserveValues(int count) {
        var start = m_armOutcomeCount;

        if ((start + count) > m_armOutcomes.Length) {
            Array.Resize(
                array: ref m_armOutcomes,
                newSize: Math.Max(
                    val1: (start + count),
                    val2: (m_armOutcomes.Length * 2)
                )
            );
        }

        m_armOutcomeCount = (start + count);

        return start;
    }
    // The values a queued arm's sources read, as the view its calls are handed.
    private EffectValues ValuesOf(int index) => ((m_deferred[index].Sources.Length == 0)
        ? default
        : new EffectValues(
            count: m_deferred[index].Sources.Length,
            start: m_deferredValues[index],
            values: m_armOutcomes
        ));
    // Reads an arm's declared sources into the slots from `start`, in declared order. A source that faulted decided
    // nothing: the firing is faulted, and the refusal names the source. An absence is a value the arm answers.
    private Step ReadSources(IRuleEffect arm, int start, in EffectFiring firing) {
        var sources = arm.Sources;
        var reuse = sources.Length > 1 ? EffectSourceReuse.GetValue(sources, static items => FindEarlierSources(items)) : null;

        for (var position = 0; (position < sources.Length); position++) {
            // These answers are local to the source reads before this effect fires. The next effect can see its writes.
            var earlier = reuse?[position] ?? -1;
            var outcome = earlier >= 0 ? m_armOutcomes[start + earlier] : ReadSource(source: in sources[position]);

            m_armOutcomes[(start + position)] = outcome;
            if (outcome.Case == FaultCase.Faulted) {
                ReportRefusal(
                    detail: $"source {position.ToString(provider: CultureInfo.InvariantCulture)} faulted: {RuleEvaluation.DescribeOutcome(outcome: outcome)}",
                    effect: arm.Describe,
                    refusal: RuleEffectRefusal.Arithmetic,
                    ruleName: firing.RuleName,
                    tick: firing.Tick
                );

                return Step.Faulted;
            }
        }

        return Step.Done;
    }
    private static readonly Puck.Abstractions.CodeDerivedTable<EffectSource[], int[]?> EffectSourceReuse = new();

    private static int[]? FindEarlierSources(EffectSource[] sources) {
        int[]? reuse = null;
        for (var position = 1; position < sources.Length; position++) {
            var source = sources[position];
            if (source.Program is null) { continue; }
            for (var earlier = 0; earlier < position; earlier++) {
                var previous = sources[earlier];
                if (!ProgramReuse.SameStableSource(previous.Program, previous.ValueKind, source.Program, source.ValueKind)) { continue; }
                if (reuse is null) {
                    reuse = new int[sources.Length];
                    Array.Fill(reuse, -1);
                }
                reuse[position] = earlier;
                break;
            }
        }
        return reuse;
    }
    private Outcome ReadSource(in EffectSource source) {
        switch (source.Kind) {
            case EffectSourceKind.Key: {
                    var resolved = RuleReads.ResolveKey(
                        keyFrom: source.KeyFrom,
                        literal: source.Literal,
                        reader: m_host
                    );

                    if (resolved.Case == FaultCase.Faulted) {
                        return Outcome.Faulted(why: ExpressionFault.Domain);
                    }

                    return Outcome.Finite(raw: ((resolved.TryNamed(value: out var key) && m_host.Arena.Keys.TryKeyInteger(
                        integer: out var index,
                        key: key
                    ))
                        ? index
                        : -1L));
                }
            case EffectSourceKind.Program: {
                    var frame = new EvaluationFrame(reader: m_host);

                    return RuleExpressions.Evaluate(
                        frame: ref frame,
                        kind: source.ValueKind,
                        program: source.Program!
                    );
                }
            default: {
                    var fact = source.Operand!.Read(reader: m_host);

                    return ((fact.Outcome.Case == FaultCase.Finite)
                        ? Outcome.Finite(raw: fact.ToRaw(kind: source.ValueKind))
                        : fact.Outcome);
                }
        }
    }

    /// <summary>Evaluates one expression program for a host that scores by it: the decision's option score, read
    /// under the binding the host holds. The program is evaluated here, never by the host.</summary>
    /// <param name="program">The program.</param>
    /// <param name="kind">The encoding the program answers in.</param>
    /// <returns>What the program answered: a number, an absence, or a fault.</returns>
    public Outcome Score(CompiledProgram program, CellKind kind) {
        ArgumentNullException.ThrowIfNull(argument: program);

        var frame = new EvaluationFrame(reader: m_host);

        return RuleExpressions.Evaluate(
            frame: ref frame,
            kind: kind,
            program: program
        );
    }

    // Fires one effect sequence in order, returning false on the first refusal. An arm that cannot be rewound is
    // queued rather than fired, at any depth.
    private Step FireSequence(IRuleEffect[] effects, in EffectFiring firing, bool strict, ref bool applied) {
        var trace = m_traceEntry;

        for (var index = 0; (index < effects.Length); index++) {
            var effect = effects[index];

            if ((effect.Needs & EffectNeeds.Irreversible) != EffectNeeds.None) {
                m_deferred.Add(item: effect);
                m_deferredValues.Add(item: ReserveValues(count: effect.Sources.Length));
                m_deferredBindings.Add(item: m_host.CaptureBinding());
                trace?.Effects.Add(item: $"{effect.Describe}: queued");

                continue;
            }

            var serial = m_refusalSerial;
            var fired = FireOne(
                effect: effect,
                firing: in firing,
                moved: out var moved,
                strict: strict
            );

            applied |= moved;
            trace?.Effects.Add(item: DescribeTracedEffect(
                applied: moved,
                effect: effect,
                refused: (m_refusalSerial != serial)
            ));
            if (fired != Step.Done) {
                return fired;
            }

            // Every write a scope holds is a record the rewind needs, so the record is what a firing is bounded by:
            // checked between effects, it refuses the sequence the way any refused effect does.
            if (m_host.Arena.Journal.OverCeiling) {
                ReportRefusal(
                    detail: $"its writes hold {m_host.Arena.Journal.Bytes.ToString(provider: CultureInfo.InvariantCulture)} bytes of undo record, past the {ArenaCapacity.MaxJournalBytes.ToString(provider: CultureInfo.InvariantCulture)}-byte ceiling; write fewer cells in one firing, or split the work across rules",
                    effect: effect.Describe,
                    refusal: RuleEffectRefusal.JournalCeiling,
                    ruleName: firing.RuleName,
                    tick: firing.Tick
                );

                return Step.Refused;
            }
        }

        return Step.Done;
    }
    // Returns false only when the effect refused, which rewinds the enclosing scope; an effect that fired without
    // moving the arena, or that could not move its destination, returns true with `moved` false.
    private Step FireOne(IRuleEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;

        switch (effect) {
            case ClaimEffect claim:
                return FireClaim(effect: claim, firing: in firing, moved: out moved, strict: strict);
            case ClaimPairEffect pair:
                return FireClaimPair(effect: pair, firing: in firing, moved: out moved, strict: strict);
            case ReleaseEffect release:
                return FireRelease(effect: release, firing: in firing, moved: out moved);
            case ForEachPoolEffect each:
                return FireForEachPool(effect: each, firing: in firing, moved: out moved, strict: strict);
            case InstanceFieldWriteEffect fieldWrite:
                return FireInstanceFieldWrite(effect: fieldWrite, firing: in firing, moved: out moved);
            case StaticInstanceFieldWriteEffect staticWrite:
                return FireStaticInstanceFieldWrite(effect: staticWrite, firing: in firing, moved: out moved);
            case InstanceFieldScheduleEffect fieldSchedule:
                return FireInstanceFieldSchedule(effect: fieldSchedule, firing: in firing, moved: out moved);
            case InstanceFieldVectorWriteEffect vectorWrite:
                return FireInstanceFieldVectorWrite(effect: vectorWrite, firing: in firing, moved: out moved);
            case IfEffect branch:
                return FireIf(
                    effect: branch,
                    firing: in firing,
                    moved: out moved,
                    strict: strict
                );
            case TransactionEffect savepoint:
                return FireSavepoint(
                    effect: savepoint,
                    firing: in firing,
                    moved: out moved
                );
            case TransformStateEffect transform:
                return FireTransform(
                    effect: transform,
                    firing: in firing,
                    moved: out moved
                );
            case VectorCopyEffect or VectorMixEffect or VectorMeanEffect or VectorNearestEffect or VectorRememberEffect or VectorPointEffect:
                return FireVector(
                    effect: ((VectorEffect)effect),
                    firing: in firing,
                    moved: out moved
                );
            case PushStateEffect push:
                return FirePush(
                    effect: push,
                    firing: in firing,
                    moved: out moved
                );
            case GenerateEffect generate:
                return Apply(
                    effect: effect,
                    firing: in firing,
                    moved: out moved,
                    mutation: Mutation.Generate(rowOrdinal: generate.RowOrdinal)
                );
            case RemoveStateCellEffect remove:
                return FireRemove(
                    effect: remove,
                    firing: in firing,
                    moved: out moved,
                    strict: strict
                );
            case TallyAddEffect tally:
                return FireTallyAdd(effect: tally, firing: in firing, moved: out moved, strict: strict);
            case TallyResetEffect reset:
                return FireTallyReset(effect: reset, firing: in firing, moved: out moved);
            case WindowPushEffect windowPush:
                return FireWindowPush(effect: windowPush, firing: in firing, moved: out moved);
            case WindowResetEffect windowReset:
                return FireWindowReset(effect: windowReset, firing: in firing, moved: out moved);
            case PacedFoldEffect paced:
                return FirePaced(effect: paced, firing: in firing, moved: out moved, strict: strict);
            case IStateWriteEffect write:
                return FireWrite(
                    effect: effect,
                    firing: in firing,
                    moved: out moved,
                    strict: strict,
                    write: write
                );
            default:
                return FireArm(
                    effect: effect,
                    firing: in firing,
                    moved: out moved
                );
        }
    }
    private Step FireClaim(ClaimEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;

        if (((uint)effect.BindingSlot) >= ((uint)bindings.Length)) {
            ReportRefusal(detail: "this host exposes no pool-instance binding register", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        if (!m_host.Arena.TryClaim(poolOrdinal: effect.Pool.Ordinal, time: m_host.Time, handle: out var handle, reason: out var reason)) {
            ReportRefusal(detail: reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        return FireClaimBody(effects: effect.Effects, bindingSlot: effect.BindingSlot, handle: handle, firing: in firing, strict: strict, moved: out moved);
    }
    private Step FireClaimPair(ClaimPairEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;

        if (
            (((uint)effect.BindingSlot) >= ((uint)bindings.Length)) ||
            (((uint)effect.LeftBindingSlot) >= ((uint)bindings.Length)) ||
            (((uint)effect.RightBindingSlot) >= ((uint)bindings.Length)) ||
            (bindings[effect.LeftBindingSlot].PoolOrdinal != effect.LeftPool.Ordinal) ||
            (bindings[effect.RightBindingSlot].PoolOrdinal != effect.RightPool.Ordinal)
        ) {
            ReportRefusal(detail: "a pair endpoint binding is absent", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        if (!m_host.Arena.TryClaimPair(
            poolOrdinal: effect.Pool.Ordinal,
            leftHandle: bindings[effect.LeftBindingSlot],
            rightHandle: bindings[effect.RightBindingSlot],
            time: m_host.Time,
            handle: out var handle,
            reason: out var reason
        )) {
            ReportRefusal(detail: reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }

        return FireClaimBody(effects: effect.Effects, bindingSlot: effect.BindingSlot, handle: handle, firing: in firing, strict: strict, moved: out moved);
    }
    // Both claim kinds restore their lexical register even when a body refuses or throws. A successful claim
    // counts as movement independently of whether its initializer writes anything.
    private Step FireClaimBody(IRuleEffect[] effects, int bindingSlot, StateInstanceHandle handle, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;
        var previous = bindings[bindingSlot];

        bindings[bindingSlot] = handle;
        try {
            var bodyMoved = false;

            var sequence = FireSequence(applied: ref bodyMoved, effects: effects, firing: in firing, strict: strict);

            if (sequence != Step.Done) {
                return sequence;
            }
            moved = true;
            return Step.Done;
        } finally {
            bindings[bindingSlot] = previous;
        }
    }
    private Step FireRelease(ReleaseEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;

        if ((((uint)effect.BindingSlot) >= ((uint)bindings.Length)) || (bindings[effect.BindingSlot].PoolOrdinal != effect.Pool.Ordinal)) {
            ReportRefusal(detail: "the released pool binding is absent", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        if (!m_host.Arena.TryRelease(handle: bindings[effect.BindingSlot], reason: out var reason)) {
            ReportRefusal(detail: reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        moved = true;
        return Step.Done;
    }
    private Step FireForEachPool(ForEachPoolEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;

        if (((uint)effect.BindingSlot) >= ((uint)bindings.Length)) {
            ReportRefusal(detail: "this host exposes no pool-instance binding register", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        var snapshot = PoolHandles(pool: effect.Pool, bindingSlot: effect.BindingSlot);
        var previous = bindings[effect.BindingSlot];

        try {
            foreach (var handle in snapshot) {
                if (!m_host.Arena.TryResolve(handle: handle, position: out _)) {
                    continue;
                }

                bindings[effect.BindingSlot] = handle;
                var sequence = FireSequence(effects: effect.Effects, firing: in firing, strict: strict, applied: ref moved);

                if (sequence != Step.Done) {
                    return sequence;
                }
            }
            return Step.Done;
        } finally {
            bindings[effect.BindingSlot] = previous;
        }
    }
    private Step FireInstanceFieldWrite(InstanceFieldWriteEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;

        if ((((uint)effect.BindingSlot) >= ((uint)bindings.Length)) || (bindings[effect.BindingSlot].PoolOrdinal != effect.Pool.Ordinal)) {
            ReportRefusal(detail: "the target pool binding is absent", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        var handle = bindings[effect.BindingSlot];

        if (effect.Field.Kind == CellKind.Text) {
            var text = effect.Text;

            if ((text is null) && !TryReadText(effect: effect, firing: in firing, source: effect.Source.Operand, step: out var textStep, text: out text)) {
                return textStep;
            }
            if (!m_host.Arena.TryWrite(handle: handle, fieldOrdinal: effect.Field.Ordinal, value: CellValue.Text(value: text), reason: out var textReason)) {
                ReportRefusal(detail: textReason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }
        } else {
            if (!TryReadValue(effect: effect, source: effect.Source, kind: effect.Field.Kind, firing: in firing, raw: out var raw, step: out var read)) {
                return read;
            }

            if (!m_host.Arena.TryWriteLive(handle: handle, fieldOrdinal: effect.Field.Ordinal, operand: raw, write: effect.Write, time: m_host.Time, reason: out var numericReason)) {
                ReportRefusal(detail: numericReason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }
        }
        moved = true;
        return Step.Done;
    }
    private Step FireStaticInstanceFieldWrite(StaticInstanceFieldWriteEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;
        if (!m_host.Arena.TryResolvePoolSlot(poolOrdinal: effect.Pool.Ordinal, slot: effect.Handle.Slot, handle: out var handle)) {
            ReportRefusal(detail: $"State pool '{effect.Pool.Name.Value}' slot {effect.Handle.Slot} is absent.", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        if (effect.Field.Kind == CellKind.Text) {
            var text = effect.Text;

            if ((text is null) && !TryReadText(effect: effect, firing: in firing, source: effect.Source.Operand, step: out var textStep, text: out text)) {
                return textStep;
            }
            if (!m_host.Arena.TryWrite(handle: handle, fieldOrdinal: effect.Field.Ordinal, value: CellValue.Text(value: text), reason: out var textReason)) {
                ReportRefusal(detail: textReason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }
        } else {
            if (!TryReadValue(effect: effect, source: effect.Source, kind: effect.Field.Kind, firing: in firing, raw: out var raw, step: out var read)) {
                return read;
            }
            if (!m_host.Arena.TryWriteLive(handle: handle, fieldOrdinal: effect.Field.Ordinal, operand: raw, write: effect.Write, time: m_host.Time, reason: out var reason)) {
                ReportRefusal(detail: reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }
        }
        moved = true;
        return Step.Done;
    }
    private Step FireInstanceFieldSchedule(InstanceFieldScheduleEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;
        StateInstanceHandle handle;

        if (effect.BindingSlot >= 0) {
            var bindings = m_host.InstanceBindings;

            if ((((uint)effect.BindingSlot) >= ((uint)bindings.Length)) || (bindings[effect.BindingSlot].PoolOrdinal != effect.Pool.Ordinal)) {
                ReportRefusal(detail: "the target pool binding is absent", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }
            handle = bindings[effect.BindingSlot];
        } else if (!m_host.Arena.TryResolvePoolSlot(poolOrdinal: effect.Pool.Ordinal, slot: effect.StaticSlot, handle: out handle)) {
            ReportRefusal(detail: $"State pool '{effect.Pool.Name.Value}' slot {effect.StaticSlot} is absent.", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        var raw = ScheduleDueTick(delayTicks: effect.DelayTicks, fault: out var fault, tick: firing.Tick);

        if (fault != ExpressionFault.None) {
            RefuseSource(effect: effect, fault: fault, firing: in firing);
            return Step.Faulted;
        }
        if (!m_host.Arena.TryWriteLive(handle: handle, fieldOrdinal: effect.Field.Ordinal, operand: raw, write: StateWriteKind.Set, time: m_host.Time, reason: out var reason)) {
            ReportRefusal(detail: reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        moved = true;
        return Step.Done;
    }
    private Step FireInstanceFieldVectorWrite(InstanceFieldVectorWriteEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;
        var bindings = m_host.InstanceBindings;

        if ((((uint)effect.BindingSlot) >= ((uint)bindings.Length)) || (bindings[effect.BindingSlot].PoolOrdinal != effect.Pool.Ordinal)) {
            ReportRefusal(detail: "the target pool binding is absent", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        ReadOnlySpan<sbyte> source;

        if (effect.Source.Vector is { } vector) {
            var naming = vector.ReadSpan(reader: m_host, span: out source);

            if (naming != FaultCase.Finite) {
                ReportRefusal(detail: ((naming == FaultCase.Faulted) ? RuleReads.KeyFaultReason : "the vector source is absent"), effect: effect.Describe, refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
                return ((naming == FaultCase.Faulted)
                    ? Step.Faulted
                    : Step.Refused);
            }
        } else if ((effect.Source.Pool is { } pool) && (((uint)effect.Source.BindingSlot) < ((uint)bindings.Length)) && (bindings[effect.Source.BindingSlot].PoolOrdinal == pool.Ordinal) && m_host.Arena.TryReadVector(handle: bindings[effect.Source.BindingSlot], fieldOrdinal: effect.Source.Field.Ordinal, components: out source)) {
        } else {
            ReportRefusal(detail: "the bound vector source is absent or stale", effect: effect.Describe, refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        if (!m_host.Arena.TryWriteVector(handle: bindings[effect.BindingSlot], fieldOrdinal: effect.Field.Ordinal, components: source, reason: out var reason)) {
            ReportRefusal(detail: reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        moved = true;
        return Step.Done;
    }
    private Step FireArm(IRuleEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        var sources = effect.Sources.Length;
        var armed = firing;

        if (sources > 0) {
            var start = ReserveValues(count: sources);

            try {
                var read = ReadSources(
                    arm: effect,
                    firing: in firing,
                    start: start
                );

                if (read != Step.Done) {
                    return read;
                }

                armed = (firing with {
                    Values = new EffectValues(
                        count: sources,
                        start: start,
                        values: m_armOutcomes
                    ),
                });

                return TryFireArm(
                    arm: effect,
                    firing: in armed,
                    moved: out moved
                );
            } finally {
                m_armOutcomeCount = start;
            }
        }

        return TryFireArm(
            arm: effect,
            firing: in armed,
            moved: out moved
        );
    }
    private Step TryFireArm(IRuleEffect arm, in EffectFiring firing, out bool moved) {
        var effect = arm;

        if (effect.TryFire(
            firing: in firing,
            host: m_host,
            refusal: out var refusal
        )) {
            moved = effect.SubmitsMutation;

            return Step.Done;
        }

        moved = false;
        ReportRefusal(
            effect: effect.Describe,
            fallback: RuleEffectRefusal.MutationRejected,
            refusal: in refusal,
            ruleName: firing.RuleName,
            tick: firing.Tick
        );

        return Step.Refused;
    }
    // The condition reads what the firing has already written into its open scope, exactly as any other read would.
    // A faulted condition runs neither branch and is already reported; propagate its refusal to the scope.
    private Step FireIf(IfEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;

        var verdict = Decide(
            gate: effect.Condition,
            ruleName: firing.RuleName
        );

        if (verdict == Verdict.Faulted) {
            if (m_traceEntry is not null) {
                m_traceEffectValue = "condition failed";
            }

            return Step.Faulted;
        }

        var open = (verdict switch {
            Verdict.Open => true,
            Verdict.Closed => false,
            _ => throw new System.Diagnostics.UnreachableException(),
        });

        var branch = (open
            ? effect.Then
            : effect.Else
        );
        var fired = FireSequence(
            applied: ref moved,
            effects: branch,
            firing: in firing,
            strict: strict
        );

        // Set after firing the branch: a nested write's own value narration shares this one-shot slot. Only an
        // armed trace clears the slot, so only an armed trace fills it.
        if (m_traceEntry is not null) {
            m_traceEffectValue = (open
                ? "then"
                : ((effect.Else.Length > 0)
                    ? "else"
                    : "neither"
            ));
        }

        return fired;
    }
    // A savepoint is a nested scope inside the firing. A refused step rewinds it, so earlier siblings survive;
    // onFailure then runs in the firing's own scope and later siblings continue. With no onFailure the refusal
    // propagates, since the firing already rewinds as one. A step that meets a fault in the body refuses, which is the
    // savepoint's refusal and which the savepoint answers: onFailure runs and the firing can commit. A fault in
    // onFailure is the firing's.
    private Step FireSavepoint(TransactionEffect effect, in EffectFiring firing, out bool moved) {
        var arena = m_host.Arena;
        var queued = m_deferred.Count;
        var mark = m_host.BeginStateTransaction();

        moved = false;

        Step held;

        try {
            held = FireSequence(
                applied: ref moved,
                effects: effect.Effects,
                firing: in firing,
                strict: true
            );
        } catch {
            // Scopes close innermost first, so the savepoint rewinds its own before the firing rewinds around it.
            arena.Rewind(mark: mark);
            DiscardQueued(from: queued);

            throw;
        }

        if (held == Step.Done) {
            arena.Commit(mark: mark);

            return Step.Done;
        }

        arena.Rewind(mark: mark);
        DiscardQueued(from: queued);
        moved = false;

        if (effect.OnFailure.Length == 0) {
            return held;
        }

        return FireSequence(
            applied: ref moved,
            effects: effect.OnFailure,
            firing: in firing,
            strict: false
        );
    }
    // A push resolves its value the way a write does, then lands as one ring push so the cursor and the slot move
    // together.
    private Step FirePush(PushStateEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        if (!TryReadValue(
            effect: effect,
            firing: in firing,
            kind: KindOf(rowOrdinal: effect.RowOrdinal),
            raw: out var raw,
            source: effect.Source,
            step: out var read
        )) {
            return read;
        }

        return Apply(
            effect: effect,
            firing: in firing,
            moved: out moved,
            mutation: Mutation.Push(
                rowOrdinal: effect.RowOrdinal,
                value: raw
            )
        );
    }
    // A tally add walks the key's probe sequence (StateTally.Find) and lands as plain cell writes through the one
    // mutation door, so the firing's scope rewinds them like any other write. A key the row has not met claims the
    // free bucket the walk ended at, and is refused by name once the row holds its capacity of keys.
    private Step FireTallyAdd(TallyAddEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;

        if (!TrySelectedRow(effect: effect, firing: in firing, live: effect.RowFrom, own: effect.RowOrdinal, rowOrdinal: out var rowOrdinal, step: out var selected)) {
            return selected;
        }

        var key = effect.LiteralKey;

        if (effect.KeyFrom is { } keyFrom) {
            var resolved = RuleReads.ResolveIndex(reader: m_host, reference: in keyFrom);

            if (resolved.Case == FaultCase.Faulted) {
                ReportRefusal(detail: RuleReads.KeyFaultReason, effect: effect.Describe,
                    refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Faulted;
            }
            if (!resolved.TryNamed(value: out key)) {
                if (!strict) {
                    return Step.Done;
                }
                ReportRefusal(detail: "the tally key names nothing", effect: effect.Describe,
                    refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }
        }
        if (!TryReadValue(effect: effect, firing: in firing, kind: CellKind.Int, raw: out var amount, source: effect.Source, step: out var read)) {
            return read;
        }

        var arena = m_host.Arena;
        var time = m_host.Time;
        var probe = StateTally.Find(arena: arena, capacity: effect.Capacity, key: key, rowOrdinal: rowOrdinal, time: in time);

        switch (probe.Case) {
            case TallyProbeCase.Found: {
                    long count;

                    try {
                        count = checked((probe.Count + amount));
                    } catch (OverflowException) {
                        RefuseSource(effect: effect, fault: ExpressionFault.Domain, firing: in firing);
                        return Step.Faulted;
                    }
                    return WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.CountCell(bucket: probe.Bucket), effect: effect, firing: in firing, moved: ref moved, value: count);
                }
            case TallyProbeCase.Free when (probe.Entries < effect.Capacity): {
                    var step = WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.KeyCell(bucket: probe.Bucket), effect: effect, firing: in firing, moved: ref moved, value: key);

                    if (step == Step.Done) { step = WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.CountCell(bucket: probe.Bucket), effect: effect, firing: in firing, moved: ref moved, value: amount); }
                    if (step == Step.Done) { step = WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.StampCell(bucket: probe.Bucket), effect: effect, firing: in firing, moved: ref moved, value: probe.Epoch); }
                    if (step == Step.Done) { step = WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.EntriesCell, effect: effect, firing: in firing, moved: ref moved, value: (probe.Entries + 1L)); }
                    return step;
                }
            case TallyProbeCase.Free:
                ReportRefusal(detail: $"the tally already holds its capacity of {effect.Capacity.ToString(provider: CultureInfo.InvariantCulture)} keys, so key {key.ToString(provider: CultureInfo.InvariantCulture)} cannot be counted; declare a larger capacity or reset the tally sooner",
                    effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            default:
                ReportRefusal(detail: "the tally's cells hold a table no tally write leaves (a raw write reached them); reset the tally", effect: effect.Describe,
                    refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
        }
    }
    // A reset moves the epoch past every bucket's stamp, which frees them all at once; an empty tally is left as it
    // stands, so a reset of an empty tally moves nothing.
    private Step FireTallyReset(TallyResetEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        if (!TrySelectedRow(effect: effect, firing: in firing, live: effect.RowFrom, own: effect.RowOrdinal, rowOrdinal: out var rowOrdinal, step: out var selected)) {
            return selected;
        }

        var time = m_host.Time;

        StateTally.ReadHeader(arena: m_host.Arena, entries: out var entries, epoch: out var epoch, rowOrdinal: rowOrdinal, time: in time);
        if (entries == 0L) {
            return Step.Done;
        }
        if (epoch == long.MaxValue) {
            RefuseSource(effect: effect, fault: ExpressionFault.Domain, firing: in firing);
            return Step.Faulted;
        }

        var step = WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.EpochCell, effect: effect, firing: in firing, moved: ref moved, value: (epoch + 1L));

        return ((step == Step.Done)
            ? WriteTallyCell(rowOrdinal: rowOrdinal, cell: StateTally.EntriesCell, effect: effect, firing: in firing, moved: ref moved, value: 0L)
            : step);
    }
    private Step FireWindowPush(WindowPushEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        if (!TrySelectedRow(effect: effect, firing: in firing, live: effect.RowFrom, own: effect.RowOrdinal, rowOrdinal: out var rowOrdinal, step: out var selected)) {
            return selected;
        }
        if (!TryReadValue(effect: effect, firing: in firing, kind: effect.RowKind, raw: out var raw, source: effect.Source, step: out var read)) {
            return read;
        }

        var time = m_host.Time;
        var writer = WindowWriter.Take(owner: this, cache: ref m_windowWriter, effect: effect, firing: in firing, rowOrdinal: rowOrdinal);
        var ok = StateWindow.TryPush(
            arena: m_host.Arena,
            consistent: out var consistent,
            rowOrdinal: rowOrdinal,
            time: in time,
            value: raw,
            window: effect.Window,
            writeCell: writer.Write
        );
        var failedStep = writer.Release(moved: out moved);

        if (ok) {
            return Step.Done;
        }
        if (!consistent) {
            ReportRefusal(
                detail: "the window's cells hold a table no window write leaves (a raw write reached them); reset the window",
                effect: effect.Describe,
                refusal: RuleEffectRefusal.MutationRejected,
                ruleName: firing.RuleName,
                tick: firing.Tick
            );
            return Step.Refused;
        }

        return failedStep;
    }
    private Step FireWindowReset(WindowResetEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        if (!TrySelectedRow(effect: effect, firing: in firing, live: effect.RowFrom, own: effect.RowOrdinal, rowOrdinal: out var rowOrdinal, step: out var selected)) {
            return selected;
        }

        var time = m_host.Time;
        var writer = WindowWriter.Take(owner: this, cache: ref m_windowWriter, effect: effect, firing: in firing, rowOrdinal: rowOrdinal);
        var ok = StateWindow.TryReset(
            arena: m_host.Arena,
            moved: out _,
            rowOrdinal: rowOrdinal,
            time: in time,
            writeCell: writer.Write
        );
        var failedStep = writer.Release(moved: out moved);

        return (ok ? Step.Done : failedStep);
    }
    // The evaluator's cached window writer; a firing that finds it taken (a write that fires again) takes its own.
    private WindowWriter? m_windowWriter;
    // A window firing's cell writes through the evaluator's mutation door. Its delegate is bound once at
    // construction, so a firing allocates nothing; Take arms it for one firing and Release disarms it.
    private sealed class WindowWriter {
        private readonly RuleEvaluator m_owner;
        private IRuleEffect? m_effect;
        private EffectFiring m_firing;
        private int m_rowOrdinal;
        private Step m_failed;
        private bool m_wrote;
        private bool m_armed;

        private WindowWriter(RuleEvaluator owner) {
            m_owner = owner;
            Write = WriteCell;
        }

        public WindowCellWriter Write { get; }

        public static WindowWriter Take(RuleEvaluator owner, ref WindowWriter? cache, IRuleEffect effect, in EffectFiring firing, int rowOrdinal) {
            var writer = (((cache is { m_armed: false } cached) ? cached : null) ?? new WindowWriter(owner: owner));

            cache ??= writer;
            writer.m_effect = effect;
            writer.m_firing = firing;
            writer.m_rowOrdinal = rowOrdinal;
            writer.m_failed = Step.Done;
            writer.m_wrote = false;
            writer.m_armed = true;
            return writer;
        }
        // Disarms the writer and returns the step that refused a write, Done when none did.
        public Step Release(out bool moved) {
            moved = m_wrote;
            m_effect = null;
            m_firing = default;
            m_armed = false;
            return m_failed;
        }
        private bool WriteCell(int cell, long value) {
            var step = m_owner.WriteTallyCell(cell: cell, effect: m_effect!, firing: in m_firing, moved: ref m_wrote, rowOrdinal: m_rowOrdinal, value: value);

            if (step == Step.Done) {
                return true;
            }

            m_failed = step;
            return false;
        }
    }
    // The row a firing writes: its fixed row, or the row its live selection names this firing. A selection that names
    // none refuses the firing: the author wrote a value and it would go nowhere. One whose index faulted faults it.
    private bool TrySelectedRow(IRuleEffect effect, in EffectFiring firing, LiveRow? live, int own, out int rowOrdinal, out Step step) {
        step = Step.Done;
        rowOrdinal = own;

        if (live is null) {
            return true;
        }

        var selected = live.Resolve(reader: m_host);

        if (selected.TryNamed(value: out rowOrdinal)) {
            return true;
        }

        ReportRefusal(
            detail: ((selected.Case == FaultCase.Faulted)
                ? $"{RuleReads.KeyFaultReason}; '{live.Spelling}' selects no row"
                : $"{RuleEvaluation.DescribeFault(fault: ExpressionFault.Absent)}; '{live.Spelling}' selects no row"),
            effect: effect.Describe,
            refusal: RuleEffectRefusal.Arithmetic,
            ruleName: firing.RuleName,
            tick: firing.Tick
        );
        step = ((selected.Case == FaultCase.Faulted) ? Step.Faulted : Step.Refused);

        return false;
    }
    private Step WriteTallyCell(IRuleEffect effect, in EffectFiring firing, int rowOrdinal, int cell, long value, ref bool moved) {
        var step = Apply(
            effect: effect,
            firing: in firing,
            moved: out var landed,
            mutation: Mutation.Written(
                key: StateTally.KeyOf(arena: m_host.Arena, cell: cell),
                operand: value,
                rowOrdinal: rowOrdinal,
                write: StateWriteKind.Set
            )
        );

        moved |= landed;
        return step;
    }
    // Under a savepoint a remove of an absent cell is submitted and refused by the door rather than skipped, so a
    // step that cannot do its work rolls its savepoint back.
    private Step FireRemove(RemoveStateCellEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;

        // A live row picks its row per firing, and one that selects none refuses as a write's does.
        if (!TrySelectedRow(effect: effect, firing: in firing, live: effect.RowFrom, own: effect.RowOrdinal, rowOrdinal: out var rowOrdinal, step: out var selected)) {
            return selected;
        }

        var resolved = RuleReads.ResolveKey(
            keyFrom: effect.KeyFrom,
            literal: effect.Key,
            reader: m_host
        );

        // A faulted key is never the no-op an absent cell is: the firing refuses whole, strict or not.
        if (resolved.Case == FaultCase.Faulted) {
            ReportRefusal(detail: RuleReads.KeyFaultReason, effect: effect.Describe,
                refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Faulted;
        }

        var key = (resolved.TryNamed(value: out var named)
            ? named
            : default);

        if (!key.IsValid) {
            if (!strict) {
                return Step.Done;
            }
            ReportRefusal(detail: "the remove address names no held cell", effect: effect.Describe,
                refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }
        if (
            !strict &&
            !m_host.Arena.TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out _
        )
        ) {
            return Step.Done;
        }

        return Apply(
            effect: effect,
            firing: in firing,
            moved: out moved,
            mutation: Mutation.Remove(
                key: key,
                rowOrdinal: rowOrdinal
            )
        );
    }
    // The transform's rows, keys, cells and values were resolved once at compile time; a firing substitutes only
    // the parts a rule resolves fresh, and it substitutes them as a value rather than by rebuilding the record.
    private Step FireTransform(TransformStateEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        var fromResolved = RowOrdinal(row: effect.FromRow);
        var toResolved = RowOrdinal(row: effect.ToRow);
        var keyResolved = ((effect.KeyRef is { } indirection)
            ? RuleReads.ResolveReference(
                reader: m_host,
                reference: in indirection
            )
            : Resolved<CellKey>.Nothing);

        if (
            (fromResolved.Case == FaultCase.Faulted) ||
            (toResolved.Case == FaultCase.Faulted) ||
            (keyResolved.Case == FaultCase.Faulted)
        ) {
            ReportRefusal(detail: RuleReads.KeyFaultReason, effect: effect.Describe,
                refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Faulted;
        }

        // A live row that selected none substitutes no row, and a key that named nothing the invalid key.
        var fromRowOrdinal = (fromResolved.TryNamed(value: out var fromNamed) ? fromNamed : -1);
        var toRowOrdinal = (toResolved.TryNamed(value: out var toNamed) ? toNamed : -1);

        var key = (keyResolved.TryNamed(value: out var keyNamed)
            ? keyNamed
            : default);
        var integers = default(TransformIntegers);

        // An argument the rule computes is read as a whole number; one that reads nothing leaves the transform
        // nothing to do, so the firing refuses.
        foreach (var integer in effect.Integers) {
            var reference = integer.Reference;
            var resolved = RuleReads.ResolveIndex(reader: m_host, reference: in reference);

            if (resolved.Case == FaultCase.Faulted) {
                ReportRefusal(detail: RuleReads.KeyFaultReason, effect: effect.Describe,
                    refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Faulted;
            }
            if (!resolved.TryNamed(value: out var value)) {
                ReportRefusal(detail: "an argument the rule computes read nothing", effect: effect.Describe,
                    refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
                return Step.Refused;
            }

            integers = integers.With(place: integer.Place, value: value);
        }

        var binding = new ArenaTransformBinding(
            bindsKey: (effect.KeyRef is not null),
            fromRowOrdinal: fromRowOrdinal,
            integers: integers,
            key: key,
            toRowOrdinal: toRowOrdinal,
            bindsInstance: ((effect.Arena is ArenaTransform.PushRay ray) && (((uint)ray.OriginBindingSlot) < ((uint)m_host.InstanceBindings.Length))),
            instance: (((effect.Arena is ArenaTransform.PushRay pushRay) && (((uint)pushRay.OriginBindingSlot) < ((uint)m_host.InstanceBindings.Length))) ? m_host.InstanceBindings[pushRay.OriginBindingSlot] : default),
            each: RuleReads.BoundOwnIndex(reader: m_host)
        );

        return ApplyTransform(
            binding: in binding,
            effect: effect,
            firing: in firing,
            moved: out moved,
            transform: effect.Arena
        );
    }
    // A vector transform's own terms carry their own live keys, so its resolved form is built per firing rather
    // than once at compile time.
    private Step FireVector(VectorEffect effect, in EffectFiring firing, out bool moved) {
        moved = false;

        if (!ArenaTransforms.TryVectorTransform(
            catalog: m_host.Catalog,
            effect: effect,
            reader: m_host,
            reason: out var reason,
            transform: out var transform
        )) {
            ReportRefusal(
                detail: reason,
                effect: effect.Describe,
                refusal: RuleEffectRefusal.MutationRejected,
                ruleName: firing.RuleName,
                tick: firing.Tick
            );

            return Step.Refused;
        }

        return ApplyTransform(
            binding: ArenaTransformBinding.None,
            effect: effect,
            firing: in firing,
            moved: out moved,
            transform: transform!
        );
    }
    private Step ApplyTransform(IRuleEffect effect, ArenaTransform transform, in ArenaTransformBinding binding, in EffectFiring firing, out bool moved) {
        if (m_host is not IArenaTransformHost host) {
            moved = false;
            ReportRefusal(
                detail: "this host applies no state transform",
                effect: effect.Describe,
                refusal: RuleEffectRefusal.MutationRejected,
                ruleName: firing.RuleName,
                tick: firing.Tick
            );

            return Step.Refused;
        }
        if (host.TryTransform(
            binding: in binding,
            moved: out moved,
            refusal: out var refusal,
            transform: transform!
        )) {
            return Step.Done;
        }

        ReportRefusal(
            effect: effect.Describe,
            fallback: RuleEffectRefusal.MutationRejected,
            refusal: in refusal,
            ruleName: firing.RuleName,
            tick: firing.Tick
        );

        return Step.Refused;
    }
    // A live row's selection, -1 when there is none to substitute (no live row, or an index selecting none).
    private Resolved<int> RowOrdinal(LiveRow? row) => ((row is { } live)
        ? live.Resolve(reader: m_host)
        : Resolved<int>.Nothing);
    private Step FireWrite(IRuleEffect effect, IStateWriteEffect write, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;

        var ordinal = write.RowOrdinal;

        // A live destination picks its row per firing. An index that selects none is an absence, not a no-op: the
        // author wrote a value and it would go nowhere, so the firing rewinds exactly as an absent source does. The
        // negative-ordinal skip below is the separate, compile-time-absent case.
        if (!TrySelectedRow(effect: effect, firing: in firing, live: write.RowFrom, own: ordinal, rowOrdinal: out ordinal, step: out var selected)) {
            return selected;
        }
        if (ordinal < 0) {
            return Step.Done;
        }

        var written = RuleReads.ResolveKeyForWrite(
            keyFrom: write.KeyFrom,
            literal: write.Key,
            reader: m_host
        );

        if (!written.TryResolved(key: out var key)) {
            ReportRefusal(
                detail: written.Reason,
                effect: effect.Describe,
                refusal: RuleEffectRefusal.MutationRejected,
                ruleName: firing.RuleName,
                tick: firing.Tick
            );

            return ((written.Case == WriteKeyCase.Faulted)
                ? Step.Faulted
                : Step.Refused);
        }

        if (!key.IsValid) {
            if (!strict) {
                return Step.Done;
            }
            ReportRefusal(detail: "the write address names no cell", effect: effect.Describe,
                refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }

        var kind = KindOf(rowOrdinal: ordinal);

        if (kind == CellKind.Text) {
            return FireWriteText(
                effect: effect,
                firing: in firing,
                key: key,
                moved: out moved,
                rowOrdinal: ordinal
            );
        }

        long raw;

        switch (effect) {
            case ScheduleStateEffect schedule: {
                    raw = ScheduleDueTick(
                        delayTicks: schedule.DelayTicks,
                        fault: out var fault,
                        tick: firing.Tick
                    );
                    if (fault != ExpressionFault.None) {
                        RefuseSource(
                            effect: effect,
                            fault: fault,
                            firing: in firing
                        );

                        return Step.Faulted;
                    }

                    break;
                }
            default: {
                    var previousWriteKey = m_host.Scratch.WriteKey;

                    m_host.Scratch.WriteKey = key;
                    try {
                        if (!TryReadValue(
                            effect: effect,
                            firing: in firing,
                            kind: kind,
                            raw: out raw,
                            source: ((IValueSourcedEffect)write).Source,
                            step: out var read
                        )) {
                            return read;
                        }
                    } finally {
                        m_host.Scratch.WriteKey = previousWriteKey;
                    }

                    break;
                }
        }

        if (m_traceEntry is not null) {
            m_traceEffectValue = RuleEvaluation.DescribeFact(
                isForever: false,
                kind: kind,
                value: raw
            );
        }

        return Apply(
            effect: effect,
            firing: in firing,
            moved: out moved,
            mutation: Mutation.Written(
                key: key,
                operand: raw,
                rowOrdinal: ordinal,
                write: write.Write
            )
        );
    }
    private Step FireWriteText(IRuleEffect effect, int rowOrdinal, CellKey key, in EffectFiring firing, out bool moved) {
        moved = false;

        // A schedule row is refused at compile time unless it is kind=Int, so a text row here can only carry a plain
        // write.
        var write = ((WriteEffect)effect);
        var text = write.Text;

        if (write.IsTextEdit) {
            if (!TryReadValue(effect: effect, firing: in firing, kind: CellKind.Int, raw: out var edit, source: write.Source, step: out var editStep)) {
                return editStep;
            }

            var current = ((m_host.Arena.Read(key: key, rowOrdinal: rowOrdinal) is { Kind: CellKind.Text } cell)
                ? (cell.AsText ?? string.Empty)
                : string.Empty);

            if (!TextEdit.TryApply(edit: edit, edited: out text, text: current)) {
                ReportRefusal(
                    detail: $"{edit} is no Unicode scalar to append",
                    effect: effect.Describe,
                    refusal: RuleEffectRefusal.Arithmetic,
                    ruleName: firing.RuleName,
                    tick: firing.Tick
                );

                return Step.Refused;
            }

            if (ReferenceEquals(objA: text, objB: current)) {
                return Step.Done;
            }
        } else if ((text is null) && !TryReadText(effect: effect, firing: in firing, source: write.Source.Operand, step: out var textStep, text: out text)) {
            return textStep;
        }

        return Apply(
            effect: effect,
            firing: in firing,
            moved: out moved,
            mutation: Mutation.WrittenText(
                key: key,
                rowOrdinal: rowOrdinal,
                text: text
            )
        );
    }
    private Step Apply(IRuleEffect effect, in Mutation mutation, in EffectFiring firing, out bool moved) {
        moved = m_host.Apply(
            mutation: in mutation,
            refusal: out var refusal
        );

        if (!refusal.IsRefused) {
            return Step.Done;
        }

        ReportRefusal(
            effect: effect.Describe,
            fallback: RuleEffectRefusal.MutationRejected,
            refusal: in refusal,
            ruleName: firing.RuleName,
            tick: firing.Tick
        );

        return Step.Refused;
    }
    private CellKind KindOf(int rowOrdinal) {
        var layout = m_host.Arena.Layout;

        return ((((uint)rowOrdinal) < ((uint)layout.RowCount))
            ? layout[rowOrdinal].Kind
            : CellKind.Int
        );
    }
    // A Text source that answers no cell skips its effect, as an absent text always has (step Done); one whose address
    // faulted faults the firing, reported here.
    private bool TryReadText(IRuleEffect effect, IRuleOperand? source, in EffectFiring firing, out string text, out Step step) {
        var resolved = RuleEvaluation.ReadText(
            reader: m_host,
            source: source
        );
        var named = resolved.TryNamed(value: out var read);

        text = (read ?? string.Empty);
        step = ((resolved.Case == FaultCase.Faulted)
            ? Step.Faulted
            : Step.Done);
        if (step == Step.Faulted) {
            ReportRefusal(detail: RuleReads.KeyFaultReason, effect: effect.Describe,
                refusal: RuleEffectRefusal.Arithmetic, ruleName: firing.RuleName, tick: firing.Tick);
        }

        return named;
    }
    private void RefuseSource(IRuleEffect effect, in EffectFiring firing, ExpressionFault fault) => ReportRefusal(
        detail: RuleEvaluation.DescribeFault(fault: fault),
        effect: effect.Describe,
        refusal: RuleEffectRefusal.Arithmetic,
        ruleName: firing.RuleName,
        tick: firing.Tick
    );
    // One value read per effect. A forever fact is nothing to copy and skips the effect silently (step Done); an
    // absence is a refusal naming the operations that answer it, so the firing rewinds rather than half-landing; a
    // fault faults the firing.
    private bool TryReadValue(IRuleEffect effect, in CompiledValueSource source, CellKind kind, in EffectFiring firing, out long raw, out Step step) {
        raw = 0L;
        step = Step.Done;

        var frame = new EvaluationFrame(reader: m_host);
        var fact = RuleEvaluation.ReadSource(
            frame: ref frame,
            kind: kind,
            source: in source
        );

        // A program that left no number refuses with its own fault; an operand's absence or fault is worded below.
        if (source.IsExpression && (fact.Outcome.Case is FaultCase.Absent or FaultCase.Faulted)) {
            step = ((fact.Outcome.Case == FaultCase.Faulted)
                ? Step.Faulted
                : Step.Refused);
            RefuseSource(
                effect: effect,
                fault: ((fact.Outcome.Case == FaultCase.Absent)
                    ? ExpressionFault.Absent
                    : fact.Outcome.Fault),
                firing: in firing
            );

            return false;
        }
        if (fact.Outcome.Case == FaultCase.Forever) {
            return false;
        }
        if (fact.Outcome.Case is FaultCase.Absent or FaultCase.Faulted) {
            step = ((fact.Outcome.Case == FaultCase.Faulted)
                ? Step.Faulted
                : Step.Refused);
            ReportRefusal(
                detail: $"{RuleEvaluation.DescribeFault(fault: ((fact.Outcome.Case == FaultCase.Faulted) ? ExpressionFault.Domain : ExpressionFault.Absent))}; the effect did not fire",
                effect: effect.Describe,
                refusal: RuleEffectRefusal.Arithmetic,
                ruleName: firing.RuleName,
                tick: firing.Tick
            );

            return false;
        }

        raw = (source.IsOperand
            ? fact.ToRaw(kind: kind)
            : (fact.Outcome.TryFinite(raw: out var finite)
                ? finite
                : 0L)
        );

        return true;
    }
}
