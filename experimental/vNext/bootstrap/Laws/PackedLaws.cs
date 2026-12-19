using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>A CPU <c>vec4&lt;u32&gt;</c> in one xmm register: every operation, every way to put lanes together, and what calls and full frames do to it.</summary>
public static unsafe class PackedLaws {
    static void Agree(Module m, string function, int size, int runs, int seed, string what) {
        using var native = Native.Load(m, [function]);
        var rng = new Random(seed);
        for (var run = 0; run < runs; run++) {
            var memory = new byte[size];
            rng.NextBytes(memory);
            if (run % 3 == 0) {
                // Words that are small, equal or at an end, which random ones never are.
                for (var i = 0; i + 4 <= size; i += 4) {
                    BitConverter.GetBytes(rng.Next(5) switch { 0 => 0u, 1 => uint.MaxValue, 2 => 0x80000000u, 3 => (uint)rng.Next(40), _ => (uint)rng.NextInt64() }).CopyTo(memory, i);
                }
            }
            var machine = (byte[])memory.Clone();
            new Interpreter(m, memory).Call(function, [0]);
            fixed (byte* at = machine) {
                native.Call(function, (nint)at);
            }
            Assert.Bytes(memory, machine, $"{what}, run {run}");
        }
    }

    static Module Parsed(string text) {
        var m = Pir.Parser.Parse(text);
        Verifier.Verify(m);
        return m;
    }

    /// <summary>Each operation on vectors, on a vector and a scalar either way round, by a constant and not, with and without the vector's own form.</summary>
    [Law("x86/packed")]
    public static void Operations() {
        var s = new StringBuilder("module packed\n\nfn @all(%p: ptr) -> () effect node {\n  %a = load vec4<u32>, %p + 0\n  %b = load vec4<u32>, %p + 16\n  %s = load u32, %p + 32\n  %c = const vec4<u32> (1, 4294967295, 65536, 7)\n  %e = const vec4<u32> (9, 9, 9, 9)\n  %z = const vec4<u32> (0, 0, 0, 0)\n  %three = const u32 3\n  %n = and %s, %three\n  %m = prove %n, 0, 3\n  %one = const vec4<u32> (1, 1, 1, 1)\n");
        var at = 48;
        var v = 0;
        void Keep(string text) => s.Append($"  %r{v} = {text}\n  store %r{v++}, %p + {(at += 16) - 16}\n");
        foreach (var op in new[] { "add.wrap", "sub.wrap", "mul.wrap", "add.sat", "sub.sat", "mul.sat", "and", "or", "xor", "min", "max" }) {
            foreach (var (x, y) in new[] { ("a", "b"), ("b", "a"), ("a", "a"), ("a", "s"), ("s", "b"), ("a", "c"), ("c", "b") }) {
                Keep($"{op} %{x}, %{y}");
            }
        }
        foreach (var op in new[] { "shl", "shr" }) {
            Keep($"{op} %a, %three");
            Keep($"{op} %b, %m");
            Keep($"{op} %s, %one".Replace("%s, %one", "%a, %e", StringComparison.Ordinal));
        }
        s.Append($"  %ge = or %b, %one\n  %d = prove %ge, 1, 4294967295\n");
        Keep("div %a, %d");
        Keep("rem %a, %d");
        Keep("not %a");
        Keep("bswap %a");
        Keep("clamp %a, %z, %b");
        s.Append("  %less = lt %s, %three\n  %always = eq %three, %three\n");
        Keep("select %less, %a, %b");
        Keep("select %always, %c, %e");
        Keep("insert %a, 0, %s");
        Keep("insert %a, 2, %s");
        s.Append("  %x2 = extract %a, 2\n  %x0 = extract %b, 0\n  store %x2, %p + 36\n  store %x0, %p + 40\n");
        s.Append("  %f = convert vec4<fixed>, %a\n  %g = round vec4<i64>, %f\n  %h = wrap vec4<u32>, %g\n");
        Keep("xor %h, %b");
        s.Append("  %i = wrap vec4<i32>, %a\n");
        Keep("wrap vec4<u32>, %i");
        s.Append("  %j = convert vec4<u64>, %a\n  %k = mul.wrap %j, %j\n");
        Keep("wrap vec4<u32>, %k");
        s.Append("  return\n}\n");
        Agree(Parsed(s.ToString()), "all", at, 60, 4, "packed operations");
    }

    /// <summary>All 256 ways to choose four lanes of one vector, and all 4,096 of two: one shuffle where there is one, and the same lanes where there is not.</summary>
    [Law("x86/packed-shuffles")]
    public static void Shuffles() {
        for (var part = 0; part < 16; part++) {
            var s = new StringBuilder("module shuffles\n\nfn @all(%p: ptr) -> () effect node {\n  %a = load vec4<u32>, %p + 0\n  %b = load vec4<u32>, %p + 16\n");
            for (var k = 0; k < 4; k++) {
                s.Append($"  %l{k} = extract %a, {k}\n  %l{k + 4} = extract %b, {k}\n");
            }
            // One lane is also read as a number, so it is both kept and shuffled.
            s.Append("  store %l5, %p + 32\n");
            for (var i = 0; i < 256; i++) {
                var choice = (part << 8) + i;
                s.Append($"  %v{i} = vec vec4<u32>, %l{choice & 7}, %l{choice >> 3 & 7}, %l{choice >> 6 & 7}, %l{choice >> 9 & 7}\n  store %v{i}, %p + {48 + (16 * i)}\n");
            }
            s.Append("  return\n}\n");
            Agree(Parsed(s.ToString()), "all", 48 + (16 * 256), 2, part, $"lanes {part << 8} to {(part << 8) + 255}");
        }
    }

    /// <summary>Twenty vectors at once are more than the registers, calls keep none of them, and loops and arms carry them beside floats and words.</summary>
    [Law("x86/packed-frames")]
    public static void Frames() {
        var s = new StringBuilder("""
            module frames

            fn @mix(%x: vec4<u32>, %n: u32, %y: vec4<u32>) -> (vec4<u32>, u32, vec4<u32>) effect pure {
              %t = add.wrap %x, %y
              %u = xor %t, %n
              %l = extract %u, 3
              return %u, %l, %x
            }

            fn @all(%p: ptr) -> () effect node {

            """.ReplaceLineEndings("\n"));
        for (var i = 0; i < 20; i++) {
            s.Append($"  %v{i} = load vec4<u32>, %p + {16 * i}\n");
        }
        s.Append("  %n = load u32, %p + 0\n  %first = vec vec4<u32>, %n, %n, %n, %n\n  %half = const f32 0.5\n");
        s.Append("  %s, %t, %f, %k = loop %i bound 9 carry(%a: vec4<u32> = %first, %b: vec4<u32> = %v3, %g: f32 = %half, %w: u32 = %n) -> (vec4<u32>, vec4<u32>, f32, u32) {\n");
        s.Append("    %c, %l, %d = call @mix(%a, %w, %b) -> (vec4<u32>, u32, vec4<u32>)\n    %five = const u32 5\n    %low = lt %i, %five\n");
        s.Append("    %e, %h = if %low -> (vec4<u32>, vec4<u32>) {\n      yield %d, %c\n    } else {\n      %q = add.wrap %c, %v7\n      yield %q, %d\n    }\n    %j = add %g, %half\n    next %e, %h, %j, %l\n  }\n");
        s.Append("  %r0 = add.wrap %s, %t\n");
        for (var i = 0; i < 20; i++) {
            s.Append($"  %r{i + 1} = {(i % 2 == 0 ? "add.wrap" : "xor")} %r{i}, %v{19 - i}\n");
        }
        s.Append("  %fi = convert f32, %k\n  %ff = add %f, %fi\n  store %r20, %p + 320\n  store %ff, %p + 336\n  store %k, %p + 340\n  return\n}\n");
        var m = Parsed(s.ToString());
        using var native = Native.Load(m, ["all"]);
        using var inlined = Native.Load(Inliner.Run(m, ["all"]), ["all"]);
        var rng = new Random(20);
        for (var run = 0; run < 20; run++) {
            // The interpreter has no floats, so this follows the program in C#.
            var memory = new uint[88];
            for (var i = 0; i < 80; i++) { memory[i] = (uint)rng.NextInt64(); }
            uint[] V(int i) => memory[(4 * i)..((4 * i) + 4)];
            static uint[] Zip(uint[] x, uint[] y, Func<uint, uint, uint> f) => [.. x.Zip(y, f)];
            var (a, b, w) = (Enumerable.Repeat(memory[0], 4).ToArray(), V(3), memory[0]);
            for (var i = 0; i < 9; i++) {
                var c = Zip(Zip(a, b, (x, y) => x + y), a, (x, _) => x ^ w);
                (a, b, w) = i < 5 ? (a, c, c[3]) : (Zip(c, V(7), (x, y) => x + y), a, c[3]);
            }
            var r = Zip(a, b, (x, y) => x + y);
            for (var i = 0; i < 20; i++) { r = Zip(r, V(19 - i), i % 2 == 0 ? (x, y) => x + y : (x, y) => x ^ y); }
            foreach (var (code, how) in new[] { (native, "with its call"), (inlined, "inlined") }) {
                var machine = (uint[])memory.Clone();
                fixed (uint* at = machine) { code.Call("all", (nint)at); }
                Assert.Equal(string.Join(' ', r), string.Join(' ', machine[80..84]), $"run {run}, {how}: the vectors");
                Assert.Equal((5f + w, w), (BitConverter.UInt32BitsToSingle(machine[84]), machine[85]), $"run {run}, {how}: the float and the word beside them");
            }
        }
    }

    /// <summary>In the language: memory by a vector's type, operators by lane, and a tuple of lanes, which is one shuffle.</summary>
    [Law("front/packed")]
    public static void Language() {
        var c = FrontLaws.Compile("""
            module V
            export fn f(p: ptr) {
              let a = load(vec4<u32>, p)
              let b = load(vec4<u32>, p + 16)
              var sum: vec4<u32> = (1, 2, 3, 4)
              for i in 0..3 {
                let later: vec4<u32> = (a.y, a.z, a.w, b.x)
                sum = wrap(sum + later * b) ^ (bswap(a) >> 3)
              }
              store(vec4<u32>, p + 32, sum)
              store(u32, p + 48, sum.z)
            }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        Agree(c.Modules["V"].Pir!, "f", 64, 30, 9, "the language's vectors");
        Agree(Inliner.Run(c.Modules["V"].Pir!, ["f"]), "f", 64, 30, 9, "inlined");
        Assert.Equal("E002", string.Join(' ', FrontLaws.Compile("module M\nstate { a: i32 = 0 }\ntick { a = i32(load(vec4<u32>, null).x & 1) }\n").Diagnostics.Select(d => d.Code).Distinct()), "a tick reads no memory");
    }
}
