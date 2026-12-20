using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// spec/budget.md §2: each world's calls of standard functions, recorded by running it, and the law that holds the `usual` blocks to them.
public static class CallRecordLaws {
    static string Folder => Path.Combine(Paths.Root, CallRecords.Folder);

    // Each world under worlds/, composed as `puckc run` composes it.
    static IEnumerable<(string Name, Compiled Made)> Worlds() {
        foreach (var directory in Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Order(StringComparer.Ordinal)) {
            var files = Files.Find([directory]);
            var root = Files.Root(files);
            yield return (Path.GetFileName(directory), new Session().Compile([.. files.Select(f => Files.Read(root, f))], true));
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
        foreach (var (name, made) in Worlds()) {
            var file = Path.Combine(Folder, name + ".txt");
            var plan = made.Worlds.Single().Plan.Hash;
            if (!File.Exists(file)) {
                problems.Add($"{name} has no record. Refresh every record with:\n  {CallRecords.Refresh}");
                continue;
            }
            var r = CallRecords.Record.Parse(File.ReadAllText(file));
            if (r.Plan != plan) {
                problems.Add($"the record of {name} is stale: it was made from plan {r.Plan}, and the world's plan is now {plan}. Refresh every record with:\n  {CallRecords.Refresh}");
                continue;
            }
            records.Add(r);
        }
        var files = Files.Find([Programs.Standard!]);
        var root = Files.Root(files);
        var std = new Session().Compile([.. files.Select(f => Files.Read(root, f))], false);
        foreach (var m in std.Modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal)) {
            foreach (var b in Usuals.Price(std.Modules, m).Where(b => b.Refused is null)) {
                var full = $"{m.Name}.{b.Function}";
                var line = $"{full} usual{(b.Name is null ? "" : " " + b.Name)}";
                var called = records.SelectMany(r => r.Parts.SelectMany(p => p.Functions.Where(f => f.Function == full || f.Function.StartsWith(full + "'", StringComparison.Ordinal)).Select(f => (r.World, Part: p, Calls: f)))).ToList();
                Console.WriteLine($"{line}: {b.Usual / 1e3:0.0} ns a call by its cases");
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
        if (problems.Count > 0) throw new LawFailure(string.Join("\n", problems));
    }

    // The names of the standard modules.
    static HashSet<string> Standard() {
        var files = Files.Find([Programs.Standard!]);
        var root = Files.Root(files);
        return [.. new Session().Compile([.. files.Select(f => Files.Read(root, f))], false).Modules.Keys];
    }


    // `--record`: runs every world and writes its record, the one command that refreshes them all.
    public static void Record() {
        Directory.CreateDirectory(Folder);
        var worlds = Worlds().ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Every standard function that the node calls, so that each is priced by what the worlds give it.
        var standard = Standard();
        var node = NodeLaws.NodeCalls(f => standard.Contains(f[..f.IndexOf('.')]), worlds, CallRecords.Ticks).ToDictionary(n => n.World, n => n.Part);
        Console.WriteLine($"ran the node for every world in {clock.Elapsed.TotalSeconds:0.0} s");
        foreach (var (name, made) in worlds) {
            var world = made.Worlds.Single();
            clock.Restart();
            var record = new CallRecords.Record(name, world.Plan.Hash, [CallRecords.Ticked(made.Modules, world, CallRecords.Ticks), node[name]]);
            File.WriteAllText(Path.Combine(Folder, name + ".txt"), record.Text);
            Console.WriteLine($"recorded {name} in {clock.Elapsed.TotalSeconds:0.0} s: {string.Join(", ", record.Parts.Select(p => $"{p.Functions.Count} functions by {p.How}"))}");
        }
    }
}

public static unsafe partial class NodeLaws {
    // The node's calls of `functions` while each world runs: a recording build of the native node, run by NodeHost from a fresh start until the world's
    // tick reaches `ticks`, with the ring that the build writes into reserved here before the build and read back after the node ends.
    internal static List<(string World, CallRecords.Part Part)> NodeCalls(Func<string, bool> functions, IEnumerable<(string Name, Compiled Made)> worlds, ulong ticks) {
        var ring = (byte*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc(CallRecords.Recording.Bytes, 4096);
        var parts = new List<(string World, CallRecords.Part Part)>();
        try {
            var recording = CallRecords.Recorded = new CallRecords.Recording((ulong)ring, functions);
            Compiled node;
            try {
                node = LocalPlayer.Node(Paths.Root, headless: true);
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
            foreach (var (name, made) in worlds) {
                new Span<byte>(ring, CallRecords.Recording.Bytes).Clear();
                using var store = new StoreDirectory();
                store.Put(made.Products);
                var world = made.Worlds.Single();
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
            var slot = ring + (CallRecords.Recording.Bytes - CallRecords.Recording.Slots * CallRecords.Recording.Slot) + (long)(k & (CallRecords.Recording.Slots - 1)) * CallRecords.Recording.Slot;
            var id = *(uint*)slot;
            var one = noted[(int)id];
            tally.Add(one.Name, one.Names, string.Join(", ", one.Slots.Select(p => Lanes(p.Item.Type, slot + p.Offset))));
            seen[id]++;
        }
        var part = tally.Part(CallRecords.ByNode, ticks, written);
        // A function whose calls the ring no longer holds at all is still listed, its calls counted as other.
        var listed = part.Functions.Select(c => c.Function).ToHashSet(StringComparer.Ordinal);
        var gone = Enumerable.Range(0, noted.Count).Where(i => *(ulong*)(ring + 8 + 8 * i) > 0 && !listed.Contains(noted[i].Name)).GroupBy(i => noted[i].Name)
            .Select(g => new CallRecords.Calls(g.Key, 0, noted[g.First()].Names, [], 0) { Written = written.GetValueOrDefault(g.Key) ?? [] });
        // Calls that the ring no longer holds are counted with the rest.
        return part with {
            Functions = [.. part.Functions.Concat(gone).OrderBy(c => c.Function, StringComparer.Ordinal).Select(c => {
                // A function noted in more than one shape is counted once for each.
                var ids = Enumerable.Range(0, noted.Count).Where(i => noted[i].Name == c.Function).ToList();
                var counted = ids.Aggregate(0UL, (t, i) => t + *(ulong*)(ring + 8 + 8 * i));
                var held = ids.Aggregate(0UL, (t, i) => t + seen[i]);
                return c with { Count = counted, Other = c.Other + (counted - held) };
            })],
        };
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
