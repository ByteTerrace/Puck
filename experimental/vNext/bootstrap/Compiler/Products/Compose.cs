using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Composed world plan, generated binary artifacts, and referenced layout descriptors.</summary>
public sealed record WorldProduct(string World, Plan Plan, FrameProgram? Frame, IReadOnlyDictionary<Digest, byte[]> Bytes, IReadOnlyDictionary<Digest, LayoutDescriptor> Layouts) {
    /// <summary>Distinct state items that migration can drop across the predecessor plans (<c>spec/layout.md §7</c>).</summary>
    public IReadOnlyList<string> Dropped { get; init; } = [];
    /// <summary>Module name for each instance key when known (plans store image hashes, not module names).</summary>
    public IReadOnlyDictionary<string, string> Modules { get; init; } = new Dictionary<string, string>();
    /// <summary>Compiled module of each instance key, specialized with the numbers that the world supplies. Empty for a plan that was loaded.</summary>
    public IReadOnlyDictionary<string, ModuleProduct> Made { get; init; } = new Dictionary<string, ModuleProduct>();
    /// <summary>Estimates the longest tick of each ticking instance with number inputs, including defaults, on the Steam Deck, as <see cref="Longest"/> does.</summary>
    public Func<IReadOnlyList<(string Key, string Module, ulong Time)>> Ticks { get; init; } = () => [];
    /// <summary>Estimates the longest tick in picoseconds on a core, once for each, or <c>ulong.MaxValue</c> where nobody knows how often a loop or a recursion in it goes on. The usual
    /// one is what a play says (<see cref="Usuals.Ticked"/>).</summary>
    /// <remarks>No plan holds an estimate. It takes longer than all the rest of an edit, so only a command that prints one makes it.</remarks>
    public Func<X64.Core, int, ulong> Longest { get; init; } = (_, _) => 0;
    public LayoutDescriptor Layout(Digest hash) => Layouts.TryGetValue(hash, out var d) ? d : throw new KeyNotFoundException($"Plan for world `{World}` does not reference layout `{hash}`");
}

/// <summary>Composes a world and its compiled modules into a plan (<c>spec/plan.md</c>).</summary>
/// <remarks>Derives migrations from predecessor plans, checks memory budgets, and rejects invalid plans before publication.</remarks>
public static class Composer {
    /// <summary>Returns a plan or null for diagnosed errors. Plan validation and binding failures can throw <see cref="Refusal"/>.</summary>
    /// <param name="predecessors">Prior plans eligible for migration (typically the running plan).</param>
    /// <param name="made">Per-instance compiled modules specialized with world-supplied numeric parameters.</param>
    /// <param name="cuts">Allow local migration to truncate arrays and clamp values to narrower ranges.</param>
    public static WorldProduct? Compose(WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, IReadOnlyList<WorldProduct> predecessors, Diagnostics diagnostics, bool cuts = false) {
        var composed = Make(world, modules, made, predecessors, diagnostics, cuts);
        if (composed is null) return null;
        var plan = composed.Plan;
        plan.Validate();
        plan.CheckLayouts(composed.Layout);
        try {
            if (world.Node is null) {
                Budgets.CheckCpu(world.Name, plan, predecessors.Select(p => p.Plan).Where(p => p.Hash != plan.Hash), d => predecessors.Prepend(composed).First(p => p.Layouts.ContainsKey(d)).Layout(d));
                Budgets.CheckGpu(world.Name, plan);
            }
        } catch (Refusal r) when (r.Code is "BUD01" or "BUD02") {
            var (what, need) = r.Code == "BUD01" ? ("cpu", plan.Budget.CpuNeed) : ("gpu", plan.Budget.GpuNeed);
            var item = world.Syntax.Child(SyntaxKind.Budget)!.Value.All(SyntaxKind.BudgetItem).First(b => Checker.NameOf(b, 0) == what);
            diagnostics.Add(r.Code, world.Source, item.Span, r.Text, new Edit(item.Span, $"{what} {(need + 1023) / 1024} KiB"));
            return null;
        }
        Binding.Check(plan, d => modules.Values.Concat(made.Values).Select(m => m.Of(d)).First(i => i is not null)!);
        return composed;
    }

    static uint Align(uint x, uint a) => (x + a - 1) / a * a;

    /// <summary>Builds the world arena block (<c>spec/layout.md §6</c>): seats, ports, asks, then answers, each sorted by name.</summary>
    static (LayoutDescriptor Layout, List<SeatSymbol> Seats, List<PortSymbol> Ports, List<AskSymbol> Asks, List<AnswerSymbol> Answers) WorldBlock(WorldSymbol w) {
        var seats = w.Seats.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        var ports = w.Ports.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var asks = w.Asks.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        var answers = w.Answers.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        Field World() => new("world", new ArrayType(LType.Of(Kind.U8), 32));
        Field[] Answered(AnswerSymbol a) => a.Record.Find("answer") is >= 0 and var i ? [new Field(Answer.Gives, a.Record.Members[i].Type.ToLayout())] : [];
        var fields = seats.Select(s => new Field($"seat_{s.Name}", s.Name, new StructType(new Field("record", s.Type.ToLayout()), new Field("players", new ArrayType(LType.Of(Kind.U64), s.Places))), Seq<string>.Empty))
            .Concat(ports.Select(p => new Field($"port_{p.Name}", p.Name, new StructType(
                new Field("sender", new ArrayType(LType.Of(Kind.U8), 32)), new Field("sender_tick", LType.Of(Kind.U64)), new Field("record", Ty.Enum.Perhaps(p.Type).ToLayout())), Seq<string>.Empty)))
            .Concat(asks.Select(a => new Field(KeyOf(a.World, a.Export), a.Name, new StructType(World(), new Field("records", new ArrayType(a.Record.ToLayout(), a.Places))), a.Was.Select(w => KeyOf(a.World, w)).ToArray())))
            .Concat(answers.Select(a => new Field($"answer_{a.Name}", a.Name, new ArrayType(new StructType([World(), new Field("decided", LType.Of(Kind.U64)), new Field("place", LType.Of(Kind.U32)), .. a.Later ? [new Field(Answer.Runs, LType.Of(Kind.Bool))] : Array.Empty<Field>(), .. Answered(a)]), (int)a.Askers), a.Was.Select(w => $"answer_{w}").ToArray())));
        return (new LayoutDescriptor(LayoutRule.State, new StructType(fields.ToArray())), seats, ports, asks, answers);
    }

    /// <summary>Returns the key of an ask in <c>_world</c>. It names the function that is asked for, so a port can be renamed or removed and declared again. The length keeps two names with underscores apart.</summary>
    static string KeyOf(string world, string export) => $"ask_{world.Length}_{world}_{export}";

    /// <summary>Returns the layout of the optional question or answer in an ask's record, or an empty struct if the function has none.</summary>
    static LayoutDescriptor Carried(Ty.Record record, string member) => record.Find(member) is >= 0 and var i ? record.Members[i].Type.InputLayout : new LayoutDescriptor(LayoutRule.State, new StructType());

    static uint RecordStride(Ty.Record record) => Measure.Of(record.ToLayout(), LayoutRule.State) is var (size, align) ? (uint)Measure.Round(size, align) : 0;

    static uint CarriedAt(Ty.Record record, string member) => record.Find(member) is >= 0 and var i ? (uint)Measure.Struct((StructType)record.ToLayout(), LayoutRule.State).Offsets[i] : 0;

    static WorldProduct? Make(WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, IReadOnlyList<WorldProduct> predecessors, Diagnostics diagnostics, bool cuts) {
        var layouts = new Dictionary<Digest, LayoutDescriptor>();
        var bytes = new Dictionary<Digest, byte[]>();
        Digest Keep(LayoutDescriptor d) {
            var encoded = d.Encode();
            var hash = Digest.Of(encoded);
            layouts[hash] = d;
            bytes[hash] = encoded;
            return hash;
        }
        var (block, seats, ports, asks, answers) = WorldBlock(world);
        var blocks = new List<Block> {
            new("_world", Seq<string>.Empty, Keep(block), 0, (uint)block.Size, Block.None, Block.None, Block.None, Seq<uint>.Empty),
        };
        if (world.Node is { } owner && world.Instances.FirstOrDefault(i => i.Key == owner.Entry) is { } entry
            && modules[entry.Module].State.Root.Fields.FirstOrDefault(f => f.Key == "worlds")?.Type is ArrayType table && table.Count != owner.Worlds) {
            // Keep the plan's world limit synchronized with the entry module's `worlds` array capacity.
            var limit = world.Syntax.All(SyntaxKind.Limit).First(l => Checker.NameOf(l, 0) == "worlds").Token(TokenKind.Number)!.Value;
            diagnostics.Add("W011", world.Source, limit.Span, new($"`worlds` limit ({owner.Worlds}) does not match `{entry.Module}` state array length ({table.Count})") { Help = $"Set `worlds {table.Count}` or resize the `worlds` array in `{entry.Module}`." }, new Edit(limit.Span, $"{table.Count}"));
            return null;
        }
        var root = world.Node is null ? null : modules[world.Instances.Single(i => i.Key == world.Node.Entry).Module];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? Denied(ModuleProduct m) {
            if (!seen.Add(m.Name)) return null;
            if (m.Interface.Raw && (root is null || !root.Allows(m))) return m.Name;
            return m.Imports.Where(modules.ContainsKey).Select(name => Denied(modules[name])).FirstOrDefault(name => name is not null);
        }
        var code = new List<CodeEntry>();
        foreach (var i in world.Instances) {
            if (Denied(modules[i.Module]) is { } raw) {
                diagnostics.Add("W013", world.Source, i.Span, new(root is null ? $"World cannot use raw module `{raw}`" : $"Node entry `{root.Name}` does not allow raw module `{raw}`") { Help = root is null ? "Remove the raw dependency or replace it with a safe module." : $"Review the raw dependency and the `takes` list of `{root.Name}`." });
                return null;
            }
            if (Native(modules[i.Module], modules) is { } native) {
                var placed = WorldSymbol.Placed(world.Syntax).First(n => Checker.NameOf(n, 0) == i.Key);
                diagnostics.Add("W008", world.Source, i.Span, new($"Module `{native}` has non-Puck imports and requires executable linking") { Note = world.Node is null ? "World modules access host services through the node." : "A platform implementation can resolve OS functions via `host.sym`.", Help = world.Node is null ? "Remove the dependency on this module or move OS calls to a node platform module." : "Replace direct native imports with `host.sym` lookups or link as a standalone executable." }, new Edit(placed.Span, "", Trust: Trust.Placeholder));
                return null;
            }
            if (world.Node is not null && modules[i.Module].Passes.Count > 0) {
                var placed = WorldSymbol.Placed(world.Syntax).First(n => Checker.NameOf(n, 0) == i.Key);
                diagnostics.Add("W010", world.Source, i.Span, new($"Module `{i.Module}` defines a graphics pass, which is allowed only in a world") { Help = "Instantiate this module in a `world` instead of a `node`." }, new Edit(placed.Span, "", Trust: Trust.Placeholder));
                return null;
            }
        }
        // Bind a declared interface to the one implementing module instantiated here. Ordinary imports bind directly.
        var declared = modules.Values.Where(m => m.Implements is not null).GroupBy(m => m.Interface.BindingHash).ToDictionary(g => g.Key, g => g.ToList());
        var instanced = world.Instances.Select(i => modules[i.Module]).Where(m => m.Implements is not null).DistinctBy(m => m.Name).GroupBy(m => m.Interface.BindingHash).ToDictionary(g => g.Key, g => g.ToList());
        var unbound = false;
        ModuleProduct Target(ModuleProduct importer, Digest face) {
            if (!declared.TryGetValue(face, out var implementers)) {
                return modules.Values.First(x => x.Interface.BindingHash == face);
            }
            var here = instanced.GetValueOrDefault(face) ?? [];
            if (here.Count == 1) {
                return here[0];
            }
            if (!unbound) {
                unbound = true;
                var name = implementers[0].Implements!;
                var brace = world.Syntax.Token(TokenKind.OpenBrace);
                var what = world.Node is null ? "world" : "node";
                diagnostics.Add("W012", world.Source, world.Syntax.Token(TokenKind.Name, 1)?.Span ?? world.Syntax.Span, here.Count == 0
                    ? new($"No implementation of interface `{name}` instantiated in this {what}") { Note = $"Module `{importer.Name}` imports `{name}` (available: {string.Join(", ", implementers.Select(x => $"`{x.Name}`"))}).", Help = "Instantiate one of the listed implementations." }
                    : new($"Multiple implementations of interface `{name}` instantiated in this {what}") { Places = [(world.Instances.First(i => i.Module == here[1].Name).Span, $"conflicting `{here[1].Name}` instance")], Note = $"Module `{importer.Name}` binds ambiguously between `{here[0].Name}` and `{here[1].Name}`.", Help = $"Keep only one implementation of `{name}`." },
                    here.Count == 0 ? new Edit(Span.At(brace?.End ?? world.Syntax.Span.End), $"\n  {implementers[0].Name}()", Trust: implementers.Count > 1 ? Trust.Suggestion : Trust.Fix)
                        : new Edit(world.Instances.First(i => i.Module == here[1].Name).Span, "", Trust: Trust.Placeholder));
            }
            return here.Count > 0 ? here[0] : implementers[0];
        }
        // Aggregate tick time and stack depth across bound callees (spec/budget.md §2).
        ModuleProduct? Bound(ModuleProduct m, Pir.External e) => modules.Values.FirstOrDefault(x => x.Name == e.Library || x.Implements == e.Library) is { } x ? Target(m, x.Interface.BindingHash) : null;
        // Memoize the longest time per function, kind and number of cores. Each is asked with estimators of its own, which say whether it has a limit.
        var timed = new Dictionary<ModuleProduct, Dictionary<(string, X64.Core, int), ulong>>(ReferenceEqualityComparer.Instance);
        var ticked = new Dictionary<(X64.Core, int), ulong>();
        ulong Timed(ModuleProduct m, string function, X64.Core core, int cores) {
            var times = timed.TryGetValue(m, out var all) ? all : timed[m] = [];
            if (times.TryGetValue((function, core, cores), out var known)) return known;
            var costs = new Dictionary<ModuleProduct, Cost>(ReferenceEqualityComparer.Instance);
            Cost Of(ModuleProduct m) => costs.TryGetValue(m, out var cost) ? cost : costs[m] = new(m.Machine!, core) { Cores = cores, Others = e => Bound(m, e) is { } x ? Of(x) : null };
            var time = Of(m).Time(function, true);
            return times[(function, core, cores)] = Of(m).IsEndless ? ulong.MaxValue : time;
        }
        ulong Longest(X64.Core core, int cores) {
            if (ticked.TryGetValue((core, cores), out var known)) return known;
            var ticks = world.Instances.Aggregate(0UL, (sum, i) => made[i.Key] is { Tick: not Block.None } m ? X64.Pipeline.Saturated(sum, Timed(m, "tick", core, cores)) : sum);
            // The longest tick decides a question of every world that can ask.
            return ticked[(core, cores)] = answers.Aggregate(ticks, (sum, a) => X64.Pipeline.Saturated(sum, (ulong)UInt128.Min((UInt128)Timed(made[a.Instance], a.Function + FunctionSymbol.Asked, core, cores) * (a.Later ? 1 + a.Askers : a.Askers), ulong.MaxValue)));
        }
        ulong Deepest(Func<X64.Tiered<X64.MachineCode>, X64.MachineCode> end) {
            var stacks = new Dictionary<X64.PlacedFunction, ulong>(ReferenceEqualityComparer.Instance);
            ulong Stack(ModuleProduct m, X64.PlacedFunction f) => stacks.TryGetValue(f, out var known) ? known
                : stacks[f] = f.Outside.Select(o => o.Value + (Bound(m, o.Key) is { } x ? Stack(x, end(x.Machines!).Function(o.Key.Symbol)) : X64.Linker.ForeignStack)).Append(f.Stack).Max();
            return made.Values.SelectMany(m => end(m.Machines!).Functions.Select(f => Stack(m, f))).DefaultIfEmpty(0UL).Max();
        }
        // One plan serves both targets, so it says the deeper of the two.
        ulong Stacked() => modules.Values.Concat(made.Values).All(m => m.Code is null || m.Machines!.Alike) ? Deepest(m => m.Low) : Math.Max(Deepest(m => m.Low), Deepest(m => m.Upper));
        // Visit dependencies first and reuse an entry for the same module product or an identical image and slot mapping.
        var entered = new Dictionary<ModuleProduct, uint>(ReferenceEqualityComparer.Instance);
        uint Entry(ModuleProduct m) {
            if (entered.TryGetValue(m, out var known)) {
                return known;
            }
            var slots = m.Code!.Imports.Select(i => i.Kind == ImportKind.DataCell ? CodeSlot.DataCell : i.Kind == ImportKind.Platform ? CodeSlot.PlatformThunk : i.Kind == ImportKind.Split ? CodeSlot.Splits
                : new CodeSlot(Entry(Target(m, i.Interface)), i.Ordinal)).ToArray();
            var entry = new CodeEntry(m.Image, m.UpperImage, slots);
            var at = code.IndexOf(entry);
            if (at < 0) {
                code.Add(entry);
                at = code.Count - 1;
            }
            return entered[m] = (uint)at;
        }
        string AskKey(string name) => asks.First(a => a.Name == name) is var a ? KeyOf(a.World, a.Export) : "";
        uint Input(string source) => blocks.Skip(1).FirstOrDefault(b => b.Key == source) is { } owner ? owner.Offset : seats.FindIndex(s => s.Name == source) is >= 0 and var i ? (uint)block.Locate($"seat_{seats[i].Name}/record").Offset
            : (uint)block.Locate(asks.Any(a => a.Name == source) ? $"{AskKey(source)}/records" : $"port_{source}/record").Offset;  // Inputs from ports point at the record (spec/plan.md §3).
        var end = Math.Max((uint)block.Size, 1);  // Keep instance offsets distinct from the world block even when empty.
        foreach (var i in world.Instances) {
            var m = made[i.Key];
            foreach (var (hash, b) in m.Bytes) {
                bytes[hash] = b;
            }
            var offset = Align(end, 64);
            blocks.Add(new Block(i.Key, i.Was, Keep(m.State), offset, (uint)m.State.Size, Entry(m), m.Tick, m.Migrate, i.Inputs.Select(Input).ToArray()));
            end = offset + (uint)m.State.Size;
        }
        if (world.Node is not null && world.Instances.FirstOrDefault(i => modules[i.Module].Begin != Block.None) is { } begun) {
            diagnostics.Add("W010", world.Source, begun.Span, new($"Module `{begun.Module}` defines a `begin` block, which is allowed only in a world") { Help = "Instantiate this module in a `world` instead of a `node`." }, new Edit(begun.Span, "", Trust: Trust.Placeholder));
            return null;
        }
        if (unbound) {
            return null;
        }
        // Instance declaration order defines tick execution order (spec/plan.md §4).
        var schedule = Enumerable.Range(1, blocks.Count - 1).Select(i => (uint)i).ToArray();
        var (frame, present, presentSize) = Frame(world, modules, made, blocks);
        if (frame is not null) {
            bytes[frame.Hash] = frame.Encode();
        }
        var node = world.Node;
        var plan = new Plan(node is null ? PlanKind.World : PlanKind.Node, node?.Os ?? PlanOs.Any, node is null ? world.Name : "node", world.Rate, Align(end, StateHash.Line),
            node is null ? Block.None : (uint)blocks.FindIndex(b => b.Key == node.Entry), node?.RunOrdinal ?? Block.None,
            code.ToArray(), blocks.ToArray(), schedule, Seq<Copy>.Empty,
            seats.Select(s => new Seat(s.Name, Keep(s.Type.InputLayout), (uint)block.Locate($"seat_{s.Name}/record").Offset, s.Type is Ty.Array ? (uint)s.Places : 0, s.Record.InputLayout.Hash,
                (uint)block.Locate($"seat_{s.Name}/players").Offset, s.From is null ? Block.None : (uint)answers.FindIndex(a => a.Name == s.From),
                answers.FirstOrDefault(a => a.Name == s.From) is { } door ? (uint)((Ty.Enum)door.Record.Members[door.Record.Find("answer")].Type).Placed.Room : 0)).ToArray(),
            ports.Select(p => new Port(p.Name, Keep(p.Type.InputLayout), (uint)block.Locate($"port_{p.Name}").Offset, (uint)p.Type.InputLayout.Size, $"{p.World}.{p.Export}")).ToArray(),
            world.Exports.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => new PlanExport(e.Name, Keep(e.Type.InputLayout), blocks.First(b => b.Key == e.Instance).Offset + (uint)made[e.Instance].State.Locate(e.Field).Offset, (uint)e.Type.InputLayout.Size)).ToArray(),
            Seq<MigrationEntry>.Empty, presentSize, present, frame is null ? Seq<TargetProgram>.Empty : new[] { new TargetProgram(TargetProgram.SpirV, frame.Hash) },
            new Budget(world.Cpu, 0, world.Gpu, 0,
                5UL * (ulong)(frame?.Passes.Count ?? 0),
                Stacked(), world.Bake, world.Targets.ToArray()) {
                MaxWorlds = node?.Worlds ?? 0, MaxRetiring = node?.Retiring ?? 0, Pools = node?.Pools.ToArray() ?? Seq<NodePool>.Empty,
            }) {
            Asks = asks.Select(a => new Ask(a.Name, Keep(Carried(a.Record, "question")), Keep(Carried(a.Record, "answer")), (uint)block.Locate(AskKey(a.Name)).Offset, (uint)a.Places, RecordStride(a.Record), CarriedAt(a.Record, "question"), CarriedAt(a.Record, "answer"), a.New, a.Key.At, a.Key.Bytes, $"{a.World}.{a.Export}")).ToArray(),
            Answers = answers.Select(Answering).ToArray(),
            Rest = world.Rest,
        };
        Answer Answering(AnswerSymbol a) {
            var (at, rows) = block.Locate($"answer_{a.Name}");
            var (row, m) = ((StructType)((ArrayType)rows).Element, made[a.Instance]);
            var (size, align, offsets) = Measure.Struct(row, LayoutRule.State);
            var ordinal = m.Interface.Exports.Count + m.Interface.Askable.ToList().FindIndex(x => x.Name == a.Function);
            return new Answer(a.Name, Keep(Carried(a.Record, "question")), Keep(Carried(a.Record, "answer")), (uint)blocks.FindIndex(b => b.Key == a.Instance), (uint)ordinal, a.Askers, a.Later, (uint)at, (uint)Measure.Round(size, align), a.Record.Find("answer") >= 0 ? (uint)offsets[^1] : (uint)size);
        }
        var all = new Dictionary<Digest, LayoutDescriptor>(layouts);
        foreach (var (d, l) in predecessors.SelectMany(p => p.Layouts)) {
            all[d] = l;
        }
        // A plan without a predecessor begins every module that has a `begin`.
        IEnumerable<Front.Carrying> Carrying(Plan p) => p.Blocks.Select((b, i) => new Front.Carrying(b.Key, b.Was, all[b.Layout], b.Offset, p == plan && i > 0 ? modules[world.Instances[i - 1].Module].Begin : Block.None, b.Migrate != Block.None));
        if (Front.Derive([], Carrying(plan)).Program is var begins && begins != MigrationProgram.Empty) {
            plan = plan with { Migrations = new[] { new MigrationEntry(Digest.Zero, begins) } };
        }
        List<MigrationEntry> migrations = [.. plan.Migrations, .. world.Instances.Where(i => modules[i.Module].Migrated is not null).Select(i => MigrationEntry.Done(i.Key, modules[i.Module].Migrated!))];
        var dropped = new List<string>();
        foreach (var old in predecessors.Where(p => p.Plan.ArenaDigest != plan.ArenaDigest).DistinctBy(p => p.Plan.ArenaDigest)) {
            if (Replaced(world, modules, blocks, old, diagnostics) || Renamed(world, old, diagnostics)) {
                return null;
            }
            var derived = Front.Derive(Carrying(old.Plan), Carrying(plan), cuts);
            if (derived.Refused is { } refused) {
                Refused(refused, world, modules, old, diagnostics);
                return null;
            }
            migrations.Add(new MigrationEntry(old.Plan.ArenaDigest, derived.Program));
            dropped.AddRange(derived.Dropped.Except(dropped));
        }
        if (diagnostics.Any) {
            return null;
        }
        plan = plan with { Before = predecessors.Count > 0 ? predecessors[0].Plan.Hash : Digest.Zero, Migrations = migrations.OrderBy(m => m.From.ToString(), StringComparer.Ordinal).ToArray() };
        // Nodes declare fixed pools upfront (spec/budget.md §5), so no derived CPU/GPU need is computed.
        plan = node is not null ? plan : plan with { Budget = plan.Budget with { CpuNeed = Budgets.CpuNeed(plan, predecessors.Select(p => p.Plan), d => all[d]), GpuNeed = Budgets.GpuNeed(plan) } };
        plan = predecessors.Select(p => p.Plan).FirstOrDefault(p => Alone(p).Hash == Alone(plan).Hash) ?? plan;
        bytes[plan.Hash] = plan.Encode();
        return new WorldProduct(world.Name, plan, frame, bytes, layouts) {
            Made = made,
            Dropped = dropped, Modules = world.Instances.ToDictionary(i => i.Key, i => i.Module, StringComparer.Ordinal),
            Ticks = () => world.Instances.Where(i => made[i.Key] is { Tick: not Block.None, Interface.Numbers.Count: > 0 }).Select(i => (i.Key, i.Module, Timed(made[i.Key], "tick", X64.Zen2.Core, 1))).ToArray(),
            Longest = Longest,
        };
    }

    /// <summary>Returns a plan without what its predecessors add: the memory beside them and the migrations from them. An unchanged world keeps its plan, so that a node has nothing to switch to.</summary>
    static Plan Alone(Plan plan) => plan with { Before = Digest.Zero, Budget = plan.Budget with { CpuNeed = 0 }, Migrations = plan.Migrations.Where(m => m.From == Digest.Zero || m.Program == MigrationProgram.Empty).ToArray() };

    /// <summary>Returns the first module without a loadable image along PIR external references. Type-only imports are excluded.</summary>
    static string? Native(ModuleProduct m, IReadOnlyDictionary<string, ModuleProduct> modules) =>
        m.Code is null ? m.Name : m.Pir!.Externals.Select(e => e.Library).Distinct().Where(modules.ContainsKey).Select(i => Native(modules[i], modules)).FirstOrDefault(n => n is not null);

    // ---- frame program

    /// <summary>Builds a frame program and presentation copies in instance order, with a null program if no pass draws (<c>spec/plan.md §5</c>).</summary>
    static (FrameProgram? Frame, Seq<Copy> Present, uint Size) Frame(WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, List<Block> blocks) {
        var present = new List<Copy>();
        var passes = new List<FramePass>();
        Seq<float>? clear = null;
        var end = 0u;
        for (var b = 1; b < blocks.Count; b++) {
            var m = made[world.Instances[b - 1].Key];
            // Arena byte offset of a field in this instance or its bound owner.
            uint At(int input, int field) => (input < 0 ? blocks[b].Offset : blocks[b].Inputs[input])
                + (uint)Measure.Struct((input < 0 ? m : modules[((Ty.Owner)m.Interface.Inputs[input].Type).Module]).State.Root, LayoutRule.State).Offsets[field];
            foreach (var pass in m.Passes) {
                var from = Align(end, 16);
                present.AddRange(pass.Fields.Select(f => new Copy(At(f.Input, f.Field), from + (uint)f.Offset, (uint)f.Size)));
                end = pass.Size > 0 ? from + (uint)pass.Size : end;
                if (clear is null && pass.Clear is { } colour) {
                    clear = colour;                // Use the first clear color declared; subsequent passes draw over it.
                }
                passes.Add(new FramePass(pass.Vertex, pass.Fragment, pass.Vertices, pass.Instances, pass.Size > 0 ? from : FramePass.Nothing) { Depth = pass.Depth, Blend = pass.Blend });
            }
        }
        // Default to opaque black when no pass specifies a clear color.
        var frame = passes.Count == 0 ? null : new FrameProgram(clear ?? new float[] { 0, 0, 0, 1 }, passes.ToArray());
        frame?.Validate(end);
        return (frame, present.ToArray(), end);
    }

    // ---- source locations for migration refusals

    /// <summary>Resolves a rejected layout path (<c>spec/layout.md §5</c>) to its owning module, declaration, syntax item, and prior types.</summary>
    static (ModuleSymbol Module, Syntax Holder, Syntax? Item, LType? Held, LType? Was)? Declared(string[] path, ModuleSymbol module, IReadOnlyDictionary<string, ModuleProduct> modules, StructType running) {
        static string? Key(Syntax item) => Checker.NameOf(item, item.Kind == SyntaxKind.Retired ? 1 : 0);
        if (module.Syntax.Child(SyntaxKind.State) is not { } holder) {
            return null;
        }
        LType? was = running;
        Ty? type = null;
        for (var i = 1; ; i++) {
            var item = holder.Nodes.Where(n => n.Kind is SyntaxKind.Field or SyntaxKind.Member or SyntaxKind.EnumValue or SyntaxKind.Retired && Key(n) == path[i]).Select(n => (Syntax?)n).FirstOrDefault();
            // Match predecessor fields under any name listed in a `from` lineage clause.
            string[] names = [path[i], .. item?.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? []];
            var held = was;
            was = was switch { StructType st => st.Fields.FirstOrDefault(f => names.Contains(f.Key))?.Type, EnumType e => e.Values.FirstOrDefault(v => names.Contains(v.Key))?.Of, _ => null };
            if (i == path.Length - 1) {
                return (module, holder, item, held, was);
            }
            while (was is ArrayType or PoolType or EnumType { Optional: true }) {
                was = was switch { ArrayType a => a.Element, PoolType p => p.Element, _ => ((EnumType)was).Values[1].Of };
            }
            type = type is null ? module.Fields.FirstOrDefault(f => f.Variable.Name == path[i])?.Variable.Type : type is Ty.Enum { } e2 ? e2.Find(path[i])?.Of : ((Ty.Record)type).Members.FirstOrDefault(m => m.Name == path[i])?.Type;
            while (type is Ty.Array or Ty.Population or Ty.Enum { Optional: true }) {
                type = type switch { Ty.Array b => b.Element, Ty.Population p => p.Element, _ => ((Ty.Enum)type).Some.Of };
            }
            var (name, home) = type switch { Ty.Record r => (r.Name, r.Home), Ty.Enum e => (e.Name, e.Home), _ => ("", null) };
            if (home is null || (home.Length == 0 ? module : modules.GetValueOrDefault(home)?.Symbol) is not { } next || !next.Declarations.TryGetValue(name, out holder)) {
                return null;
            }
            module = next;
        }
    }

    /// <summary>Builds the edit for an enum variant payload transition (<c>spec/layout.md §7</c>): default value, <c>from</c> clause, or empty-parentheses marker.</summary>
    static Edit Holds(Syntax name, string key) {
        if (key == "=" && name.Nodes[0] is var type) {
            return new Edit(Span.At(type.Span.End), $" = {(type.Text is [>= 'A' and <= 'Z', ..] ? $"{type.Text}()" : "0")}", Trust: Trust.Placeholder);
        }
        if (name.Child(SyntaxKind.Lineage) is not { } lineage) {
            return new Edit(Span.At(name.Span.End), $" from {key}");
        }
        if (lineage.All(SyntaxKind.Name).Where(n => n.Text == key.TrimEnd('(', ')')).Select(n => (Syntax?)n).FirstOrDefault() is not { } there) {
            return new Edit(Span.At(lineage.Span.End), $", {key}");
        }
        return key.EndsWith(')') ? new Edit(Span.At(there.Span.End), "()") : new Edit(new Span(there.Span.End, there.Span.End + name.Tree.Source.Text.AsSpan(there.Span.End).IndexOf(')') + 1), "");
    }

    /// <summary>Appends an earlier name to an item's <c>from</c> lineage clause.</summary>
    static Edit Earlier(Syntax item, string name) => item.Child(SyntaxKind.Lineage) is { } lineage ? new(Span.At(lineage.Span.End), $", {name}") : new(Span.At(item.Span.End), $" from {name}");

    static IEnumerable<Syntax> Names(Syntax s) => s.Kind == SyntaxKind.Name ? [s] : s.Nodes.SelectMany(Names);

    static string Free(string name, IEnumerable<string> taken) => Enumerable.Range(2, 1000).Select(n => $"{name}{n}").First(n => !taken.Contains(n));

    /// <summary>Renames the declaration and its recorded local references.</summary>
    static IEnumerable<Edit> Another(ModuleSymbol module, Syntax holder, Syntax item) {
        var (name, at) = (Checker.NameOf(item, 0)!, item.Token(TokenKind.Name)!.Value.Span);
        var of = holder.Kind == SyntaxKind.State ? "state" : holder.TextOf(holder.Declared!.Value);
        var fresh = Free(name, holder.Nodes.SelectMany(n => n.Kind == item.Kind || n.Kind == SyntaxKind.Retired ? Names(n).Select(x => x.Text).Append(Checker.NameOf(n, 0)!) : []));
        return module.References.Where(r => r.Module.Length == 0 && r.Name == of && r.Member == name).Select(r => r.At).Prepend(at).Distinct().Select(a => new Edit(a, fresh));
    }

    /// <summary>Reports a layout migration error (<c>spec/layout.md §7</c>) at the offending declaration without modifying the running plan.</summary>
    static void Refused(Refusal r, WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct old, Diagnostics diagnostics) {
        var path = r.Path?.Split('/') ?? [];
        var instance = world.Instances.FirstOrDefault(i => path.Length > 0 && i.Key == path[0]);
        if (instance is null || modules[instance.Module].Symbol is not { } symbol) {
            diagnostics.Add(r.Code, world.Source, world.Syntax.Span, r.Text);
            return;
        }
        if (path.Length == 1 && r.Key is { } earlier) {
            var node = WorldSymbol.Placed(world.Syntax).First(i => Checker.NameOf(i, 0) == instance.Key);
            if (WorldSymbol.Placed(world.Syntax).Where(i => Checker.NameOf(i, 0) == earlier).Select(i => (Syntax?)i).FirstOrDefault() is { } late) {
                // Update references to the renamed instance key as well.
                var asks = WorldSymbol.Placed(world.Syntax).SelectMany(i => i.Nodes).Where(n => n.Kind != SyntaxKind.Lineage).SelectMany(Names).Where(n => n.Text == earlier).Select(n => n.Span);
                diagnostics.Add(r.Code, world.Source, late.Token(TokenKind.Name, 0)!.Value.Span, r.Text, [Earlier(node, earlier), .. asks.Prepend(late.Token(TokenKind.Name, 0)!.Value.Span).Distinct().Select(a => new Edit(a, Free(earlier, world.Instances.Select(i => i.Key))))]);
                return;
            }
            diagnostics.Add(r.Code, world.Source, instance.Span, r.Text, new Edit(Span.At(node.Span.End), instance.Was.Count == 0 ? $" from {earlier}" : $", {earlier}"));
            return;
        }
        if (r.Key == Scripts.Stops && symbol.Syntax.All(SyntaxKind.Script).Where(s => Checker.NameOf(s, 1) == path[1]).Select(s => (Syntax?)s).FirstOrDefault() is { } script) {
            var stop = $"{path[1]}.stop()";
            diagnostics.Add(r.Code, symbol.Source, script.Declared!.Value.Span, r.Text, symbol.Syntax.Child(SyntaxKind.Migrate)?.Child(SyntaxKind.Block) is { } migrate
                ? new Edit(Span.At(migrate.Span.Start + 1), $" {stop}", Trust: Trust.Placeholder) : new Edit(Span.At(script.Span.End), $"\n\nmigrate {{ {stop} }}", Trust: Trust.Placeholder));
            return;
        }
        if (r.Key == Scripts.Stops && symbol.Fields.FirstOrDefault(f => f.Variable.Name == path[1]) is { } holder) {
            diagnostics.Add(r.Code, symbol.Source, holder.Name, r.Text, Checker.SuggestMigration(symbol, old.Layout(old.Plan.Blocks.First(b => b.Key == instance.Key || instance.Was.Contains(b.Key)).Layout)));
            return;
        }
        var running = old.Layout(old.Plan.Blocks.First(b => b.Key == instance.Key || instance.Was.Contains(b.Key)).Layout);
        if (path.Length < 2 || Declared(path, symbol, modules, running.Root) is not { } at) {
            var gone = r.Key ?? path[^1];
            diagnostics.Add(r.Code, symbol.Source, symbol.Syntax.Span, r.Text, symbol.Syntax.Child(SyntaxKind.State) is { } state
                ? new Edit(Span.At(state.Span.End - 1), $"  retired {gone}\n") : new Edit(Span.At(symbol.Syntax.Token(TokenKind.Name, 1)!.Value.End), $"\nstate {{ retired {gone} }}"));
            return;
        }
        if (r.Code == "LAY08") {
            if (at.Item is { Kind: SyntaxKind.EnumValue } item && at.Holder.Token(TokenKind.Name) is { } word && at.Holder.TextOf(word) != "flags" && r.Key is { } said) {
                diagnostics.Add(r.Code, at.Module.Source, item.Token(TokenKind.Name)!.Value.Span, r.Text, said.EndsWith('!') ? [Earlier(item, said[..^1] + "()"), .. Another(at.Module, at.Holder, item)] : [Holds(item, said)]);
                return;
            }
            if (at.Item is { Kind: SyntaxKind.EnumValue or SyntaxKind.Retired } value && r.Key is not null) {
                var number = value.Nodes[0].Span;
                diagnostics.Add(r.Code, at.Module.Source, number, r.Text, new Edit(number, r.Key!, Trust: Trust.Placeholder));
                return;
            }
            var field = symbol.Fields.First(f => f.Variable.Name == path[1]);
            var (before, now) = (path.Length == 2 ? at.Was : null, field.Variable.Type.ToLayout());
            var narrower = (before, now) is (ScalarType a, ScalarType b) && a.Kind == b.Kind || (before, now) is (VecType c, VecType d) && (c.Element, c.Count) == (d.Element, d.Count);
            diagnostics.Add(r.Code, symbol.Source, field.Type, !narrower ? r.Text : new Message($"Range of `{path[1]}` changed from `{before}` to `{now}`") {
                Note = "Earlier saves can hold a value outside the new range.",
                Help = $"Write `migrate {{ {Checker.Carries(field, running).Single()} }}` to clamp out-of-range values to the nearest bound.",
            }, Checker.SuggestMigration(symbol, running));
            return;
        }
        if (at.Item is { } first && r.Key is { } lost && at.Holder.Nodes.Where(x => x.Kind == first.Kind && x != first && Checker.NameOf(x, 0) == lost).Select(x => (Syntax?)x).FirstOrDefault() is { } taken) {
            diagnostics.Add(r.Code, at.Module.Source, taken.Token(TokenKind.Name)!.Value.Span, r.Text, [Earlier(first, lost), .. Another(at.Module, at.Holder, taken)]);
            return;
        }
        if (at.Held is EnumType { Set: false } had) {
            // Use the named variant or the sole new one as a fix. Otherwise suggest the first variant.
            static IEnumerable<string> Before(Syntax v) => v.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? [];
            var names = at.Holder.All(SyntaxKind.EnumValue).ToList();
            var fresh = names.Where(v => !had.Values.Any(o => o.Key == Checker.NameOf(v, 0) || Before(v).Contains(o.Key))).ToList();
            var heir = at.Item ?? (fresh.Count == 1 ? fresh[0] : names[0]);
            diagnostics.Add(r.Code, at.Module.Source, heir.Token(TokenKind.Name)!.Value.Span, r.Text,
                new Edit(Span.At(heir.Span.End), $"{(Before(heir).Any() ? "," : " from")} {r.Key}", Trust: at.Item is null && fresh.Count != 1 ? Trust.Suggestion : Trust.Fix));
            return;
        }
        // Retire removed names, or restore a dropped `from` lineage entry.
        var name = r.Key ?? path[^1];
        if (at.Item is { } kept && (kept.Kind != SyntaxKind.Retired || at.Held is EnumType)) {
            var lineage = kept.Child(SyntaxKind.Lineage);
            diagnostics.Add(r.Code, at.Module.Source, kept.Token(TokenKind.Name, kept.Kind == SyntaxKind.Retired ? 1 : 0)!.Value.Span, r.Text, new Edit(Span.At(kept.Span.End), lineage is null ? $" from {name}" : $", {name}"));
            return;
        }
        var (text, place) = ((Message)r.Text, at.Holder.Kind == SyntaxKind.State ? at.Holder.Token(TokenKind.Name)!.Value.Span : at.Holder.Declared!.Value.Span);
        if (at.Held is StructType own && own.Fields.FirstOrDefault(f => f.Key == name || f.Was.Contains(name)) is { } removed) {
            var current = at.Holder.Kind == SyntaxKind.State ? at.Module.State!.Root : (StructType)at.Module.Structs[at.Holder.TextOf(at.Holder.Declared!.Value)].ToLayout();
            var added = current.Fields.Where(f => f.Type == removed.Type && !own.Fields.Any(o => o.Key == f.Key || f.Was.Contains(o.Key))).ToList();
            if (removed.Key != name) {
                text = new($"`{name}`, the earlier name of `{removed.Key}`, is not retired") { Note = $"A save from before the rename holds the field as `{name}`.", Help = $"Write `retired {name}` as well." };
            } else if (added.Count != 1) {
                text = new($"Field `{name}` was removed but not retired") { Note = "Earlier saves hold its value. Retiring the field discards it.", Help = $"Write `retired {name}`, or add `from {name}` to the field that replaces it." };
            } else {
                var heir = at.Holder.Nodes.First(n => n.Kind is SyntaxKind.Field or SyntaxKind.Member && Checker.NameOf(n, 0) == added[0].Key);
                diagnostics.Add(r.Code, at.Module.Source, heir.Token(TokenKind.Name)!.Value.Span, new($"Field `{added[0].Key}` is new while `{name}` was removed") {
                    Note = $"Earlier saves hold `{name}`, which has the same type.",
                    Help = $"Add `from {name}` if this is a rename; otherwise write `retired {name}`, which discards the value.",
                }, Earlier(heir, name));
                return;
            }
        }
        var numbered = at.Held is EnumType held && held.Values.Concat(held.Retired).FirstOrDefault(v => v.Key == name) is { } former ? $" = {former.Number}" : "";
        diagnostics.Add(r.Code, at.Module.Source, place, text,
            new Edit(Span.At(at.Holder.Span.End - 1), $"  retired {name}{numbered}\n"));
    }

    /// <summary>Flags possible renames of an exported function that would lose the numbers of the worlds that ask for it, and an answer on its way.</summary>
    static bool Renamed(WorldSymbol world, WorldProduct old, Diagnostics diagnostics) {
        var fresh = world.Answers.Where(a => !old.Plan.Answers.Any(o => o.Key == a.Name || a.Was.Contains(o.Key))).ToList();
        var gone = old.Plan.Answers.Where(o => !world.Answers.Any(a => o.Key == a.Name || a.Was.Contains(o.Key))).ToList();
        foreach (var (now, was) in fresh.Zip(gone)) {
            var node = world.Syntax.All(SyntaxKind.Export).First(e => Checker.NameOf(e, 1) == now.Name);
            diagnostics.Add("LAY07", world.Source, now.Span, new($"Export `{now.Name}` is new while `{was.Key}` was removed") { Note = $"The askers of `{was.Key}` would lose their numbers and an answer on its way.", Help = $"Add `from {was.Key}` if this is a rename. Otherwise save once without `{was.Key}` first." },
                new Edit(Span.At(node.Span.End), now.Was.Count == 0 ? $" from {was.Key}" : $", {was.Key}", Trust: gone.Count > 1 ? Trust.Suggestion : Trust.Fix));
        }
        return fresh.Count > 0 && gone.Count > 0;
    }

    /// <summary>Flags possible instance renames that would lose state. Matches a known module name, or a nonempty matching layout if the old module disappeared.</summary>
    static bool Replaced(WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, List<Block> blocks, WorldProduct old, Diagnostics diagnostics) {
        bool Same(Block was, Block now) => now.Key == was.Key || now.Was.Contains(was.Key);
        var gone = old.Plan.Blocks.Skip(1).Where(o => !blocks.Any(b => Same(o, b))).ToList();
        var found = false;
        foreach (var (instance, block) in world.Instances.Zip(blocks.Skip(1)).Where(x => !old.Plan.Blocks.Any(o => Same(o, x.Second)))) {
            var could = gone.Where(o => old.Modules.GetValueOrDefault(o.Key) is { } module && (module == instance.Module || !modules.ContainsKey(module) && o.Layout == block.Layout && o.Size > 0)).ToList();
            if (could.Count == 0) {
                continue;
            }
            var node = WorldSymbol.Placed(world.Syntax).First(i => Checker.NameOf(i, 0) == instance.Key);
            diagnostics.Add("LAY07", world.Source, instance.Span, new($"Instance `{instance.Key}` is new while `{could[0].Key}` was removed") { Note = $"Removing `{could[0].Key}` discards its saved state.", Help = $"Add `from {could[0].Key}` if this is a rename; otherwise save once without `{could[0].Key}` first." }, new Edit(Span.At(node.Span.End), instance.Was.Count == 0 ? $" from {could[0].Key}" : $", {could[0].Key}", Trust: could.Count > 1 ? Trust.Suggestion : Trust.Fix));
            gone.Remove(could[0]);
            found = true;
        }
        return found;
    }
}
