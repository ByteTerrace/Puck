using System.Runtime.InteropServices;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>One instruction of a register tape over <see cref="SdfShadeOp"/>: its op, the width of its result, its
/// operands' registers and widths, its immediate (a component, a constant's offset, an input's index), and whether its
/// first operand holds integer words (UInt or UInt3), which the add, equality and conversions read as such. The spatial
/// tier's tape (<see cref="SdfSpatialProgram"/>) and a shade program's straight form both lower to it, so one rule set
/// (<see cref="SdfShadeIntervals"/>) bounds either.</summary>
/// <param name="Op">The operation.</param>
/// <param name="Width">The result's lanes.</param>
/// <param name="A">The first operand's register.</param>
/// <param name="B">The second operand's register.</param>
/// <param name="C">The third operand's register.</param>
/// <param name="D">The fourth operand's register.</param>
/// <param name="AWidth">The first operand's lanes; zero for an op without it.</param>
/// <param name="BWidth">The second operand's lanes; zero for an op without it.</param>
/// <param name="CWidth">The third operand's lanes; zero for an op without it.</param>
/// <param name="Immediate">The op's static selector or offset.</param>
/// <param name="Words">Whether the first operand holds integer words.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfShadeStep(SdfShadeOp Op, byte Width, int A, int B, int C, int D, byte AWidth, byte BWidth, byte CWidth, uint Immediate, bool Words);

/// <summary>The interval rule of every <see cref="SdfShadeOp"/> that computes from its operands: the one table that
/// bounds a tape over <see cref="FixedInterval"/>, which the placement tier (<see cref="SdfSpatialProgram"/>, whose bounds
/// skip regions a density cannot reach) and a shade program's envelopes (<see cref="SdfShadeProgram.Bound"/>) both call.
/// A register is four lanes, register <c>r</c> at <c>4r</c>; a scalar operand stands for every lane of a wider result, as
/// the GPU's broadcast does. An integer word is a point interval of its raw bits when its inputs fix it, the entire line
/// otherwise. The leaves (a constant, a parameter, an input, a field) are each caller's, since only it knows their
/// values.</summary>
/// <remarks>Each rule holds the exact real result of its op over every value its operands' intervals hold, rounded
/// outward on the Q48.16 grid. The placement tier evaluates in that arithmetic, so its bound holds what it computes; a
/// shade program runs in binary32 and its non-finite results take a fallback, which the shade bounds account for
/// themselves (<see cref="SdfShadeGloss"/>).</remarks>
public static class SdfShadeIntervals {
    /// <summary>Gets the interval <c>[0, 1]</c>.</summary>
    public static FixedInterval UnitInterval { get; } = new(lower: FixedQ4816.Zero, upper: FixedQ4816.One);
    /// <summary>Gets the interval <c>[-1, 1]</c>.</summary>
    public static FixedInterval SignedUnit { get; } = new(lower: -FixedQ4816.One, upper: FixedQ4816.One);

    /// <summary>Returns whether an op is a leaf of a tape: one whose value its caller supplies rather than this table.</summary>
    /// <param name="op">The op.</param>
    /// <returns><see langword="true"/> for a constant, a parameter, an input and a field read.</returns>
    public static bool IsLeaf(SdfShadeOp op) => (op is SdfShadeOp.Constant or SdfShadeOp.Parameter or SdfShadeOp.Input or SdfShadeOp.Field);

    /// <summary>Bounds one step's result lanes from its operands' registers, which earlier steps wrote.</summary>
    /// <param name="step">The step, an op that is no leaf (<see cref="IsLeaf"/>).</param>
    /// <param name="index">The step's own register.</param>
    /// <param name="registers">The register file, four lanes a register.</param>
    /// <exception cref="ArgumentException"><paramref name="step"/> is a leaf.</exception>
    public static void Bound(in SdfShadeStep step, int index, Span<FixedInterval> registers) {
        var regs = registers;
        var at = (index * 4);

        switch (step.Op) {
            case SdfShadeOp.Constant or SdfShadeOp.Parameter or SdfShadeOp.Input or SdfShadeOp.Field:
                throw new ArgumentException(message: $"'{step.Op}' is a leaf, whose value its caller bounds.", paramName: nameof(step));
            case SdfShadeOp.Component:
                regs[at] = regs[(step.A * 4) + (int)step.Immediate];
                return;
            case SdfShadeOp.Vector2 or SdfShadeOp.Vector3 or SdfShadeOp.Vector4:
                regs[at] = regs[step.A * 4]; regs[at + 1] = regs[step.B * 4];
                regs[at + 2] = ((step.Width > 2) ? regs[step.C * 4] : FixedInterval.FromPoint(value: FixedQ4816.Zero));
                regs[at + 3] = ((step.Width > 3) ? regs[step.D * 4] : FixedInterval.FromPoint(value: FixedQ4816.Zero));
                return;
            case SdfShadeOp.Unit:
                regs[at] = (IsPoint(regs[step.A * 4], out var word)
                    ? FixedInterval.FromPoint(value: FixedQ4816.FromRawBits(value: (long)((ulong)(uint)word.Value >> (32 - FixedQ4816.FractionBitCount))))
                    : UnitInterval);
                return;
            case SdfShadeOp.Lattice:
                regs[at] = SignedUnit;
                return;
            case SdfShadeOp.Hash or SdfShadeOp.Xor or SdfShadeOp.Quantize or SdfShadeOp.Add when step.Words:
                // Integer words are exact or unknown: an input rarely fixes a hash's key, so none is computed.
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = FixedInterval.Entire; }
                return;
            case SdfShadeOp.Equal:
                regs[at] = ((IsPoint(regs[step.A * 4], out var left) && IsPoint(regs[step.B * 4], out var right))
                    ? FixedInterval.FromPoint(value: ((left == right) ? FixedQ4816.One : FixedQ4816.Zero))
                    : UnitInterval);
                return;
            // a < b, a <= b, and step(a, b), which holds where a <= b, lane by lane.
            case SdfShadeOp.Less or SdfShadeOp.LessEqual or SdfShadeOp.Step:
                for (var lane = 0; (lane < step.Width); lane++) {
                    regs[at + lane] = Compare(below: regs[(step.A * 4) + ((step.AWidth == 1) ? 0 : lane)], above: regs[(step.B * 4) + ((step.BWidth == 1) ? 0 : lane)], strict: (step.Op == SdfShadeOp.Less));
                }
                return;
            case SdfShadeOp.Select: {
                    var condition = regs[step.A * 4];
                    var decided = (!condition.IsUnbounded && ((condition.Lower > FixedQ4816.Zero) || (condition.Upper < FixedQ4816.Zero)))
                        ? step.B
                        : (IsPoint(condition, out var zero) && (zero == FixedQ4816.Zero)) ? step.C : -1;

                    for (var lane = 0; (lane < 4); lane++) {
                        regs[at + lane] = ((decided >= 0) ? regs[(decided * 4) + lane] : FixedInterval.Union(first: regs[(step.B * 4) + lane], second: regs[(step.C * 4) + lane]));
                    }
                    return;
                }
            case SdfShadeOp.Dot: {
                    var sum = FixedInterval.FromPoint(value: FixedQ4816.Zero);

                    for (var lane = 0; (lane < step.AWidth); lane++) { sum += (regs[(step.A * 4) + lane] * regs[(step.B * 4) + lane]); }
                    regs[at] = sum;
                    return;
                }
            case SdfShadeOp.Length: {
                    var sum = FixedInterval.FromPoint(value: FixedQ4816.Zero);

                    for (var lane = 0; (lane < step.AWidth); lane++) { sum += FixedInterval.Square(value: regs[(step.A * 4) + lane]); }
                    regs[at] = FixedInterval.Sqrt(value: sum);
                    return;
                }
            case SdfShadeOp.Normalize:
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = SignedUnit; }
                return;
            case SdfShadeOp.Smoothstep:
                for (var lane = 0; (lane < step.Width); lane++) {
                    var e0 = regs[(step.A * 4) + ((step.AWidth == 1) ? 0 : lane)];
                    var e1 = regs[(step.B * 4) + ((step.BWidth == 1) ? 0 : lane)];
                    var x = regs[(step.C * 4) + ((step.CWidth == 1) ? 0 : lane)];

                    // With fixed edges in order the curve is monotone in x (FixedQ4816.Smoothstep holds it by construction).
                    regs[at + lane] = (IsPoint(e0, out var lo) && IsPoint(e1, out var hi) && (lo < hi) && !x.IsUnbounded)
                        ? new FixedInterval(lower: FixedQ4816.Smoothstep(edge0: lo, edge1: hi, value: x.Lower), upper: FixedQ4816.Smoothstep(edge0: lo, edge1: hi, value: x.Upper))
                        : UnitInterval;
                }
                return;
            case SdfShadeOp.Cross or SdfShadeOp.Reflect or SdfShadeOp.Rotate or SdfShadeOp.InverseRotate or SdfShadeOp.Exp2 or SdfShadeOp.Log2 or
                SdfShadeOp.Tan or SdfShadeOp.Asin or SdfShadeOp.Acos or SdfShadeOp.Atan or SdfShadeOp.Atan2 or SdfShadeOp.Hash or SdfShadeOp.Xor or SdfShadeOp.Quantize or
                // The presentation's own ops: a gradient, a coverage, a refraction, a tilt, a frame change, a shape's
                // distance, a cell pattern and a lane read are unknown to the bound.
                SdfShadeOp.LatticeGradient or SdfShadeOp.Lines or SdfShadeOp.Refract or SdfShadeOp.Tilt or SdfShadeOp.ToLayer or SdfShadeOp.ToWorld or
                SdfShadeOp.DrawDirection or SdfShadeOp.Shape or SdfShadeOp.Cells or SdfShadeOp.CellsGradient or SdfShadeOp.CellBorder or
                SdfShadeOp.CellBorderGradient or SdfShadeOp.Lane:
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = FixedInterval.Entire; }
                return;
        }
        for (var lane = 0; (lane < step.Width); lane++) {
            var a = regs[(step.A * 4) + ((step.AWidth == 1) ? 0 : lane)];
            var b = ((step.BWidth > 0) ? regs[(step.B * 4) + ((step.BWidth == 1) ? 0 : lane)] : a);
            var c = ((step.CWidth > 0) ? regs[(step.C * 4) + ((step.CWidth == 1) ? 0 : lane)] : a);

            regs[at + lane] = step.Op switch {
                SdfShadeOp.Add => (a + b),
                SdfShadeOp.Subtract => (a - b),
                SdfShadeOp.Multiply => (a * b),
                SdfShadeOp.Divide => (a / b),
                SdfShadeOp.Min => FixedInterval.Min(first: a, second: b),
                SdfShadeOp.Max => FixedInterval.Max(first: a, second: b),
                SdfShadeOp.Pow => FixedInterval.Pow(value: a, exponent: b),
                SdfShadeOp.Negate => -a,
                SdfShadeOp.Abs => FixedInterval.Abs(value: a),
                SdfShadeOp.Floor => FixedInterval.Floor(value: a),
                SdfShadeOp.Ceil => -FixedInterval.Floor(value: -a),
                SdfShadeOp.Round => FixedInterval.Round(value: a),
                SdfShadeOp.Saturate => FixedInterval.Clamp(value: a, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One),
                SdfShadeOp.Sqrt => FixedInterval.Sqrt(value: FixedInterval.Max(first: a, second: FixedInterval.FromPoint(value: FixedQ4816.Zero))),
                SdfShadeOp.Sin => FixedInterval.Sin(angle: a),
                SdfShadeOp.Cos => FixedInterval.Cos(angle: a),
                SdfShadeOp.Mix => (a + ((b - a) * c)),
                _ => FixedInterval.Entire,
            };
        }
    }
    /// <summary>Returns whether an interval holds exactly one value, and that value.</summary>
    /// <param name="value">The interval.</param>
    /// <param name="point">Its lower endpoint, the value when it holds one.</param>
    /// <returns><see langword="true"/> for a bounded interval whose endpoints agree.</returns>
    public static bool IsPoint(FixedInterval value, out FixedQ4816 point) {
        point = value.Lower;
        return (!value.IsUnbounded && (value.Lower == value.Upper));
    }
    // Whether below <= above (below < above when strict) for every pair the intervals hold: one or zero where the
    // intervals decide it, [0, 1] where they overlap.
    private static FixedInterval Compare(FixedInterval below, FixedInterval above, bool strict) {
        if (below.IsUnbounded || above.IsUnbounded) { return UnitInterval; }
        if (strict ? (below.Upper < above.Lower) : (below.Upper <= above.Lower)) { return FixedInterval.FromPoint(value: FixedQ4816.One); }
        if (strict ? (below.Lower >= above.Upper) : (below.Lower > above.Upper)) { return FixedInterval.FromPoint(value: FixedQ4816.Zero); }
        return UnitInterval;
    }
}
