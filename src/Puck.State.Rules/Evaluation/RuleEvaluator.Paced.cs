using System.Globalization;

using Puck.Maths;

namespace Puck.State.Rules;

public sealed partial class RuleEvaluator {
    // The one door of a paced fold (PacedFoldEffect, StatePace): reads the walk at the destination's key, stamps the
    // inputs as this binding reads them, and then either lets a current answer stand, or (re)starts the walk and weighs
    // at most PerTick members, landing the answer when the walk completes. Every write goes through the mutation door
    // inside the firing's scope, so a refused or faulted firing rewinds the walk with everything else.
    //
    // Invariant: a walk in flight has weighed exactly the members before its cursor over the inputs its stamp names.
    // Enforced here alone: the cursor, the best candidate and the stamp are written together on every firing that moves
    // any of them, and a stamp that differs from the stored one resets the cursor and the candidate before any member
    // is weighed.
    private Step FirePaced(PacedFoldEffect effect, in EffectFiring firing, bool strict, out bool moved) {
        moved = false;

        var written = RuleReads.ResolveKeyForWrite(keyFrom: effect.KeyFrom, literal: effect.Key, reader: m_host);

        if (!written.TryResolved(key: out var key)) {
            ReportRefusal(detail: written.Reason, effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return ((written.Case == WriteKeyCase.Faulted) ? Step.Faulted : Step.Refused);
        }
        if (!key.IsValid) {
            if (!strict) {
                return Step.Done;
            }
            ReportRefusal(detail: "the write address names no cell", effect: effect.Describe, refusal: RuleEffectRefusal.MutationRejected, ruleName: firing.RuleName, tick: firing.Tick);
            return Step.Refused;
        }

        var arena = m_host.Arena;
        var time = m_host.Time;
        var fields = effect.FieldRows;
        var cursor = ReadField(arena: arena, fallback: StatePace.Rest, key: key, row: fields[0], time: in time);
        var chosen = (ReadField(arena: arena, fallback: 0L, key: key, row: fields[1], time: in time) != 0L);
        var score = ReadField(arena: arena, fallback: 0L, key: key, row: fields[2], time: in time);
        var member = ReadField(arena: arena, fallback: 0L, key: key, row: fields[3], time: in time);
        var inputs = ReadField(arena: arena, fallback: 0L, key: key, row: fields[4], time: in time);
        var answered = arena.TryCellSlot(key: key, rowOrdinal: effect.RowOrdinal, slot: out _);
        var stamp = Stamp(arena: arena, effect: effect, time: in time);
        var step = Step.Done;

        if (cursor < 0L) {
            if (answered && (inputs == stamp)) {
                // The answer the walk landed is the fold's over the inputs as they stand.
                if (m_traceEntry is not null) {
                    m_traceEffectValue = "answer stands";
                }
                return Step.Done;
            }
            if (answered) {
                step = Apply(effect: effect, firing: in firing, moved: out var removed, mutation: Mutation.Remove(key: key, rowOrdinal: effect.RowOrdinal));
                moved |= removed;
                if (step != Step.Done) {
                    return step;
                }
            }
            (cursor, chosen, inputs) = (0L, false, stamp);
        } else if (inputs != stamp) {
            // An input moved since the walk began: what it weighed may no longer hold, so it begins again.
            (cursor, chosen, inputs) = (0L, false, stamp);
        }

        var fold = effect.Fold;
        var body = fold.Body.Root(kind: fold.MemberKind);
        var frame = new EvaluationFrame(reader: m_host);
        var context = ProgramContext.Start();
        var position = ((int)cursor);
        var weighed = 0;
        var landed = false;
        var least = (fold.Operation == ExpressionOp.ArgMinimum);

        context.HasMember = true;
        while (true) {
            if (!arena.TryNextLiveNumber(cursor: ref position, key: out _, rowOrdinal: fold.RowOrdinal, time: in time, value: out var candidate)) {
                landed = true;
                break;
            }
            if (weighed == effect.PerTick) {
                // A member is left: the cursor still stands before it, so the next firing weighs it first.
                break;
            }

            var resume = position;

            weighed++;
            context.Member = candidate;

            var applied = body.Run(frame: ref frame, context: ref context);

            switch (context.Halt) {
                case Halt.None:
                    break;
                case Halt.Marked:
                case Halt.Absent:
                    // An absent score is no candidate, as in the one-tick fold.
                    context.Halt = Halt.None;
                    cursor = resume;
                    continue;
                default:
                    RefuseSource(effect: effect, fault: ((context.Halt == Halt.Forever) ? ExpressionFault.Forever : ExpressionFault.Domain), firing: in firing);
                    return Step.Faulted;
            }
            // Raw encodings of one kind order as the values do; a tie keeps the member the row's order reached first.
            if (!chosen || (least ? (applied < score) : (applied > score))) {
                (chosen, score, member) = (true, applied, candidate);
            }
            cursor = resume;
        }

        if (landed) {
            long answer;

            if (chosen) {
                answer = member;
            } else {
                var previousWriteKey = m_host.Scratch.WriteKey;

                m_host.Scratch.WriteKey = key;
                try {
                    if (!TryReadValue(effect: effect, firing: in firing, kind: KindOf(rowOrdinal: effect.RowOrdinal), raw: out answer, source: effect.Fallback, step: out var read)) {
                        return read;
                    }
                } finally {
                    m_host.Scratch.WriteKey = previousWriteKey;
                }
            }

            step = Apply(effect: effect, firing: in firing, moved: out var landedMove, mutation: Mutation.Written(key: key, operand: answer, rowOrdinal: effect.RowOrdinal, write: StateWriteKind.Set));
            moved |= landedMove;
            if (step != Step.Done) {
                return step;
            }
            cursor = StatePace.Rest;
        }
        if (m_traceEntry is not null) {
            m_traceEffectValue = (landed
                ? $"weighed {weighed.ToString(provider: CultureInfo.InvariantCulture)}, landed"
                : $"weighed {weighed.ToString(provider: CultureInfo.InvariantCulture)}, at member position {cursor.ToString(provider: CultureInfo.InvariantCulture)}");
        }

        return WriteFields(effect: effect, firing: in firing, key: key, moved: ref moved, values: [cursor, (chosen ? 1L : 0L), score, member, inputs]);
    }
    // A field cell the walk has not written yet reads as a walk at rest that holds nothing.
    private static long ReadField(StateArena arena, int row, CellKey key, in ArenaTime time, long fallback) => (arena.TryReadLiveNumber(
        key: key,
        rowOrdinal: row,
        time: in time,
        value: out var value
    ) ? value : fallback);
    // Writes each field whose cell does not already hold its value, so a firing writes only what moved.
    private Step WriteFields(PacedFoldEffect effect, in EffectFiring firing, CellKey key, ref bool moved, ReadOnlySpan<long> values) {
        var arena = m_host.Arena;
        var time = m_host.Time;

        for (var index = 0; (index < values.Length); index++) {
            var row = effect.FieldRows[index];

            if (arena.TryReadLiveNumber(key: key, rowOrdinal: row, time: in time, value: out var held) && (held == values[index])) {
                continue;
            }

            var step = Apply(effect: effect, firing: in firing, moved: out var landed, mutation: Mutation.Written(key: key, operand: values[index], rowOrdinal: row, write: StateWriteKind.Set));

            moved |= landed;
            if (step != Step.Done) {
                return step;
            }
        }

        return Step.Done;
    }
    // The stamp of a paced fold's inputs as this binding reads them, never zero. A read of one cell under a literal key
    // or the binding's own key folds that cell's presence and live value; any other read folds its row's content
    // digest. A family member's read folds only for the binding whose member it is, as only that binding makes it.
    private long Stamp(StateArena arena, PacedFoldEffect effect, in ArenaTime time) {
        var hash = ProbeHash.Create();
        var own = RuleReads.BoundOwnIndex(reader: m_host);

        foreach (var input in effect.Inputs) {
            if (input.OwnMember && (own != input.Member)) {
                continue;
            }

            CellKey cell;

            switch (input.Reach) {
                case CellReach.Each:
                case CellReach.MemberEach:
                    cell = m_host.BoundEachKey;
                    break;
                case CellReach.MemberKey:
                    cell = m_host.BoundMemberKey;
                    break;
                case CellReach.Key when input.Key.IsValid:
                    cell = input.Key;
                    break;
                default:
                    hash.Add(value: arena.LiveRowDigest(rowOrdinal: input.RowOrdinal));
                    continue;
            }

            if (arena.TryReadLiveNumber(key: cell, rowOrdinal: input.RowOrdinal, time: in time, value: out var value)) {
                hash.Add(value: 1UL);
                hash.Add(value: ((ulong)value));
            } else {
                hash.Add(value: 0UL);
            }
        }

        return ((long)(hash.Value | 1UL));
    }
}
