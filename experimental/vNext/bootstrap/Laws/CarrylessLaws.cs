using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

public static unsafe class CarrylessLaws {
    [Law("x86/clmul-encoding")]
    public static void Encoding() {
        // Intel SDM vol. 2. The XMM operand is ModRM.reg in both directions, the GPR (or second XMM) is r/m.
        for (var reg = 0; reg < 16; reg++) {
            for (var rm = 0; rm < 16; rm++) {
                var a = new Assembler();
                a.MoveWord((Xmm)reg, (Gpr)rm);
                a.MultiplyCarryless((Xmm)reg, (Xmm)rm);
                a.MoveWord((Gpr)rm, (Xmm)reg);
                a.HighWord((Gpr)rm, (Xmm)reg);
                var rex = (byte)(0x40 + (reg >= 8 ? 4 : 0) + (rm >= 8 ? 1 : 0));
                var wide = (byte)(rex + 8);
                var modrm = (byte)(0xc0 + reg % 8 * 8 + rm % 8);
                Assert.Bytes([
                    0x66, wide, 0x0f, 0x6e, modrm,
                    0x66, .. rex == 0x40 ? Array.Empty<byte>() : [rex], 0x0f, 0x3a, 0x44, modrm, 0,
                    0x66, wide, 0x0f, 0x7e, modrm,
                    0x66, wide, 0x0f, 0x3a, 0x16, modrm, 1,
                ], a.Finish().Code, $"reg {reg}, r/m {rm}");
            }
        }
    }

    [Law("pir/clmul")]
    public static void Basis() {
        const string text = """
            module products

            fn @product(%a: u64, %b: u64) -> (u128) effect pure {
              %p = clmul %a, %b
              return %p
            }
            """;
        var m = Pir.Parser.Parse(text);
        Verifier.Verify(m);
        Assert.Equal(text.ReplaceLineEndings("\n"), Printer.Print(m).Trim(), "clmul reads back");
        var interpreter = new Interpreter(m, []);
        for (var i = 0; i < 64; i++) {
            for (var j = 0; j < 64; j++) {
                Assert.Equal(BigInteger.One << (i + j), interpreter.Call("product", [1UL << i], [1UL << j])[0][0], $"bits {i} and {j}");
            }
        }
        foreach (var word in new[] { "%a", "%b" }) {
            Assert.Refuses("PIR04", () => Verifier.Verify(Pir.Parser.Parse(text.Replace($"{word}: u64", $"{word}: i64", StringComparison.Ordinal))), $"signed {word}");
        }
        Assert.Refuses("PIR11", () => Verifier.Verify(Pir.Parser.Parse(text.Replace("effect pure", "effect gpu", StringComparison.Ordinal))), "gpu clmul");
    }

    [Law("x86/clmul-spills")]
    public static void Spills() {
        // All inputs and both halves of each product stay live together. The same operands also have an ordinary product.
        var all = Enumerable.Range(0, 16);
        var source = new System.Text.StringBuilder("module Products\nexport fn run(p: ptr, q: ptr) {\n");
        foreach (var i in all) {
            source.Append($"  let x{i} = load(u64, p + {8 * i})\n");
        }
        foreach (var i in all) {
            source.Append($"  let a{i} = clmul(x{i}, x{15 - i})\n  let b{i} = mul_wide(x{i}, x{15 - i})\n");
        }
        foreach (var i in all) {
            source.Append($"  store(u128, q + {32 * i}, a{i})\n  store(u128, q + {32 * i + 16}, b{i})\n");
        }
        source.Append("}\n");
        var c = FrontLaws.Compile(source.ToString());
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var m = c.Modules["Products"].Pir!;
        var f = Selector.Select(m, m.Functions.Single(), true, Native.Platform);
        var homes = Allocator.Allocate(f).Homes;
        var products = f.Operations.Where(o => o.Code == Code.MultiplyCarryless).ToArray();
        Assert.Equal(8, products.Length, "only the reversed pairs coalesce");
        Assert.True(products.Any(o => o.Uses.Any(u => u.IsRegister && !homes[u.Register].InRegister)), "a spilled input");
        Assert.True(products.Any(o => o.Defines.All(d => !homes[d].InRegister)), "two spilled halves");
        using var native = Native.Load(m, ["run"]);
        var x = stackalloc ulong[16];
        var got = stackalloc UInt128[32];
        var rng = new Random(17);
        for (var run = 0; run < 64; run++) {
            rng.NextBytes(new Span<byte>(x, 128));
            native.Call("run", (nint)x, (nint)got);
            foreach (var i in all) {
                var (a, b) = (x[i], x[15 - i]);
                var p = UInt128.Zero;
                for (var bit = 0; bit < 64; bit++) {
                    if ((a >> bit & 1) != 0) {
                        p ^= (UInt128)b << bit;
                    }
                }
                Assert.Equal((p, Math.BigMul(a, b)), (got[2 * i], got[2 * i + 1]), $"products of {a} and {b}");
            }
        }
    }

    [Law("front/clmul-arguments")]
    public static void Arguments() {
        // A narrow argument must not change the other argument's literal type, or the proposed repair.
        foreach (var call in new[] { "clmul(3, word)", "clmul(word, 0xFFFFFFFFFFFFFFFF)", "clmul(0xFFFFFFFFFFFFFFFF, word)" }) {
            var source = $"module M\nfn f(word: u32) -> u128 {{ return {call} }}\n";
            var c = FrontLaws.Compile(source);
            Assert.Equal("T001", string.Join(' ', c.Diagnostics.Select(d => d.Code)), call);
            var fixedSource = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
            Assert.Equal(source.Replace(call, call.Replace("word", "u64(word)", StringComparison.Ordinal), StringComparison.Ordinal), fixedSource, call);
            Assert.True(FrontLaws.Compile(fixedSource).Succeeded, $"the repair of {call} checks");
        }
    }

    [Law("front/clmul-passes")]
    public static void Passes() {
        var c = FrontLaws.Compile("""
            module Polynomial
            const both: u128 = clmul(0xFFFFFFFFFFFFFFFF, 0xFFFFFFFFFFFFFFFF)
            state { n: u64 = 3 }
            tick { n = wrap(u64(clmul(n, 7))) }
            fn product(x: u64, y: u64) -> u128 { return clmul(x, y) }
            export fn run(x: u64, p: ptr) {
              var mix = both ^ product(0x8000000000000003, 7)
              for i in 0..4 {
                mix = mix ^ product(load(u64, p + i * 8), x)
              }
              store(u128, p, mix)
            }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var m = c.Modules["Polynomial"].Pir!;
        using var native = Native.Enter([m], ["run"]);
        ulong* words = stackalloc ulong[] { 3, 7, 0x8000000000000001, ulong.MaxValue };
        native.Call("run", 3, (nint)words);
        var sum = 3UL ^ 7 ^ 0x8000000000000001 ^ ulong.MaxValue;
        var want = UInt128.MaxValue / 3 ^ ((UInt128)7 << 63 ^ 9) ^ sum ^ (UInt128)sum << 1;
        Assert.Equal(want, *(UInt128*)words, "front-end and inliner constants, then four products from memory");
    }
}
