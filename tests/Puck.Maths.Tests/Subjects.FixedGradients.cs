using System.Numerics;

namespace Puck.Maths.Tests;

internal static partial class Subjects {
    // round(ln 2 · 2¹⁶) = round(45426.0935…), carried on the oracle side as its own literal, never read from the subject.
    private const long GradientLn2Raw = 45426L;

    /// <summary>Proves the three-axis dual's transcendental lifts and its axis selection: each lift's value is the scalar
    /// kernel's own answer, each axis of its gradient is ONE rounding of the exact product of the operand's slope along
    /// that axis and the lift's factor (the cosine for the sine, the negated sine for the cosine, the power times ln 2
    /// rounded once for the power of two), and <see cref="FixedGradients.Component"/> and
    /// <see cref="FixedGradients.WithComponent"/> read and replace exactly one axis, slope and all, refusing an axis past
    /// the third.</summary>
    /// <param name="left">The operand's value and its slope along X, raw.</param>
    /// <param name="right">The operand's slopes along Y and Z, raw.</param>
    /// <returns>The counterexample text, or <see langword="null"/> when the claim holds.</returns>
    public static string? GradientLifts(long[] left, long[] right) {
        long[] slopes = [left[1], right[0], right[1]];
        var operand = new FixedGradient(
            Value: Raw(value: left[0]),
            Gradient: new FixedVector3(X: Raw(value: slopes[0]), Y: Raw(value: slopes[1]), Z: Raw(value: slopes[2]))
        );
        var (sin, cos) = FixedQ4816.SinCos(angle: operand.Value);
        var pair = FixedGradients.SinCos(a: operand);
        var power = FixedQ4816.Exp2(value: operand.Value);
        (string Name, FixedGradient Lift, FixedQ4816 Value, long Factor)[] lifts = [
            ("Sin", FixedGradients.Sin(a: operand), sin, cos.Value),
            ("Cos", FixedGradients.Cos(a: operand), cos, Oracles.WrapToRaw(value: -new BigInteger(value: sin.Value))),
            ("SinCos.X", pair.X, sin, cos.Value),
            ("SinCos.Y", pair.Y, cos, Oracles.WrapToRaw(value: -new BigInteger(value: sin.Value))),
            ("Exp2", FixedGradients.Exp2(a: operand), power, Oracles.RoundDyadic(exact: (new BigInteger(value: power.Value) * GradientLn2Raw), shift: FixedQ4816.FractionBitCount)),
        ];

        foreach (var (name, lift, value, factor) in lifts) {
            if (lift.Value != value) { return $"the value of {name}({left[0]}) is {lift.Value.Value}, not the scalar kernel's {value.Value}"; }

            for (var axis = 0; (axis < 3); axis++) {
                var expected = Oracles.RoundDyadic(exact: (new BigInteger(value: slopes[axis]) * factor), shift: FixedQ4816.FractionBitCount);

                if (lift.Gradient[axis].Value != expected) {
                    return $"axis {axis} of {name}({left[0]})'s gradient over the slope {slopes[axis]} is {lift.Gradient[axis].Value}, expected {expected}";
                }
            }
        }

        var vector = new FixedGradient3(X: operand, Y: lifts[0].Lift, Z: lifts[2].Lift);
        FixedGradient[] components = [vector.X, vector.Y, vector.Z];
        var replacement = lifts[1].Lift;

        for (var axis = 0U; (axis < 3U); axis++) {
            if (FixedGradients.Component(a: vector, axis: axis) != components[axis]) { return $"Component read axis {axis} as another"; }

            var replaced = FixedGradients.WithComponent(a: vector, axis: axis, value: replacement);

            for (var other = 0U; (other < 3U); other++) {
                if (FixedGradients.Component(a: replaced, axis: other) != ((other == axis) ? replacement : components[other])) {
                    return $"WithComponent at axis {axis} left axis {other} wrong";
                }
            }
        }
        try {
            _ = FixedGradients.Component(a: vector, axis: 3U);
            return "Component answered an axis past the third";
        } catch (ArgumentOutOfRangeException) { }
        try {
            _ = FixedGradients.WithComponent(a: vector, axis: 3U, value: replacement);
            return "WithComponent replaced an axis past the third";
        } catch (ArgumentOutOfRangeException) { }

        return null;
    }
}
