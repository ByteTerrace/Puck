namespace Puck.Maths.Tests;

internal static partial class LawRegistry {
    private static LawCase[] JointComparisonCases() => [
        ClaimCase(
            claim: JointComparisonClaims.AgainstHouseholderQrOracle,
            id: "joint-comparison.vs-qr-oracle"
        ),
        ClaimCase(
            claim: JointComparisonClaims.ResamplingAgainstReference,
            id: "joint-comparison.resampling"
        ),
        ClaimCase(
            claim: JointComparisonClaims.NullCalibrationAndPower,
            id: "joint-comparison.calibration-and-power"
        ),
        ClaimCase(
            claim: JointComparisonClaims.DegeneracyAndRefusals,
            id: "joint-comparison.degeneracy-and-refusals"
        ),
    ];
}
