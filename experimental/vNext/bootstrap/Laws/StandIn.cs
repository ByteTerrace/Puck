using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler.X64;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

internal sealed unsafe partial class GpuStandIn : IDisposable {
    static readonly (string Name, string Takes, string Gives)[] Host = [
        ("log", "ptr, u64", ""), ("now_ns", "", "u64"), ("sym", "ptr, ptr", "ptr"), ("object", "ptr, ptr", "ptr"), ("wait", "ptr, u32, u64", "u32"), ("wake", "ptr, u32", ""),
    ];
    static readonly int[] Arity = [0, 2, 3, 4, 9];
    static string[] Doors => [.. Host.Select(h => h.Name), "release", "quiescent", .. Arity.Select(n => $"call{n}")];
    // PIR thunks forwarding HostTable entries to host_* imports and C#-to-Puck callN trampolines.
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
        // Repeated lookups of one digest borrow the same buffer until Dispose, so release is a no-op.
        s.Append("\nfn @release(%view: ptr) -> () effect node {\n  return\n}\n");
        s.Append("\nfn @quiescent() -> () effect node {\n  return\n}\n");
        foreach (var n in Arity) {
            s.Append($"\nfn @call{n}(%f: ptr{string.Concat(Enumerable.Range(0, n).Select(i => $", %a{i}: u64"))}) -> (u64) effect node {{\n  %r = callptr puck %f({string.Join(", ", Enumerable.Range(0, n).Select(i => $"%a{i}"))}) -> (u64)\n  return %r\n}}\n");
        }
        return s.ToString();
    }

    // Dispatches each Vulkan entry point to `Asked` by its index in `called`.
    static Native Entries(IReadOnlyList<(string Name, int Arguments)> called) {
        var s = new StringBuilder($"module entries\n\nextern @driver {(Native.Platform == Convention.Win64 ? "win64" : "sysv")} \"laws\" \"driver\" (u32, ptr) -> (u64) effect node\n");
        for (var i = 0; i < called.Count; i++) {
            var n = called[i].Arguments;
            s.Append($"\nfn @{called[i].Name}({string.Join(", ", Enumerable.Range(0, n).Select(k => $"%a{k}: u64"))}) -> (u64) effect node {{\n  %which = const u32 {i}\n  %given = stack 128\n")
                .AppendJoin("", Enumerable.Range(0, n).Select(k => $"  store %a{k}, %given + {8 * k}\n")).Append("  %r = call @driver(%which, %given) -> (u64)\n  return %r\n}\n");
        }
        return Native.Load(s.ToString(), [.. called.Select(c => c.Name)], new Dictionary<string, nint> { ["driver"] = (nint)(delegate* unmanaged<uint, long*, ulong>)&Driver });
    }

    static readonly Lazy<Native> Door = new(() => Native.Load(HostPir, Doors, new Dictionary<string, nint> {
        ["host_log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&Log,
        ["host_now_ns"] = (nint)(delegate* unmanaged<ulong>)&Now,
        ["host_sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Sym,
        ["host_object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Object,
        ["host_wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&Wait,
        ["host_wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&Wake,
    }));

    [ThreadStatic] static GpuStandIn? current;
    readonly Mapping code;
    readonly string[] order;
    readonly Dictionary<Digest, (nint At, int Length)> objects = [];
    readonly List<nint> memory = [];
    Exception? fault;
    // Compiled node modules from src/node, src/std, src/os, and src/gpu.
    public static Compiled Compiled => MappedModules.Node.Value;
    public nint Table { get; }
    public ulong Clock { get; set; } = 1_000_000_000;
    public List<string> Lines { get; } = [];
    public GpuStandIn() {
        order = Order(Module, "Stage", "Frames");
        CodeSlot Slot(PkmImport i) => i.Kind switch {
            ImportKind.DataCell => CodeSlot.DataCell,
            ImportKind.Platform => CodeSlot.PlatformThunk,
            ImportKind.Split => CodeSlot.Splits,
            ImportKind.Function => new CodeSlot((uint)Array.FindIndex(order, m => Module(m).Interface.Hash == i.Interface), i.Ordinal),
        };
        code = new(Compiled.Worlds.First().Plan with { Code = order.Select(m => new CodeEntry(Module(m).Image, Module(m).Code!.Imports.Select(Slot).ToArray())).ToArray() }, Products(Compiled, Stage.Value));
        Table = Room(4096);
        HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>((void*)Table, 32));
        (*(uint*)(Table + 32), *(uint*)(Table + 36), *(uint*)(Table + 40), *(uint*)(Table + 44), *(uint*)(Table + 52)) = (1, 2, 1, 4096, (uint)HostTable.Entries.Count);
        foreach (var name in Host.Select(h => h.Name).Append("release").Append("quiescent")) Gives(name, Door.Value);
    }
    // Installs the test double's function body into the HostTable slot for name.
    void Gives(string name, Native from) => *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name))) = from.Body(name);

    // Returns root modules and their transitive dependencies in topological order, substituting os for Os.
    public static string[] Order(Func<string, ModuleProduct> module, string os, params string[] roots) {
        var found = new List<string>();
        void Add(string name) {
            foreach (var i in module(name).Imports.Select(i => i == "Os" ? os : i)) Add(i);
            if (!found.Contains(name)) found.Add(name);
        }
        foreach (var root in roots) Add(root);
        return [.. found];
    }

    // Allocates 64-byte-aligned zeroed memory freed when this GpuStandIn is disposed.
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

    // Registers bytes in the test object store and returns a pointer to its 32-byte digest.
    public nint Serve(byte[] bytes) {
        var d = Digest.Of(bytes);
        if (!objects.ContainsKey(d)) objects[d] = (Room(bytes), bytes.Length);
        return Room(d.Bytes);
    }

    (long At, int Takes) Export(string module, string export) {
        var exports = Module(module).Interface.Exports;
        var ordinal = Enumerable.Range(0, exports.Count).Single(i => exports[i].Name == export);
        return (code.Export((uint)Array.IndexOf(order, module), (uint)ordinal), exports[ordinal].Signature.Args.Count);
    }

    // Invokes an export by name and reports the first recorded callback exception as a `LawFailure` on return.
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

    public void Dispose() {
        current = current == this ? null : current;
        code.Dispose();
        foreach (var at in memory) NativeMemory.AlignedFree((void*)at);
    }

    static T Try<T>(Func<GpuStandIn, T> body, T failed) {
        try {
            // Let the native caller unwind so it can look up any subsequent destroy command.
            return body(current!);
        } catch (Exception e) {
            current!.fault ??= e;
            return failed;
        }
    }

    [UnmanagedCallersOnly] static void Log(nint p, ulong n) => Try(s => { s.Lines.Add($"log {Encoding.UTF8.GetString((byte*)p, (int)n)}"); return 0; }, 0);
    [UnmanagedCallersOnly] static ulong Now() => Try(s => s.Clock, 0UL);
    [UnmanagedCallersOnly] static nint Sym(nint library, nint name) => Try(s => s.Found(Marshal.PtrToStringUTF8(name)!), (nint)0);
    [UnmanagedCallersOnly] static uint Wait(nint address, uint expected, ulong ns) => Try(s => Volatile.Read(ref *(uint*)address) != expected ? 1u : s.Waited(ns), 2u);
    [UnmanagedCallersOnly] static void Wake(nint address, uint count) { }
    [UnmanagedCallersOnly] static ulong Driver(uint which, long* a) => Try(s => s.Asked((int)which, a), unchecked((ulong)-4L));

    [UnmanagedCallersOnly] static nint Object(nint digest, nint length) => Try(s => {
        if (!s.objects.TryGetValue(new Digest(new ReadOnlySpan<byte>((void*)digest, 32)), out var o)) return 0;
        *(long*)length = o.Length;
        return o.At;
    }, (nint)0);
    // Checks bindings and maps all PKM images before resolving cross-image slots and sealing each image (spec/image.md §5).
    internal sealed class Mapping : IDisposable {
        readonly List<(nint Base, nuint Size)> entries = [];
        readonly List<Pkm> images = [];
        readonly List<(nint Base, nuint Size)> cells = [];

        public Mapping(Plan plan, Func<Digest, byte[]> objects) {
            images.AddRange(plan.Code.Select(c => Pkm.Decode(objects(c.Image))));
            Puck.Formats.Binding.Check(plan, d => Pkm.Decode(objects(d)));
            foreach (var i in images) {
                var at = CodePages.Allocate((nuint)Math.Max(1, i.Extent));  // a module with only generic functions can have zero extent
                i.Text.CopyTo(new Span<byte>((void*)at, i.Text.Length));
                i.Const.CopyTo(new Span<byte>((void*)(at + (nint)i.ConstRva), i.Const.Length));
                entries.Add((at, (nuint)i.Extent));
            }
            for (var e = 0; e < images.Count; e++) {
                for (var s = 0; s < plan.Code[e].Slots.Count; s++) {
                    var slot = plan.Code[e].Slots[s];
                    nint value;
                    if (slot.Target == CodeSlot.Cell) {
                        cells.Add((CodePages.Allocate(4096), 4096));
                        value = cells[^1].Base;
                    } else if (slot.Target == CodeSlot.Split) {
                        value = Native.Whole;
                    } else if (slot.Target == CodeSlot.Platform) {
                        // Module base plus platform-ABI thunk offset (spec/image.md §5).
                        value = entries[e].Base + (nint)images[e].Imports[s].ThunkFor(Native.Platform);
                    } else {
                        value = Export(slot.Target, slot.Ordinal);
                    }
                    *(nint*)(entries[e].Base + (nint)images[e].BindingRva + (8 * s)) = value;
                }
                if (images[e].ConstRva > 0) {
                    CodePages.Protect(entries[e].Base, images[e].ConstRva, true);
                }
                if (entries[e].Size > images[e].ConstRva) {
                    CodePages.Protect(entries[e].Base + (nint)images[e].ConstRva, entries[e].Size - images[e].ConstRva, false);
                }
            }
        }

        public nint Export(uint entry, uint ordinal) => entries[(int)entry].Base + (nint)images[(int)entry].Exports[(int)ordinal].Offset;

        public void Dispose() {
            foreach (var (b, s) in entries.Concat(cells)) CodePages.Free(b, s);
        }
    }

    internal static Func<Digest, byte[]> Products(params Compiled[] all) {
        var map = all.SelectMany(c => c.Products).DistinctBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value);
        return d => map.TryGetValue(d, out var b) && Digest.Of(b) == d ? b : throw new LawFailure($"no product {d}");
    }
}
