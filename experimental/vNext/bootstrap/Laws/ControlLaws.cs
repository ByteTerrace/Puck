using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>spec/lang.md §4's blocks and loops in node code: each program checks, and the interpreter and the emitted code agree on what it did.</summary>
public static class ControlLaws {
    /// <summary>Calls a function whose first parameter is the address of <paramref name="size"/> zeroed bytes, both ways.</summary>
    static unsafe (byte[] Memory, long Result) Ran(string text, string function, int size, params long[] rest) {
        var c = FrontLaws.Compile(text);
        Assert.True(c.Succeeded, $"it checks:\n{string.Join("\n", c.Diagnostics)}\n{text}");
        var pir = c.Modules.Values.Single().Pir!;
        var (reference, machine) = (new byte[size], new byte[size]);
        var types = pir.Functions.First(f => f.Name == function).Params.Skip(1).Select(p => p.Type).ToList();
        var results = new Interpreter(pir, reference).Call(function, [[0], .. rest.Select((x, i) => new[] { types[i].IsSigned ? x : (BigInteger)(ulong)x })]);
        using var native = Native.Load(pir, [function]);
        long result;
        fixed (byte* m = machine) {
            result = native.Call(function, [(nint)m, .. rest]);
        }
        Assert.Bytes(reference, machine, $"{function}: the emitted code's memory against the interpreter's");
        if (results.Length == 0) {
            return (machine, 0);
        }
        result = pir.Functions.First(f => f.Name == function).Results[0].Kind == Kind.Bool ? result & 1 : result;
        Assert.Equal((long)results[0][0], result, $"{function}: the emitted code's result against the interpreter's");
        return (machine, result);
    }

    static uint Word(byte[] memory) => BitConverter.ToUInt32(memory);

    /// <summary>A fn's blocks hold statements, so one may end in a store, or in a call that gives nothing or whose value nobody takes.</summary>
    [Law("front/fn-blocks-hold-statements")]
    public static void Statements() {
        const string branches = """
            module E
            export fn t(p: ptr) -> u32 {
              if load(u32, p) == 1 {
                store(u32, p, 2)
              } else {
                store(u32, p, 3)
              }
              return 0
            }
            export fn w(p: ptr) -> u32 {
              var i: u32 = 0
              while i < 4 bound 4 {
                store(u32, p, i)
                i = i + 1
              }
              for k in 0..4 {
                store(u32, p, 7)
              }
              return 0
            }
            export fn lone(p: ptr, x: u32) -> u32 {
              if x > 1 { store(u32, p, x) }
              return 5
            }
            """;
        Assert.Equal(3u, Word(Ran(branches, "t", 4).Memory), "the else arm's store");
        Assert.Equal(7u, Word(Ran(branches, "w", 4).Memory), "the for's store comes last");
        Assert.Equal((9u, 5L), (Word(Ran(branches, "lone", 4, 9).Memory), Ran(branches, "lone", 4, 9).Result), "an if without an else");
        Assert.Equal(0u, Word(Ran(branches, "lone", 4, 1).Memory), "and the store it skips");

        const string loop = "module H\nexport fn f(to: ptr) -> u64 { for i in 0..4 { store(u8, to + i, 1) } return 0 }\n";
        Assert.Equal("01010101000000", Convert.ToHexString(Ran(loop, "f", 7).Memory), "a for's body that ends in a store");

        const string calls = """
            module C
            fn set(p: ptr, x: u32) { store(u32, p, x) }
            fn bump(p: ptr) -> u32 {
              store(u32, p, wrap(load(u32, p) + 1))
              return load(u32, p)
            }
            export fn f(p: ptr, x: u32) -> u32 {
              if x == 0 { set(p, 40) } else if x == 1 { set(p, 50) } else { bump(p) }
              for i in 0..2 { bump(p) }
              return x
            }
            """;
        Assert.Equal("42 52 3", string.Join(' ', new long[] { 0, 1, 2 }.Select(x => Word(Ran(calls, "f", 4, x).Memory))), "a block may end in a call");
    }

    /// <summary>A return inside a loop leaves the function, and what follows it in the body is still a statement.</summary>
    [Law("front/return-inside-a-loop")]
    public static void ReturnInside() {
        const string early = """
            module A
            export fn f(to: ptr, x: u32) -> bool {
              for i in 0..4 {
                if x > 15 { return false }
                store(u8, to + i, u8(x))
              }
              return true
            }
            export fn g(to: ptr, x: u32) -> u32 {
              var n: u32 = 0
              while n < 6 bound 6 {
                for k in 0..3 {
                  if n * 3 + k == x { return 100 + k }
                  store(u8, to + n * 3 + k, 1)
                }
                n = n + 1
              }
              return n
            }
            """;
        Assert.Equal(("0F0F0F0F", 1L), (Convert.ToHexString(Ran(early, "f", 4, 15).Memory), Ran(early, "f", 4, 15).Result), "no early return");
        Assert.Equal(("00000000", 0L), (Convert.ToHexString(Ran(early, "f", 4, 16).Memory), Ran(early, "f", 4, 16).Result), "it returns before the first store");
        foreach (var x in new[] { 0, 4, 17, 18 }) {
            var (memory, result) = Ran(early, "g", 18, x);
            Assert.Equal((x, x < 18 ? 100L + (x % 3) : 6L), (memory.Count(b => b == 1), result), $"a return out of two loops at {x}");
        }
    }

    /// <summary>A fn ends in <c>return</c>; only a pass's blocks end in their value. The fix keeps the value.</summary>
    [Law("front/fn-ends-in-return")]
    public static void EndsInReturn() {
        void Mended(string code, string text, string expected) {
            var c = FrontLaws.Compile(text);
            Assert.Equal(code, string.Join(' ', c.Diagnostics.Select(d => d.Code)), string.Join("\n", c.Diagnostics));
            var mended = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics, false);
            Assert.Equal(expected, mended, "the fix returns the value");
            Assert.True(FrontLaws.Compile(mended).Succeeded, "and then it checks");
        }
        Mended("T022", "module M\nfn f(x: i32) -> i32 { x }\n", "module M\nfn f(x: i32) -> i32 { return x }\n");
        Mended("T022 T022", "module M\nfn f(x: i32) -> i32 { if x > 0 { 1 } else { x } }\n", "module M\nfn f(x: i32) -> i32 { if x > 0 { return 1 } else { return x } }\n");
        Mended("A007", "module M\nfn g() -> i32 { return 1 }\nfn f() -> i32 { g() }\n", "module M\nfn g() -> i32 { return 1 }\nfn f() -> i32 { return g() }\n");
        var pass = FrontLaws.Fixture("slice");
        var at = pass.IndexOf("fragment -> color0 {", StringComparison.Ordinal);
        Assert.True(at > 0, "the slice has a fragment");
        var end = pass.IndexOf('}', at);
        var branching = pass[..at] + "fragment -> color0 { if 1 < 2 { (1, 0, 0, 1) } else { (0, 1, 0, 1) } }" + pass[(end + 1)..];
        var shader = FrontLaws.Compile(branching);
        Assert.True(shader.Succeeded, $"a pass's blocks end in their value:\n{string.Join("\n", shader.Diagnostics)}");
    }

    /// <summary>The counter fits i8 even when its distance from the first sample does not.</summary>
    [Law("front/signed-loop-crosses-zero")]
    public static void SignedLoop() {
        const string samples = """
            module Samples
            export fn fill(dst: ptr) {
              for i: i8 in -128..127 bound 200 {
                store(i8, dst + u32(i32(i) + 128), i)
              }
            }
            """;
        var expected = new byte[256];
        for (var k = 0; k < 200; k++) {
            expected[k] = unchecked((byte)(k - 128));
        }
        Assert.Bytes(expected, Ran(samples, "fill", 256).Memory, "samples -128 through 71 and the untouched tail");
    }

    /// <summary>
    /// A counter takes its endpoints' type (spec/lang.md §4). Two bare whole numbers give it u32, or i32 when either is negative.
    /// Each loop takes its counter's address as the type it should have, and the checker refuses any other.
    /// </summary>
    [Law("front/literal-loop-counter")]
    public static void LiteralCounter() {
        static string Loop(string header, string type) => $$"""
            module L
            fn keep(to: ptr, x: {{type}}) -> {{type}} { store({{type}}, to, x) return x }
            export fn f(to: ptr) {
              var at: u32 = 0
              for i {{header}} {
                keep(to + at, i)
                at = wrap(at + {{(type == "i8" ? 1 : 4)}})
              }
            }
            """;
        foreach (var (header, type, first, count) in new[] {
            ("in -8..8", "i32", -8, 16), ("in -8..-5", "i32", -8, 3), ("in (-2)..1 + 1", "i32", -2, 4), ("in 1 - 3..2", "i32", -2, 4), ("in 3..-3", "i32", 0, 0),
            ("in -2000000..2000000 bound 5", "i32", -2000000, 5),
            ("in 0..8", "u32", 0, 8), ("in -0..3", "u32", 0, 3), ("in 5 - 3..4", "u32", 2, 2), ("in 4294967290..4294967295", "u32", -6, 5), ("in 1..~0 bound 3", "u32", 1, 3),
            (": i8 in -3..3", "i8", -3, 6),
        }) {
            var size = type == "i8" ? 1 : 4;
            var expected = new byte[80];
            for (var k = 0; k < count; k++) {
                BitConverter.GetBytes(first + k).AsSpan(0, size).CopyTo(expected.AsSpan(k * size));
            }
            Assert.Bytes(expected, Ran(Loop(header, type), "f", 80).Memory, $"for i {header}");
            var other = type == "u32" ? "i32" : "u32";
            Assert.Equal("T001", string.Join(' ', FrontLaws.Compile(Loop(header, other)).Diagnostics.Select(d => d.Code)), $"for i {header}: the counter is {type}, not {other}");
        }
        // A negative endpoint beside a typed one still has that one's type, so an unsigned loop says why it cannot start there.
        Assert.Equal("T002", string.Join(' ', FrontLaws.Compile("module L\nexport fn f(n: u32) { for i in -8..n bound 9 { } }\n").Diagnostics.Select(d => d.Code)), "-8..n with n: u32");
        Assert.Equal("T002", string.Join(' ', FrontLaws.Compile("module L\nexport fn f() { for i in -8..3000000000 bound 9 { } }\n").Diagnostics.Select(d => d.Code)), "an end outside i32");
    }

    /// <summary>
    /// A loop's bound bounds its counter (spec/lang.md §4): it starts at the first value and steps by one, so it stays below
    /// first + bound. The emitted loop stops there too, whatever its end says.
    /// </summary>
    [Law("front/loop-bound-narrows")]
    public static void BoundNarrows() {
        const string loops = """
            module G
            export fn f(to: ptr, n: u64) {
              for i in 0..n bound 1000 {
                store(u8, to + 2 * i, 1)
              }
            }
            export fn known(to: ptr) {
              for i in 0..5000 bound 1000 {
                let at: u8 = u8(i / 4)
                store(u8, to + 2 * i, at | 1)
              }
            }
            export fn late(to: ptr, from: u64, n: u64) {
              for i in from..n bound 10 {
                store(u8, to + (i & 15), 1)
              }
            }
            """;
        foreach (var (n, runs) in new[] { (0L, 0), (1, 1), (999, 999), (1000, 1000), (1001, 1000), (1400, 1000), (-1, 1000) }) {
            var memory = Ran(loops, "f", 3000, n).Memory;
            Assert.Equal((runs, runs == 0 ? -1 : 2 * (runs - 1)), (memory.Count(b => b == 1), Array.LastIndexOf(memory, (byte)1)), $"an end of {(ulong)n} runs {runs} times");
        }
        var constant = Ran(loops, "known", 3000).Memory;
        Assert.Equal((1000, 1998), (constant.Count(b => b != 0), Array.FindLastIndex(constant, b => b != 0)), "a known end past the bound");
        Assert.Equal(10, Ran(loops, "late", 16, 1L << 40, -1).Memory.Count(b => b == 1), "a first value known only at run time");
        Assert.Equal(3, Ran(loops, "late", 16, -4, -1).Memory.Count(b => b == 1), "the end of the type stops it first");

        // -8 <= lo <= -1, so with bound 3 the counter lies from -8 to 1: ten entries hold it and nine do not.
        static string Signed(int entries) => $$"""
            module S
            const table: [u32; {{entries}}] = ({{string.Join(", ", Enumerable.Range(1, entries))}})
            export fn f(to: ptr, lo: i32, hi: i32) -> u32 {
              var sum: u32 = 0
              for i in clamp(lo, -8, -1)..hi bound 3 { sum = wrap(sum + table[u32(i + 8)]) }
              return sum
            }
            """;
        Assert.Equal(8L + 9 + 10, Ran(Signed(10), "f", 0, -1, int.MaxValue).Result, "entries 7, 8 and 9");
        var over = FrontLaws.Compile(Signed(9));
        Assert.Equal("R005", string.Join(' ', over.Diagnostics.Select(d => d.Code)), "the bound proves no more than it gives");
    }
}
