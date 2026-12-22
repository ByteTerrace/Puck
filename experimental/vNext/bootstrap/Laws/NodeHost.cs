using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler.X64;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// Calls Puck functions from C# via the compiler's generated inbound thunk.
public static class Enter {
    static readonly Lazy<Native> Trampoline = new(() => Native.Load(
        "module t\n\nfn @call(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64, %g: u64) -> (u64) effect node {\n  %r = callptr puck %f(%a, %b, %c, %d, %e, %g) -> (u64)\n  return %r\n}\n", ["call"]));

    // Check named calls before the trampoline pads missing arguments with zeros. A function pointer carries no arity.
    public static void Fits(string function, int takes, int given) {
        if (takes != given) throw new LawFailure($"{function} takes {takes} arguments, and this call gives {given}; give each one");
    }

    public static ulong Puck(nint f, params long[] a) {
        if (a.Length > 6) throw new LawFailure($"this door passes six arguments, and this call gives {a.Length}");
        long A(int i) => i < a.Length ? a[i] : 0;
        return (ulong)Trampoline.Value.Call("call", f, A(0), A(1), A(2), A(3), A(4), A(5));
    }
}

// Platform-thread producer for the device input ring (spec/input.md §7).
public static unsafe class DeviceRing {
    public static bool Put(nint ring, int kind, int code, uint device, int value) {
        var written = *(ulong*)(ring + 8);
        var capacity = *(uint*)ring;
        if (written - Volatile.Read(ref *(ulong*)(ring + 16)) >= capacity) return false;
        var at = ring + 64 + ((nint)(written & (capacity - 1)) * 16);
        (*(ushort*)at, *(ushort*)(at + 2), *(uint*)(at + 4), *(int*)(at + 8), *(uint*)(at + 12)) = ((ushort)kind, (ushort)code, device, value, 0);
        Volatile.Write(ref *(ulong*)(ring + 8), written + 1);
        return true;
    }

}

// Links src/stub in-process to supply its object store, two-phase map, and HostTable without spawning a child process.
public sealed unsafe class StubCode : IDisposable {
    static readonly Lazy<IReadOnlyList<Pir.Module>> Modules = new(() => Compiled(f => Files.Read(Path.Combine(Paths.Root, "src"), f)));
    static readonly Lazy<Func<Native>> Plain = new(() => Linked(Modules.Value));
    // Variant instrumented with StubLaws.WatchedOs to intercept disk operations.
    static readonly Lazy<Func<Native>> Watched = new(() => Linked(Compiled(f => Path.GetFileName(f) == "os.puck" ? new Source("stub/os.puck", StubLaws.WatchedOs()) : Files.Read(Path.Combine(Paths.Root, "src"), f))));

    static IReadOnlyList<Pir.Module> Compiled(Func<string, Source> read) {
        var c = new Session().Compile([.. StubLaws.Sources.Select(read)], false);
        Assert.True(c.Succeeded, $"stub failed to compile:\n{string.Join("\n", c.Diagnostics)}");
        return [c.Modules["Host"].Pir!, .. c.Modules.Values.Where(m => m.Name != "Host" && m.Name != "Stub" && m.Pir is not null).Select(m => m.Pir!)];
    }

    static Func<Native> Linked(IReadOnlyList<Pir.Module> modules) => Native.Linked(modules, ["table", "begin", "Saves.set_boot", "Cas.enter", "Records.finish_round", "Pool.init", "Os.release", "Cpu.isa_level", "Cpu.force_baseline", "Os.hear_faults"]);
    readonly Native code;
    readonly nint directory;
    readonly bool hearsFaults;
    static readonly List<Native> mapped = [];
    // Read-only HostTable constructed by the stub for the store directory.
    public nint Table { get; }

    /// <summary>The instruction set whose images this stub maps (spec/abi.md §1).</summary>
    public uint Isa => (uint)Call("Cpu.isa_level");

    /// <param name="low">Whether to map the images for ISA 1 on any processor, as the launcher does with `--end low`.</param>
    /// <param name="hearsFaults">Whether to install the stub's handler for exceptions. Nothing removes a handler, so the code of this stub stays mapped.</param>
    public StubCode(string store, ulong codePool, nint watcher, bool low = false, bool hearsFaults = false) {
        this.hearsFaults = hearsFaults;
        code = (watcher == 0 ? Plain : Watched).Value();
        if (low) Call("Cpu.force_baseline");
        if (watcher != 0) *(nint*)code.Cell("Os.watcher") = watcher;
        directory = Marshal.StringToHGlobalAnsi(store.Replace('\\', '/'));
        Table = (nint)Call("table", directory);
        Assert.True(Table != 0, "stub failed to construct HostTable");
        HostTable.Check(new Digest(new ReadOnlySpan<byte>((void*)Table, 32)));
        Assert.True((Call("Pool.init", (long)codePool) & 1) == 1, "stub failed to initialize image pool");
        if (hearsFaults) Call("Os.hear_faults");
    }

    public ulong Call(string function, params long[] args) => code.Puck(function, args);
    // Returns the function pointer for a HostTable entry by name.
    public nint Entry(string name) => *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name)));

    // Invokes a HostTable entry by name after checking arity.
    public ulong Host(string name, params long[] args) {
        Enter.Fits($"host.{name}", Signature.Parse(HostTable.Entries.First(e => e.Name == name).Signature).Args.Count, args.Length);
        return Enter.Puck(Entry(name), args);
    }

    public void Dispose() {
        Call("Os.release", Table);
        if (hearsFaults) lock (mapped) mapped.Add(code);
        else code.Dispose();
        Marshal.FreeHGlobal(directory);
    }
}

// Temporary store directory matching the stub and bootstrap/Channel layout; deleted on Dispose.
public sealed class StoreDirectory : IDisposable {
    public string Path { get; } = Directory.CreateTempSubdirectory("node-").FullName;
    string In(string folder, Digest name) => System.IO.Path.Combine(Directory.CreateDirectory(System.IO.Path.Combine(Path, folder)).FullName, name.ToString());
    // Prefer saves/ when the digest exists there, otherwise look in objects/.
    public string At(Digest name) => In("saves", name) is var own && File.Exists(own) ? own : In("objects", name);

    static Digest Into(string file, Digest name, byte[] bytes) {
        if (!File.Exists(file)) File.WriteAllBytes(file, bytes);
        return name;
    }

    public Digest Put(byte[] bytes) => Digest.Of(bytes) is var name ? Into(In("objects", name), name, bytes) : default;
    public Digest Save(byte[] bytes) => Digest.Of(bytes) is var name ? Into(In("saves", name), name, bytes) : default;

    public void Put(IEnumerable<KeyValuePair<Digest, byte[]>> products) {
        foreach (var (_, bytes) in products) Put(bytes);
    }
    // Writes bytes with bit 0 of the first byte flipped to simulate corruption.
    public void Corrupt(Digest name, byte[] bytes) => File.WriteAllBytes(At(name), [(byte)(bytes[0] ^ 1), .. bytes[1..]]);

    public bool Has(Digest name) => File.Exists(At(name));
    // Allow reading an object that was renamed into place while the writer still holds it open for flushing.
    public byte[] Get(Digest name) => InstallRecord.Bytes(At(name)) ?? throw new LawFailure($"{name} was not found in the store");
    public void Dispose() => Directory.Delete(Path, true);
}

// The stub owns storage, mappings and pool pages. NodeHost tracks handles, views and reservations,
// keeps log lines in enqueue order and replaces thread, clock and wait/wake calls. Time advances
// while all node threads wait. Runnable threads still race under the OS scheduler.
public sealed unsafe class NodeHost : IDisposable {
    // Bind the host per thread for native callbacks, even on a frame reader that starts before run.
    [ThreadStatic] static NodeHost? current;
    static readonly Lazy<Native> Doors = new(MakeDoors);

    public StoreDirectory Store { get; }
    readonly bool lent;
    readonly Func<string, string, string, uint>? disk;
    readonly StubCode stub;
    readonly Dictionary<nint, int> views = [];
    readonly SortedDictionary<uint, (nint At, ulong Bytes)> pools = [];
    readonly ConcurrentQueue<string> lines = new();
    readonly ConcurrentQueue<Exception> faults = new();
    readonly nint table, arena;
    readonly ulong mapping;
    readonly Plan plan;
    readonly LayoutDescriptor layout;
    readonly ConcurrentDictionary<string, (nint At, LType Type)> places = new(StringComparer.Ordinal);
    readonly List<Thread> threads = [];
    public IReadOnlyList<string> Log => [.. lines];
    // Invoked under gate whenever all threads wait, before virtual time advances.
    public Action? Between { get; set; }
    // Invoked synchronously on the logging thread before Host.log returns.
    public Action<string>? Logged { get; set; }

    // Gives a new node thread time to run until it waits, before the thread that created it continues. Either order is allowed.
    public bool NewThreadsRunFirst { get; init; }
    const int HeadStartMilliseconds = 20;

    // Advances virtual time while all threads wait inside Between.
    public void Delay(ulong nanoseconds) {
        Assert.True(Monitor.IsEntered(gate), "Delay must be called while holding gate inside Between");
        clock += nanoseconds;
    }

    /// <summary>Joins the store as the launcher does, so that all files of a save wait for the disk together where the system can do that.</summary>
    public void EnterStore() => stub.Call("Cas.enter", 0);

    /// <summary>Ends the last save as the launcher does before it reads the index. Returns 0 if it could.</summary>
    public uint EndSave() {
        var found = 0u;
        Guard(() => found = (uint)stub.Call("Records.finish_round", 0));
        Check();
        return found;
    }

    /// <param name="store">Existing store to reuse across runs (not disposed); creates a temporary store if null.</param>
    /// <param name="low">Whether to run the images for ISA 1 on any processor.</param>
    /// <param name="hearsFaults">Whether a fault in the code of a world ends only its tick, as in the launcher.</param>
    /// <param name="disk">Optional watcher for disk steps and stdout. Receives the operation, path or output, and rename target.</param>
    public NodeHost(WorldProduct product, IEnumerable<KeyValuePair<Digest, byte[]>> products, StoreDirectory? store = null, Func<string, string, string, uint>? disk = null, bool low = false, bool hearsFaults = false) {
        (Store, lent, this.disk) = (store ?? new(), store is not null, disk);
        plan = product.Plan;
        Store.Put(products);
        stub = new StubCode(Store.Path, plan.Budget.Pools.Single(p => p.Name == "code").Bytes, disk is null ? 0 : Doors.Value.Body("step"), low, hearsFaults);
        var name = Store.Put(plan.Encode()).Bytes.ToArray();
        fixed (byte* n = name) {
            ulong handle = 0;
            Assert.Equal(0UL, stub.Host("map", (nint)n, (nint)(&handle)), "stub failed to map node plan (PKM status)");
            mapping = handle;
        }
        layout = product.Layout(plan.Blocks[(int)plan.EntryBlock].Layout);
        arena = CodePages.Allocate(plan.ArenaSize);
        Arena.Defaults(plan, product.Layout).CopyTo(new Span<byte>((void*)arena, (int)plan.ArenaSize));
        stub.Call("begin", (long)mapping, plan.Blocks[(int)plan.EntryBlock].Code, Block);
        table = CodePages.Allocate(4096);
        new Span<byte>((void*)stub.Table, HostTable.Size).CopyTo(new Span<byte>((void*)table, HostTable.Size));
        for (var i = 0; i < HostTable.Entries.Count; i++) {
            if (Given.Value.ContainsKey(HostTable.Entries[i].Name)) *(nint*)(table + HostTable.Offset(i)) = Doors.Value.Body(HostTable.Entries[i].Name);
        }
    }

    nint Export(uint ordinal) => (nint)stub.Host("export", (long)mapping, plan.EntryBlock, ordinal);

    // Signals shutdown via the stub quit cell (spec/abi.md §5) and wakes the node's wait address.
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

    // Entry instance's state block pointer passed to `run`.
    public nint Block => arena + (nint)plan.Blocks[(int)plan.EntryBlock].Offset;
    // Resolves a slash-separated, indexed state path (e.g. "worlds[0]/chain") to its pointer and layout type.
    public (nint At, LType Type) Place(string path) => places.GetOrAdd(path, static (p, host) => host.Locate(p), this);

    // Block base and layout descriptor are immutable for this host, so cached addresses stay valid across ticks.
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

    // Calls an export of the node's entry image directly, as another node thread would.
    public ulong Call(ModuleProduct entry, string export, params long[] args) {
        var ordinal = entry.Interface.Exports.ToList().FindIndex(e => e.Name == export);
        Assert.True(ordinal >= 0, $"module {entry.Name} does not export {export}");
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
    /// <summary>The instruction set whose images this node and its worlds run.</summary>
    public uint Isa => stub.Isa;

    Thread? main;
    uint result;

    // Launches run with the given boot record on a dedicated background thread.
    public void Start(Boot boot) {
        var record = boot.Encode();
        var at = Marshal.AllocHGlobal(record.Length + 8);
        Marshal.Copy(record, 0, at, record.Length);
        stub.Call("Saves.set_boot", at);
        live = 1;
        main = new Thread(() => {
            Guard(() => result = (uint)Enter.Puck(Export(plan.RunOrdinal), table, Block, at));
            Ended();
        }, 4 << 20) { IsBackground = true };
        main.Start();
    }

    // Join run and its workers, check that non-data cells remain zero, then return run's exit code.
    public uint Finish() {
        const int seconds = 60;
        foreach (var t in new[] { main! }.Concat(threads)) {
            Assert.True(t.Join(TimeSpan.FromSeconds(seconds)), $"node thread did not exit within {seconds} s; log:\n{string.Join('\n', Log)}");
        }
        Check();
        // The entry image reserves 64 bytes per import, rounding the total up to a page (spec/abi.md §7).
        var code = plan.Code[(int)plan.Blocks[(int)plan.EntryBlock].Code];
        var slots = code.Slots;
        var image = Pkm.Decode(Store.Get(code.For(stub.Isa)));
        var data = Enumerable.Range(0, slots.Count).First(i => slots[i] == CodeSlot.DataCell);
        var cells = *(byte**)(Export(plan.RunOrdinal) - (nint)image.Exports[(int)plan.RunOrdinal].Offset + (nint)image.BindingRva + 8 * data) - 64 * data;
        for (var i = 0; i < Measure.Round(slots.Count, 64); i++) {
            if (i >= slots.Count || slots[i] != CodeSlot.DataCell) {
                Assert.True(!new ReadOnlySpan<byte>(cells + 64 * i, 64).ContainsAnyExcept((byte)0), $"expected zero bytes outside DataCell slots, found nonzero data at slot {i} ({slots.Count} imports)");
            }
        }
        return result;
    }

    public void Check() {
        if (faults.TryDequeue(out var fault)) throw new LawFailure($"in the host: {fault}\nthe node's log:\n{string.Join('\n', Log)}");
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

    readonly object gate = new();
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

    public ulong Now => clock;

    internal bool OnTickThread => Thread.CurrentThread == main;

    internal void Sleep(ulong duration) {
        uint word = 0;
        Wait((nint)(&word), 0, duration);
    }

    uint Wait(nint address, uint expected, ulong timeout) {
        lock (gate) {
            if (Volatile.Read(ref *(uint*)address) != expected) return 1;
            var w = new Waiter(address, timeout == ulong.MaxValue ? ulong.MaxValue : Now + timeout);
            waiters.Add(w);
            while (!w.Done) {
                if (waiters.Count(x => !x.Done) == live) Advance();
                if (!w.Done) Monitor.Wait(gate);
            }
            waiters.Remove(w);
            return w.Result;
        }
    }

    // After Between, advance to the first finite deadline only if no waiter has woken.
    void Advance() {
        Guard(() => Between?.Invoke());
        if (waiters.Any(w => w.Done)) return;
        var first = waiters.Min(w => w.Deadline);
        if (first == ulong.MaxValue) return;
        clock = Math.Max(clock, first);
        foreach (var w in waiters.Where(w => w.Deadline <= clock)) (w.Done, w.Result) = (true, 2);
        Monitor.PulseAll(gate);
    }

    void Wake(nint address, uint count) {
        lock (gate) {
            foreach (var w in waiters.Where(w => !w.Done && w.Address == address).Take((int)Math.Min(count, int.MaxValue)).ToList()) {
                (w.Done, w.Result) = (true, 0);
            }
            Monitor.PulseAll(gate);
        }
    }

    void Ended() {
        lock (gate) {
            live--;
            if (live != 0 && waiters.Count(x => !x.Done) == live) Advance();
            Monitor.PulseAll(gate);
        }
    }

    // HostTable overrides instrumented or virtualized by NodeHost.

    static readonly Lazy<Dictionary<string, nint>> Given = new(() => new() {
        ["log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&OnLog, ["now_ns"] = (nint)(delegate* unmanaged<ulong>)&OnNow,
        ["object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&OnObject, ["saved"] = (nint)(delegate* unmanaged<nint, nint, nint, uint>)&OnSaved,
        ["edit"] = (nint)(delegate* unmanaged<nint, nint, uint>)&OnEdit, ["release"] = (nint)(delegate* unmanaged<nint, void>)&OnRelease, ["map"] = (nint)(delegate* unmanaged<nint, nint, uint>)&OnMap,
        ["unmap"] = (nint)(delegate* unmanaged<ulong, void>)&OnUnmap,
        ["reserve"] = (nint)(delegate* unmanaged<uint, ulong, nint>)&OnReserve,
        ["commit"] = (nint)(delegate* unmanaged<nint, ulong, uint>)&OnCommit, ["decommit"] = (nint)(delegate* unmanaged<nint, ulong, void>)&OnDecommit,
        ["thread"] = (nint)(delegate* unmanaged<uint, ulong, ulong, uint>)&OnThread, ["wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&OnWait,
        ["wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&OnWake,
        ["team"] = (nint)(delegate* unmanaged<uint, ulong, uint>)&OnTeam,
        ["sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&OnSym,
        ["step"] = (nint)(delegate* unmanaged<nint, nint, nint, ulong, uint>)&OnStep,
    });
    // Forward watched disk steps and stdout to the current host. Allow the call when no host is bound.
    [UnmanagedCallersOnly] static uint OnStep(nint what, nint path, nint to, ulong count) => current is null ? 0 : Try(h => {
        static string Text(nint p) => p == 0 ? "" : Marshal.PtrToStringUTF8(p)!;
        return h.disk!(Text(what), count == 0 ? Text(path) : Encoding.UTF8.GetString((byte*)path, (int)count), Text(to));
    }, 1u);

    // Generates native thunks matching each overridden HostTable entry signature plus the watcher step callback.
    static Native MakeDoors() {
        var conv = Native.Platform == Convention.Win64 ? "win64" : "sysv";
        var (externs, functions) = (new StringBuilder(), new StringBuilder());
        foreach (var (name, text, _) in HostTable.Entries.Where(e => Given.Value.ContainsKey(e.Name)).Append(("step", "fn(ptr,ptr,ptr,u64)->u32", ""))) {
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

    [UnmanagedCallersOnly] static void OnLog(nint p, ulong n) => Try(h => {
        var line = Encoding.UTF8.GetString((byte*)p, (int)n);
        h.lines.Enqueue(line);
        h.Logged?.Invoke(line);
        return 0;
    }, 0);

    // Helpers live as long as their process, and the code of this stub does not. cores/machine keeps one that has them.
    [UnmanagedCallersOnly] static uint OnTeam(uint helpers, ulong stack) => 0;

    [UnmanagedCallersOnly] static ulong OnNow() => Try(h => h.Now, 0UL);

    nint Viewed(nint view) {
        if (view != 0) {
            lock (views) views[view] = views.GetValueOrDefault(view) + 1;
        }
        return view;
    }

    [UnmanagedCallersOnly] static nint OnObject(nint digest, nint length) => Try(h => h.Viewed((nint)h.stub.Host("object", digest, length)), (nint)0);

    [UnmanagedCallersOnly] static uint OnSaved(nint digest, nint view, nint length) => Try(h => {
        var code = (uint)h.stub.Host("saved", digest, view, length);
        if (code == 0) h.Viewed(*(nint*)view);
        return code;
    }, 4u);

    [UnmanagedCallersOnly] static uint OnEdit(nint view, nint length) => Try(h => {
        var code = (uint)h.stub.Host("edit", view, length);
        if (code == 0) h.Viewed(*(nint*)view);
        return code;
    }, 4u);

    [UnmanagedCallersOnly] static void OnRelease(nint view) => Try(h => {
        lock (h.views) Assert.True(h.views.Remove(view, out var n) && n == 1, $"released view {view:x} was not held exactly once");
        h.stub.Host("release", view);
        return 0;
    }, 0);

    [UnmanagedCallersOnly] static uint OnMap(nint digest, nint handle) => Try(h => {
        var refusal = (uint)h.stub.Host("map", digest, handle);
        if (refusal == 0) {
            lock (h.gate) Assert.True(h.plans.Add(*(ulong*)handle), "duplicate plan handle returned by stub map");
        }
        return refusal;
    }, 20u);

    [UnmanagedCallersOnly] static void OnUnmap(ulong handle) => Try(h => {
        lock (h.gate) Assert.True(h.plans.Remove(handle), $"unmap called for unknown plan handle {handle:x}");
        return h.stub.Host("unmap", (long)handle);
    }, 0UL);

    [UnmanagedCallersOnly] static nint OnReserve(uint number, ulong bytes) => Try(h => {
        Assert.True(number < h.plan.Budget.Pools.Count && bytes == h.plan.Budget.Pools[(int)number].Bytes, $"reserve for pool {number} ({bytes} bytes) does not match node plan budget");
        var at = (nint)h.stub.Host("reserve", number, (long)bytes);
        if (at != 0) Assert.True(h.pools.TryAdd(number, (at, bytes)), $"pool {number} reserved more than once");
        return at;
    }, (nint)0);

    void Pages(nint at, ulong count) {
        Assert.True(pools.Values.Any(p => at >= p.At && (ulong)(at - p.At) + count <= p.Bytes), $"range {at:x}+{count} lies outside all reserved pools");
        Assert.True(at % 4096 == 0 && count % 4096 == 0, $"commit/decommit must be 4096-byte aligned ({at:x}+{count})");
    }

    [UnmanagedCallersOnly] static uint OnCommit(nint at, ulong count) => Try(h => {
        h.Pages(at, count);
        return (uint)h.stub.Host("commit", at, (long)count);
    }, 1u);

    [UnmanagedCallersOnly] static void OnDecommit(nint at, ulong count) => Try(h => {
        h.Pages(at, count);
        return h.stub.Host("decommit", at, (long)count);
    }, 0UL);
    // Reject symbol lookups. The headless OS module itself declines to open a display.
    [UnmanagedCallersOnly] static nint OnSym(nint library, nint name) => 0;

    [UnmanagedCallersOnly] static uint OnThread(uint ordinal, ulong arg, ulong stack) => Try(h => {
        var number = h.StartThread(ordinal, arg, stack);
        if (h.NewThreadsRunFirst) Thread.Sleep(HeadStartMilliseconds);
        return number;
    }, 0u);

    uint StartThread(uint ordinal, ulong arg, ulong stack) {
        lock (gate) {
            var body = Export(ordinal);
            Assert.True(body != 0, $"node entry image does not export ordinal {ordinal} requested for thread");
            var t = new Thread(() => {
                Guard(() => Assert.Equal(0u, (uint)Enter.Puck(body, table, Block, (long)arg), "worker thread must return 0"));
                Ended();
            }, (int)Math.Min(stack + (256 << 10), 16 << 20)) { IsBackground = true };
            live++;
            threads.Add(t);
            t.Start();
            return (uint)threads.Count;
        }
    }

    [UnmanagedCallersOnly] static uint OnWait(nint address, uint expected, ulong timeout) => Try(h => h.Wait(address, expected, timeout), 2u);

    [UnmanagedCallersOnly] static void OnWake(nint address, uint count) => Try(h => { h.Wake(address, count); return 0; }, 0);

    public void Dispose() {
        foreach (var p in plans.Append(mapping)) stub.Host("unmap", (long)p);
        foreach (var p in pools.Values) stub.Call("Os.release", p.At);
        stub.Dispose();
        CodePages.Free(arena, plan.ArenaSize);
        CodePages.Free(table, 4096);
        if (!lent) Store.Dispose();
    }
}
