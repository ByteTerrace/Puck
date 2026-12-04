using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>Every blend's derived facets (<see cref="SdfFieldBlends"/>) hold of the field's own readers, each at the
/// tightest raw its claim admits. The operands are two planes, so at the point <c>(a, b, 0)</c> the running field reads
/// <c>a</c> and the candidate <c>b</c> exactly, each in its own material. The culls skip work by these facets, so a facet
/// that claims more than its formula does would change an answer a skip leaves out.</summary>
public sealed class BlendCellLawTests {
    /// <summary>Every blend.</summary>
    /// <returns>One case per <see cref="SdfBlendOp"/> value.</returns>
    public static TheoryData<SdfBlendOp> Blends() => [.. Enum.GetValues<SdfBlendOp>()];

    /// <summary>A blend a bound can mask answers its subject once its candidate is far, and wherever its guard holds it
    /// answers its subject to the raw, with the subject's material and slope;
    /// wherever a union join's symmetric reach holds it answers its candidate, with the candidate's material; it never
    /// reads below its lower bound by more than its rounding allowance; its solid lies within its growth; moving its
    /// operands moves it no more than its slope class allows; and the interval reader encloses the point reader over
    /// every box, in both readings.</summary>
    /// <param name="blend">The blend.</param>
    [MemberData(nameof(Blends))]
    [Theory]
    public void EveryFacetHoldsOfTheBlendsReaders(SdfBlendOp blend) {
        // Radii exact on the carrier, from a few raws (under the smooth joins' floor) to two units.
        foreach (var radius in (ReadOnlySpan<float>)[(5f / 65536f), 0.25f, 0.4375f, 2f]) {
            var builder = new SdfProgramBuilder();
            var subject = builder.AddMaterial(material: new(Vector3.One));
            var candidate = builder.AddMaterial(material: new(Vector3.Zero));

            _ = builder.Plane(normal: Vector3.UnitX, offset: 0f, material: subject);
            _ = SdfFieldBlends.OperandOf(value: blend) switch {
                SdfBlendOperand.Steps => builder.PushFieldStairs(radius: radius, steps: 3, role: SdfFieldBlends.RoleOf(value: blend))
                    .ResetPoint().Plane(normal: Vector3.UnitY, offset: 0f, material: candidate).PopField(),
                SdfBlendOperand.Weight => builder.PushFieldMorph(from: -1f, laneIndex: 0, to: 1f)
                    .ResetPoint().Plane(normal: Vector3.UnitY, offset: 0f, material: candidate).PopField(),
                _ => builder.ResetPoint().Plane(normal: Vector3.UnitY, offset: 0f, material: candidate, blend: blend, smooth: radius),
            };

            var program = builder.Build();
            var authored = FixedQ4816.FromDouble(value: radius);
            var r = SdfFieldBlends.ReadRadius(value: blend, radius: authored).Value;
            var allowance = SdfFieldBlends.AllowanceRaws(value: blend, radius: authored);
            var context = $"{blend} r={radius} ({r} raws)";

            foreach (var reading in Enum.GetValues<SdfFieldReading>()) {
                var field = new SdfFieldEvaluator(program: program, reading: reading);
                var points = 0;

                // A blend a bound can mask answers its subject once its candidate is far: 4096 units past its surface.
                if (!SdfFieldBlends.ReadsAccumulatorOf(value: blend)) {
                    foreach (var a in (ReadOnlySpan<long>)[-(40L * r) - 7L, -1L, 0L, 5L, (5L * r) + 11L]) {
                        Assert.True(condition: field.TryDistance(distance: out var far, material: out _, position: At(a: a, b: (1L << 28))));
                        Assert.True(condition: (far.Value == a), userMessage: $"{context} {reading}: with its candidate 4096 units away it reads {far.Value}, not its subject {a}");
                    }
                }

                foreach (var (a, b) in Points(blend: blend, r: r)) {
                    var at = $"{context} {reading} at a={a}, b={b} raws";

                    Assert.True(condition: field.TryDistance(distance: out var distance, material: out var material, position: At(a: a, b: b)), userMessage: at);
                    var f = distance.Value;
                    var sloped = field.TryGradient(gradient: out var gradient, position: At(a: a, b: b));

                    if (Guarded(blend: blend, r: r, a: a, b: b)) {
                        Assert.True(condition: ((f == a) && (material == subject)), userMessage: $"{at}: the guard holds, yet it reads {f} in material {material}");
                        Assert.True(condition: (sloped && (gradient == new FixedVector3(X: FixedQ4816.One, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero))), userMessage: $"{at}: the guard holds, yet its slope is {gradient}");
                    }

                    if ((SdfFieldBlends.SymmetricReachOf(value: blend) is { } reach) && ((a - b) > CeilingRadii(multiple: reach.Above, raws: r)) && (a >= CeilingRadii(multiple: (reach.Floor ?? double.NegativeInfinity), raws: r))) {
                        Assert.True(condition: ((f == b) && (material == candidate)), userMessage: $"{at}: the symmetric reach holds, yet it reads {f} in material {material}");
                    }

                    var lowering = SdfFieldBlends.LoweringOf(value: blend);

                    switch (lowering.Kind) {
                        case SdfBlendLoweringKind.Subject:
                            Assert.True(condition: (f >= a), userMessage: $"{at}: it reads {f}, below its subject");
                            break;
                        case SdfBlendLoweringKind.Operands:
                            Assert.True(condition: (f >= ((Math.Min(val1: a, val2: b) - CeilingRadii(multiple: lowering.Depth, raws: r)) - allowance)), userMessage: $"{at}: it reads {f}, below its depth {lowering.Depth}");

                            if (lowering.Run is { } run) {
                                Assert.True(condition: (f >= (Math.Min(val1: a, val2: (b - CeilingRadii(multiple: run, raws: r))) - allowance)), userMessage: $"{at}: it reads {f}, below its run {run}");
                            }
                            break;
                        default:
                            break;
                    }

                    var growth = (CeilingRadii(multiple: SdfFieldBlends.GrowthScaleOf(value: blend), raws: r) + allowance);
                    var outside = ((SdfFieldBlends.RoleOf(value: blend) == SdfBlendRole.Union) ? Math.Min(val1: a, val2: b) : a);

                    if (outside > growth) {
                        Assert.True(condition: (f > 0L), userMessage: $"{at}: it reads {f}, inside its solid past its growth");
                    }

                    // The slope class: moving the running field by da and the candidate by db moves the answer by at most
                    // the class's composition of |da| and |db|, beside both answers' rounding.
                    foreach (var step in (ReadOnlySpan<long>)[1L, 7L, Math.Max(val1: 1L, val2: (r / 2L))]) {
                        foreach (var (da, db) in ((long A, long B)[])[(step, step), (step, -step), (step, (step / 2L)), ((step / 2L), step), (step, 0L), (0L, step)]) {
                            Assert.True(condition: field.TryDistance(distance: out var moved, material: out _, position: At(a: (a + da), b: (b + db))));
                            var (p, q) = ((double)Math.Abs(value: da), (double)Math.Abs(value: db));
                            var slope = SdfFieldBlends.LipschitzOf(value: blend) switch {
                                SdfBlendLipschitzAction.Maximum => Math.Max(val1: p, val2: q),
                                SdfBlendLipschitzAction.RoundSeam => Math.Sqrt(d: ((p * p) + (q * q))),
                                _ => Math.Max(val1: Math.Max(val1: p, val2: q), val2: ((p + q) * Math.Sqrt(d: 0.5))),
                            };

                            Assert.True(
                                condition: (Math.Abs(value: (moved.Value - f)) <= (Math.Ceiling(a: slope) + (2L * allowance) + 2L)),
                                userMessage: $"{at}: moving its operands by ({da}, {db}) raws moves it {moved.Value - f} raws, past its class {SdfFieldBlends.LipschitzOf(value: blend)}'s {slope}"
                            );
                        }
                    }

                    if ((points++ % 3) == 0) {
                        foreach (var half in (ReadOnlySpan<long>)[0L, 3L, (r / 2L), (2L * r)]) {
                            Assert.True(condition: field.TryDistanceBounds(distance: out var bounds, lower: At(a: (a - half), b: (b - half)), upper: At(a: (a + half), b: (b + half))), userMessage: at);

                            foreach (var (da, db) in ((long A, long B)[])[(-half, -half), (half, -half), (-half, half), (half, half), (0L, 0L), ((half / 3L), (-half / 2L)), ((-half / 2L), (half / 5L))]) {
                                Assert.True(condition: field.TryDistance(distance: out var inside, material: out _, position: At(a: (a + da), b: (b + db))));
                                Assert.True(condition: bounds.Contains(value: inside), userMessage: $"{at}: the answer {inside} at ({a + da}, {b + db}) lies outside {bounds}, the bounds of the box of half size {half} raws");
                            }
                        }
                    }
                }
            }
        }
    }

    // The points each claim is read at, in raws: the running field across both signs and a few radii, the candidate at
    // every guard's tightest raw and its neighbours, and the candidate about the running field and its negation.
    private static IEnumerable<(long A, long B)> Points(SdfBlendOp blend, long r) {
        long[] across = [-(40L * r) - 7L, -(2L * r) - 3L, -r, -(r / 2L), -7L, -1L, 0L, 1L, 5L, (r / 3L), (r / 2L), r, ((3L * r) / 2L) + 1L, (2L * r), (5L * r) + 11L];
        long[] offsets = [-(3L * r), -r - 1L, -r, -(r / 2L), -1L, 0L, 1L, (r / 4L), (r - 1L), r, (r + 1L), (2L * r) + 3L];

        foreach (var a in across) {
            foreach (var offset in offsets) {
                yield return (a, (a + offset));
                yield return (a, (offset - a));
            }

            if (SdfFieldBlends.GuardOf(value: blend) is { } guard) {
                var threshold = Threshold(guard: guard, r: r, a: a);

                foreach (var step in (long[])[-1L, 0L, 1L, 2L, r]) {
                    yield return (a, (threshold + step));
                }
            }
        }
    }
    // Whether the blend's guard holds at the point: the candidate at least the running field plus Join radii, at least
    // Carve radii less the running field and at least Floor radii, each taken at its exact ceiling.
    private static bool Guarded(SdfBlendOp blend, long r, long a, long b) =>
        ((SdfFieldBlends.GuardOf(value: blend) is { } guard) && (b >= Threshold(guard: guard, r: r, a: a)));
    private static long Threshold(SdfBlendGuard guard, long r, long a) {
        var threshold = long.MinValue;

        if (guard.Join is { } join) { threshold = Math.Max(val1: threshold, val2: (a + CeilingRadii(multiple: join, raws: r))); }
        if (guard.Carve is { } carve) { threshold = Math.Max(val1: threshold, val2: (CeilingRadii(multiple: carve, raws: r) - a)); }
        if (guard.Floor is { } floor) { threshold = Math.Max(val1: threshold, val2: CeilingRadii(multiple: floor, raws: r)); }

        return threshold;
    }
    // ⌈multiple · raws⌉ exactly, for a finite non-negative multiple: the double's significand times the raws, shifted by
    // its exponent. Negative infinity reads as no bound.
    private static long CeilingRadii(double multiple, long raws) {
        if (double.IsNegativeInfinity(d: multiple)) { return long.MinValue; }
        if ((multiple == 0.0) || (raws == 0L)) { return 0L; }

        var bits = BitConverter.DoubleToInt64Bits(value: multiple);
        var exponent = ((int)((bits >> 52) & 0x7FFL));
        var significand = ((bits & 0xFFFFFFFFFFFFFL) | (1L << 52));
        var shift = (1075 - exponent);
        var product = (((Int128)significand) * raws);

        if (shift <= 0) { return ((long)(product << -shift)); }

        var floor = (product >> shift);

        return ((long)(((floor << shift) == product) ? floor : (floor + 1)));
    }
    private static FixedPosition At(long a, long b) =>
        FixedPosition.FromLocal(local: new(X: FixedQ4816.FromRawBits(value: a), Y: FixedQ4816.FromRawBits(value: b), Z: FixedQ4816.Zero));
}
