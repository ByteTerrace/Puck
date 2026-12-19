using Puck.Pir;

namespace Puck.Laws;

/// <summary>A function's own buffers, beside everything else its frame holds (spec/pir.md §3.2, <c>stack</c>; spec/abi.md §1).</summary>
public static unsafe class StackLaws {
    /// <summary>A value alive across a call to a fn with <c>stack(72)</c> and five saved registers came back as 0 (reported by the 2060's SHA-256).</summary>
    [Law("x86/stack-keeps-saved-registers")]
    public static void KeepsSaved() {
        var c = FrontLaws.Compile("""
            module Repro
            fn sink(p: ptr) { store(u8, p, 1) }
            fn callee(context: ptr, out: ptr) {
              let bits = wrap(load(u64, context + 32) * 8)
              let pad = stack(72)
              store(u8, pad, 0x80)
              let used = u64(load(u32, context + 40) & 63)
              let zeros = if used < 56 then 55 - used else 119 - used
              sink(pad)
              let length = stack(8)
              for i in 0..8 {
                store(u8, length + u64(i), u8((bits >> (56 - u64(i) * 8)) & 255))
              }
              sink(length)
              for i in 0..8 {
                let word = load(u32, context + u64(i) * 4)
                store(u8, out + u64(i) * 4, u8(word >> 24))
                store(u8, out + u64(i) * 4 + 1, u8((word >> 16) & 255))
                store(u8, out + u64(i) * 4 + 2, u8((word >> 8) & 255))
                store(u8, out + u64(i) * 4 + 3, u8(word & 255))
              }
            }
            fn four(w: ptr, r: ptr, d: ptr, n: ptr) -> u64 { return u64(n) }
            export fn caller(a: ptr, b: ptr, c: ptr) -> u64 {
              callee(a + 16, c)
              return four(a, b, c, c)
            }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Load(c.Modules["Repro"].Pir!, ["caller"]);
        var memory = stackalloc byte[1024 + 32];
        Assert.Equal((long)(memory + 1024), native.Call("caller", (long)memory, (long)memory, (long)(memory + 1024)), "the caller's value after the call");
    }

    /// <summary>
    /// Every size from 1 to 256, with 0 to 8 values alive beside the buffer, so every count of saved registers and then of
    /// spilled ones. A callee takes two buffers, finds both zero, fills each to its last byte, and then still has its own
    /// values and each buffer's bytes; its caller still has the eight it held.
    /// </summary>
    [Law("x86/stack-buffers", Most = 112)]  // 256 functions compiled at once
    public static void Buffers() {
        const string helpers = """
            fn @fill(%p: ptr, %n: u32, %x: u8) -> () effect node {
              %one = const u32 1
              loop %i bound 256 {
                %q = index %p, %i, 1
                store %x, %q + 0
                %j = add.wrap %i, %one
                %more = lt %j, %n
                next while %more
              }
              return
            }

            fn @sum(%p: ptr, %n: u32) -> (i64) effect node {
              %one = const u32 1
              %zero = const i64 0
              %all = loop %i bound 256 carry(%s: i64 = %zero) -> (i64) {
                %q = index %p, %i, 1
                %b = load u8, %q + 0
                %w = convert i64, %b
                %t = add.wrap %s, %w
                %j = add.wrap %i, %one
                %more = lt %j, %n
                next %t while %more
              }
              return %all
            }

            """;
        static int Second(int n) => ((n * 7) % 256) + 1;
        var held = Enumerable.Range(0, 8).Select(i => 0x0123_4567_89AB_CDEFL * ((2 * i) + 3)).ToArray();
        for (var live = 0; live <= 8; live++) {
            var sb = new System.Text.StringBuilder("module m\n\n").Append(helpers);
            for (var n = 1; n <= 256; n++) {
                string Fold(string into, string first, int count) => $"  %{into}0 = add.wrap %{first}, %{first}\n"
                    + string.Concat(Enumerable.Range(0, count).Select(i => $"  %{into}{i + 1} = sub.wrap %v{i}, %{into}{i}\n"));
                string Loads(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"  %v{i} = load i64, %m + {8 * i}\n"));
                sb.Append($"fn @callee{n}(%m: ptr) -> (i64) effect node {{\n{Loads(live)}  %n = const u32 {n}\n  %k = const u32 {Second(n)}\n  %x = const u8 1\n  %y = const u8 3\n"
                    + $"  %a = stack {n}\n  %b = stack {Second(n)}\n  %s0 = call @sum(%a, %n) -> (i64)\n  %s1 = call @sum(%b, %k) -> (i64)\n"
                    + "  call @fill(%a, %n, %x) -> ()\n  call @fill(%b, %k, %y) -> ()\n  %s2 = call @sum(%a, %n) -> (i64)\n  %s3 = call @sum(%b, %k) -> (i64)\n"
                    + "  %seven = const i64 1000\n  %z = add.wrap %s0, %s1\n  %z1 = mul.wrap %z, %seven\n  %z2 = add.wrap %z1, %s2\n  %z3 = mul.wrap %z2, %seven\n  %z4 = add.wrap %z3, %s3\n"
                    + $"{Fold("f", "z4", live)}  return %f{live}\n}}\n\nfn @caller{n}(%m: ptr) -> (i64) effect node {{\n{Loads(8)}  %r = call @callee{n}(%m) -> (i64)\n{Fold("f", "r", 8)}  return %f8\n}}\n\n");
            }
            var module = Parser.Parse(sb.ToString());
            Verifier.Verify(module);
            using var native = Native.Load(module, [.. Enumerable.Range(1, 256).Select(n => $"caller{n}")]);
            fixed (long* m = held) {
                for (var n = 1; n <= 256; n++) {
                    long Folded(long first, int count) => held.Take(count).Aggregate(first + first, (f, v) => v - f);
                    Assert.Equal(Folded(Folded((n * 1000L) + (3 * Second(n)), live), 8), native.Call($"caller{n}", (long)m), $"buffers of {n} and {Second(n)} bytes beside {live} live values");
                }
            }
        }
    }
}
