using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// x86/deposits: bits.deposit and bits.extract mean what Int.Deposit and Int.Extract say, one bit at a time.
// - Under a constant mask, the operations Lower/Deposits.cs makes in their place give the same, as PIR in the interpreter and as code.
// - Under a variable mask, pdep and pext give the same as code at the upper end; at the low end, the loop over the mask's set bits gives the
//   same as PIR and as code, and no pdep or pext is left.
public static class DepositLaws {
    static readonly ulong[] Shapes = [
        0, ulong.MaxValue, 0x5555555555555555, 0xAAAAAAAAAAAAAAAA, 1, 1UL << 63, 0xFF, 0xFFFF0000, 0x0F0F0F0F0F0F0F0F, 0x8040201008040201,
        0x000101010101017E, 0x7E80808080808000, 0x0040201008040200, 0x9249249249249249, 0xFFFFFFFF00000000, 0x00FF00FF00FF00FF,
    ];

    public static void Deposits() => Run(1, 24);

    public static void Sample(int seed) => Run(seed, 8);

    public static void Run(int seed, int drawn) {
        var rng = new Random(seed);
        // Drawn masks: sparse (three words anded), dense (two ored) and even.
        ulong Word() => (ulong)rng.NextInt64() << 1 ^ (ulong)rng.Next(2);
        var masks = Shapes.Concat(Enumerable.Range(0, drawn).Select(i => (i % 3) switch {
            0 => Word() & Word() & Word(),
            1 => Word() | Word(),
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
                // A variable mask: the instruction itself at the upper end, as code; at the low end the loop over its set bits, as PIR and as
                // code, with no pdep or pext left.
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
                        wrong.Add($"{op} {type} under a variable mask at the {tier} tier {(held ? "keeps" : "has no")} pdep or pext");
                    }
                    using var native = Native.Load(variable, ["g"], tier: tier);
                    foreach (var m in masks.Select(m => m & all)) {
                        foreach (var x in Inputs()) {
                            var code = (ulong)native.Call("g", (long)x, (long)m) & all;
                            var pir = tier == Tier.Low ? (ulong)new Interpreter(looped, new byte[8]).Call("g", [[x], [m]])[0][0] : code;
                            if (code != Meant(extracts, x, m) || pir != Meant(extracts, x, m)) {
                                wrong.Add($"{op} {type} {x:X} under {m:X} at the {tier} tier gives {Meant(extracts, x, m):X}; as PIR {pir:X} and as code {code:X}");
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
                    using var native = Native.Load(module, ["f"]);
                    foreach (var x in Inputs()) {
                        var meant = Meant(extracts, x, m);
                        var pir = new Interpreter(lowered, new byte[8]).Call("f", [x])[0][0];
                        var code = (ulong)native.Call("f", (long)x) & all;
                        if (pir != meant || code != meant) {
                            wrong.Add($"{op} {type} {x:X} under {m:X} gives {meant:X}; lowered, as PIR {pir:X} and as code {code:X}");
                        }
                    }
                }
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join("\n", wrong.Take(12))}");
        Console.WriteLine($"x86/deposits: {masks.Length} masks, deposit and extract, u32 and u64: lowered as PIR and as code, the loop at the low end and pdep and pext at the upper, give what they mean");
    }
}
