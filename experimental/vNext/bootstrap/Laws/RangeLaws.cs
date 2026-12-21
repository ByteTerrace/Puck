using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Arith = Puck.Pir.Arith;
using Mode = Puck.Pir.Mode;
using PType = Puck.Pir.PType;

namespace Puck.Laws;

/// <summary>
/// Checks the range-proof rules in <c>spec/lang.md §5</c> against an independent interval evaluator.
/// </summary>
/// <remarks>
/// With 1, 64 and 128 pieces, require acceptance of model-proved functions and inferred bounds within
/// the model's bounds. More pieces must never widen a tracked range or add diagnostic lines in stress cases.
/// Narrower ranges of a formula's names must never widen its bound (<see cref="Narrowing(int, int)"/>).
/// This checks precision without executing the functions. Generation covers <c>u8</c>, 32- and 64-bit integers
/// and <c>fixed64</c>, excluding vectors, views, while loops and user calls.
/// </remarks>
public static class RangeLaws {
    static readonly int[] Precisions = [1, 64, 128];

    // Independent interval model from spec/lang.md §5.

    /// <summary>Closed interval from <paramref name="Low"/> to <paramref name="High"/>, optionally excluding zero.</summary>
    readonly record struct Ends(Exact Low, Exact High, bool NotZero = false) {
        public bool Empty => Low.Compare(High) > 0;
        public bool NoZero => NotZero || Low.N.Sign > 0 || High.N.Sign < 0;
        public bool Within(Ends of) => Low.Compare(of.Low) >= 0 && High.Compare(of.High) <= 0;
        public static Ends Of(params Exact[] all) => new(all.Aggregate(Lesser), all.Aggregate(Greater));
        public Ends Join(Ends o) => new(Lesser(Low, o.Low), Greater(High, o.High), NoZero && o.NoZero);
        public Ends Meet(Ends o) => new(Greater(Low, o.Low), Lesser(High, o.High), NotZero || o.NotZero);
    }

    static Exact Lesser(Exact a, Exact b) => a.Compare(b) <= 0 ? a : b;
    static Exact Greater(Exact a, Exact b) => a.Compare(b) >= 0 ? a : b;
    static Ends Four(Ends a, Ends b, Func<Exact, Exact, Exact> f) => Ends.Of(f(a.Low, b.Low), f(a.Low, b.High), f(a.High, b.Low), f(a.High, b.High));
    static BigInteger Ones(Exact v) => (BigInteger.One << (int)v.N.GetBitLength()) - 1;
    static Exact Toward0(Exact x) => x.N.Sign < 0 ? -Exact.Floor(0 - x) : Exact.Floor(x);
    static Exact Most(Ends a) => Greater(a.Low.Abs, a.High.Abs);

    static Ends By(string op, Ends a, Ends b) => op switch {
        "+" => new(a.Low + b.Low, a.High + b.High),
        "-" => new(a.Low - b.High, a.High - b.Low),
        "*" => Four(a, b, (x, y) => x * y) with { NotZero = a.NoZero && b.NoZero },
        "min" => new(Lesser(a.Low, b.Low), Lesser(a.High, b.High)),
        "max" => new(Greater(a.Low, b.Low), Greater(a.High, b.High)),
        "/" when b.Low.N.Sign > 0 || b.High.N.Sign < 0 => Four(a, b, (x, y) => Toward0(x / y)),
        "/" => new(a.Low.N.Sign >= 0 && b.Low.N.Sign >= 0 ? 0 : 0 - Most(a), Most(a)),
        "%" => Most(b) - 1 is var m ? new(Lesser(0, Greater(0 - m, a.Low)), Greater(0, Lesser(m, a.High))) : default,
        "&" => new(0, a.Low.N.Sign < 0 ? b.High : b.Low.N.Sign < 0 ? a.High : Lesser(a.High, b.High)),
        "|" or "^" => new(0, Ones(Greater(a.High, b.High))),
        ">>" => Four(a, b, (x, n) => Exact.Floor(x / (BigInteger.One << (int)n.N))),
        _ => Four(a, b, (x, n) => x * (BigInteger.One << (int)n.N)),
    };

    static Ends Absolute(Ends a) => new(a.Low.N.Sign > 0 ? a.Low : a.High.N.Sign < 0 ? 0 - a.High : 0, Most(a));

    /// <summary>Rounds fixed64 endpoints to nearest (ties to even) and saturates. Leaves integer intervals unchanged.</summary>
    static Ends Kept(string type, Ends a) {
        if (type != "fixed64") return a;
        Exact Step(Exact x) => FormulaJudge.Held(Kind.Fixed64, Exact.Nearest(x * 65536)) / (Exact)65536;
        return new(Step(a.Low), Step(a.High), a.NotZero && a.Low.D <= 65536 && a.High.D <= 65536);
    }

    static Ends All(string type) => type == "fixed64" ? Kept(type, new(-(BigInteger.One << 64), BigInteger.One << 64)) : new(Int.MinOf(Kinds.Named(type)!.Value), Int.MaxOf(Kinds.Named(type)!.Value));
    static Exact One(string type) => type == "fixed64" ? new Exact(1, 65536) : 1;

    /// <summary>Narrows <paramref name="a"/> using the comparison <paramref name="op"/> against <paramref name="b"/>.</summary>
    static Ends Narrowed(string type, Ends a, string op, Ends b) {
        var one = One(type);
        // Align comparison bound to representable steps.
        Exact Down(Exact x) => Exact.Floor(x / one) * one;
        Exact Up(Exact x) => 0 - Down(0 - x);
        return op switch {
            "<" => a.Meet(new(a.Low, Up(b.High) - one)), "<=" => a.Meet(new(a.Low, Down(b.High))),
            ">" => a.Meet(new(Down(b.Low) + one, a.High)), ">=" => a.Meet(new(Up(b.Low), a.High)),
            "==" => a.Meet(b),
            _ when b.Low.Compare(b.High) != 0 => a,
            _ => b.Low.Compare(a.Low) == 0 ? a with { Low = a.Low + one } : b.Low.Compare(a.High) == 0 ? a with { High = a.High - one } : b.Low.N.IsZero ? a with { NotZero = true } : a,
        };
    }

    // ---- the functions

    sealed record Known(string Name, string Type, Ends Ends, bool Changes = false);
    /// <summary>Expression source text, type, spec-proved range, and binding name if it is a variable.</summary>
    sealed record Code(string Text, string Type, Ends Ends, string? Name = null);
    sealed record Truth(string Text, Code? A, string Op, Code? B, Truth? Left = null, Truth? Right = null);

    /// <param name="asks">Whether the last statement may declare a range tighter than the spec model proves.</param>
    sealed class Maker(Random rng, bool asks) {
        static readonly string[] Whole = ["u8", "i32", "u32", "i64", "u64"], Types = [.. Whole, "fixed64", "fixed64", "fixed64", "fixed64"];
        static readonly Dictionary<string, string> Not = new() { ["<"] = ">=", ["<="] = ">", [">"] = "<=", [">="] = "<", ["=="] = "!=", ["!="] = "==" };
        static readonly Dictionary<string, string> Turned = new() { ["<"] = ">", ["<="] = ">=", [">"] = "<", [">="] = "<=", ["=="] = "==", ["!="] = "!=" };

        readonly StringBuilder text = new();
        List<Known> scope = [];
        int names, depth;
        public Dictionary<string, (string Type, Ends Ends)> Lets { get; } = [];
        public string Text => text.ToString();

        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        void Line(string s) => text.Append(' ', 2 * depth).Append(s).Append('\n');
        string New(string of) => $"{of}{names++}";

        static string Promise(string type, Ends of) => All(type).Within(of) ? type : $"{type} in {Said(type, of.Low)}..={Said(type, of.High)}";

        Code Number(string type) {
            if (type == "fixed64") {
                var (t, n, d) = Any(("0.5", 1, 2), ("1", 1, 1), ("2", 2, 1), ("3", 3, 1), ("0.1", 1, 10), ("1.5", 3, 2), ("0.25", 1, 4), ("6", 6, 1), ("10", 10, 1));
                return new(t, type, Ends.Of(new Exact(n, d)));
            }
            var v = Any(1, 2, 3, 7, 10, 15, 64, 100, 255);
            return new($"{v}", type, Ends.Of(v));
        }

        Code Named(string type) {
            // Bias toward the most recently bound variable so range chains deepen.
            var of = scope.Where(k => k.Type == type).ToArray();
            return (rng.Next(3) == 0 ? of[^1] : Any(of)) is var k ? new(k.Name, type, k.Ends, k.Name) : null!;
        }

        static Code Two(string op, Code a, Code b) => new(op is "min" or "max" ? $"{op}({a.Text}, {b.Text})" : $"({a.Text} {op} {b.Text})", a.Type, By(op, a.Ends, b.Ends));

        public Code Value(string type, int size) => size <= 1 ? Named(type) : type == "fixed64" ? Fixed(size) : Count(type, size);

        Code Count(string type, int size) {
            var all = All(type);
            var a = Value(type, size / 2);
            var b = rng.Next(3) == 0 ? Number(type) : Value(type, size - (size / 2));
            // Wrap or saturate potentially overflowing integer results to keep the program valid.
            Code Fits(Code c) => c.Ends.Within(all) ? c : rng.Next(2) == 0 ? c with { Text = $"wrap{c.Text}", Ends = all } : c with { Text = $"sat{c.Text}", Ends = new(Greater(all.Low, Lesser(c.Ends.Low, all.High)), Lesser(all.High, Greater(c.Ends.High, all.Low))) };
            Code Divisor(Code c) => c.Ends.NoZero && (all.Low.N.IsZero || a.Ends.Low.Compare(all.Low) > 0 || c.Ends.Low.N.Sign > 0) ? c : Two("max", c, new("1", type, Ends.Of(1)));
            switch (rng.Next(14)) {
                case 0 or 1: return Fits(Two("+", a, b));
                case 2 or 3: return Fits(Two("-", a, b));
                case 4: return Fits(Two("*", a, b));
                case 5: var n = Named(type); return Fits(new($"({n.Text} * {n.Text})", type, By("*", n.Ends, n.Ends) is var square && square.Low.N.Sign < 0 ? square with { Low = 0 } : square));
                case 6: return Two("/", a, Divisor(b));
                case 7: return Two("%", a, Divisor(b));
                case 8: return a.Ends.Low.N.Sign >= 0 || b.Ends.Low.N.Sign >= 0 ? Two("&", a, b) : a;
                case 9: return a.Ends.Low.N.Sign >= 0 && b.Ends.Low.N.Sign >= 0 ? Two(Any("|", "^"), a, b) : b.Name is null ? a : b;
                case 10: {
                    var by = rng.Next(1, 8);
                    var shifted = Two(Any("<<", ">>"), a, new($"{by}", type, Ends.Of(by)));
                    return shifted.Text.Contains("<<") && !shifted.Ends.Within(all) ? shifted with { Ends = all } : shifted;
                }
                case 11: return Two(Any("min", "max"), a, b);
                case 12: {
                    var from = Value(Any([.. Whole, "fixed64"]), size / 2);
                    if (from.Type == type) return from;
                    if (from.Type != "fixed64") return Fits(new($"({type}({from.Text}))", type, from.Ends));
                    var held = Clamped(from);
                    var how = Any("floor", "round");
                    Exact To(Exact x) => how == "floor" ? Exact.Floor(x) : Exact.Nearest(x);
                    return held.Ends.Low.N.Sign < 0 && all.Low.N.IsZero ? a : type == "u8" ? a : new($"{type}({how}({held.Text}))", type, new(To(held.Ends.Low), To(held.Ends.High)));
                }
                default: return size < 4 ? Clamped(a) : Choice(type, size);
            }
        }

        Code Clamped(Code x) {
            var (low, high) = (rng.Next(2), rng.Next(2, 200));
            return new($"clamp({x.Text}, {low}, {high})", x.Type, By("min", By("max", x.Ends, Ends.Of(low)), Ends.Of(high)));
        }

        Code Choice(string type, int size) {
            var asked = Asked(size / 2);
            var here = scope;
            var (then, other) = (After(here, asked, true), After(here, asked, false));
            if (!Comes(then) || !Comes(other)) return Named(type);
            scope = then;
            var a = Value(type, size / 3);
            scope = other;
            var b = Value(type, size / 3);
            scope = here;
            return new($"(if {asked.Text} then {a.Text} else {b.Text})", type, a.Ends.Join(b.Ends));
        }

        // Build exact fixed64 formulas without intermediate rounding; repeat names so tighter provers can win.
        Code Fixed(int size) {
            var a = Value("fixed64", size / 2);
            var b = rng.Next(3) == 0 ? Number("fixed64") : Value("fixed64", size - (size / 2));
            if (rng.Next(3) == 0) return Alone(Named("fixed64"), rng.Next(2, 5));
            switch (rng.Next(13)) {
                case 0 or 1: return Two("+", a, b);
                case 2 or 3: return rng.Next(4) == 0 && b.Name is null ? Two("-", b, a) : Two("-", a, b);
                case 4 or 5 or 6: return Wide(a, b) ? a : Two("*", a, b);
                case 7: return Wide(a, a) ? a : By("*", a.Ends, a.Ends) is var by ? new($"({a.Text} * {a.Text})", a.Type, by.Low.N.Sign < 0 && !a.Text.Contains("if ") && !a.Text.Contains('/') ? by with { Low = 0 } : by) : null!;
                case 8: return Two(Any("min", "max"), a, b);
                case 9: return new($"abs({a.Text})", a.Type, Absolute(a.Ends));
                case 11: {
                    var d = Named("fixed64");
                    if (!d.Ends.NoZero) return Two("/", a, new("8", a.Type, Ends.Of(8))) with { Ends = Four(a.Ends, Ends.Of(8), (x, y) => x / y) };
                    var across = d.Ends.Low.N.Sign < 0 && d.Ends.High.N.Sign > 0;
                    return new($"({a.Text} / {d.Text})", a.Type, across ? All(a.Type) : Kept(a.Type, Four(a.Ends, d.Ends, (x, y) => x / y)));
                }
                case 10: {
                    // a + (b - a) * t
                    var (x, y, t) = (Named("fixed64"), Named("fixed64"), Named("fixed64"));
                    if (!t.Ends.Within(new(0, 1))) t = new($"clamp({t.Text}, 0, 1)", t.Type, t.Ends.Meet(new(0, 1)) is { Empty: false } held ? held : new(0, 1));
                    return new($"({x.Text} + ({y.Text} - {x.Text}) * {t.Text})", x.Type, x.Ends.Join(y.Ends));
                }
                default: return size < 4 ? Clamped(a) : Choice("fixed64", size);
            }
        }

        // Reuse one variable repeatedly to exercise correlation-aware range inference.
        Code Alone(Code x, int times) {
            var of = x;
            for (var i = 0; i < times; i++) {
                var part = rng.Next(3) switch { 0 => x, 1 => Two("-", Number("fixed64"), x), _ => Two(Any("min", "max", "*"), x, Number("fixed64")) };
                of = rng.Next(2) == 0 && !Wide(of, part) ? Two("*", of, part) : Two(Any("+", "-", "min", "max"), of, part);
            }
            return of;
        }

        // Use text length and magnitude to avoid products likely to exceed the 192-bit limit.
        static bool Wide(Code a, Code b) => a.Text.Length + b.Text.Length > 60 || (Most(a.Ends) * Most(b.Ends)).Compare(BigInteger.One << 40) > 0;

        Truth Asked(int size) {
            if (size > 3 && rng.Next(3) == 0) {
                var (l, r, and) = (Asked(size / 2), Asked(size / 2), rng.Next(2) == 0);
                return new($"(({l.Text}) {(and ? "and" : "or")} ({r.Text}))", null, and ? "and" : "or", null, l, r);
            }
            if (size > 3 && rng.Next(5) == 0) return Asked(size / 2) is var of ? new($"(not ({of.Text}))", null, "not", null, of) : null!;
            var type = Any(Types);
            var (a, op) = (Named(type), Any("<", "<=", ">", ">=", "==", "!="));
            // Place comparison constants near an endpoint so tighter provers can rule out branches.
            var near = rng.Next(2) == 0 ? a.Ends.High : a.Ends.Low;
            var moved = near + ((a.Ends.High - a.Ends.Low) * new Exact(rng.Next(-8, 9), 64));
            // Nine decimal places represent multiples of 1/512 exactly.
            var at = type == "fixed64" ? Exact.Nearest(moved * 512) / (Exact)512 : Exact.Nearest(moved);
            var b = rng.Next(2) == 0 || !Ends.Of(at).Within(All(type)) ? op is "==" or "!=" || rng.Next(2) == 0 ? Named(type) : Value(type, size / 2) : new(Said(type, at), type, Ends.Of(at));
            return rng.Next(4) == 0 && b.Name is not null ? new($"{b.Text} {Turned[op]} {a.Text}", a, op, b) : new($"{a.Text} {op} {b.Text}", a, op, b);
        }

        /// <summary>Returns the bindings narrowed by <paramref name="t"/> evaluating to <paramref name="holds"/>.</summary>
        static List<Known> After(List<Known> here, Truth t, bool holds) {
            if (t.Op == "not") return After(here, t.Left!, !holds);
            if (t.A is null) return t.Op == "and" == holds ? After(After(here, t.Left!, holds), t.Right!, holds) : here;
            var op = holds ? t.Op : Not[t.Op];
            var (a, b) = (t.A, t.B!);
            if (a.Name == b.Name) return here;
            return [.. here.Select(k => k.Name == a.Name ? k with { Ends = Narrowed(k.Type, k.Ends, op, b.Ends) } : k.Name == b.Name ? k with { Ends = Narrowed(k.Type, k.Ends, Turned[op], a.Ends) } : k)];
        }

        static bool Comes(List<Known> here) => here.All(k => !k.Ends.Empty);

        void Let(bool last) {
            var type = Any(Types);
            var v = Value(type, rng.Next(2, 10));
            var ends = Kept(type, v.Ends);
            if (last && asks) {
                Ask(v, ends);
                return;
            }
            // Sometimes use a proved range for an array index, divisor or square root.
            if (type != "fixed64" && ends.Low.N.Sign >= 0 && ends.High.Compare(255) <= 0 && rng.Next(2) == 0) {
                Line($"let {New("e")} = {(ends.High.Compare(15) <= 0 ? "few" : "row")}[{v.Text}]");
            }
            if (type != "fixed64" && ends.NoZero && rng.Next(3) == 0) Line($"let {New("e")} = 100 / {v.Text}");
            if (type == "fixed64" && v.Ends.Low.N.Sign >= 0 && rng.Next(3) == 0) Line($"let {New("e")}: fixed64 = sqrt({v.Text})");
            var name = New("l");
            Line($"let {name}: {(rng.Next(2) == 0 ? type : Promise(type, ends))} = {v.Text}");
            Lets.Add(name, (type, ends));
            scope.Add(new(name, type, ends));
        }

        /// <summary>Emits range declarations for bindings narrowed by the model. Bounds cannot express a hole at zero.</summary>
        void Learned(List<Known> before) {
            foreach (var (was, now) in before.Zip(scope).ToArray()) {
                if (was.Ends == now.Ends) continue;
                var (name, ends) = (New("l"), now.Ends);
                Line($"let {name}: {Promise(now.Type, ends)} = {now.Name}");
                Lets.Add(name, (now.Type, ends));
                scope.Add(new(name, now.Type, ends));
            }
        }

        // Stress obligations may exceed what the model can prove.
        void Ask(Code v, Ends ends) {
            var all = All(v.Type);
            var whole = v.Type != "fixed64";
            Exact Part(int n) => new(n, Any(8, 16, 64));
            switch (rng.Next(7)) {
                case 6: {
                    // Tighter bounds may show that the loop is empty or that it exceeds its iteration limit.
                    var (first, end, i) = (Alone(Named("fixed64"), 2), Alone(Named("fixed64"), 2), New("i"));
                    string Near(Code c) => $"round(clamp({c.Text}, {rng.Next(-8, 0)}, {rng.Next(0, 9)}))";
                    Line($"for {i}: i64 in {Near(first)}..{Near(end)} bound {rng.Next(1, 9)} {{ let {New("e")} = few[{i} + 8] }}");
                    break;
                }
                case 0 when whole && ends.Low.N.Sign >= 0: Line($"let {New("e")} = {Any("few", "row")}[{v.Text}]"); break;
                case 1 when whole: Line($"let {New("e")} = {Any("100 /", "100 %")} {v.Text}"); break;
                case 2 when whole: Line($"let {New("e")}: {v.Type} = {v.Text} {Any("+", "-", "*")} {Value(v.Type, 2).Text}"); break;
                case 3 when !whole: Line($"let {New("e")}: fixed64 = {v.Text} * {string.Join(" * ", Enumerable.Repeat(Named("fixed64").Text, rng.Next(1, 9)))}"); break;
                case 2 when !whole: Line($"let {New("e")}: fixed64 = {Named("fixed64").Text} / {v.Text}"); break;
                case 4 when !whole: Line($"let {New("e")}: fixed64 = sqrt({v.Text} + {Number("fixed64").Text})"); break;
                default: {
                    var wide = ends.High - ends.Low;
                    var tighter = Kept(v.Type, new(Exact.Floor((ends.Low + (wide * Part(rng.Next(0, 6)))) / One(v.Type)) * One(v.Type), Exact.Floor((ends.High - (wide * Part(rng.Next(0, 6)))) / One(v.Type)) * One(v.Type)));
                    Line($"let {New("l")}: {Promise(v.Type, tighter.Empty ? ends : tighter)} = {v.Text}");
                    break;
                }
            }
        }

        void Statement(bool last) {
            var here = scope;
            switch (depth < 3 && !last ? rng.Next(9) : 8) {
                case 0 or 1 or 2: {
                    var asked = Asked(rng.Next(2, 8));
                    var (then, other) = (After(here, asked, true), After(here, asked, false));
                    if (!Comes(then) || !Comes(other)) goto default;
                    Line($"if {asked.Text} {{");
                    var leaves = rng.Next(2) == 0;
                    scope = [.. then];
                    Learned(here);
                    Inside(scope, rng.Next(1, 4), leaves);
                    Line("}");
                    // Exiting branches preserve narrowed bindings in the fall-through; otherwise reset mutable variables.
                    if (leaves) {
                        scope = other;
                        Learned(here);
                        break;
                    }
                    scope = Forgotten(here, here.Where(k => k.Changes).Select(k => k.Name));
                    break;
                }
                case 3: {
                    var (a, b, i) = (Value("i32", 2), Value("i32", 2), New("i"));
                    var ends = new Ends(a.Ends.Low, b.Ends.High - 1);
                    if (ends.Empty) goto default;
                    Line($"for {i}: i32 in {a.Text}..{b.Text} bound 4294967295 {{");
                    Inside([.. Forgotten(here, here.Select(k => k.Name)), new(i, "i32", ends)], rng.Next(1, 4), false);
                    Line("}");
                    scope = Forgotten(here, here.Select(k => k.Name));
                    break;
                }
                case 4: {
                    if (here.Where(k => k.Changes).ToArray() is not { Length: > 0 } of) goto default;
                    var k = Any(of);
                    var v = Value(k.Type, rng.Next(2, 6));
                    Line($"{k.Name} = {v.Text}");
                    scope = [.. here.Select(o => o.Name == k.Name ? k with { Ends = Kept(k.Type, v.Ends) } : o)];
                    break;
                }
                default: Let(last); break;
            }
        }

        static List<Known> Forgotten(List<Known> here, IEnumerable<string> names) => [.. here.Select(k => k.Changes && names.Contains(k.Name) ? k with { Ends = All(k.Type) } : k)];

        void Inside(List<Known> with, int count, bool leaves) {
            scope = with;
            depth++;
            for (var i = 0; i < count; i++) Statement(false);
            if (leaves) Line("return");
            depth--;
        }

        public void Function(string name) {
            scope = [];
            var parameters = new List<string>();
            foreach (var type in (string[])["u8", "i32", "i32", "u32", "i64", "u64", "fixed64", "fixed64", "fixed64", "fixed64"]) {
                var (low, high) = type == "fixed64" ? Any((0, 1), (0, 1), (-1, 1), (0, 10), (-300, 300), (1, 2)) : type[0] == 'i' ? Any((0, 7), (-5, 5), (-1000, 1000), (-9, -2), (1, 100)) : Any((0, 7), (1, 9), (0, 200), (3, 15));
                var ends = rng.Next(8) == 0 ? All(type) : new(low, high);
                var p = New("p");
                parameters.Add($"{p}: {Promise(type, ends)}");
                scope.Add(new(p, type, ends));
            }
            text.Append($"fn {name}({string.Join(", ", parameters)}) {{\n");
            depth = 1;
            foreach (var type in (string[])["i32", "fixed64"]) {
                var v = New("v");
                var from = Named(type);
                Line($"var {v}: {type} = {from.Text}");
                scope.Add(new(v, type, from.Ends, true));
            }
            var lines = rng.Next(2, 6);
            for (var i = 0; i < lines; i++) Statement(i == lines - 1);
            text.Append("}\n");
        }
    }

    /// <summary>A module of functions as this law draws them, for front/ranges-hold: guards, loops and assignments, or one formula a line whose names have ranges.</summary>
    internal static string[] Lines(Random rng, bool formulas) {
        if (formulas) {
            return ["module Ranges", .. Enumerable.Range(0, 25).Select(i => Drawn(rng) is var n ? $"fn n{i}({Takes(n.Narrow)}) {{ let l: fixed64 = {n.Of.Print()} }}" : "")];
        }
        var maker = new Maker(rng, false);
        for (var i = 0; i < 12; i++) maker.Function($"f{i}");
        return [Tables + maker.Text];
    }
    static string Takes((BigInteger Low, BigInteger High)[] ranges) => string.Join(", ", ranges.Select((r, i) => $"v{i}: fixed64 in {Spelled(r.Low)}..={Spelled(r.High)}"));

    // ---- the law

    static readonly string Tables = $"module Ranges\nconst few: [i32; 16] = [{string.Join(", ", Enumerable.Range(0, 16))}]\nconst row: [i32; 256] = [{string.Join(", ", Enumerable.Range(0, 256))}]\n";

    static Compiled Checked(int pieces, string source) => new Session { Pieces = pieces }.Check([new Source("Ranges.puck", source)]);
    static string Show(Compiled c, string source) => string.Join('\n', c.Diagnostics.Take(3)) + "\n" + source;

    /// <summary>Returns the inferred range of the initializer of each <c>l*</c> binding.</summary>
    static Dictionary<string, Compiler.Range> Proved(Compiled c) {
        var found = new Dictionary<string, Compiler.Range>(StringComparer.Ordinal);
        void In(IEnumerable<Statement> of) {
            foreach (var s in of) {
                switch (s) {
                    case Store t when t.Place.Root.Name[0] == 'l': found[t.Place.Root.Name] = t.Value.Range; break;
                    case Branch b: In(b.Then); In(b.Else); break;
                    case Count n: In(n.Body); break;
                }
            }
        }
        foreach (var f in c.Modules["Ranges"].Symbol!.Functions) In(f.Body);
        return found;
    }

    /// <summary>Operations that <see cref="Compiler.Range.Arith"/> bounds. It says nothing of a rotation.</summary>
    static readonly Arith[] Bounded = [.. Enum.GetValues<Arith>().Where(op => op is not (Arith.Rotl or Arith.Rotr))];

    /// <summary>Returns the exact result of <paramref name="op"/> on two 8-bit values, or <see langword="null"/> where it has none.</summary>
    static long? Exactly(Arith op, long a, long b) => op switch {
        Arith.Add => a + b, Arith.Sub => a - b, Arith.Mul => a * b,
        Arith.Div => b == 0 ? null : a / b, Arith.Rem => b == 0 ? null : a % b,
        Arith.Min => Math.Min(a, b), Arith.Max => Math.Max(a, b),
        Arith.And => a & b, Arith.Or => a | b, Arith.Xor => a ^ b,
        Arith.Shl => b is < 0 or > 7 ? null : a << (int)b, Arith.Shr => b is < 0 or > 7 ? null : a >> (int)b,
        Arith.Rotl or Arith.Rotr => throw new ArgumentOutOfRangeException(nameof(op), op, "a rotation is not one of the bounded operations"),
    };

    /// <summary>Returns what the interpreter gives for a left shift, or <see langword="null"/> if it refuses the result (<c>FIX06</c>).</summary>
    static BigInteger? Shifted(Kind kind, Mode mode, long a, long b) {
        var (x, n, r) = (new Pir.Value("a", PType.Of(kind)), new Pir.Value("n", PType.Of(kind)), new Pir.Value("r", PType.Of(kind)));
        try {
            return Pir.Interpreter.Evaluate(new Pir.Binary(r, Arith.Shl, mode, x, n), v => [v == x ? a : b])[0][0];
        } catch (Refusal refused) when (refused.Code == "FIX06") {
            return null;
        }
    }

    public static void Arithmetic() => Arithmetic(1);

    /// <summary>
    /// Puts each operation to every pair of <c>i8</c> and of <c>u8</c> values. The exact result lies in the range that the two values alone
    /// give, and in the range of wider ends drawn around them. A left shift is run in both modes. <c>Proved</c> gives the exact result or is
    /// refused where it does not fit. <c>Wrap</c> gives a result in the range if the whole range fits.
    /// </summary>
    public static void Arithmetic(int seed) {
        var held = 0L;
        foreach (var kind in new[] { Kind.I8, Kind.U8 }) {
            var (least, most) = ((int)Int.MinOf(kind), (int)Int.MaxOf(kind));
            Parallel.For(least, most + 1, a => {
                var (rng, count) = (new Random((seed * 1021) + a), 0L);
                Compiler.Range Around(int v) {
                    int Far() => rng.Next(3) switch { 0 => rng.Next(3), 1 => rng.Next(20), _ => rng.Next(256) };
                    return new(Math.Max(least, v - Far()), Math.Min(most, v + Far()), v != 0 && rng.Next(4) == 0);
                }
                var one = Compiler.Range.Exactly(a);
                for (var b = least; b <= most; b++) {
                    var (other, near, beside) = (Compiler.Range.Exactly(b), Around(a), Around(b));
                    foreach (var op in Bounded) {
                        if (Exactly(op, a, b) is not { } exact) continue;
                        for (var wide = 0; wide < 2; wide++) {
                            var (p, q) = wide == 0 ? (one, other) : (near, beside);
                            var r = Compiler.Range.Arith(op, p, q);
                            if (r.Low > exact || exact > r.High || exact == 0 && r.ExcludesZero) {
                                throw new LawFailure($"{op} of {a} and {b} in {kind.Name} is {exact}, outside {Ends(r)} for {Ends(p)} and {Ends(q)}");
                            }
                            if (op == Arith.Shl) {
                                var (fits, proved, kept) = (least <= exact && exact <= most, Shifted(kind, Mode.Proved, a, b), Shifted(kind, Mode.Wrap, a, b)!.Value);
                                if (proved != (fits ? exact : null) || (r.Within(Compiler.Range.Of(PType.Of(kind))) || fits) && kept != exact) {
                                    throw new LawFailure($"{a} << {b} in {kind.Name} is {exact} in {Ends(r)}; `shl` gives {(proved is { } v ? $"{v}" : "a refusal")} and `shl.wrap` {kept}");
                                }
                            }
                            count++;
                        }
                    }
                }
                Interlocked.Add(ref held, count);
            });
        }
        Console.WriteLine($"front/range-arith: {Bounded.Length} operations, {held} results in their ranges (seed {seed})");
        static string Ends(Compiler.Range r) => $"{r.Low}..={r.High}{(r.NotZero ? " without 0" : "")}";
    }

    // ---- knowing a name better

    /// <summary>A formula over fixed64 names <c>v0</c>, <c>v1</c>, …, each with a wide range and a narrower range inside it, both in raw steps.</summary>
    sealed record Ranged(Formula Of, (BigInteger Low, BigInteger High)[] Wide, (BigInteger Low, BigInteger High)[] Narrow);

    static Formula V(int i) => new(Shape.Name, Kind.Fixed64, 1, [], $"v{i}");
    static Formula C(string text) {
        var parts = text.TrimStart('-').Split('.');
        var n = BigInteger.Parse(string.Concat(parts), CultureInfo.InvariantCulture);
        return new(Shape.Number, Kind.Fixed64, 1, [], text, new Exact(text[0] == '-' ? -n : n, BigInteger.Pow(10, parts.Length == 1 ? 0 : parts[1].Length)));
    }
    static Formula F(Shape shape, params Formula[] of) => new(shape, shape is Shape.Less or Shape.AtMost ? Kind.Bool : Kind.Fixed64, 1, of);
    static BigInteger Steps(string text) => FormulaJudge.Held(Kind.Fixed64, Exact.Nearest(C(text).Worth * 65536));
    static string Spelled(BigInteger steps) => Said("fixed64", new Exact(steps, 65536));
    // Nine decimal places distinguish adjacent 2^-16 steps and round back to the same step.
    static string Said(string type, Exact x) {
        if (type != "fixed64") return $"{x.N}";
        var n = Exact.Nearest(x.Abs * 1_000_000_000);
        return $"{(x.N.Sign < 0 ? "-" : "")}{n / 1_000_000_000}.{n % 1_000_000_000:D9}".TrimEnd('0').TrimEnd('.');
    }

    /// <summary>
    /// The judge's case: <c>-min(1, v0²) - 1.5·v1</c>. Over the wide ranges its bound is 2..=4.5. Over the narrower ranges <c>min(1, v0*v0)</c>
    /// folds to <c>v0*v0</c>, whose Bernstein bound on a box of two names reached 4.68.
    /// </summary>
    static Ranged Folded() {
        var (v0, v1) = (V(0), V(1));
        var of = F(Shape.Sub, F(Shape.Sub, F(Shape.Add, C("-3"), v0), F(Shape.Min, C("1"), F(Shape.Mul, v0, v0))),
            F(Shape.Sub, F(Shape.Min, F(Shape.Div, v1, C("2")), F(Shape.Mul, v1, v1)), F(Shape.Sub, F(Shape.Max, C("-1.5"), C("3")), F(Shape.Add, v1, v0))));
        return new(of, [(Steps("-1.125"), Steps("1")), (Steps("-3"), Steps("-2"))], [(Steps("-0.544"), Steps("0.98")), (Steps("-2.766"), Steps("-2.518"))]);
    }

    /// <summary>Draws a formula of + - * / min max abs and choices over <paramref name="names"/> names.</summary>
    static Formula Drawn(Random rng, int names, int size, ref int products) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        Formula Leaf() => rng.Next(10) < 7 ? V(rng.Next(names)) : C(Any("1", "2", "3", "-3", "0.5", "1.5", "-1.5", "0.25", "-1", "0"));
        if (size <= 1) return Leaf();
        var left = 1 + rng.Next(size - 1);
        switch (rng.Next(products < 3 ? 11 : 9)) {
            case 0 or 1: return F(Shape.Add, Drawn(rng, names, left, ref products), Drawn(rng, names, size - left, ref products));
            case 2 or 3: return F(Shape.Sub, Drawn(rng, names, left, ref products), Drawn(rng, names, size - left, ref products));
            case 4 or 5: {
                // A limit that is a number folds away where the ranges prove the other side never crosses it.
                var (a, b) = (Drawn(rng, names, left, ref products), rng.Next(2) == 0 ? C(Any("1", "2", "0.5", "-0.5", "4", "-1")) : Drawn(rng, names, size - left, ref products));
                return F(rng.Next(2) == 0 ? Shape.Min : Shape.Max, rng.Next(2) == 0 ? a : b, rng.Next(2) == 0 ? b : a) is var m && m.Of[0] == m.Of[1] ? F(m.Shape, a, b) : m;
            }
            case 6: return F(rng.Next(2) == 0 ? Shape.Abs : Shape.Neg, Drawn(rng, names, size - 1, ref products));
            case 7: {
                var truth = F(rng.Next(2) == 0 ? Shape.Less : Shape.AtMost, V(rng.Next(names)), rng.Next(2) == 0 ? V(rng.Next(names)) : C(Any("0", "0.5", "-1", "1.5")));
                var then = Drawn(rng, names, Math.Max(1, (size - 1) / 2), ref products);
                return F(Shape.If, truth, then, Drawn(rng, names, Math.Max(1, size - 1 - ((size - 1) / 2)), ref products));
            }
            case 8: return F(Shape.Div, Drawn(rng, names, size - 1, ref products), C(Any("2", "4", "3", "0.5")));
            default: {
                products++;
                // A square of one part is never below zero, and its Bernstein bound on a box is loose.
                var a = Drawn(rng, names, left, ref products);
                return F(Shape.Mul, a, rng.Next(3) == 0 ? a : Drawn(rng, names, size - left, ref products));
            }
        }
    }

    /// <summary>
    /// Draws a sum of two to six terms, each a name, a square, a product, half a name, an absolute value, or a min or max of two such parts or
    /// of one and a number. A name in several terms cancels in a polynomial but not in intervals, and a min or max may fold by the ranges.
    /// </summary>
    static Formula Summed(Random rng, int names) {
        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        Formula Name() => V(rng.Next(names));
        Formula Part() => rng.Next(5) switch {
            0 => Name(), 1 or 2 => Name() is var v ? F(Shape.Mul, v, v) : null!, 3 => F(Shape.Mul, Name(), Name()), _ => F(Shape.Div, Name(), C(Any("2", "4"))),
        };
        Formula Term() => rng.Next(6) switch {
            0 or 1 => Part(),
            2 or 3 => F(Any(Shape.Min, Shape.Max), C(Any("1", "2", "0.5", "-0.5", "4", "-1", "0")), Part()) is var m && rng.Next(2) == 0 ? F(m.Shape, m.Of[1], m.Of[0]) : m,
            4 => F(Any(Shape.Min, Shape.Max), Part(), Part()),
            _ => F(Shape.Abs, F(Any(Shape.Add, Shape.Sub), Part(), Part())),
        };
        var sum = Term();
        for (var n = rng.Next(1, 6); n > 0; n--) {
            var (term, shape) = (Term(), Any(Shape.Add, Shape.Sub));
            sum = rng.Next(3) == 0 ? F(shape, term, sum) : F(shape, sum, term);
        }
        return sum;
    }

    /// <summary>Draws one to four names, a wide range for each in thousandths within -3..=3, and a narrower range inside it.</summary>
    static Ranged Drawn(Random rng) {
        var names = rng.Next(1, 5);
        var products = 0;
        var of = rng.Next(2) == 0 ? Summed(rng, names) : Drawn(rng, names, rng.Next(3, 14), ref products);
        var (wide, narrow) = (new (BigInteger, BigInteger)[names], new (BigInteger, BigInteger)[names]);
        for (var i = 0; i < names; i++) {
            int a = rng.Next(-3000, 3001), b = rng.Next(-3000, 3001);
            var (low, high) = (Math.Min(a, b), Math.Max(a, b));
            var inner = low + (rng.Next(4) == 0 ? 0 : rng.Next(high - low + 1));
            var outer = rng.Next(6) == 0 ? inner : inner + rng.Next(high - inner + 1);
            if (rng.Next(2) == 0) {
                // Half the names straddle zero in both ranges, where a square's Bernstein bound is loosest.
                (low, high) = (-rng.Next(1, 3001), rng.Next(1, 3001));
                (inner, outer) = (rng.Next(low, 0), rng.Next(1, high + 1));
            }
            static BigInteger Of(int thousandths) => Steps(Said("fixed64", new Exact(thousandths, 1000)));
            (wide[i], narrow[i]) = ((Of(low), Of(high)), (Of(inner), Of(outer)));
        }
        return new(of, wide, narrow);
    }

    /// <summary>
    /// Knowing a name better never widens a bound (spec/lang.md, "How the checker infers ranges"): over narrower ranges of its names a formula's bound
    /// lies within its bound over the wider ranges, and a formula that holds over the wider ranges holds over the narrower ones. Every value the
    /// judge gives at the corners and at points inside lies within the bound. The judge's case is checked first.
    /// </summary>
    public static void Narrowing(int seed, int count) {
        Assert.True(Narrowing(Folded(), "the judge's case"), "the judge's case does not compile over its wide ranges");
        var rng = new Random(seed);
        var held = 0;
        for (var i = 0; i < count; i++) {
            if (Narrowing(Drawn(rng), $"seed {seed}, formula {i}")) held++;
        }
        Assert.True(held > count / 2, $"only {held} of {count} formulas compiled over their wide ranges, so the law judged too little");
        Console.WriteLine($"front/ranges: {held} of {count} formulas keep their bound within the wider one over narrower ranges (seed {seed})");
    }

    /// <summary>Returns whether the formula compiled over the wide ranges, so that the narrow ones were judged.</summary>
    static bool Narrowing(Ranged n, string which) {
        var text = n.Of.Print();
        var source = $"module Ranges\nfn w({Takes(n.Wide)}) {{\n  let lw: fixed64 = {text}\n}}\nfn n({Takes(n.Narrow)}) {{\n  let ln: fixed64 = {text}\n}}\n";
        var c = Checked(64, source);
        var wide = c.Diagnostics.Where(d => d.Source.Position(d.Span.Start).Line <= 3).ToList();
        if (wide.Count > 0) return false;
        Assert.True(c.Succeeded, $"{which}: holds over the wide ranges but not over the narrower ones: {Show(c, source)}");
        var proved = Proved(c);
        var (w, k) = (proved["lw"], proved["ln"]);
        Assert.True(k.Within(w), $"{which}: over the narrower ranges the bound {Spelled(k.Low)}..={Spelled(k.High)} is not within {Spelled(w.Low)}..={Spelled(w.High)} over the wider ones\n{source}");
        var rng = new Random(text.GetHashCode(StringComparison.Ordinal));
        foreach (var (ranges, bound, name) in new[] { (n.Wide, w, "wide"), (n.Narrow, k, "narrow") }) {
            for (var p = 0; p < (1 << ranges.Length) + 12; p++) {
                var at = ranges.Select((r, i) => p < 1 << ranges.Length ? ((p >> i & 1) == 0 ? r.Low : r.High) : r.Low + (BigInteger)(rng.NextDouble() * (double)(r.High - r.Low + 1)) is var s && s > r.High ? r.High : s).ToArray();
                var judge = new FormulaJudge(at.Select((s, i) => ($"v{i}", new Exact[] { new(s, 65536) })).ToDictionary(e => e.Item1, e => e.Item2));
                var value = judge.End(Kind.Fixed64, judge.Of(n.Of, 0));
                Assert.True(bound.Low <= value && value <= bound.High, $"{which}: at {string.Join(", ", at.Select((s, i) => $"v{i} = {Spelled(s)}"))} the value {Spelled(value)} lies outside the {name} bound {Spelled(bound.Low)}..={Spelled(bound.High)}\n{source}");
            }
        }
        return true;
    }

    /// <summary>
    /// Facts the friction notes asked for (design/primitives, design/weave), each with a twin that stays refused, by the plant that takes the
    /// fact back: 1, two equal operands that give one value are a square; 2, a counted loop's body knows its end is past its start; 3, a point
    /// `low + (high - low) / k` where low <= high lies between them; 4, a `let` that cannot change is known again from its inputs where they
    /// are known better; 5, a remainder other than zero gives a divisor at least 2 in size and the dividend's sign.
    /// </summary>
    static readonly (int Plant, string Text, bool Accepted)[] Facts = [
        (1, "fn f(a: i64) -> u128 { return u128(i128(a) * i128(a)) }", true),
        (1, "struct S { by: i64 in -1000..=1000 }\nfn f(a: S) -> u128 { return u128(i128(a.by) * i128(a.by)) }", true),
        (1, "fn f(a: i32, b: i32) -> u128 { return u128((i128(a) + i128(b)) * (i128(a) + i128(b))) }", true),
        (1, "fn f(a: i64, b: i64) -> u128 { return u128(i128(a) * i128(b)) }", false),
        (2, "fn f(n: u64, seed: u64) -> u64 { var s: u64 = 0 for i in 0..n bound 100 { s = wrap(s + (i + seed % 48) % n) } return s }", true),
        (2, "fn f(n: u64) -> u64 { var s: u64 = 0 for i in 3..n bound 100 { s = wrap(s + 100 / (n - 3)) } return s }", true),
        (2, "struct P { x: u64 }\nfn f(points: &[P], seed: u64) -> u64 { var s: u64 = 0 for i in 0..length(points) { s = wrap(s + (i + seed) % length(points)) } return s }", true),
        (2, "fn f(m: u64) -> u64 { var n = m var s: u64 = 0 for i in 0..n bound 100 { n = 0 s = wrap(s + 7 % n) } return s }", false),
        (2, "fn f(n: u64) -> u64 { var s: u64 = 0 for i in 0..n bound 100 { s += 1 } return 7 % n }", false),
        (3, "fn f(a: u64, b: u64) -> u64 { var low = a var high = b while low < high bound 64 { let mid = low + (high - low) / 2 high = mid } return low }", true),
        (3, "fn f(a: u64, b: u64) -> u64 { if a > b { return 0 } return a + ((b - a) >> 1) }", true),
        (3, "fn f(a: u64, b: u64) -> u64 { if a > b { return 0 } return (b - a) / 3 + a }", true),
        (3, "fn f(a: u64, b: u64) -> u64 { return a + (b - a) / 2 }", false),
        (3, "fn f(a: u64, b: u64, c: u64) -> u64 { if a > b { return 0 } return c + (b - a) / 2 }", false),
        (4, "fn f(a: u8, b: u8) -> u8 { let s = u16(a) + u16(b) if a > 100 or b > 100 { return 0 } return u8(s) }", true),
        (4, "fn f(a: u8, b: u8) -> u8 { var c = b let s = u16(a) + u16(c) c = 255 if a > 100 or b > 100 { return 0 } return u8(s) }", false),
        (5, "fn f(a: i64, b: i64 in 1..) -> i64 { let q = a / b return if a % b < 0 then q - 1 else q }", true),
        (5, "fn f(a: i64, b: i64 in 1..) -> i64 { let q = a / b if a % b == 0 { return q } return if a < 0 then q - 1 else q + 1 }", true),
        (5, "fn f(a: i64, b: i64 in 1..) -> i64 { let q = a / b return q - 1 }", false),
    ];

    static void FactsHold() {
        foreach (var plant in Facts.Select(f => f.Plant).Prepend(0).Distinct()) {
            var told = Facts.Select(f => (f, new Session { FactsPlant = plant }.Compile([new Source("facts.puck", $"module Facts\n{f.Text}\n")], false))).ToList();
            if (plant == 0) {
                foreach (var (f, made) in told) Assert.True(made.Succeeded == f.Accepted, $"expected {(f.Accepted ? "accepted" : "refused")}:\n{f.Text}\n{string.Join('\n', made.All.Take(2))}");
            } else {
                Assert.True(told.Any(t => t.f.Plant == plant && t.f.Accepted && !t.Item2.Succeeded), $"with plant {plant} every fact it takes back is still accepted");
            }
        }
    }

    public static void Promises() {
        FactsHold();
        Check(1, 12);
        // Check node, host stub and world source sets with 1 and 128 pieces.
        Source[][] all = [
            MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"),
            MappedModules.Sources([.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"]),
            MappedModules.Sources("worlds", "src/std"),
        ];
        foreach (var wrong in all.SelectMany(sources => new[] { 1, 128 }.Select(pieces => (sources, pieces))).AsParallel().Select(a => (a.pieces, new Session { Pieces = a.pieces }.Check(a.sources).Diagnostics)).ToArray()) {
            Assert.Equal("", string.Join('\n', wrong.Diagnostics), $"src, worlds, node, and stub must pass with {wrong.pieces} pieces");
        }
    }

    public static void Check(int seed, int rounds) {
        Narrowing(seed, 25 * rounds);
        var rng = new Random(seed);
        for (var round = 0; round < rounds; round++) {
            var maker = new Maker(rng, false);
            for (var i = 0; i < 12; i++) maker.Function($"f{i}");
            var source = Tables + maker.Text;
            Dictionary<string, Compiler.Range>? wider = null;
            foreach (var pieces in Precisions) {
                var c = Checked(pieces, source);
                Assert.True(c.Succeeded, $"spec-provable module rejected with {pieces} pieces: {(c.Succeeded ? "" : Show(c, source))}");
                var now = Proved(c);
                foreach (var (name, (type, ends)) in maker.Lets) {
                    var (low, high) = (ends.Low / One(type), ends.High / One(type));
                    Assert.True(now[name] is var r && (r.IsEmpty || low.Compare(r.Low) <= 0 && high.Compare(r.High) >= 0), $"'{name}': inferred range {r.Low}..={r.High} with {pieces} pieces extends outside model range {low.N}..={high.N}\n{source}");
                    Assert.True(wider is null || r.Within(wider[name]), $"'{name}': inferred range {r.Low}..={r.High} with {pieces} pieces is not within prior {wider?[name]}\n{source}");
                }
                wider = now;
            }
            // Check the stress functions together and compare the lines with diagnostics.
            maker = new Maker(rng, true);
            for (var i = 0; i < 24; i++) maker.Function($"f{i}");
            source = Tables + maker.Text;
            HashSet<string>? before = null;
            foreach (var pieces in Precisions) {
                var c = Checked(pieces, source);
                HashSet<string> refused = [.. c.Diagnostics.Select(d => $"line {d.Source.Position(d.Span.Start).Line}")];
                Assert.True(before is null || refused.IsSubsetOf(before), $"{string.Join(", ", before is null ? [] : refused.Except(before))} newly diagnosed with {pieces} pieces compared with fewer pieces\n{Show(c, source)}");
                before = refused;
            }
        }
    }
}
