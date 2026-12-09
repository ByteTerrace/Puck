namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    /// <summary>The verdict a solve's refusal slot records: the solver answered.</summary>
    internal const long SolverAnswered = 0;
    /// <summary>The verdict a solve's refusal slot records: no legal answer exists, or a checked choice is illegal.</summary>
    internal const long SolverInfeasible = 1;
    /// <summary>The verdict a solve's refusal slot records: the work budget ran out before the solver could say.</summary>
    internal const long SolverUnknown = 2;

    /// <summary>One transform's derived answer, published as one journal scope: every cell lands or none does. The three
    /// <c>solveFinite</c> models and the <c>components</c> projection write through this, so a stored value is always
    /// read back (a row policy may clamp the operand), a cell already holding its value is left alone, and the scope is
    /// always closed.</summary>
    /// <remarks>The scope nests in the caller's firing and rewinds on <see cref="Dispose"/> unless
    /// <see cref="Commit"/> closed it.</remarks>
    private ref struct Publication {
        private readonly StateArena m_arena;
        private readonly ArenaTime m_time;
        private readonly CellKey m_slot;
        private readonly TransformRefusal m_code;
        private readonly int m_mark;

        private bool m_changed;
        private bool m_closed;

        public Publication(in ArenaTransformContext context, CellKey slot, TransformRefusal code = TransformRefusal.SolveFiniteState) {
            m_arena = context.Arena;
            m_time = context.Time;
            m_slot = slot;
            m_code = code;
            m_mark = m_arena.BeginScope();
        }

        /// <summary>Stores an integer in the slot cell, skipping a cell that already holds it.</summary>
        public bool TryCell(int row, long wanted, out EffectRefusal refusal) => TryCellAt(key: m_slot, refusal: out refusal, row: row, wanted: wanted);
        /// <summary>Stores an integer under a key, minting a keyed row's cell it does not hold and skipping a cell that
        /// already holds the value.</summary>
        public bool TryCellAt(int row, CellKey key, long wanted, out EffectRefusal refusal) {
            if (m_arena.TryReadLiveNumber(key: key, rowOrdinal: row, time: m_time, value: out var before) && (before == wanted)) {
                return Applied(refusal: out refusal);
            }
            if (!m_arena.TryWriteLiveOrMint(evicted: out _, key: key, operand: wanted, reason: out var reason, rowOrdinal: row, time: m_time, write: StateWriteKind.Set)) {
                return Refuse(code: m_code, reason: reason, refusal: out refusal);
            }
            if (!m_arena.TryReadLiveNumber(key: key, rowOrdinal: row, time: m_time, value: out var after) || (after != wanted)) {
                return Refuse(code: m_code, reason: "the destination did not retain the published value", refusal: out refusal);
            }
            m_changed = true;
            return Applied(refusal: out refusal);
        }
        /// <summary>Removes the cell under a key, skipping one already absent.</summary>
        public bool TryRemoveAt(int row, CellKey key, out EffectRefusal refusal) {
            if (!m_arena.TryReadLiveNumber(key: key, rowOrdinal: row, time: m_time, value: out _)) { return Applied(refusal: out refusal); }
            if (!m_arena.TryRemove(key: key, reason: out var reason, rowOrdinal: row)) {
                return Refuse(code: m_code, reason: reason, refusal: out refusal);
            }
            m_changed = true;
            return Applied(refusal: out refusal);
        }
        /// <summary>Stores a text in the slot cell.</summary>
        public bool TryText(int row, string text, out EffectRefusal refusal) {
            if (!m_arena.TryWriteText(key: m_slot, reason: out var reason, rowOrdinal: row, text: text)) {
                return Refuse(code: m_code, reason: reason, refusal: out refusal);
            }
            m_changed = true;
            return Applied(refusal: out refusal);
        }
        /// <summary>Stores a number into an optional slot, which is skipped when the transform names none.</summary>
        public bool TryOptionalCell(int row, long wanted, out EffectRefusal refusal) =>
            ((row < 0) ? Applied(refusal: out refusal) : TryCell(refusal: out refusal, row: row, wanted: wanted));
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
        using var publish = new Publication(in context, slot);

        return (publish.TryCell(refusal: out refusal, row: refusalRow, wanted: ((code == TransformRefusal.SolveFiniteUnknown) ? SolverUnknown : SolverInfeasible)) &&
            publish.Commit(moved: out moved, refusal: out refusal));
    }
}
