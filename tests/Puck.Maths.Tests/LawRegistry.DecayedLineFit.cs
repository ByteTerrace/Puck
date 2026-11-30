namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] DecayedLineFitCases() => [
        ClaimCase(
            claim: DecayedLineFitClaims.HandComputed,
            id: "decayed-line-fit.hand-computed"
        ),
    ];
}
