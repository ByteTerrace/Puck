namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] ShiftAutomatonCases() => [
        ClaimCase(
            claim: ShiftAutomatonClaims.StepVsTable,
            id: "shift-automaton.step-vs-table"
        ),
        ClaimCase(
            claim: ShiftAutomatonClaims.Utf8VsRuntime,
            id: "shift-automaton.utf8-vs-runtime"
        ),
    ];
}
