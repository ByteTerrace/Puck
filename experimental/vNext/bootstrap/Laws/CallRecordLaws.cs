using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// spec/budget.md §2: each world's calls of standard functions, recorded by running it, and the law that holds the `usual` blocks to them.
public static class CallRecordLaws {
    static string Folder => CallRecords.FolderOf(Paths.Root);

    // The code that shapes a world's calls: its own and the node's, as the node is built for a run.
    static Puck.Formats.Digest Shaping(WorldProduct world) => CallRecords.Shaping(world.Plan, MappedModules.Headless.Value.Product.Plan);

    // Each world under worlds/, composed as `puckc run` composes it. A directory is one program and can have several worlds.
    static IEnumerable<(string Name, Compiled Made, WorldProduct World)> Worlds() {
        foreach (var directory in Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Order(StringComparer.Ordinal)) {
            var files = Files.Find([directory]);
            var root = Files.Root(files);
            var made = new Session().Compile([.. files.Select(f => Files.Read(root, f))], true);
            Assert.True(made.Worlds.Count > 0, $"{directory} composed no world:\n{string.Join("\n", made.Diagnostics)}");
            foreach (var world in made.Worlds) yield return (world.World, made, world);
        }
    }

    /// <summary>How far a block's share of a question may lie from what the worlds' calls did before the block is said to depart.</summary>
    const double Apart = 0.2;

    /// <summary>How far, as a share of the worlds' price, a block's price may lie before it is said to depart.</summary>
    const double Priced = 0.25;

    // usual/records: every world has a record made from its plan as it is now, and every `usual` block in std is held to the calls that the records
    // show. The recorded calls run through the block's copy, and they and the block's cases must ask each question in shares within Apart of each
    // other, and price the copy within Priced. Prints each world's price of the function as a sum over a tick, beside the mean of a call.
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
                problems.Add($"the record of {name} was made without {CallRecords.Target} (machine: {(r.Machine.Length > 0 ? r.Machine : "not named")}). Refresh every record on a processor that has them with:\n  {CallRecords.Refresh}");
                // Its calls are still held to the blocks and replayed below, so that a trial shows everything it can.
            }
            if (r.Code != code) {
                problems.Add($"the record of {name} is stale: it was made from code {r.Code}, and the code that shapes the world's calls is now {code}. Refresh every record with:\n  {CallRecords.Refresh}");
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
                // A block read from a world vNext does not have yet (old Puck's gallery) is held by reading, and no record bears on it.
                if (Modelled(b.Block)) {
                    Console.WriteLine("  a gallery model, not recorded: held by reading");
                    continue;
                }
                if (called.Count == 0) {
                    problems.Add($"{line}: no world's record calls {full}, so the block describes no real calls");
                    continue;
                }
                var names = called[0].Calls.Names;
                var pooled = b.Again!(names, called.SelectMany(c => c.Calls.Tuples));
                if (pooled.Why is { } why) {
                    Console.WriteLine($"  not run again: {why}");
                } else {
                    for (var q = 0; q < pooled.Questions.Count; q++) {
                        var (mine, theirs) = pooled.Questions[q];
                        if (Math.Abs(mine - theirs) > Apart) problems.Add($"{line}: question {q + 1} of its copy holds in {mine:0.00} of its cases and {theirs:0.00} of the worlds' calls");
                    }
                    // A loop's mean turns follow its rarest, longest calls, which a block's cases draw unevenly: the price says what they cost.
                    if (Math.Abs((double)b.Usual - pooled.Usual) > Priced * pooled.Usual) {
                        problems.Add($"{line}: its cases cost {b.Usual / 1e3:0.0} ns a call, and the worlds' calls {pooled.Usual / 1e3:0.0} ns");
                    }
                    Console.WriteLine($"  the worlds' calls: {pooled.Usual / 1e3:0.0} ns a call; questions {string.Join(" ", pooled.Questions.Select(x => $"{x.Block:0.00}/{x.Calls:0.00}"))}; loops {string.Join(" ", pooled.Loops.Select(x => $"{x.Block:0.0}/{x.Calls:0.0}"))} (the block's/the calls')");
                    foreach (var written in pooled.Written) {
                        var k = names.ToList().IndexOf(written);
                        var given = called.SelectMany(c => c.Calls.Tuples).GroupBy(t => t.Values.Split(", ")[k]).Select(g => (Value: g.Key, Count: g.Aggregate(0UL, (x, t) => x + t.Count))).OrderByDescending(g => g.Count).ToList();
                        var all = given.Aggregate(0UL, (x, g) => x + g.Count);
                        Console.WriteLine($"  the block writes `{written}` into its call; the worlds give {string.Join(", ", given.Take(4).Select(g => $"{g.Value} ({100.0 * g.Count / all:0} %)"))}");
                    }
                }
                foreach (var (world, part, calls) in called) {
                    var again = b.Again!(names, calls.Tuples);
                    var each = (again.Why is null ? again.Usual : b.Usual) / 1e3;
                    var rate = (double)calls.Count / part.Ticks;
                    Console.WriteLine($"  {world}, by {part.How}: {rate:0.00} calls a tick, {each:0.0} ns a call, {rate * each:0.0} ns a tick{(again.Why is null ? "" : " (the block's price: not run again)")}");
                }
            }
        }
        // Every function that the worlds call is run again from its record and held to the run's own outcomes: each one whose replay parts from the
        // run is named, and its line by the worlds stays off the board (puckc prices withdraws it).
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
            Console.WriteLine($"{name}: its replay parts from the run: {string.Join("; ", departed)}");
        }
        Console.WriteLine($"{faithful} functions run again as the worlds ran them, {named} named");
        if (problems.Count > 0) throw new LawFailure(string.Join("\n", problems));
    }

    const string Model = "Gallery model, not recorded";

    // Whether the comment just above a block says that it models calls read from the gallery's code rather than recorded.
    static bool Modelled(FunctionSymbol block) {
        var text = block.Syntax.Tree.Source.Text;
        var lines = text[..block.Syntax.Span.Start].Split('\n').Reverse().Skip(1).TakeWhile(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal));
        return string.Join(" ", lines).Contains(Model, StringComparison.Ordinal);
    }

    // Cpu.features made to answer with the target's features: SHA where this processor can run it, else none (a trial with --anywhere).
    static string Swapped(string text, bool sha) {
        var at = text.IndexOf("export fn features() -> Features {", StringComparison.Ordinal);
        var end = text.IndexOf("\n}\n", at, StringComparison.Ordinal);
        Assert.True(at >= 0 && end > at, "Cpu.features was not found to give the target's features");
        return text[..at] + $"export fn features() -> Features {{ return {(sha ? ".sha" : ".none")} }}" + text[(end + 2)..];
    }

    // The processor's name, as cpuid leaves 0x80000002 to 4 give it.
    static string Brand() {
        if (!System.Runtime.Intrinsics.X86.X86Base.IsSupported) return "an unknown processor";
        var bytes = new List<byte>();
        for (var leaf = unchecked((int)0x80000002); leaf <= unchecked((int)0x80000004); leaf++) {
            var (a, b, c, d) = System.Runtime.Intrinsics.X86.X86Base.CpuId(leaf, 0);
            foreach (var word in new[] { a, b, c, d }) bytes.AddRange(BitConverter.GetBytes(word));
        }
        return System.Text.Encoding.ASCII.GetString([.. bytes]).TrimEnd('\0').Trim();
    }

    // The names of the standard modules.
    static HashSet<string> Standard() {
        var files = Files.Find([Programs.Standard!]);
        var root = Files.Root(files);
        return [.. new Session().Compile([.. files.Select(f => Files.Read(root, f))], false).Modules.Keys];
    }


    // `--record`: runs every world and writes its record, the one command that refreshes them all. A record describes the target, so the node is
    // built to see the target's processor features (Cpu.features gives SHA), and a processor without SHA cannot run what that node then runs: it
    // refuses, unless `--anywhere` asks for a trial, whose records say what they were made with and which the law refuses.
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
        // Every standard function that the node calls, so that each is priced by what the worlds give it.
        var standard = Standard();
        // The node sees the target's optional features: SHA, and no AVX-512, whatever this processor reports.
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
    // The node's calls of `functions` while each world runs: a recording build of the native node, run by NodeHost from a fresh start until the world's
    // tick reaches `ticks`, with the ring that the build writes into reserved here before the build and read back after the node ends.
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
            // The arguments that every call site in the node's code writes as a constant.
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

    // Reads a ring back: the last slots' arguments, by function, and each function's count of every call, the ring's slots or not.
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
        // Every call is counted, the ring's slots or not; each question and loop of a noted function's own code, by its counters.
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
