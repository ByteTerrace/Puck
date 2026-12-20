using Puck.Formats;

namespace Puck.Compiler;

/// <summary>A composed world: its plan, the bytes of what the composer itself made, and the layouts the plan names.</summary>
public sealed record WorldProduct(string World, Plan Plan, FrameProgram? Frame, IReadOnlyDictionary<Digest, byte[]> Bytes, IReadOnlyDictionary<Digest, LayoutDescriptor> Layouts) {
    /// <summary>What a migration from each predecessor drops, for the switch's report (spec/layout.md §7).</summary>
    public IReadOnlyList<string> Dropped { get; init; } = [];
    /// <summary>The module of each instance by its key, where that is known: a plan names images and no modules.</summary>
    public IReadOnlyDictionary<string, string> Modules { get; init; } = new Dictionary<string, string>();
    /// <summary>The time of a tick, in picoseconds, of each instance whose module asks for numbers: it is another for other numbers.</summary>
    public IReadOnlyList<(string Key, string Module, ulong Time)> Ticks { get; init; } = [];
    /// <summary>The time that a tick usually takes, in picoseconds. The plan says the longest.</summary>
    public Func<ulong> Usual { get; init; } = () => 0;
    public LayoutDescriptor Layout(Digest hash) => Layouts.TryGetValue(hash, out var d) ? d : throw new KeyNotFoundException($"the plan of '{World}' names no layout {hash}");
}

/// <summary>
/// The composer (spec/plan.md): a world and the products it instances to one plan. It reads interfaces, layouts and
/// costs, derives each predecessor's migration, proves the memory budget, and refuses before anything is published.
/// </summary>
public static class Composer {
    /// <summary>
    /// Composes a world, or reports why not. <paramref name="predecessors"/> are the plans it may be switched from; the
    /// running one is enough.
    /// </summary>
    /// <param name="made">The module as each instance has it, by its key, with the numbers that the world gives it.</param>
    /// <param name="cuts">Whether a switch cuts what is smaller now, as where authors play their own world.</param>
    public static WorldProduct? Compose(WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, IReadOnlyList<WorldProduct> predecessors, Diagnostics diagnostics, bool cuts = false) {
        var composed = Make(world, modules, made, predecessors, diagnostics, cuts);
        if (composed is null) return null;
        var plan = composed.Plan;
        plan.Validate();
        plan.CheckLayouts(composed.Layout);
        try {
            if (world.Node is null) {
                Budgets.CheckCpu(world.Name, plan, predecessors.Select(p => p.Plan), d => predecessors.Prepend(composed).First(p => p.Layouts.ContainsKey(d)).Layout(d));
                Budgets.CheckGpu(world.Name, plan);
            }
        } catch (Refusal r) when (r.Code is "BUD01" or "BUD02") {
            var (what, need) = r.Code == "BUD01" ? ("cpu", plan.Budget.CpuNeed) : ("gpu", plan.Budget.GpuNeed);
            var item = world.Syntax.Child(SyntaxKind.Budget)!.Value.All(SyntaxKind.BudgetItem).First(b => Checker.NameOf(b, 0) == what);
            diagnostics.Add(r.Code, world.Source, item.Span, r.Text, new Edit(item.Span, $"{what} {(need + 1023) / 1024} KiB"));
            return null;
        }
        Binding.Check(plan, d => modules.Values.Concat(made.Values).First(m => m.Image == d).Code!);
        return composed;
    }

    static uint Align(uint x, uint a) => (x + a - 1) / a * a;

    /// <summary>The world block (spec/layout.md §6): the seats, then the ports, each sorted by key.</summary>
    static (LayoutDescriptor Layout, List<SeatSymbol> Seats, List<PortSymbol> Ports) WorldBlock(WorldSymbol w) {
        var seats = w.Seats.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        var ports = w.Ports.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var fields = seats.Select(s => new Field($"seat_{s.Name}", s.Name, s.Type.ToLayout(), Seq<string>.Empty))
            .Concat(ports.Select(p => new Field($"port_{p.Name}", p.Name, new StructType(
                new Field("sender", new ArrayType(LType.Of(Kind.U8), 32)), new Field("sender_tick", LType.Of(Kind.U64)), new Field("record", p.Type.ToLayout())), Seq<string>.Empty)));
        return (new LayoutDescriptor(LayoutRule.State, new StructType(fields.ToArray())), seats, ports);
    }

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
        var (block, seats, ports) = WorldBlock(world);
        var blocks = new List<Block> {
            new("_world", Seq<string>.Empty, Keep(block), 0, (uint)block.Size, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
        };
        if (world.Node is { } owner && world.Instances.FirstOrDefault(i => i.Key == owner.Entry) is { } entry
            && modules[entry.Module].State.Root.Fields.FirstOrDefault(f => f.Key == "worlds")?.Type is ArrayType table && table.Count != owner.Worlds) {
            // The plan's limit and the table it admits worlds to are one number, said where each is read.
            var limit = world.Syntax.All(SyntaxKind.Limit).First(l => Checker.NameOf(l, 0) == "worlds").Token(TokenKind.Number)!.Value;
            diagnostics.Add("W011", world.Source, limit.Span, $"'worlds' is {owner.Worlds}, and the world table in {entry.Module}'s state holds {table.Count}; make them one number", new Edit(limit.Span, $"{table.Count}"));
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
                diagnostics.Add("W013", world.Source, i.Span, root is null
                    ? $"'{raw}' is raw; worlds have no bare addresses, use views instead"
                    : $"'{raw}' is raw; name it in the takes list of '{root.Name}' or use views");
                return null;
            }
            if (Native(modules[i.Module], modules) is { } native) {
                var placed = WorldSymbol.Placed(world.Syntax).First(n => Checker.NameOf(n, 0) == i.Key);
                diagnostics.Add("W008", world.Source, i.Span, $"'{native}' imports from the OS, which only a program does; {(world.Node is null ? "a world's modules reach it through the node" : "a node finds each function with host.sym")}", new Edit(placed.Span, ""));
                return null;
            }
            if (world.Node is not null && modules[i.Module].Passes.Count > 0) {
                var placed = WorldSymbol.Placed(world.Syntax).First(n => Checker.NameOf(n, 0) == i.Key);
                diagnostics.Add("W010", world.Source, i.Span, $"'{i.Module}' has a pass, which only a world's frame draws; instance it in a world", new Edit(placed.Span, "", Trust: Trust.Placeholder));
                return null;
            }
        }
        // An import of a declared interface binds to the one implementation the plan instances (spec/plan.md §1), never to
        // whichever implementer the session compiled first; a plain module import binds to that module.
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
                    ? $"'{importer.Name}' imports the interface {name}, and this {what} instances none of its implementations ({string.Join(", ", implementers.Select(x => x.Name))}); instance the one for its platform"
                    : $"this {what} instances {string.Join(" and ", here.Select(x => x.Name))}, two implementations of {name}, so '{importer.Name}' would bind to either; instance one",
                    here.Count == 0 ? new Edit(Span.At(brace?.End ?? world.Syntax.Span.End), $"\n  {implementers[0].Name}()", Trust: implementers.Count > 1 ? Trust.Suggestion : Trust.Fix)
                        : new Edit(world.Instances.First(i => i.Module == here[1].Name).Span, "", Trust: Trust.Placeholder));
            }
            return here.Count > 0 ? here[0] : implementers[0];
        }
        // A tick's time and the stack go through what is called, as this plan binds it (spec/budget.md §2).
        ModuleProduct? Bound(ModuleProduct m, Pir.External e) => modules.Values.FirstOrDefault(x => x.Name == e.Library || x.Implements == e.Library) is { } x ? Target(m, x.Interface.BindingHash) : null;
        var timed = new Dictionary<ModuleProduct, Cost>(ReferenceEqualityComparer.Instance);
        Cost Timed(ModuleProduct m) => timed.TryGetValue(m, out var cost) ? cost : timed[m] = new(m.Machine!) { Others = e => Bound(m, e) is { } x ? Timed(x) : null };
        ulong Ticking(bool longest) => world.Instances.Aggregate(0UL, (sum, i) => made[i.Key] is { Tick: not Block.None } m ? X64.Zen2.Saturated(sum, Timed(m).Time("tick", longest)) : sum);
        var stacks = new Dictionary<X64.PlacedFunction, ulong>(ReferenceEqualityComparer.Instance);
        ulong Stack(ModuleProduct m, X64.PlacedFunction f) => stacks.TryGetValue(f, out var known) ? known
            : stacks[f] = f.Outside.Select(o => o.Value + (Bound(m, o.Key) is { } x ? Stack(x, x.Machine!.Function(o.Key.Symbol)) : X64.Linker.ForeignStack)).Append(f.Stack).Max();
        // One mapped binding for each image bound one way: what an image imports comes before it.
        var entered = new Dictionary<ModuleProduct, uint>(ReferenceEqualityComparer.Instance);
        uint Entry(ModuleProduct m) {
            if (entered.TryGetValue(m, out var known)) {
                return known;
            }
            var slots = m.Code!.Imports.Select(i => i.Kind == ImportKind.DataCell ? CodeSlot.DataCell : i.Kind == ImportKind.Platform ? CodeSlot.PlatformThunk
                : new CodeSlot(Entry(Target(m, i.Interface)), i.Ordinal)).ToArray();
            var entry = new CodeEntry(m.Image, slots);
            var at = code.IndexOf(entry);
            if (at < 0) {
                code.Add(entry);
                at = code.Count - 1;
            }
            return entered[m] = (uint)at;
        }
        uint Input(string source) => blocks.Skip(1).FirstOrDefault(b => b.Key == source) is { } owner ? owner.Offset : seats.FindIndex(s => s.Name == source) is >= 0 and var i ? (uint)block.Locate($"seat_{seats[i].Name}").Offset
            : (uint)block.Locate($"port_{source}/record").Offset;  // a sampled read points at the record (spec/plan.md §3)
        var end = Math.Max((uint)block.Size, 1);  // an instance never shares the world block's offset, even when that block is empty
        foreach (var i in world.Instances) {
            var m = made[i.Key];
            foreach (var (hash, b) in m.Bytes) {
                bytes[hash] = b;
            }
            var offset = Align(end, 64);
            blocks.Add(new Block(i.Key, i.Was, Keep(m.State), offset, (uint)m.State.Size, Entry(m), m.Tick, m.Migrate, i.Inputs.Select(Input).ToArray(), Seq<uint>.Empty));
            end = offset + (uint)m.State.Size;
        }
        if (world.Node is not null && world.Instances.FirstOrDefault(i => modules[i.Module].Begin != Block.None) is { } begun) {
            diagnostics.Add("W010", world.Source, begun.Span, $"'{begun.Module}' has a begin, which only a world gives; instance it in a world", new Edit(begun.Span, "", Trust: Trust.Placeholder));
            return null;
        }
        if (unbound) {
            return null;
        }
        // The world's block is the order of time (spec/plan.md §4).
        var schedule = Enumerable.Range(1, blocks.Count - 1).Select(i => (uint)i).ToArray();
        var (frame, present, presentSize) = Frame(world, modules, made, blocks);
        if (frame is not null) {
            bytes[frame.Hash] = frame.Encode();
        }
        var node = world.Node;
        var plan = new Plan(node is null ? PlanKind.World : PlanKind.Node, node?.Os ?? PlanOs.Any, node is null ? world.Name : "node", world.Rate, Align(end, StateHash.BlockSize),
            node is null ? Block.None : (uint)blocks.FindIndex(b => b.Key == node.Entry), node?.RunOrdinal ?? Block.None,
            code.ToArray(), blocks.ToArray(), schedule, Seq<Copy>.Empty,
            seats.Select(s => new Seat(s.Name, Keep(s.Type.SeatLayout), (uint)block.Locate($"seat_{s.Name}").Offset)).ToArray(),
            ports.Select(p => new Port(p.Name, PortKind.SampledIn, Keep(p.Type.SeatLayout), (uint)block.Locate($"port_{p.Name}").Offset, 1, (uint)p.Type.SeatLayout.Size, $"{p.World}.{p.Export}")).ToArray(),
            world.Exports.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => new PlanExport(e.Name, ExportKind.Sampled, Keep(e.Type.SeatLayout), (uint)block.Locate($"seat_{e.Seat}").Offset, (uint)e.Type.SeatLayout.Size)).ToArray(),
            Seq<MigrationEntry>.Empty, presentSize, present, frame is null ? Seq<TargetProgram>.Empty : new[] { new TargetProgram(TargetProgram.SpirV, frame.Hash) },
            new Budget(world.Cpu, 0, world.Gpu, 0,
                Ticking(true), 5UL * (ulong)(frame?.Passes.Count ?? 0),
                made.Values.SelectMany(m => m.Machine!.Functions.Select(f => Stack(m, f))).DefaultIfEmpty(0UL).Max(), world.Bake, world.Targets.ToArray()) {
                MaxWorlds = node?.Worlds ?? 0, MaxRetiring = node?.Retiring ?? 0, Pools = node?.Pools.ToArray() ?? Seq<NodePool>.Empty,
            });
        var begins = world.Instances.Select((x, i) => (MigrationOp)new MigrationOp.Begin((uint)i + 1, modules[x.Module].Begin)).Where(b => ((MigrationOp.Begin)b).Ordinal != Block.None).ToArray();
        if (begins.Length > 0) {
            plan = plan with { Migrations = new[] { new MigrationEntry(Digest.Zero, begins) } };
        }
        var all = new Dictionary<Digest, LayoutDescriptor>(layouts);
        foreach (var (d, l) in predecessors.SelectMany(p => p.Layouts)) {
            all[d] = l;
        }
        List<MigrationEntry> migrations = [.. plan.Migrations, .. world.Instances.Where(i => modules[i.Module].Migrated is not null).Select(i => MigrationEntry.Done(i.Key, modules[i.Module].Migrated!))];
        var dropped = new List<string>();
        foreach (var old in predecessors.Where(p => p.Plan.ArenaDigest != plan.ArenaDigest).DistinctBy(p => p.Plan.ArenaDigest)) {
            if (Replaced(world, modules, blocks, old, diagnostics)) {
                return null;
            }
            try {
                var derived = Derive.Program(old.Plan, plan, d => all[d], cuts);
                migrations.Add(new MigrationEntry(old.Plan.ArenaDigest, derived.Program));
                dropped.AddRange(derived.Dropped.Except(dropped));
            } catch (Refusal r) when (r.Code is "LAY07" or "LAY08") {
                Refused(r, world, modules, old, diagnostics);
                return null;
            }
        }
        if (diagnostics.Any) {
            return null;
        }
        plan = plan with { Migrations = migrations.OrderBy(m => m.From.ToString(), StringComparer.Ordinal).ToArray() };
        // A node's memory is its arena and its pools, which it declares whole (spec/budget.md §5): it has no need to derive.
        plan = node is not null ? plan : plan with { Budget = plan.Budget with { CpuNeed = Budgets.CpuNeed(plan, predecessors.Select(p => p.Plan), d => all[d]), GpuNeed = Budgets.GpuNeed(plan) } };
        bytes[plan.Hash] = plan.Encode();
        return new WorldProduct(world.Name, plan, frame, bytes, layouts) {
            Dropped = dropped, Modules = world.Instances.ToDictionary(i => i.Key, i => i.Module, StringComparer.Ordinal),
            Ticks = [.. world.Instances.Where(i => made[i.Key] is { Tick: not Block.None, Interface.Numbers.Count: > 0 }).Select(i => (i.Key, i.Module, Timed(made[i.Key]).Time("tick", true)))],
            Usual = () => Ticking(false),
        };
    }

    /// <summary>The module, among these and those they call, that has no image because it imports from the OS. One whose types or constants alone are used is in no image.</summary>
    static string? Native(ModuleProduct m, IReadOnlyDictionary<string, ModuleProduct> modules) =>
        m.Code is null ? m.Name : m.Pir!.Externals.Select(e => e.Library).Distinct().Where(modules.ContainsKey).Select(i => Native(modules[i], modules)).FirstOrDefault(n => n is not null);

    // ---- the frame

    /// <summary>
    /// One frame program from every instance's pass, in instance order, and the present fields its <c>shown</c> values
    /// name (spec/plan.md §5). A world without a pass has none.
    /// </summary>
    static (FrameProgram? Frame, Seq<Copy> Present, uint Size) Frame(WorldSymbol world, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, List<Block> blocks) {
        var present = new List<Copy>();
        var passes = new List<FramePass>();
        Seq<float>? clear = null;
        var end = 0u;
        for (var b = 1; b < blocks.Count; b++) {
            var m = made[world.Instances[b - 1].Key];
            // A field of the module's own block, or of the one that an input is bound to.
            uint At(int input, int field) => (input < 0 ? blocks[b].Offset : blocks[b].Reads[input])
                + (uint)Measure.Struct((input < 0 ? m : modules[((Ty.Owner)m.Interface.Inputs[input].Type).Module]).State.Root, LayoutRule.State).Offsets[field];
            foreach (var pass in m.Passes) {
                var from = Align(end, 16);
                present.AddRange(pass.Fields.Select(f => new Copy(At(f.Input, f.Field), from + (uint)f.Offset, (uint)f.Size)));
                end = pass.Size > 0 ? from + (uint)pass.Size : end;
                if (clear is null && pass.Clear is { } colour) {
                    clear = colour;                // the first that there is; the others draw over what is there
                }
                passes.Add(new FramePass(pass.Vertex, pass.Fragment, pass.Vertices, pass.Instances, pass.Size > 0 ? from : FramePass.Nothing) { Depth = pass.Depth, Blend = pass.Blend });
            }
        }
        // Where no pass clears, the screen begins black.
        var frame = passes.Count == 0 ? null : new FrameProgram(clear ?? new float[] { 0, 0, 0, 1 }, passes.ToArray());
        frame?.Validate(end);
        return (frame, present.ToArray(), end);
    }

    // ---- refusals, pointed at the source

    /// <summary>
    /// Where a refused path leads (spec/layout.md §5): the declaration that holds its last name, in whichever module has it,
    /// the item of that name there, and what the layout that runs has for the declaration and for the name.
    /// </summary>
    static (ModuleSymbol Module, Syntax Holder, Syntax? Item, LType? Held, LType? Was)? Declared(string[] path, ModuleSymbol module, IReadOnlyDictionary<string, ModuleProduct> modules, StructType running) {
        static string? Key(Syntax item) => Checker.NameOf(item, item.Kind == SyntaxKind.Retired ? 1 : 0);
        if (module.Syntax.Child(SyntaxKind.State) is not { } holder) {
            return null;
        }
        LType? was = running;
        Ty? type = null;
        for (var i = 1; ; i++) {
            var item = holder.Nodes.Where(n => n.Kind is SyntaxKind.Field or SyntaxKind.Member or SyntaxKind.EnumValue or SyntaxKind.Retired && Key(n) == path[i]).Select(n => (Syntax?)n).FirstOrDefault();
            // The running layout may have had the name before a rename.
            string[] names = [path[i], .. item?.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? []];
            var held = was;
            was = was switch { StructType st => st.Fields.FirstOrDefault(f => names.Contains(f.Key))?.Type, EnumType e => e.Values.FirstOrDefault(v => names.Contains(v.Key))?.Of, _ => null };
            if (i == path.Length - 1) {
                return (module, holder, item, held, was);
            }
            while (was is ArrayType or EnumType { Optional: true }) {
                was = was is ArrayType a ? a.Element : ((EnumType)was).Values[1].Of;
            }
            type = type is null ? module.Fields.FirstOrDefault(f => f.Variable.Name == path[i])?.Variable.Type : type is Ty.Enum { } e2 ? e2.Find(path[i])?.Of : ((Ty.Record)type).Members.FirstOrDefault(m => m.Name == path[i])?.Type;
            while (type is Ty.Array or Ty.Enum { Optional: true }) {
                type = type is Ty.Array b ? b.Element : ((Ty.Enum)type).Some.Of;
            }
            var (name, home) = type switch { Ty.Record r => (r.Name, r.Home), Ty.Enum e => (e.Name, e.Home), _ => ("", null) };
            if (home is null || (home.Length == 0 ? module : modules.GetValueOrDefault(home)?.Symbol) is not { } next || !next.Declarations.TryGetValue(name, out holder)) {
                return null;
            }
            module = next;
        }
    }

    /// <summary>
    /// A layout change the deriver refuses (spec/layout.md §7), where it was made: in the module's state, or in the struct or
    /// enum it holds, whichever module declares it. The fix proposes a migration, gives the old type or number back, or
    /// retires the name. The running plan is untouched.
    /// </summary>
    /// <summary>The edit that says what becomes of what a name held (spec/layout.md §7), by what the refusal's key asks for: a beginning, another name, or an earlier name with or without brackets.</summary>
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

    /// <summary>One more earlier name behind what has some or none.</summary>
    static Edit Earlier(Syntax item, string name) => item.Child(SyntaxKind.Lineage) is { } lineage ? new(Span.At(lineage.Span.End), $", {name}") : new(Span.At(item.Span.End), $" from {name}");

    static IEnumerable<Syntax> Names(Syntax s) => s.Kind == SyntaxKind.Name ? [s] : s.Nodes.SelectMany(Names);

    static string Free(string name, IEnumerable<string> taken) => Enumerable.Range(2, 1000).Select(n => $"{name}{n}").First(n => !taken.Contains(n));

    /// <summary>Another name for a field, a member or an enum's name, where it is declared and wherever its module says it.</summary>
    static IEnumerable<Edit> Another(ModuleSymbol module, Syntax holder, Syntax item) {
        var (name, at) = (Checker.NameOf(item, 0)!, item.Token(TokenKind.Name)!.Value.Span);
        var of = holder.Kind == SyntaxKind.State ? "state" : holder.TextOf(holder.Declared!.Value);
        var fresh = Free(name, holder.Nodes.SelectMany(n => n.Kind == item.Kind || n.Kind == SyntaxKind.Retired ? Names(n).Select(x => x.Text).Append(Checker.NameOf(n, 0)!) : []));
        return module.References.Where(r => r.Module.Length == 0 && r.Name == of && r.Member == name).Select(r => r.At).Prepend(at).Distinct().Select(a => new Edit(a, fresh));
    }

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
                // What asks the new one says its new name, too.
                var asks = WorldSymbol.Placed(world.Syntax).SelectMany(i => i.Nodes).Where(n => n.Kind != SyntaxKind.Lineage).SelectMany(Names).Where(n => n.Text == earlier).Select(n => n.Span);
                diagnostics.Add(r.Code, world.Source, late.Token(TokenKind.Name, 0)!.Value.Span, r.Text, [Earlier(node, earlier), .. asks.Prepend(late.Token(TokenKind.Name, 0)!.Value.Span).Distinct().Select(a => new Edit(a, Free(earlier, world.Instances.Select(i => i.Key))))]);
                return;
            }
            diagnostics.Add(r.Code, world.Source, instance.Span, r.Text, new Edit(Span.At(node.Span.End), instance.Was.Count == 0 ? $" from {earlier}" : $", {earlier}"));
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
            if (at.Item is { Kind: SyntaxKind.EnumValue } item && at.Holder.Token(TokenKind.Name) is { } word && at.Holder.TextOf(word) != "set" && r.Key is { } said) {
                diagnostics.Add(r.Code, at.Module.Source, item.Token(TokenKind.Name)!.Value.Span, r.Text, said.EndsWith('!') ? [Earlier(item, said[..^1] + "()"), .. Another(at.Module, at.Holder, item)] : [Holds(item, said)]);
                return;
            }
            if (at.Item is { Kind: SyntaxKind.EnumValue or SyntaxKind.Retired } value && r.Key is not null) {
                var number = value.Nodes[0].Span;
                diagnostics.Add(r.Code, at.Module.Source, number, r.Text, new Edit(number, r.Key!, Trust: Trust.Placeholder));
                return;
            }
            var field = symbol.Fields.First(f => f.Variable.Name == path[1]);
            diagnostics.Add(r.Code, symbol.Source, field.Type, r.Text, Checker.SuggestMigration(symbol, running));
            return;
        }
        if (at.Item is { } first && r.Key is { } lost && at.Holder.Nodes.Where(x => x.Kind == first.Kind && x != first && Checker.NameOf(x, 0) == lost).Select(x => (Syntax?)x).FirstOrDefault() is { } taken) {
            diagnostics.Add(r.Code, at.Module.Source, taken.Token(TokenKind.Name)!.Value.Span, r.Text, [Earlier(first, lost), .. Another(at.Module, at.Holder, taken)]);
            return;
        }
        if (at.Held is EnumType { Set: false } had) {
            // The one new name is most likely the old one's; of several, or of none, the author says which.
            static IEnumerable<string> Before(Syntax v) => v.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? [];
            var names = at.Holder.All(SyntaxKind.EnumValue).ToList();
            var fresh = names.Where(v => !had.Values.Any(o => o.Key == Checker.NameOf(v, 0) || Before(v).Contains(o.Key))).ToList();
            var heir = at.Item ?? (fresh.Count == 1 ? fresh[0] : names[0]);
            diagnostics.Add(r.Code, at.Module.Source, heir.Token(TokenKind.Name)!.Value.Span, r.Text,
                new Edit(Span.At(heir.Span.End), $"{(Before(heir).Any() ? "," : " from")} {r.Key}", Trust: at.Item is null && fresh.Count != 1 ? Trust.Suggestion : Trust.Fix));
            return;
        }
        // A name that vanished is retired; a lineage that was cut is given back.
        var name = r.Key ?? path[^1];
        if (at.Item is { } kept && (kept.Kind != SyntaxKind.Retired || at.Held is EnumType)) {
            var lineage = kept.Child(SyntaxKind.Lineage);
            diagnostics.Add(r.Code, at.Module.Source, kept.Token(TokenKind.Name, kept.Kind == SyntaxKind.Retired ? 1 : 0)!.Value.Span, r.Text, new Edit(Span.At(kept.Span.End), lineage is null ? $" from {name}" : $", {name}"));
            return;
        }
        var numbered = at.Held is EnumType held && held.Values.Concat(held.Retired).FirstOrDefault(v => v.Key == name) is { } former ? $" = {former.Number}" : "";
        diagnostics.Add(r.Code, at.Module.Source, at.Holder.Kind == SyntaxKind.State ? at.Holder.Token(TokenKind.Name)!.Value.Span : at.Holder.Declared!.Value.Span, r.Text,
            new Edit(Span.At(at.Holder.Span.End - 1), $"  retired {name}{numbered}\n"));
    }

    /// <summary>
    /// Refuses an edit that takes one instance out and puts another of its module in: a new name would lose its state unsaid. One whose module is
    /// gone too counts where its state has the same layout, for then the module has a new name.
    /// </summary>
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
            diagnostics.Add("LAY07", world.Source, instance.Span, $"'{instance.Key}' is new and '{could[0].Key}' is gone, with all its state; say 'from {could[0].Key}' where it is the same one renamed. "
                + $"For one that begins anew, save once without '{could[0].Key}' first", new Edit(Span.At(node.Span.End), instance.Was.Count == 0 ? $" from {could[0].Key}" : $", {could[0].Key}", Trust: could.Count > 1 ? Trust.Suggestion : Trust.Fix));
            gone.Remove(could[0]);
            found = true;
        }
        return found;
    }
}
