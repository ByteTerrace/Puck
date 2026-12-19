using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Entering Puck code from C#, through the compiler's own inbound thunk.</summary>
public static class Enter {
    static readonly Lazy<Native> Trampoline = new(() => Native.Load(
        "module t\n\nfn @call(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64, %g: u64) -> (u64) effect node {\n  %r = callptr puck %f(%a, %b, %c, %d, %e, %g) -> (u64)\n  return %r\n}\n", ["call"]));

    public static ulong Puck(nint f, params long[] a) {
        long A(int i) => i < a.Length ? a[i] : 0;
        return (ulong)Trampoline.Value.Call("call", f, A(0), A(1), A(2), A(3), A(4), A(5));
    }
}

/// <summary>64-aligned memory, zeroed, as long as it is held.</summary>
public sealed unsafe class Room : IDisposable {
    readonly int bytes;
    public byte* At { get; }
    public Room(int bytes) {
        this.bytes = bytes;
        At = (byte*)NativeMemory.AlignedAlloc((nuint)Math.Max(bytes, 1), 64);
        Span.Clear();
    }
    public Room(ReadOnlySpan<byte> given) : this(given.Length) => given.CopyTo(Span);
    public Span<byte> Span => new(At, bytes);
    public static implicit operator long(Room r) => (long)r.At;
    public void Dispose() => NativeMemory.AlignedFree(At);
}

/// <summary>
/// The 2060's stub (src/stub), linked as its program is and entered without its process: its store, its two-phase map and its
/// HostTable, which the laws run the node through.
/// </summary>
public sealed unsafe class StubCode : IDisposable {
    static readonly Lazy<IReadOnlyList<Pir.Module>> Modules = new(() => {
        var src = Path.Combine(Paths.Root, "src");
        var files = new[] { "std", "stub", OperatingSystem.IsWindows() ? "stub/win" : "stub/linux" }.SelectMany(d => Directory.GetFiles(Path.Combine(src, d), "*.puck"));
        var c = new Session().Compile([.. files.Select(f => new Source(Path.GetRelativePath(src, f).Replace('\\', '/'), File.ReadAllText(f)))], false);
        Assert.True(c.Succeeded, $"the stub compiles:\n{string.Join("\n", c.Diagnostics)}");
        return [c.Modules["Host"].Pir!, .. new[] { "Os", "Bytes", "Sha256", "Cas", "Pkm", "Plan", "Map", "Http", "Gates" }.Select(m => c.Modules[m].Pir!)];
    });

    readonly Native code = Native.Link(Modules.Value, ["table", "Cas.open_object", "Cas.drop", "Cas.keep", "Map.map", "Map.unmap", "Map.export_address", "Os.release"]);
    readonly nint directory;

    /// <summary>The HostTable as the stub makes it, read-only, over a store directory.</summary>
    public nint Table { get; }

    public StubCode(string store) {
        directory = Marshal.StringToHGlobalAnsi(store.Replace('\\', '/'));
        Table = (nint)Call("table", directory);
        Assert.True(Table != 0, "the stub makes its HostTable");
        HostTable.Check(new Digest(new ReadOnlySpan<byte>((void*)Table, 32)));
    }

    public ulong Call(string function, params long[] args) => Enter.Puck(code.Body(function), args);

    /// <summary>An entry of its table, by name.</summary>
    public nint Entry(string name) => *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name)));

    /// <summary>Maps a plan's code by the stub's own map. Its host.map takes node plans alone yet, so this goes to the map below it.</summary>
    public (uint Refusal, nint Mapping) Map(nint plan) {
        nint mapping = 0;
        return ((uint)Call("Map.map", directory, plan, (nint)(&mapping)), mapping);
    }

    public nint Export(nint mapping, uint entry, uint ordinal) => (nint)Call("Map.export_address", mapping, entry, ordinal);
    public void Unmap(nint mapping) => Call("Map.unmap", mapping);

    public void Dispose() {
        Call("Os.release", Table);
        code.Dispose();
        Marshal.FreeHGlobal(directory);
    }
}

/// <summary>A store directory as the stub and bootstrap/Channel lay it out, removed at the end.</summary>
public sealed class StoreDirectory : IDisposable {
    public string Path { get; } = Directory.CreateTempSubdirectory("puck-node-").FullName;
    string Objects => Directory.CreateDirectory(System.IO.Path.Combine(Path, "objects")).FullName;

    public Digest Put(byte[] bytes) {
        var name = Digest.Of(bytes);
        var file = System.IO.Path.Combine(Objects, name.ToString());
        if (!File.Exists(file)) {
            File.WriteAllBytes(file, bytes);
        }
        return name;
    }

    public void Put(IEnumerable<KeyValuePair<Digest, byte[]>> products) {
        foreach (var (_, bytes) in products) {
            Put(bytes);
        }
    }

    public bool Has(Digest name) => File.Exists(System.IO.Path.Combine(Objects, name.ToString()));
    public byte[] Get(Digest name) => File.ReadAllBytes(System.IO.Path.Combine(Objects, name.ToString()));
    public void Dispose() => Directory.Delete(Path, true);
}

/// <summary>Modules of src, mapped by the stub, so a law can call any export by its name.</summary>
public sealed unsafe class MappedModules : IDisposable {
    readonly StoreDirectory store = new();
    readonly StubCode stub;
    readonly nint mapping, plan;
    readonly Dictionary<string, (uint Entry, ModuleProduct Module)> entries = new(StringComparer.Ordinal);

    public MappedModules(Compiled c, params string[] roots) {
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var code = new List<CodeEntry>();
        void Add(ModuleProduct m) {
            if (entries.ContainsKey(m.Name)) {
                return;
            }
            foreach (var i in m.Imports) {
                Add(c.Modules[i]);
            }
            var slots = m.Code!.Imports.Select(i => i.Kind switch {
                ImportKind.DataCell => CodeSlot.DataCell, ImportKind.Platform => CodeSlot.PlatformThunk,
                _ => new CodeSlot(entries.Values.First(e => e.Module.Interface.Hash == i.Interface).Entry, i.Ordinal),
            }).ToArray();
            code.Add(new CodeEntry(m.Image, slots));
            entries.Add(m.Name, ((uint)code.Count - 1, m));
        }
        foreach (var r in roots) {
            Add(c.Modules[r]);
        }
        store.Put(c.Products);
        stub = new StubCode(store.Path);
        var bytes = (Plans.Slice with { Code = code.ToArray() }).Encode();
        plan = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, plan, bytes.Length);
        (var refusal, mapping) = stub.Map(plan);
        Assert.Equal(0u, refusal, "the stub maps the modules");
    }

    public nint Address(string module, string export) {
        var (entry, m) = entries[module];
        var ordinal = m.Interface.Exports.ToList().FindIndex(e => e.Name == export);
        Assert.True(ordinal >= 0, $"{module} exports {export}");
        return stub.Export(mapping, entry, (uint)ordinal);
    }

    public ulong Call(string module, string export, params long[] args) => Enter.Puck(Address(module, export), args);

    public void Dispose() {
        stub.Unmap(mapping);
        stub.Dispose();
        store.Dispose();
        Marshal.FreeHGlobal(plan);
    }

    /// <summary>The node (src/node with src/std) and the slice (worlds/slice), compiled once.</summary>
    public static Lazy<Compiled> Node { get; } = new(() => new Session().Compile(Sources("src/node", "src/std"), true));

    /// <summary>Every source under directories of vNext, named from its root.</summary>
    public static Source[] Sources(params string[] directories) =>
        [.. Files.Find(directories.Select(d => Path.Combine(Paths.Root, d))).Select(f => Files.Read(Paths.Root, f))];
}

/// <summary>
/// Runs a node plan behind the stub's HostTable. The store, the map with its sealed bindings and unwind rows, and every
/// object are the stub's. What it has not yet is here: threads, with wait, wake and quiescence; pages reserved whole and
/// committed one by one, so a node that touches what it did not commit faults; maps of world plans, by instance; and the
/// log, kept to be read. Time is virtual unless asked otherwise: it stands still while any thread of the node can run, and
/// when all of them wait it goes to the first deadline, so a run is the same every time and takes as long as its work.
/// </summary>
public sealed unsafe partial class NodeHost : IDisposable {
    static NodeHost? current;
    static readonly Lazy<Native> Doors = new(MakeDoors);

    public StoreDirectory Store { get; } = new();
    readonly StubCode stub;
    readonly Dictionary<Digest, byte[]> aliases = [];
    readonly Dictionary<nint, int> views = [];
    readonly HashSet<nint> own = [];
    readonly List<(nint At, ulong Bytes, HashSet<nint> Pages)> pools = [];
    readonly ConcurrentQueue<string> lines = new();
    readonly ConcurrentQueue<Exception> faults = new();
    readonly nint table, arena, bytes, mapping;
    readonly Plan plan;
    readonly LayoutDescriptor layout;
    readonly List<Thread> threads = [];
    bool isSealed;

    /// <summary>The node's log, in order.</summary>
    public IReadOnlyList<string> Log => [.. lines];
    /// <summary>Store views the node holds now.</summary>
    public int Views { get { lock (views) { return views.Values.Sum(); } } }
    /// <summary>Bytes committed in a pool, in whole pages.</summary>
    public long Committed(string pool) => 4096L * pools[PoolNumber(pool)].Pages.Count;
    /// <summary>World plans mapped and not yet given up.</summary>
    public int Mapped { get { lock (gate) { return plans.Count; } } }
    /// <summary>Called with the gate held each time every thread waits, before time moves: where a law looks, or acts as a device or a channel.</summary>
    public Action? Between { get; set; }

    public NodeHost(WorldProduct product, IEnumerable<KeyValuePair<Digest, byte[]>> products, bool realTime = false) {
        real = realTime;
        plan = product.Plan;
        Store.Put(products);
        stub = new StubCode(Store.Path);
        var encoded = plan.Encode();
        bytes = Marshal.AllocHGlobal(encoded.Length);
        Marshal.Copy(encoded, 0, bytes, encoded.Length);
        (var refusal, mapping) = stub.Map(bytes);
        Assert.Equal(0u, refusal, "the stub maps the node plan");
        layout = product.Layout(plan.Blocks[(int)plan.EntryBlock].Layout);
        arena = Native.Memory.Allocate(plan.ArenaSize);
        Arena.Defaults(plan, product.Layout).CopyTo(new Span<byte>((void*)arena, (int)plan.ArenaSize));
        table = Native.Memory.Allocate(4096);
        new Span<byte>((void*)stub.Table, HostTable.Size).CopyTo(new Span<byte>((void*)table, HostTable.Size));
        for (var i = 0; i < HostTable.Entries.Count; i++) {
            if (Given.Value.ContainsKey(HostTable.Entries[i].Name)) {
                *(nint*)(table + HostTable.Offset(i)) = Doors.Value.Body(HostTable.Entries[i].Name);
            }
        }
    }

    int PoolNumber(string name) => plan.Budget.Pools.ToList().FindIndex(p => p.Name == name);

    /// <summary>
    /// Gives a name other bytes than those that hash to it. The golden trace's plans name stand-ins where a compiler has an
    /// image, so a law says which image each stands for; nothing else of the store bends.
    /// </summary>
    public void Alias(Digest name, byte[] product) {
        aliases[name] = product;
        Store.Put(product);
    }

    // ---- the node's state, by its descriptor

    /// <summary>The entry instance's block, which <c>run</c> is given.</summary>
    public nint Block => arena + (nint)plan.Blocks[(int)plan.EntryBlock].Offset;

    /// <summary>Where a place in the node's state lies: <c>worlds[0]/chain</c>.</summary>
    public (nint At, LType Type) Place(string path) {
        var at = Block;
        LType t = layout.Root;
        foreach (var part in path.Split('/', '[').Select(p => p.TrimEnd(']'))) {
            if (t is ArrayType a) {
                var (size, align) = Measure.Of(a.Element, LayoutRule.State);
                at += int.Parse(part, System.Globalization.CultureInfo.InvariantCulture) * Measure.Round(size, align);
                t = a.Element;
            } else {
                var field = new LayoutDescriptor(LayoutRule.State, (StructType)t).Locate(part);
                at += field.Offset;
                t = field.Type;
            }
        }
        return (at, t);
    }

    public ulong Number(string path) {
        var (at, t) = Place(path);
        return Measure.Of(t, LayoutRule.State).Size switch { 1 => *(byte*)at, 2 => Volatile.Read(ref *(ushort*)at), 4 => Volatile.Read(ref *(uint*)at), _ => Volatile.Read(ref *(ulong*)at) };
    }

    public byte[] Bytes(string path) {
        var (at, t) = Place(path);
        return new Span<byte>((void*)at, Measure.Of(t, LayoutRule.State).Size).ToArray();
    }

    public Digest Digest(string path) => new(Bytes(path));
    /// <summary>A world's retained input for a tick, cut to its length: the bytes it was sealed as.</summary>
    public byte[] Sealed(int world, ulong tick) {
        var ring = $"worlds[{world}]/rings[{Number($"worlds[{world}]/generations[{Number($"worlds[{world}]/current")}]/ring")}]";
        var kept = Number($"{ring}/kept");
        if (tick == 0 || kept == 0) {
            return [];
        }
        var at = In("worlds", Number($"{ring}/memory") + Number($"{ring}/envs") + (tick % kept * Number($"{ring}/stride")));
        var input = TickInput.Decode(new ReadOnlySpan<byte>((void*)at, Length((byte*)at)));
        return input.Encode();
    }

    /// <summary>The length of a TickInput of commands alone: its counts say it (spec/input.md §3).</summary>
    static int Length(byte* at) {
        var p = at + 9 + (at[8] != 0 ? 32 : 0) + 2;
        var commands = *(ushort*)p;
        p += 2;
        for (var i = 0; i < commands; i++) {
            p += 4 + *(ushort*)(p + 2);
        }
        return (int)(p + 6 - at);
    }

    /// <summary>An address in a pool, from the offset the node keeps.</summary>
    public nint In(string pool, ulong offset) => pools[PoolNumber(pool)].At + (nint)offset;

    /// <summary>Calls an export of the node's entry image, as another thread of the node would.</summary>
    public ulong Call(ModuleProduct entry, string export, params long[] args) {
        var ordinal = entry.Interface.Exports.ToList().FindIndex(e => e.Name == export);
        Assert.True(ordinal >= 0, $"{entry.Name} exports {export}");
        return Enter.Puck(stub.Export(mapping, EntryCode, (uint)ordinal), args);
    }

    uint EntryCode => plan.Blocks[(int)plan.EntryBlock].Code;
    public nint Table => table;

    // ---- running

    Thread? main;
    uint result;

    /// <summary>Starts <c>run</c> with a boot record, on a thread of its own.</summary>
    public void Start(Boot boot) {
        Assert.True(current is null, "one node runs at a time in the laws");
        current = this;
        var record = boot.Encode();
        var at = Marshal.AllocHGlobal(record.Length + 8);
        Marshal.Copy(record, 0, at, record.Length);
        live = 1;
        main = new Thread(() => {
            Guard(() => result = (uint)Enter.Puck(stub.Export(mapping, EntryCode, plan.RunOrdinal), table, Block, at));
            Ended();
        }, 4 << 20) { IsBackground = true };
        main.Start();
    }

    /// <summary>Waits until every thread of the node waits with no deadline, or until <c>run</c> returned.</summary>
    public void Settle(int seconds = 60) {
        Assert.True(settled.Wait(TimeSpan.FromSeconds(seconds)), $"the node settles within {seconds} s; its log:\n{string.Join('\n', Log)}");
        Check();
    }

    /// <summary>Waits for <c>run</c> and the node's threads to end, and gives what <c>run</c> returned.</summary>
    public uint Finish(int seconds = 60) {
        foreach (var t in new[] { main! }.Concat(threads)) {
            Assert.True(t.Join(TimeSpan.FromSeconds(seconds)), $"the node ends within {seconds} s; its log:\n{string.Join('\n', Log)}");
        }
        current = null;
        Check();
        return result;
    }

    public void Check() {
        if (faults.TryDequeue(out var fault)) {
            throw new LawFailure($"in the host: {fault}\nthe node's log:\n{string.Join('\n', Log)}");
        }
    }

    void Guard(Action body) {
        try {
            body();
        } catch (Exception e) {
            faults.Enqueue(e);
        }
    }

    // ---- time and threads

    readonly object gate = new();
    readonly bool real;
    readonly Stopwatch watch = Stopwatch.StartNew();
    readonly ManualResetEventSlim settled = new(false);
    readonly List<Waiter> waiters = [];
    ulong clock = 1_000_000_000;
    int live;
    readonly Dictionary<ulong, MappedWorld> plans = [];
    /// <summary>Plans given up, each with the moment it was: a thread that was quiescent since holds nothing of it.</summary>
    readonly List<(MappedWorld World, long At)> retired = [];
    readonly Dictionary<int, long> quiet = [];
    long moment;
    ulong handles;

    sealed record MappedWorld(Plan Plan, nint Bytes, nint Mapping);

    sealed class Waiter(nint address, ulong deadline) {
        public nint Address { get; } = address;
        public ulong Deadline { get; } = deadline;
        public bool Done { get; set; }
        public uint Result { get; set; }
    }

    public ulong Now => real ? 1_000_000_000 + (ulong)watch.Elapsed.TotalNanoseconds : clock;

    uint Wait(nint address, uint expected, ulong timeout) {
        lock (gate) {
            Quiescent();
            if (Volatile.Read(ref *(uint*)address) != expected) {
                return 1;
            }
            var w = new Waiter(address, timeout == ulong.MaxValue ? ulong.MaxValue : Now + timeout);
            waiters.Add(w);
            while (!w.Done) {
                if (real) {
                    var left = w.Deadline == ulong.MaxValue ? 1000 : ((long)w.Deadline - (long)Now) / 1e6;
                    if (left <= 0) {
                        (w.Done, w.Result) = (true, 2);
                        break;
                    }
                    Reclaim();
                    Monitor.Wait(gate, TimeSpan.FromMilliseconds(Math.Min(left, 1000)));
                    continue;
                }
                if (waiters.Count(x => !x.Done) == live) {
                    Advance();
                }
                if (!w.Done) {
                    Monitor.Wait(gate);
                }
            }
            waiters.Remove(w);
            settled.Reset();
            Quiescent();
            return w.Result;
        }
    }

    /// <summary>Every thread waits: the law looks, and then time goes to the first deadline.</summary>
    void Advance() {
        Reclaim();
        Guard(() => Between?.Invoke());
        if (waiters.Any(w => w.Done)) {
            return;
        }
        var first = waiters.Min(w => w.Deadline);
        if (first == ulong.MaxValue) {
            settled.Set();
            return;
        }
        clock = Math.Max(clock, first);
        foreach (var w in waiters.Where(w => w.Deadline <= clock)) {
            (w.Done, w.Result) = (true, 2);
        }
        Monitor.PulseAll(gate);
    }

    void Wake(nint address, uint count) {
        lock (gate) {
            foreach (var w in waiters.Where(w => !w.Done && w.Address == address).Take((int)Math.Min(count, int.MaxValue)).ToList()) {
                (w.Done, w.Result) = (true, 0);
                settled.Reset();
            }
            Monitor.PulseAll(gate);
        }
    }

    void Ended() {
        lock (gate) {
            live--;
            quiet.Remove(Environment.CurrentManagedThreadId);
            if (live == 0) {
                settled.Set();
            } else if (!real && waiters.Count(x => !x.Done) == live) {
                Advance();
            }
            Monitor.PulseAll(gate);
        }
    }

    void Quiescent() => quiet[Environment.CurrentManagedThreadId] = ++moment;

    /// <summary>spec/image.md §7: a plan given up is unmapped once every thread has been quiescent since.</summary>
    void Reclaim() {
        foreach (var r in retired.Where(r => quiet.Values.All(q => q > r.At)).ToList()) {
            retired.Remove(r);
            Free(r.World);
        }
    }

    void Free(MappedWorld w) {
        stub.Unmap(w.Mapping);
        Marshal.FreeHGlobal(w.Bytes);
    }

    // ---- the HostTable's entries the stub lacks, or that the laws count

    static readonly Lazy<Dictionary<string, nint>> Given = new(() => new() {
        ["log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&OnLog, ["now_ns"] = (nint)(delegate* unmanaged<ulong>)&OnNow,
        ["object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&OnObject, ["fetch"] = (nint)(delegate* unmanaged<nint, uint>)&OnFetch,
        ["release"] = (nint)(delegate* unmanaged<nint, void>)&OnRelease, ["map"] = (nint)(delegate* unmanaged<nint, nint, uint>)&OnMap,
        ["unmap"] = (nint)(delegate* unmanaged<ulong, void>)&OnUnmap, ["export"] = (nint)(delegate* unmanaged<ulong, uint, uint, nint>)&OnExport,
        ["reserve"] = (nint)(delegate* unmanaged<uint, ulong, nint>)&OnReserve, ["seal"] = (nint)(delegate* unmanaged<void>)&OnSeal,
        ["commit"] = (nint)(delegate* unmanaged<nint, ulong, uint>)&OnCommit, ["decommit"] = (nint)(delegate* unmanaged<nint, ulong, void>)&OnDecommit,
        ["thread"] = (nint)(delegate* unmanaged<uint, ulong, ulong, uint>)&OnThread, ["wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&OnWait,
        ["wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&OnWake, ["quiescent"] = (nint)(delegate* unmanaged<void>)&OnQuiescent,
    });

    /// <summary>For each given entry, a Puck function of its signature that calls C# through the platform's convention.</summary>
    static Native MakeDoors() {
        var conv = Native.Platform == Convention.Win64 ? "win64" : "sysv";
        var (externs, functions) = (new StringBuilder(), new StringBuilder());
        foreach (var (name, text) in HostTable.Entries.Where(e => Given.Value.ContainsKey(e.Name))) {
            var s = Signature.Parse(text);
            var types = s.Args.Select(a => a.ToString().ToLowerInvariant()).ToList();
            var result = s.Result is { } r ? r.ToString().ToLowerInvariant() : "";
            externs.Append($"\nextern @c_{name} {conv} \"laws\" \"{name}\" ({string.Join(", ", types)}) -> ({result}) effect node\n");
            functions.Append($"\nfn @{name}({string.Join(", ", types.Select((t, i) => $"%a{i}: {t}"))}) -> ({result}) effect node {{\n  {(result.Length > 0 ? "%r = " : "")}call @c_{name}({string.Join(", ", types.Select((_, i) => $"%a{i}"))}){(result.Length > 0 ? $" -> ({result})" : "")}\n  return{(result.Length > 0 ? " %r" : "")}\n}}\n");
        }
        return Native.Load($"module doors\n{externs}{functions}", [.. Given.Value.Keys], Given.Value.ToDictionary(g => $"c_{g.Key}", g => g.Value));
    }

    static T Try<T>(Func<NodeHost, T> body, T failed) {
        try {
            return body(current!);
        } catch (Exception e) {
            current?.faults.Enqueue(e);
            return failed;
        }
    }

    static Digest At(nint p) => new(new ReadOnlySpan<byte>((void*)p, 32));

    [UnmanagedCallersOnly]
    static void OnLog(nint p, ulong n) => Try(h => { h.lines.Enqueue(Encoding.UTF8.GetString((byte*)p, (int)n)); return 0; }, 0);

    [UnmanagedCallersOnly]
    static ulong OnNow() => Try(h => h.Now, 0UL);

    [UnmanagedCallersOnly]
    static nint OnObject(nint digest, nint length) => Try(h => {
        nint view;
        if (h.aliases.TryGetValue(At(digest), out var other)) {
            view = Marshal.AllocHGlobal(other.Length + 8);
            Marshal.Copy(other, 0, view, other.Length);
            *(ulong*)length = (ulong)other.Length;
        } else {
            view = (nint)Enter.Puck(h.stub.Entry("object"), digest, length);
        }
        if (view != 0) {
            lock (h.views) {
                h.views[view] = h.views.GetValueOrDefault(view) + 1;
                if (other is not null) {
                    h.own.Add(view);
                }
            }
        }
        return view;
    }, (nint)0);

    [UnmanagedCallersOnly]
    static uint OnFetch(nint digest) => Try(h => h.aliases.ContainsKey(At(digest)) ? 0u : (uint)Enter.Puck(h.stub.Entry("fetch"), digest), 3u);

    [UnmanagedCallersOnly]
    static void OnRelease(nint view) => Try(h => {
        bool mine;
        lock (h.views) {
            Assert.True(h.views.Remove(view, out var n) && n == 1, "the node releases a view it holds, once");
            mine = h.own.Remove(view);
        }
        if (mine) {
            Marshal.FreeHGlobal(view);
        } else {
            Enter.Puck(h.stub.Entry("release"), view);
        }
        return 0;
    }, 0);

    [UnmanagedCallersOnly]
    static uint OnMap(nint digest, nint handle) => Try(h => {
        var named = At(digest);
        if (!h.Store.Has(named)) {
            return 20u;
        }
        var world = Plan.Decode(h.Store.Get(named));
        // Where a name stands for an image, the stub is given the image's own.
        var bound = world with { Code = world.Code.Select(c => h.aliases.TryGetValue(c.Image, out var b) ? new CodeEntry(Formats.Digest.Of(b), c.Slots) : c).ToArray() };
        var encoded = bound.Encode();
        var at = Marshal.AllocHGlobal(encoded.Length);
        Marshal.Copy(encoded, 0, at, encoded.Length);
        var (refusal, mapping) = h.stub.Map(at);
        if (refusal != 0) {
            Marshal.FreeHGlobal(at);
            return refusal;
        }
        lock (h.gate) {
            h.plans.Add(++h.handles, new MappedWorld(bound, at, mapping));
            *(ulong*)handle = h.handles;
        }
        return 0u;
    }, 20u);

    [UnmanagedCallersOnly]
    static void OnUnmap(ulong handle) => Try(h => {
        lock (h.gate) {
            Assert.True(h.plans.Remove(handle, out var w), $"the node gives up a plan it has ({handle})");
            h.retired.Add((w!, h.moment));
            return 0;
        }
    }, 0);

    [UnmanagedCallersOnly]
    static nint OnExport(ulong handle, uint instance, uint ordinal) => Try(h => {
        lock (h.gate) {
            return h.plans.TryGetValue(handle, out var w) && instance < w.Plan.Blocks.Count ? h.stub.Export(w.Mapping, w.Plan.Blocks[(int)instance].Code, ordinal) : 0;
        }
    }, (nint)0);

    [UnmanagedCallersOnly]
    static nint OnReserve(uint number, ulong bytes) => Try(h => {
        if (h.isSealed) {
            return (nint)0;
        }
        while (h.pools.Count < h.plan.Budget.Pools.Count) {
            var pool = h.plan.Budget.Pools[h.pools.Count];
            h.pools.Add((Pages.Reserve((nuint)pool.Bytes), pool.Bytes, []));
        }
        Assert.True(number < h.pools.Count && bytes <= h.pools[(int)number].Bytes, $"pool {number} with {bytes} bytes is within the node plan's");
        return h.pools[(int)number].At;
    }, (nint)0);

    [UnmanagedCallersOnly]
    static void OnSeal() => Try(h => h.isSealed = true, false);

    (nint At, ulong Bytes, HashSet<nint> Pages) PoolAt(nint at, ulong count) {
        var pool = pools.FirstOrDefault(p => at >= p.At && (ulong)(at - p.At) + count <= p.Bytes);
        return pool.Pages is not null ? pool : throw new LawFailure($"{count} bytes at {at:x} lie in no pool");
    }

    [UnmanagedCallersOnly]
    static uint OnCommit(nint at, ulong count) => Try(h => {
        var pool = h.PoolAt(at, count);
        Pages.Commit(at, (nuint)count);
        lock (pool.Pages) {
            for (var p = at & ~(nint)4095; p < at + (nint)count; p += 4096) {
                pool.Pages.Add(p);
            }
        }
        return 0u;
    }, 1u);

    [UnmanagedCallersOnly]
    static void OnDecommit(nint at, ulong count) => Try(h => {
        var pool = h.PoolAt(at, count);
        Assert.True(at % 4096 == 0 && count % 4096 == 0, "whole pages are decommitted");
        Pages.Decommit(at, (nuint)count);
        lock (pool.Pages) {
            for (var p = at; p < at + (nint)count; p += 4096) {
                pool.Pages.Remove(p);
            }
        }
        return 0;
    }, 0);

    [UnmanagedCallersOnly]
    static uint OnThread(uint ordinal, ulong arg, ulong stack) => Try(h => {
        lock (h.gate) {
            var body = h.stub.Export(h.mapping, h.EntryCode, ordinal);
            Assert.True(body != 0, $"the node's entry image has the export {ordinal} it asks a thread of");
            var t = new Thread(() => {
                h.Guard(() => Assert.Equal(0u, (uint)Enter.Puck(body, h.table, h.Block, (long)arg), "a worker ends with 0: nothing asks it to park"));
                h.Ended();
            }, (int)Math.Min(stack + (256 << 10), 16 << 20)) { IsBackground = true };
            h.live++;
            h.threads.Add(t);
            t.Start();
            return (uint)h.threads.Count;
        }
    }, 0u);

    [UnmanagedCallersOnly]
    static uint OnWait(nint address, uint expected, ulong timeout) => Try(h => h.Wait(address, expected, timeout), 2u);

    [UnmanagedCallersOnly]
    static void OnWake(nint address, uint count) => Try(h => { h.Wake(address, count); return 0; }, 0);

    [UnmanagedCallersOnly]
    static void OnQuiescent() => Try(h => { lock (h.gate) { h.Quiescent(); } return 0; }, 0);

    public void Dispose() {
        if (current == this) {
            current = null;
        }
        foreach (var w in plans.Values.Concat(retired.Select(r => r.World))) {
            Free(w);
        }
        stub.Unmap(mapping);
        stub.Dispose();
        foreach (var p in pools) {
            Pages.Free(p.At, (nuint)p.Bytes);
        }
        Marshal.FreeHGlobal(bytes);
        Native.Memory.Free(arena, plan.ArenaSize);
        Native.Memory.Free(table, 4096);
        Store.Dispose();
    }

    /// <summary>Address space reserved whole and committed by the page.</summary>
    static partial class Pages {
        public static nint Reserve(nuint size) {
            var p = OperatingSystem.IsWindows() ? VirtualAlloc(0, size, 0x2000, 0x01) : mmap(0, size, 0, 0x4022, -1, 0);
            Assert.True(p != 0 && p != -1, $"{size} bytes of address space");
            return p;
        }

        public static void Commit(nint at, nuint size) {
            var start = at & ~(nint)4095;
            var whole = (nuint)(((at + (nint)size + 4095) & ~(nint)4095) - start);
            Assert.True(OperatingSystem.IsWindows() ? VirtualAlloc(start, whole, 0x1000, 0x04) != 0 : mprotect(start, whole, 3) == 0, $"{size} bytes committed");
        }

        public static void Decommit(nint at, nuint size) {
            var ok = OperatingSystem.IsWindows() ? VirtualFree(at, size, 0x4000) != 0 : madvise(at, size, 4) == 0 && mprotect(at, size, 0) == 0;
            Assert.True(ok, $"{size} bytes decommitted");
        }

        public static void Free(nint at, nuint size) {
            if (OperatingSystem.IsWindows()) {
                VirtualFree(at, 0, 0x8000);
            } else {
                munmap(at, size);
            }
        }

        [LibraryImport("kernel32")] private static partial nint VirtualAlloc(nint address, nuint size, uint type, uint protect);
        [LibraryImport("kernel32")] private static partial int VirtualFree(nint address, nuint size, uint type);
        [LibraryImport("libc", EntryPoint = "mmap")] private static partial nint mmap(nint address, nuint size, int prot, int flags, int fd, nint offset);
        [LibraryImport("libc", EntryPoint = "mprotect")] private static partial int mprotect(nint address, nuint size, int prot);
        [LibraryImport("libc", EntryPoint = "madvise")] private static partial int madvise(nint address, nuint size, int advice);
        [LibraryImport("libc", EntryPoint = "munmap")] private static partial int munmap(nint address, nuint size);
    }
}
