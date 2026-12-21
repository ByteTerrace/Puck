using System.Text.RegularExpressions;
using System.Numerics;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Constructed rationals reduce <c>N / D</c> to lowest terms with positive D. The default value is an invalid sentinel.</summary>
public readonly record struct Exact {
    public BigInteger N { get; }
    public BigInteger D { get; }

    public Exact(BigInteger n, BigInteger d) {
        var by = BigInteger.GreatestCommonDivisor(n, d) * d.Sign;
        (N, D) = (n / by, d / by);
    }

    public static implicit operator Exact(BigInteger n) => new(n, 1);
    public static implicit operator Exact(int n) => new(n, 1);
    public static Exact operator +(Exact a, Exact b) => new((a.N * b.D) + (b.N * a.D), a.D * b.D);
    public static Exact operator -(Exact a, Exact b) => new((a.N * b.D) - (b.N * a.D), a.D * b.D);
    public static Exact operator *(Exact a, Exact b) => new(a.N * b.N, a.D * b.D);
    public static Exact operator /(Exact a, Exact b) => new(a.N * b.D, a.D * b.N);
    public int Compare(Exact o) => (N * o.D).CompareTo(o.N * D);
    public Exact Abs => new(BigInteger.Abs(N), D);

    public static BigInteger Floor(Exact x) => (x.N - (((x.N % x.D) + x.D) % x.D)) / x.D;

    /// <summary>Rounds <paramref name="x"/> to the nearest integer, ties to even (RNE, <c>spec/arithmetic.md §1</c>).</summary>
    public static BigInteger Nearest(Exact x) {
        var below = Floor(x);
        var side = (2 * (x - below)).Compare(1);
        return side > 0 || (side == 0 && !below.IsEven) ? below + 1 : below;
    }

    /// <summary>For nonnegative <paramref name="x"/>, rounds the square root to the nearest integer, ties to even, by comparing squares.</summary>
    public static BigInteger NearestRoot(Exact x) {
        var whole = Floor(x);
        BigInteger low = 0, high = BigInteger.One << (int)((whole.GetBitLength() / 2) + 1);
        while (high - low > 1) {
            var middle = (low + high) / 2;
            if (middle * middle <= whole) {
                low = middle;
            } else {
                high = middle;
            }
        }
        var side = (4 * x).Compare(((2 * low) + 1) * ((2 * low) + 1));
        return side > 0 || (side == 0 && !low.IsEven) ? low + 1 : low;
    }
}

public enum Shape {
    Name, Number, Add, Sub, Neg, Mul, Div, Abs, Min, Max, Clamp, If, Lanes, Sum,   // exact except division by a non-constant
    Root, Convert, FromRaw, Wrap, Field,                                       // stored precision (FromRaw uses raw steps)
    Floor, Round, Raw,                                                         // integer result
    Less, AtMost, Same, Other, And, Or, Not,
    All, Any,                                                                  // of one comparison, lane by lane
}

/// <summary>AST node for a generated fixed-point formula, its scalar type, lane count, and operands.</summary>
public sealed record Formula(Shape Shape, Kind Type, int Lanes, Formula[] Of, string Text = "", Exact Worth = default) {
    public int Size => 1 + Of.Sum(f => f.Size);

    /// <summary>Returns whether <paramref name="lane"/> contains no variable references.</summary>
    public bool Constant(int lane) => Shape switch {
        Shape.Lanes => Of[lane].Constant(0),
        // These have one lane and read all of their operands'.
        Shape.Sum or Shape.All or Shape.Any => Of.All(f => Enumerable.Range(0, f.Lanes).All(f.Constant)),
        Shape.Name or Shape.Number or Shape.Add or Shape.Sub or Shape.Neg or Shape.Mul or Shape.Div or Shape.Abs or Shape.Min or Shape.Max or Shape.Clamp or Shape.If or Shape.Root or Shape.Convert or Shape.FromRaw or Shape.Wrap or Shape.Field or Shape.Floor or Shape.Round or Shape.Raw or Shape.Less or Shape.AtMost or Shape.Same or Shape.Other or Shape.And or Shape.Or or Shape.Not
            => Shape != Shape.Name && Of.All(f => f.Constant(f.Lanes == 1 ? 0 : lane)),
    };

    public string Print(int within = 0) {
        string In(int i, int at) => Of[i].Print(at);
        static bool Whole(string text) => !Regex.IsMatch(Regex.Replace(text, "min|max|abs|clamp|dozen|six|bulk", ""), "[a-z.]");
        var (level, text) = Shape switch {
            Shape.Name or Shape.Number => (Text.StartsWith('-') ? 6 : 9, Text),
            Shape.Add => (4, $"{In(0, 4)} + {In(1, 5)}"),
            Shape.Sub => (4, $"{In(0, 4)} - {In(1, 5)}"),
            Shape.Mul => (5, $"{In(0, 5)} * {In(1, 6)}"),
            // Integer division truncates, so write one operand as a decimal literal to force fixed-point division.
            Shape.Div when Whole(In(0, 5)) && Whole(In(1, 6)) => (5, (In(0, 5), In(1, 6)) is var (a, b) && Regex.IsMatch(a, "[0-9]") ? $"{new Regex("[0-9]+").Replace(a, "$0.0", 1)} / {b}"
                : Regex.IsMatch(b, "[0-9]") ? $"{a} / {new Regex("[0-9]+").Replace(b, "$0.0", 1)}" : $"{a} * 1.0 / {b}"),
            Shape.Div => (5, $"{In(0, 5)} / {In(1, 6)}"),
            Shape.Neg => (6, $"-{In(0, 7)}"),
            Shape.If => (0, $"if {In(0, 0)} then {In(1, 1)} else {In(2, 1)}"),
            Shape.Root => (9, $"sqrt({In(0, 0)})"),
            Shape.Field => (9, $"{In(0, 9)}.{Text}"),
            Shape.Convert => (9, $"{Type.Name}({In(0, 0)})"),
            Shape.FromRaw => (9, $"{(Type == Kind.Unit64 ? "unit_raw" : "from_raw")}({In(0, 0)})"),
            Shape.Less => (3, $"{In(0, 4)} < {In(1, 4)}"),
            Shape.AtMost => (3, $"{In(0, 4)} <= {In(1, 4)}"),
            Shape.Same => (3, $"{In(0, 4)} == {In(1, 4)}"),
            Shape.Other => (3, $"{In(0, 4)} != {In(1, 4)}"),
            Shape.And => (1, $"{In(0, 3)} and {In(1, 3)}"),
            Shape.Or => (1, $"{In(0, 3)} or {In(1, 3)}"),
            Shape.Not => (2, $"not {In(0, 3)}"),
            Shape.Lanes => (9, $"({string.Join(", ", Of.Select(f => f.Print()))})"),
            Shape.All or Shape.Any => (9, $"{(Shape == Shape.All ? "all" : "any")}({In(0, 4)} {Text} {In(1, 4)})"),
            Shape.Abs or Shape.Min or Shape.Max or Shape.Clamp or Shape.Sum or Shape.Wrap or Shape.Floor or Shape.Round or Shape.Raw
                => (9, $"{Shape.ToString().ToLowerInvariant()}({string.Join(", ", Of.Select(f => f.Print()))})"),
        };
        return level < within ? $"({text})" : text;
    }
}

/// <summary>
/// Independent exact-rational evaluator for fixed-point formulas per <c>spec/arithmetic.md §2</c> ("Fixed formulas").
/// </summary>
/// <remarks>
/// Written directly from the specification without reusing compiler logic or <c>Formats/Fixed.cs</c>.
/// </remarks>
public sealed class FormulaJudge(IReadOnlyDictionary<string, Exact[]> names) {
    public static Exact Steps(Kind k) => BigInteger.One << (k == Kind.Unit64 ? 62 : 16);
    public static BigInteger Most(Kind k) => (BigInteger.One << (k == Kind.Fixed32 ? 31 : 63)) - 1;
    public static BigInteger Least(Kind k) => k == Kind.Unit64 ? -Most(k) - 1 : -Most(k);
    public static BigInteger Held(Kind k, BigInteger steps) => BigInteger.Min(BigInteger.Max(steps, Least(k)), Most(k));

    /// <summary>Signed offsets used to seek boundaries. Square roots use a scaled difference of squares.</summary>
    public List<Exact> Turns { get; } = [];

    /// <summary>Rounds <paramref name="x"/> to the nearest step of <paramref name="k"/> and saturates at the type bounds.</summary>
    public BigInteger End(Kind k, Exact x) {
        var steps = x * Steps(k);
        Turns.AddRange([steps - Exact.Floor(steps) - new Exact(1, 2), steps - Most(k), steps - Least(k)]);
        return Held(k, Exact.Nearest(steps));
    }

    Exact Rounded(Kind k, Exact x) => End(k, x) / Steps(k);

    /// <summary>Estimates magnitude, denominator and peak bit width from operand bounds, ignoring correlations.</summary>
    public static (Exact High, BigInteger Per, int Bits) Need(Formula f, Func<string, Exact> high) {
        var parts = f.Of.Select(g => Need(g, high)).ToArray();
        Exact Widest() => parts.Skip(f.Shape == Shape.If ? 1 : 0).Aggregate((Exact)0, (m, p) => m.Compare(p.High) > 0 ? m : p.High);
        BigInteger Shared() => parts.Skip(f.Shape == Shape.If ? 1 : 0).Aggregate(BigInteger.One, (d, p) => d / BigInteger.GreatestCommonDivisor(d, p.Per) * p.Per);
        var unit = f.Type.IsFixed ? Steps(f.Type).N : 1;
        (Exact m, BigInteger per) = f.Shape switch {
            Shape.Name => ((Exact)high(f.Text), (BigInteger)unit),
            Shape.Number => (f.Worth.Abs, f.Worth.D),
            Shape.Add or Shape.Sub => (parts[0].High + parts[1].High, Shared()),
            Shape.Sum => (parts[0].High * f.Of[0].Lanes, parts[0].Per),
            Shape.Mul => (parts[0].High * parts[1].High, parts[0].Per * parts[1].Per),
            Shape.Div when f.Of[1] is { Shape: Shape.Number, Worth: var by } => (parts[0].High / by.Abs, parts[0].Per * by.Abs.N),
            Shape.Neg or Shape.Abs or Shape.Min or Shape.Max or Shape.Clamp or Shape.If or Shape.Lanes or Shape.Less or Shape.AtMost or Shape.Same or Shape.Other or Shape.All or Shape.Any => (Widest(), Shared()),
            Shape.Field or Shape.Root => (Widest().Compare(1) > 0 ? Widest() : 1, unit),
            // A quotient by a variable divisor is bounded only by its type.
            Shape.Div or Shape.Convert or Shape.FromRaw or Shape.Wrap or Shape.Floor or Shape.Round or Shape.Raw or Shape.And or Shape.Or or Shape.Not
                => (f.Type.IsFixed ? Most(f.Type) / Steps(f.Type) : (Exact)(BigInteger)long.MaxValue, unit),
        };
        return (m, per, Math.Max((int)Exact.Floor(m * per).GetBitLength() + 1, parts.Select(p => p.Bits).DefaultIfEmpty().Max()));
    }

    /// <summary>The type of a lane that holds a stored fixed-point value, or null for a formula, a constant or an integer.</summary>
    static Kind? Stored(Formula f, int lane) => f.Shape == Shape.Lanes ? Stored(f.Of[lane], 0) : f.Constant(lane) || !f.Type.IsFixed ? null
        : f.Shape is Shape.Name or Shape.Field or Shape.Root or Shape.Convert or Shape.FromRaw or Shape.Wrap || f.Shape == Shape.Div && !f.Of[1].Constant(f.Of[1].Lanes == 1 ? 0 : lane) ? f.Type : null;

    /// <summary>Evaluates one lane of <paramref name="f"/> exactly; booleans return 1 or 0.</summary>
    public Exact Of(Formula f, int lane) {
        Exact Part(int i) => Of(f.Of[i], f.Of[i].Lanes == 1 ? 0 : lane);
        Exact Lesser(Exact a, Exact b) => a.Compare(b) <= 0 ? a : b;
        Exact Greater(Exact a, Exact b) => a.Compare(b) >= 0 ? a : b;
        // Both sides of a comparison: a constant beside a stored value takes its type, and beside a formula it is exact.
        (Exact A, Exact B) Sides(int l) {
            var (at, to) = (f.Of[0].Lanes == 1 ? 0 : l, f.Of[1].Lanes == 1 ? 0 : l);
            var (a, b) = (Of(f.Of[0], at), Of(f.Of[1], to));
            return (f.Of[0].Constant(at) && Stored(f.Of[1], to) is { } right ? Rounded(right, a) : a, f.Of[1].Constant(to) && Stored(f.Of[0], at) is { } left ? Rounded(left, b) : b);
        }
        Exact Truth(Func<int, bool> holds) {
            var (a, b) = Sides(lane);
            Turns.Add((a - b) * Steps(f.Of[0].Type));
            return holds(a.Compare(b)) ? 1 : 0;
        }
        switch (f.Shape) {
            case Shape.Name: return names[f.Text][f.Lanes == 1 ? 0 : lane];
            case Shape.Number: return f.Worth;
            case Shape.Lanes: return Of(f.Of[lane], 0);
            case Shape.Sum: return Enumerable.Range(0, f.Of[0].Lanes).Aggregate((Exact)0, (sum, l) => sum + Of(f.Of[0], l));
            case Shape.All or Shape.Any: {
                var held = Enumerable.Range(0, f.Of.Max(g => g.Lanes)).Select(l => {
                    var (a, b) = Sides(l);
                    Turns.Add((a - b) * Steps(f.Of[0].Type));
                    return a.Compare(b) is var c && f.Text switch { "<" => c < 0, "<=" => c <= 0, ">" => c > 0, _ => c >= 0 };
                }).ToList();
                return (f.Shape == Shape.All ? held.TrueForAll(h => h) : held.Contains(true)) ? 1 : 0;
            }
            case Shape.Add: return Part(0) + Part(1);
            case Shape.Sub: return Part(0) - Part(1);
            case Shape.Neg: return 0 - Part(0);
            case Shape.Abs: return Part(0).Abs;
            case Shape.Min: return Lesser(Part(0), Part(1));
            case Shape.Max: return Greater(Part(0), Part(1));
            case Shape.Clamp: return Lesser(Greater(Part(0), Part(1)), Part(2));
            case Shape.If: return Part(0).N.IsOne ? Part(1) : Part(2);
            case Shape.Mul: return Part(0) * Part(1);
            case Shape.Field: return Rounded(f.Type, Of(f.Of[0], f.Text == "x" ? 0 : 1));
            case Shape.Div when f.Of[1].Constant(f.Of[1].Lanes == 1 ? 0 : lane): return Part(0) / Part(1);
            case Shape.Div: return Rounded(f.Type, Part(0) / Rounded(f.Of[1].Type, Part(1)));
            case Shape.Root: {
                var steps = Part(0) * Steps(f.Type) * Steps(f.Type);
                var root = Exact.NearestRoot(steps);
                Turns.Add((steps - (((2 * root) - 1) * ((2 * root) - 1) * new Exact(1, 4))) / (Exact)(2 * root + 1));
                return Held(f.Type, root) / Steps(f.Type);
            }
            // Integers convert exactly before saturation; fixed-point values round to the nearest step of the target type.
            case Shape.Convert: return Rounded(f.Type, Part(0));
            case Shape.FromRaw: return Held(f.Type, Part(0).N) / Steps(f.Type);
            case Shape.Wrap: {
                var steps = Part(0) * Steps(f.Type);
                Turns.Add(steps - Exact.Floor(steps) - new Exact(1, 2));
                var low = Exact.Nearest(steps) & ulong.MaxValue;
                return (low > long.MaxValue ? low - (BigInteger.One << 64) : low) / Steps(f.Type);
            }
            case Shape.Floor: {
                var x = Part(0);
                Turns.Add((x - Exact.Nearest(x)) * Steps(f.Of[0].Type));
                return Exact.Floor(x);
            }
            case Shape.Round: {
                var x = Part(0);
                Turns.Add((x - Exact.Floor(x) - new Exact(1, 2)) * Steps(f.Of[0].Type));
                return Exact.Nearest(x);
            }
            case Shape.Raw: return End(f.Of[0].Type, Part(0));
            case Shape.Less: return Truth(c => c < 0);
            case Shape.AtMost: return Truth(c => c <= 0);
            case Shape.Same: return Truth(c => c == 0);
            case Shape.Other: return Truth(c => c != 0);
            case Shape.And: return Part(0).N.IsOne && Part(1).N.IsOne ? 1 : 0;
            case Shape.Or: return Part(0).N.IsOne || Part(1).N.IsOne ? 1 : 0;
            case Shape.Not: return 1 - Part(0);
            default: throw new InvalidOperationException($"{f.Shape} has no meaning here");
        }
    }
}
