namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    /// <summary>The verdict a solve's refusal slot records: the solver answered.</summary>
    internal const long SolverAnswered = 0;
    /// <summary>The verdict a solve's refusal slot records: no legal answer exists, or a checked choice is illegal.</summary>
    internal const long SolverInfeasible = 1;
    /// <summary>The verdict a solve's refusal slot records: the work budget ran out before the solver could say.</summary>
    internal const long SolverUnknown = 2;

    /// <summary>One solver answer, published as one journal scope: every cell lands or none does. Each of the three
    /// <c>solveFinite</c> models writes its answer through this, so a stored value is always read back (a slot policy
    /// may clamp the operand) and the scope is always closed.</summary>
    /// <remarks>The scope nests in the caller's firing and rewinds on <see cref="Dispose"/> unless
    /// <see cref="Commit"/> closed it.</remarks>
    private ref struct SolverPublication {
        private readonly StateArena m_arena;
        private readonly ArenaTime m_time;
        private readonly CellKey m_slot;
        private readonly int m_mark;
        private bool m_changed;
        private bool m_closed;

        public SolverPublication(in ArenaTransformContext context, CellKey slot) {
            m_arena = context.Arena;
            m_time = context.Time;
            m_slot = slot;
            m_mark = m_arena.BeginScope();
        }

        /// <summary>Stores an integer, skipping a cell that already holds it.</summary>
        public bool TryCell(int row, long wanted, out EffectRefusal refusal) {
            if (m_arena.TryReadLiveNumber(rowOrdinal: row, key: m_slot, time: m_time, value: out var before) && before == wanted) {
                return Applied(refusal: out refusal);
            }
            if (!m_arena.TryWriteLive(rowOrdinal: row, key: m_slot, operand: wanted, write: StateWriteKind.Set, time: m_time, reason: out var reason)) {
                return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
            }
            if (!m_arena.TryReadLiveNumber(rowOrdinal: row, key: m_slot, time: m_time, value: out var after) || after != wanted) {
                return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "solver destination did not retain the verified value", refusal: out refusal);
            }
            m_changed = true;
            return Applied(refusal: out refusal);
        }

        /// <summary>Stores a text cell.</summary>
        public bool TryText(int row, string text, out EffectRefusal refusal) {
            if (!m_arena.TryWriteText(rowOrdinal: row, key: m_slot, text: text, reason: out var reason)) {
                return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
            }
            m_changed = true;
            return Applied(refusal: out refusal);
        }

        /// <summary>Stores a number into an optional slot, which is skipped when the transform names none.</summary>
        public bool TryOptionalCell(int row, long wanted, out EffectRefusal refusal) =>
            row < 0 ? Applied(refusal: out refusal) : TryCell(row: row, wanted: wanted, refusal: out refusal);

        /// <summary>Closes the scope as written and reports whether any cell changed.</summary>
        public bool Commit(out bool moved, out EffectRefusal refusal) {
            m_arena.Commit(mark: m_mark);
            m_closed = true;
            moved = m_changed;
            return Applied(refusal: out refusal);
        }

        public void Dispose() {
            if (!m_closed) { m_arena.Rewind(mark: m_mark); }
        }
    }

    /// <summary>Ends a solve that found no answer. With a refusal slot the firing carries on after recording the verdict
    /// there; without one the transform refuses and the caller's firing rewinds.</summary>
    private static bool SolverVerdict(in ArenaTransformContext context, int refusalRow, CellKey slot, TransformRefusal code,
        string reason, out bool moved, out EffectRefusal refusal) {
        moved = false;
        if (refusalRow < 0) {
            return Refuse(code: code, reason: reason, refusal: out refusal);
        }
        using var publish = new SolverPublication(in context, slot);
        return publish.TryCell(row: refusalRow, wanted: code == TransformRefusal.FiniteConstraintsUnknown ? SolverUnknown : SolverInfeasible, refusal: out refusal) &&
            publish.Commit(moved: out moved, refusal: out refusal);
    }
}
