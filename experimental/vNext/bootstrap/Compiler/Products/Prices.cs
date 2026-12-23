using System.Globalization;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// Estimated times on a core for std CPU exports and world ticks from machine code (spec/budget.md §2); <c>spec/prices.txt</c> holds the Steam Deck's.
/// </summary>
/// <remarks>
/// Compares usual times with the last landing's <c>spec/prices.txt</c> and lists longest-only changes separately.
/// <see cref="Cost"/> models mispredictions on data-dependent branches.
/// </remarks>
public static class Prices {
    /// <summary>Usual and longest estimated times.</summary>
    readonly record struct Price(CallTime Usual, CallTime Longest) {
        const int Width = 18;
        public override string ToString() => $"{Usual}".PadRight(Width) + $"  {Longest}";
        /// <summary>Reads the usual and the longest time. What a `workload` block's cases did may follow them.</summary>
        public static Price Of(string text) => text.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is var all ? new(CallTime.Read(all[0]), CallTime.Read(all[Math.Min(1, all.Length - 1)])) : default;
    }

    const string Head = "# nanoseconds on the Steam Deck: usually, then at the longest\n"
        + "# where nobody knows how often a loop turns: `each` element or `turn` of it, `at 100 each` for such loops in each other, or `no limit known`";
    const string Board = "spec/prices.txt";
    /// <summary>The cores of a Steam Deck, for the second line of a world that has loops for several.</summary>
    const int Several = 4;
    /// <summary>What a function that leaves a type open is priced for.</summary>
    static readonly Kind Plain = Kind.U32;
    /// <summary>Element count used when comparing linear estimates.</summary>
    const int Compared = 100;

    /// <summary>
    /// Baseline measurement results: estimated lines, <c>workload</c> workload statistics, the lines of worlds that cannot be played alone, with the reason, refused blocks, and compile diagnostics.
    /// </summary>
    sealed record Measured(SortedDictionary<string, Price> Now, Dictionary<string, string> Shares, List<(string Line, string Why)> Withdrawn,
        IReadOnlyList<Diagnostic> Refused, IReadOnlyList<Diagnostic> Failed);

    /// <summary>
    /// The lines that can be worked out on <paramref name="core"/>, as <c>puckc prices --keep</c> writes them, and of the others why they cannot. Throws on compile errors or refused
    /// <c>workload</c> blocks.
    /// </summary>
    public static (Dictionary<string, string> Now, Dictionary<string, string> Withdrawn) Lines(string home, X64.Core core) {
        var m = Measure(home, core);
        if (m.Failed.Concat(m.Refused).FirstOrDefault() is { } wrong) throw new InvalidOperationException($"Cannot compute timing baseline: {wrong.Code} {wrong.Message}");
        return (Written(m), m.Withdrawn.ToDictionary(w => w.Line, w => w.Why, StringComparer.Ordinal));
    }

    static Dictionary<string, string> Stored(string home) => Path.Combine(home, Board) is var file && File.Exists(file) ? Lines(File.ReadLines(file)) : new(StringComparer.Ordinal);

    static Dictionary<string, string> Written(Measured m) =>
        m.Now.ToDictionary(p => p.Key, p => $"{p.Value}{(m.Shares.TryGetValue(p.Key, out var s) && s.Length > 0 ? "  " + s : "")}", StringComparer.Ordinal);

    /// <summary>Prints times by name, then changes by descending percentage per group. With <paramref name="keep"/>, replaces the baseline on success.</summary>
    /// <remarks>The timing baseline targets the Steam Deck (<see cref="X64.Zen2.Core"/>).</remarks>
    public static IReadOnlyList<Diagnostic> Say(string home, bool keep, Action<string> say) {
        var measured = Measure(home, X64.Zen2.Core);
        if (measured.Failed.Count > 0) return measured.Failed;
        var (now, shares, withdrawn) = (measured.Now, measured.Shares, measured.Withdrawn);
        var file = Path.Combine(home, Board);
        var stored = Stored(home);
        // A world that cannot be played alone keeps its stored line: it has not gone.
        var kept = Kept(Written(measured), stored, withdrawn.Select(w => w.Line));
        var width = kept.Keys.Max(n => n.Length);
        string Line(string name, object price) => $"{name.PadRight(width)}  {price}{(shares.TryGetValue(name, out var s) && s.Length > 0 && price is Price ? "  " + s : "")}";
        var text = Head + "\n" + string.Concat(kept.Select(p => $"{p.Key.PadRight(width)}  {p.Value}\n"));
        say(text.TrimEnd());
        var carried = withdrawn.Where(w => stored.ContainsKey(w.Line)).Select(w => w.Line).ToHashSet(StringComparer.Ordinal);
        foreach (var (line, why) in withdrawn) say($"withdrawn: {line} ({why}){(carried.Contains(line) ? "; kept stored baseline" : "")}");
        foreach (var line in carried) now[line] = Price.Of(stored[line]);
        var was = stored.ToDictionary(p => p.Key, p => Price.Of(p.Value), StringComparer.Ordinal);
        // A time without a known limit is none to compare with.
        static double Dearer(CallTime now, CallTime was) => now.Kind == CallTime.Kinds.NoLimit || was.Kind == CallTime.Kinds.NoLimit ? 0 : now.For(Compared) / Math.Max(was.For(Compared), 0.1) - 1;
        static string By(double by) => by == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" ({100 * by:+0;-0;0} %)");
        var both = now.Where(p => was.ContainsKey(p.Key)).Select(p => (Name: p.Key, Now: Price.Of($"{p.Value}"), Was: was[p.Key])).ToList();
        var changed = both.Where(p => p.Now.Usual != p.Was.Usual).Select(p => (p.Name, Now: p.Now.Usual, Was: p.Was.Usual, By: Dearer(p.Now.Usual, p.Was.Usual))).OrderByDescending(p => p.By).ToList();
        var longer = both.Where(p => p.Now.Usual == p.Was.Usual && p.Now.Longest != p.Was.Longest).Select(p => (p.Name, Now: p.Now.Longest, Was: p.Was.Longest, By: Dearer(p.Now.Longest, p.Was.Longest))).OrderByDescending(p => p.By).ToList();
        foreach (var (name, time, old, by) in changed) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"{time}, was {old}{By(by)}")));
        foreach (var (name, time, old, by) in longer) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"only at the longest: {time}, was {old}{By(by)}")));
        if (was.Count > 0) foreach (var name in now.Keys.Except(was.Keys)) say(Line(name, $"{now[name]}, new"));
        foreach (var name in was.Keys.Except(now.Keys)) say(Line(name, $"removed, was {was[name]}"));
        var removed = was.Keys.Except(now.Keys).Count();
        say($"{changed.Count(c => c.By > 0)} slower and {changed.Count(c => c.By < 0)} faster (usual) than {Board}; {longer.Count} changed only at longest" +
            $"{(removed > 0 ? $"; {removed} removed" : "")}{(carried.Count > 0 ? $"; {carried.Count} withdrawn, kept from baseline" : "")}");
        if (measured.Refused.Count > 0) return measured.Refused;
        if (keep) Files.Whole(file, Encoding.UTF8.GetBytes(text));
        return [];
    }

    /// <summary>
    /// Implements <c>puckc prices --weave [--upper]</c>, estimating each <c>workload</c> block in the selected standard modules both with inlining and with every call kept separate.
    /// </summary>
    /// <param name="upper">True to target <see cref="X64.Tier.Upper"/> on Zen 4; false for <see cref="X64.Tier.Low"/> on Zen 2.</param>
    public static IReadOnlyList<Diagnostic> Weave(string home, IReadOnlyCollection<string> named, bool upper, Action<string> say) {
        var made = new Session().Compile([.. Files.Find([Programs.Standard!]).Select(f => Files.Read(home, f))], true);
        if (made.All.Count > 0) return made.All;
        var (tier, core, end) = upper ? (X64.Tier.Upper, X64.Zen4.Core, "upper target") : (X64.Tier.Low, X64.Zen2.Core, "baseline target");
        var rows = new List<string[]>();
        rows.Add([$"block ({end}, {core.Name})", "inlined", "separate", "diff", "separate/inlined"]);
        foreach (var m in made.Modules.Values.Where(m => named.Count == 0 || named.Contains(m.Name)).OrderBy(m => m.Name, StringComparer.Ordinal)) {
            var (woven, alone) = (Usuals.Price(made.Modules, m, core, tier), Usuals.Price(made.Modules, m, core, tier, woven: false));
            for (var i = 0; i < woven.Count; i++) {
                var b = woven[i];
                var (w, a) = (CallTime.Of(b.Usual), CallTime.Of(alone[i].Usual));
                var both = w.Kind != CallTime.Kinds.NoLimit && a.Kind != CallTime.Kinds.NoLimit;
                rows.Add([$"{m.Name}.{b.Function} usual{(b.Name is null ? "" : " " + b.Name)}", $"{w}", $"{a}", both ? $"{a.Call - w.Call:0.0}" : "", both ? $"{a.Call / Math.Max(w.Call, 0.1):0.00}" : ""]);
            }
        }
        var widths = Enumerable.Range(0, rows[0].Length).Select(k => rows.Max(r => r[k].Length)).ToArray();
        foreach (var r in rows) say(string.Join("  ", r.Select((c, k) => k == 0 ? c.PadRight(widths[k]) : c.PadLeft(widths[k]))).TrimEnd());
        return [];
    }

    /// <summary>
    /// Estimates every baseline entry on <paramref name="core"/> for the baseline target: world ticks, standard functions, <c>workload</c> blocks, and recorded world calls.
    /// </summary>
    static Measured Measure(string home, X64.Core core) {
        var (session, now) = (new Session(), new SortedDictionary<string, Price>(StringComparer.Ordinal));
        // Workload statistics appended beside each `workload` block line.
        var shares = new Dictionary<string, string>(StringComparer.Ordinal);
        var refused = new Diagnostics();
        var pooled = CallRecords.Pooled(home);
        var withdrawn = new List<(string Line, string Why)>();
        // A world's usual tick is what its play says: one that cannot be played alone has no line, and the reason in its place.
        var playing = new List<(string Line, CallTime Longest, Task<(ulong Usual, string? Why)> Play)>();
        (ulong, string?) Played(IReadOnlyDictionary<string, ModuleProduct> modules, WorldProduct world, int cores) {
            try {
                return (Usuals.Ticked(modules, world, CallRecords.Ticks, core, X64.Tier.Low, cores), null);
            } catch (Exception e) when (e is not OutOfMemoryException) {
                return (0, $"cannot be played alone: {e.Message}");
            }
        }
        foreach (var directory in Directory.GetDirectories(Path.Combine(home, "worlds")).Append(Programs.Standard!)) {
            var made = session.Compile([.. Files.Find([directory]).Select(f => Files.Read(home, f))], true);
            if (made.All.Count > 0) return new(now, shares, withdrawn, [], made.All);
            // Force lazy machine code, PIR, and symbol initialization before estimating modules in parallel.
            var modules = made.Modules.Values.ToArray();
            foreach (var m in modules) _ = (m.Machine, m.Pir);
            foreach (var w in made.Worlds) {
                playing.Add(($"world {w.World}", CallTime.Of(w.Longest(core, 1)), Task.Run(() => Played(made.Modules, w, 1))));
                // What several cores share is said beside it, and what a plan is admitted by stays the line above.
                if (w.Made.Values.Any(m => m.Machine!.Splits)) playing.Add(($"world {w.World} on {Several} cores", CallTime.Of(w.Longest(core, Several)), Task.Run(() => Played(made.Modules, w, Several))));
            }
            if (directory != Programs.Standard) continue;
            var lots = new (SortedDictionary<string, Price> Now, Dictionary<string, string> Shares, Diagnostics Refused)[modules.Length];
            Parallel.For(0, modules.Length, k => lots[k] = Lot(modules[k]));
            foreach (var lot in lots) {
                foreach (var (line, price) in lot.Now) now.Add(line, price);
                foreach (var (line, said) in lot.Shares) shares[line] = said;
                refused.AddRange(lot.Refused.All);
            }
            (SortedDictionary<string, Price>, Dictionary<string, string>, Diagnostics) Lot(ModuleProduct m) {
                var (board, told, refusals) = (new SortedDictionary<string, Price>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal), new Diagnostics());
                // Estimate each function and each generic's widest versions once in parallel, then record world-call estimates alongside `workload` blocks.
                // A function that leaves a type open has code only for the types that a call gives it, and is priced for `u32` in place of each.
                var pirTypes = m.Pir!.Functions.ToDictionary(f => f.Name, f => f.Types, StringComparer.Ordinal);
                string Name((InterfaceExport Export, int Types) f) => $"{m.Name}.{f.Export.Name}{(f.Types > 0 ? " for " + string.Join(" to ", Enumerable.Repeat(Pir.PType.Of(Plain), f.Types)) : "")}";
                string Line(InterfaceGeneric g, Choice choice) => $"{m.Name}.{g.Name} for {(g.Type.Length > 0 ? choice.Name : $"{choice.Lanes} lanes")}";
                var functions = m.Interface.Exports.Where(e => e.Name != "tick" && !e.Effect.HasFlag(Pir.Effect.Gpu) && !Handed(e)).Select(e => (Export: e, Types: pirTypes[e.Name])).ToArray();
                // Price each generic standalone using its widest 64-bit-fitting type (or first), for each number of lanes.
                var widest = m.Interface.Generics.Where(g => !g.Versions[0].As.Parameters.Any(p => p is Ty.Behaviour)).SelectMany(g => g.Versions.Where(v => v.Choice.Kind == g.Versions.Where(v => Pir.PType.Of(v.Choice.Kind).Width <= 64)
                    .DefaultIfEmpty(g.Versions[0]).MaxBy(v => Pir.PType.Of(v.Choice.Kind).Width).Choice.Kind).Select(v => (Line: Line(g, v.Choice), Export: v.As))).ToArray();
                var lines = functions.Select(Name).Concat(widest.Select(w => w.Line)).ToArray();
                var prices = new Price[lines.Length];
                // The worlds' calls of each function, and of every version that they call, the widest or not.
                var called = functions.Select(f => (Line: Name(f), Function: f.Export.Name))
                    .Concat(m.Interface.Generics.SelectMany(g => g.Versions.Select(v => (Line: Line(g, v.Choice), Function: v.As.Name))))
                    .Where(c => pooled.TryGetValue($"{m.Name}.{c.Function}", out var calls) && calls is { Calls: > 0, Ticks: > 0 }).ToArray();
                var worlds = new (ulong Usual, string Said)[called.Length];
                var usuals = Task.Run(() => Usuals.Price(made.Modules, m, core, X64.Tier.Low).ToList());
                Parallel.For(0, lines.Length + called.Length, k => {
                    if (k >= lines.Length) {
                        World(k - lines.Length);
                        return;
                    }
                    var (pir, name) = (m.Pir!, k < functions.Length ? functions[k].Export.Name : widest[k - functions.Length].Export.Name);
                    if (k < functions.Length) {
                        if (functions[k].Types == 0) {
                            prices[k] = Of(made.Modules, m, m.Machine!, name, core);
                            return;
                        }
                        Seq<Pir.Shape> types = Enumerable.Repeat((Pir.Shape)new Pir.Shape.Leaf(Pir.PType.Of(Plain)), functions[k].Types).ToArray();
                        (pir, name) = (Pir.Closed.Made(pir, asked: (name, types)), Pir.Closed.Name(name, types));
                    }
                    var alone = X64.Linker.Compile(Inliner.Run(Bodies.Linked(pir, [name], n => made.Modules.GetValueOrDefault(n)?.Pir), [name]), [name], false);
                    prices[k] = Of(made.Modules, m, alone, name, core);
                });
                void World(int k) {
                    var (line, function) = called[k];
                    var calls = pooled[$"{m.Name}.{function}"];
                    var by = Usuals.Worlds(m, function, made.Modules, pooled, core, X64.Tier.Low);
                    var said = string.Create(CultureInfo.InvariantCulture, $"{(double)calls.Calls / calls.Ticks:0.00} a tick");
                    if (by.Written is { } written) said += string.Create(CultureInfo.InvariantCulture, $", {CallTime.Of(written)} with {string.Join(", ", by.Names.Select(n => $"`{n}`"))} written in");
                    worlds[k] = (by.Alone, said);
                }
                for (var k = 0; k < lines.Length; k++) board.Add(lines[k], prices[k]);
                // Each `workload` block is priced alone, as the copy that a caller gets, on its own line beside the function's: a block describes some
                // calls, and the versions or calls it does not describe keep their price.
                foreach (var b in usuals.Result) {
                    if (b.Refusal is { } no) {
                        refusals.AddRange([no]);
                        continue;
                    }
                    var line = $"{m.Name}.{b.Function} usual{(b.Name is null ? "" : " " + b.Name)}";
                    // The cases say what a caller usually gives, not how long the longest call takes: a function over a view keeps its own
                    // longest, so much for each element, where the copy's would have no limit.
                    var longest = CallTime.Of(Math.Max(b.Usual, b.Longest));
                    if (functions.FirstOrDefault(f => f.Export.Name == b.Function) is { Export: not null } found
                        && (board.TryGetValue(Name(found), out var own) ? own : Of(made.Modules, m, m.Machine!, b.Function, core)).Longest is { Kind: not CallTime.Kinds.Whole } open) {
                        longest = open;
                    }
                    board.Add(line, new(CallTime.Of(b.Usual), longest));
                    told[line] = b.Shares;
                }
                for (var k = 0; k < called.Length; k++) {
                    var line = called[k].Line + " by the worlds";
                    board.Add(line, new(CallTime.Of(worlds[k].Usual), board.TryGetValue(called[k].Line, out var own) ? own.Longest : default));
                    told[line] = worlds[k].Said;
                }
                return (board, told, refusals);
            }
        }
        foreach (var (line, longest, play) in playing) {
            if (play.Result.Why is { } why) withdrawn.Add((line, why));
            else now.Add(line, new(CallTime.Of(play.Result.Usual), longest));
        }
        return new(now, shares, withdrawn, refused.All, []);
    }

    /// <summary>Returns whether <paramref name="f"/> takes behaviour. It then has no time of its own: its `workload` blocks give it some, and so does each caller.</summary>
    static bool Handed(InterfaceExport f) => f.Parameters.Any(p => p is Ty.Behaviour);

    /// <summary>Parses baseline lines by entry name, mapping each name to its formatted times and workload notes.</summary>
    public static Dictionary<string, string> Lines(IEnumerable<string> board) =>
        board.Where(l => !l.StartsWith('#') && l.Contains("  ")).Select(l => l.Split("  ", 2)).ToDictionary(l => l[0].TrimEnd(), l => l[1].Trim(), StringComparer.Ordinal);

    /// <summary>
    /// Returns current lines merged with stored entries for withdrawn lines of worlds that could not be played. Lines neither estimated nor withdrawn are dropped.
    /// </summary>
    public static SortedDictionary<string, string> Kept(IReadOnlyDictionary<string, string> now, IReadOnlyDictionary<string, string> stored, IEnumerable<string> withdrawn) {
        var kept = new SortedDictionary<string, string>(now.ToDictionary(), StringComparer.Ordinal);
        foreach (var line in withdrawn) {
            if (!kept.ContainsKey(line) && stored.TryGetValue(line, out var was)) {
                kept[line] = was;
            }
        }
        return kept;
    }

    /// <summary>Returns the usual and longest times for <paramref name="function"/> in <paramref name="code"/>.</summary>
    internal static (CallTime Usual, CallTime Longest) Priced(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.MachineCode code, string function, X64.Core core, int watched = 32) =>
        Of(modules, module, code, function, core, watched) is var p ? (p.Usual, p.Longest) : default;

    static Price Of(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.MachineCode code, string function, X64.Core core, int watched = 32) {
        CallTime Of(bool longest) => CallTime.Of((elements, turns) => {
            var cost = Cost.Of(code, core, modules, elements: elements, turns: turns, watched: watched);
            return (cost.Time(function, longest), cost.IsUnknown, cost.IsTurned);
        });
        var later = Task.Run(() => Of(true));
        var usual = Of(false);
        return new(usual, later.Result.AtLeast(usual));
    }
}
