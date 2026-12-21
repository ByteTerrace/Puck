using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// spec/budget.md §2: recorded world calls to standard functions, and checks holding `usual` blocks to them.
public static class CallRecordLaws {
    static string Folder => CallRecords.FolderOf(Paths.Root);

    // Hash of world and headless node plans whose code shapes the recorded calls.
    static Puck.Formats.Digest Shaping(WorldProduct world) => CallRecords.Shaping(world.Plan, MappedModules.Headless.Value.Product.Plan);

    // Each world under worlds/, composed as `puckc run` composes it. A directory is one program and can have several worlds.
    internal static IEnumerable<(string Name, Compiled Made, WorldProduct World)> Worlds() {
        var directories = Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Order(StringComparer.Ordinal);
        foreach (var (directory, made) in directories.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(directory => {
            var files = Files.Find([directory]);
            var root = Files.Root(files);
            return (directory, new Session().Compile([.. files.Select(f => Files.Read(root, f))], true));
        })) {
            Assert.True(made.Worlds.Count > 0, $"{directory} composed no world:\n{string.Join("\n", made.Diagnostics)}");
            foreach (var world in made.Worlds) yield return (world.World, made, world);
        }
    }

    /// <summary>Maximum allowed difference between a `usual` block's branch-taken share and recorded world calls.</summary>
    const double Apart = 0.2;

    /// <summary>Maximum allowed relative difference between a `usual` block's estimated time and recorded world calls.</summary>
    const double Priced = 0.25;

    // Checks that every world has a current call record and that every `usual` block in `std` matches those calls:
    // branch-taken shares within `Apart`, and estimated time within `Priced`. Prints per-world cost per tick and per call.
    public static void Hold() {
        var problems = new List<string>();
        var records = new List<CallRecords.Record>();
        foreach (var (name, _, world) in Worlds()) {
            var file = Path.Combine(Folder, name + ".txt");
            var code = Shaping(world);
            if (!File.Exists(file)) {
                problems.Add($"{name} has no record. Refresh every record with:\n  {CallRecords.Refresh}");
                continue;
            }
            var r = CallRecords.Record.Parse(File.ReadAllText(file));
            if (!r.Machine.Contains(CallRecords.Target, StringComparison.Ordinal)) {
                problems.Add($"Record for `{name}` was made without `{CallRecords.Target}` (machine: {(r.Machine.Length > 0 ? r.Machine : "unnamed")}). Refresh records on a processor that supports it:\n  {CallRecords.Refresh}");
                // Continue validating this record's calls below so all mismatches are reported together.
            }
            if (r.Code != code) {
                problems.Add($"Record for `{name}` is stale: code hash `{r.Code}` does not match current `{code}`. Refresh records:\n  {CallRecords.Refresh}");
                continue;
            }
            records.Add(r);
        }
        var files = Files.Find([Programs.Standard!]);
        var root = Files.Root(files);
        var std = new Session().Compile([.. files.Select(f => Files.Read(root, f))], false);
        foreach (var m in std.Modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal)) {
            foreach (var b in Usuals.Price(std.Modules, m, Compiler.X64.Zen2.Core, Compiler.X64.Tier.Low).Where(b => b.Refused is null)) {
                var full = $"{m.Name}.{b.Function}";
                var line = $"{full} usual{(b.Name is null ? "" : " " + b.Name)}";
                var called = records.SelectMany(r => r.Parts.SelectMany(p => p.Functions.Where(f => f.Function == full || f.Function.StartsWith(full + "'", StringComparison.Ordinal)).Select(f => (r.World, Part: p, Calls: f)))).ToList();
                Console.WriteLine($"{line}: {b.Usual / 1e3:0.0} ns a call by its cases");
                // Blocks modeling unported gallery code are reviewed manually rather than matched against records.
                if (Modelled(b.Block)) {
                    Console.WriteLine("  a gallery model, not recorded: held by reading");
                    continue;
                }
                if (called.Count == 0) {
                    problems.Add($"{line}: no world record calls `{full}`; remove the block or add a calling world");
                    continue;
                }
                var names = called[0].Calls.Names;
                var pooled = b.Again!(names, called.SelectMany(c => c.Calls.Tuples));
                if (pooled.Why is { } why) {
                    Console.WriteLine($"  not run again: {why}");
                } else {
                    for (var q = 0; q < pooled.Questions.Count; q++) {
                        var (mine, theirs) = pooled.Questions[q];
                        if (Math.Abs(mine - theirs) > Apart) problems.Add($"{line}: branch condition {q + 1} holds in {mine:0.00} of block cases vs. {theirs:0.00} of recorded calls");
                    }
                    // Rare, long loop runs skew mean iteration counts unevenly across random cases; compare estimated times instead.
                    if (Math.Abs((double)b.Usual - pooled.Usual) > Priced * pooled.Usual) {
                        problems.Add($"{line}: block cases estimate {b.Usual / 1e3:0.0} ns/call vs. {pooled.Usual / 1e3:0.0} ns/call for recorded calls");
                    }
                    Console.WriteLine($"  recorded calls: {pooled.Usual / 1e3:0.0} ns/call; branches {string.Join(" ", pooled.Questions.Select(x => $"{x.Block:0.00}/{x.Calls:0.00}"))}; loops {string.Join(" ", pooled.Loops.Select(x => $"{x.Block:0.0}/{x.Calls:0.0}"))} (block/recorded)");
                    foreach (var written in pooled.Written) {
                        var k = names.ToList().IndexOf(written);
                        var given = called.SelectMany(c => c.Calls.Tuples).GroupBy(t => t.Values.Split(", ")[k]).Select(g => (Value: g.Key, Count: g.Aggregate(0UL, (x, t) => x + t.Count))).OrderByDescending(g => g.Count).ToList();
                        var all = given.Aggregate(0UL, (x, g) => x + g.Count);
                        Console.WriteLine($"  block inlines `{written}`; recorded calls pass {string.Join(", ", given.Take(4).Select(g => $"{g.Value} ({100.0 * g.Count / all:0}%)"))}");
                    }
                }
                foreach (var (world, part, calls) in called) {
                    var again = b.Again!(names, calls.Tuples);
                    var each = (again.Why is null ? again.Usual : b.Usual) / 1e3;
                    var rate = (double)calls.Count / part.Ticks;
                    Console.WriteLine($"  {world}, via {part.How}: {rate:0.00} calls/tick, {each:0.0} ns/call, {rate * each:0.0} ns/tick{(again.Why is null ? "" : " (block estimate: not replayed)")}");
                }
            }
        }
        // Replay every recorded function against its recorded outcomes; `puckc prices` omits diverged functions from the baseline.
        var calledBy = CallRecords.Pooled(Paths.Root);
        var standard = std.Modules.Values.Where(m => m.Symbol?.Source.Standard == true).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var (faithful, named) = (0, 0);
        foreach (var (name, pool) in calledBy.OrderBy(p => p.Key, StringComparer.Ordinal)) {
            var dot = name.IndexOf('.');
            if (!std.Modules.TryGetValue(name[..dot], out var m) || m.Pir!.Functions.All(f => f.Name != name[(dot + 1)..]) || pool.Tuples.Count == 0) continue;
            var departed = Usuals.Departures(m, name[(dot + 1)..], std.Modules, pool, standard, Compiler.X64.Zen2.Core, Compiler.X64.Tier.Low);
            if (departed.Count == 0) {
                faithful++;
                continue;
            }
            named++;
            Console.WriteLine($"{name}: replay diverged from recorded run: {string.Join("; ", departed)}");
        }
        Console.WriteLine($"{faithful} functions replayed identically, {named} diverged");
        if (problems.Count > 0) throw new LawFailure(string.Join("\n", problems));
    }

    const string Model = "Gallery model, not recorded";

    // Returns whether the leading comment marks this block as a manual gallery model rather than a recorded one.
    static bool Modelled(FunctionSymbol block) {
        var text = block.Syntax.Tree.Source.Text;
        var lines = text[..block.Syntax.Span.Start].Split('\n').Reverse().Skip(1).TakeWhile(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal));
        return string.Join(" ", lines).Contains(Model, StringComparison.Ordinal);
    }

    // Replaces `Cpu.features` to return the target feature set (`.sha` when supported, else `.none` for `--anywhere` trials).
    static string Swapped(string text, bool sha) {
        var at = text.IndexOf("export fn features() -> Features {", StringComparison.Ordinal);
        var end = text.IndexOf("\n}\n", at, StringComparison.Ordinal);
        Assert.True(at >= 0 && end > at, "`Cpu.features` was not found in `src/std/cpu.puck`");
        return text[..at] + $"export fn features() -> Features {{ return {(sha ? ".sha" : ".none")} }}" + text[(end + 2)..];
    }

    // Returns the processor brand string from CPUID leaves `0x80000002..=0x80000004`.
    static string Brand() {
        if (!System.Runtime.Intrinsics.X86.X86Base.IsSupported) return "an unknown processor";
        var bytes = new List<byte>();
        for (var leaf = unchecked((int)0x80000002); leaf <= unchecked((int)0x80000004); leaf++) {
            var (a, b, c, d) = System.Runtime.Intrinsics.X86.X86Base.CpuId(leaf, 0);
            foreach (var word in new[] { a, b, c, d }) bytes.AddRange(BitConverter.GetBytes(word));
        }
        return System.Text.Encoding.ASCII.GetString([.. bytes]).TrimEnd('\0').Trim();
    }

    static HashSet<string> Standard() {
        var files = Files.Find([Programs.Standard!]);
        var root = Files.Root(files);
        return [.. new Session().Compile([.. files.Select(f => Files.Read(root, f))], false).Modules.Keys];
    }


    // `--record`: runs every world and refreshes all call records for the target CPU (SHA enabled, no AVX-512).
    // Fails on CPUs without SHA unless `--anywhere` requests a non-target trial record.
    public static void Record(bool anywhere = false) {
        var sha = System.Runtime.Intrinsics.X86.X86Base.IsSupported && (System.Runtime.Intrinsics.X86.X86Base.CpuId(7, 0).Ebx >> 29 & 1) == 1;
        var brand = Brand();
        if (!sha && !anywhere) {
            throw new LawFailure($"{brand} lacks SHA, which the target has: records describe the target, so make them on a processor with SHA (the Deck, or a desktop that has it), or try with --anywhere into another folder (PUCK_RECORDS)");
        }
        var machine = sha ? $"{brand}, with {CallRecords.Target}" : $"{brand}, without SHA: not the target";
        Directory.CreateDirectory(Folder);
        var worlds = Worlds().ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Record every standard function called by the node so each receives world-derived timing estimates.
        var standard = Standard();
        // Present the target feature set (SHA, no AVX-512) regardless of the host CPU's other flags.
        Source Target(Source s) => s.Path != "src/std/cpu.puck" ? s : new Source(s.Path, Swapped(s.Text, sha)) { Standard = s.Standard };
        var node = NodeLaws.NodeCalls(f => standard.Contains(f[..f.IndexOf('.')]), worlds, CallRecords.Ticks, Target).ToDictionary(n => n.World, n => n.Part);
        Console.WriteLine($"ran the node for every world in {clock.Elapsed.TotalSeconds:0.0} s");
        foreach (var (name, made, world) in worlds) {
            clock.Restart();
            var record = new CallRecords.Record(name, Shaping(world), [CallRecords.Ticked(made.Modules, world, CallRecords.Ticks), node[name]]) { Machine = machine };
            File.WriteAllText(Path.Combine(Folder, name + ".txt"), record.Text);
            Console.WriteLine($"recorded {name} in {clock.Elapsed.TotalSeconds:0.0} s: {string.Join(", ", record.Parts.Select(p => $"{p.Functions.Count} functions by {p.How}"))}");
        }
    }
}

public static unsafe partial class NodeLaws {
    // Records node calls to `functions` across each world up to `ticks` using a preallocated native ring buffer.
    internal static List<(string World, CallRecords.Part Part)> NodeCalls(Func<string, bool> functions, IEnumerable<(string Name, Compiled Made, WorldProduct World)> worlds, ulong ticks, Func<Source, Source>? swap = null) {
        var ring = (byte*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc(CallRecords.Recording.Bytes, 4096);
        var parts = new List<(string World, CallRecords.Part Part)>();
        try {
            var recording = CallRecords.Recorded = new CallRecords.Recording((ulong)ring, functions);
            Compiled node;
            try {
                node = LocalPlayer.Node(Paths.Root, headless: true, swap);
            } finally {
                CallRecords.Recorded = null;
            }
            Assert.True(node.Succeeded, $"the recording build of the node failed:\n{string.Join("\n", node.Diagnostics)}");
            var product = node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
            var ordinal = (uint)node.Modules["Scheduler"].Interface.Exports.ToList().FindIndex(e => e.Name == "run");
            var noted = recording.Noted;
            // Constant arguments inlined at node call sites.
            var written = CallRecords.Written(node.Modules.Values.Select(m => m.Pir!), n => n.IndexOf('.') is > 0 and var dot && node.Modules.TryGetValue(n[..dot], out var m)
                && m.Pir!.Functions.FirstOrDefault(f => f.Name == n[(dot + 1)..]) is { } f ? (m.Pir!, f) : null);
            foreach (var (name, made, world) in worlds) {
                new Span<byte>(ring, CallRecords.Recording.Bytes).Clear();
                using var store = new StoreDirectory();
                store.Put(made.Products);
                var of = new Identity(Release, default, world.World, new string('2', 32));
                new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
                ulong ran = 0;
                using (var host = new NodeHost(product, node.Products, store: store)) {
                    host.Between = () => {
                        if (ran == 0 && host.Number("worlds[0]/tick") is var t && t >= ticks) {
                            ran = t;
                            host.Quit();
                        }
                    };
                    host.Start(new Boot(BootReason.Fresh, ordinal, 1, Release, product.Plan.Hash, new[] { new BootWorld(of, world.Plan.Hash, default) }));
                    Assert.Equal(0u, host.Finish(), $"{name}: the recording node's exit code");
                }
                parts.Add((name, Read(ring, noted, ran, written)));
            }
            return parts;
        } finally {
            System.Runtime.InteropServices.NativeMemory.AlignedFree(ring);
        }
    }

    // Plays every world of `worlds/` for a while, each alone and without input, in the node and in the interpreter, and compares the
    // states they end in. The node runs the machine code; the interpreter runs the program as the prices read it.
    public static void AsWritten() {
        var building = System.Threading.Tasks.Task.Run(() => MappedModules.Headless.Value.Node);
        var worlds = CallRecordLaws.Worlds().ToList();
        var node = building.Result;
        var problems = new List<string>();
        foreach (var (name, made, world) in worlds) {
            using var store = new StoreDirectory();
            store.Put(made.Products);
            var of = new Identity(Release, default, world.World, new string('3', 32));
            new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
            using (var host = new NodeHost(Product, node.Products, store: store)) {
                host.Between = () => { if (host.Number("worlds[0]/tick") >= 40) host.Quit(); };
                host.Start(Boot(new BootWorld(of, world.Plan.Hash, default)));
                Assert.Equal(0u, host.Finish(), $"{name}: the node's exit code");
            }
            var c = Checkpoint.Decode(store.Get(InstallRecord.Of(store.Path).Worlds.Single().Newer));
            var native = PlaySnapshot.Arena(c, store.Get(c.Snapshot)).ToArray();
            var (calls, arena) = CallRecords.Played(made.Modules, world, of.World, c.Tick);
            if (c.State == StateHash.Compute(of.World, c.Tick, world.Plan.SimPlan, arena)) {
                Console.WriteLine($"{name}: the same state after tick {c.Tick}, {calls.Functions.Count} functions of std called");
                continue;
            }
            var apart = world.Plan.Blocks.Where(b => !native.AsSpan((int)b.Offset, (int)b.Size).SequenceEqual(arena.AsSpan((int)b.Offset, (int)b.Size))).Select(b => b.Key);
            problems.Add($"{name}: after tick {c.Tick} the interpreter has another state than the node, in {string.Join(", ", apart)}");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // Reads the latest ring-buffer slots by function alongside total call counts and branch/loop counters.
    static CallRecords.Part Read(byte* ring, IReadOnlyList<CallRecords.Recording.Noting> noted, ulong ticks, IReadOnlyDictionary<string, IReadOnlyList<string>> written) {
        var total = *(ulong*)ring;
        var tally = new CallRecords.Tally();
        var seen = new ulong[noted.Count];
        for (var k = total - Math.Min(total, (ulong)CallRecords.Recording.Slots); k < total; k++) {
            var slot = ring + CallRecords.Recording.Slotted + (long)(k & (CallRecords.Recording.Slots - 1)) * CallRecords.Recording.Slot;
            var id = *(uint*)slot;
            var one = noted[(int)id];
            tally.Add(one.Name, one.Names, string.Join(", ", one.Slots.Select(p => Lanes(p.Item.Type, slot + p.Offset))));
            seen[id]++;
        }
        // Accumulate total call counts (including evicted slots) and branch/loop counter totals.
        var counts = new Dictionary<string, (string[] Names, ulong Count)>(StringComparer.Ordinal);
        for (var i = 0; i < noted.Count; i++) {
            var (names, had) = counts.GetValueOrDefault(noted[i].Name, (noted[i].Names, 0UL));
            counts[noted[i].Name] = (names, had + *(ulong*)(ring + 8 + 8 * i));
            if (*(ulong*)(ring + 8 + 8 * i) == 0) continue;
            foreach (var (at, loop, first) in noted[i].Questions) {
                var (one, two) = (*(ulong*)(ring + CallRecords.Recording.Counted + 8 * first), *(ulong*)(ring + CallRecords.Recording.Counted + 8 * (first + 1)));
                if (loop) tally.Turned(noted[i].Name, at, two, one);
                else tally.Asked(noted[i].Name, at, two, one);
            }
        }
        return tally.Part(CallRecords.ByNode, ticks, written, counts.Where(c => c.Value.Count > 0).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal));
    }

    static string Lanes(Puck.Pir.PType t, byte* at) {
        var size = t.Kind.Size;
        var lanes = Enumerable.Range(0, t.Lanes).Select(k => {
            var bits = new System.Numerics.BigInteger(new ReadOnlySpan<byte>(at + k * size, size), isUnsigned: !t.Kind.IsSigned);
            return bits.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }).ToList();
        return lanes.Count == 1 ? lanes[0] : $"({string.Join(" ", lanes)})";
    }
}
