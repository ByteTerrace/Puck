using Puck.Maths;

namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // The write-path twin of the enclosedAt board query, applied after the placed value lands: every group of
    // cells beside the origin without a liberty in the boundary range is written back as empty. The board is the
    // family member the firing binds, or the transform's own row.
    private static bool TryClearEnclosed(in ArenaTransformContext context, ArenaTransform.ClearEnclosed enclosed, in ArenaTransformBinding binding, out bool moved, out EffectRefusal refusal) {
        moved = false;

        var arena = context.Arena;
        var rowOrdinal = binding.ToOr(own: enclosed.RowOrdinal);

        if (!TryBoardRow(
            code: TransformRefusal.ClearEnclosedBoard,
            context: in context,
            layout: out var layout,
            refusal: out refusal,
            rowOrdinal: rowOrdinal,
            topology: out var topology,
            verb: "clearEnclosed"
        )) {
            return false;
        }
        if (layout.Kind != CellKind.Int) {
            return Refuse(
                code: TransformRefusal.ClearEnclosedBoard,
                reason: "clearEnclosed clears an integer board row",
                refusal: out refusal
            );
        }

        if (!TryBoardOrigin(arena, topology, in binding, enclosed.Origin, out var origin)) {
            return Refuse(
                code: TransformRefusal.ClearEnclosedOrigin,
                reason: $"clearEnclosed 'from' names no cell of the topology row '{RowName(
                    context: in context,
                    rowOrdinal: rowOrdinal
                )}' lies over",
                refusal: out refusal
            );
        }
        // A bound the rule computed replaces the transform's own, and is judged here as a literal is at compile time.
        var lower = binding.Integers.Or(own: enclosed.Lower, place: 0);
        var upper = binding.Integers.Or(own: enclosed.Upper, place: 1);
        var boundaryLower = binding.Integers.Or(own: enclosed.BoundaryLower, place: 2);
        var boundaryUpper = binding.Integers.Or(own: enclosed.BoundaryUpper, place: 3);

        if (
            (lower > upper) ||
            ((layout.Empty >= lower) && (layout.Empty <= upper)) ||
            (boundaryLower > boundaryUpper)
        ) {
            return Refuse(
                code: TransformRefusal.ClearEnclosedRange,
                reason: "clearEnclosed takes ordered ranges and its group range excludes the board's empty value",
                refusal: out refusal
            );
        }

        // The groups and their liberties are read from the board's planes as cell sets, and the cleared groups come
        // back as a cell set, which lands through the arena's set door in one call.
        var words = topology.CellWords;
        using var membersLease = arena.Scratch.Rent<ulong>(words);
        using var boundaryLease = arena.Scratch.Rent<ulong>(words);
        using var cleared = arena.Scratch.Rent<ulong>(words);

        if (
            !arena.TryReadBoardCell(cell: origin, rowOrdinal: rowOrdinal, value: out var placed) ||
            !arena.TryReadBoardRange(lower: lower, mask: membersLease.Span, rowOrdinal: rowOrdinal, upper: upper) ||
            !arena.TryReadBoardRange(lower: boundaryLower, mask: boundaryLease.Span, rowOrdinal: rowOrdinal, upper: boundaryUpper)
        ) {
            return Refuse(
                code: TransformRefusal.ClearEnclosedBoard,
                reason: $"row '{RowName(
                    context: in context,
                    rowOrdinal: rowOrdinal
                )}' holds no board the arena can read",
                refusal: out refusal
            );
        }
        if (placed == layout.Empty) {
            return Applied(refusal: out refusal);
        }

        _ = BoardQueries.FindEnclosed(topology, membersLease.Span[..words], boundaryLease.Span[..words], origin, cleared.Span[..words], arena.Scratch);
        if (!arena.TryWriteBoardCells(
            cells: cleared.Span[..words],
            reason: out var reason,
            rowOrdinal: rowOrdinal,
            value: layout.Empty
        )) {
            return Refuse(
                code: TransformRefusal.ClearEnclosedBoard,
                reason: reason,
                refusal: out refusal
            );
        }

        moved = (BitWords.Count(words: cleared.Span[..words]) != 0);

        return Applied(refusal: out refusal);
    }
}
