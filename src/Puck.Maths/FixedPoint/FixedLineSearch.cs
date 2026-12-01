namespace Puck.Maths;

/// <summary>A score along one fixed-point parameter, read by <see cref="FixedLineSearch.Minimize"/>.</summary>
/// <remarks>A struct implementation is passed by reference, so the search inlines its reads and the objective keeps
/// whatever witness it wants of each one (the point a score was read at, the least seen so far).</remarks>
public interface IFixedLineObjective {
    /// <summary>Returns the score at a parameter.</summary>
    /// <param name="parameter">The parameter, within the bracket the search was handed.</param>
    /// <returns>The score; the search narrows toward the least.</returns>
    FixedQ4816 Score(FixedQ4816 parameter);
}

/// <summary>Golden-section search on the fixed-point grid for the least score of a function unimodal in one parameter:
/// the distance from a point moving along a segment to a convex solid, or the negated support of a convex body's slices.</summary>
/// <remarks>Each step keeps the side of the bracket that holds the lesser of its two interior scores, the left on a tie, so
/// the result is deterministic, and reads one new interior point, since the other is the kept side's old one. The bracket
/// shrinks by the golden ratio's reciprocal a read, so a bracket one wide narrows to two raws in under forty reads, where a
/// ternary search's pair of fresh reads a step spends about half again as many. The ends are never read: a caller that
/// wants them reads them itself.</remarks>
public static class FixedLineSearch {
    // The golden ratio's reciprocal, (√5 − 1)/2, on the Q16 grid.
    private static readonly FixedQ4816 InverseGolden = FixedQ4816.FromRawBits(value: 40503L);
    // A bracket at most this wide holds no interior point apart from its ends' neighbours.
    private static readonly FixedQ4816 Narrowest = FixedQ4816.FromRawBits(value: 2L);

    /// <summary>Narrows a bracket toward the least score of a unimodal objective, reading at most
    /// <paramref name="maximumReads"/> interior points.</summary>
    /// <typeparam name="TObjective">The objective's struct type.</typeparam>
    /// <param name="objective">The objective, which keeps its own witness of each read.</param>
    /// <param name="low">The bracket's lower end.</param>
    /// <param name="high">The bracket's upper end, at or above <paramref name="low"/>.</param>
    /// <param name="maximumReads">The most interior points read; the search stops sooner once the bracket is two raws wide.</param>
    /// <returns>The parameter of the least score read, the first along the bracket among equals; <paramref name="low"/>
    /// when the bracket is too narrow to read.</returns>
    public static FixedQ4816 Minimize<TObjective>(ref TObjective objective, FixedQ4816 low, FixedQ4816 high, int maximumReads = 48)
        where TObjective : struct, IFixedLineObjective {
        if ((high - low) <= Narrowest) {
            return low;
        }

        var span = ((high - low) * InverseGolden);
        var left = (high - span);
        var right = (low + span);
        var leftScore = objective.Score(parameter: left);
        var rightScore = objective.Score(parameter: right);
        var reads = 2;
        var (best, bestScore) = ((leftScore <= rightScore) ? (left, leftScore) : (right, rightScore));

        while ((reads < maximumReads) && ((high - low) > Narrowest) && (left < right)) {
            if (leftScore <= rightScore) {
                (high, right, rightScore) = (right, left, leftScore);
                left = (high - ((high - low) * InverseGolden));

                if (left >= right) {
                    break;
                }

                leftScore = objective.Score(parameter: left);
            } else {
                (low, left, leftScore) = (left, right, rightScore);
                right = (low + ((high - low) * InverseGolden));

                if (right <= left) {
                    break;
                }

                rightScore = objective.Score(parameter: right);
            }

            reads++;

            if ((leftScore < bestScore) || ((leftScore == bestScore) && (left < best))) {
                (best, bestScore) = (left, leftScore);
            }

            if (rightScore < bestScore) {
                (best, bestScore) = (right, rightScore);
            }
        }

        return best;
    }
}
