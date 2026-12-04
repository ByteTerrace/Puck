namespace Puck.State;

/// <summary>A <c>point</c>: one position, in a euclidean space's units, written into one vector cell.</summary>
/// <param name="IntoRowOrdinal">The destination row's catalog ordinal.</param>
/// <param name="IntoKey">The destination cell key, interned by the arena's catalog.</param>
/// <param name="RawComponents">The position's raw Q48.16 values, one per dimension of the destination's space.</param>
public readonly record struct VectorPointRequest(int IntoRowOrdinal, CellKey IntoKey, ReadOnlyMemory<long> RawComponents);
public static partial class ArenaVectorTransforms {
    /// <summary>Quantizes a position by its euclidean space's scale and writes it into one cell.</summary>
    /// <param name="arena">The arena holding the row.</param>
    /// <param name="request">The pre-resolved operands.</param>
    /// <param name="refusal">Why the transform refused, or the default on success.</param>
    /// <returns><see langword="true"/> when the position was written.</returns>
    /// <remarks>Each value is divided by the scale and rounded half to even (<see cref="StateSpace.TryQuantize"/>); a
    /// position beyond 127 steps on any axis is refused rather than clamped, since a clamped point is a different
    /// place.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/> is <see langword="null"/>.</exception>
    public static bool TryPoint(StateArena arena, in VectorPointRequest request, out VectorTransformRefusal refusal) {
        ArgumentNullException.ThrowIfNull(argument: arena);

        if (!VectorColumn.TryOpen(
            arena: arena,
            column: out var into,
            refusal: out refusal,
            rowOrdinal: request.IntoRowOrdinal
        )) {
            return false;
        }

        var space = arena.Layout.SpaceOf(ordinal: into.RowOrdinal);

        if (space?.Metric != VectorMetric.Euclidean) {
            refusal = Refused(
                code: RuleRefusal.VectorMetricMismatch,
                reason: $"row '{into.RowName()}' holds directions, and a point is a position only a euclidean space holds"
            );

            return false;
        }
        if (request.RawComponents.Length != into.Dimensions) {
            refusal = Refused(
                code: RuleRefusal.VectorSpaceMismatch,
                reason: $"row '{into.RowName()}' lays out {into.Dimensions} dimensions, not the point's {request.RawComponents.Length}"
            );

            return false;
        }

        using var destinationLease = arena.Scratch.Rent<sbyte>(length: into.Dimensions);

        var destination = destinationLease.Span;

        if (!space.TryQuantize(destination: destination, rawValues: request.RawComponents.Span)) {
            refusal = Refused(
                code: RuleEffectRefusal.MutationRejected,
                reason: $"row '{into.RowName()}' cell '{into.KeyName(key: request.IntoKey)}' takes positions within 127 steps of scale {space.Scale} on every axis"
            );

            return false;
        }

        var mark = arena.BeginScope();

        if (!TryAdmitWrite(
            components: destination,
            into: into,
            key: request.IntoKey,
            refusal: out refusal
        )) {
            arena.Rewind(mark: mark);

            return false;
        }

        arena.Commit(mark: mark);

        return true;
    }
}
