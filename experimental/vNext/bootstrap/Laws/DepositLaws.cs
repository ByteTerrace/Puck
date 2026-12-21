using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// Checks `bits.deposit` and `bits.extract` against `Int.Deposit` and `Int.Extract`.
// - Constant masks: verifies `Lower/Deposits.cs` output in PIR and native code; multiplicative extracts must
//   avoid colliding partial products below the operand width and land all mask bits in the result.
// - Variable masks: Zen 4 (`Tier.Upper`) keeps `pdep`/`pext`; Zen 2 (`Tier.Low`) lowers to a bit loop with neither.
public static class DepositLaws {
    static readonly ulong[] Shapes = [
        0, ulong.MaxValue, 0x5555555555555555, 0xAAAAAAAAAAAAAAAA, 1, 1UL << 63, 0xFF, 0xFFFF0000, 0x0F0F0F0F0F0F0F0F, 0x8040201008040201,
        0x000101010101017E, 0x7E80808080808000, 0x0040201008040200, 0x9249249249249249, 0xFFFFFFFF00000000, 0x00FF00FF00FF00FF,
        0x0001010101010100, 0x0102040810204080, 0x8040201008040201,
    ];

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
        var multiplied = 0;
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
                var looped = variable with { Functions = variable.Functions.Select(Compiler.Deposits.Run).ToArray() };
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
                    var lowered = module with { Functions = module.Functions.Select(Compiler.Deposits.Run).ToArray() };
                    Verifier.Verify(lowered);
                    if (Rewrite.All(lowered.Functions[0].Body).Any(i => i is Deposit)) {
                        wrong.Add($"{op} {type} under {m:X} is not lowered");
                    }
                    // Multiplicative extracts must avoid overlapping partial products below `width` and place every mask bit into the shifted window.
                    var body = Rewrite.All(lowered.Functions[0].Body).ToList();
                    var constant = body.OfType<Const>().ToDictionary(c => c.Result.Name, c => (ulong)c.Lanes[0], StringComparer.Ordinal);
                    if (body.OfType<Binary>().FirstOrDefault(b => b.Op == Arith.Mul) is { } times) {
                        multiplied++;
                        var by = constant.TryGetValue(times.B.Name, out var mb) ? mb : constant[times.A.Name];
                        var shift = body.OfType<Binary>().Where(b => b.Op == Arith.Shr && constant.ContainsKey(b.B.Name)).Select(b => (int)constant[b.B.Name]).Single();
                        var (count, met, landed) = (BitOperations.PopCount(m), new HashSet<int>(), 0);
                        var clean = extracts;
                        for (var a = 0; a < width; a++) {
                            for (var b = 0; b < width; b++) {
                                if ((m >> a & 1) == 0 || (by >> b & 1) == 0 || a + b >= width) continue;
                                clean &= met.Add(a + b);
                                landed += a + b >= shift && a + b < shift + count ? 1 : 0;
                            }
                        }
                        if (!clean || landed != count) {
                            wrong.Add($"{op} {type} under {m:X} multiplies by {by:X} and shifts {shift}, where partial products meet or land among the result's bits");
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
        Console.WriteLine($"x86/deposits: {masks.Length} masks (deposit/extract, u32/u64) matched on Zen 2 loop and Zen 4 pdep/pext; {multiplied} constant-mask extracts multiply cleanly");
    }
}
