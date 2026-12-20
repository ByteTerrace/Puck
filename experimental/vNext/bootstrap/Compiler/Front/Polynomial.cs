using System.Numerics;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Represents an exact fixed-point formula as a multivariate polynomial to compute tighter range bounds than interval arithmetic.
/// </summary>
/// <remarks>
/// Interval arithmetic treats repeated reads of one variable as independent (for example, <c>t * (1 - t)</c>).
/// Converting to Bernstein form over each variable's range yields guaranteed bounds from the minimum and maximum coefficients.
/// Those bounds are exact for multilinear polynomials and monotone with respect to narrower variable ranges.
/// Because formulas are exact until stored, no rounding error term is needed.
/// </remarks>
sealed class Polynomial {
    const int MostNames = 16, MostDegree = 15, MostCoefficients = 1024;

    readonly record struct Name(Formula Of, Range Range);
    readonly List<Name> names = [];
    // Monomial coefficients keyed by packed 4-bit exponents (one nibble per variable).
    Dictionary<ulong, BigInteger> terms = [];

    /// <summary>Returns the Bernstein bounds of <paramref name="f"/> in exact steps, or null if no variable repeats or expansion exceeds limits.</summary>
    public static Range? Bound(Formula f, int pieces) {
        var p = new Polynomial();
        if (p.Expand(f) is not { } terms || !p.repeated) {
            return null;
        }
        p.terms = terms;
        var degrees = Enumerable.Range(0, p.names.Count).Select(i => terms.Keys.Select(k => Power(k, i)).DefaultIfEmpty().Max()).ToArray();
        if (degrees.Aggregate(1L, (n, d) => Math.Min(n * (d + 1), MostCoefficients + 1)) > MostCoefficients || p.names.Any(n => n.Range.IsEmpty)) {
            return null;
        }
        var ranges = p.names.Select(n => n.Range).ToArray();
        if (ranges.Length != 1) {
            return p.Over(degrees, ranges);
        }
        // For a single variable, subdivide over Formula.Tight's grid to tighten the Bernstein envelope cheaply.
        var grid = Formula.Grid.Over(ranges[0], pieces);
        return Enumerable.Range(0, grid.Count).Select(i => p.Over(degrees, [grid.At(i).Meet(ranges[0])])).Aggregate((a, b) => a.Join(b));
    }

    static int Power(ulong term, int name) => (int)(term >> (4 * name)) & 15;

    bool repeated;

    /// <summary>Returns the variable index for <paramref name="of"/>, treating non-polynomial subexpressions (such as <c>min</c>) as opaque variables.</summary>
    int? Find(Formula of) {
        var at = names.FindIndex(n => n.Of.Unit == of.Unit && (Formula.Reads(of) is { } one && Formula.Reads(n.Of) is { } other ? one == other : n.Of.SameValue(of)));
        if (at >= 0) {
            repeated = true;
            names[at] = names[at] with { Range = names[at].Range.Join(of.Bounds) };
            return at;
        }
        names.Add(new(of, of.Bounds));
        return names.Count <= MostNames ? names.Count - 1 : null;
    }

    Dictionary<ulong, BigInteger>? Expand(Formula f) {
        switch (f.Op) {
            case Form.Number:
                return new() { [0] = f.Bounds.Low };
            case Form.Neg:
                return Expand(f.A) is { } negated ? Sum([], negated, 1, -1) : null;
            case Form.Add or Form.Sub: {
                return Expand(f.A) is { } a && Expand(f.B) is { } b ? Sum(a, b, f.A.Count(f.Unit), f.B.Count(f.Unit) * (f.Op == Form.Sub ? -1 : 1)) : null;
            }
            case Form.Product: {
                if (Expand(f.A) is not { } a || Expand(f.B) is not { } b) {
                    return null;
                }
                var product = new Dictionary<ulong, BigInteger>();
                foreach (var (x, n) in a) {
                    foreach (var (y, m) in b) {
                        if (Enumerable.Range(0, names.Count).Any(i => Power(x, i) + Power(y, i) > MostDegree)) {
                            return null;
                        }
                        product[x + y] = product.GetValueOrDefault(x + y) + n * m;
                    }
                }
                return product.Count <= MostCoefficients ? product : null;
            }
            default:
                return Find(f) is { } at ? new() { [1UL << (4 * at)] = 1 } : null;
        }

        static Dictionary<ulong, BigInteger> Sum(Dictionary<ulong, BigInteger> a, Dictionary<ulong, BigInteger> b, BigInteger n, BigInteger m) {
            var sum = a.ToDictionary(t => t.Key, t => t.Value * n);
            foreach (var (term, factor) in b) {
                sum[term] = sum.GetValueOrDefault(term) + factor * m;
            }
            return sum;
        }
    }

    /// <summary>Computes the integer-step range over <paramref name="ranges"/> using Bernstein coefficients.</summary>
    Range Over(int[] degrees, Range[] ranges) {
        var all = new BigInteger[degrees.Aggregate(1, (n, d) => n * (d + 1))];
        foreach (var (term, factor) in terms) {
            var at = 0;
            for (var i = degrees.Length - 1; i >= 0; i--) {
                at = at * (degrees[i] + 1) + Power(term, i);
            }
            all[at] += factor;
        }
        // Change basis variable by variable from monomials on [low, low + width] to Bernstein form on [0, 1], scaled by `scale`.
        var scale = BigInteger.One;
        for (int i = 0, stride = 1; i < degrees.Length; stride *= degrees[i] + 1, i++) {
            var n = degrees[i];
            if (n == 0) {
                continue;
            }
            var (low, width) = (ranges[i].Low, ranges[i].High - ranges[i].Low);
            var common = Enumerable.Range(0, n + 1).Select(m => Choose(n, m)).Aggregate(BigInteger.One, (a, b) => a * b / BigInteger.GreatestCommonDivisor(a, b));
            var line = new BigInteger[n + 1];
            for (var at = 0; at < all.Length; at++) {
                if (at / stride % (n + 1) != 0) {
                    continue;
                }
                for (var j = 0; j <= n; j++) {
                    line[j] = 0;
                    for (var m = n; m >= j; m--) {
                        line[j] = line[j] * low + all[at + m * stride] * Choose(m, j);
                    }
                    line[j] *= BigInteger.Pow(width, j);
                }
                for (var j = 0; j <= n; j++) {
                    all[at + j * stride] = 0;
                    for (var m = 0; m <= j; m++) {
                        all[at + j * stride] += Choose(j, m) * (common / Choose(n, m)) * line[m];
                    }
                }
            }
            scale *= common;
        }
        // The polynomial evaluates to exact integer steps, so non-integer bounds round inward.
        var (least, most) = (all.Min(), all.Max());
        return new(-Floor(-least), Floor(most));

        BigInteger Floor(BigInteger x) => BigInteger.DivRem(x, scale, out var rest) - (rest.Sign < 0 ? 1 : 0);
    }

    static BigInteger Choose(int n, int k) {
        var c = BigInteger.One;
        for (var i = 0; i < k; i++) {
            c = c * (n - i) / (i + 1);
        }
        return c;
    }
}
