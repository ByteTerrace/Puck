using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Modules of the node mapped over a machine that is made up: a HostTable whose time is virtual and whose symbols are the stand-in's own, so a law
/// decides what the system answers and sees what it was asked. A fault found in a call is thrown when the call into the modules returns.
/// </summary>
internal abstract unsafe class StandIn : IDisposable {
    static readonly (string Name, string Takes, string Gives)[] Host = [
        ("log", "ptr, u64", ""), ("now_ns", "", "u64"), ("sym", "ptr, ptr", "ptr"), ("object", "ptr, ptr", "ptr"), ("wait", "ptr, u32, u64", "u32"), ("wake", "ptr, u32", ""),
    ];
    internal static string[] Doors => [.. Host.Select(h => h.Name), "release", "quiescent", .. Enumerable.Range(0, 10).Select(i => $"call{i}")];

    /// <summary>The host's entries as Puck functions over foreign host_*, and call0 to call9, which enter a Puck function from this platform's convention.</summary>
    internal static string HostPir { get; } = Written();

    static string Written() {
        var conv = Native.Platform == Convention.Win64 ? "win64" : "sysv";
        var s = new StringBuilder("module host\n");
        foreach (var (name, takes, gives) in Host) {
            var types = takes.Split(", ", StringSplitOptions.RemoveEmptyEntries);
            var given = string.Join(", ", types.Select((_, i) => $"%a{i}"));
            s.Append($"\nextern @host_{name} {conv} \"test\" \"host_{name}\" ({takes}) -> ({gives}) effect node\n")
                .Append($"\nfn @{name}({string.Join(", ", types.Select((t, i) => $"%a{i}: {t}"))}) -> ({gives}) effect node {{\n  {(gives == "" ? "" : "%r = ")}call @host_{name}({given}) -> ({gives})\n  return{(gives == "" ? "" : " %r")}\n}}\n");
        }
        // Both stand-in hosts lend the same bytes on every object call and free them together.
        s.Append("\nfn @release(%view: ptr) -> () effect node {\n  return\n}\n");
        s.Append("\nfn @quiescent() -> () effect node {\n  return\n}\n");
        for (var n = 0; n < 10; n++) {
            s.Append($"\nfn @call{n}(%f: ptr{string.Concat(Enumerable.Range(0, n).Select(i => $", %a{i}: u64"))}) -> (u64) effect node {{\n  %r = callptr puck %f({string.Join(", ", Enumerable.Range(0, n).Select(i => $"%a{i}"))}) -> (u64)\n  return %r\n}}\n");
        }
        return s.ToString();
    }

    /// <summary>Foreign functions of a convention, each of so many arguments: each asks the stand-in that is called (<see cref="Asked"/>) by its place in the list.</summary>
    protected static Native Entries(Convention convention, IReadOnlyList<(string Name, int Arguments)> called) {
        var s = new StringBuilder($"module entries\n\nextern @driver {(Native.Platform == Convention.Win64 ? "win64" : "sysv")} \"laws\" \"driver\" (u32, ptr) -> (u64) effect node\n");
        for (var i = 0; i < called.Count; i++) {
            var n = called[i].Arguments;
            s.Append($"\nfn @{called[i].Name}({string.Join(", ", Enumerable.Range(0, n).Select(k => $"%a{k}: u64"))}) -> (u64) effect node {{\n  %which = const u32 {i}\n  %given = stack 128\n")
                .AppendJoin("", Enumerable.Range(0, n).Select(k => $"  store %a{k}, %given + {8 * k}\n")).Append("  %r = call @driver(%which, %given) -> (u64)\n  return %r\n}\n");
        }
        return Native.Load(s.ToString(), [.. called.Select(c => c.Name)], new Dictionary<string, nint> { ["driver"] = (nint)(delegate* unmanaged<uint, long*, ulong>)&Driver }, convention);
    }

    static readonly Lazy<Native> Door = new(() => Native.Load(HostPir, Doors, new Dictionary<string, nint> {
        ["host_log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&Log,
        ["host_now_ns"] = (nint)(delegate* unmanaged<ulong>)&Now,
        ["host_sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Sym,
        ["host_object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Object,
        ["host_wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&Wait,
        ["host_wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&Wake,
    }));

    [ThreadStatic] static StandIn? current;
    readonly ProductLaws.Mapping code;
    readonly Func<string, ModuleProduct> modules;
    readonly string[] order;
    readonly Dictionary<Digest, (nint At, int Length)> objects = [];
    readonly List<nint> memory = [];
    Exception? fault;

    /// <summary>The node's modules, as the node has them.</summary>
    public static Compiled Compiled => MappedModules.Node.Value;
    public nint Table { get; }
    public ulong Clock { get; set; } = 1_000_000_000;
    /// <summary>What was called and said, a line each; <c>frame n</c> and the like are the law's own marks.</summary>
    public List<string> Lines { get; } = [];
    /// <summary>Whether calls are written down.</summary>
    public bool Records { get; set; } = true;

    protected StandIn(Func<string, ModuleProduct> modules, string os, string root, params Compiled[] products) {
        this.modules = modules;
        order = Order(modules, os, root);
        CodeSlot Slot(PkmImport i) => i.Kind switch {
            ImportKind.DataCell => CodeSlot.DataCell,
            ImportKind.Platform => CodeSlot.PlatformThunk,
            _ => new CodeSlot((uint)Array.FindIndex(order, m => modules(m).Interface.Hash == i.Interface), i.Ordinal),
        };
        code = new(Plans.Slice with { Code = order.Select(m => new CodeEntry(modules(m).Image, modules(m).Code!.Imports.Select(Slot).ToArray())).ToArray() }, ProductLaws.Objects(products));
        Table = Room(4096);
        HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>((void*)Table, 32));
        (*(uint*)(Table + 32), *(uint*)(Table + 36), *(uint*)(Table + 40), *(uint*)(Table + 44), *(uint*)(Table + 52)) = (1, 2, 1, 4096, (uint)HostTable.Entries.Count);
        foreach (var name in Host.Select(h => h.Name).Append("release").Append("quiescent")) {
            Gives(name, Door.Value);
        }
    }

    /// <summary>The host's entry of that name is this code's function.</summary>
    protected void Gives(string name, Native from) => *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name))) = from.Body(name);

    /// <summary>The modules that some rest on, and those, each after what it imports, with the implementation of Os given for the interface.</summary>
    public static string[] Order(Func<string, ModuleProduct> module, string os, params string[] roots) {
        var found = new List<string>();
        void Add(string name) {
            foreach (var i in module(name).Imports.Select(i => i == "Os" ? os : i)) {
                Add(i);
            }
            if (!found.Contains(name)) {
                found.Add(name);
            }
        }
        foreach (var root in roots) {
            Add(root);
        }
        return [.. found];
    }

    /// <summary>64-aligned zeroed memory that lives as long as this does.</summary>
    public nint Room(int bytes) {
        var at = (nint)NativeMemory.AlignedAlloc((nuint)Math.Max(bytes, 8), 64);
        new Span<byte>((void*)at, Math.Max(bytes, 8)).Clear();
        memory.Add(at);
        return at;
    }

    public nint Room(ReadOnlySpan<byte> given) {
        var at = Room(given.Length);
        given.CopyTo(new Span<byte>((void*)at, given.Length));
        return at;
    }

    /// <summary>An object host.object gives, by its name; where its name lies.</summary>
    public nint Serve(byte[] bytes) {
        var d = Digest.Of(bytes);
        if (!objects.ContainsKey(d)) {
            objects[d] = (Room(bytes), bytes.Length);
        }
        return Room(d.Bytes);
    }

    (long At, int Takes) Export(string module, string export) {
        var exports = modules(module).Interface.Exports;
        var ordinal = Enumerable.Range(0, exports.Count).Single(i => exports[i].Name == export);
        return (code.Export((uint)Array.IndexOf(order, module), (uint)ordinal), exports[ordinal].Signature.Args.Count);
    }

    /// <summary>Calls a module's export by name, with what it takes; a fault of the stand-in's is thrown here.</summary>
    public long Call(string module, string export, params long[] args) {
        var (at, takes) = Export(module, export);
        Enter.Fits($"{module}.{export}", takes, args.Length);
        var before = current;
        current = this;
        try {
            var r = Door.Value.Call($"call{args.Length}", [at, .. args]);
            if (fault is { } e) {
                fault = null;
                throw new LawFailure($"in the stand-in, during {module}.{export}: {e.Message}");
            }
            return r;
        } finally {
            current = before;
        }
    }

    /// <summary>An export to be called over and over, with nothing in the way: a door of this platform's convention, and what it is given first.
    /// This thread's calls reach this stand-in from here on.</summary>
    public (nint Door, long Export) Entered(string module, string export, int arguments) {
        current = this;
        return (Door.Value.Entry($"call{arguments}"), Export(module, export).At);
    }

    public virtual void Dispose() {
        current = current == this ? null : current;
        code.Dispose();
        foreach (var at in memory) {
            NativeMemory.AlignedFree((void*)at);
        }
    }

    // ---- what a stand-in decides

    /// <summary>The address of a library's symbol, or 0 where the system has none.</summary>
    protected abstract nint Found(string library, string name);
    /// <summary>What a foreign function of <see cref="Entries"/> answers; a fault gives <see cref="Failed"/>.</summary>
    protected abstract ulong Asked(int which, long* a);
    protected virtual ulong Failed => 0;
    protected virtual uint Waited(nint address, uint expected, ulong ns) => 2;
    protected virtual void Woken(nint address) { }

    protected void Say(string line) {
        if (Records) {
            Lines.Add(line);
        }
    }

    // ---- the host

    static T Try<T>(Func<StandIn, T> body, T failed) {
        try {
            // The native caller still has to run to its return, including looking up the next destroy command.
            return body(current!);
        } catch (Exception e) {
            current!.fault ??= e;
            return failed;
        }
    }

    [UnmanagedCallersOnly] static void Log(nint p, ulong n) => Try(s => { s.Say($"log {Encoding.UTF8.GetString((byte*)p, (int)n)}"); return 0; }, 0);
    [UnmanagedCallersOnly] static ulong Now() => Try(s => s.Clock, 0UL);
    [UnmanagedCallersOnly] static nint Sym(nint library, nint name) => Try(s => s.Found(Marshal.PtrToStringUTF8(library)!, Marshal.PtrToStringUTF8(name)!), (nint)0);
    [UnmanagedCallersOnly] static uint Wait(nint address, uint expected, ulong ns) => Try(s => Volatile.Read(ref *(uint*)address) != expected ? 1u : s.Waited(address, expected, ns), 2u);
    [UnmanagedCallersOnly] static void Wake(nint address, uint count) => Try(s => { s.Woken(address); return 0; }, 0);
    [UnmanagedCallersOnly] static ulong Driver(uint which, long* a) => Try(s => s.Asked((int)which, a), current!.Failed);

    [UnmanagedCallersOnly] static nint Object(nint digest, nint length) => Try(s => {
        if (!s.objects.TryGetValue(new Digest(new ReadOnlySpan<byte>((void*)digest, 32)), out var o)) {
            return 0;
        }
        *(long*)length = o.Length;
        return o.At;
    }, (nint)0);
}
