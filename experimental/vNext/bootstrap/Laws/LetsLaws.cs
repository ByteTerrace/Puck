using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Compiler;
using Puck.Compiler.X64;

namespace Puck.Laws;

/// <summary>
/// Checks deferred `let` bindings (`design/lets.md`). `front/lets-plants` confirms <see cref="ExtractionLaws"/>
/// catches each fault-injection selector in <c>Session.LetsPlant</c>. `front/lets-chains` confirms chained deferred
/// bindings scale linearly in compile work and never run slower than explicitly typed bindings.
/// </summary>
static class LetsLaws {
    /// <summary>Fault-injection selectors in <c>Session.LetsPlant</c> (selector 4 has no valid test program because mixed-type sums already fail with <c>T001</c>).</summary>
    static readonly (int Plant, string What)[] Plants = [(1, "comparisons not read exactly"), (2, "a quotient in an arithmetic expression"),
        (5, "a var taken as unchanging"), (8, "an else made exact"), (9, "the sum of one lane not an arithmetic expression"),
        (10, "a constant part outside the type kept from deferring")];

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
            Assert.True(caught, $"seed {seed}: extraction test passed with injected fault {plant} ({what})");
        }
        Console.WriteLine($"front/lets-plants: seed {seed}, extraction test caught {Plants.Length} injected faults: {string.Join(", ", Plants.Select(p => p.What))}");
    }

    /// <summary>Chain of deferred bindings where each step references the previous binding more than once.</summary>
    sealed record Chain(string What, string Type, string Step, Func<BigInteger, BigInteger> Next, string Result, string Read, Func<BigInteger, BigInteger, BigInteger> Answer, string? Held = null, string? Typed = null);

    /// <summary>Chain length tested for linear scaling and runtime cost.</summary>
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

    /// <summary>Generates a chain of <paramref name="depth"/> bindings; when <paramref name="typed"/> is true, each binding is explicitly typed.</summary>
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

    /// <summary>Counts binding evaluations and lowered PIR instruction count for a chain of <paramref name="depth"/> bindings.</summary>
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

    /// <summary>Maximum growth factor when chain length quadruples (4x for linear work, up to 10x as bigint widths grow, vs. 16x for quadratic).</summary>
    const int Grown = 12;

    /// <summary>Asserts binding work and lowered instruction count scale below <see cref="Grown"/>x when chain length quadruples.</summary>
    static void Linear(Chain c, int depth, int plant) {
        var (one, four) = (Work(c, depth, plant), Work(c, 4 * depth, plant));
        Assert.True(four.Binds <= Grown * one.Binds, $"{c.What}: {depth} lets are bound {one.Binds} times and {4 * depth} lets {four.Binds} times");
        Assert.True(four.Lowered <= Grown * one.Lowered, $"{c.What}: {depth} lets lower to {one.Lowered} instructions and {4 * depth} lets to {four.Lowered}");
    }

    static void Chained(int plant) {
        foreach (var c in Chains) {
            // Run shallow depths first so exponential regressions terminate quickly.
            Linear(c, 1, plant);
            Linear(c, 2, plant);
            Linear(c, Deep / 4, plant);
            var made = Made(Text(c, Deep), plant);
            using (var native = Native.Load(Inliner.Run(made.Modules["X"].Pir!, ["f"]), ["f"])) {
                foreach (var (a, b) in Cases(c)) {
                    var x = a + b;
                    for (var i = 1; i < Deep; i++) x = c.Next(x);
                    var given = native.Call("f", unchecked((long)(ulong)a), unchecked((long)(ulong)b));
                    Assert.True(given == (long)c.Answer(b, x), $"{c.What}: {Deep} bindings for ({a}, {b}) returned {given}, expected {c.Answer(b, x)}");
                }
            }
            if (c.Held is null) continue;
            var typed = Made(Text(c, Deep, true), plant);
            foreach (var (tier, core) in new[] { (Tier.Low, Zen2.Core), (Tier.Upper, Zen4.Core) }) {
                var (stands, named) = (Price(made, tier, core), Price(typed, tier, core));
                Assert.True(stands.Usual <= named.Usual && stands.Longest <= named.Longest, $"{c.What}: {Deep} deferred bindings estimate {stands} ns on {core.Name} vs. {named} ns when explicitly typed");
                if (plant == 0) Console.WriteLine($"front/lets-chains: {c.What}, depth {Deep}: {stands.Usual} ns deferred vs. {named.Usual} ns typed on {core.Name}");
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

    /// <summary>Verifies <see cref="Chained(int)"/> catches fault-injection selectors 11 and 12.</summary>
    static void ChainsPlanted() {
        foreach (var (plant, what) in new[] { (11, "a let read twice not held"), (12, "each read bound again") }) {
            var caught = false;
            try {
                Chained(plant);
            } catch (LawFailure e) {
                caught = true;
                Console.WriteLine($"front/lets-chains: injected fault {plant} ({what}) failed as expected: {e.Message.Split('\n')[0]}");
            }
            Assert.True(caught, $"front/lets-chains passed with injected fault {plant} ({what})");
        }
    }
}
