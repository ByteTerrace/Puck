using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// `foreign c` (spec/abi.md §2, spec/image.md §2 kind 3): one image calls C functions through pointers on either platform.
/// Its text holds a System V and a Win64 thunk for each c signature; the map seals the platform's into the signature's
/// slot. The targets here are C# functions marked UnmanagedCallersOnly, which are this platform's C convention on both
/// Linux and Windows, so the same law proves the platform's thunk on each.
/// </summary>
public static unsafe class ForeignCLaws {
    const string Source = """
        module Calls
        foreign c {
          fn magnitude(x: i64) -> i64
          fn larger(a: float32, b: float32) -> float32
          fn seven(a: i32, b: ptr, c: u64, d: u32, e: i32, f: i32, g: i32) -> i32
          fn nothing(x: u32)
        }
        export fn absolute(f: ptr, x: i64) -> i64 { return magnitude(f, x) }
        export fn most(f: ptr, a: float32, b: float32) -> float32 { return larger(f, a, b) }
        export fn spread(f: ptr, a: i32, b: ptr, c: u64, d: u32) -> i32 { return seven(f, a, b, c, d, -5, 6, -7) }
        export fn twice(f: ptr, x: u32) -> u32 {
          nothing(f, x)
          nothing(f, wrap(x + 1))
          return x
        }
        """;

    static Convention Platform => OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;

    static ModuleProduct Compile(string text) {
        var c = new Session().Compile([new Compiler.Source("calls.puck", text)], false);
        Assert.True(c.Succeeded, $"the module compiles:\n{string.Join("\n", c.Diagnostics)}");
        return c.Modules["Calls"];
    }

    [UnmanagedCallersOnly] static long Magnitude(long x) => Math.Abs(x);
    [UnmanagedCallersOnly] static float Larger(float a, float b) => Math.Max(a, b);
    [UnmanagedCallersOnly] static int Seven(int a, nint b, ulong c, uint d, int e, int f, int g) => (int)(a + (long)b + (long)c + d + (10 * e) + (100 * f) + (1000 * g));
    static uint last;
    static uint calls;
    [UnmanagedCallersOnly] static void Nothing(uint x) {
        last = x;
        calls++;
    }

    /// <summary>The image mapped as the stub maps it (spec/image.md §5), each platform slot sealed with this platform's thunk.</summary>
    sealed class Mapped : IDisposable {
        public nint Base { get; }
        readonly nuint size;
        public Pkm Image { get; }

        public Mapped(Pkm image, Convention platform) {
            Image = image;
            size = (nuint)image.Extent;
            Base = Native.Memory.Allocate(size);
            image.Text.CopyTo(new Span<byte>((void*)Base, image.Text.Length));
            image.Const.CopyTo(new Span<byte>((void*)(Base + (nint)image.ConstRva), image.Const.Length));
            for (var s = 0; s < image.Imports.Count; s++) {
                var i = image.Imports[s];
                Assert.Equal(ImportKind.Platform, i.Kind, $"import {s}'s kind: this module imports nothing but its own platform thunks");
                *(nint*)(Base + (nint)image.BindingRva + (8 * s)) = Base + (nint)i.ThunkFor(platform);
            }
            Native.Memory.Protect(Base, image.ConstRva, true);
            if (size > image.ConstRva) {
                Native.Memory.Protect(Base + (nint)image.ConstRva, size - image.ConstRva, false);
            }
        }

        public nint Export(int ordinal) => Base + (nint)Image.Exports[ordinal].Offset;
        public void Dispose() => Native.Memory.Free(Base, size);
    }

    /// <summary>Trampolines from this platform's convention into the Puck ABI, made by the compiler's own inbound thunks.</summary>
    static readonly Lazy<Native> Enter = new(() => Native.Load("""
        module t

        fn @i64(%e: ptr, %f: ptr, %x: i64) -> (i64) effect node {
          %r = callptr puck %e(%f, %x) -> (i64)
          return %r
        }

        fn @float32(%e: ptr, %f: ptr, %a: float32, %b: float32) -> (float32) effect node {
          %r = callptr puck %e(%f, %a, %b) -> (float32)
          return %r
        }

        fn @spread(%e: ptr, %f: ptr, %a: i32, %b: ptr, %c: u64, %d: u32) -> (i32) effect node {
          %r = callptr puck %e(%f, %a, %b, %c, %d) -> (i32)
          return %r
        }

        fn @u32(%e: ptr, %f: ptr, %x: u32) -> (u32) effect node {
          %r = callptr puck %e(%f, %x) -> (u32)
          return %r
        }
        """, ["i64", "float32", "spread", "u32"]));

    [Law("foreign-c/calls")]
    public static void Calls() {
        var product = Compile(Source);
        Assert.True(product.Code is not null, "a module whose foreign functions are all c, reached through pointers, has an image");
        using var m = new Mapped(product.Code!, Platform);
        var t = Enter.Value;
        Assert.Equal(1234567890123L, Native.Call(t.Entry("i64"), [m.Export(0), (nint)(delegate* unmanaged<long, long>)&Magnitude, -1234567890123L]), "absolute(-1234567890123) through an i64 c call");
        var most = (delegate* unmanaged<nint, nint, float, float, float>)t.Entry("float32");
        Assert.Equal(2.5f, most(m.Export(1), (nint)(delegate* unmanaged<float, float, float>)&Larger, -7.25f, 2.5f), "most(-7.25, 2.5): float32 arguments and result by value");
        var spread = Native.Call(t.Entry("spread"), [m.Export(2), (nint)(delegate* unmanaged<int, nint, ulong, uint, int, int, int, int>)&Seven, -1, 20, 300, 4000]);
        Assert.Equal((long)(-1 + 20 + 300 + 4000 - 50 + 600 - 7000), (long)(int)spread, "seven arguments, the last on the stack on both platforms");
        calls = 0;
        Assert.Equal(41L, Native.Call(t.Entry("u32"), [m.Export(3), (nint)(delegate* unmanaged<uint, void>)&Nothing, 41]), "a c call with no result returns to its caller");
        Assert.Equal((2u, 42u), (calls, last), "the result-less c function ran twice, the second time with 42");
    }

    [Law("foreign-c/one-image")]
    public static void OneImage() {
        var a = Compile(Source).Code!;
        var b = Compile(Source).Code!;
        Assert.Bytes(a.Encode(), b.Encode(), "the image compiled twice");
        var platform = a.Imports.Where(i => i.Kind == ImportKind.Platform).ToList();
        Assert.Equal(4, platform.Count, "platform imports: one per c signature");
        var signatures = new[] { "c fn(i64)->i64", "c fn(float32,float32)->float32", "c fn(i32,ptr,u64,u32,i32,i32,i32)->i32", "c fn(u32)->()" }.Select(Signature.Parse).ToList();
        foreach (var s in signatures) {
            var i = platform.SingleOrDefault(p => p.Signature == s.Hash);
            Assert.True(i is not null, $"an import names {s.Text}");
            foreach (var conv in new[] { Convention.SysV, Convention.Win64 }) {
                var thunk = Thunks.MakeOutbound(s.On(conv)).Code;
                var at = (int)i!.ThunkFor(conv);
                Assert.Bytes(thunk, a.Text.AsSpan(at, thunk.Length), $"{s.Text}'s {conv} thunk at {at}");
            }
        }
        // the same bytes serve both: the text has no branch on the platform, only the slots differ once mapped
        Assert.Equal(a.Encode().Length, Pkm.Decode(a.Encode()).Encode().Length, "the image reads back");
    }

    [Law("foreign-c/executable-platform")]
    public static void ExecutablePlatform() {
        // a program is for one platform: link resolves c to that platform's convention, one thunk per signature
        var source = Source.Replace("module Calls", "module Calls\nentry(start: ptr) -> u32 {\n  let r = magnitude(start, -1)\n  return 0\n}", StringComparison.Ordinal);
        var c = new Session().Compile([new Compiler.Source("calls.puck", source)], false);
        Assert.True(c.Succeeded, $"the program compiles:\n{string.Join("\n", c.Diagnostics)}");
        foreach (var (platform, own, other) in new[] { (Executables.ExecutablePlatform.Linux, "sysv", "win64"), (Executables.ExecutablePlatform.Windows, "win64", "sysv") }) {
            var image = Builder.Executable(c.Modules["Calls"], c.Modules, platform);
            var names = image.Symbols!.Select(s => s.Name).ToList();
            Assert.True(names.Contains($"out:{own}:fn(i64)->i64") && !names.Any(n => n.StartsWith($"out:{other}:", StringComparison.Ordinal)), $"{platform}'s program calls through its own thunk only: [{string.Join(", ", names)}]");
        }
    }

    [Law("foreign-c/refuse-callback")]
    public static void RefuseCallback() {
        var c = new Session().Compile([new Compiler.Source("calls.puck", "module Calls\nforeign c {\n  fn back(x: u32) -> u32 {\n    return x\n  }\n}\n")], false);
        Assert.True(c.Diagnostics.Any(d => d.Code == "E008"), $"a c function with a body is refused with E008:\n{string.Join("\n", c.Diagnostics)}");
    }

    [Law("image/refuse-platform-import")]
    public static void RefusePlatformImport() {
        var good = Compile(Source).Code!;
        var i = good.Imports[0];
        foreach (var (what, bad) in new[] {
            ("thunks at one offset", i with { Win64Thunk = i.SysVThunk }),
            ("a thunk past text", i with { Win64Thunk = (uint)good.Text.Length + 16 }),
            ("an unaligned thunk", i with { Ordinal = i.Ordinal + 1 }),
            ("an interface", i with { Interface = good.Interface }),
        }) {
            var image = good with { Imports = new[] { bad }.Concat(good.Imports.Skip(1)).ToArray() };
            Assert.Refuses("PKM13", () => Pkm.Decode(image.Encode()), $"a platform import with {what}");
        }
        var cell = good with { Imports = new[] { PkmImport.Cell() with { Win64Thunk = 16 } }.Concat(good.Imports.Skip(1)).ToArray() };
        Assert.Refuses("PKM10", () => Pkm.Decode(cell.Encode()), "a data cell with a non-zero second word");
    }
}
