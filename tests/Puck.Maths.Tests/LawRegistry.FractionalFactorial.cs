namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] FractionalFactorialCases() => [
        ClaimCase(
            claim: FractionalFactorialClaims.DesignStructureAndAliases,
            id: "fractional-factorial.structure-and-aliases"
        ),
        ClaimCase(
            claim: FractionalFactorialClaims.EffectsAgainstHouseholderQrOracle,
            id: "fractional-factorial.vs-qr-oracle"
        ),
        ClaimCase(
            claim: FractionalFactorialClaims.MultivariateRecoveryAndRefusals,
            id: "fractional-factorial.recovery-and-refusals"
        ),
    ];
}
