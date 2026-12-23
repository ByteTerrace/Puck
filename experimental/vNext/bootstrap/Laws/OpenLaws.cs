using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks functions and structs that leave types open (<c>where T in any, U in any</c>) against the same ones written by hand for drawn types.
/// </summary>
/// <remarks>
/// Once the type is known, a function is the PIR of the one written by hand, but for names and for what only the hand knows: the most turns of a
/// loop over a view, and the range of an index. Then both run natively and in the interpreter, over elements made from ten numbers.
/// Types are drawn: numbers, vectors, structs in structs with padding, optional members, enums with payloads, ranges, and facts.
/// </remarks>
static partial class OpenLaws {
    /// <summary>A type of a drawn program, and an expression of it over <c>n</c>, a <c>u32 in 0..=9</c>.</summary>
    sealed record Made(string Type, string Value);

    /// <summary>Draws types, with their declarations and a function for each that makes a value from a number.</summary>
    sealed class Maker(Random rng) {
        readonly StringBuilder declared = new();
        int count;
        public string Declared => declared.ToString();

        T One<T>(params T[] of) => of[rng.Next(of.Length)];

        Made Number() => One("u8", "i8", "u16", "i16", "u32", "i32", "u64", "i64", "u128", "i128", "u256", "i256", "bool", "fixed64", "unit64", "u32x2", "u8x4", "fixed64x3", "bool") switch {
            "bool" => new("bool", "n % 2 == 0"), "unit64" => new("unit64", "if n > 4 then 0.5unit64 else -0.25unit64"), "fixed64" => new("fixed64", "n * 0.5"),
            "u32x2" => new("u32x2", "(n, 9 - n)"), "u8x4" => new("u8x4", "(n, 1, 2, 9 - n)"), "fixed64x3" => new("fixed64x3", "(n, 0.5, -1)"), var t => new(t, $"{t}(n)"),
        };

        Made Choice() {
            var name = $"E{++count}";
            if (rng.Next(3) == 0) {
                declared.AppendLine($"enum {name} {{ a b c }} fn make_{name}(n: u32 in 0..=9) -> {name} {{ if n > 6 {{ return .c }} if n > 3 {{ return .b }} return .a }}");
            } else {
                var (x, y) = (Number(), rng.Next(2) == 0 ? Struct(1) : Number());
                declared.AppendLine($"enum {name} {{ still left({x.Type}) right({y.Type}) }} fn make_{name}(n: u32 in 0..=9) -> {name} {{ if n > 6 {{ return .left({x.Value}) }} if n > 2 {{ return .right({y.Value}) }} return .still }}");
            }
            return new(name, $"make_{name}(n = n)");
        }

        public Made Struct(int depth) {
            var name = $"S{++count}";
            var (members, first, given, fact) = (new List<string>(), new StringBuilder(), new List<string>(), "");
            for (var k = 0; k < rng.Next(1, 5); k++) {
                switch (rng.Next(7)) {
                    case 6 when fact.Length == 0:
                        members.Add($"m{k}: u16 l{k}: u16");
                        given.Add($"m{k} = n");
                        given.Add($"l{k} = n + {rng.Next(9)}");
                        fact = $" where m{k} <= l{k}";
                        break;
                    case 0:
                        members.Add($"m{k}: u8 in 0..=13");  // An array in a buffer starts with zeros.
                        given.Add($"m{k} = n + 1");
                        break;
                    case 1: {
                        var of = rng.Next(2) == 0 && depth > 0 ? Struct(depth - 1) : Number();
                        members.Add($"m{k}: {of.Type}?");
                        first.Append($"var o{k}: {of.Type}? = none if n > {rng.Next(9)} {{ o{k} = {of.Value} }} ");
                        given.Add($"m{k} = o{k}");
                        break;
                    }
                    default: {
                        var of = depth > 0 && rng.Next(3) == 0 ? rng.Next(2) == 0 ? Struct(depth - 1) : Choice() : Number();
                        members.Add($"m{k}: {of.Type}");
                        given.Add($"m{k} = {of.Value}");
                        break;
                    }
                }
            }
            declared.AppendLine($"struct {name} {{ {string.Join(' ', members)} }}{fact} fn make_{name}(n: u32 in 0..=9) -> {name} {{ {first}return {name}({string.Join(", ", given)}) }}");
            return new(name, $"make_{name}(n = n)");
        }

        public Made Type() => rng.Next(6) switch { 0 => Number(), 1 => Choice(), _ => Struct(2) };
    }

    /// <summary>What stands beside the functions in every program: a loop that hands each turn to a block.</summary>
    const string Beside = "fn each(count: u32 in 0..=10, do: fn(i: u32 in 0..10)) { for i in 0..count { do(i = i) } }";

    /// <summary>The structs and functions of a program. A name with <c>@</c> is one of the program that leaves the type open, or of the one written by hand; <c>Queue&lt;T></c> is a type and <c>Queue&lt;></c> its name alone.</summary>
    static readonly string[] Structs = [
        "struct Queue<> { items: [T; 5] first: u8 in 0..5 = 0 count: u32 in 0..=5 = 0 last: Pair<T> }",
        "struct Pair<> { a: T n: u16 b: T }",
        // A view lies alike whatever it holds: its address and its length are read and written through a reference.
        "struct Held<> { count: u64 = 0 room: &[T] }",
        "struct Both<> { key: T n: u8 value: U }",
    ];

    static readonly string[] Functions = [
        "fn held@(to: &Held<T>, room: &[T], it: T) -> u64 { to.room = room let n = to.count let at = to.room if n >= length(at) { return 1000 } at[n] = it to.count = n + 1 return length(to.room) }",
        "fn place@(of: [T], that: fn(it: T) -> bool) -> u32? { for i in 0..length(of) { if that(it = of[i]) { return i } } return none }",
        "fn best@(of: [T], that: fn(it: T) -> bool, before: fn(a: T, b: T) -> bool) -> T? { let at = place@(of = of, that = that) else { return none } var found = of[at] else { return none } for i in u64(at) + 1..length(of) { let it = of[i] if that(it = it) and before(a = it, b = found) { found = it } } return found }",
        "fn reverse@(of: &[T]) { let n = length(of) for i in 0..n / 2 bound 4294967295 { let one = of[i] else { return } of[i] = of[n - 1 - i] else { return } of[n - 1 - i] = one else { return } } }",
        "fn order@(of: &[T], before: fn(a: T, b: T) -> bool) { for i in 1..length(of) bound 4294967295 { let held = of[i] var free: u64 = i while free > 0 bound 4294967295 { let left = of[free - 1] else { break } if not before(a = held, b = left) { break } of[free] = left else { break } free -= 1 } of[free] = held else { return } } }",
        "fn count@(of: [T], one: T) -> u32 { var many: u32 = 0 for i in 0..length(of) { if of[i] == one { many = wrap(many + 1) } } return many }",
        "fn push@(to: &Queue<T>, it: T) -> bool { let count = to.count if count >= 5 { return false } to.items[(to.first + count) % 5] = it to.count = count + 1 to.last = turned@(of = Pair<>(a = it, n = wrap(to.last.n + 1), b = to.last.a)) return true }",
        "fn pop@(from: &Queue<T>) -> T? { if from.count == 0 { return none } let it = from.items[from.first] from.first = (from.first + 1) % 5 from.count -= 1 return it }",
        "fn turned@(of: Pair<T>) -> Pair<T> { return Pair<>(a = of.b, n = of.n, b = of.a) }",
        "fn rolled@(of: [T], n: u32) -> T? { var a = of[0] else { return none } var b = a for i in 0..length(of) { let c = of[i] if i % 3 == 0 { a = b b = c } else if i % 3 == 1 { b = a } if i == n { break } a = if i % 2 == 0 then c else a } return b }",
        "fn fourth@(of: &[T], it: T) -> T { let was = of[3] else { return it } of[3] = it of[2] = was return of[1] }",
        "fn part@(of: [T], from: u64 in 0..=3) -> [T] { return of[from..length(of)] else { return of } }".Replace("return of[from..length(of)] else { return of }", "let some = of[from..length(of)] else { return of } return some"),
        "fn tally@(of: [T], one: T) -> u32 { var many: u32 = 0 var last = one each(count = 10, do = (i) { let it = of[i] else { return_ } if it == one { many = wrap(many + 1) } last = it }) return if last == one then many else wrap(many + 100) }".Replace("let it = of[i] else { return_ } if it == one { many = wrap(many + 1) } last = it", "if i < length(of) { if of[i] == one { many = wrap(many + 1) } last = of[i] }"),
        "fn swapped@(of: &[Both<T, U>], value: U, that: fn(k: T) -> bool) -> U? { for i in 0..length(of) { if that(k = of[i].key) { let was = of[i] of[i] = Both<>(key = was.key, n = was.n, value = value) return was.value } } return none }",
        "fn hashed@(of: [T], pair: Pair<T>) -> u64 { var h: u64 = hash(pair) for i in 0..length(of) { h = rotl(h, 7) ^ hash(of[i]) } return h }",
        "fn joined@(of: [Pair<T>], to: &Pair<T>) -> bool { for i in 0..length(of) { if of[i].a == to.a { to.b = of[i].b to.n = of[i].n return true } } return false }",
    ];

    /// <summary>Calls all of them over ten elements and works the answers into one number. <c>code</c> says which number made an element.</summary>
    const string Driver = """
        fn f@(n: u32 in 0..=9) -> u64 {
          let v = stack([X; 10])
          for i in 0..10 { v[i] = make(n = (i * 7 + n * n) % 10) }
          var h: u64 = 7
          if let at = place@(of = v, that = (it) { code(x = it) == n }) { h = wrap(h * 31 + at) }
          if let it = best@(of = v[0..n], that = (it) { code(x = it) % 3 != 0 }, before = (a, b) { code(x = a) < code(x = b) }) { h = wrap(h * 31 + code(x = it)) }
          reverse@(of = v[n / 2..10])
          for i in 0..10 { h = wrap(h * 31 + code(x = v[i])) }
          h = wrap(h * 31 + count@(of = v, one = v[n]))
          h = wrap(h * 31 + tally@(of = v[0..n], one = v[n / 3]))
          let q = stack(Queue<X>)
          for i in 0..n { if push@(to = &q, it = v[i]) { h = wrap(h * 31 + 1) } if i % 3 == 2 { if let it = pop@(from = &q) { h = wrap(h * 31 + code(x = it)) } } }
          h = wrap(h * 31 + code(x = q.last.a) * 100 + code(x = q.last.b) * 10 + q.last.n)
          if let it = rolled@(of = part@(of = v, from = n % 4), n = n) { h = wrap(h * 31 + code(x = it)) }
          let two = stack([Pair<X>; 4])
          for i in 0..4 { two[i] = Pair<>(a = v[i], n = i, b = v[9 - i]) }
          if joined@(of = two[1..4], to = &two[0]) { h = wrap(h * 31 + two[0].n) }
          h = wrap(h * 31 + code(x = two[0].b))
          h = h ^ hashed@(of = v, pair = two[1])
          if v[n] == v[0] and hash(v[n]) != hash(v[0]) { return 1 }
          h = wrap(h * 31 + code(x = fourth@(of = v, it = v[n])))
          let both = stack([Both<X, Y>; 4])
          for i in 0..4 { both[i] = Both<>(key = v[i], n = u8(i), value = make_y(n = i)) }
          if let y = swapped@(of = both, value = make_y(n = n), that = (k) { code(x = k) % 4 == n % 4 }) { h = wrap(h * 31 + code_y(y = y)) }
          for i in 0..4 { h = wrap(h * 31 + code(x = both[i].key) * 100 + code_y(y = both[i].value) * 10 + both[i].n) }
          let held = stack(Held<X>)
          for i in 0..3 { h = wrap(h * 31 + held@(to = &held, room = &v[n / 2..10], it = v[i])) }
          h = wrap(h * 31 + held.count)
          order@(of = v, before = (a, b) { code(x = a) % 5 < code(x = b) % 5 })
          for i in 0..10 { h = wrap(h * 31 + code(x = v[i])) }
          return h
        }
        """;

    [GeneratedRegex(@"(Queue|Pair|Held|Both)<(T|X|T, U|X, Y)?>")]
    private static partial Regex Named();

    /// <summary>The program for two drawn types, once with the types left open and once written by hand.</summary>
    static string Program(string declared, Made type, Made other) {
        string Open(string s) => Named().Replace(s, m => m.Groups[2].Success ? $"{m.Groups[1]}({m.Groups[2]})" : m.Groups[1].Value).Replace("@", "_o");
        string Hand(string s) => Regex.Replace(Named().Replace(s, "$1_h").Replace("@", "_h"), @"\b(T|U)\b", m => m.Value == "T" ? type.Type : other.Type);
        string Where(string s) => Regex.IsMatch(s, @"\bU\b") ? "where T in any, U in any" : "where T in any";
        var text = new StringBuilder(declared).AppendLine(Beside)
            .AppendLine($"fn make(n: u32 in 0..=9) -> X {{ return {type.Value} }}").AppendLine("fn code(x: X) -> u32 { for k in 0..10 { if x == make(n = k) { return k } } return 99 }")
            .AppendLine($"fn make_y(n: u32 in 0..=9) -> Y {{ return {other.Value} }}").AppendLine("fn code_y(y: Y) -> u32 { for k in 0..10 { if y == make_y(n = k) { return k } } return 99 }");
        foreach (var s in Structs) text.AppendLine($"{Open(s)} {Where(s)}").AppendLine(Hand(s));
        foreach (var s in Functions) text.AppendLine(Open(s).Insert(Open(s).IndexOf('{'), $"{Where(s)} ")).AppendLine(Hand(s));
        return Regex.Replace(text.AppendLine(Open(Driver)).AppendLine(Hand(Driver)).ToString(), @"\b(X|Y)\b", m => m.Value == "X" ? type.Type : other.Type);
    }

    // ---- The same function

    /// <summary>Prints a function with its values named in order, constants by what they are, as parameters, and without what the hand knows more of. Those claims are listed, to be compared apart.</summary>
    static (string Text, List<(BigInteger Low, BigInteger High)> Claims) Plainly(Function f) {
        var (names, claims, count) = (new Dictionary<string, Value>(StringComparer.Ordinal), new List<(BigInteger, BigInteger)>(), 0);
        var (constants, read) = (new HashSet<string>(StringComparer.Ordinal), new SortedDictionary<string, Value>(StringComparer.Ordinal));
        Value Use(Value v) {
            var named = names[v.Name];
            return constants.Contains(named.Name) ? read[named.Name] = named : named;
        }
        Value Define(Value v) => names[v.Name] = v with { Name = $"v{count++}" };
        Region Region(Region r) {
            var ps = r.Params.Select(Define).ToArray();
            var body = new List<Instr>();
            foreach (var i in r.Body) {
                if (i is Const c) {
                    names[c.Result.Name] = c.Result with { Name = $"{c.Result.Type}.{string.Join('.', c.Lanes)}" };
                    constants.Add(names[c.Result.Name].Name);
                    continue;
                }
                var made = Rewrite.Map(i, Use, Define, Region);
                if (made is Prove p) {
                    claims.Add((p.Low, p.High));
                    made = p with { Low = 0, High = 0, NotZero = false };
                }
                if (made is Loop l) {
                    claims.Add((0, l.Bound));
                    made = l with { Bound = 1 };
                }
                body.Add(made);
            }
            return new Region(ps, body.ToArray());
        }
        var body = Region(f.Body);
        var plain = f with {
            Name = "f",
            Body = body with { Params = [.. body.Params, .. read.Values] },
            ParamBindings = [.. f.ParamBindings, .. read.Values.Select(_ => (Pir.Binding?)null)],
            Holds = [.. f.Holds.Select(h => h.Times is { } n ? h with { Times = names[n.Name] } : h)],
        };
        // The message of a loop that runs too long names its place.
        return (Texts().Replace(Printer.Print(new Module("", [], [plain])), "@text"), claims);
    }

    [GeneratedRegex("@'text[0-9a-f]+")]
    private static partial Regex Texts();

    /// <summary>Compares each function that leaves the type open, closed over the shape of <paramref name="type"/>, with the one written by hand.</summary>
    static int Alike(Module pir, string source) {
        var closed = Closed.Made(pir).Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var same = 0;
        foreach (var name in Functions.Select(f => f[3..f.IndexOf('@')])) {
            // The comparison of two whole values reads the same, and a hand compares members in the order that they are tested. What the
            // hand hashes is simplified before it is printed.
            if (name is "count" or "tally" or "joined" or "hashed") continue;
            var made = closed.Values.Where(f => f.Name.StartsWith($"{name}_o'", StringComparison.Ordinal) && !f.Name.Contains("'block", StringComparison.Ordinal) && !f.Name.Contains("'of'", StringComparison.Ordinal)).ToList();
            Assert.True(made.Count == 1, $"`{name}` has {made.Count} versions for one type:\n{source}");
            var shape = made[0].Name[$"{name}_o".Length..];
            var (open, asked) = Plainly(made[0]);
            var (hand, known) = Plainly(closed[$"{name}_h"]);
            open = open.Replace($"_o{shape}", "_h", StringComparison.Ordinal);
            var differ = open.Split('\n').Zip(hand.Split('\n')).FirstOrDefault(l => l.First != l.Second);
            Assert.True(open == hand, $"`{name}` closed over{shape.Replace('\'', ' ')} has `{differ.First}`, and by hand `{differ.Second}`:\n{open}\nand by hand\n{hand}\nof\n{source}");
            Assert.True(asked.Zip(known).All(x => x.First.Low <= x.Second.Low && x.First.High >= x.Second.High), $"`{name}` claims more than the one by hand:\n{source}");
            same++;
        }
        return same;
    }

    /// <summary>Shapes with equal names must lie alike, since a version is known by the name.</summary>
    static readonly Dictionary<string, string> shapes = new(StringComparer.Ordinal);

    static void Distinct(Module pir) {
        foreach (var t in pir.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<Call>().SelectMany(c => c.With).OfType<Filler.Type>().Where(t => !t.Shape.IsOpen)) {
            var lies = $"{string.Join(' ', t.Shape.Leaves)} {t.Shape.Measure}";
            lock (shapes) {
                Assert.True(shapes.TryAdd(t.Shape.Name, lies) || shapes[t.Shape.Name] == lies, $"`{t.Shape.Name}` names {lies} and {shapes[t.Shape.Name]}");
            }
        }
    }

    /// <summary>Two shapes in one picture, where a function over any type picks the nearer one.</summary>
    const string Picture = """
        module Glow
        struct Hit { far: float32 ink: float32x3 }
        fn nearer(a: T, b: T, far: fn(it: T) -> float32) -> T where T in any { return if far(it = a) <= far(it = b) then a else b }
        fn ball(at: float32x2, r: float32, ink: float32x3) -> Hit { return Hit(far = sqrt(sum(at * at)) - r, ink = ink) }
        pass main: graphics(screen, clear = (0, 0, 0, 1)) {
          vertex(i: vertex_index) -> (position, p: float32x2) { return ((corner(i), 0, 1), corner(i)) }
          fragment(p: float32x2) -> color0 {
            let one = ball(at = p - (0.4, 0), r = 0.3, ink = (1, 0.4, 0.2))
            let two = ball(at = p + (0.4, 0), r = 0.4, ink = (0.2, 0.5, 1))
            let hit = nearer(a = one, b = two, far = (it) { it.far })
            return (hit.ink * smoothstep(0.02, 0, hit.far), 1)
          }
          draw 3
        }
        """;

    /// <summary>A shader that calls a function over any type is the one written by hand, byte for byte.</summary>
    static void Drawn() {
        string[] Shader(string text) {
            var made = new Session().Compile([new Source("glow.puck", text)], false);
            Assert.True(made.Succeeded, $"refused\n{string.Join('\n', made.All.Take(3))}\n{text}");
            return [.. made.Modules["Glow"].Shaders.Values.Select(Convert.ToHexString).Order(StringComparer.Ordinal)];
        }
        var hand = Regex.Replace(Picture.Replace(" where T in any", "", StringComparison.Ordinal), @"\bT\b", "Hit");
        Assert.True(Shader(Picture).SequenceEqual(Shader(hand)), "The shader of a function over any type differs from the one by hand");
    }

    public static void Check() {
        Drawn();
        Check(1, 8);
    }

    public static void Check(int seed) => Check(seed, 24);

    static void Check(int seed, int programs) {
        var (same, ran) = (0, 0);
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var k = 0; k < programs; k++) {
            var rng = new Random(seed * 1000 + k);
            var maker = new Maker(rng);
            var type = maker.Type();
            var other = maker.Type();
            var text = Program(maker.Declared, type, other);
            var made = new Session().Compile(Files.Complete(new Source("open.puck", $"module X\n{text}")), false);
            Assert.True(made.Succeeded, $"seed {seed}: refused\n{string.Join('\n', made.All.Take(3))}\n{text}");
            var pir = made.Modules["X"].Pir!;
            Distinct(pir);
            // No value of an open type is left for a processor or a card: neither has a form for one.
            Assert.True(Versions.Made(pir).Functions.All(f => !f.IsOpen && f.Params.Select(p => p.Type).Concat(f.Results).Concat(Rewrite.All(f.Body).SelectMany(i => i.Uses.Concat(i.Defines)).Select(v => v.Type)).All(t => !t.IsOpen)),
                $"seed {seed}: an open type is left after linking\n{text}");
            same += Alike(pir, text);
            names.UnionWith(Closed.Made(pir).Functions.Select(f => f.Name).Where(n => n.StartsWith("place_o'", StringComparison.Ordinal)));
            // The text that the shelf keeps reads back as it was.
            Assert.True(Printer.Print(Puck.Pir.Parser.Parse(Printer.Print(pir))) == Printer.Print(pir), $"seed {seed}: the PIR does not read back\n{text}");
            try {
                ran += Run(made.Linked(pir, ["f_o", "f_h"]), text);
            } catch (Refusal e) {
                throw new LawFailure($"seed {seed}: {e.Message}\n{text}");
            }
        }
        Console.WriteLine($"front/any-type: seed {seed}; {same} functions over {names.Count} shapes are what a hand writes, and {ran} answers of {programs} programs agree");
    }

    /// <summary>Runs both programs natively, and the open one in the interpreter.</summary>
    static int Run(Module pir, string text) {
        using var native = Native.Load(Inliner.Run(pir, ["f_o", "f_h"]), ["f_o", "f_h"]);
        for (long n = 0; n <= 9; n++) {
            var (open, hand) = (native.Call("f_o", [n]), native.Call("f_h", [n]));
            Assert.True(open == hand, $"at n = {n} the open one gives {open}, and by hand {hand}:\n{text}");
        }
        var meaning = new Interpreter(pir, new byte[1 << 16]);
        foreach (var n in new BigInteger[] { 3, 9 }) {
            Assert.True(meaning.Call("f_o", [[n]])[0][0] == (ulong)native.Call("f_h", [(long)n]), $"at n = {n} the interpreter gives something else:\n{text}");
        }
        return 12;
    }
}
