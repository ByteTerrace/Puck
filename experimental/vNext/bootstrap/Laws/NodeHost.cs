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

    /// <summary>
    /// A call must give what the function takes: the callee reads a missing argument from its register or stack slot all the same, and so
    /// computes something, differently each time. What calls by name checks the count here, since an address says nothing of it.
    /// </summary>
    public static void Fits(string function, int takes, int given) {
        if (takes != given) {
            throw new LawFailure($"{function} takes {takes} arguments, and this call gives {given}; give each one");
        }
    }

    public static ulong Puck(nint f, params long[] a) {
        if (a.Length > 6) {
            throw new LawFailure($"this door passes six arguments, and this call gives {a.Length}");
        }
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

/// <summary>The platform thread's side of the device ring (spec/input.md §7).</summary>
public static unsafe class DeviceRing {
    public static bool Put(nint ring, int kind, int code, uint device, int value) {
        var written = *(ulong*)(ring + 8);
        var capacity = *(uint*)ring;
        if (written - Volatile.Read(ref *(ulong*)(ring + 16)) >= capacity) {
            return false;
        }
        var at = ring + 64 + ((nint)(written & (capacity - 1)) * 16);
        (*(ushort*)at, *(ushort*)(at + 2), *(uint*)(at + 4), *(int*)(at + 8), *(uint*)(at + 12)) = ((ushort)kind, (ushort)code, device, value, 0);
        Volatile.Write(ref *(ulong*)(ring + 8), written + 1);
        return true;
    }

    public static bool Put(Room ring, int kind, int code, uint device, int value) => Put((nint)ring.At, kind, code, device, value);
}

/// <summary>
/// The 2060's stub (src/stub), linked as its program is and entered without its process: its store, its two-phase map and its
/// HostTable, which the laws run the node through.
/// </summary>
public sealed unsafe class StubCode : IDisposable {
    static readonly Lazy<IReadOnlyList<Pir.Module>> Modules = new(() => Compiled(f => Files.Read(Path.Combine(Paths.Root, "src"), f)));
    static readonly Lazy<Func<Native>> Plain = new(() => Linked(Modules.Value));
    /// <summary>The same with each step that changes the disk given to a law first (<see cref="StubLaws.WatchedOs"/>).</summary>
    static readonly Lazy<Func<Native>> Watched = new(() => Linked(Compiled(f => Path.GetFileName(f) == "os.puck" ? new Source("stub/os.puck", StubLaws.WatchedOs()) : Files.Read(Path.Combine(Paths.Root, "src"), f))));

    static IReadOnlyList<Pir.Module> Compiled(Func<string, Source> read) {
        var c = new Session().Compile([.. StubLaws.Sources.Select(read)], false);
        Assert.True(c.Succeeded, $"the stub compiles:\n{string.Join("\n", c.Diagnostics)}");
        return [c.Modules["Host"].Pir!, .. c.Modules.Values.Where(m => m.Name != "Host" && m.Name != "Stub" && m.Pir is not null).Select(m => m.Pir!)];
    }

    /// <summary>The stub's modules but its entry, for a law that enters one of them alone.</summary>
    internal static IReadOnlyList<Pir.Module> AllModules => Modules.Value;

    static Func<Native> Linked(IReadOnlyList<Pir.Module> modules) => Native.Linked(modules, ["table", "begin", "set_boot", "Cas.open_object", "Cas.drop", "Cas.keep", "Cas.put", "Cas.failure", "Pool.init", "Map.map", "Map.unmap", "Map.export_address", "Os.release"]);
    readonly Native code;
    readonly nint directory;

    /// <summary>The HostTable as the stub makes it, read-only, over a store directory.</summary>
    public nint Table { get; }

    public StubCode(string store, ulong codePool, nint watcher = 0) {
        code = (watcher == 0 ? Plain : Watched).Value();
        if (watcher != 0) {
            *(nint*)code.Cell("Os.watcher") = watcher;
        }
        directory = Marshal.StringToHGlobalAnsi(store.Replace('\\', '/'));
        Table = (nint)Call("table", directory);
        Assert.True(Table != 0, "the stub makes its HostTable");
        HostTable.Check(new Digest(new ReadOnlySpan<byte>((void*)Table, 32)));
        Assert.True((Call("Pool.init", (long)codePool) & 1) == 1, "the stub reserves its image pool");
    }

    public ulong Call(string function, params long[] args) => code.Puck(function, args);

    /// <summary>A cell of its host module.</summary>
    public nint Cell(string name) => code.Cell(name);

    /// <summary>An entry of its table, by name.</summary>
    public nint Entry(string name) => *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name)));

    /// <summary>An entry of its table, called.</summary>
    public ulong Host(string name, params long[] args) {
        Enter.Fits($"host.{name}", Signature.Parse(HostTable.Entries.First(e => e.Name == name).Signature).Args.Count, args.Length);
        return Enter.Puck(Entry(name), args);
    }

    /// <summary>Maps the code of a plan that is in no store, through the map below host.map.</summary>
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
    public string Path { get; } = Directory.CreateTempSubdirectory("node-").FullName;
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

    /// <summary>Puts bytes with their first one changed under their own name, as a failing disk would.</summary>
    public void Corrupt(Digest name, byte[] bytes) => File.WriteAllBytes(System.IO.Path.Combine(Objects, name.ToString()), [(byte)(bytes[0] ^ 1), .. bytes[1..]]);

    public bool Has(Digest name) => File.Exists(System.IO.Path.Combine(Objects, name.ToString()));
    public byte[] Get(Digest name) {
        // Like Os.open_read, allow a writer that has renamed the object and still has it open for the final flush.
        using var file = File.Open(System.IO.Path.Combine(Objects, name.ToString()), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }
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
            // An interface (Os) has no code of its own: a root given before names its implementation for this platform.
            foreach (var i in m.Imports) {
                if (c.Modules.TryGetValue(i, out var dependency)) {
                    Add(dependency);
                }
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
        stub = new StubCode(store.Path, 64 << 20);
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

    public ulong Call(string module, string export, params long[] args) {
        var at = Address(module, export);
        Enter.Fits($"{module}.{export}", entries[module].Module.Interface.Exports.First(e => e.Name == export).Signature.Args.Count, args.Length);
        return Enter.Puck(at, args);
    }

    public void Dispose() {
        stub.Unmap(mapping);
        stub.Dispose();
        store.Dispose();
        Marshal.FreeHGlobal(plan);
    }

    /// <summary>The node (src/node with src/std) and the slice (worlds/slice), compiled once.</summary>
    public static Lazy<Compiled> Node { get; } = new(() => new Session().Compile(Sources("src/node", "src/std", "src/os", "src/gpu"), true));

    /// <summary>The installed node with the same scheduler and a platform that never opens a display.</summary>
    public static Lazy<(Compiled Node, WorldProduct Product)> Headless { get; } = new(() => {
        var node = new Session().Compile([.. Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => s.Path != "src/node/scheduler.puck" ? s
            : new Source(s.Path, s.Text.Replace("\n  Win()\n", "\n  Headless()\n", StringComparison.Ordinal).Replace("\n  Linux()\n", "\n  Headless()\n", StringComparison.Ordinal)))], true);
        Assert.True(node.Succeeded, $"the node composes without a display:\n{string.Join("\n", node.Diagnostics)}");
        var product = node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
        Assert.True(product.Plan.Code.Any(c => c.Image == node.Modules["Headless"].Image), "its plan has the headless platform");
        return (node, product);
    });

    /// <summary>Every source under directories of vNext, named from its root.</summary>
    public static Source[] Sources(params string[] directories) =>
        [.. Files.Find(directories.Select(d => Path.Combine(Paths.Root, d))).Select(f => Files.Read(Paths.Root, f))];
}

/// <summary>
/// Runs a node plan behind the stub's HostTable. The store, the map, the pools' pages and every object are the stub's, and
/// the laws count what the node holds of each. What is the laws' own is time, and what waits on it: threads, wait, wake and
/// the clock; and the log, kept to be read. Time is virtual unless asked otherwise: it stands still while any thread of the
/// node can run, and when all of them wait it goes to the first deadline, so a run is the same every time and takes as long
/// as its work.
/// </summary>
public sealed unsafe class NodeHost : IDisposable {
    // The native callbacks have no host argument. Bind it where each thread enters this node,
    // including the frame reader, which can start before the node itself.
    [ThreadStatic] static NodeHost? current;
    static readonly Lazy<Native> Doors = new(MakeDoors);

    public StoreDirectory Store { get; }
    readonly bool lent;
    readonly Func<string, string, string, uint>? disk;
    readonly StubCode stub;
    readonly Dictionary<Digest, byte[]> aliases = [];
    readonly Dictionary<nint, int> views = [];
    readonly HashSet<nint> own = [];
    readonly SortedDictionary<uint, (nint At, ulong Bytes, HashSet<nint> Pages)> pools = [];
    readonly ConcurrentQueue<string> lines = new();
    readonly ConcurrentQueue<Exception> faults = new();
    readonly nint table, arena, bytes;
    readonly ulong mapping;
    readonly Plan plan;
    readonly LayoutDescriptor layout;
    readonly ConcurrentDictionary<string, (nint At, LType Type)> places = new(StringComparer.Ordinal);
    readonly List<Thread> threads = [];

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
    /// <summary>Observe a line on the thread that wrote it, before the host returns to the node.</summary>
    public Action<string>? Logged { get; set; }

    /// <summary>Delay the next wake in virtual time, while all threads wait in Between.</summary>
    public void Delay(ulong nanoseconds) {
        Assert.True(!real && Monitor.IsEntered(gate), "only delay a virtual wake between turns");
        clock += nanoseconds;
    }

    /// <summary>What the thread that calls it does takes this long in virtual time: for <see cref="Logged"/>, which runs on the node's threads.</summary>
    public void Work(ulong nanoseconds) {
        lock (gate) {
            Assert.True(!real, "real work takes its own time");
            clock += nanoseconds;
        }
    }

    /// <param name="store">The store another node had, which stays when this one ends; a new one unless given.</param>
    /// <param name="disk">Asked before each step of the stub's that changes the disk (<see cref="StubLaws.WatchedOs"/>): what it is, and its paths.</param>
    public NodeHost(WorldProduct product, IEnumerable<KeyValuePair<Digest, byte[]>> products, bool realTime = false, StoreDirectory? store = null, Func<string, string, string, uint>? disk = null) {
        real = realTime;
        (Store, lent, this.disk) = (store ?? new(), store is not null, disk);
        plan = product.Plan;
        Store.Put(products);
        stub = new StubCode(Store.Path, plan.Budget.Pools.Single(p => p.Name == "code").Bytes, disk is null ? 0 : Doors.Value.Body("step"));
        var name = Store.Put(plan.Encode()).Bytes.ToArray();
        fixed (byte* n = name) {
            ulong handle = 0, length = 0;
            Assert.Equal(0UL, stub.Host("map", (nint)n, (nint)(&handle)), "the stub maps the node plan: its PKM number");
            mapping = handle;
            bytes = (nint)stub.Host("object", (nint)n, (nint)(&length));
        }
        layout = product.Layout(plan.Blocks[(int)plan.EntryBlock].Layout);
        arena = Native.Memory.Allocate(plan.ArenaSize);
        Arena.Defaults(plan, product.Layout).CopyTo(new Span<byte>((void*)arena, (int)plan.ArenaSize));
        stub.Call("begin", bytes, (long)mapping, plan.Blocks[(int)plan.EntryBlock].Code, Block);
        table = Native.Memory.Allocate(4096);
        new Span<byte>((void*)stub.Table, HostTable.Size).CopyTo(new Span<byte>((void*)table, HostTable.Size));
        for (var i = 0; i < HostTable.Entries.Count; i++) {
            if (Given.Value.ContainsKey(HostTable.Entries[i].Name)) {
                *(nint*)(table + HostTable.Offset(i)) = Doors.Value.Body(HostTable.Entries[i].Name);
            }
        }
    }

    nint Export(uint ordinal) => (nint)stub.Host("export", (long)mapping, plan.EntryBlock, ordinal);

    /// <summary>
    /// Asks the node to end as the OS asks the stub (spec/abi.md §5, entry 28): the stub's quit word, then the bell the node
    /// gave it, rung through the laws' own wake.
    /// </summary>
    public void Quit() {
        var cell = (nint)stub.Host("quit");
        Volatile.Write(ref *(uint*)cell, 1);
        var bell = *(nint*)(cell + 8);
        if (bell != 0) {
            Interlocked.Increment(ref *(int*)bell);
            Wake(bell, uint.MaxValue);
        }
    }

    uint PoolNumber(string name) => (uint)plan.Budget.Pools.ToList().FindIndex(p => p.Name == name);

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
    public (nint At, LType Type) Place(string path) => places.GetOrAdd(path, static (p, host) => host.Locate(p), this);

    // This host's block and descriptor are fixed. Keep the location and read the live bytes on every tick.
    (nint At, LType Type) Locate(string path) {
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
    public Fingerprint Fingerprint(string path) => Formats.Fingerprint.Read(Bytes(path));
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
        Enter.Fits($"{entry.Name}.{export}", entry.Interface.Exports[ordinal].Signature.Args.Count, args.Length);
        var outer = current;
        current = this;
        try {
            return Enter.Puck(Export((uint)ordinal), args);
        } finally {
            current = outer;
        }
    }

    public nint Table => table;

    // ---- running

    Thread? main;
    uint result;

    /// <summary>Starts <c>run</c> with a boot record, on a thread of its own.</summary>
    public void Start(Boot boot) {
        var record = boot.Encode();
        var at = Marshal.AllocHGlobal(record.Length + 8);
        Marshal.Copy(record, 0, at, record.Length);
        stub.Call("set_boot", at);
        live = 1;
        main = new Thread(() => {
            Guard(() => result = (uint)Enter.Puck(Export(plan.RunOrdinal), table, Block, at));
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
        Check();
        // Map.seal reserves a page-rounded 64 bytes per import. Only data imports have writable cells (abi §7).
        int entry = (int)plan.Blocks[(int)plan.EntryBlock].Code;
        var slots = plan.Code[entry].Slots;
        var cells = *(byte**)(mapping + 64UL * (ulong)(1 + entry) + 40);
        for (var i = 0; i < Measure.Round(slots.Count, 64); i++) {
            if (i >= slots.Count || slots[i] != CodeSlot.DataCell) {
                Assert.True(!new ReadOnlySpan<byte>(cells + 64 * i, 64).ContainsAnyExcept((byte)0), $"the node wrote outside its data cells at slot {i} of {slots.Count}");
            }
        }
        return result;
    }

    public void Check() {
        if (faults.TryDequeue(out var fault)) {
            throw new LawFailure($"in the host: {fault}\nthe node's log:\n{string.Join('\n', Log)}");
        }
    }

    void Guard(Action body) {
        var outer = current;
        current = this;
        try {
            body();
        } catch (Exception e) {
            faults.Enqueue(e);
        } finally {
            current = outer;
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
    readonly HashSet<ulong> plans = [];

    sealed class Waiter(nint address, ulong deadline) {
        public nint Address { get; } = address;
        public ulong Deadline { get; } = deadline;
        public bool Done { get; set; }
        public uint Result { get; set; }
    }

    public ulong Now => real ? 1_000_000_000 + (ulong)watch.Elapsed.TotalNanoseconds : clock;

    internal bool OnTickThread => Thread.CurrentThread == main;

    internal void Sleep(ulong duration) {
        uint word = 0;
        Wait((nint)(&word), 0, duration);
    }

    uint Wait(nint address, uint expected, ulong timeout) {
        lock (gate) {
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
            return w.Result;
        }
    }

    /// <summary>Every thread waits: the law looks, and then time goes to the first deadline.</summary>
    void Advance() {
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
            if (live == 0) {
                settled.Set();
            } else if (!real && waiters.Count(x => !x.Done) == live) {
                Advance();
            }
            Monitor.PulseAll(gate);
        }
    }

    // ---- the HostTable's entries that are the laws' own, or that they count

    static readonly Lazy<Dictionary<string, nint>> Given = new(() => new() {
        ["log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&OnLog, ["now_ns"] = (nint)(delegate* unmanaged<ulong>)&OnNow,
        ["object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&OnObject, ["fetch"] = (nint)(delegate* unmanaged<nint, uint>)&OnFetch,
        ["release"] = (nint)(delegate* unmanaged<nint, void>)&OnRelease, ["map"] = (nint)(delegate* unmanaged<nint, nint, uint>)&OnMap,
        ["unmap"] = (nint)(delegate* unmanaged<ulong, void>)&OnUnmap, 
        ["reserve"] = (nint)(delegate* unmanaged<uint, ulong, nint>)&OnReserve,
        ["commit"] = (nint)(delegate* unmanaged<nint, ulong, uint>)&OnCommit, ["decommit"] = (nint)(delegate* unmanaged<nint, ulong, void>)&OnDecommit,
        ["thread"] = (nint)(delegate* unmanaged<uint, ulong, ulong, uint>)&OnThread, ["wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&OnWait,
        ["wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&OnWake,
        ["sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&OnSym,
        ["step"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong, uint>)&OnStep,
    });

    /// <summary>A step of the stub's watched os module.</summary>
    [UnmanagedCallersOnly]
    static uint OnStep(nint what, nint path, nint to, ulong count) => current is null ? 0 : Try(h => {
        static string Text(nint p) => p == 0 ? "" : Marshal.PtrToStringUTF8(p)!;
        return h.disk!(Text(what), count == 0 ? Text(path) : Encoding.UTF8.GetString((byte*)path, (int)count), Text(to));
    }, 1u);

    /// <summary>For each given entry, a Puck function of its signature that calls C# through the platform's convention; and for the watcher's step.</summary>
    static Native MakeDoors() {
        var conv = Native.Platform == Convention.Win64 ? "win64" : "sysv";
        var (externs, functions) = (new StringBuilder(), new StringBuilder());
        foreach (var (name, text) in HostTable.Entries.Where(e => Given.Value.ContainsKey(e.Name)).Append(("step", "fn(ptr,ptr,ptr,u64)->u32"))) {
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
    static void OnLog(nint p, ulong n) => Try(h => {
        var line = Encoding.UTF8.GetString((byte*)p, (int)n);
        h.lines.Enqueue(line);
        h.Logged?.Invoke(line);
        return 0;
    }, 0);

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
            view = (nint)h.stub.Host("object", digest, length);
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
    static uint OnFetch(nint digest) => Try(h => h.aliases.ContainsKey(At(digest)) ? 0u : (uint)h.stub.Host("fetch", digest), 3u);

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
            h.stub.Host("release", view);
        }
        return 0;
    }, 0);

    [UnmanagedCallersOnly]
    static uint OnMap(nint digest, nint handle) => Try(h => {
        var named = At(digest);
        if (h.aliases.Count > 0 && h.Store.Has(named)) {
            // Where a name stands for an image, the stub is given the plan with the image's own.
            var plan = Plan.Decode(h.Store.Get(named));
            named = h.Store.Put((plan with { Code = plan.Code.Select(c => h.aliases.TryGetValue(c.Image, out var b) ? new CodeEntry(Formats.Digest.Of(b), c.Slots) : c).ToArray() }).Encode());
        }
        var name = named.Bytes.ToArray();
        fixed (byte* n = name) {
            var refusal = (uint)h.stub.Host("map", (nint)n, handle);
            if (refusal == 0) {
                lock (h.gate) {
                    Assert.True(h.plans.Add(*(ulong*)handle), "a handle names one plan");
                }
            }
            return refusal;
        }
    }, 20u);

    [UnmanagedCallersOnly]
    static void OnUnmap(ulong handle) => Try(h => {
        lock (h.gate) {
            Assert.True(h.plans.Remove(handle), $"the node gives up a plan it has ({handle:x})");
        }
        return h.stub.Host("unmap", (long)handle);
    }, 0UL);

    [UnmanagedCallersOnly]
    static nint OnReserve(uint number, ulong bytes) => Try(h => {
        Assert.True(number < h.plan.Budget.Pools.Count && bytes == h.plan.Budget.Pools[(int)number].Bytes, $"pool {number} with {bytes} bytes is the node plan's");
        var at = (nint)h.stub.Host("reserve", number, (long)bytes);
        if (at != 0) {
            Assert.True(h.pools.TryAdd(number, (at, bytes, [])), $"pool {number} is reserved once");
        }
        return at;
    }, (nint)0);

    (nint At, ulong Bytes, HashSet<nint> Pages) PoolAt(nint at, ulong count) {
        var pool = pools.Values.FirstOrDefault(p => at >= p.At && (ulong)(at - p.At) + count <= p.Bytes);
        return pool.Pages is not null ? pool : throw new LawFailure($"{count} bytes at {at:x} lie in no pool");
    }

    [UnmanagedCallersOnly]
    static uint OnCommit(nint at, ulong count) => Try(h => {
        var pool = h.PoolAt(at, count);
        Assert.True(at % 4096 == 0 && count % 4096 == 0, "whole pages are committed");
        lock (pool.Pages) {
            for (var p = at; p < at + (nint)count; p += 4096) {
                pool.Pages.Add(p);
            }
        }
        return (uint)h.stub.Host("commit", at, (long)count);
    }, 1u);

    [UnmanagedCallersOnly]
    static void OnDecommit(nint at, ulong count) => Try(h => {
        var pool = h.PoolAt(at, count);
        Assert.True(at % 4096 == 0 && count % 4096 == 0, "whole pages are decommitted");
        lock (pool.Pages) {
            for (var p = at; p < at + (nint)count; p += 4096) {
                pool.Pages.Remove(p);
            }
        }
        return h.stub.Host("decommit", at, (long)count);
    }, 0UL);

    /// <summary>No library is found: the node a law runs has no window (its os module's open says no), so frames never touch its time.</summary>
    [UnmanagedCallersOnly]
    static nint OnSym(nint library, nint name) => 0;

    [UnmanagedCallersOnly]
    static uint OnThread(uint ordinal, ulong arg, ulong stack) => Try(h => {
        lock (h.gate) {
            var body = h.Export(ordinal);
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

    public void Dispose() {
        foreach (var p in plans.Append(mapping)) {
            stub.Host("unmap", (long)p);
        }
        stub.Host("release", bytes);
        foreach (var p in pools.Values) {
            stub.Call("Os.release", p.At);
        }
        stub.Dispose();
        Native.Memory.Free(arena, plan.ArenaSize);
        Native.Memory.Free(table, 4096);
        if (!lent) {
            Store.Dispose();
        }
    }
}
