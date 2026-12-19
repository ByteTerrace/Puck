using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Declared interfaces (spec/lang.md §9): the hash is the declaration's own (its name, signatures, types, effects and cost
/// ceilings), every implementation conforms to it and carries it, so an importer's image is one image whichever
/// implementation a plan binds; a platform interface makes its implementations os modules, which alone (with programs and
/// library modules) declare fixed conventions and call host.sym.
/// </summary>
public static unsafe class InterfaceLaws {
    const string Declared = """
        interface Clock platform {
          fn now(host: Host) -> u64
          fn scaled(x: u64, by: u32) -> u64 pure
          cost { operations 4096, stack 128 KiB }
        }
        """;

    const string Linux = """
        module LinuxClock implements Clock
        foreign sysv {
          fn tick(arg: u64) -> u64
        }
        export fn now(host: Host) -> u64 { return host.now_ns() }
        export fn scaled(x: u64, by: u32) -> u64 { return wrap(x * u64(by)) }
        """;

    // another implementation, with a different body (and so different measured costs)
    const string Other = """
        module OtherClock implements Clock
        export fn now(host: Host) -> u64 {
          var t: u64 = 0
          for i in 0..8 {
            t = wrap(t + host.now_ns())
          }
          return t
        }
        export fn scaled(x: u64, by: u32) -> u64 { return wrap(x * u64(by) + 1) }
        """;

    const string Importer = """
        module Timer
        import Clock
        export fn twice(host: Host) -> u64 { return Clock.scaled(Clock.now(host), 2) }
        """;

    static Compiled Compile(params string[] sources) => new Session().Compile([.. sources.Select((s, i) => new Source($"s{i}.puck", s))], false);

    static Compiled Good(params string[] sources) {
        var c = Compile(sources);
        Assert.True(c.Succeeded, $"the sources compile:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    }

    static void Refused(string code, string because, params string[] sources) {
        var c = Compile(sources);
        Assert.True(c.Diagnostics.Any(d => d.Code == code), $"{because} is refused with {code}:\n{string.Join("\n", c.Diagnostics)}");
    }

    [Law("interfaces/one-hash")]
    public static void OneHash() {
        var a = Good(Declared, Linux, Importer);
        var b = Good(Declared, Other, Importer);
        var (linux, other) = (a.Modules["LinuxClock"], b.Modules["OtherClock"]);
        Assert.Equal(linux.Interface.Hash, other.Interface.Hash, "two implementations of Clock: their interface hashes");
        Assert.Equal("Clock", linux.Interface.Module, "the interface product names the interface, not the implementation");
        Assert.Equal(("Clock", "Clock"), (linux.Implements, other.Implements), "each product records the interface it implements");
        Assert.Equal(linux.Interface.Hash, linux.Code!.Interface, "the implementation's image carries the declared hash");
        var importer = a.Modules["Timer"].Code!;
        Assert.Bytes(importer.Encode(), b.Modules["Timer"].Code!.Encode(), "the importer's image, compiled beside either implementation");
        Assert.True(importer.Imports.All(i => i.Interface == linux.Interface.Hash), "the importer's imports name the declared interface's hash");
        Assert.True(linux.Interface.Exports.All(e => e.Operations == 12 && e.Stack == 17), "the hash holds the declared ceilings (2^12 operations, 2^17 bytes of stack), never a measured cost");
    }

    /// <summary>The importer's image bound to each implementation by the seal phase's checks, then run.</summary>
    [Law("interfaces/binds")]
    public static void Binds() {
        foreach (var impl in new[] { Linux, Other }) {
            var c = Good(Declared, impl, Importer);
            var clock = c.Modules.Values.Single(m => m.Implements == "Clock").Code!;
            var timer = c.Modules["Timer"].Code!;
            var bases = new List<(nint, nuint)>();
            nint Map(Pkm image, Func<int, nint> slot) {
                var size = (nuint)image.Extent;
                var at = Native.Memory.Allocate(size);
                image.Text.CopyTo(new Span<byte>((void*)at, image.Text.Length));
                image.Const.CopyTo(new Span<byte>((void*)(at + (nint)image.ConstRva), image.Const.Length));
                for (var s = 0; s < image.Imports.Count; s++) {
                    *(nint*)(at + (nint)image.BindingRva + (8 * s)) = slot(s);
                }
                Native.Memory.Protect(at, image.ConstRva, true);
                if (size > image.ConstRva) {
                    Native.Memory.Protect(at + (nint)image.ConstRva, size - image.ConstRva, false);
                }
                bases.Add((at, size));
                return at;
            }
            try {
                var clockBase = Map(clock, _ => 0);
                var timerBase = Map(timer, s => {
                    var i = timer.Imports[s];
                    Assert.Equal(clock.Interface, i.Interface, $"import {s}'s interface against its target's (PKM22)");
                    Assert.Equal(clock.Exports[(int)i.Ordinal].Signature, i.Signature, $"import {s}'s signature against export {i.Ordinal}'s (PKM23)");
                    return clockBase + (nint)clock.Exports[(int)i.Ordinal].Offset;
                });
                using var host = new HostTableBlock();
                var r = (ulong)Native.Call(Enter.Value.Entry("one"), [timerBase + (nint)timer.Exports[0].Offset, host.Base]);
                Assert.True(r > 0 && r % 2 == (impl == Other ? 1UL : 0UL), $"twice() through {(impl == Linux ? "LinuxClock" : "OtherClock")} gave {r}");
            } finally {
                foreach (var (b, s) in bases) {
                    Native.Memory.Free(b, s);
                }
            }
        }
    }

    static readonly Lazy<Native> Enter = new(() => Native.Load("""
        module t

        fn @one(%e: ptr, %h: ptr) -> (u64) effect node {
          %r = callptr puck %e(%h) -> (u64)
          return %r
        }
        """, ["one"]));

    /// <summary>
    /// A HostTable with one entry, now_ns, as the stub's would be: a Puck function (spec/abi.md §5), which reaches this
    /// platform's clock through an outbound thunk. A Win64 function put there itself would write its home space over the frame
    /// of the Puck code that calls it.
    /// </summary>
    sealed class HostTableBlock : IDisposable {
        readonly Native code = Native.Load($$"""
            module host

            extern @clock {{(Native.Platform == Convention.Win64 ? "win64" : "sysv")}} "test" "clock" () -> (u64) effect node

            fn @now_ns() -> (u64) effect node {
              %t = call @clock() -> (u64)
              return %t
            }
            """, ["now_ns"], new Dictionary<string, nint> { ["clock"] = (nint)(delegate* unmanaged<ulong>)&Now });
        public nint Base { get; } = Native.Memory.Allocate(4096);
        public HostTableBlock() {
            HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>((void*)Base, 32));
            *(nint*)(Base + HostTable.Offset(1)) = code.Body("now_ns");
        }
        [System.Runtime.InteropServices.UnmanagedCallersOnly] static ulong Now() => (ulong)System.Diagnostics.Stopwatch.GetTimestamp() | 1;
        public void Dispose() {
            Native.Memory.Free(Base, 4096);
            code.Dispose();
        }
    }

    [Law("interfaces/refuse-missing")]
    public static void RefuseMissing() => Refused("N014", "an implementation without one of the interface's functions", Declared, Linux.Replace("export fn scaled(x: u64, by: u32) -> u64 { return wrap(x * u64(by)) }", "", StringComparison.Ordinal));

    [Law("interfaces/refuse-extra")]
    public static void RefuseExtra() => Refused("N014", "an implementation exporting a function the interface lacks", Declared, Linux + "export fn more() -> u32 { return 1 }\n");

    [Law("interfaces/refuse-order")]
    public static void RefuseOrder() => Refused("N014", "an implementation exporting the interface's functions out of its order", Declared,
        "module LinuxClock implements Clock\nexport fn scaled(x: u64, by: u32) -> u64 { return wrap(x * u64(by)) }\nexport fn now(host: Host) -> u64 { return host.now_ns() }\n");

    [Law("interfaces/refuse-signature")]
    public static void RefuseSignature() => Refused("T025", "an implementation whose function's signature differs", Declared, Linux.Replace("fn scaled(x: u64, by: u32)", "fn scaled(x: u64, by: u64)", StringComparison.Ordinal).Replace("u64(by)", "by", StringComparison.Ordinal));

    [Law("interfaces/refuse-effect")]
    public static void RefuseEffect() => Refused("E010", "a node function where the interface declares a pure one", Declared,
        Linux.Replace("export fn scaled(x: u64, by: u32) -> u64 { return wrap(x * u64(by)) }", "export fn scaled(x: u64, by: u32) -> u64 {\n  let p = stack(8)\n  store(u64, p, x)\n  return wrap(load(u64, p) * u64(by))\n}", StringComparison.Ordinal));

    [Law("interfaces/refuse-cost")]
    public static void RefuseCost() => Refused("R010", "a function proved past the interface's operation ceiling", Declared.Replace("operations 4096", "operations 4", StringComparison.Ordinal), Other);

    [Law("interfaces/refuse-no-cost")]
    public static void RefuseNoCost() => Refused("A009", "an interface without its cost bounds", Declared.Replace("  cost { operations 4096, stack 128 KiB }\n", "", StringComparison.Ordinal), Linux);

    [Law("interfaces/refuse-unknown")]
    public static void RefuseUnknown() => Refused("N015", "implements naming no interface", Declared, Linux.Replace("implements Clock", "implements Clok", StringComparison.Ordinal));

    [Law("interfaces/os-only-convention")]
    public static void OsOnlyConvention() {
        Good(Declared, Linux);  // an os module (it implements a platform interface) declares sysv
        var plain = "module Plain\nforeign sysv {\n  fn tick(arg: u64) -> u64\n}\nexport fn go(f: ptr) -> u64 { return tick(f, 1) }\n";
        Refused("E009", "a fixed convention in a module that is no program, os module or library module", plain);
        Good(plain.Replace("foreign sysv", "foreign c", StringComparison.Ordinal));  // the portable spelling
        Good(plain.Replace("export fn go", "entry(start: ptr) -> u32 {\n  return 0\n}\nexport fn go", StringComparison.Ordinal));  // a program keeps it
        var notPlatform = Declared.Replace("interface Clock platform", "interface Clock", StringComparison.Ordinal);
        Refused("E009", "a fixed convention in a module implementing an interface that is not a platform's", notPlatform, Linux);
    }

    [Law("interfaces/os-only-sym")]
    public static void OsOnlySym() {
        var plain = "module Plain\nexport fn find(host: Host) -> ptr { return host.sym(\"libc.so.6\", \"abs\") }\n";
        Refused("E009", "host.sym in a module that is no program or os module", plain);
        var os = Declared.Replace("fn now(host: Host) -> u64", "fn now(host: Host) -> u64\n  fn find(host: Host) -> ptr", StringComparison.Ordinal);
        Good(os, Linux.Replace("export fn scaled", "export fn find(host: Host) -> ptr { return host.sym(\"libc.so.6\", \"abs\") }\nexport fn scaled", StringComparison.Ordinal));
    }
}
