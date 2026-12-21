using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Compiler;
using Puck.Compiler.X64;

namespace Puck.Laws;

/// <summary>
/// Laws of a `let` that stands for its expression (design/lets.md). front/lets-corpus: the std and every world give the same images
/// with the rule and with today's (Session.Unstood), so nothing accepted before changes a byte. front/lets-plants: the extraction law
/// fails with each mistake the judges named planted in the compiler (Session.LetsPlant), so it is not blind to them. front/lets-chains: what a
/// chain of standing lets costs grows with its lines.
/// </summary>
static class LetsLaws {
    public static void Corpus() {
        var (modules, same) = (0, 0);
        var folders = Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Order(StringComparer.Ordinal).Prepend(Programs.Standard!);
        foreach (var folder in folders) {
            var files = Files.Find([folder]);
            var root = Files.Root(files);
            Compiled Made(bool unstood) => new Session { Unstood = unstood }.Compile([.. files.Select(f => Files.Read(root, f))], true);
            var (now, before) = (Made(false), Made(true));
            Assert.True(now.Succeeded && before.Succeeded, $"{Path.GetFileName(folder)} is refused: {string.Join('\n', now.All.Concat(before.All).Take(3))}");
            foreach (var (name, product) in before.Modules) {
                modules++;
                Assert.True(now.Modules.TryGetValue(name, out var mine) && mine.Image == product.Image, $"{Path.GetFileName(folder)}: module {name} gives another image with the rule");
                same++;
            }
        }
        Console.WriteLine($"front/lets-corpus: the std and {folders.Count() - 1} worlds, {same} of {modules} module images the same with the rule as without");
    }

    /// <summary>The plants of design/lets.md that the compiler takes by number: comparisons not read exactly (1), `/` and `%` in a ring tree (2),
    /// a `var` read as if it could not change (5), the `else` of an untyped `let` made exact (8), the sum of one lane left out of ring trees (9), and a constant part outside the type, such as `32 - 72` in `u32`, kept from standing (10). Plant 4, W from the first of mixed
    /// types, has no program to change: a sum of mixed types is T001 in a `let` before the rule is reached, so W never comes from them.</summary>
    static readonly (int Plant, string What)[] Plants = [(1, "comparisons not read exactly"), (2, "a quotient in a ring tree"),
        (5, "a var taken as unchanging"), (8, "an else made exact"), (9, "the sum of one lane not a ring tree"),
        (10, "a constant part outside the type kept from standing")];

    public static void Planted() => Planted(Random.Shared.Next(1_000_000));

    public static void Planted(int seed) {
        foreach (var (plant, what) in Plants) {
            ExtractionLaws.Plant = plant;
            var caught = false;
            try {
                ExtractionLaws.Check(new Random(seed), seed, 1);
            } catch (LawFailure) {
                caught = true;
            } finally {
                ExtractionLaws.Plant = 0;
            }
            Assert.True(caught, $"seed {seed}: the extraction law holds with plant {plant} ({what}) in the compiler");
        }
        Console.WriteLine($"front/lets-plants: seed {seed}, the extraction law fails with each of {Plants.Length} plants in the compiler: {string.Join(", ", Plants.Select(p => p.What))}");
    }

    /// <summary>A chain of lets that stand, each of which reads the one before it more than once: its operands' type, each step, what is returned,
    /// and the answer for b and the last let. Where one type holds every let, <paramref name="Held"/> is that type and <paramref name="Typed"/> what is returned when each let says it.</summary>
    sealed record Chain(string What, string Type, string Step, Func<BigInteger, BigInteger> Next, string Result, string Read, Func<BigInteger, BigInteger, BigInteger> Answer, string? Held = null, string? Typed = null);

    /// <summary>How deep the owner asked a chain to stay cheap.</summary>
    const int Deep = 40;
    const uint Else = 7;
    static readonly BigInteger Half = BigInteger.Pow(3, Deep - 1);

    static readonly Chain[] Chains = [
        new("doubled, compared", "u32", "{0} + {0}", x => x + x, "bool", "return {0} > 7 and {0} < 1000000000007", (_, x) => x > 7 && x < 1000000000007 ? 1 : 0, "i128"),
        // Nine times itself at each let: the 40th is a + b times the square of 3 to the 39th, 189 bits.
        new("past 128 bits, compared", "u64", "{0} * 8 + {0}", x => 9 * x, "bool", $"return {{0}} == (a + b) * {Half} * {Half} and {{0}} > b * {Half} * {Half}", (b, x) => x > b * Half * Half ? 1 : 0),
        new("doubled, wrapped", "u32", "{0} + {0}", x => x + x, "u32", "return wrap({0}) ^ wrap({0} + 1)", (_, x) => (x & uint.MaxValue) ^ (x + 1 & uint.MaxValue), "u32"),
        new("doubled, before else", "u32", "{0} + {0}", x => x + x, "u32", "let t: u32 = {0} else {{ return 7 }} return t", (_, x) => x <= uint.MaxValue ? x : Else, "i128", "if {0} > 4294967295 {{ return 7 }} return u32({0})"),
        new("twice itself less itself, compared", "u32", "{0} * 2 - {0}", x => x, "bool", "return {0} > 7 and {0} < 1000000000007", (_, x) => x > 7 && x < 1000000000007 ? 1 : 0, "i128"),
    ];

    /// <summary>The program of a chain <paramref name="depth"/> lets deep. With <paramref name="typed"/>, each let says its type and so names one value.</summary>
    static string Text(Chain c, int depth, bool typed = false) {
        string Value(string of) => !typed ? of : c.Held == c.Type ? $"wrap({of})" : of;
        string Of(string operand) => typed && c.Held != c.Type ? $"{c.Held}({operand})" : operand;
        var says = typed ? $": {c.Held}" : "";
        var lines = Enumerable.Range(2, depth - 1).Select(i => $"let x{i}{says} = {Value(string.Format(CultureInfo.InvariantCulture, c.Step, $"x{i - 1}"))}").Prepend($"let x1{says} = {Value($"{Of("a")} + {Of("b")}")}");
        return $"raw module X\nfn f(a: {c.Type}, b: {c.Type}) -> {c.Result} {{\n{string.Join('\n', lines)}\n{string.Format(CultureInfo.InvariantCulture, typed && c.Typed is { } read ? read : c.Read, $"x{depth}")}\n}}\n";
    }

    static Compiled Made(string text, int plant, StrongBox<long>? binds = null) {
        var made = new Session { LetsPlant = plant, Rebinds = binds }.Compile([new Source("chain.puck", text)], true);
        Assert.True(made.Succeeded, $"a chain of lets is refused: {string.Join('\n', made.All.Take(2))}\n{text}");
        return made;
    }

    /// <summary>What a compile does for a chain: how often it binds a let's expression, and the instructions it lowers to before any pass shares them.</summary>
    static (long Binds, long Lowered) Work(Chain c, int depth, int plant) {
        var count = new StrongBox<long>();
        var made = Made(Text(c, depth), plant, count);
        return (count.Value, Instructions(made.Modules["X"].Pir!.Functions.Single(f => f.Name == "f").Body));

        static long Instructions(Puck.Pir.Region r) => r.Body.Sum(i => 1 + i.Regions.Sum(Instructions));
    }

    public static void Chained() {
        Chained(0);
        ChainsPlanted();
    }

    /// <summary>How much the work may grow when a chain grows fourfold: work that follows the lines grows by 4, and by up to 10 where the later values
    /// need more words than the first ones; work that follows the square of the lines grows by 16.</summary>
    const int Grown = 12;

    /// <summary>Holds the work of a chain to its lines.</summary>
    static void Linear(Chain c, int depth, int plant) {
        var (one, four) = (Work(c, depth, plant), Work(c, 4 * depth, plant));
        Assert.True(four.Binds <= Grown * one.Binds, $"{c.What}: {depth} lets are bound {one.Binds} times and {4 * depth} lets {four.Binds} times");
        Assert.True(four.Lowered <= Grown * one.Lowered, $"{c.What}: {depth} lets lower to {one.Lowered} instructions and {4 * depth} lets to {four.Lowered}");
    }

    static void Chained(int plant) {
        foreach (var c in Chains) {
            // Shallow first, where a cost that doubles with each let still ends.
            Linear(c, 1, plant);
            Linear(c, 2, plant);
            Linear(c, Deep / 4, plant);
            var made = Made(Text(c, Deep), plant);
            using (var native = Native.Load(Inliner.Run(made.Modules["X"].Pir!, ["f"]), ["f"])) {
                foreach (var (a, b) in Cases(c)) {
                    var x = a + b;
                    for (var i = 1; i < Deep; i++) x = c.Next(x);
                    var given = native.Call("f", unchecked((long)(ulong)a), unchecked((long)(ulong)b));
                    Assert.True(given == (long)c.Answer(b, x), $"{c.What}: {Deep} lets of ({a}, {b}) give {given}, not {c.Answer(b, x)}");
                }
            }
            if (c.Held is null) continue;
            var typed = Made(Text(c, Deep, true), plant);
            foreach (var (tier, core) in new[] { (Tier.Low, Zen2.Core), (Tier.Upper, Zen4.Core) }) {
                var (stands, named) = (Price(made, tier, core), Price(typed, tier, core));
                Assert.True(stands.Usual <= named.Usual && stands.Longest <= named.Longest, $"{c.What}: {Deep} lets that stand take {stands} ns on {core.Name}, and {named} where each names one value by its type");
                if (plant == 0) Console.WriteLine($"front/lets-chains: {c.What}, {Deep} deep, {stands.Usual} ns usually on {core.Name}; where each let says its type, {named.Usual} ns");
            }
        }

        static (decimal Usual, decimal Longest) Price(Compiled made, Tier tier, Core core) {
            var m = made.Modules["X"];
            var (usual, longest) = Prices.Priced(made.Modules, m, Linker.Compile(Inliner.Run(m.Pir!, ["f"]), ["f"], false, tier: tier), "f", core);
            return (decimal.Parse(usual, CultureInfo.InvariantCulture), decimal.Parse(longest, CultureInfo.InvariantCulture));
        }

        static IEnumerable<(BigInteger A, BigInteger B)> Cases(Chain c) {
            var most = (BigInteger.One << (c.Type == "u64" ? 64 : 32)) - 1;
            BigInteger[] ends = [0, 1, 3, 7, 8, 1000, most / 2, most - 1, most];
            return ends.SelectMany(a => ends.Select(b => (a, b)));
        }
    }

    /// <summary>The mistakes the law of chains is held to: a let read twice not held in a local (11), and each read binding what it reads again (12).</summary>
    static void ChainsPlanted() {
        foreach (var (plant, what) in new[] { (11, "a let read twice not held"), (12, "each read bound again") }) {
            var caught = false;
            try {
                Chained(plant);
            } catch (LawFailure e) {
                caught = true;
                Console.WriteLine($"front/lets-chains: with plant {plant} ({what}) it fails: {e.Message.Split('\n')[0]}");
            }
            Assert.True(caught, $"front/lets-chains holds with plant {plant} ({what}) in the compiler");
        }
    }
}
