namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] RobustDecayedRegressionCases() => [
        ClaimCase(
            claim: RobustDecayedRegressionClaims.AgainstDenseSolver,
            id: "robust-decayed-regression.vs-dense-solver"
        ),
        ClaimCase(
            claim: RobustDecayedRegressionClaims.Recovery,
            id: "robust-decayed-regression.outlier-recovery"
        ),
        ClaimCase(
            claim: RobustDecayedRegressionClaims.CollinearFallsBackToPrior,
            id: "robust-decayed-regression.collinear-prior"
        ),
        ClaimCase(
            claim: RobustDecayedRegressionClaims.DecayAndPersistence,
            id: "robust-decayed-regression.decay-and-persistence"
        ),
    ];
}
