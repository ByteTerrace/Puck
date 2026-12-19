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

    static Compiled Compile(params string[] sources) => new Session().Compile([.. sources.Select((s, i) => new Source($"s{i}.puck", s))], sources.Any(s => s.StartsWith("node ", StringComparison.Ordinal)));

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

    /// <summary>
    /// The importer's image bound to each implementation as the stub binds a plan (spec/image.md §5: the binding check,
    /// PKM22 and PKM23 among it, then two phases), and run through it with a HostTable whose now_ns is a Puck function.
    /// </summary>
    [Law("interfaces/binds")]
    public static void Binds() {
        var table = stackalloc byte[HostTable.Size];
        foreach (var (impl, name, expected) in new[] { (Linux, "LinuxClock", 2000UL), (Other, "OtherClock", 16001UL) }) {
            var c = Good(Declared, impl, Importer);
            var clock = c.Modules[name];
            var timer = c.Modules["Timer"];
            var plan = Plans.Slice with { Code = new CodeEntry[] {
                new(clock.Image, Seq<CodeSlot>.Empty),
                new(timer.Image, timer.Code!.Imports.Select(i => new CodeSlot(0, i.Ordinal)).ToArray()),
            } };
            using var code = new ProductLaws.Mapping(plan, ProductLaws.Objects(c));
            new Span<byte>(table, HostTable.Size).Clear();
            HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>(table, 32));
            *(nint*)(table + HostTable.Offset(1)) = Host.Value.Body("now");
            Assert.Equal((long)expected, Host.Value.Call("enter", code.Export(1, 0), (nint)table), $"twice() through {name}");
        }
    }

    /// <summary>now_ns as the stub gives it, a Puck function (spec/abi.md §5), and a Puck caller to enter the export.</summary>
    static readonly Shared<Native> Host = new("the interface laws' host", () => Native.Load("""
        module h

        fn @now() -> (u64) effect node {
          %t = const u64 1000
          return %t
        }

        fn @enter(%f: ptr, %h: ptr) -> (u64) effect node {
          %r = callptr puck %f(%h) -> (u64)
          return %r
        }
        """, ["now", "enter"]));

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

    const string Scheduler = """
        module sched
        import Timer
        state {
          t: u64 = 0
        }
        export fn run(host: Host, node: &State, boot: ptr) -> u32 {
          node.t = Timer.twice(host)
          return 0
        }
        """;

    static string NodeWith(string instances) =>
        "node Linux {\n  os linux\n  rate 60\n  worlds 1\n  retiring 2\n" + instances + "\n  entry sched()\n  budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }\n}\n";

    /// <summary>
    /// A plan binds an import of a declared interface to the implementation it instances, whatever else the session
    /// compiled: here OtherClock comes first and the node instances LinuxClock, so Timer's imports go to LinuxClock's image.
    /// </summary>
    [Law("interfaces/compose-binds-instance")]
    public static void ComposeBindsInstance() {
        foreach (var (chosen, other) in new[] { ("LinuxClock", "OtherClock"), ("OtherClock", "LinuxClock") }) {
            var c = Good(Declared, Other, Linux, Importer, Scheduler, NodeWith($"  {chosen}()"));
            var plan = c.Worlds.Single(w => w.World == "Linux").Plan;
            var timer = plan.Code.Single(e => e.Image == c.Modules["Timer"].Image);
            var bound = timer.Slots.Where((s, k) => c.Modules["Timer"].Code!.Imports[k].Kind == ImportKind.Function).Select(s => plan.Code[(int)s.Target].Image).Distinct().ToList();
            Assert.Equal(1, bound.Count, "Timer's imports go to one image");
            Assert.True(bound[0] == c.Modules[chosen].Image, $"with {chosen} instanced, Timer's Clock imports bind to it, not to {(bound[0] == c.Modules[other].Image ? other : bound[0].ToString())}");
            Assert.True(plan.Code.All(e => e.Image != c.Modules[other].Image), $"{other}, which the plan does not instance, is not in it");
        }
    }

    [Law("interfaces/refuse-compose-none")]
    public static void RefuseComposeNone() => Refused("W012", "a plan that imports a declared interface and instances no implementation of it", Declared, Linux, Importer, Scheduler, NodeWith(""));

    [Law("interfaces/refuse-compose-two")]
    public static void RefuseComposeTwo() => Refused("W012", "a plan that instances two implementations of one declared interface", Declared, Other, Linux, Importer, Scheduler, NodeWith("  LinuxClock()\n  OtherClock()"));
}
