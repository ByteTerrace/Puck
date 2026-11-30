namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] AabbCases() => [
        ClaimCase(
            claim: Subjects.AabbClearFractionBoundsContact,
            id: "aabb.clear-fraction-bounds-contact"
        ),
    ];
}
