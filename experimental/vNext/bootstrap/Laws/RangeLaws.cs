using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// What spec/lang.md §5 promises of ranges, written here from that page alone and from nothing of the compiler's. Random functions promise
/// just what the page proves, and are accepted. Others promise less than that, and then a compiler that proves more accepts no fewer.
/// </summary>
public static class RangeLaws {
    static readonly int[] Precisions = [1, 64, 128];

    // ---- the page

    /// <summary>From the least to the greatest, and whether zero is left out between them.</summary>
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
        "%" => Lesser(Most(b) - 1, Most(a)) is var m ? new(a.Low.N.Sign < 0 ? 0 - m : 0, a.High.N.Sign > 0 ? m : 0) : default,
        "&" => new(0, a.Low.N.Sign < 0 ? b.High : b.Low.N.Sign < 0 ? a.High : Lesser(a.High, b.High)),
        "|" or "^" => new(0, Ones(Greater(a.High, b.High))),
        ">>" => Four(a, b, (x, n) => Exact.Floor(x / (BigInteger.One << (int)n.N))),
        _ => Four(a, b, (x, n) => x * (BigInteger.One << (int)n.N)),
    };

    static Ends Absolute(Ends a) => new(a.Low.N.Sign > 0 ? a.Low : a.High.N.Sign < 0 ? 0 - a.High : 0, Most(a));

    /// <summary>What a name takes: a fixed number's nearest step, held at the type's ends.</summary>
    static Ends Kept(string type, Ends a) {
        if (type != "fixed64") return a;
        Exact Step(Exact x) => FormulaJudge.Held(Kind.Fixed64, Exact.Nearest(x * 65536)) / (Exact)65536;
        return new(Step(a.Low), Step(a.High), a.NotZero && a.Low.D <= 65536 && a.High.D <= 65536);
    }

    static Ends All(string type) => type == "fixed64" ? Kept(type, new(-(BigInteger.One << 64), BigInteger.One << 64)) : new(Int.MinOf(Kinds.Named(type)!.Value), Int.MaxOf(Kinds.Named(type)!.Value));
    static Exact One(string type) => type == "fixed64" ? new Exact(1, 65536) : 1;

    /// <summary>What is left of a name that compares so with what lies in a range.</summary>
    static Ends Narrowed(string type, Ends a, string op, Ends b) {
        var one = One(type);
        // The steps of a name at or past a place between two steps.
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
    /// <summary>Code and what the page proves of it. <paramref name="Name"/> is the name it is, if it is one.</summary>
    sealed record Code(string Text, string Type, Ends Ends, string? Name = null);
    sealed record Truth(string Text, Code? A, string Op, Code? B, Truth? Left = null, Truth? Right = null);

    /// <param name="asks">Whether the last line of each function may promise what the page does not prove.</param>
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

        // Nine places name a step.
        static string Said(string type, Exact x) {
            if (type != "fixed64") return $"{x.N}";
            var n = Exact.Nearest(x.Abs * 1_000_000_000);
            return $"{(x.N.Sign < 0 ? "-" : "")}{n / 1_000_000_000}.{n % 1_000_000_000:D9}".TrimEnd('0').TrimEnd('.');
        }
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
            // Often the last one made, whose range comes of others.
            var of = scope.Where(k => k.Type == type).ToArray();
            return (rng.Next(3) == 0 ? of[^1] : Any(of)) is var k ? new(k.Name, type, k.Ends, k.Name) : null!;
        }

        static Code Two(string op, Code a, Code b) => new(op is "min" or "max" ? $"{op}({a.Text}, {b.Text})" : $"({a.Text} {op} {b.Text})", a.Type, By(op, a.Ends, b.Ends));

        public Code Value(string type, int size) => size <= 1 ? Named(type) : type == "fixed64" ? Fixed(size) : Count(type, size);

        Code Count(string type, int size) {
            var all = All(type);
            var a = Value(type, size / 2);
            var b = rng.Next(3) == 0 ? Number(type) : Value(type, size - (size / 2));
            // What may leave the type says what becomes of it, and its range is the type's, or is held at its ends.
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
                    return shifted.Text.Contains("<<") && (a.Ends.Low.N.Sign < 0 || !shifted.Ends.Within(all)) ? shifted with { Ends = all } : shifted;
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

        // Exact to its end, so that no name between rounds it. Its names are of one kind often, for there a compiler may know more than the page.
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

        // One name, again and again.
        Code Alone(Code x, int times) {
            var of = x;
            for (var i = 0; i < times; i++) {
                var part = rng.Next(3) switch { 0 => x, 1 => Two("-", Number("fixed64"), x), _ => Two(Any("min", "max", "*"), x, Number("fixed64")) };
                of = rng.Next(2) == 0 && !Wide(of, part) ? Two("*", of, part) : Two(Any("+", "-", "min", "max"), of, part);
            }
            return of;
        }

        // A formula has 192 bits and no more.
        static bool Wide(Code a, Code b) => a.Text.Length + b.Text.Length > 60 || (Most(a.Ends) * Most(b.Ends)).Compare(BigInteger.One << 40) > 0;

        Truth Asked(int size) {
            if (size > 3 && rng.Next(3) == 0) {
                var (l, r, and) = (Asked(size / 2), Asked(size / 2), rng.Next(2) == 0);
                return new($"(({l.Text}) {(and ? "and" : "or")} ({r.Text}))", null, and ? "and" : "or", null, l, r);
            }
            if (size > 3 && rng.Next(5) == 0) return Asked(size / 2) is var of ? new($"(not ({of.Text}))", null, "not", null, of) : null!;
            var type = Any(Types);
            var (a, op) = (Named(type), Any("<", "<=", ">", ">=", "==", "!="));
            // A number near an end of what the name may be: there a compiler that proves more may prove that no run comes.
            var near = rng.Next(2) == 0 ? a.Ends.High : a.Ends.Low;
            var moved = near + ((a.Ends.High - a.Ends.Low) * new Exact(rng.Next(-8, 9), 64));
            // Nine places hold a 512th whole.
            var at = type == "fixed64" ? Exact.Nearest(moved * 512) / (Exact)512 : Exact.Nearest(moved);
            var b = rng.Next(2) == 0 || !Ends.Of(at).Within(All(type)) ? op is "==" or "!=" || rng.Next(2) == 0 ? Named(type) : Value(type, size / 2) : new(Said(type, at), type, Ends.Of(at));
            return rng.Next(4) == 0 && b.Name is not null ? new($"{b.Text} {Turned[op]} {a.Text}", a, op, b) : new($"{a.Text} {op} {b.Text}", a, op, b);
        }

        /// <summary>The names where a condition holds, or where it does not.</summary>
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
            // Each use of a range is one that the page proves.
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

        /// <summary>Promises of each name just what a condition taught of it.</summary>
        void Learned(List<Known> before) {
            foreach (var (was, now) in before.Zip(scope).ToArray()) {
                if (was.Ends == now.Ends) continue;
                var (name, ends) = (New("l"), now.Ends);
                Line($"let {name}: {Promise(now.Type, ends)} = {now.Name}");
                Lets.Add(name, (now.Type, ends));
                scope.Add(new(name, now.Type, ends));
            }
        }

        // What the page may not prove, and another compiler may.
        void Ask(Code v, Ends ends) {
            var all = All(v.Type);
            var whole = v.Type != "fixed64";
            Exact Part(int n) => new(n, Any(8, 16, 64));
            switch (rng.Next(7)) {
                case 6: {
                    // A loop whose ends another compiler may know better, and with them that it never runs, or runs past its bound.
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
                    // What a branch assigned is forgotten here, for the page says no more than both ways do.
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

    // ---- the law

    static readonly string Tables = $"module Ranges\nconst few: [i32; 16] = [{string.Join(", ", Enumerable.Range(0, 16))}]\nconst row: [i32; 256] = [{string.Join(", ", Enumerable.Range(0, 256))}]\n";

    static Compiled Checked(int pieces, string source) => new Session { Pieces = pieces }.Check([new Source("Ranges.puck", source)]);
    static string Show(Compiled c, string source) => string.Join('\n', c.Diagnostics.Take(3)) + "\n" + source;

    /// <summary>What is proved of each let, by its name.</summary>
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

    public static void Promises() {
        Check(1, 12);
        // Our own code rests on the page alone, and a compiler that proves more takes it too.
        Source[][] all = [
            MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"),
            MappedModules.Sources([.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"]),
            MappedModules.Sources("worlds", "src/std"),
        ];
        foreach (var wrong in all.SelectMany(sources => new[] { 1, 128 }.Select(pieces => (sources, pieces))).AsParallel().Select(a => (a.pieces, new Session { Pieces = a.pieces }.Check(a.sources).Diagnostics)).ToArray()) {
            Assert.Equal("", string.Join('\n', wrong.Diagnostics), $"std, the worlds, the node and the stub are accepted with {wrong.pieces} pieces");
        }
    }

    public static void Check(int seed, int rounds) {
        var rng = new Random(seed);
        for (var round = 0; round < rounds; round++) {
            var maker = new Maker(rng, false);
            for (var i = 0; i < 12; i++) maker.Function($"f{i}");
            var source = Tables + maker.Text;
            Dictionary<string, Compiler.Range>? wider = null;
            foreach (var pieces in Precisions) {
                var c = Checked(pieces, source);
                Assert.True(c.Succeeded, $"what the page proves is accepted, with {pieces} pieces: {(c.Succeeded ? "" : Show(c, source))}");
                var now = Proved(c);
                foreach (var (name, (type, ends)) in maker.Lets) {
                    var (low, high) = (ends.Low / One(type), ends.High / One(type));
                    Assert.True(now[name] is var r && (r.IsEmpty || low.Compare(r.Low) <= 0 && high.Compare(r.High) >= 0), $"'{name}' is proved from {r.Low} to {r.High} with {pieces} pieces, and by the page from {low.N} to {high.N}\n{source}");
                    Assert.True(wider is null || r.Within(wider[name]), $"'{name}' is proved from {r.Low} to {r.High} with {pieces} pieces, which is not within what fewer prove: {wider?[name]}\n{source}");
                }
                wider = now;
            }
            // Each function is checked by itself, and the last line of each may be refused.
            maker = new Maker(rng, true);
            for (var i = 0; i < 24; i++) maker.Function($"f{i}");
            source = Tables + maker.Text;
            HashSet<string>? before = null;
            foreach (var pieces in Precisions) {
                var c = Checked(pieces, source);
                HashSet<string> refused = [.. c.Diagnostics.Select(d => $"line {d.Source.Position(d.Span.Start).Line}")];
                Assert.True(before is null || refused.IsSubsetOf(before), $"{string.Join(", ", before is null ? [] : refused.Except(before))} refused with {pieces} pieces and not with fewer\n{Show(c, source)}");
                before = refused;
            }
        }
    }
}
