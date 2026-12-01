namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] WindowedWordCases() => [
        ClaimCase(
            claim: WindowedWordClaims.VsBruteForce,
            id: "windowed-word.vs-brute-force"
        ),
    ];
}
