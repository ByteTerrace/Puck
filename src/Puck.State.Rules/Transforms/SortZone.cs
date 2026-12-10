namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // Each attribute column of the key table is the zone's word read through that attribute row at the firing's
    // time, so a token sorts by the live value every other read of its cell answers, and a token the attribute row
    // does not carry sorts as zero. A live zone is the member the binding selects.
    private static bool TrySortZone(in ArenaTransformContext context, ArenaTransform.SortZone sort, in ArenaTransformBinding binding, out bool moved, out EffectRefusal refusal) {
        var rowOrdinal = binding.FromOr(own: sort.RowOrdinal);

        moved = false;

        var arena = context.Arena;

        if (!TryMemberRow(
            code: TransformRefusal.SortZoneShape,
            context: in context,
            layout: out var zone,
            refusal: out refusal,
            rowOrdinal: rowOrdinal,
            verb: "sortZone"
        )) {
            return false;
        }
        if (
            !zone.IsOrdered ||
            (zone.DomainOrdinal < 0) ||
            (sort.By is not { Count: >= 1 })
        ) {
            return Refuse(
                code: TransformRefusal.SortZoneShape,
                reason: $"sortZone requires an ordered zone and one or more attribute keys, each carrying its own direction",
                refusal: out refusal
            );
        }

        var count = arena.CellCount(rowOrdinal: rowOrdinal);

        if (count < 2) {
            return Applied(refusal: out refusal);
        }

        using var keysLease = context.Arena.Scratch.Rent<long>(length: (sort.By.Count * count));
        using var descendingLease = context.Arena.Scratch.Rent<bool>(length: sort.By.Count);

        var keys = keysLease.Span;
        var descending = descendingLease.Span;

        for (var key = 0; (key < sort.By.Count); key++) {
            var attribute = sort.By[key];

            // The word reads each token's value by its key, so an attribute keyed over another domain whose keys name the
            // zone's tokens sorts it as one over its own does.
            if (
                (((uint)attribute.RowOrdinal) >= ((uint)arena.Layout.RowCount)) ||
                (arena.Layout[attribute.RowOrdinal] is not { Shape: RowShape.Keyed or RowShape.Ordered, Kind: CellKind.Int or CellKind.Fixed })
            ) {
                return Refuse(
                    code: TransformRefusal.SortZoneAttribute,
                    reason: $"a sort attribute of zone '{RowName(
                        context: in context,
                        rowOrdinal: rowOrdinal
                    )}' must be a keyed numeric row",
                    refusal: out refusal
                );
            }

            descending[key] = attribute.Descending;
            _ = arena.ReadWord(
                attributeOrdinal: attribute.RowOrdinal,
                rowOrdinal: rowOrdinal,
                time: context.Time,
                word: keys.Slice(
                    length: count,
                    start: (key * count)
                )
            );
        }

        using var orderLease = context.Arena.Scratch.Rent<int>(length: count);

        var order = orderLease.Span;

        SortOrder(
            count: count,
            descending: descending,
            keys: keys,
            order: order
        );

        return TryReorder(
            code: TransformRefusal.SortZoneShape,
            context: in context,
            moved: out moved,
            order: order,
            refusal: out refusal,
            rowOrdinal: rowOrdinal
        );
    }
}
