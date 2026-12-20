using System.Numerics;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// A fixed formula as a polynomial in the names that it reads, to bound it over all that they may be. Interval arithmetic treats two
/// reads of one name as independent, so <c>t * (1 - t)</c> seems to reach what <c>t</c> alone reaches. A polynomial keeps them together.
/// </summary>
/// <remarks>
/// The bounds are the least and the greatest Bernstein coefficient. They hold because the polynomial is an average of its coefficients,
/// and they are exact for a polynomial that is linear in each name, such as a mix of two values. A name with a tighter range never gives
/// wider bounds, since its coefficients are averages of those of the wider range. Affine forms would not give that guarantee.
/// A formula is exact until a name takes it, so no remainder has to be carried.
/// </remarks>
sealed class Polynomial {
    const int MostNames = 16, MostDegree = 15, MostCoefficients = 1024;

    readonly record struct Name(Formula Of, Range Range);
    readonly List<Name> names = [];
    // The factor of each product of names. Four bits for each name say how often it is a factor.
    Dictionary<ulong, BigInteger> terms = [];

    /// <summary>The steps that the formula may count, or null if its names appear once each or if it is too large.</summary>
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
        // With one name the pieces of Formula.Tight cost little, and within one the coefficients lie close to the curve.
        var grid = Formula.Grid.Over(ranges[0], pieces);
        return Enumerable.Range(0, grid.Count).Select(i => p.Over(degrees, [grid.At(i).Meet(ranges[0])])).Aggregate((a, b) => a.Join(b));
    }

    static int Power(ulong term, int name) => (int)(term >> (4 * name)) & 15;

    bool repeated;

    /// <summary>The name's place in the list. A part that is no polynomial, such as a minimum, stands for itself as one more name.</summary>
    int? Find(Formula of) {
        var at = names.FindIndex(n => n.Of.Unit == of.Unit && (of is { Op: Form.Read, Leaf: Read r } && n.Of is { Op: Form.Read, Leaf: Read s } ? r.Place == s.Place : n.Of.SameValue(of)));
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

    /// <summary>The bounds where each name lies in its range.</summary>
    Range Over(int[] degrees, Range[] ranges) {
        var all = new BigInteger[degrees.Aggregate(1, (n, d) => n * (d + 1))];
        foreach (var (term, factor) in terms) {
            var at = 0;
            for (var i = degrees.Length - 1; i >= 0; i--) {
                at = at * (degrees[i] + 1) + Power(term, i);
            }
            all[at] += factor;
        }
        // One name after another: its range becomes 0 to 1, and its powers become Bernstein polynomials. Each result is multiplied by `scale`.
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
        // The formula counts whole steps, so an end between two of them moves inwards.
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
