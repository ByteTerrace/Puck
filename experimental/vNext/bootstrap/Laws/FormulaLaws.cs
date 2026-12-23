using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks fixed-point formula compilation against <see cref="FormulaJudge"/> across native x86-64 code, the PIR
/// interpreters, and constant folding.
/// </summary>
/// <remarks>
/// <see cref="Maker"/> pairs 25 formulas per module with rewrites targeting at most <c>MostBits</c> (256) bits.
/// Replaces R016 and R017 refusals with a parameter read and limits their count. Compares 12 inputs per function
/// (including boundary-seeking inputs) against native code, inlined PIR, and PIR with runtime inferred-range checks.
/// Checks constant folding on lane 0 of the first input only, and shrinks individual failures by category.
/// Covers fixed-point, boolean, and integer results without state or floating-point numbers. The only loops are those that add a formula
/// to a sum that starts at an end of its type (<see cref="Summed"/>).
/// </remarks>
public static class FormulaLaws {
    /// <summary>The most bits a formula may need: the compiler's Formula.MostBits (spec/arithmetic.md, "Fixed formulas").</summary>
    const int MostBits = 256;
    /// <summary>Parameters available to every generated formula, in declaration order.</summary>
    static readonly (string Name, Kind Type, int Lanes)[] Names = [
        ("a", Kind.Fixed64, 1), ("b", Kind.Fixed64, 1), ("d", Kind.Fixed64, 1), ("v", Kind.Fixed64, 2), ("u", Kind.Unit64, 1), ("q", Kind.Unit64, 1), ("s", Kind.Fixed32, 1), ("n", Kind.I32, 1), ("m", Kind.U32, 1)];

    /// <summary>Parameter range: stored raw endpoints and their source annotation.</summary>
    sealed record Span(BigInteger Low, BigInteger High, string Text);

    /// <summary>Generated function: parameter ranges, <c>let</c> bindings, return formula, and return form selector <paramref name="Way"/>: 6 and 7 sum it (<see cref="Summed"/>).</summary>
    sealed record Case(Span[] Ranges, (string Name, Formula Of)[] Lets, Formula Gives, int Way);

    /// <summary>
    /// Whether the function adds its formula three times to a sum that starts at an end of the type, the high one if <paramref name="top"/>. After each time a step
    /// goes on past that end, where it stops, and a step as long comes back.
    /// </summary>
    static bool Summed(Case c, out bool top) {
        top = c.Way == 6;
        return c.Way is 6 or 7 && c.Gives.Type is (Kind.Fixed64 or Kind.Unit64);
    }

    /// <summary>Where such a sum starts, and how long the step is that goes past the end and comes back.</summary>
    static (string Start, string Step) Outward(Kind k, bool top) => k == Kind.Unit64 ? (top ? "1.75" : "-2", "0.5") : (top ? "140737488355327" : "-140737488355327", "4");

    static (BigInteger Low, BigInteger High) Ends(Kind k) => k == Kind.I32 ? (int.MinValue, int.MaxValue) : k == Kind.U32 ? (0, uint.MaxValue) : (FormulaJudge.Least(k), FormulaJudge.Most(k));
    static string TypeName(Kind k, int lanes) => lanes == 1 ? k.Name : $"{k.Name}x{lanes}";
    static Formula Number(Kind k, string text) {
        var parts = text.TrimStart('-').Split('.');
        var digits = parts.Length == 1 ? 0 : parts[1].Length;
        var n = BigInteger.Parse(string.Concat(parts), CultureInfo.InvariantCulture);
        return new(Shape.Number, k, 1, [], text, new Exact(text[0] == '-' ? -n : n, BigInteger.Pow(10, digits)));
    }

    sealed class Maker(Random rng, (string Name, string Text)[] constants) {
        /// <summary>Minimum peak bit width required for generated formulas; 192 passes four machine words.</summary>
        public int Least { get; init; }
        int lets;
        /// <summary>Whether contextual typing is active so an untyped literal beside <c>unit64</c> adopts <c>unit64</c>.</summary>
        bool expected;
        /// <summary>Whether to leave parameters other than the divisors d and m unconstrained.</summary>
        bool free;
        /// <summary>Reference to the leading <c>let</c> binding, or null.</summary>
        Formula? kept;

        T One<T>(params T[] of) => of[rng.Next(of.Length)];
        static Formula F(Shape shape, Kind k, int lanes, params Formula[] of) => new(shape, k, lanes, of);

        /// <summary>Constants declared in every module, with a type and without. A conversion, a lane or a limit of one with a type is a constant with a type too.</summary>
        public const string Declared = "const few: i64 = 3 const less: i32 = -2 const many: u32 = 7 const thin: fixed32 = 0.3 const pair: fixed64x2 = (0.7, -2.5)"
            + " const dozen = 12 const six = dozen / 2 const part = 1.0 / 3 const bit = -part / 7 const sum = part + 0.123456789 const top = clamp(part * dozen, -1, 2.5) const bulk = (1 << 20) - 1";

        /// <summary>Untyped constants in <see cref="Declared"/>; each evaluates at exact precision like a literal.</summary>
        static readonly (string Name, Exact Worth)[] Bare = [("dozen", 12), ("six", 6), ("part", new(1, 3)), ("bit", new(-1, 21)), ("sum", new Exact(1, 3) + new Exact(123456789, 1000000000)), ("top", new(5, 2)), ("bulk", 1048575)];

        static Exact Steps(BigInteger steps) => new(steps, 65536);
        static Exact Near(Exact x) => Steps(Exact.Nearest(x * 65536));

        /// <summary>Returns a <c>fixed64</c> constant built from one that already has a type.</summary>
        Formula Typed() {
            var (name, text) = One(constants);
            var (named, n) = (Known(name, text).Worth, rng.Next(1, 10));
            var (text2, worth) = rng.Next(14) switch {
                0 or 1 => One(("fixed64(few)", (Exact)3), ("fixed64(less)", -2), ("fixed64(many)", 7)),
                2 or 3 => ($"fixed64({One("u32", "i32", "i64", "u8")}({n}))", n),
                4 => ($"fixed64(raw({name}))", (named * 65536).N),
                5 => ($"from_raw(raw({name}))", named),
                6 => One(("from_raw(few)", Steps(3)), ("from_raw(i64(many))", Steps(7))),
                7 => ("fixed64(thin)", Near(new(3, 10))),
                8 => ($"fixed64(fixed32(0.{n}))", Near(new(n, 10))),
                9 => One(("pair.x", Near(new(7, 10))), ("pair.y", new(-5, 2))),
                10 => ("abs(pair.y)", new(5, 2)),
                11 => ($"min(fixed64(many), 0.{n})", new(n, 10)),
                12 => ("clamp(fixed64(few), -1, 2.5)", new(5, 2)),
                _ => ("max(fixed64(less), pair.x)", Near(new(7, 10))),
            };
            return new(Shape.Number, Kind.Fixed64, 1, [], text2, worth);
        }

        /// <summary>Returns <paramref name="plain"/>, or occasionally a typed constant accepted by <paramref name="fits"/>.</summary>
        Formula Or(Formula plain, Func<Exact, bool> fits, int oneIn = 4) => plain.Type == Kind.Fixed64 && rng.Next(oneIn) == 0 && Typed() is var typed && fits(typed.Worth) ? typed : plain;

        public Formula Literal(Kind k) => Or(Plain(k), _ => true);

        Formula Plain(Kind k) {
            if (rng.Next(4) == 0 && One(Bare) is var bare && (k != Kind.Unit64 || expected && bare.Worth.Abs.Compare(2) < 0)) return new(Shape.Number, k, 1, [], bare.Name, bare.Worth);
            var text = rng.Next(6) switch {
                0 => One("0", "1", "2", "-1"), 1 => One("0.5", "0.25", "-0.5", "1.5"), 2 => One("0.1", "0.3", "-0.7", "0.01"),
                3 => $"{rng.Next(2)}.{rng.Next(1, 1_000_000_000):D9}".TrimEnd('0'), 4 => $"{rng.Next(1, 1000)}", _ => $"{(rng.Next(2) == 0 ? "-" : "")}{rng.Next(2)}.{rng.Next(1, 100):D2}".TrimEnd('0'),
            };
            if (k != Kind.Unit64 && int.TryParse(text, out var n) && n is >= 48 and <= 57) return Number(k, text) with { Text = $"'{(char)n}'" };
            return k != Kind.Unit64 ? Number(k, text) : !expected ? One(Units) : Number(k, text).Worth.Abs.Compare(2) >= 0 ? Number(k, "0.75") : Number(k, text);
        }

        Formula Named() {
            var (name, text) = One(constants);
            return Known(name, text);
        }

        public static readonly Formula[] Units = [.. new[] { ("tilt", "0.3"), ("whole", "1"), ("back", "-1.5") }.Select(u => new Formula(Shape.Number, Kind.Unit64, 1, [], u.Item1, new Exact(Exact.Nearest(Number(Kind.Unit64, u.Item2).Worth * FormulaJudge.Steps(Kind.Unit64)), FormulaJudge.Steps(Kind.Unit64).N)))];

        static bool HasType(Formula f) => f.Shape is Shape.Convert or Shape.FromRaw || f.Shape == Shape.Name && f.Type.IsFixed || f.Text is [>= 'a', ..] && !Array.Exists(Bare, b => b.Name == f.Text) || (f.Shape == Shape.If ? f.Of.Skip(1) : f.Of).Any(HasType);

        /// <summary>Generates a sub-formula without contextual typing so an internal node must supply its type.</summary>
        Formula Alone(Kind k, int lanes, int size) {
            var was = expected;
            expected = false;
            var f = Make(k, lanes, size);
            expected = was;
            return HasType(f) ? f : lanes == 1 ? Stored(k) : F(Shape.Lanes, k, lanes, [.. Enumerable.Range(0, lanes).Select(_ => Stored(k))]);
        }

        public static Formula Known(string name, string text) => new(Shape.Number, Kind.Fixed64, 1, [], name, new Exact(Exact.Nearest(Number(Kind.Fixed64, text).Worth * 65536), 65536));

        Formula NotZero() {
            var f = rng.Next(4) == 0 ? Named() : Literal(Kind.Fixed64);
            return Or(f.Worth.N.IsZero ? Number(Kind.Fixed64, One("3", "7", "0.3", "-10")) : f, x => !x.N.IsZero, 2);
        }

        Formula Leaf(Kind k, int lanes) {
            Formula Name(string name) => Names.First(n => n.Name == name) is var n ? new(Shape.Name, n.Type, n.Lanes, [], name) : null!;
            if (kept is { } first && first.Type == k && first.Lanes == lanes && rng.Next(3) == 0) {
                return first;
            }
            if (lanes > 1) {
                return k == Kind.Fixed64 && lanes == 2 && rng.Next(4) != 0 ? Name("v") : F(Shape.Lanes, k, lanes, [.. Enumerable.Range(0, lanes).Select(_ => Leaf(k, 1))]);
            }
            return k == Kind.Unit64 ? rng.Next(4) == 0 ? Literal(k) : Name(One("u", "q")) : rng.Next(10) switch {
                0 => Literal(k), 1 => Named(), 2 => F(Shape.Convert, k, 1, Name("s")), 3 => F(Shape.Convert, k, 1, Name("n")), 4 => Name("d"), <= 6 => Name("b"), _ => Name("a"),
            };
        }

        /// <summary>Checks local typing constraints on integer operands, including conversions and products under <c>raw</c>.</summary>
        public static bool Beside(Formula f) => f.Shape == Shape.Raw && f.Of[0].Type == Kind.Unit64 && All(f.Of[0]).Any(g => g.Shape == Shape.Mul && g.Type == Kind.Unit64 && g.Of.Any(IsWhole)) ? false  // raw wants a fixed64
            : f.Shape is not (Shape.Add or Shape.Sub or Shape.Mul or Shape.Div or Shape.Min or Shape.Max or Shape.Less or Shape.AtMost or Shape.If or Shape.Lanes) ? f.Shape == Shape.Convert || !f.Of.Any(IsWhole)
            : !f.Of.Any(IsWhole) || f.Of.Any(g => g.Type.IsFixed && HasType(g));
        static bool IsWhole(Formula f) => f.Shape is Shape.Name or Shape.Number && f.Type.IsInt;

        /// <summary>Generates a formula of roughly <paramref name="size"/> nodes, mixing integer operands where a typed fixed-point operand is present.</summary>
        public Formula Make(Kind k, int lanes, int size) {
            // An integer often lies outside unit64 and fixed32, where it may saturate only after the constant is added.
            if (lanes == 1 && rng.Next(12) == 0) {
                var whole = rng.Next(2) == 0 ? new Formula(Shape.Name, Kind.I32, 1, [], "n") : new(Shape.Name, Kind.U32, 1, [], "m");
                var part = k == Kind.Unit64 ? One(Units) : Named();
                return F(One(Shape.Add, Shape.Add, Shape.Sub, Shape.Min, Shape.Max), k, 1, rng.Next(4) == 0 ? [part, whole] : [whole, part]);
            }
            var f = Parted(k, lanes, size);
            // Mix integers into unit64 products only with an expected type. A fixed64 context can change the result type.
            if (f.Of is [var a, var b] && f.Type == k && (k != Kind.Unit64 || expected || f.Shape != Shape.Mul) && rng.Next(5) == 0) {
                var n = One(new Formula(Shape.Name, Kind.I32, 1, [], "n"), new(Shape.Number, Kind.I32, 1, [], "less", -2));
                var m = One(new Formula(Shape.Name, Kind.U32, 1, [], "m"), new(Shape.Number, Kind.U32, 1, [], "many", 7), new(Shape.Number, Kind.I64, 1, [], "few", 3));
                if (f.Shape is Shape.Add or Shape.Sub or Shape.Mul or Shape.Min or Shape.Max or Shape.Div && a.Type == k && a.Lanes == lanes && HasType(a) && rng.Next(2) == 0) {
                    return f with { Of = [a, f.Shape == Shape.Div || rng.Next(2) == 0 ? m : n] };
                }
                if (f.Shape is Shape.Add or Shape.Sub or Shape.Mul or Shape.Min or Shape.Max or Shape.Div && b.Type == k && b.Lanes == lanes && HasType(b)) {
                    return f with { Of = [rng.Next(2) == 0 ? m : n, b] };
                }
            }
            // Branches and vector lanes widen integers to fixed64 when a typed fixed64 sibling is present.
            if (f.Shape is Shape.If or Shape.Lanes && k == Kind.Fixed64 && rng.Next(3) == 0) {
                var places = Enumerable.Range(0, f.Of.Length).Where(i => f.Of[i] is { Lanes: 1, Type: Kind.Fixed64 } && f.Of.Where((g, j) => j != i).Any(g => g.Type == k && HasType(g))).ToArray();
                if (places.Length > 0) {
                    var at = One(places);
                    return f with { Of = [.. f.Of.Select((g, i) => i != at ? g : new(Shape.Name, rng.Next(2) == 0 ? Kind.I32 : Kind.U32, 1, [], "n")).Select(g => IsWhole(g) && g.Type == Kind.U32 ? g with { Text = "m" } : g)] };
                }
            }
            return f;
        }

        Formula Parted(Kind k, int lanes, int size) {
            if (size <= 1) {
                return Leaf(k, lanes);
            }
            var (left, rest) = (rng.Next(1, Math.Max(2, size - 1)), size - 1);
            Formula Any(int of, bool mixes = true) => Make(k, mixes && lanes > 1 && rng.Next(4) == 0 ? 1 : lanes, of);
            // Keep vector lane count when one operand broadcasts a scalar.
            Formula Two(Shape shape) => rng.Next(2) == 0 ? F(shape, k, lanes, Any(left, false), Any(rest - left)) : F(shape, k, lanes, Any(left), Any(rest - left, false));
            switch (rng.Next(21)) {
                case 17 or 18 or 19: return Twice(k, lanes);
                case 20 when lanes == 1: return F(Shape.Sum, k, 1, Alone(k, rng.Next(2, 5), rest));
                case 0 or 1 or 2: return Two(Shape.Add);
                case 3 or 4: return Two(Shape.Sub);
                case 16 when lanes == 1 && rng.Next(3) == 0: return F(Shape.Field, k, 1, Alone(k, 2, rest)) with { Text = One("x", "y") };
                case 5 when lanes > 1: return F(Shape.Mul, k, lanes, F(Shape.Lanes, k, lanes, [.. Enumerable.Range(0, lanes).Select(_ => Mixed(k))]), rng.Next(2) == 0 ? F(Shape.Mul, k, 1, Stored(k), Stored(k)) : Any(rest));
                case 5 or 6 or 7: return Two(Shape.Mul);
                case 8: return rng.Next(2) == 0 ? F(Shape.Mul, k, lanes, Any(rest, false), Literal(k)) : F(Shape.Mul, k, lanes, Literal(k), Any(rest, false));
                case 9 when k == Kind.Fixed64:
                    var (unit, metre) = (Alone(Kind.Unit64, 1, left), Alone(k, lanes, rest - left));
                    return rng.Next(2) == 0 ? F(Shape.Mul, k, lanes, unit, metre) : F(Shape.Mul, k, lanes, metre, unit);
                case 9: return F(Shape.Convert, k, lanes, F(Shape.Clamp, Kind.Fixed64, lanes, Alone(Kind.Fixed64, lanes, rest), Number(Kind.Fixed64, "-1"), Number(Kind.Fixed64, One("1", "0.3", "1.5"))));
                case 10 when k == Kind.Fixed64: return F(Shape.Div, k, lanes, Any(rest, false), NotZero());
                case 11 when k == Kind.Fixed64: return F(Shape.Div, k, lanes, Any(left, false), Divisor(rest - left));
                case 10 or 11: return F(Shape.Wrap, k, lanes, Any(rest, false));
                case 12: return rng.Next(3) == 0 ? F(Shape.Neg, k, lanes, Any(rest, false)) : F(Shape.Abs, k, lanes, Any(rest, false));
                case 13: return Two(One(Shape.Min, Shape.Max));
                case 14: return F(Shape.Clamp, k, lanes, Any(rest, false), Or(Number(k, One("-1", "-0.3", "0")), x => x.N.Sign <= 0), Or(Number(k, One("0.1", "1", "1.7")), x => x.N.Sign > 0));
                case 15: return F(Shape.If, k, lanes, Truth(rest / 3), Any(rest / 3, false), Any(rest / 3, false));
                default: return lanes > 1 ? F(Shape.Lanes, k, lanes, [.. Enumerable.Range(0, lanes).Select(_ => Make(k, 1, rest / lanes))]) : rng.Next(k == Kind.Unit64 ? 1 : 4) switch {
                    0 => F(Shape.Root, k, 1, Positive(k, rest)),
                    1 => F(Shape.Convert, k, 1, Alone(Kind.Unit64, 1, rest)),
                    2 => F(Shape.Convert, k, 1, Whole(rest)),
                    _ => F(Shape.FromRaw, k, 1, Whole(rest)),
                };
            }
        }

        /// <summary>Generates a vector lane expression mixing literals, variables, and products.</summary>
        Formula Mixed(Kind k) => rng.Next(3) switch { 0 => Literal(k), 1 => Stored(k), _ => F(Shape.Mul, k, 1, Stored(k), Stored(k)) };

        Formula Part(Kind k, int lanes) {
            var (x, y) = lanes == 1 ? (Stored(k), Stored(k)) : (Leaf(k, lanes), Leaf(k, lanes));
            return rng.Next(8) switch {
                0 => F(Shape.Clamp, k, lanes, x, Number(k, "0"), Number(k, "1")), 1 => F(Shape.Sub, k, lanes, x, y), 2 or 3 => F(Shape.If, k, lanes, Truth(1), x, y), _ => x,
            };
        }

        /// <summary>Generates expressions that reuse sub-expressions to exercise correlated range inference.</summary>
        Formula Twice(Kind k, int lanes) {
            var (x, y) = (Part(k, lanes), Part(k, lanes));
            Formula Again(Formula f) => f.Shape == Shape.If ? f with { Of = [rng.Next(2) == 0 ? f.Of[0] : Truth(1), f.Of[1], f.Of[2]] } : rng.Next(4) != 0 ? f : Part(k, lanes);
            Formula Lit(params string[] of) => k == Kind.Unit64 ? One(Units) : Number(k, One(of));
            Formula Two(Shape s, Formula a, Formula b) => F(s, k, Math.Max(a.Lanes, b.Lanes), a, b);
            var held = F(Shape.Clamp, k, 1, Stored(k), Number(k, "0"), Number(k, "1"));
            var t = rng.Next(3) == 0 ? held : Stored(Kind.Unit64);
            var plus = rng.Next(2) == 0;
            Formula Sum(params Formula[] of) => of.Aggregate((a, b) => Two(plus ? Shape.Add : One(Shape.Add, Shape.Sub), a, b));
            switch (rng.Next(10)) {
                case 7: return Two(Shape.Mul, x, Again(x));
                case 8 or 9: return Sum(Two(Shape.Mul, x, Again(x)), Two(Shape.Mul, y, y), Two(Shape.Mul, x, y), Two(Shape.Mul, y, x));
                case 0 or 1: return Two(Shape.Add, x, Two(Shape.Mul, Two(Shape.Sub, y, Again(x)), t));
                case 2: return Two(Shape.Mul, x, Two(Shape.Sub, Lit("1", "0.5", "3"), Again(x)));
                case 3: return Sum(Two(Shape.Mul, x, Again(x)), Two(Shape.Mul, y, Again(y)));
                case 4 when k == Kind.Fixed64 && lanes == 1: return Two(Shape.Mul, Two(Shape.Mul, held, held), Two(Shape.Sub, Lit("3"), Two(Shape.Mul, Lit("2"), held)));
                case 5 when k == Kind.Fixed64: var odd = (2 * rng.Next(-3, 3)) + 1; return Sum(x, new(Shape.Number, k, 1, [], $"(from_raw({odd}) * 0.5)", new Exact(odd, 131072)));
                case 6 when lanes == 1: return F(Shape.If, k, 1, F(One(Shape.Less, Shape.AtMost), Kind.Bool, 1, x, rng.Next(2) == 0 ? Alone(k, 1, 3) : Two(Shape.Mul, y, Lit("0.1", "0.3"))), 
                        // Branchless arms execute before testing the condition, so the condition's range fact may not hold inside them.
                        rng.Next(2) == 0 ? Two(Shape.Mul, x, Lit("1", "0.5")) : Two(One(Shape.Min, Shape.Max), x, Lit("0.3", "0.7", "0.1")), rng.Next(3) == 0 ? Again(x) : Lit("0"));
                default: return lanes == 1 ? Sum(F(Shape.Mul, k, 1, Stored(k), Stored(k)), Stored(k)) : Sum(Two(Shape.Mul, x, y), Again(x));
            }
        }

        Formula Divisor(int size) => rng.Next(4) switch {
            0 => F(Shape.Max, Kind.Fixed64, 1, Make(Kind.Fixed64, 1, size), Number(Kind.Fixed64, One("0.01", "1", "0.3"))),
            1 => F(Shape.Min, Kind.Fixed64, 1, Make(Kind.Fixed64, 1, size), Number(Kind.Fixed64, One("-0.01", "-1", "-0.3"))),
            2 => F(Shape.Add, Kind.Fixed64, 1, F(Shape.Abs, Kind.Fixed64, 1, Make(Kind.Fixed64, 1, size)), Number(Kind.Fixed64, One("0.1", "1"))),
            _ => new(Shape.Name, Kind.Fixed64, 1, [], "d"),
        };

        Formula Positive(Kind k, int size) {
            Formula Square() => new Formula(Shape.Name, k, 1, [], k == Kind.Unit64 ? One("u", "q") : One("a", "b", "d")) is var x ? F(Shape.Mul, k, 1, x, x) : null!;
            return rng.Next(5) switch {
                0 => F(Shape.Add, k, 1, Square(), Square()),
                4 => F(Shape.Mul, k, 1, Square(), k == Kind.Unit64 ? Units[0] : Number(k, One("0.25", "2.25", "0.01"))),
                1 => F(Shape.Max, k, 1, Alone(k, 1, size), Number(k, "0")),
                2 => F(Shape.Abs, k, 1, Alone(k, 1, size)),
                _ => Square(),
            };
        }

        public Formula Whole(int size) {
            var k = One(Kind.Fixed64, Kind.Fixed64, Kind.Unit64);
            var f = Alone(k, 1, size);
            return rng.Next(5) == 0 ? F(Shape.Raw, Kind.I64, 1, f)
                : F(One(Shape.Floor, Shape.Round), Kind.I64, 1, k == Kind.Unit64 ? F(Shape.Clamp, k, 1, f, Number(k, "-1.5"), Number(k, "1.5")) : F(Shape.Clamp, k, 1, f, Number(k, One("-1000", "-0.3")), Number(k, One("7", "100000", "2.5"))));
        }

        Formula Stored(Kind k) => new(Shape.Name, k, 1, [], k == Kind.Unit64 ? One("u", "q") : One("a", "b", "d"));
        Formula Halves(Kind k) => k == Kind.Unit64 ? Units[0] : Number(k, "0.1");

        public Formula Truth(int size) {
            if (size > 4 && rng.Next(3) == 0) {
                return rng.Next(3) == 0 ? F(Shape.Not, Kind.Bool, 1, Truth(size - 1)) : F(One(Shape.And, Shape.Or), Kind.Bool, 1, Truth(size / 2), Truth(size / 2));
            }
            var k = One(Kind.Fixed64, Kind.Fixed64, Kind.Unit64);
            if (rng.Next(3) == 0) {
                // A constant beside a stored value takes its type; few of these lie on a step.
                Formula[] sides = [Stored(k), Number(k, One("0.1", "0.3", "-0.7", "0.01", "0.33333333333333333333", "0.5"))];
                return F(One(Shape.Same, Shape.Other, Shape.Less, Shape.AtMost), Kind.Bool, 1, rng.Next(2) == 0 ? sides : [sides[1], sides[0]]);
            }
            // Include a named operand so type inference does not depend on two literals alone.
            if (rng.Next(3) == 0) {
                // Avoid R017 by comparing two stored values or two products. A product can fall between steps.
                return rng.Next(2) == 0 ? F(One(Shape.Same, Shape.Other), Kind.Bool, 1, Stored(k), Stored(k))
                    : F(One(Shape.Same, Shape.Other), Kind.Bool, 1, F(Shape.Mul, k, 1, Alone(k, 1, Math.Max(1, size / 2)), Halves(k)), F(Shape.Mul, k, 1, Alone(k, 1, Math.Max(1, size / 2)), Halves(k)));
            }
            if (rng.Next(6) == 0) {
                var apart = F(Shape.Abs, k, 1, F(Shape.Sub, k, 1, Stored(k), Stored(k)));
                return F(One(Shape.Less, Shape.AtMost), Kind.Bool, 1, rng.Next(2) == 0 ? [Stored(k), apart] : [apart, Stored(k)]);
            }
            if (rng.Next(5) == 0) {
                var lanes = rng.Next(2, 5);
                var other = Alone(k, rng.Next(3) == 0 ? 1 : lanes, Math.Max(1, size / 2));
                return F(One(Shape.All, Shape.Any), Kind.Bool, 1, Alone(k, lanes, Math.Max(1, size / 2)), other) with { Text = One("<", "<=", ">", ">=") };
            }
            var (one, two) = (Alone(k, 1, Math.Max(1, size / 2)), Alone(k, 1, Math.Max(1, size / 2)));
            if (rng.Next(5) == 0) {
                one = rng.Next(2) == 0 ? new(Shape.Name, Kind.I32, 1, [], "n") : new(Shape.Name, Kind.U32, 1, [], "m");
            }
            return F(One(Shape.Less, Shape.AtMost), Kind.Bool, 1, rng.Next(2) == 0 ? [one, two] : [two, one]);
        }

        Span Range(string name, Kind k) {
            var (least, most) = Ends(k);
            if (name == "m") {
                return rng.Next(3) switch { 0 => new(1, most, " in 1.."), 1 => new(1, 60, " in 1..=60"), _ => new(7, 4000000000, " in 7..=4000000000") };
            }
            var one = k switch {
                Kind.I32 => 1, Kind.Unit64 => BigInteger.One << 62,
                Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.U64 or Kind.I64 or Kind.Fixed64 or Kind.Fixed32 or Kind.Snorm16 or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Open or Kind.Ptr => 65536,
            };
            var (low, high) = k == Kind.Unit64 ? One((-1, 1), (0, 1)) : One((-1, 1), (0, 1), (0, 10), (-300, 300), (-4096, 4096), (-32000, 32000), (5, 6), (3, 3));
            if (name == "d") {
                return rng.Next(3) switch { 0 => new(one, most, " in 1.."), 1 => new(-100 * one, -one, " in -100..=-1"), _ => new(1966, 655360, " in 0.03..=10") };
            }
            return free ? new(least, most, "") : rng.Next(4) == 0 ? new(low * one, most, $" in {low}..") : low < high && rng.Next(3) == 0 ? new(low * one, (high * one) - 1, $" in {low}..{high}") : new(low * one, high * one, $" in {low}..={high}");
        }

        /// <summary>Returns a quotient by a typed constant, scaled afterwards so treating the divisor as variable causes visible rounding.</summary>
        Formula Scaled(int lanes, int size) {
            var by = Typed();
            while (by.Worth.N.IsZero) by = Typed();
            var quotient = F(Shape.Div, Kind.Fixed64, lanes, Make(Kind.Fixed64, lanes, size), by);
            return rng.Next(3) == 0 ? F(Shape.Div, Kind.Fixed64, lanes, quotient, Number(Kind.Fixed64, One("0.3", "0.07", "2"))) : F(Shape.Mul, Kind.Fixed64, lanes, quotient, rng.Next(2) == 0 ? Stored(Kind.Fixed64) : Number(Kind.Fixed64, One("3", "0.5", "100")));
        }

        int functions;

        public Case Function() {
            var scaled = functions++ % 5 == 0;
            while (true) {
                if (Drawn(scaled) is { } drawn) {
                    return drawn;
                }
            }
        }

        Case? Drawn(bool scaled) {
            var (k, lanes) = scaled ? (Kind.Fixed64, rng.Next(1, 4)) : One((Kind.Fixed64, 1), (Kind.Fixed64, 1), (Kind.Fixed64, 2), (Kind.Fixed64, 3), (Kind.Unit64, 1), (Kind.Unit64, 2), (Kind.Fixed32, 1), (Kind.Bool, 1), (Kind.I64, 1));
            var size = rng.Next(2, 14);
            expected = true;
            List<(string, Formula)> named = [];
            kept = null;
            if (rng.Next(3) == 0) {
                var (of, wide) = One((Kind.Fixed64, 1), (Kind.Fixed64, 2), (Kind.Unit64, 1));
                named.Add(("t", Alone(of, wide, rng.Next(2, 7))));
                kept = new(Shape.Name, of, wide, [], "t");
            }
            free = rng.Next(3) == 0;
            Span[] ranges = [.. Names.Select(n => Range(n.Name, n.Type))];
            var gives = k switch { Kind.Fixed32 => F(Shape.Convert, k, 1, Alone(Kind.Fixed64, 1, size)), Kind.Bool => Truth(size), Kind.I64 => Whole(size),
                Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.Fixed64 or Kind.Snorm16 or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Unit64 or Kind.Open or Kind.Ptr => scaled ? Scaled(lanes, rng.Next(1, 5)) : Make(k, lanes, size),
            };
            // Above 192 bits, a non-power-of-two constant divisor exercises 4-word by 1-word division.
            if (Least > 0 && k == Kind.Fixed64 && rng.Next(3) == 0) gives = F(Shape.Div, k, lanes, gives, Number(k, One("3", "7", "0.3")));
            if (!All(gives).Concat(named.SelectMany(l => All(l.Item2))).All(g => Asked(g) && Beside(g))) {
                return null;
            }
            if (Bits(ranges, [.. named], gives) is var bits && (bits > MostBits || bits <= Least)) {
                return null;
            }
            return new(ranges, [.. named], gives, rng.Next(7) is var way && way < 5 ? way : way + 1);
        }

        static Formula Folded(Formula f, string name, Formula now) => f.Shape == Shape.Name && f.Text == name ? now : f with { Of = [.. f.Of.Select(g => Folded(g, name, now))] };
        public static IEnumerable<Formula> All(Formula f) => f.Of.SelectMany(All).Prepend(f);

        /// <summary>Generates a rewritten twin and indicates whether the spec guarantees identical results.</summary>
        public (Case Twin, bool Same, string How) Rewritten(Case c) {
            var parts = All(c.Gives).ToArray();
            for (var tries = 0; tries < 40; tries++) {
                var f = parts[rng.Next(parts.Length)];
                var (a, b) = f.Of.Length == 2 ? (f.Of[0], f.Of[1]) : (f, f);
                if (c.Lets is [var (first, folded)] && rng.Next(8) == 0 && parts.Any(p => p.Shape == Shape.Name && p.Text == first)) {
                    var whole = c with { Lets = [], Gives = Folded(c.Gives, first, folded) };
                    if (Bits(whole.Ranges, [], whole.Gives) <= MostBits) {
                        return (whole, false, "a let folded back");
                    }
                }
                (Formula Now, string How)? made = (rng.Next(9), f.Shape) switch {
                    (0 or 1, Shape.Add or Shape.Mul or Shape.Min or Shape.Max) => (f with { Of = [b, a] }, "two in another order"),
                    (2, Shape.Add) when a.Shape is Shape.Add or Shape.Sub && a.Lanes == f.Lanes => (F(Shape.Add, f.Type, f.Lanes, a.Of[0], F(a.Shape, f.Type, Math.Max(a.Of[1].Lanes, b.Lanes), a.Shape == Shape.Add ? [a.Of[1], b] : [b, a.Of[1]]) with { Shape = a.Shape }), "other parentheses"),
                    (2, Shape.Sub) when a.Shape is Shape.Add or Shape.Sub => (F(a.Shape, f.Type, f.Lanes, a.Of[0], F(a.Shape == Shape.Add ? Shape.Sub : Shape.Add, f.Type, Math.Max(a.Of[1].Lanes, b.Lanes), a.Of[1], b)), "other parentheses"),
                    (4 or 5, Shape.Mul) when a.Shape == Shape.Mul && a.Type == f.Type => (F(Shape.Mul, f.Type, f.Lanes, a.Of[0], F(Shape.Mul, a.Of[1].Type == b.Type ? b.Type : Kind.Fixed64, Math.Max(a.Of[1].Lanes, b.Lanes), a.Of[1], b)), "a product in other parentheses"),
                    (6 or 7, Shape.Mul) when a.Shape is Shape.Add or Shape.Sub && a.Type == f.Type => (F(a.Shape, f.Type, f.Lanes, F(Shape.Mul, f.Type, Math.Max(a.Of[0].Lanes, b.Lanes), a.Of[0], b), F(Shape.Mul, f.Type, Math.Max(a.Of[1].Lanes, b.Lanes), a.Of[1], b)), "a product over a sum"),
                    (3, Shape.Number) when f.Type == Kind.Fixed64 && constants.FirstOrDefault(k => Known(k.Name, k.Text).Worth == f.Worth && k.Name != f.Text) is { Name: { } name } => (f with { Text = name }, "a constant by its name"),
                    (8, Shape.Number) when f.Type == Kind.Fixed64 && f.Text[0] < 'a' && (f.Worth * 65536).D.IsOne && !parts.Any(p => p.Shape == Shape.Div && All(p.Of[1]).Contains(f, ReferenceEqualityComparer.Instance)) => (new(Shape.Name, Kind.Fixed64, 1, [], "c"), "a coefficient by a name"),
                    _ => null,
                };
                if (made is { } m) {
                    var next = c with { Gives = Put(c.Gives, f, m.Now), Lets = m.How == "a coefficient by a name" ? [.. c.Lets, ("c", f)] : c.Lets };
                    if (Bits(next.Ranges, next.Lets, next.Gives) <= MostBits && All(next.Gives).All(g => Guarded(g) && Beside(g) && (m.How is "a constant by its name" or "a coefficient by a name" || g.Shape != Shape.Mul || g.Of.All(HasType)))) {
                        return (next, true, m.How);
                    }
                    continue;
                }
                if (tries > 20 && !ReferenceEquals(f, c.Gives) && f.Type is Kind.Fixed64 or Kind.Unit64 && f.Of.Length > 0 && Enumerable.Range(0, f.Lanes).Any(l => !f.Constant(l))) {
                    var name = $"t{++lets}";
                    return (c with { Lets = [.. c.Lets, (name, f)], Gives = Put(c.Gives, f, new(Shape.Name, f.Type, f.Lanes, [], name)) }, false, "a let");
                }
            }
            return Summed(c, out _) ? (c, true, "itself") : (c with { Way = 5 }, true, "its body in place");
        }
    }

    static Formula Put(Formula f, Formula was, Formula now) => ReferenceEquals(f, was) ? now : f with { Of = [.. f.Of.Select(g => Put(g, was, now))] };

    /// <summary>Estimates peak bit width across the bindings and result from parameter ranges.</summary>
    static int Bits(Span[] ranges, (string Name, Formula Of)[] lets, Formula gives) {
        var high = new Dictionary<string, Exact>(StringComparer.Ordinal);
        foreach (var (n, r) in Names.Zip(ranges)) {
            high[n.Name] = BigInteger.Max(BigInteger.Abs(r.Low), BigInteger.Abs(r.High)) / (n.Type.IsFixed ? FormulaJudge.Steps(n.Type) : 1);
        }
        var most = 0;
        foreach (var (name, f) in lets.Append(("", gives))) {
            var need = FormulaJudge.Need(f, n => high[n]);
            most = Math.Max(most, need.Bits);
            high[name] = need.High;
        }
        return most;
    }

    static string Print(Case c, int i) {
        var t = TypeName(c.Gives.Type, c.Gives.Lanes);
        var wide = Names.Zip(c.Ranges).Select(p => $"{p.First.Name}: {TypeName(p.First.Type, p.First.Lanes)}{p.Second.Text}");
        var flat = Names.Zip(c.Ranges).SelectMany(p => Enumerable.Range(0, p.First.Lanes).Select(l => $"{p.First.Name}{(p.First.Lanes > 1 ? l : "")}: {p.First.Type.Name}{p.Second.Text}"));
        var lets = string.Concat(c.Lets.Select(l => $"let {l.Name}: {TypeName(l.Of.Type, l.Of.Lanes)} = {l.Of.Print()} "));
        var e = c.Gives.Print();
        string Wide(string x) => c.Gives.Lanes == 1 ? x : $"({string.Join(", ", Enumerable.Repeat(x, c.Gives.Lanes))})";
        var (summed, (start, step)) = (Summed(c, out var top), Outward(c.Gives.Type, top));
        var body = lets + c.Way switch {
            _ when summed => $"let more: {t} = {e} var r: {t} = {Wide(start)} for k in 0..3 {{ r += more r {(top ? "+=" : "-=")} {Wide(step)} r {(top ? "-=" : "+=")} {Wide(step)} }} return r",
            1 => $"let r: {t} = {e} return r",
            2 => $"var r: {t} = {e} return r",
            3 when c.Gives is { Type: Kind.Fixed64, Lanes: 1 } => $"let h = Holds(x = {e}) return h.x",
            4 when c.Gives is { Type: Kind.Fixed64, Lanes: 1 } => $"return given(x = {e})",
            _ => $"return {e}",
        };
        string Word(string r) => c.Gives.Type switch {
            Kind.Bool => $"if {r} then 1 else 0", Kind.I64 => r, Kind.Fixed32 => $"raw(fixed64({r}))",
            Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.Fixed64 or Kind.Snorm16 or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Unit64 or Kind.Open or Kind.Ptr => $"raw({r})",
        };
        var lane = c.Gives.Lanes switch { 1 => "r", 2 => "(if lane == 0 then r.x else r.y)", _ => "(if lane == 0 then r.x else if lane == 1 then r.y else r.z)" };
        var first = c.Way == 5 ? $"let v: fixed64x2 = (v0, v1) {lets}let r: {t} = {e}" : $"let r = f{i}({string.Join(", ", Names.Select(n => $"{n.Name} = {(n.Lanes == 1 ? n.Name : "(v0, v1)")}"))})";
        return (c.Way == 5 ? "" : $"fn f{i}({string.Join(", ", wide)}) -> {t} {{ {body} }} ") + $"export fn g{i}({string.Join(", ", flat)}, lane: u32) -> i64 {{ {first} return {Word(lane)} }}";
    }

    /// <summary>The module's first line: what the functions below it name.</summary>
    static string Header((string Name, string Text)[] constants) => $"module Formulas struct Holds {{ x: fixed64 }} fn given(x: fixed64) -> fixed64 {{ return x }} {string.Join(" ", constants.Select(k => $"const {k.Name}: fixed64 = {k.Text}"))} const tilt: unit64 = 0.3 const whole: unit64 = 1 const back: unit64 = -1.5 {Maker.Declared}";

    /// <summary>Emits a line per case and a constant check for lane 0 of each case.</summary>
    static string Source((string Name, string Text)[] constants, IReadOnlyList<Case> cases, IReadOnlyList<BigInteger[]> folded) {
        var text = new StringBuilder(Header(constants) + "\n");
        for (var i = 0; i < cases.Count; i++) {
            text.Append(Print(cases[i], i)).Append('\n');
        }
        for (var i = 0; i < cases.Count; i++) {
            var at = 0;
            var given = Names.SelectMany(n => Enumerable.Range(0, n.Lanes).Select(l => {
                var raw = folded[i][at++];
                return $"{n.Name}{(n.Lanes > 1 ? l : "")} = {n.Type switch { Kind.I32 or Kind.U32 => $"{raw}", Kind.Unit64 => $"unit_from_raw({raw})", Kind.Fixed32 => $"fixed32(from_raw({raw}))", Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U64 or Kind.I64 or Kind.Fixed64 or Kind.Snorm16 or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Open or Kind.Ptr => $"from_raw({raw})" }}";
            }));
            text.Append($"const c{i}: i64 = g{i}({string.Join(", ", given)}, lane = 0) export fn h{i}() -> i64 {{ return c{i} }}\n");
        }
        return text.ToString();
    }

    static (BigInteger[] Right, List<Exact> Turns) Judge(Case c, BigInteger[] args) {
        var (known, at) = (new Dictionary<string, Exact[]>(StringComparer.Ordinal), 0);
        foreach (var n in Names) {
            known[n.Name] = [.. Enumerable.Range(0, n.Lanes).Select(_ => n.Type.IsInt ? args[at++] : (Exact)args[at++] / FormulaJudge.Steps(n.Type))];
        }
        var judge = new FormulaJudge(known);
        BigInteger End(Formula f, int lane) => f.Type.IsFixed ? judge.End(f.Type, judge.Of(f, lane)) : judge.Of(f, lane).N;
        foreach (var (name, f) in c.Lets) {
            known[name] = [.. Enumerable.Range(0, f.Lanes).Select(l => End(f, l) / FormulaJudge.Steps(f.Type))];
        }
        BigInteger[] right = [.. Enumerable.Range(0, c.Gives.Lanes).Select(l => End(c.Gives, l))];
        if (Summed(c, out var top)) {
            var (k, (start, step)) = (c.Gives.Type, Outward(c.Gives.Type, top));
            var (first, past) = (Number(k, start).Worth, top ? Number(k, step).Worth : 0 - Number(k, step).Worth);
            for (var l = 0; l < right.Length; l++) {
                var (more, sum) = (right[l] / FormulaJudge.Steps(k), first);
                for (var turn = 0; turn < 3; turn++) {
                    foreach (var by in new[] { more, past, 0 - past }) sum = judge.End(k, sum + by) / FormulaJudge.Steps(k);
                }
                right[l] = (sum * FormulaJudge.Steps(k)).N;
            }
        }
        return (right, judge.Turns);
    }

    static (BigInteger Low, BigInteger High)[] Ends(Case c) => [.. Names.Zip(c.Ranges).SelectMany(p => Enumerable.Repeat((p.Second.Low, p.Second.High), p.First.Lanes))];
    static HashSet<string?> Said(Case c) => [.. Maker.All(c.Gives).Concat(c.Lets.SelectMany(l => Maker.All(l.Of))).Select(f => f.Text)];
    static BigInteger Within(BigInteger v, (BigInteger Low, BigInteger High) of) => BigInteger.Min(BigInteger.Max(v, of.Low), of.High);

    static BigInteger Any(Random rng, (BigInteger Low, BigInteger High) of) => Within(rng.Next(7) switch {
        0 => of.Low, 1 => of.High, 2 => rng.Next(-3, 4),
        3 => (2 * rng.Next(-20, 20) + 1) * (BigInteger.One << rng.Next(0, 63)),
        4 => of.Low + ((of.High - of.Low) * rng.Next(1 << 30) >> 30),
        _ => new BigInteger(rng.NextInt64(long.MinValue, long.MaxValue)) >> rng.Next(64),
    }, of);

    /// <summary>Samples raw arguments, frequently hitting endpoints or products that land on exact half-step ties.</summary>
    static BigInteger[] Some(Random rng, Case c) {
        var ends = Ends(c);
        BigInteger[] args = [.. ends.Select(e => Any(rng, e))];
        var kind = rng.Next(5);
        if (kind == 0) {
            var high = rng.Next(3);
            return [.. ends.Select(e => high == 0 || high == 1 && rng.Next(2) == 0 ? e.High : e.Low)];
        }
        if (kind < 3) {
            // a * b, u * q, or one of each
            var (i, j, half) = rng.Next(3) switch { 0 => (0, 1, 15), 1 => (5, 6, 61), _ => (rng.Next(2), 5, 61) };
            var zeros = rng.Next(3) switch { 0 => 0, 1 => half, _ => rng.Next(half) };
            BigInteger Odd(int by) => ((2 * rng.Next(-5, 5)) + 1) * (BigInteger.One << by);
            (args[i], args[j]) = (Within(Odd(zeros), ends[i]), Within(Odd(half - zeros), ends[j]));
        }
        return args;
    }

    /// <summary>Tries up to three secant steps toward a boundary, then may shift by one raw step.</summary>
    static BigInteger[] Turning(Random rng, Case c, BigInteger[] args) {
        var ends = Ends(c);
        var said = Said(c);
        int[] moves = [.. Names.SelectMany(n => Enumerable.Repeat(said.Contains(n.Name), n.Lanes)).Index().Where(x => x.Item).Select(x => x.Index)];
        if (moves.Length == 0) {
            return args;
        }
        var (found, which, along) = (args, -1, moves[rng.Next(moves.Length)]);
        for (var round = 0; round < 3; round++) {
            var here = Judge(c, found).Turns;
            if (here.Count == 0) {
                return args;
            }
            which = which < 0 ? rng.Next(here.Count) : which;
            BigInteger[] With(BigInteger by) => [.. found.Select((v, i) => i == along ? Within(v + by, ends[i]) : v)];
            var step = round == 0 ? BigInteger.One << rng.Next(0, 40) : 1;
            var next = With(step);
            if (next[along] == found[along]) {
                next = With(step = -step);
            }
            var there = Judge(c, next).Turns;
            if (which >= here.Count || which >= there.Count || next[along] == found[along]) {
                return found;
            }
            var rise = (there[which] - here[which]) / (next[along] - found[along]);
            if (rise.N.IsZero) {
                along = moves[rng.Next(moves.Length)];
                continue;
            }
            found = With(Exact.Nearest(0 - (here[which] / rise)));
        }
        return [.. found.Select((v, i) => i == along ? Within(v + rng.Next(-1, 2), ends[i]) : v)];
    }

    /// <summary>Checks one function at <paramref name="args"/>, returning the failure category (preserved during shrinking) and detail, or null.</summary>
    static (string Kind, string Words)? Wrong((string, string)[] constants, Case c, BigInteger[] args) {
        FrontLaws.Drawn made;
        try {
            made = FrontLaws.Checked(Source(constants, [c], [args]));
        } catch (Exception e) when (!Schedule.Told(e)) {
            return ("threw", $"the compiler threw {e.GetType().Name}: {e.Message}");
        }
        if (!made.Succeeded) {
            return (made.Diagnostics[0].Code, $"it is refused: {made.Diagnostics[0].Code} {made.Diagnostics[0].Problem}");
        }
        var right = Judge(c, args).Right;
        using var code = new Ran(made, 1);
        for (var lane = 0; lane < right.Length; lane++) {
            if (code.Differs(0, args, lane, right[lane]) is { } words) {
                return ("differs", words);
            }
        }
        return null;
    }

    /// <summary>
    /// Runs the compiled module across native x86-64, constant folding, the interpreter with intermediate range claims,
    /// and the post-inlining PIR interpreter to catch speculative arms that violate a <c>Prove</c>.
    /// </summary>
    sealed class Ran : IDisposable {
        readonly Native native;
        readonly Pir.Interpreter witness;
        readonly Interpreter proved;

        public Ran(FrontLaws.Drawn made, int count) {
            string[] roots = [.. Enumerable.Range(0, count).SelectMany(i => new[] { $"g{i}", $"h{i}" })];
            var run = Compiler.Inliner.Run(made.Pir!, roots);
            native = Native.Load(run, roots);
            proved = new(run, []);
            witness = made.Witness!;
        }

        public string? Differs(int i, BigInteger[] args, int lane, BigInteger right, bool folded = true) {
            var code = native.Call($"g{i}", [.. args.Select(v => (long)v), lane]);
            BigInteger[][] given = [.. args.Select(v => new[] { v }), [lane]];
            string Read(Func<string, BigInteger[][], BigInteger[][]> call) {
                try {
                    return $"{call($"g{i}", given)[0][0]}";
                } catch (Refusal r) {
                    return $"a refusal, {r.Message}";
                } catch (RangeWitness.Underclaim e) {
                    return $"a false claim, {e.Message}";
                }
            }
            var (read, held) = (Read(witness.Call), Read(proved.Call));
            var constant = folded && lane == 0 ? native.Call($"h{i}") : (long)right;
            return code == right && read == $"{right}" && held == read && constant == right ? null
                : $"lane {lane} is {right} by the page; the code gives {code}, the interpreter {read}, and {held} for what the processor runs{(folded && lane == 0 ? $", a constant {constant}" : "")}";
        }

        public void Dispose() {
            native.Dispose();
            proved.Dispose();
        }
    }

    /// <summary>Filters rewrites and shrink candidates by expression shape to retain proof preconditions.</summary>
    static bool Guarded(Formula f) => Asked(f) && f.Shape switch {
        Shape.Root => f.Of[0] is { Shape: Shape.Abs } or { Shape: Shape.Max, Of: [_, { Shape: Shape.Number, Worth.N.Sign: >= 0 }] } || Square(f.Of[0]) || (f.Of[0].Shape == Shape.Add && f.Of[0].Of.All(Square)),
        Shape.Div => f.Of[1] is { Text: "d" or "m" } or { Shape: Shape.Max or Shape.Min, Of: [_, { Shape: Shape.Number, Worth.N.IsZero: false }] } or { Shape: Shape.Add, Of: [{ Shape: Shape.Abs }, { Shape: Shape.Number, Worth.N.IsZero: false }] } or { Shape: Shape.Number, Worth.N.IsZero: false },
        Shape.Floor or Shape.Round => f.Of[0].Shape == Shape.Clamp,
        Shape.Convert => f.Type != Kind.Unit64 || f.Of[0].Shape == Shape.Clamp,
        Shape.Clamp => f.Of[1].Constant(0) && f.Of[2].Constant(0) && f.Of[1].Worth.Compare(f.Of[2].Worth) < 0,
        Shape.Name or Shape.Number or Shape.Add or Shape.Sub or Shape.Neg or Shape.Mul or Shape.Abs or Shape.Min or Shape.Max or Shape.If or Shape.Lanes or Shape.Sum or Shape.FromRaw or Shape.Wrap or Shape.Field or Shape.Raw or Shape.Less or Shape.AtMost or Shape.Same or Shape.Other or Shape.And or Shape.Or or Shape.Not or Shape.All or Shape.Any => true,
    };
    /// <summary>Rejects constant lanes in conditionals and shapes from <c>Root</c> onward, including comparisons.</summary>
    static bool Asked(Formula f) => f.Shape is Shape.All or Shape.Any ? !f.Of.Any(g => Enumerable.Range(0, g.Lanes).Any(g.Constant)) : !(f.Shape is Shape.If or >= Shape.Root && Enumerable.Range(0, f.Lanes).Any(f.Constant));
    static bool Square(Formula f) => f is { Shape: Shape.Mul, Of: [{ Shape: Shape.Name } x, { Shape: Shape.Name } y] } && x.Text == y.Text;

    /// <summary>Shrinks a failing function and its raw arguments while keeping the same failure category.</summary>
    static (Case, BigInteger[], string) Smallest((string, string)[] constants, Case c, BigInteger[] args, (string Kind, string Words) wrong) {
        bool Still(Case next, BigInteger[] at) {
            if (!Maker.All(next.Gives).Concat(next.Lets.SelectMany(l => Maker.All(l.Of))).All(g => Guarded(g) && Maker.Beside(g)) || Wrong(constants, next, at) is not { } w || w.Kind != wrong.Kind) {
                return false;
            }
            (c, args, wrong) = (next, at, w);
            return true;
        }
        IEnumerable<Case> Simpler() {
            for (var i = 0; i < c.Lets.Length; i++) {
                if (!Maker.All(c.Gives).Any(f => f.Shape == Shape.Name && f.Text == c.Lets[i].Name)) {
                    yield return c with { Lets = [.. c.Lets.Where((_, k) => k != i)] };
                }
                foreach (var f in Maker.All(c.Lets[i].Of)) {
                    foreach (var now in Less(f)) {
                        yield return c with { Lets = [.. c.Lets.Select((l, k) => k == i ? (l.Name, Put(l.Of, f, now)) : l)] };
                    }
                }
            }
            foreach (var f in Maker.All(c.Gives)) {
                foreach (var now in Less(f)) {
                    yield return c with { Gives = Put(c.Gives, f, now) };
                }
            }
            if (c.Way != 0) {
                yield return c with { Way = 0 };
            }
            for (var i = 0; i < Names.Length; i++) {
                if (c.Ranges[i].Text.Length > 0 && Names[i].Name is not ("d" or "m")) {
                    yield return c with { Ranges = [.. c.Ranges.Select((r, k) => k != i ? r : new(Ends(Names[i].Type).Low, Ends(Names[i].Type).High, ""))] };
                }
            }
        }
        static IEnumerable<Formula> Less(Formula f) {
            foreach (var g in f.Of) {
                if (g.Type == f.Type && g.Lanes == f.Lanes) {
                    yield return g;
                }
            }
            if (f.Type.IsFixed && f.Lanes == 1 && f.Type != Kind.Fixed32) {
                foreach (var text in new[] { "0", "1", "0.5" }) {
                    if (f.Shape != Shape.Number || f.Text.Length > text.Length) {
                        yield return Number(f.Type, text);
                    }
                }
                if (f.Of.Length > 0) {
                    yield return new(Shape.Name, f.Type, 1, [], f.Type == Kind.Unit64 ? "u" : "a");
                }
            }
        }
        for (var more = true; more;) {
            more = Simpler().Any(next => Still(next, args));
            for (var i = 0; i < args.Length; i++) {
                var of = Ends(c)[i];
                foreach (var v in new[] { 0, 1, args[i] / 65536 * 65536, args[i] / 2, BigInteger.Abs(args[i]) < 9 ? args[i] - args[i].Sign : args[i] }) {
                    if (BigInteger.Abs(Within(v, of)) < BigInteger.Abs(args[i]) && Still(c, [.. args.Select((x, k) => k == i ? Within(v, of) : x)])) {
                        more = true;
                        break;
                    }
                }
            }
        }
        return (c, args, wrong.Words);
    }

    static LawFailure Failure(int seed, int formula, (string Name, string Text)[] constants, Case c, BigInteger[] args, string words) {
        var said = Said(c);
        var at = 0;
        var given = string.Join(", ", Names.SelectMany(n => Enumerable.Range(0, n.Lanes).Select(l => (n.Name, Text: $"{n.Name}{(n.Lanes > 1 ? l : "")} = {args[at++]}"))).Where(x => said.Contains(x.Name)).Select(x => x.Text));
        return new($"seed {seed}, formula {formula}: {words}\n{string.Join(" ", constants.Where(k => said.Contains(k.Name)).Select(k => $"const {k.Name}: fixed64 = {k.Text}"))}\n{Print(c, 0)}\nraw arguments: {given}");
    }

    public static void Formulas() {
        Check(1, 1, 0);
        Check(1, 1, 192);
    }

    /// <summary>Formulas of any width, and formulas of which some part needs more than 192 bits (four machine words).</summary>
    public static void Check(int seed) {
        Check(seed, 40, 0);
        Check(seed, 10, 192);
    }

    static (string Name, string Text)[] Constants(Random rng) => [("half", "0.5"), ("tenth", "0.1"), ("three", "3"), ("least", "0.000015259"), ("any", $"{rng.Next(-40, 40)}.{rng.Next(1, 10000):D4}"), ("one", "1")];

    /// <summary>A module of formulas as this law draws them, one function pair a line below the first, for front/ranges-hold.</summary>
    internal static string[] Lines(Random rng, int least) {
        var constants = Constants(rng);
        var maker = new Maker(rng, constants) { Least = least };
        return [Header(constants), .. Enumerable.Range(0, Pairs).Select(i => Print(maker.Function(), i))];
    }

    /// <summary>Number of original-plus-twin function pairs generated per module.</summary>
    const int Pairs = 25;

    public static void Check(int seed, int modules, int least) {
        var (asked, moved, far, refused, lets) = (0, 0, 0, 0, 0);
        for (var m = 0; m < modules; m++) {
            var rng = new Random((seed * 1009) + m);
            var constants = Constants(rng);
            var maker = new Maker(rng, constants) { Least = least };
            List<Case> cases = [];
            List<(bool Same, string How)> twins = [];
            for (var i = 0; i < Pairs; i++) {
                var c = maker.Function();
                var (twin, same, how) = maker.Rewritten(c);
                cases.AddRange([c, twin]);
                twins.Add((same, how));
            }
            List<BigInteger[]> folded = [.. cases.Select(c => Turning(rng, c, Some(rng, c)))];
            FrontLaws.Drawn made;
            while (true) {
                try {
                    made = FrontLaws.Checked(Source(constants, cases, folded));
                } catch (Exception e) when (!Schedule.Told(e)) {
                    var bad = Enumerable.Range(0, cases.Count).Select(i => (i, Wrong: Wrong(constants, cases[i], folded[i]))).First(x => x.Wrong is not null);
                    var (c, args, words) = Smallest(constants, cases[bad.i], folded[bad.i], bad.Wrong!.Value);
                    throw Failure(seed, (m * 2 * Pairs) + bad.i + 1, constants, c, args, words);
                }
                if (made.Succeeded) {
                    break;
                }
                var first = made.Diagnostics[0];
                var line = first.Source.Position(first.Span.Start).Line - 2;
                line = line >= cases.Count ? line - cases.Count : line;
                if (line < 0 || line >= cases.Count) {
                    throw new LawFailure($"seed {seed}: the compiler refuses its own code: {first}");
                }
                if (first.Code is not ("R016" or "R017")) {
                    var (c, args, words) = Smallest(constants, cases[line], folded[line], (first.Code, first.Problem));
                    throw Failure(seed, (m * 2 * Pairs) + line + 1, constants, c, args, words);
                }
                refused++;
                cases[line] = cases[line] with { Lets = [], Gives = new(Shape.Name, Kind.Fixed64, 1, [], "a") };
                twins[line / 2] = (false, "refused");
            }
            using var ran = new Ran(made, cases.Count);
            for (var i = 0; i < cases.Count; i++) {
                for (var run = 0; run < 12; run++) {
                    var args = run == 0 ? folded[i] : Some(rng, cases[i]);
                    if (run > 4) {
                        args = Turning(rng, cases[i], args);
                    }
                    var right = Judge(cases[i], args).Right;
                    for (var lane = 0; lane < right.Length; lane++) {
                        asked++;
                        if (ran.Differs(i, args, lane, right[lane], run == 0) is { } words) {
                            var (c, at, why) = Smallest(constants, cases[i], args, ("differs", words));
                            throw Failure(seed, (m * 2 * Pairs) + i + 1, constants, c, at, why);
                        }
                    }
                    if (i % 2 == 1 && twins[i / 2] is var (same, how) && how != "refused") {
                        var was = Judge(cases[i - 1], args).Right;
                        Assert.True(!same || was.SequenceEqual(right), $"seed {seed}: spec-preserving rewrite '{how}' changed FormulaJudge result:\n{Print(cases[i - 1], 0)}\n{Print(cases[i], 1)}\n{string.Join(", ", args)}");
                        if (!same) {
                            lets++;
                            moved += was.SequenceEqual(right) ? 0 : 1;
                            far += was.Zip(right, (x, y) => BigInteger.Abs(x - y)).Max() > 1 ? 1 : 0;
                        }
                    }
                }
            }
        }
        Assert.True(least > 0 || refused <= 2 + (Pairs * modules / 10), $"seed {seed}: {refused} of {2 * Pairs * modules} formulas rejected (R016/R017), exceeding the refusal limit");
        Console.WriteLine($"front/formulas: seed {seed}, {asked} checks{(least > 0 ? $" past {least} bits" : "")} matched FormulaJudge; {refused} of {2 * Pairs * modules} rejected (R016/R017); a formula in one piece and in `let`s differ in {moved} of {lets} results ({far} by more than a step)");
    }
}
