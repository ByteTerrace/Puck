using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks generic functions against monomorphic equivalents written out for each type in the constraint.
/// </summary>
/// <remarks>
/// <see cref="Maker"/> generates random generic functions over <c>whole</c>, <c>unsigned</c>, <c>signed</c>, <c>fraction</c>, <c>number</c>,
/// or listed subsets. Compares refused types and normalized PIR with per-type expansions from <see cref="By"/>.
/// Compares cross-module caller image digests only below 128 bits, and excludes <c>float32</c> when <c>T</c> is ranged.
/// <see cref="Bits"/> checks unsigned bit operations against <see cref="BigInteger"/> on sampled inputs.
/// </remarks>
static partial class GenericLaws {
    static readonly Kind[] Whole = [Kind.I8, Kind.I16, Kind.I32, Kind.I64, Kind.I128, Kind.I256, Kind.U8, Kind.U16, Kind.U32, Kind.U64, Kind.U128, Kind.U256];
    static readonly Kind[] Unsigned = [.. Whole.Where(k => !PType.Of(k).IsSigned)], Signed = [.. Whole.Where(k => PType.Of(k).IsSigned)],
        Fraction = [Kind.Fixed64, Kind.Unit64, Kind.Float32], Any = [.. Whole, .. Fraction];

    [GeneratedRegex(@"\b(?:(unsigned|signed|wide|unit|bits|greatest|least)\(T\)|T)(x2)?(?!\w)")]
    private static partial Regex Types();

    /// <summary>The greatest or the least value of an integer type as a literal, or null for another type.</summary>
    static string? Edge(PType t, bool greatest) => !t.IsInt ? null : greatest ? $"{t.Kind.Name}({(BigInteger.One << (t.IsSigned ? t.Width - 1 : t.Width)) - 1})"
        : t.IsSigned ? $"({t.Kind.Name}({1 - (BigInteger.One << (t.Width - 1))}) - 1)" : $"{t.Kind.Name}(0)";

    /// <summary>Substitutes <c>T</c> and type helpers with concrete names for <paramref name="k"/>, or returns null if <paramref name="k"/> lacks a helper.</summary>
    static string? By(Kind k, string text) {
        var (t, missing) = (PType.Of(k), false);
        var by = Types().Replace(text, m => {
            string? name = m.Groups[1].Value switch {
                "" => k.Name, "bits" => $"{t.Width}",
                "greatest" or "least" => Edge(t, m.Groups[1].Value == "greatest"),
                "unit" => t.IsFixed ? "unit64" : t.IsFloat ? "float32" : null,
                _ when !t.IsInt => null,
                "wide" => t.IsWide ? null : $"{(t.IsSigned ? "i" : "u")}{2 * t.Width}",
                var sign => $"{(sign == "signed" ? "i" : "u")}{t.Width}",
            };
            missing |= name is null;
            return name + m.Groups[2].Value;
        });
        return missing ? null : by;
    }

    /// <summary>Generated generic function signature, body, constraint group, candidate kinds, and call arguments.</summary>
    sealed record Body(string Takes, string Does, string Group, Kind[] Kinds, (string Name, string Type, string Given)[] Parameters) {
        public string Print(string name) => $"fn {name}({Takes}) -> T where T in {Group} {Does}";
        public string? Print(string name, Kind k) => By(k, $"fn {name}({Takes}) -> T {Does}");
    }

    /// <summary>Which operations a body may use: those of integers, those of fractions, or only what both have.</summary>
    enum Of { Whole, Fraction, Number }

    sealed class Maker(Random rng, Of kind) {
        readonly bool whole = kind == Of.Whole, number = kind == Of.Number;
        T One<T>(params T[] of) => of[rng.Next(of.Length)];
        string Leaf() => number ? One("a", "a", "b", "b", "0", "1", "3") : whole ? One("a", "a", "b", "b", "0", "1", "3", "T(k)", "T(bits(T))", "greatest(T)", "least(T)", $"{rng.Next(300)}") : One("a", "a", "b", "v.x", "v.y", "0", "1", "0.5", "0.1");
        string Truth(int size) => $"{One("a", "b", Make(size))} {One("<", "<=", "==", ">")} {Make(size)}";

        /// <summary>Generates an expression of type <c>T</c>; it may fail type-checking for some types in the group.</summary>
        public string Make(int size) {
            if (size <= 0) {
                return Leaf();
            }
            string X() => Make(rng.Next(size));
            return number ? rng.Next(12) switch {
                0 => $"({X()} + {X()})", 1 => $"({X()} - {X()})", 2 => $"({X()}) * ({X()})", 3 => $"sat(({X()}) {One("+", "-", "*")} ({X()}))", 4 => $"({X()}) / b", 5 => $"abs({X()})", 6 => $"clamp({X()}, 0, 3)", 7 => $"clamp({X()})",
                8 or 9 => $"{One("min", "max")}({X()}, {X()})", 10 => $"(if {Truth(size - 1)} then {X()} else {X()})", _ => $"g(a = {One("a", "b", $"T({X()})")}, k = k)",
            } : whole ? rng.Next(20) switch {
                0 or 1 => $"wrap({X()} {One("+", "-", "*")} ({X()}))", 2 => $"sat(({X()}) {One("+", "-", "*")} ({X()}))", 3 => $"({X()}) / b", 4 => $"({X()}) % b", 5 => $"(({X()}) {One("&", "|", "^")} ({X()}))",
                6 => $"(({X()}) >> T(k))", 7 => $"({One("a", X())} + {X()})", 8 => $"{One("min", "max")}({X()}, {X()})", 9 => $"(if {Truth(size - 1)} then {X()} else {X()})",
                10 => $"wrap(T((wide(T)({One("a", "b")}) * wide(T)({X()})) >> bits(T)))", 11 => $"wrap(T({One("popcount", "lzcnt", "tzcnt", "isqrt")}(unsigned(T)(a & ~T(0)))))", 12 => $"{One("popcount", "lzcnt", "tzcnt", "isqrt")}({One("a", "b", X())})",
                13 => $"(~({X()}))", 14 => $"wrap(T(signed(T)(b) {One("-", "+")} 1))", 15 => $"clamp({X()}, 0, {One("3", "100", "T(bits(T))", "200")})", 16 => $"g(a = {One("a", "b", $"T({X()})")}, k = k)", 17 => $"T(clamp(wide(T)({One("a", "b")}) * wide(T)({X()})))",
                18 => $"{One("", "T")}(clamp({X()}))", _ => $"wrap(T(bits(T) - k))",
            } : rng.Next(14) switch {
                0 or 1 => $"({X()} + {X()})", 2 => $"({X()} - {X()})", 3 or 4 => $"({X()}) * ({X()})", 5 => $"abs({X()})", 6 => $"clamp({X()}, -1, 1)", 7 => $"(if {Truth(size - 1)} then {X()} else {X()})",
                8 => $"unit(T)(clamp(a, -1, 1)) * ({X()})", 9 => $"sqrt(max({X()}, 0))", 10 => $"({X()}) / b", 11 => $"{One("min", "max")}({X()}, {X()})", 12 => $"clamp({X()})", _ => $"g(a = {One("a", "b", $"T({X()})")}, k = k)",
            };
        }

        public Body Make() {
            // Helper g must type-check for every type in the group so caller failures isolate f.
            var (group, kinds) = number ? ("number", Any) : !whole ? ("fraction", Fraction) : rng.Next(4) switch { 0 => ("whole", Whole), 1 => ("unsigned", Unsigned), 2 => ("signed", Signed), _ => Some() };
            var ranged = whole || rng.Next(2) == 0;
            var b = !ranged ? "T" : whole ? One("T in 1..", "T in 1..", "T in 1..=100") : "T in 1..";
            var parts = (Takes: $"a: T, b: {b}, k: u32 in 0..bits(T)", Parameters: new List<(string, string, string)> { ("a", "T", One("a", "a", "1")), ("b", "T", One("b", "b", whole ? "3" : "1")), ("k", "u32", "k") });
            if (kind == Of.Fraction) {
                parts.Takes += ", v: Tx2";
                parts.Parameters.Add(("v", "Tx2", One("v", "(1, 0)")));
            }
            var gives = Make(rng.Next(1, 5));
            var does = rng.Next(4) switch {
                0 => $"{{ let q{One("", ": T")} = {Make(2)} return {One("q", $"min(q, {gives})")} }}",
                1 when whole => $"{{ var s: T = {Make(1)} for i in 0..bits(T) {{ s = s ^ (({Make(1)}) >> T(i)) }} return {One("s", $"max({gives}, s)")} }}",
                2 => $"{{ if {Truth(1)} {{ return {Make(1)} }} return {gives} }}",
                _ => $"{{ return {gives} }}",
            };
            // Range constraints prove nothing for float32, so drop float32 when ranged is true.
            return new(parts.Takes, does, group, [.. kinds.Where(k => !ranged || k != Kind.Float32)], [.. parts.Parameters]);

            (string, Kind[]) Some() {
                Kind[] of = [.. Whole.Where(_ => rng.Next(3) == 0).DefaultIfEmpty(Kind.U32)];
                return (string.Join(", ", of.Select(k => k.Name)), of);
            }
        }
    }

    static (Body, string G, Func<Kind, string?> By) Made(Random rng) {
        var kind = rng.Next(4) switch { 0 => Of.Fraction, 1 => Of.Number, _ => Of.Whole };
        var body = new Maker(rng, kind).Make();
        // Valid for every type in the group; called using the caller's type parameter T.
        var g = kind == Of.Whole ? "fn g(a: T, k: u32) -> T where T in whole { return a ^ T(bits(T) & 127 & k & 7) }"
            : kind == Of.Number ? "fn g(a: T, k: u32) -> T where T in number { return min(a, 1) }" : "fn g(a: T, k: u32) -> T where T in fraction { return a * 0.5 }";
        return (body, g, k => By(k, g[..g.IndexOf(" where", StringComparison.Ordinal)] + g[g.IndexOf(" {", StringComparison.Ordinal)..]));
    }

    static string Called(Body body, string name, Kind k) => By(k, $"fn c({string.Join(", ", body.Parameters.Select(p => $"{p.Name}: {(p.Name == "b" && body.Takes.Contains("b: T in", StringComparison.Ordinal) ? Regex.Match(body.Takes, "b: ([^,]*)").Groups[1].Value : p.Name == "k" ? "u32 in 0..bits(T)" : p.Type)}"))}) -> T {{ return {name}({string.Join(", ", body.Parameters.Select(p => $"{p.Name} = {p.Given}"))}) }}")!;

    static string Code(Compiled c) => string.Concat(c.Modules.Values.Single().Pir!.Functions.OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => Printer.Print(new Module("M", Seq<PushBlock>.Empty, new[] { f }))));

    /// <summary>Collects types named by diagnostics, counting all candidates for an unqualified diagnostic.</summary>
    static HashSet<string> Refused(Compiled c, Body body) => [.. c.All.SelectMany(d => d.Message.For is { All: false } of ? of.Types : body.Kinds.Select(k => k.Name))];

    public static void Check(Random rng, int seed, int functions) {
        var (same, refused, crossed) = (0, 0, 0);
        for (var n = 0; n < functions; n++) {
            var (body, g, by) = Made(rng);
            var written = $"{g}\n{body.Print("f")}\n";
            void Same(bool holds, string words) => Assert.True(holds, $"seed {seed}: {words}\n{written}");
            var hand = body.Kinds.ToDictionary(k => k, k => body.Print("f", k) is { } f ? FrontLaws.Compile($"raw module M\n{by(k)}\n{f}\n{Called(body, "f", k)}\n") : null);
            var right = hand.Where(h => h.Value is { Succeeded: true }).Select(h => h.Key).ToList();
            var all = FrontLaws.Compile($"raw module M\n{written}");
            var told = all.Succeeded ? [] : Refused(all, body);
            Same(told.SetEquals(body.Kinds.Except(right).Select(k => k.Name)), $"by hand it is wrong for {string.Join(", ", body.Kinds.Except(right).Select(k => k.Name).DefaultIfEmpty("none"))}, and with T for {string.Join(", ", told.DefaultIfEmpty("none"))}: {string.Join('\n', all.Diagnostics)}");
            refused += body.Kinds.Length - right.Count;
            if (right.Count == 0) {
                continue;
            }
            // Keep the group by name where every type fits, so that a type missing from it is found by its call.
            var fit = right.Count == body.Kinds.Length ? written : written.Replace($"T in {body.Group} {{", $"T in {string.Join(", ", right.Select(k => k.Name))} {{", StringComparison.Ordinal);
            foreach (var k in right) {
                var called = FrontLaws.Compile($"raw module M\n{fit}{Called(body, "f", k)}\n");
                Same(called.Succeeded, $"called for {k.Name}: {string.Join('\n', called.Diagnostics)}");
                var (a, b) = (Code(called).Replace($"@f'{k.Name}", "@f", StringComparison.Ordinal).Replace($"@g'{k.Name}", "@g", StringComparison.Ordinal), Code(hand[k]!));
                // Monomorphic module retains g even when unused; strip it before comparing PIR.
                b = a.Contains("@g(", StringComparison.Ordinal) ? b : string.Concat(hand[k]!.Modules.Values.Single().Pir!.Functions.Where(f => f.Name != "g").OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => Printer.Print(new Module("M", Seq<PushBlock>.Empty, new[] { f }))));
                Same(a == b, $"for {k.Name} it comes to other code than by hand:\n{a}\n{b}");
                same++;
                // Cross-module generic instantiations must match monomorphic image digests; 128-bit types cannot cross module boundaries.
                if (PType.Of(k).Width < 128) {
                    Digest Image(string one, string two) {
                        var c = FrontLaws.Compile($"module K\nexport {one}\nexport {two}\nmodule M\nimport K\nexport {Called(body, "K.f", k)}\n");
                        Same(c.Succeeded, $"called for {k.Name} from another module: {string.Join('\n', c.Diagnostics)}");
                        return c.Modules["M"].Image;
                    }
                    Same(Image(fit.Split('\n')[0], fit.Split('\n')[1]) == Image(by(k)!, body.Print("f", k)!), $"for {k.Name} another module that calls it has another image than by hand");
                    crossed++;
                }
            }
        }
        Console.WriteLine($"front/formulas: {functions} generic functions matched {same} monomorphic expansions ({crossed} cross-module) and {refused} rejected types");
    }

    static readonly (string Name, Func<BigInteger, int, BigInteger> Right)[] Counts = [
        ("popcount", (n, _) => Enumerable.Range(0, Int.Width(Kind.U256)).Count(i => !(n >> i).IsEven)),
        ("lzcnt", (n, width) => Enumerable.Range(0, width).TakeWhile(i => (n >> (width - 1 - i)).IsEven).Count()),
        ("tzcnt", (n, width) => Enumerable.Range(0, width).TakeWhile(i => (n >> i).IsEven).Count()),
        ("isqrt", (n, _) => Root(n)),
    ];

    static BigInteger Root(BigInteger n) {
        var (low, high) = (BigInteger.Zero, BigInteger.One << (Int.Width(Kind.U256) / 2 + 1));
        while (high - low > 1) {
            var middle = (low + high) / 2;
            (low, high) = middle * middle <= n ? (middle, high) : (low, middle);
        }
        return low;
    }

    /// <summary>Checks <c>popcount</c>, <c>lzcnt</c>, <c>tzcnt</c>, and <c>isqrt</c> across all unsigned types in native code, interpreter, and constant folding.</summary>
    public static void Bits(Random rng, int seed) {
        var (text, known) = (new StringBuilder("raw module Counts\n"), new List<(string Name, Kind Kind, BigInteger N)>());
        foreach (var (name, _) in Counts) {
            text.Append($"fn {name}_of(x: T) -> T where T in unsigned {{ return {name}(x) }}\n");
            foreach (var k in Unsigned) {
                var n = Any(PType.Of(k).Width);
                known.Add((name, k, n));
                // A number is passed as four 64-bit words. What `isqrt` gives for `u256` is compared by its lowest word.
                text.Append($"fn {name}_{k.Name}(top: u64, third: u64, high: u64, low: u64) -> u64 {{ let x: {k.Name} = {(k == Kind.U256 ? "(u256(top) << 192) | (u256(third) << 128) | (u256(high) << 64) | u256(low)" : k == Kind.U128 ? "(u128(high) << 64) | u128(low)" : $"wrap({k.Name}(low))")} return wrap(u64({name}_of(x = x))) }}\n");
                text.Append($"const {name}_{k.Name}_known: {k.Name} = {name}_of(x = {k.Name}({n}))\nfn {name}_{k.Name}_folded() -> u64 {{ return wrap(u64({name}_{k.Name}_known)) }}\n");
                text.Append($"fn {name}_{k.Name}_bare() -> u64 {{ return wrap(u64({name}({k.Name}({n})))) }}\n");
            }
        }
        var made = FrontLaws.Compile($"{text}");
        Assert.True(made.Succeeded, $"`Counts` module failed to compile:\n{string.Join('\n', made.Diagnostics)}");
        var product = made.Modules["Counts"];
        string[] roots = [.. known.SelectMany(k => new[] { $"{k.Name}_{k.Kind.Name}", $"{k.Name}_{k.Kind.Name}_folded", $"{k.Name}_{k.Kind.Name}_bare" })];
        using var native = Native.Load(Compiler.Inliner.Run(product.Pir!, roots), roots);
        var believed = new Interpreter(Lowering.Believed(product.Symbol!).Module, []);
        foreach (var ((name, right), k) in Counts.SelectMany(c => Unsigned.Select(k => (c, k)))) {
            var (width, entry) = (PType.Of(k).Width, $"{name}_{k.Name}");
            for (var run = 0; run < 40; run++) {
                var n = Any(width);
                var words = Enumerable.Range(0, PType.WideWords).Select(w => (ulong)(n >> 64 * (PType.WideWords - 1 - w) & ulong.MaxValue)).ToArray();
                var (want, code, read) = ((ulong)(right(n, width) & ulong.MaxValue), (ulong)native.Call(entry, [.. words.Select(w => (long)w)]), believed.Call(entry, [.. words.Select(w => new BigInteger[] { w })])[0][0]);
                Assert.True(code == want && read == want, $"seed {seed}: {name}({k.Name} {n}) expected {want}, got native {code} and interpreter {read}");
            }
            var of = known.First(x => x.Name == name && x.Kind == k).N;
            foreach (var way in new[] { "folded", "bare" }) {
                Assert.True((ulong)native.Call($"{entry}_{way}") == (ulong)(right(of, width) & ulong.MaxValue), $"seed {seed}: {way} {name}({k.Name} {of}) expected {right(of, width)}, repeat call returned {(ulong)native.Call($"{entry}_{way}")}");
            }
        }

        // Sample powers of two, squares and neighbors, maximum values, and random bit widths.
        BigInteger Any(int width) {
            var bits = rng.Next(width + 1);
            var of = (((BigInteger)rng.NextInt64() << 63) | rng.NextInt64()) << 2 | rng.Next(4);
            of &= (BigInteger.One << bits) - 1;
            var root = Root(of);
            var n = rng.Next(5) switch { 0 => (BigInteger.One << bits) + rng.Next(-1, 2), 1 or 2 => (root * root) + rng.Next(-1, 2), 3 => (BigInteger.One << width) - 1 - rng.Next(3), _ => of };
            return BigInteger.Min(BigInteger.Max(n, 0), (BigInteger.One << width) - 1);
        }
    }
}
