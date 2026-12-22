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

/// <summary>An instance of a module, as a world or a node declares it.</summary>
/// <param name="Numbers">What it gives each number of its module, or null where it says nothing.</param>
sealed record Instance(string Key, string Module, Syntax Syntax, Seq<Seq<UInt128>?> Numbers) {
    public Span Span => Syntax.Token(TokenKind.Name)!.Value.Span;
    public Seq<string> Was => Syntax.Child(SyntaxKind.Lineage) is { } l ? l.All(SyntaxKind.Name).Select(n => n.Text).ToArray() : Seq<string>.Empty;

    /// <summary>Returns the instances of a world or a node, whose entry is the first.</summary>
    public static IEnumerable<Instance> Of(Syntax world) => world.All(SyntaxKind.NodeEntry).SelectMany(e => e.All(SyntaxKind.Instance)).Concat(world.All(SyntaxKind.Instance))
        .Select(i => new Instance(Checker.NameOf(i, 0) ?? "", Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1) ?? "", i, Seq<Seq<UInt128>?>.Empty));

    /// <summary>Works out the numbers, for which a world needs the checker of expressions.</summary>
    /// <param name="rate">How often the world ticks, which a module with scripts is given by itself.</param>
    public Instance Counted(IReadOnlyDictionary<string, ModuleInterface> modules, uint rate, Diagnostics d) {
        if (!modules.TryGetValue(Module, out var face) || face.Numbers.Count == 0) return this;
        var given = (Syntax.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument) ?? []).Where(a => a.Token(TokenKind.Assign) is not null).DistinctBy(a => Checker.NameOf(a, 0)).ToList();
        return this with { Numbers = face.Numbers.Select(n => n.Name == ScriptSymbol.Rate ? new UInt128[] { rate }
            : given.FindIndex(a => Checker.NameOf(a, 0) == n.Name) is >= 0 and var at ? Checker.NumberOf(given[at].Nodes[^1], n.Type, n.Name, modules, d) : null).ToArray() };
    }
}

/// <summary>What a world or a node is checked against: the interfaces of the modules, null for one with mistakes, and the worlds and nodes of the program.</summary>
sealed class Surroundings(IReadOnlyDictionary<string, ModuleInterface?> faces, IEnumerable<Syntax> worlds) {
    readonly Lazy<byte[]> known = new(() => Front.Known(faces));
    readonly Dictionary<string, ModuleInterface> whole = faces.Where(m => m.Value is not null).ToDictionary(m => m.Key, m => m.Value!, StringComparer.Ordinal);

    /// <summary>Checks a world or a node, and tells what is wrong with it.</summary>
    public Declared Check(Syntax world, Diagnostics d) {
        var read = new Front.Declaration(world, known.Value, worlds);
        read.Tell(d);
        return new(read, [.. Instance.Of(world).Select(i => i.Counted(whole, read.Rate, d))]);
    }
}

/// <summary>A world or a node that was checked.</summary>
sealed record Declared(Front.Declaration Read, Instance[] Instances) {
    /// <summary>Composes the plan (<c>spec/plan.md</c>) by <c>src/compiler/composer.puck</c>, or returns null and tells what is wrong.</summary>
    /// <param name="made">What was made of the module of each instance, with the numbers that it gives.</param>
    /// <param name="before">The running plan, whose state the new one takes over.</param>
    /// <param name="cuts">Whether arrays may lose places and values be held in a narrower range, as only an author's own run may.</param>
    public WorldProduct? Compose(string name, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, WorldProduct? before, bool cuts, Diagnostics d) {
        var all = Read.Composed(Orders.Of(Instances, modules, made, before, cuts));
        if (all.Refused is { } no) {
            Unfit.Tell(no, Read.World, Instances, modules, before!, d);
            return null;
        }
        if (all.Stop != 0) {
            Read.Tell(d);
            return d.Any ? null : throw new InvalidOperationException($"`{name}` was not composed: {Front.Stops[all.Stop]}");
        }
        var plan = Plan.Decode(all.Plan);
        var bytes = new Dictionary<Digest, byte[]>(made.Values.SelectMany(m => m.Bytes).DistinctBy(b => b.Key)) { [plan.Hash] = all.Plan };
        foreach (var (hash, text) in all.Layouts) bytes[hash] = text;
        if (!plan.FrameProgram.IsZero) bytes[plan.FrameProgram] = all.Frame;
        var product = new WorldProduct(name, plan, plan.FrameProgram.IsZero ? null : FrameProgram.Decode(all.Frame), bytes, all.Layouts.ToDictionary(l => l.Key, l => LayoutDescriptor.Decode(l.Value))) {
            Made = made, Dropped = all.Dropped, Modules = Instances.ToDictionary(i => i.Key, i => i.Module, StringComparer.Ordinal),
        };
        plan.CheckLayouts(product.Layout);
        var times = new TickTimes(plan, modules, made);
        return product with {
            Ticks = () => [.. Instances.Where(i => made[i.Key] is { Tick: not Block.None, Interface.Numbers.Count: > 0 }).Select(i => (i.Key, i.Module, times.Of(made[i.Key], "tick", X64.Zen2.Core, 1)))],
            Longest = times.Longest,
        };
    }
}

/// <summary>Estimates how long the functions of a world take at most (<c>spec/budget.md §2</c>), and asks once for each function, kind and number of cores.</summary>
sealed class TickTimes(Plan plan, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made) {
    readonly Dictionary<(ModuleProduct, string, X64.Core, int), ulong> times = [];

    /// <summary>Returns the longest time of a function in picoseconds, or <c>ulong.MaxValue</c> where nobody knows how often a loop or a recursion in it goes on.</summary>
    public ulong Of(ModuleProduct m, string function, X64.Core core, int cores) {
        if (times.TryGetValue((m, function, core, cores), out var known)) return known;
        // Each function has estimators of its own, which say whether it has a limit.
        var costs = new Dictionary<ModuleProduct, Cost>(ReferenceEqualityComparer.Instance);
        Cost Costs(ModuleProduct m) => costs.TryGetValue(m, out var cost) ? cost : costs[m] = new(m.Machine!, core) { Cores = cores, Others = e => Called(e) is { } x ? Costs(x) : null };
        var time = Costs(m).Time(function, true);
        return times[(m, function, core, cores)] = Costs(m).IsEndless ? ulong.MaxValue : time;
    }

    // A declared interface stands for the one implementer that has an instance.
    ModuleProduct? Called(Pir.External e) => modules.Values.FirstOrDefault(m => (m.Name == e.Library || m.Implements == e.Library) && (m.Implements is null || made.Values.Any(i => i.Name == m.Name)));

    /// <summary>Returns the longest time of a whole tick, which decides a question of every world that can ask.</summary>
    public ulong Longest(X64.Core core, int cores) {
        var ticks = made.Values.Where(m => m.Tick != Block.None).Aggregate(0UL, (sum, m) => X64.Pipeline.Saturated(sum, Of(m, "tick", core, cores)));
        return plan.Answers.Aggregate(ticks, (sum, a) => made[plan.Blocks[(int)a.Block].Key] is var m && Of(m, m.Interface.Askable.ElementAt((int)a.Ordinal - m.Interface.Exports.Count).Name + FunctionSymbol.Asked, core, cores) is var one
            ? X64.Pipeline.Saturated(sum, (ulong)UInt128.Min((UInt128)one * (a.Later ? 1 + a.Askers : a.Askers), ulong.MaxValue)) : sum);
    }
}
