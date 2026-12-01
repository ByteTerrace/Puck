namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] BooleanSatisfiabilityCases() => [
        ClaimCase(
            claim: BooleanSatisfiabilityClaims.VsTruthTable,
            id: "boolean-satisfiability.vs-truth-table"
        ),
    ];
}
