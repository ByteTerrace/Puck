using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks generic functions over a number of lanes against the same function written out for each type and number of lanes.
/// </summary>
/// <remarks>
/// Generator: random bodies over <c>TxN</c> with <c>sum</c>, <c>all</c> and <c>any</c>, for <c>fraction</c>, <c>signed</c> or listed types and
/// random limits of <c>N</c>. For one lane the written function leaves out <c>sum</c>, <c>all</c> and <c>any</c>, which ask for a vector there.
/// Compare refused versions, the PIR of a call in the same module and the image of a caller in another module.
/// <see cref="Single"/> writes one body once over <c>T</c> and once over <c>TxN</c> with <c>N = 1</c>, and compares the codes of refusals and the PIR.
/// A third of its modules declare a function <c>sum</c> of their own, which both then call.
/// </remarks>
static partial class LaneLaws {
    [GeneratedRegex(@"\bunit\(T\)xN\b")]
    private static partial Regex Units();
    [GeneratedRegex(@"\b(T|fixed64|i32)xN\b")]
    private static partial Regex Vectors();
    [GeneratedRegex(@"\b(sum|all|any)\(")]
    private static partial Regex OverLanes();

    static string Lanes(string kind, int n) => n == 1 ? kind : $"{kind}x{n}";

    /// <summary>Writes <paramref name="text"/> out for one type and number of lanes.</summary>
    static string By(Choice k, string text) {
        text = Units().Replace(text, Lanes(k.Kind.IsFixed ? "unit64" : k.Kind.Name, k.Lanes));
        text = Vectors().Replace(text, m => Lanes(m.Groups[1].Value == "T" ? k.Kind.Name : m.Groups[1].Value, k.Lanes));
        text = Regex.Replace(Regex.Replace(text, @"\bT\b", k.Kind.Name), @"\bN\b", $"{k.Lanes}");
        return k.Lanes == 1 ? OverLanes().Replace(text, "(") : text;
    }

    sealed record Body(string Takes, string Gives, string Does, string Group, Choice[] Choices, (string Name, string Type)[] Parameters);

    sealed class Maker(Random rng, bool own = false, int wholes = 1) {
        bool whole;
        T One<T>(params T[] of) => of[rng.Next(of.Length)];
        /// <summary>Adds lanes, or calls the function of that name which the module declares.</summary>
        string Sum(string of) => own ? $"sum(x = {of})" : $"sum({of})";

        /// <summary>Generates a vector, or a single number where <paramref name="single"/> allows one to stand for each lane.</summary>
        string Vector(int size) {
            if (size <= 0) {
                return One("a", "a", "b", "b", whole ? "a" : "o", "TxN(s)");
            }
            string X() => Vector(rng.Next(size));
            string Y() => rng.Next(3) == 0 ? Number(size - 1) : X();
            return rng.Next(10) switch {
                0 or 1 => $"({X()} + {Y()})", 2 => $"({X()} - {Y()})", 3 or 4 => $"({X()} * {Y()})", 5 => $"{One("min", "max")}({X()}, {X()})",
                6 => $"abs({X()})", 7 => $"clamp({X()}, {One("-1", "0")}, 1)", 8 => $"(if {Truth(size - 1)} then {X()} else {X()})", _ => whole ? $"wrap({X()} * {X()})" : $"({X()} / {One("3", "N", "2")})",
            };
        }

        string Number(int size) => size <= 0 || rng.Next(3) == 0 ? One("s", "s", "1", "N", whole ? "3" : "0.5") : rng.Next(5) switch {
            0 => $"(s * {Number(size - 1)})", 1 => $"abs({Sum(Vector(size - 1))})", 2 => $"g(a = {One("a", "b", "max(a, b)")})", _ => Sum(Vector(size - 1)),
        };

        string Truth(int size) => rng.Next(4) == 0 ? $"s {One("<", ">=")} {Number(size)}" : $"{One("all", "any")}({Vector(size)} {One("<", "<=", ">", ">=")} {(rng.Next(3) == 0 ? One("0", "s", "1") : Vector(size))})";

        public Body Make() {
            whole = rng.Next(3) < wholes;
            var (group, kinds) = whole ? One(("signed", new[] { Kind.I8, Kind.I16, Kind.I32, Kind.I64, Kind.I128 }), ("i32, i64", [Kind.I32, Kind.I64])) : One(("fraction", new[] { Kind.Fixed64, Kind.Unit64, Kind.Float32 }), ("fixed64, float32", [Kind.Fixed64, Kind.Float32]));
            var least = rng.Next(1, 4);
            var most = rng.Next(least, 5);
            var parts = new List<(string Name, string Type)> { ("a", "TxN"), ("b", "TxN"), ("s", "T") };
            if (!whole) parts.Add(("o", "unit(T)xN"));
            var (gives, value) = rng.Next(3) switch { 0 => ("TxN", Vector(rng.Next(1, 5))), 1 => ("bool", Truth(rng.Next(1, 4))), _ => ("T", Number(rng.Next(1, 5))) };
            var does = (own && whole && gives == "T" ? 1 : rng.Next(3)) switch {
                0 => $"{{ let q = {Vector(2)} return {(gives == "TxN" ? $"max(q, {value})" : gives == "T" ? $"{Sum("q")} * {value}" : $"all(q <= a) or {value}")} }}",
                // Integers are exact before an `else`, where only the result has to fit.
                1 when whole && gives == "T" => $"{{ let t: T = {Number(2)} {One("+", "-", "*")} {Number(2)} else {{ return s }} return t }}",
                1 when gives == "TxN" => $"{{ if {Truth(1)} {{ return {Vector(1)} }} return {value} }}",
                _ => $"{{ return {value} }}",
            };
            return new(string.Join(", ", parts.Select(p => $"{p.Name}: {p.Type}")), gives, does, $"T in {group}, N in {(least == most || rng.Next(2) == 0 ? $"{least}..={most}" : $"{least}..{most + 1}")}", [.. kinds.SelectMany(k => Enumerable.Range(least, most - least + 1).Select(n => new Choice(k, n)))], [.. parts]);
        }
    }

    static string Code(Compiled c) => string.Concat(c.Modules.Values.Single().Pir!.Functions.OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => Printer.Print(new Module("M", Seq<PushBlock>.Empty, new[] { f }))));

    /// <summary>Returns the versions that the diagnostics name.</summary>
    static HashSet<Choice> Refused(Compiled c, Body body) => [.. c.All.SelectMany(d => d.Message.For switch {
        null or { All: true } => body.Choices,
        { Parameter: "T" } of => body.Choices.Where(k => of.Types.Contains(k.Kind.Name)),
        { Parameter: "N" } of => body.Choices.Where(k => of.Types.Contains($"{k.Lanes}")),
        { } of => body.Choices.Where(k => of.Types.Contains(Lanes(k.Kind.Name, k.Lanes))),
    })];

    public static void Check(Random rng, int seed, int functions) {
        var (same, refused, crossed, spread) = (0, 0, 0, 0);
        const string G = "fn g(a: TxN) -> T where T in i8, i16, i32, i64, i128, fixed64, unit64, float32, N in 1..=4 { return sum(max(min(a, 1), 0) / 4) }";  // The processor has no `min` for `u64x4`.
        for (var n = 0; n < functions; n++) {
            var body = new Maker(rng).Make();
            var f = $"fn f({body.Takes}) -> {body.Gives}";
            var written = $"{G}\n{f} where {body.Group} {body.Does}\n";
            void Same(bool holds, string words) => Assert.True(holds, $"seed {seed}: {words}\n{written}");
            string ByHand(Choice k) => $"{By(k, G[..G.IndexOf(" where", StringComparison.Ordinal)] + G[G.IndexOf(" {", StringComparison.Ordinal)..])}\n{By(k, $"{f} {body.Does}")}";
            string Called(Choice k, string name, string? b = null) => By(k, $"fn c({body.Takes}) -> {body.Gives} {{ return {name}({string.Join(", ", body.Parameters.Select(p => $"{p.Name} = {(p.Name == "b" ? b ?? "b" : p.Name)}"))}) }}");
            string Same2(Compiled called, Choice k, Compiled byHand) {
                var a = Code(called).Replace($"@f'{k.Name}", "@f", StringComparison.Ordinal).Replace($"@g'{k.Name}", "@g", StringComparison.Ordinal);
                return a.Contains("@g(", StringComparison.Ordinal) ? Code(byHand)
                    : string.Concat(byHand.Modules.Values.Single().Pir!.Functions.Where(x => x.Name != "g").OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => Printer.Print(new Module("M", Seq<PushBlock>.Empty, new[] { x }))));
            }
            var hand = body.Choices.ToDictionary(k => k, k => FrontLaws.Compile($"raw module M\n{ByHand(k)}\n{Called(k, "f")}\n"));
            var right = body.Choices.Where(k => hand[k].Succeeded).ToList();
            var all = FrontLaws.Compile($"raw module M\n{written}");
            var told = all.Succeeded ? [] : Refused(all, body);
            Same(told.SetEquals(body.Choices.Except(right)), $"by hand it is wrong for {Names(body.Choices.Except(right))}, and with lanes for {Names(told)}: {string.Join('\n', all.Diagnostics)}\n{string.Join('\n', hand.Values.SelectMany(h => h.Diagnostics).Take(2))}");
            refused += body.Choices.Length - right.Count;
            if (right.Count < body.Choices.Length) {
                continue;
            }
            foreach (var k in right) {
                var called = FrontLaws.Compile($"raw module M\n{written}{Called(k, "f")}\n");
                Same(called.Succeeded, $"called for {k.Name}: {string.Join('\n', called.Diagnostics)}");
                var a = Code(called).Replace($"@f'{k.Name}", "@f", StringComparison.Ordinal).Replace($"@g'{k.Name}", "@g", StringComparison.Ordinal);
                var b = Same2(called, k, hand[k]);
                Same(a == b, $"for {k.Name} it comes to other code than by hand:\n{a}\n{b}");
                same++;
                if (k.Lanes > 1) {
                    // `TxN(s)` puts a single number in each lane of `b`, as `(s, s)` written out does.
                    var one = FrontLaws.Compile($"raw module M\n{written}{Called(k, "f", "TxN(s)")}\n");
                    var each = FrontLaws.Compile($"raw module M\n{ByHand(k)}\n{Called(k, "f", $"({string.Join(", ", Enumerable.Repeat("s", k.Lanes))})")}\n");
                    Same(one.Succeeded && each.Succeeded, $"for {k.Name} a single number for `b` is refused: {string.Join('\n', one.Diagnostics.Concat(each.Diagnostics))}");
                    var (x, y) = (Code(one).Replace($"@f'{k.Name}", "@f", StringComparison.Ordinal).Replace($"@g'{k.Name}", "@g", StringComparison.Ordinal), Same2(one, k, each));
                    Same(x == y, $"for {k.Name} a single number for `b` comes to other code than written out for each lane:\n{x}\n{y}");
                    spread++;
                }
                if (PType.Of(k.Kind).Width < 128) {
                    Digest Image(string one, string two) {
                        var c = FrontLaws.Compile($"module K\nexport {one}\nexport {two}\nmodule M\nimport K\nexport {Called(k, "K.f")}\n");
                        Same(c.Succeeded, $"called for {k.Name} from another module: {string.Join('\n', c.Diagnostics)}");
                        return c.Modules["M"].Image;
                    }
                    var (one, two) = (written.Split('\n'), ByHand(k).Split('\n'));
                    Same(Image(one[0], one[1]) == Image(two[0], two[1]), $"for {k.Name} another module that calls it has another image than by hand");
                    crossed++;
                }
            }
        }
        Single(rng, seed, functions);
        Assert.True(functions < 40 || same > functions, $"seed {seed}: only {same} versions of {functions} functions were accepted");
        Assert.True(functions < 40 || spread > functions / 4, $"seed {seed}: a single number filled the lanes of `b` in only {spread} calls");
        Console.WriteLine($"front/formulas: {functions} functions over lanes matched {same} written out ({crossed} cross-module, {spread} with `b` filled from a single number) and {refused} rejected versions");

        static string Names(IEnumerable<Choice> of) => string.Join(", ", of.Select(k => k.Name).Order(StringComparer.Ordinal).DefaultIfEmpty("none"));
    }

    /// <summary>Comparisons past 128 bits that once parted a single number from its version of one lane (seeds 893871, 698743).</summary>
    static readonly (string Plain, string Laned)[] Wide = [
        ("raw module M\nfn f(a: T, b: T, s: T) -> bool where T in signed { return s >= ((b * b)) }\n",
         "raw module M\nfn f(a: TxN, b: TxN, s: T) -> bool where T in signed, N in 1..=1 { return s >= sum((b * b)) }\n"),
        ("raw module M\nfn f(a: T, b: T, s: T) -> bool where T in i32, i64 { return ((abs(a) + s) > ((a * a) * a)) }\n",
         "raw module M\nfn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { return any((abs(a) + s) > ((a * a) * a)) }\n"),
    ];

    /// <summary>Checks that a function of single numbers and its version for one lane accept and refuse the same programs, with the same codes and the same code.</summary>
    static void Single(Random rng, int seed, int functions) {
        // Fixed: seeds 893871 and 698743, where a comparison past 128 bits was accepted for single numbers and refused for one lane.
        foreach (var (plain0, laned0) in Wide) {
            var (one0, two0) = (FrontLaws.Compile(plain0), FrontLaws.Compile(laned0));
            Assert.True(one0.Succeeded && two0.Succeeded, $"one lane and a single number part past 128 bits: {string.Join('\n', one0.Diagnostics.Concat(two0.Diagnostics).Take(3))}\n{plain0}{laned0}");
        }
        var (accepted, refused, owned) = (0, 0, 0);
        const string Types = "T in i8, i16, i32, i64, i128, fixed64, unit64, float32";
        for (var n = 0; n < functions; n++) {
            var own = rng.Next(3) == 0;
            var body = new Maker(rng, own, 2).Make();
            var group = body.Group[..body.Group.IndexOf(", N in", StringComparison.Ordinal)];
            string Module(bool lanes) {
                string Text(string text) {
                    if (lanes) return text;
                    // `sum`, `all` and `any` ask for a vector, unless the module has a function of the name.
                    text = Regex.Replace(Vectors().Replace(Units().Replace(text, "unit(T)"), m => m.Groups[1].Value), @"\bN\b", "1");
                    return Regex.Replace(text, own ? @"\b(all|any)\(" : @"\b(sum|all|any)\(", "(");
                }
                var limits = lanes ? ", N in 1..=1" : "";
                var helper = $"fn g(a: TxN) -> T where {Types}{limits} {{ return {(own ? "clamp(a, 0, 1) / 4" : "sum(max(min(a, 1), 0) / 4)")} }}";
                var mine = own ? $"fn sum(x: TxN) -> T where {Types}{limits} {{ return max(x, 0) / 2 }}\n" : "";
                return $"raw module M\n{Text($"{mine}{helper}\nfn f({body.Takes}) -> {body.Gives} where {group}{limits} {body.Does}")}\n";
            }
            var (plain, laned) = (Module(false), Module(true));
            var (one, two) = (FrontLaws.Compile(plain), FrontLaws.Compile(laned));
            // Compare the codes for each type. How many problems one type has depends on where the first one ends the check.
            var kinds = body.Choices.Select(c => c.Kind.Name).Distinct().ToList();
            string Told(Compiled c) => string.Join(", ", c.All.SelectMany(d => (d.Message.For is { All: false, Parameter: "T" } of ? of.Types : kinds).Select(k => $"{d.Code} for {k}")).Order(StringComparer.Ordinal).Distinct());
            void Same(bool holds, string words) => Assert.True(holds, $"seed {seed}: one lane and a single number part: {words}\n{plain}{laned}");
            Same(Told(one) == Told(two), $"a number is refused with [{Told(one)}], one lane with [{Told(two)}]: {string.Join('\n', one.Diagnostics.Concat(two.Diagnostics).Take(3))}");
            if (own) {
                // The name of a declared function says nothing about what is exact.
                var renamed = FrontLaws.Compile(laned.Replace("sum(x", "adds(x", StringComparison.Ordinal));
                Same(Told(renamed) == Told(two), $"a function `sum` is refused with [{Told(two)}], the same one under the name `adds` with [{Told(renamed)}]: {string.Join('\n', two.Diagnostics.Concat(renamed.Diagnostics).Take(3))}");
                owned++;
            }
            if (!one.Succeeded) {
                refused++;
                continue;
            }
            accepted++;
            foreach (var k in body.Choices.Select(c => c.Kind).Distinct()) {
                string Called(string text, int lanes) {
                    var c = FrontLaws.Compile($"{text}{By(new Choice(k, 1), $"fn c({body.Takes}) -> {body.Gives} {{ return f({string.Join(", ", body.Parameters.Select(p => $"{p.Name} = {p.Name}"))}) }}")}\n");
                    Same(c.Succeeded, $"called for {k.Name}: {string.Join('\n', c.Diagnostics)}");
                    return lanes == 0 ? Code(c) : Regex.Replace(Code(c), @"('\w+?)x1\b", "$1");
                }
                var (a, b) = (Called(plain, 0), Called(laned, 1));
                Same(a == b, $"other code for {k.Name}:\n{a}\n{b}");
            }
        }
        Assert.True(functions < 40 || accepted > functions / 4 && refused > functions / 20, $"seed {seed}: {accepted} accepted and {refused} refused of {functions}, so one side is hardly tried");
        Console.WriteLine($"front/formulas: {accepted} functions of one lane accepted and {refused} refused like those of a single number, {owned} beside a function `sum`");
    }
}
