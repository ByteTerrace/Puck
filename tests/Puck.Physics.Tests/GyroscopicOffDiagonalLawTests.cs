using Puck.Maths;

namespace Puck.Physics.Tests;

/// <summary>Laws for <see cref="FixedGyroscopicStep.Advance"/> with non-zero off-diagonal inverse inertia terms.</summary>
public sealed class GyroscopicOffDiagonalLawTests {
    [Fact]
    public void OffDiagonalInverseInertiaPrecessesWithoutGainingMomentumOrEnergy() {
        // Rotate diagonal inertia (1, 3, 5) by 30 degrees about Z in body frame: produces non-zero Ixy, invXY != 0.
        var theta = (Math.PI / 6.0);
        var c = Math.Cos(d: theta);
        var s = Math.Sin(a: theta);
        const double Lx = 1.0, Ly = 3.0, Lz = 5.0;
        var ixx = (((Lx * c) * c) + ((Ly * s) * s));
        var iyy = (((Lx * s) * s) + ((Ly * c) * c));
        var izz = Lz;
        var ixy = ((Lx - Ly) * (s * c));
        var det = ((ixx * iyy) - (ixy * ixy));
        var scale = ((double)(1L << FixedRigidScales.RoomScale.InverseInertia));
        var invXX = (long)Math.Round(a: ((iyy / det) * scale));
        var invYY = (long)Math.Round(a: ((ixx / det) * scale));
        var invZZ = (long)Math.Round(a: ((1.0 / izz) * scale));
        var invXY = (long)Math.Round(a: ((-ixy / det) * scale));

        Assert.NotEqual(expected: 0L, actual: invXY);

        var omega = new FixedVector3(
            X: FixedQ4816.FromDouble(value: 1.5),
            Y: FixedQ4816.FromDouble(value: 2.0),
            Z: FixedQ4816.FromDouble(value: -1.0)
        );
        var orientation = FixedQuaternion.FromYawPitchRoll(
            yaw: FixedQ4816.FromDouble(value: 0.4),
            pitch: FixedQ4816.FromDouble(value: 0.3),
            roll: FixedQ4816.FromDouble(value: -0.2)
        );
        var dt = (FixedQ4816.One / FixedQ4816.FromInteger(value: 60L));
        var outcome = FixedGyroscopicStep.Advance(
            angularVelocity: omega,
            orientation: orientation,
            inverseInertiaXX: invXX,
            inverseInertiaYY: invYY,
            inverseInertiaZZ: invZZ,
            stepSeconds: dt,
            advanced: out var advanced,
            inverseInertiaXY: invXY
        );

        Assert.Equal(expected: GyroscopicStepOutcome.Applied, actual: outcome);
        Assert.NotEqual(expected: omega, actual: advanced);

        var w0 = orientation.RotateInverse(vector: omega);
        var w1 = orientation.RotateInverse(vector: advanced);
        var (e0, l0Sq) = EnergyAndMomentumSq(w: w0);
        var (e1, l1Sq) = EnergyAndMomentumSq(w: w1);

        Assert.True(condition: (e1 <= (e0 * (1.0 + 1e-4))), userMessage: $"Energy rose: {e0} -> {e1}");
        Assert.True(condition: (l1Sq <= (l0Sq * (1.0 + 1e-4))), userMessage: $"|L|^2 rose: {l0Sq} -> {l1Sq}");

        (double Energy, double MomentumSq) EnergyAndMomentumSq(FixedVector3 w) {
            var wx = (double)w.X;
            var wy = (double)w.Y;
            var wz = (double)w.Z;
            var lx = ((ixx * wx) + (ixy * wy));
            var ly = ((ixy * wx) + (iyy * wy));
            var lz = (izz * wz);

            return ((((wx * lx) + (wy * ly)) + (wz * lz)), (((lx * lx) + (ly * ly)) + (lz * lz)));
        }
    }

    [Fact]
    public void ZeroOffDiagonalPreservesExactDiagonalFastPathAndNonSpdIsRefused() {
        var omega = new FixedVector3(
            X: FixedQ4816.FromDouble(value: 1.2),
            Y: FixedQ4816.FromDouble(value: 0.8),
            Z: FixedQ4816.FromDouble(value: -0.5)
        );
        var dt = (FixedQ4816.One / FixedQ4816.FromInteger(value: 60L));
        var fastOutcome = FixedGyroscopicStep.Advance(
            angularVelocity: omega,
            orientation: FixedQuaternion.Identity,
            inverseInertiaXX: (1L << 40),
            inverseInertiaYY: (2L << 40),
            inverseInertiaZZ: (3L << 40),
            stepSeconds: dt,
            advanced: out var fastAdvanced
        );
        var zeroOffOutcome = FixedGyroscopicStep.Advance(
            angularVelocity: omega,
            orientation: FixedQuaternion.Identity,
            inverseInertiaXX: (1L << 40),
            inverseInertiaYY: (2L << 40),
            inverseInertiaZZ: (3L << 40),
            stepSeconds: dt,
            advanced: out var zeroOffAdvanced,
            inverseInertiaXY: 0L,
            inverseInertiaXZ: 0L,
            inverseInertiaYZ: 0L
        );

        Assert.Equal(expected: fastOutcome, actual: zeroOffOutcome);
        Assert.Equal(expected: fastAdvanced, actual: zeroOffAdvanced);

        var nonSpdOutcome = FixedGyroscopicStep.Advance(
            angularVelocity: omega,
            orientation: FixedQuaternion.Identity,
            inverseInertiaXX: (1L << 40),
            inverseInertiaYY: (1L << 40),
            inverseInertiaZZ: (1L << 40),
            stepSeconds: dt,
            advanced: out var nonSpdAdvanced,
            inverseInertiaXY: (2L << 40)
        );

        Assert.Equal(expected: GyroscopicStepOutcome.Refused, actual: nonSpdOutcome);
        Assert.Equal(expected: omega, actual: nonSpdAdvanced);
    }

    [Fact]
    public void GeneralRotatedTriaxialTensorMatchesDiagonalReferenceAndPreservesInvariants() {
        var rFixed = FixedQuaternion.FromYawPitchRoll(
            yaw: FixedQ4816.FromDouble(value: 0.5),
            pitch: FixedQ4816.FromDouble(value: 0.7),
            roll: FixedQ4816.FromDouble(value: -0.4)
        ).Normalize();
        var qx = (double)rFixed.X;
        var qy = (double)rFixed.Y;
        var qz = (double)rFixed.Z;
        var qw = (double)rFixed.W;
        var norm = Math.Sqrt(d: ((((qx * qx) + (qy * qy)) + (qz * qz)) + (qw * qw)));

        qx /= norm;
        qy /= norm;
        qz /= norm;
        qw /= norm;

        var xx = (qx * qx);
        var yy = (qy * qy);
        var zz = (qz * qz);
        var xy = (qx * qy);
        var xz = (qx * qz);
        var yz = (qy * qz);
        var wx = (qw * qx);
        var wy = (qw * qy);
        var wz = (qw * qz);

        var r00 = (1.0 - (2.0 * (yy + zz)));
        var r10 = (2.0 * (xy + wz));
        var r20 = (2.0 * (xz - wy));
        var r01 = (2.0 * (xy - wz));
        var r11 = (1.0 - (2.0 * (xx + zz)));
        var r21 = (2.0 * (yz + wx));
        var r02 = (2.0 * (xz + wy));
        var r12 = (2.0 * (yz - wx));
        var r22 = (1.0 - (2.0 * (xx + yy)));

        const double Lx = 1.0, Ly = 2.5, Lz = 4.5;
        var ixx = (((Lx * (r00 * r00)) + (Ly * (r01 * r01))) + (Lz * (r02 * r02)));
        var iyy = (((Lx * (r10 * r10)) + (Ly * (r11 * r11))) + (Lz * (r12 * r12)));
        var izz = (((Lx * (r20 * r20)) + (Ly * (r21 * r21))) + (Lz * (r22 * r22)));
        var ixy = (((Lx * (r00 * r10)) + (Ly * (r01 * r11))) + (Lz * (r02 * r12)));
        var ixz = (((Lx * (r00 * r20)) + (Ly * (r01 * r21))) + (Lz * (r02 * r22)));
        var iyz = (((Lx * (r10 * r20)) + (Ly * (r11 * r21))) + (Lz * (r12 * r22)));

        var cxx = ((iyy * izz) - (iyz * iyz));
        var cxy = ((ixz * iyz) - (ixy * izz));
        var cxz = ((ixy * iyz) - (ixz * iyy));
        var cyy = ((ixx * izz) - (ixz * ixz));
        var cyz = ((ixy * ixz) - (ixx * iyz));
        var czz = ((ixx * iyy) - (ixy * ixy));
        var det = (((ixx * cxx) + (ixy * cxy)) + (ixz * cxz));
        var scale = ((double)(1L << FixedRigidScales.RoomScale.InverseInertia));

        var invXX = (long)Math.Round(a: ((cxx / det) * scale));
        var invYY = (long)Math.Round(a: ((cyy / det) * scale));
        var invZZ = (long)Math.Round(a: ((czz / det) * scale));
        var invXY = (long)Math.Round(a: ((cxy / det) * scale));
        var invXZ = (long)Math.Round(a: ((cxz / det) * scale));
        var invYZ = (long)Math.Round(a: ((cyz / det) * scale));

        Assert.NotEqual(expected: 0L, actual: invXY);
        Assert.NotEqual(expected: 0L, actual: invXZ);
        Assert.NotEqual(expected: 0L, actual: invYZ);

        var omega = new FixedVector3(
            X: FixedQ4816.FromDouble(value: 3.5),
            Y: FixedQ4816.FromDouble(value: -2.25),
            Z: FixedQ4816.FromDouble(value: 1.75)
        );
        var orientation = FixedQuaternion.FromYawPitchRoll(
            yaw: FixedQ4816.FromDouble(value: -0.3),
            pitch: FixedQ4816.FromDouble(value: 0.45),
            roll: FixedQ4816.FromDouble(value: 0.2)
        );
        var dt = (FixedQ4816.One / FixedQ4816.FromInteger(value: 60L));

        var fullOutcome = FixedGyroscopicStep.Advance(
            angularVelocity: omega,
            orientation: orientation,
            inverseInertiaXX: invXX,
            inverseInertiaYY: invYY,
            inverseInertiaZZ: invZZ,
            stepSeconds: dt,
            advanced: out var fullAdvanced,
            inverseInertiaXY: invXY,
            inverseInertiaXZ: invXZ,
            inverseInertiaYZ: invYZ
        );
        var diagOutcome = FixedGyroscopicStep.Advance(
            angularVelocity: omega,
            orientation: (orientation * rFixed).Normalize(),
            inverseInertiaXX: (long)Math.Round(a: ((1.0 / Lx) * scale)),
            inverseInertiaYY: (long)Math.Round(a: ((1.0 / Ly) * scale)),
            inverseInertiaZZ: (long)Math.Round(a: ((1.0 / Lz) * scale)),
            stepSeconds: dt,
            advanced: out var diagAdvanced
        );

        Assert.Equal(expected: GyroscopicStepOutcome.Applied, actual: fullOutcome);
        Assert.Equal(expected: GyroscopicStepOutcome.Applied, actual: diagOutcome);

        var diff = ((double)(fullAdvanced - diagAdvanced).Length);

        Assert.InRange(actual: diff, low: 0.0, high: 1e-3);

        var w0 = orientation.RotateInverse(vector: omega);
        var w1 = orientation.RotateInverse(vector: fullAdvanced);
        var (e0, l0Sq) = EnergyAndMomentumSq(w: w0);
        var (e1, l1Sq) = EnergyAndMomentumSq(w: w1);

        Assert.True(condition: (e1 <= (e0 * (1.0 + 1e-4))), userMessage: $"Energy rose: {e0} -> {e1}");
        Assert.True(condition: (l1Sq <= (l0Sq * (1.0 + 1e-4))), userMessage: $"|L|^2 rose: {l0Sq} -> {l1Sq}");

        (double Energy, double MomentumSq) EnergyAndMomentumSq(FixedVector3 w) {
            var wx = (double)w.X;
            var wy = (double)w.Y;
            var wz = (double)w.Z;
            var lx = (((ixx * wx) + (ixy * wy)) + (ixz * wz));
            var ly = (((ixy * wx) + (iyy * wy)) + (iyz * wz));
            var lz = (((ixz * wx) + (iyz * wy)) + (izz * wz));

            return ((((wx * lx) + (wy * ly)) + (wz * lz)), (((lx * lx) + (ly * ly)) + (lz * lz)));
        }
    }
}
