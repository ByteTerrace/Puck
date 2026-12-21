using System.Diagnostics;
using System.Numerics;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Represents an exact fixed-point formula as a multivariate polynomial to compute tighter range bounds than interval arithmetic.
/// </summary>
/// <remarks>
/// Repeated reads share a variable. Polynomial values are convex combinations of Bernstein coefficients, as are
/// the coefficients on any smaller box. Their bounds therefore cannot widen and are exact for multilinear polynomials
/// on the box (extrema occur at corners). Exact steps need no rounding error term.
/// <para>
/// A <c>min</c> or <c>max</c> that the ranges fold (<see cref="Formula.Folded"/>) is bounded both ways: as a variable, as it is where the
/// ranges do not fold it, and expanded. Each choice gives a polynomial of a shape fixed by the formula, whose bound cannot widen over a smaller
/// box, and narrower ranges fold more, so they meet the bounds of more choices. The meet over every choice therefore cannot widen either.
/// Folding one changed the shape: expanded, <c>-min(1, v*v)</c> became <c>-v*v</c>, whose Bernstein bound on a box is above zero.
/// </para>
/// </remarks>
sealed class Polynomial(IReadOnlySet<Formula> open) {
    const int MostNames = 16, MostDegree = 15, MostCoefficients = 1024;
    /// <summary>The leading min and max sites that may be expanded; one past these is bounded as a variable only, folded or not.</summary>
    const int MostSites = 4;

    readonly record struct Name(Formula Of, StepRange Bounds, bool Folded);
    readonly List<Name> names = [];
    // Monomial coefficients keyed by packed 4-bit exponents (one nibble per variable).
    Dictionary<ulong, BigInteger> terms = [];

    /// <summary>Returns Bernstein bounds in exact steps, or null for no repeated variable, an empty range or an expansion beyond limits.</summary>
    public static StepRange? Bound(Formula f, int pieces) {
        // Sites are counted by the formula as written, so that the same sites lead whether or not the ranges fold them.
        var sites = new List<(Formula At, bool Folded)>();
        Sites(f, sites);
        var folded = sites.Take(MostSites).Where(s => s.Folded).Select(s => s.At).ToArray();
        StepRange? bound = null;
        for (var choice = 0; choice < 1 << folded.Length; choice++) {
            var open = new HashSet<Formula>(folded.Where((_, i) => (choice >> i & 1) != 0), ReferenceEqualityComparer.Instance);
            if (new Polynomial(open).Bounded(f, pieces) is { } some) {
                bound = bound is { } all ? all.Meet(some) : some;
            }
        }
        return bound;
    }

    /// <summary>Lists the min and max sites that expansion reaches, in order: each folded formula, and each unfolded min or max with a number.</summary>
    static void Sites(Formula f, List<(Formula At, bool Folded)> sites) {
        if (f.Folded is { } written) {
            sites.Add((f, true));
            Sites(Operand(written), sites);
            return;
        }
        switch (f.Op) {
            case Form.Neg:
                Sites(f.A, sites);
                break;
            case Form.Add or Form.Sub or Form.Product:
                Sites(f.A, sites);
                Sites(f.B, sites);
                break;
            case Form.Min or Form.Max when f.A.Constant || f.B.Constant:
                sites.Add((f, false));
                Sites(Operand(f), sites);
                break;
            case Form.Number or Form.Read or Form.Abs or Form.Min or Form.Max or Form.If or Form.Vector:
                break;
            default:
                throw new UnreachableException($"`{f.Op}` names no form");
        }
    }

    /// <summary>The part of a min or max with a number that is not the number.</summary>
    static Formula Operand(Formula written) => written.A.Constant ? written.B : written.A;

    StepRange? Bounded(Formula f, int pieces) {
        if (Expand(f) is not { } terms || !repeated) {
            return null;
        }
        this.terms = terms;
        var degrees = Enumerable.Range(0, names.Count).Select(i => terms.Keys.Select(k => Power(k, i)).DefaultIfEmpty().Max()).ToArray();
        if (degrees.Aggregate(1L, (n, d) => Math.Min(n * (d + 1), MostCoefficients + 1)) > MostCoefficients || names.Any(n => n.Bounds.IsEmpty)) {
            return null;
        }
        var ranges = names.Select(n => n.Bounds).ToArray();
        if (ranges.Length != 1) {
            return Over(degrees, ranges);
        }
        // For a single variable, subdivide over Formula.Tight's grid to tighten the Bernstein envelope cheaply.
        var grid = Formula.Grid.Over(ranges[0], pieces);
        return Enumerable.Range(0, grid.Count).Select(i => Over(degrees, [grid.At(i).Meet(ranges[0])])).Aggregate((a, b) => a.Join(b));
    }

    static int Power(ulong term, int name) => (int)(term >> (4 * name)) & 15;

    bool repeated;

    /// <summary>
    /// Returns the index for <paramref name="of"/> or null past the variable limit. Non-polynomial parts count as variables, and so does a folded
    /// min or max left unexpanded: one of its own, shared with the same min or max elsewhere, as an unfolded one is.
    /// </summary>
    int? Find(Formula of, bool folded = false) {
        var at = names.FindIndex(n => n.Folded == folded && n.Of.Unit == of.Unit && (folded ? n.Of.Folded!.SameValue(of.Folded!)
            : Formula.Reads(of) is { } one && Formula.Reads(n.Of) is { } other ? one == other : n.Of.SameValue(of)));
        if (at >= 0) {
            repeated = true;
            names[at] = names[at] with { Bounds = names[at].Bounds.Join(of.Bounds) };
            return at;
        }
        names.Add(new(of, of.Bounds, folded));
        return names.Count <= MostNames ? names.Count - 1 : null;
    }

    Dictionary<ulong, BigInteger>? Expand(Formula f) {
        if (f.Folded is { } written) {
            return open.Contains(f) ? Expand(Operand(written)) : Find(f, true) is { } site ? new() { [1UL << (4 * site)] = 1 } : null;
        }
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
            case Form.Read or Form.Abs or Form.Min or Form.Max or Form.If or Form.Vector:
                return Find(f) is { } at ? new() { [1UL << (4 * at)] = 1 } : null;
            default:
                throw new UnreachableException($"`{f.Op}` names no form");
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
    StepRange Over(int[] degrees, StepRange[] ranges) {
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
        var (least, most) = (all.Min(), Plants.Has(Plants.CoefficientShort) ? all.SkipLast(1).Max() : all.Max());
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
