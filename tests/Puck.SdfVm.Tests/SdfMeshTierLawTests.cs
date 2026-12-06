using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for a dynamic group's scale steps (<see cref="SdfMeshTier.ScaleSteps"/>, <see cref="SdfMeshTier.Metre"/>): a
/// scale of exactly two to the k sixteenths keys step k, a scale just inside the midpoints to either side keys it too,
/// and a step's metre is two to the minus k sixteenths. The steps key a mesh's geometry, so a table wrong in its last
/// digits keys a scale differently from the metre it bakes at, and only exact comparisons key a scale alike on every
/// machine.
/// </summary>
public sealed class SdfMeshTierLawTests {
    private const int Steps = SdfMeshTier.Last * SdfMeshTier.StepsPerRung;

    [Fact]
    public void EachStepsOwnScaleKeysItAndItsMetreUndoesIt() {
        for (var step = -Steps; (step <= Steps); step++) {
            var exact = Math.Pow(x: 2d, y: (step / (double)SdfMeshTier.StepsPerRung));

            Assert.Equal(expected: step, actual: SdfMeshTier.ScaleSteps(units: (float)exact));
            // A hair inside the geometric midpoints to either side still rounds to the step.
            Assert.Equal(expected: step, actual: SdfMeshTier.ScaleSteps(units: (float)(exact * Math.Pow(x: 2d, y: (0.49d / SdfMeshTier.StepsPerRung)))));
            Assert.Equal(expected: step, actual: SdfMeshTier.ScaleSteps(units: (float)(exact * Math.Pow(x: 2d, y: (-0.49d / SdfMeshTier.StepsPerRung)))));
            Assert.Equal(expected: 1d, actual: (SdfMeshTier.Metre(scaleSteps: step) * exact), precision: 6);
        }
    }
    [Fact]
    public void ScalesThatAreNotPositiveNormalNumbersKeyNoStep() {
        foreach (var units in (float[])[0f, -1f, float.NaN, float.PositiveInfinity, float.Epsilon]) {
            Assert.Equal(expected: 0, actual: SdfMeshTier.ScaleSteps(units: units));
        }
    }
}
