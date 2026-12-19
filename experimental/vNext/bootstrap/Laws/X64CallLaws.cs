using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>Calls, thunks, stacks and frames of emitted code, by running it (spec/abi.md §1, §2).</summary>
public static unsafe partial class X64CallLaws {
    static string Conv => Native.Platform == Convention.Win64 ? "win64" : "sysv";

    // ---- floats (present and node code; not normative across machines, but IEEE's here)

    [Law("x86/floats")]
    public static void Floats() {
        var sb = new System.Text.StringBuilder("module m\n");
        foreach (var op in new[] { "add", "sub", "mul", "div", "min", "max" }) {
            sb.Append($"fn @{op}(%a: float32, %b: float32) -> (float32) effect floats {{\n  %r = {op} %a, %b\n  return %r\n}}\n");
        }
        foreach (var op in new[] { "eq", "ne", "lt", "le", "gt", "ge" }) {
            sb.Append($"fn @{op}(%a: float32, %b: float32) -> (u32) effect floats {{\n  %c = {op} %a, %b\n  %one = const u32 1\n  %zero = const u32 0\n  %s = select %c, %one, %zero\n  %r = if %c -> (u32) {{\n    %t = add %s, %one\n    yield %t\n  }} else {{\n    yield %s\n  }}\n  return %r\n}}\n");
        }
        sb.Append("fn @neg(%a: float32, %b: float32) -> (float32) effect floats {\n  %r = neg %a\n  return %r\n}\n");
        sb.Append("fn @abs(%a: float32, %b: float32) -> (float32) effect floats {\n  %r = abs %a\n  return %r\n}\n");
        sb.Append("fn @pick(%a: float32, %b: float32) -> (float32) effect floats {\n  %c = lt %a, %b\n  %k = const float32 0.1\n  %r = select %c, %a, %k\n  return %r\n}\n");
        foreach (var t in new[] { "i32", "u32", "i64", "u64", "fixed64", "fixed32", "snorm16" }) {
            sb.Append($"fn @from_{t}(%a: {t}) -> (float32) effect floats {{\n  %r = convert float32, %a\n  return %r\n}}\n");
        }
        var m = Parser.Parse(sb.ToString());
        Verifier.Verify(m);
        using var native = Native.Load(m, [.. m.Functions.Select(f => f.Name)]);
        float F(string f, float a, float b) => ((delegate* unmanaged<float, float, float>)native.Entry(f))(a, b);
        uint C(string f, float a, float b) => ((delegate* unmanaged<float, float, uint>)native.Entry(f))(a, b);
        void Same(float want, float got, string what) => Assert.True(BitConverter.SingleToInt32Bits(want) == BitConverter.SingleToInt32Bits(got) || (float.IsNaN(want) && float.IsNaN(got)), $"{what}: expected {want:R}, got {got:R}");
        float[] values = [0f, -0f, 1f, -1f, 0.1f, 3.5f, -2.75f, 1e30f, -1e-30f, float.MaxValue, float.Epsilon, float.PositiveInfinity, float.NegativeInfinity, float.NaN];
        foreach (var a in values) {
            foreach (var b in values) {
                Same(a + b, F("add", a, b), $"{a} + {b}");
                Same(a - b, F("sub", a, b), $"{a} - {b}");
                Same(a * b, F("mul", a, b), $"{a} × {b}");
                Same(a / b, F("div", a, b), $"{a} / {b}");
                Same(a < b ? a : b, F("min", a, b), $"min {a} {b}");
                Same(a > b ? a : b, F("max", a, b), $"max {a} {b}");
                Same(a < b ? a : 0.1f, F("pick", a, b), $"pick {a} {b}");
                foreach (var (name, want) in new[] { ("eq", a == b), ("ne", a != b), ("lt", a < b), ("le", a <= b), ("gt", a > b), ("ge", a >= b) }) {
                    Assert.Equal(want ? 2u : 0u, C(name, a, b), $"{a} {name} {b}, as a value and as a branch");
                }
            }
            Same(-a, F("neg", a, 0), $"-{a}");
            Same(MathF.Abs(a), F("abs", a, 0), $"|{a}|");
        }
        var rng = new Random(3);
        for (var i = 0; i < 20_000; i++) {
            var n = rng.NextInt64() >> rng.Next(64);
            float From(string t) => ((delegate* unmanaged<long, float>)native.Entry($"from_{t}"))(n);
            Same((int)n, From("i32"), $"i32 {(int)n}");
            Same((uint)n, From("u32"), $"u32 {(uint)n}");
            Same(n, From("i64"), $"i64 {n}");
            Same((ulong)n, From("u64"), $"u64 {(ulong)n}");
            Same((float)((decimal)n / 65536), From("fixed64"), $"fixed {n}");
            Same((int)n / 65536f, From("fixed32"), $"fixed32 {(int)n}");
            Same(MathF.Max((short)n / 32767f, -1f), From("snorm16"), $"snorm16 {(short)n}");
        }
    }

    // ---- calls

    [UnmanagedCallersOnly]
    static long Weigh(int a, float b, long c, float d, byte e, float f, short g, float h, ulong i, float j) =>
        (long)(a + (2 * b) + (3 * c) + (4 * d) + (5 * e) + (6 * f) + (7 * g) + (8 * h) + (9 * (long)i) + (10 * j));

    [UnmanagedCallersOnly]
    static short Short(long x) => (short)x;

    [UnmanagedCallersOnly]
    static float Half(float x) => x / 2;

    /// <summary>Out through a generated thunk with ten mixed arguments, a narrow result and a float one, then through an address.</summary>
    [Law("x86/foreign-out")]
    public static void ForeignOut() {
        var pir = $$"""
            module m

            extern @weigh {{Conv}} "test" "weigh" (i32, float32, i64, float32, u8, float32, i16, float32, u64, float32) -> (i64) effect node

            extern @short {{Conv}} "test" "short" (i64) -> (i16) effect node

            extern @half {{Conv}} "test" "half" (float32) -> (float32) effect node

            fn @all(%n: i32) -> (i64) effect node {
              %b = const float32 2
              %c = const i64 3
              %d = const float32 4
              %e = const u8 250
              %f = const float32 6
              %g = const i16 -7
              %h = const float32 8
              %i = const u64 9
              %j = const float32 10
              %h2 = call @half(%h) -> (float32)
              %r = call @weigh(%n, %b, %c, %d, %e, %f, %g, %h2, %i, %j) -> (i64)
              return %r
            }

            fn @narrow(%x: i64) -> (i64) effect node {
              %s = call @short(%x) -> (i16)
              %r = convert i64, %s
              return %r
            }

            fn @through(%f: ptr, %x: i64) -> (i64) effect node {
              %s = callptr {{Conv}} %f(%x) -> (i16)
              %r = convert i64, %s
              return %r
            }
            """;
        var shorten = (nint)(delegate* unmanaged<long, short>)&Short;
        var imports = new Dictionary<string, nint> {
            ["weigh"] = (nint)(delegate* unmanaged<int, float, long, float, byte, float, short, float, ulong, float, long>)&Weigh,
            ["short"] = shorten,
            ["half"] = (nint)(delegate* unmanaged<float, float>)&Half,
        };
        using var native = Native.Load(pir, ["all", "narrow", "through"], imports);
        Assert.Equal(1 + 4 + 9 + 16 + 1250 + 36 - 49 + 32 + 81 + 100L, native.Call("all", 1), "ten arguments, integers and floats, in their places");
        Assert.Equal(-2L, native.Call("narrow", 0x7FFF_0000_FFFE), "a foreign i16 result is extended by the thunk");
        Assert.Equal(-2L, native.Call("through", shorten, 0x1_FFFE), "a call through an address");
    }

    /// <summary>
    /// Puck to Puck: eleven arguments and seven results, so both spill to the stack, with values alive across the call;
    /// and the callee-saved registers come back, which C# would notice, since its own frames keep values in them.
    /// </summary>
    [Law("x86/calls")]
    public static void Calls() {
        var args = string.Join(", ", Enumerable.Range(0, 11).Select(i => $"%a{i}: i64"));
        var pass = string.Join(", ", Enumerable.Range(0, 11).Select(i => $"%v{i}"));
        var pir = $"module m\n\nfn @spread({args}) -> (i64, i64, i64, i64, i64, i64, i64) effect pure {{\n"
            + "  %s0 = sub.wrap %a0, %a10\n  %s1 = sub.wrap %a1, %a9\n  %s2 = sub.wrap %a2, %a8\n  %s3 = sub.wrap %a3, %a7\n  %s4 = sub.wrap %a4, %a6\n  %s5 = add.wrap %a5, %a0\n  %s6 = mul.wrap %a10, %a9\n"
            + "  return %s0, %s1, %s2, %s3, %s4, %s5, %s6\n}\n\n"
            + "fn @use(%x: i64) -> (i64) effect pure {\n" + string.Concat(Enumerable.Range(0, 11).Select(i => $"  %k{i} = const i64 {(i * i) + 1}\n  %v{i} = mul.wrap %x, %k{i}\n"))
            + $"  %r0, %r1, %r2, %r3, %r4, %r5, %r6 = call @spread({pass}) -> (i64, i64, i64, i64, i64, i64, i64)\n"
            + "  %t0 = mul.wrap %r0, %v1\n  %t1 = add.wrap %t0, %r1\n  %t2 = mul.wrap %t1, %v2\n  %t3 = add.wrap %t2, %r2\n  %t4 = mul.wrap %t3, %v3\n  %t5 = add.wrap %t4, %r3\n  %t6 = mul.wrap %t5, %v4\n  %t7 = add.wrap %t6, %r4\n  %t8 = mul.wrap %t7, %v10\n  %t9 = add.wrap %t8, %r5\n  %t = add.wrap %t9, %r6\n  return %t\n}\n";
        using var native = Native.Load(pir, ["use"]);
        var module = Parser.Parse(pir);
        for (var x = -50; x < 50; x++) {
            long kept = x * 3, also = x ^ 77;
            var want = (long)new Interpreter(module, []).Call("use", [x])[0][0];
            Assert.Equal(want, native.Call("use", x), $"use({x})");
            Assert.Equal(x * 3L, kept, "a register C# keeps across the call");
            Assert.Equal(x ^ 77L, also, "another");
        }
    }

    /// <summary>An inbound thunk keeps what the foreign ABI preserves: on Win64 rdi, rsi and xmm6 to xmm15, and everywhere MXCSR.</summary>
    [Law("x86/foreign-in")]
    public static void ForeignIn() {
        // Float work in the Puck function uses the registers Win64 preserves; C# keeps its own floats in them.
        var body = string.Concat(Enumerable.Range(1, 15).Select(i => $"  %f{i} = add %f{i - 1}, %x\n"));
        var sum = string.Concat(Enumerable.Range(1, 15).Select(i => $"  %s{i} = add %s{i - 1}, %f{i}\n"));
        var pir = $"module m\n\nfn @churn(%x: float32) -> (float32) effect floats {{\n  %f0 = mul %x, %x\n{body}  %s0 = mul %f0, %x\n{sum}  return %s15\n}}\n\nfn @narrow(%a: u8, %b: i16, %c: bool, %d: u32) -> (i64) effect pure {{\n  %a2 = convert i64, %a\n  %b2 = convert i64, %b\n  %one = const i64 100\n  %two = const i64 200\n  %c2 = select %c, %one, %two\n  %d2 = convert i64, %d\n  %s = add.wrap %a2, %b2\n  %t = add.wrap %s, %c2\n  %r = add.wrap %t, %d2\n  return %r\n}}\n";
        using var native = Native.Load(pir, ["churn", "narrow"]);
        var churn = (delegate* unmanaged<float, float>)native.Entry("churn");
        double a = 1.5, b = 2.5, c = 3.5, d = 4.5, e = 5.5, g = 6.5, total = 0;
        for (var i = 0; i < 2000; i++) {
            total += churn(1f);
            a += 1; b += a; c += b; d += c; e += d; g += e;
        }
        double a2 = 1.5, b2 = 2.5, c2 = 3.5, d2 = 4.5, e2 = 5.5, g2 = 6.5;
        for (var i = 0; i < 2000; i++) {
            a2 += 1; b2 += a2; c2 += b2; d2 += c2; e2 += d2; g2 += e2;
        }
        Assert.True((a, b, c, d, e, g) == (a2, b2, c2, d2, e2, g2) && total == 2000d * (1 + Enumerable.Range(2, 15).Sum()), $"C#'s floats survive calls into Puck code ({total})");
        Assert.Equal(250 - 3 + 100 + 4000000000L, native.Call("narrow", 0x7FFFFF00L | 250, 0x1234_0000 | 0xFFFD, 1, unchecked((long)0xABCD_0000_0000_0000) | 4000000000L), "narrow arguments with unknown upper bits are extended on the way in");
    }

    // ---- memory

    /// <summary>
    /// Tables of every kind, read by an index the proof bounds and by a constant; strided addresses at every stride the
    /// address modes have and some they lack; offsets both ways; and all of it with more addresses alive than registers.
    /// </summary>
    [Law("x86/memory")]
    public static void MemoryForms() {
        var kinds = new (string Type, string[] Values, long[] Raw)[] {
            ("bool", ["true", "false", "true"], [1, 0, 1]), ("i8", ["-128", "0", "127"], [-128, 0, 127]), ("u8", ["0", "200", "255"], [0, 200, 255]),
            ("i16", ["-32768", "1", "32767"], [-32768, 1, 32767]), ("u16", ["0", "1", "65535"], [0, 1, 65535]), ("i32", ["-2147483648", "5", "2147483647"], [int.MinValue, 5, int.MaxValue]),
            ("u32", ["0", "5", "4294967295"], [0, 5, uint.MaxValue]), ("i64", ["-9223372036854775808", "5", "9223372036854775807"], [long.MinValue, 5, long.MaxValue]),
            ("u64", ["0", "5", "18446744073709551615"], [0, 5, -1]), ("fixed64", ["-1", "0.5", "2"], [-65536, 32768, 131072]), ("fixed32", ["-1", "0.5", "2"], [-65536, 32768, 131072]),
        };
        var strides = new[] { 1, 2, 3, 4, 8, 12, 24 };
        var pir = "module m\n\n" + string.Concat(kinds.Select(k => $"table @t_{k.Type} {k.Type} [{string.Join(", ", k.Values)}]\n\n"))
            + string.Concat(kinds.Select(k => $"fn @at_{k.Type}(%i: u32) -> ({k.Type}) effect pure {{\n  %p = prove %i, 0, 2\n  %x = lookup {k.Type}, @t_{k.Type}, %p\n  return %x\n}}\n\nfn @last_{k.Type}() -> ({k.Type}) effect pure {{\n  %i = const u32 2\n  %x = lookup {k.Type}, @t_{k.Type}, %i\n  return %x\n}}\n\n"))
            + "table @f float32 [0.5, -2]\n\nfn @at_f32(%i: u32) -> (float32) effect floats {\n  %p = prove %i, 0, 1\n  %x = lookup float32, @f, %p\n  return %x\n}\n\n"
            + string.Concat(strides.Select(s => $"fn @step_{s}(%p: ptr, %i: i32) -> (i64) effect node {{\n  %q = index %p, %i, {s}\n  %b = offset %q + -8\n  %x = load i64, %b + 8\n  return %x\n}}\n\n"))
            + "fn @many(%p: ptr, %i: u32) -> (i64) effect node {\n  %k = const i64 3\n" + string.Concat(Enumerable.Range(0, 20).Select(n => $"  %a{n} = offset %p + {8 * n}\n"))
            + string.Concat(Enumerable.Range(0, 20).Select(n => $"  %q{n} = index %a{n}, %i, 8\n  %x{n} = load i64, %q{n} + 0\n  %y{n} = mul.wrap %x{n}, %k\n  store %y{n}, %q{n} + 0\n"))
            + "  %s0 = const i64 0\n" + string.Concat(Enumerable.Range(0, 20).Select(n => $"  %z{n} = load i64, %a{n} + 0\n  %s{n + 1} = add.wrap %s{n}, %z{n}\n")) + "  return %s20\n}\n";
        var module = Parser.Parse(pir);
        Verifier.Verify(module);
        using var native = Native.Load(module, [.. module.Functions.Select(f => f.Name)]);
        foreach (var (type, _, raw) in kinds) {
            for (var i = 0; i < 3; i++) {
                Assert.Equal(raw[i], native.Call($"at_{type}", i), $"a table of {type} at {i}, extended by its type");
            }
            Assert.Equal(raw[2], native.Call($"last_{type}"), $"a table of {type} at a constant");
        }
        Assert.Equal(-2f, ((delegate* unmanaged<uint, float>)native.Entry("at_f32"))(1), "a table of float32");
        var bytes = Enumerable.Range(0, 512).Select(i => (byte)(i * 7)).ToArray();
        var words = Enumerable.Range(1, 64).Select(i => (long)i).ToArray();
        fixed (byte* b = bytes) {
            foreach (var s in strides) {
                foreach (var i in new[] { -5, 0, 1, 7 }) {
                    Assert.Equal(BitConverter.ToInt64(bytes, 200 + (i * s)), native.Call($"step_{s}", (long)(b + 200), i), $"an index of {i} at a stride of {s}");
                }
            }
        }
        // Each step triples the word one past its own; the sum then runs over the first twenty.
        var want = Enumerable.Range(0, 20).Sum(n => n == 0 ? 1L : 3 * (n + 1));
        fixed (long* w = words) {
            Assert.Equal(want, native.Call("many", (long)w, 1), "twenty addresses alive at once");
        }
    }

    // ---- the stack

    /// <summary>
    /// Frames of one page, several and many: each buffer's first and last bytes are written and read back, zeroed first,
    /// on a thread whose stack has not yet been touched below the caller.
    /// </summary>
    [Law("x86/stack-probes")]
    public static void StackProbes() {
        int[] sizes = [16, 4096, 8192 + 8, 32 * 1024, 40 * 1024, 700 * 1024];
        var sb = new System.Text.StringBuilder("module m\n");
        foreach (var n in sizes) {
            sb.Append($"fn @f{n}(%x: i64) -> (i64) effect node {{\n  %p = stack {n}\n  %was = load i64, %p + 0\n  %end = load u8, %p + {n - 1}\n  store %x, %p + 0\n  %y = load i64, %p + 0\n  %e = convert i64, %end\n  %a = add.wrap %was, %e\n  %r = add.wrap %a, %y\n  return %r\n}}\n");
        }
        var m = Parser.Parse(sb.ToString());
        Verifier.Verify(m);
        using var native = Native.Load(m, [.. m.Functions.Select(f => f.Name)]);
        foreach (var n in sizes) {
            var got = 0L;
            var t = new Thread(() => got = native.Call($"f{n}", 12345) + native.Call($"f{n}", 1), 1024 * 1024);
            t.Start();
            t.Join();
            Assert.Equal(12346L, got, $"a frame of {n} bytes, zeroed each time");
            var code = native.Code.Function($"f{n}");
            var text = native.Code.Text.AsSpan(code.Offset, code.Size);
            // test dword [rsp - 4096 k], eax is 85 84 24 disp32; a long frame walks down in a loop instead.
            Assert.True(n < 4096 ? text.IndexOf((ReadOnlySpan<byte>)[0x85, 0x84, 0x24, 0x00, 0xF0, 0xFF, 0xFF]) < 0 : text.IndexOf((ReadOnlySpan<byte>)[0x85, 0x84, 0x24, 0x00, 0xF0, 0xFF, 0xFF]) >= 0 || text.IndexOf((ReadOnlySpan<byte>)[0x85, 0x00]) >= 0, $"a frame of {n} bytes is probed when it passes a page");
        }
    }

    // ---- walking the stack

    static readonly List<nint> Unwound = [];
    static readonly List<nint> Chained = [];
    static Native? mapped;

    /// <summary>
    /// Walks from here two ways. On Windows, as a debugger does: a context, and RtlVirtualUnwind over whatever function
    /// table each address has, ours among them. Everywhere, the rbp chain: inner's frame is the first link above the
    /// buffer it gave, whose return address lies in middle.
    /// </summary>
    [UnmanagedCallersOnly]
    static void Walk(nint buffer) {
        if (OperatingSystem.IsWindows()) {
            var context = (byte*)NativeMemory.AlignedAlloc(1232, 16);
            NativeMemory.Clear(context, 1232);
            RtlCaptureContext((nint)context);
            ref var rip = ref *(nint*)(context + 0xF8);
            ref var rsp = ref *(nint*)(context + 0x98);
            for (var i = 0; i < 40 && rip != 0; i++) {
                var entry = RtlLookupFunctionEntry(rip, out var image, 0);
                if (entry == 0) {
                    rip = *(nint*)rsp;
                    rsp += 8;
                } else {
                    RtlVirtualUnwind(0, image, rip, entry, (nint)context, out _, out _, 0);
                }
                Unwound.Add(rip);
            }
            NativeMemory.AlignedFree(context);
        }
        var link = buffer;
        while (link < buffer + 512 && mapped!.NameAt(*(nint*)(link + 8)) != "middle") {
            link += 8;
        }
        for (var i = 0; i < 3; i++) {
            Chained.Add(*(nint*)(link + 8));
            link = *(nint*)link;
        }
    }

    /// <summary>
    /// outer → middle (a probed frame, saved registers) → inner → C#. On Windows RtlVirtualUnwind walks back out through
    /// all of them and the thunks by the UNWIND_INFO registered as the stub will register it, and on into the C# above;
    /// on every OS so does the rbp chain.
    /// </summary>
    [Law("x86/walk")]
    public static void StackWalk() {
        var pir = $$"""
            module m

            extern @walk {{Conv}} "test" "walk" (ptr) -> () effect node

            fn @inner(%x: i64) -> (i64) effect node {
              %p = stack 16
              call @walk(%p)
              return %x
            }

            fn @middle(%x: i64) -> (i64) effect node {
              %big = stack 12000
              store %x, %big + 8
              %a = mul.wrap %x, %x
              %b = mul.wrap %a, %x
              %c = mul.wrap %b, %x
              %d = mul.wrap %c, %x
              %r = call @inner(%x) -> (i64)
              %s = add.wrap %r, %a
              %t = add.wrap %s, %b
              %u = add.wrap %t, %c
              %v = add.wrap %u, %d
              return %v
            }

            fn @outer(%x: i64) -> (i64) effect node {
              %r = call @middle(%x) -> (i64)
              %s = add.wrap %r, %x
              return %s
            }
            """;
        var imports = new Dictionary<string, nint> { ["walk"] = (nint)(delegate* unmanaged<nint, void>)&Walk };
        using var native = Native.Load(pir, ["outer"], imports);
        using var rows = native.RegisterUnwind();
        mapped = native;
        Unwound.Clear();
        Chained.Clear();
        Assert.Equal(2 + 4 + 8 + 16 + 32 + 2L, native.Call("outer", 2), "the functions compute");
        if (OperatingSystem.IsWindows()) {
            var seen = Unwound.Select(native.NameAt).ToList();
            Assert.Equal("out win64 fn(ptr)->() < inner < middle < outer < in outer", string.Join(" < ", seen.Where(n => n is not null)), "RtlVirtualUnwind's walk through our frames, innermost first");
            Assert.True(Unwound.Skip(seen.FindLastIndex(n => n is not null) + 1).Count(a => a != 0) >= 2, "the walk goes on into the C# that called");
        }
        Assert.Equal("middle < outer < in outer", string.Join(" < ", Chained.Select(native.NameAt)), "the rbp chain from inner, innermost first");
    }

    [LibraryImport("kernel32")] private static partial void RtlCaptureContext(nint context);
    [LibraryImport("kernel32")] private static partial nint RtlLookupFunctionEntry(nint address, out nint image, nint history);
    [LibraryImport("kernel32")] private static partial nint RtlVirtualUnwind(uint handler, nint image, nint address, nint entry, nint context, out nint data, out nint frame, nint pointers);
}
