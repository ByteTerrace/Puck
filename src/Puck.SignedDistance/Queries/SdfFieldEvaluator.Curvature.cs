using Puck.Maths;

namespace Puck.SignedDistance.Queries;

public sealed partial class SdfFieldEvaluator {
    private static readonly FixedQ4816 TangentialParallelCeiling = FixedQ4816.FromDouble(value: 0.9);

    /// <summary>Estimates discrete mean curvature at <paramref name="point"/> on the surface with outward
    /// <paramref name="unitNormal"/> using a 4-tap tangential finite-difference Laplacian in Q48.16.</summary>
    /// <param name="point">Surface evaluation point.</param>
    /// <param name="unitNormal">Unit outward surface normal at <paramref name="point"/>.</param>
    /// <param name="step">Tangential probe step in world units, strictly positive.</param>
    /// <param name="meanCurvature">Signed mean curvature matching GPU <c>sdfMeshMeanCurvature</c> (<c>+1/R</c> for a
    /// convex sphere of radius <c>R</c>, <c>0</c> for a plane, <c>-1/R</c> for a cavity).</param>
    /// <returns><see langword="true"/> when all five field probes succeeded and the quotient fits in Q48.16.</returns>
    public bool TryMeanCurvature(FixedPosition point, FixedVector3 unitNormal, FixedQ4816 step, out FixedQ4816 meanCurvature) {
        meanCurvature = FixedQ4816.Zero;

        if ((step <= FixedQ4816.Zero) || (unitNormal.LengthSquared == FixedQ4816.Zero)) {
            return false;
        }

        var reference = ((FixedQ4816.Abs(value: unitNormal.Y) < TangentialParallelCeiling)
            ? FixedVector3.UnitY
            : FixedVector3.UnitX);
        var t1 = FixedVector3.Cross(left: reference, right: unitNormal).Normalize();

        if (t1.LengthSquared == FixedQ4816.Zero) {
            return false;
        }

        var t2 = FixedVector3.Cross(left: unitNormal, right: t1).Normalize();

        if (
            !TryDistance(distance: out var d0, material: out _, position: point) ||
            !point.TryTranslate(delta: (t1 * step), result: out var p1) ||
            !point.TryTranslate(delta: (-t1 * step), result: out var p2) ||
            !point.TryTranslate(delta: (t2 * step), result: out var p3) ||
            !point.TryTranslate(delta: (-t2 * step), result: out var p4) ||
            !TryDistance(distance: out var d1, material: out _, position: p1) ||
            !TryDistance(distance: out var d2, material: out _, position: p2) ||
            !TryDistance(distance: out var d3, material: out _, position: p3) ||
            !TryDistance(distance: out var d4, material: out _, position: p4)
        ) {
            return false;
        }

        // Exact Q48.16 discrete mean curvature: sum_i(d_i - d0) / (2 * step^2).
        // With raw ticks D = d * 2^16 and S = step * 2^16, K = (sumDeltaRaw * 2^31) / S^2.
        var sumDeltaRaw = ((((((Int128)d1.Value) + d2.Value) + d3.Value) + d4.Value) - (((Int128)4) * d0.Value));
        var denominator = (((Int128)step.Value) * step.Value);

        if (denominator == 0) {
            return false;
        }

        var numerator = (sumDeltaRaw << 31);
        var half = (denominator >> 1);
        var rounded = ((numerator >= 0)
            ? ((numerator + half) / denominator)
            : ((numerator - half) / denominator));

        if ((rounded < long.MinValue) || (rounded > long.MaxValue)) {
            return false;
        }

        meanCurvature = FixedQ4816.FromRawBits(value: ((long)rounded));

        return true;
    }
}
