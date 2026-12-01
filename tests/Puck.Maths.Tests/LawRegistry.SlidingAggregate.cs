namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] SlidingAggregateCases() => [
        ClaimCase(
            claim: SlidingAggregateClaims.WindowVsNaive,
            id: "sliding-aggregate.window-vs-naive"
        ),
        ClaimCase(
            claim: SlidingAggregateClaims.NonCommutativeKeepsOrder,
            id: "sliding-aggregate.non-commutative-keeps-order"
        ),
        ClaimCase(
            claim: SlidingAggregateClaims.SwappedOperandsDiffer,
            id: "sliding-aggregate.swapped-operands-differ"
        ),
    ];
}
