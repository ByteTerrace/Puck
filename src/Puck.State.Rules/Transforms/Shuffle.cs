namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // Fisher-Yates uses unbiased bounded selections. The stream persists every accepted and rejected raw word.
    private static bool TryShuffle(in ArenaTransformContext context, ArenaTransform.Shuffle shuffle, in ArenaTransformBinding binding, out bool moved, out EffectRefusal refusal) {
        var rowOrdinal = binding.FromOr(own: shuffle.RowOrdinal);

        moved = false;

        var arena = context.Arena;

        if (!TryMemberRow(
            code: TransformRefusal.ShuffleRowShape,
            context: in context,
            layout: out _,
            refusal: out refusal,
            rowOrdinal: rowOrdinal,
            verb: "shuffle"
        )) {
            return false;
        }

        var count = arena.CellCount(rowOrdinal: rowOrdinal);

        if (count < 2) {
            return Applied(refusal: out refusal);
        }
        if (!TryOpenDraws(
            code: TransformRefusal.ShuffleDrawSite,
            context: in context,
            draws: out var draws,
            refusal: out refusal,
            rowOrdinal: shuffle.DrawRowOrdinal,
            verb: "shuffle"
        )) {
            return false;
        }

        using var orderLease = context.Arena.Scratch.Rent<int>(length: count);

        var order = orderLease.Span;

        for (var position = 0; (position < count); position++) {
            order[position] = position;
        }

        var sample = 0L;

        if (StateGenerator.IsSpread(mode: draws.Mode)) {
            if (!draws.TryNextSpreadOrder(
                order: order,
                reason: out var spreadReason,
                sample: out sample
            )) {
                return Refuse(
                    code: TransformRefusal.ShuffleDrawSite,
                    reason: spreadReason,
                    refusal: out refusal
                );
            }
        } else {
            for (var position = (count - 1); (position > 0); position--) {
                if (!TrySelect(
                    code: TransformRefusal.ShuffleDrawSite,
                    count: (position + 1),
                    draws: ref draws,
                    refusal: out refusal,
                    sample: out sample,
                    selected: out var pick
                )) {
                    return false;
                }

                (order[position], order[pick]) = (order[pick], order[position]);
            }
        }
        if (!TryReorder(
            code: TransformRefusal.ShuffleRowShape,
            context: in context,
            moved: out moved,
            order: order,
            refusal: out refusal,
            rowOrdinal: rowOrdinal
        )) {
            return false;
        }

        // The site records the cursor and the last sample even when the permutation it produced is the identity.
        moved = true;

        return TryCloseDraws(
            code: TransformRefusal.ShuffleDrawSite,
            context: in context,
            draws: in draws,
            refusal: out refusal,
            rowOrdinal: shuffle.DrawRowOrdinal,
            sample: sample
        );
    }
}
