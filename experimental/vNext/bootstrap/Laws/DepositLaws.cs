using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// Checks `bits.deposit` and `bits.extract` against `Int.Deposit` and `Int.Extract`.
// - Constant masks: verifies every way that `src/compiler/deposits.puck` has for a mask, chosen or not, in PIR, and the chosen one in native code.
// - Variable masks: Zen 4 (`Tier.Upper`) keeps `pdep`/`pext`; Zen 2 (`Tier.Low`) lowers to a bit loop with neither.
public static class DepositLaws {
    static readonly ulong[] Shapes = [
        0, ulong.MaxValue, 0x5555555555555555, 0xAAAAAAAAAAAAAAAA, 1, 1UL << 63, 0xFF, 0xFFFF0000, 0x0F0F0F0F0F0F0F0F, 0x8040201008040201,
        0x000101010101017E, 0x7E80808080808000, 0x0040201008040200, 0x9249249249249249, 0xFFFFFFFF00000000, 0x00FF00FF00FF00FF,
        0x0001010101010100, 0x0102040810204080, 0x1249249249249249, 0x6DB6DB6DB6DB6DB6, 0x1084210842108421, 0x00F8FCF8,
    ];

    /// <summary><c>Deposits.Way</c> from 1.</summary>
    static readonly string[] Ways = ["runs", "steps", "product", "square"];

    public static void Deposits() => Run(1, 24);

    public static void Sample(int seed) => Run(seed, 8);

    public static void Run(int seed, int drawn) {
        var rng = new Random(seed);
        // Drawn masks: sparse (three words anded), dense (two ored), even, and bits at a stride, as a file or a diagonal has them.
        ulong Word() => (ulong)rng.NextInt64() << 1 ^ (ulong)rng.Next(2);
        ulong Strided() {
            var (stride, at, m) = (rng.Next(3, 10), rng.Next(0, 16), 0UL);
            for (var n = rng.Next(2, 9); n > 0 && at < 64; n--, at += stride) m |= 1UL << at;
            return m;
        }
        var forms = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var masks = Shapes.Concat(Enumerable.Range(0, drawn).Select(i => (i % 4) switch {
            0 => Word() & Word() & Word(),
            1 => Word() | Word(),
            2 => Strided(),
            _ => Word(),
        })).ToArray();
        var wrong = new List<string>();
        foreach (var width in new[] { 32, 64 }) {
            var type = width == 64 ? "u64" : "u32";
            var all = width == 64 ? ulong.MaxValue : uint.MaxValue;
            ulong[] Inputs() => [0, all, 0x5555555555555555 & all, 1, .. Enumerable.Range(0, 12).Select(_ => (ulong)rng.NextInt64() * 2 + (ulong)rng.Next(2) & all)];
            BigInteger Meant(bool extracts, ulong x, ulong m) => extracts ? Formats.Int.Extract(width == 64 ? Formats.Kind.U64 : Formats.Kind.U32, x, m)
                : Formats.Int.Deposit(width == 64 ? Formats.Kind.U64 : Formats.Kind.U32, x, m);
            foreach (var extracts in new[] { false, true }) {
                var op = extracts ? "bits.extract" : "bits.deposit";
                // Variable masks emit `pdep`/`pext` on Zen 4 (`Tier.Upper`) and a bit loop on Zen 2 (`Tier.Low`).
                var variable = Pir.Parser.Parse($"module v\nfn @g(%x: {type}, %m: {type}) -> ({type}) effect node {{\n  %r = {op} %x, %m\n  return %r\n}}\n");
                Verifier.Verify(variable);
                var looped = variable with { Functions = variable.Functions.Select(f => Rows.Deposited(f)).ToArray() };
                Verifier.Verify(looped);
                foreach (var tier in new[] { Tier.Upper, Tier.Low }) {
                    var text = Linker.Compile(variable, ["g"], false, tier: tier).Text;
                    var held = false;
                    for (var at = 0; at < text.Length; at = Instruction.Read(text, at).Next) {
                        held |= Instruction.Read(text, at) is { Map: 2, Opcode: 0xF5, Prefix: 0xF2 or 0xF3 };
                    }
                    if (held != (tier == Tier.Upper)) {
                        wrong.Add($"{op} {type} variable mask on {tier} {(held ? "unexpectedly kept" : "is missing")} `pdep`/`pext`");
                    }
                    using var native = Native.Load(variable, ["g"], tier: tier);
                    foreach (var m in masks.Select(m => m & all)) {
                        foreach (var x in Inputs()) {
                            var code = (ulong)native.Call("g", (long)x, (long)m) & all;
                            var pir = tier == Tier.Low ? (ulong)new Interpreter(looped, new byte[8]).Call("g", [[x], [m]])[0][0] : code;
                            if (code != Meant(extracts, x, m) || pir != Meant(extracts, x, m)) {
                                wrong.Add($"{op} {type} {x:X} mask {m:X} on {tier}: expected {Meant(extracts, x, m):X}, got PIR {pir:X}, native {code:X}");
                            }
                        }
                    }
                }
                // Each constant mask: the lowered operations, as PIR and as code.
                foreach (var m in masks.Select(m => m & all).Distinct()) {
                    var module = Pir.Parser.Parse($"module c\nfn @f(%x: {type}) -> ({type}) effect node {{\n  %m = const {type} {m}\n  %r = {op} %x, %m\n  return %r\n}}\n");
                    Verifier.Verify(module);
                    var lowered = module with { Functions = module.Functions.Select(f => Rows.Deposited(f)).ToArray() };
                    Verifier.Verify(lowered);
                    if (Rewrite.All(lowered.Functions[0].Body).Any(i => i is Deposit)) {
                        wrong.Add($"{op} {type} under {m:X} is not lowered");
                    }
                    if (m != 0) {
                        // A source of which nothing is known, one that has only the bits that are taken, and one that has a few beside them.
                        foreach (var given in extracts ? new[] { all, m, m | m << 1 & all } : [all, Low(m), Low(m) << 3 & all | 7]) {
                            foreach (var half in new[] { false, true }) {
                                var narrow = half ? "  %w = wrap u16, %r\n  return %w\n" : "  return %r\n";
                                var asked = Pir.Parser.Parse($"module w\nfn @f(%x: {type}) -> ({(half ? "u16" : type)}) effect node {{\n  %g = const {type} {given}\n  %y = and %x, %g\n  %m = const {type} {m}\n  %r = {op} %y, %m\n{narrow}}}\n");
                                for (var way = 1; way <= Ways.Length; way++) {
                                    var alone = asked with { Functions = asked.Functions.Select(f => Rows.Deposited(f, (uint)way)).ToArray() };
                                    if (Rewrite.All(alone.Functions[0].Body).Any(i => i is Deposit)) continue;
                                    forms[Ways[way - 1]] = forms.GetValueOrDefault(Ways[way - 1]) + 1;
                                    if (Wrong(alone, width, extracts, m, given, half ? 0xFFFF : all, x => Meant(extracts, x, m)) is { } why) {
                                        wrong.Add($"{op} {type} under {m:X} as {Ways[way - 1]}, for a source within {given:X}{(half ? " and readers of 16 bits" : "")}: {why}");
                                    }
                                }
                            }
                        }
                    }
                    if (extracts && BitOperations.PopCount(m) is > 0 and < 32 and var kept) {
                        // As `u32(extract(x, m))` comes out of the checker: the claim that it fits stands before the conversion.
                        var narrow = Pir.Parser.Parse($"module n\nfn @f(%x: {type}) -> (u16) effect node {{\n  %m = const {type} {m}\n  %r = {op} %x, %m\n  %p = prove %r, 0, {(1UL << kept) - 1}\n  %w = wrap u16, %p\n  return %w\n}}\n");
                        var plain = narrow with { Functions = narrow.Functions.Select(f => Rows.Deposited(f)).ToArray() };
                        Verifier.Verify(plain);
                        foreach (var x in Inputs()) {
                            if (new Interpreter(plain, new byte[8]).Call("f", [x])[0][0] is var got && got != (Meant(true, x, m) & 0xFFFF)) wrong.Add($"{op} {type} {x:X} mask {m:X}, claimed to fit and wrapped: got {got:X}");
                        }
                    }
                    using var native = Native.Load(module, ["f"]);
                    // Each bit of the mask alone, so a bit that lands in another's place is seen.
                    foreach (var x in Inputs().Concat(Enumerable.Range(0, width).Where(b => (m >> b & 1) != 0).Select(b => 1UL << b))) {
                        var meant = Meant(extracts, x, m);
                        var pir = new Interpreter(lowered, new byte[8]).Call("f", [x])[0][0];
                        var code = (ulong)native.Call("f", (long)x) & all;
                        if (pir != meant || code != meant) {
                            wrong.Add($"{op} {type} {x:X} mask {m:X}: expected {meant:X}, got lowered PIR {pir:X}, native {code:X}");
                        }
                    }
                }
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join("\n", wrong.Take(12))}");
        Console.WriteLine($"x86/deposits: {masks.Length} masks (deposit/extract, u32/u64) matched on Zen 2 loop and Zen 4 pdep/pext; for constant masks {string.Join(", ", forms.Select(f => $"{f.Value} {f.Key}"))}, each proved bit by bit");
    }

    static ulong Low(ulong mask) => BitOperations.PopCount(mask) is var n && n == 64 ? ulong.MaxValue : (1UL << n) - 1;

    /// <summary>
    /// Returns what is wrong with one form, or null. Shifts, <c>and</c> and <c>or</c> do to each bit of the source the same whatever the others are, so running each bit alone proves
    /// them for every source. A multiplication does so too if no two of its partial products meet, which is asked beside it.
    /// </summary>
    static string? Wrong(Module alone, int width, bool extracts, ulong mask, ulong given, ulong wanted, Func<ulong, BigInteger> meant) {
        Verifier.Verify(alone);
        var body = alone.Functions[0].Body.Body;
        if (body.FirstOrDefault(i => i is not (Const or Conversion or Return or MultiplyWide { Carryless: true } or Binary { Op: Arith.Shl or Arith.Shr or Arith.And or Arith.Or or Arith.Mul })) is { } other) return $"it has a {other.GetType().Name}";
        for (var b = 0; b < width; b++) {
            var x = given & 1UL << b;
            if ((new Interpreter(alone, new byte[8]).Call("f", [x])[0][0] & wanted) is var got && got != (meant(x) & wanted)) return $"{x:X} gives {got:X}, not {meant(x):X}";
        }
        if (body.OfType<Binary>().FirstOrDefault(b => b.Op == Arith.Mul) is not { } times) return null;
        var by = (ulong)body.OfType<Const>().Single(c => c.Result.Name == times.B.Name).Lanes[0];
        var (source, met) = (extracts ? mask & given : Low(mask) & given, new HashSet<int>());
        for (var a = 0; a < width; a++) {
            for (var b = 0; b < width; b++) {
                if ((source >> a & 1) != 0 && (by >> b & 1) != 0 && a + b < width && !met.Add(a + b)) return $"two partial products of the multiplication by {by:X} meet at bit {a + b}";
            }
        }
        return null;
    }
}
