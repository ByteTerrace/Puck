using System.Text;
using Puck.Pir;

namespace Puck.Laws;

// Tests arbitrary argument and return register permutations across calls: each callee takes 8 `u64` arguments
// and returns 10 values drawn from arguments and constants (including values wider than 32 bits), while callers
// permute arguments. Verified natively and in the interpreter. Callee 0 covers `(1, c, d, b, a, e, f, g, h, 4294967296)`.
public static unsafe class AbiResults {
    const int Words = 8, Given = 10;

    public static void Results() => Run(5, 60, 40);

    public static void Run(int seed, int shapes, int cases) {
        var rng = new Random(seed);
        var text = new StringBuilder("module results\n");
        var picks = new List<string[]>();
        for (var s = 0; s < shapes; s++) {
            string[] pick = s == 0 ? ["#1", "c", "d", "b", "a", "e", "f", "g", "h", "#4294967296"]
                : [.. Enumerable.Range(0, Given).Select(_ => rng.Next(4) == 0 ? $"#{Constant(rng)}" : $"{(char)('a' + rng.Next(Words))}")];
            var order = s == 0 ? Enumerable.Range(0, Words).ToArray() : [.. Enumerable.Range(0, Words).OrderBy(_ => rng.Next())];
            picks.Add(pick);
            var names = Enumerable.Range(0, Words).Select(k => $"%{(char)('a' + k)}").ToArray();
            text.Append($"\nfn @give{s}({string.Join(", ", names.Select(n => n + ": u64"))}) -> ({string.Join(", ", Enumerable.Repeat("u64", Given))}) effect node {{\n");
            var given = new List<string>();
            for (var k = 0; k < Given; k++) {
                if (pick[k].StartsWith('#')) {
                    text.Append($"  %k{k} = const u64 {pick[k][1..]}\n");
                    given.Add($"%k{k}");
                } else {
                    given.Add($"%{pick[k]}");
                }
            }
            text.Append($"  return {string.Join(", ", given)}\n}}\n");
            // Pass `order[k]` as argument `k` so arguments also require register permutation.
            text.Append($"\nfn @take{s}(%self: ptr) -> () effect node {{\n");
            for (var k = 0; k < Words; k++) {
                text.Append($"  %w{k} = load u64, %self + {8 * k}\n");
            }
            var results = Enumerable.Range(0, Given).Select(k => $"%r{k}").ToArray();
            text.Append($"  {string.Join(", ", results)} = call @give{s}({string.Join(", ", order.Select(k => $"%w{k}"))}) -> ({string.Join(", ", Enumerable.Repeat("u64", Given))})\n");
            for (var k = 0; k < Given; k++) {
                text.Append($"  store %r{k}, %self + {8 * (Words + k)}\n");
            }
            text.Append("  return\n}\n");
        }
        var module = Parser.Parse(text.ToString());
        Verifier.Verify(module);
        using var native = Native.Load(module, [.. Enumerable.Range(0, shapes).Select(s => $"take{s}")]);
        for (var s = 0; s < shapes; s++) {
            for (var c = 0; c < cases; c++) {
                var memory = new byte[8 * (Words + Given)];
                for (var k = 0; k < Words; k++) {
                    BitConverter.TryWriteBytes(memory.AsSpan(8 * k), c == 0 ? (ulong)(k + 1) * 0x0101010101010101 : (ulong)rng.NextInt64() ^ (ulong)rng.Next() << 63);
                }
                var machine = (byte[])memory.Clone();
                new Interpreter(module, memory).Call($"take{s}", [0]);
                fixed (byte* m = machine) {
                    native.Call($"take{s}", (nint)m);
                }
                for (var k = 0; k < Given; k++) {
                    var (want, got) = (BitConverter.ToUInt64(memory, 8 * (Words + k)), BitConverter.ToUInt64(machine, 8 * (Words + k)));
                    Assert.True(want == got, $"`give{s}` ({string.Join(", ", picks[s])}): result {k} expected {want}, got native {got} (case {c}, seed {seed})");
                }
            }
        }
        Console.WriteLine($"abi/results: {shapes} callees ({Words} args -> {Given} results), {cases} cases each (seed {seed})");
    }

    static ulong Constant(Random rng) => rng.Next(3) switch { 0 => (ulong)rng.Next(0, 100), 1 => 1UL << rng.Next(32, 64), _ => (ulong)rng.NextInt64() };
}
