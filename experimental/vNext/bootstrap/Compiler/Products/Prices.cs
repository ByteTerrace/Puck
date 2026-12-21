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
    /// <summary>Estimated nanoseconds per call plus a rate per element fitted at 100 and 200 iterations for unknown loops, or per turn fitted at 10 and 20 for a
    /// loop that only the data ends (<see cref="Cost.Turns"/>).</summary>
    readonly record struct Time(double Call, double Each, bool Turned = false) {
        const string Element = " each", Turn = " a turn";
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Call:0.0}") + (Each > 0 ? string.Create(CultureInfo.InvariantCulture, $" + {Each:0.0}{(Turned ? Turn : Element)}") : "");
        /// <summary>Total ns at <paramref name="elements"/> elements or turns, used for comparisons.</summary>
        public double For(int elements) => Call + (Turned ? Turns : elements) * Each;
        /// <summary>Turns at which a price per turn is compared: no count is known without cases, and 10 is near what small numbers take.</summary>
        const int Turns = 10;
        public static Time Of(string text) => text.Split(" + ") is var parts ? parts.Length == 1 ? new(Number(parts[0]), 0)
            : parts[1].EndsWith(Turn, StringComparison.Ordinal) ? new(Number(parts[0]), Number(parts[1][..^Turn.Length]), true) : new(Number(parts[0]), Number(parts[1][..^Element.Length])) : default;
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>Usual and longest estimated times.</summary>
    readonly record struct Price(Time Usual, Time Longest) {
        const int Width = 18;
        public override string ToString() => $"{Usual}".PadRight(Width) + $"  {Longest}";
        /// <summary>Reads the usual and the longest time. What a `usual` block's cases did may follow them.</summary>
        public static Price Of(string text) => text.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is var all ? new(Time.Of(all[0]), Time.Of(all[Math.Min(1, all.Length - 1)])) : default;
    }

    const string Head = "# nanoseconds on the Steam Deck: usually, then at the longest";
    const string Board = "spec/prices.txt";
    /// <summary>Element count used when comparing linear estimates.</summary>
    const int Compared = 100;

    /// <summary>
    /// What the board measures on a core: each line's price, what the cases of each `usual` block did, the lines by the worlds whose replay
    /// parts from the run that recorded the calls (and why), and the blocks refused; or the diagnostics that kept the sources from compiling.
    /// </summary>
    sealed record Measured(SortedDictionary<string, Price> Now, Dictionary<string, string> Shares, List<(string Line, IReadOnlyList<string> Why)> Withdrawn,
        IReadOnlyList<Diagnostic> Refused, IReadOnlyList<Diagnostic> Failed);

    /// <summary>
    /// The board priced on <paramref name="core"/>, line by line as <c>puckc prices --keep</c> would write it: a line withdrawn now keeps the line
    /// <paramref name="home"/>'s board has. Throws if the sources do not compile or a `usual` block is refused.
    /// </summary>
    public static SortedDictionary<string, string> Lines(string home, X64.Core core) {
        var m = Measure(home, core);
        if (m.Failed.Concat(m.Refused).FirstOrDefault() is { } wrong) throw new InvalidOperationException($"the board cannot be priced: {wrong.Code} {wrong.Message}");
        return Kept(Written(m), Stored(home), m.Withdrawn.Select(w => w.Line));
    }

    static Dictionary<string, string> Stored(string home) => Path.Combine(home, Board) is var file && File.Exists(file) ? Lines(File.ReadLines(file)) : new(StringComparer.Ordinal);

    static Dictionary<string, string> Written(Measured m) =>
        m.Now.ToDictionary(p => p.Key, p => $"{p.Value}{(m.Shares.TryGetValue(p.Key, out var s) && s.Length > 0 ? "  " + s : "")}", StringComparer.Ordinal);

    /// <summary>Prints times by name, then changes by descending percentage per group. With <paramref name="keep"/>, replaces the baseline on success.</summary>
    /// <remarks>The board is the Steam Deck's (<see cref="X64.Zen2.Core"/>).</remarks>
    public static IReadOnlyList<Diagnostic> Say(string home, bool keep, Action<string> say) {
        var measured = Measure(home, X64.Zen2.Core);
        if (measured.Failed.Count > 0) return measured.Failed;
        var (now, shares, withdrawn) = (measured.Now, measured.Shares, measured.Withdrawn);
        var file = Path.Combine(home, Board);
        var stored = Stored(home);
        // A line withdrawn now keeps the stored board's line: the replay cannot price it, which says nothing of the price.
        var kept = Kept(Written(measured), stored, withdrawn.Select(w => w.Line));
        var width = kept.Keys.Max(n => n.Length);
        string Line(string name, object price) => $"{name.PadRight(width)}  {price}{(shares.TryGetValue(name, out var s) && s.Length > 0 && price is Price ? "  " + s : "")}";
        var text = Head + "\n" + string.Concat(kept.Select(p => $"{p.Key.PadRight(width)}  {p.Value}\n"));
        say(text.TrimEnd());
        var carried = withdrawn.Where(w => stored.ContainsKey(w.Line)).Select(w => w.Line).ToHashSet(StringComparer.Ordinal);
        foreach (var (line, why) in withdrawn) say($"withdrawn: {line}, since its replay parts from the run: {string.Join("; ", why)}{(carried.Contains(line) ? "; kept as it was" : "")}");
        foreach (var line in carried) now[line] = Price.Of(stored[line]);
        var was = stored.ToDictionary(p => p.Key, p => Price.Of(p.Value), StringComparer.Ordinal);
        static double Dearer(Time now, Time was) => now.For(Compared) / Math.Max(was.For(Compared), 0.1) - 1;
        var both = now.Where(p => was.ContainsKey(p.Key)).Select(p => (Name: p.Key, Now: Price.Of($"{p.Value}"), Was: was[p.Key])).ToList();
        var changed = both.Where(p => p.Now.Usual != p.Was.Usual).Select(p => (p.Name, Now: p.Now.Usual, Was: p.Was.Usual, By: Dearer(p.Now.Usual, p.Was.Usual))).OrderByDescending(p => p.By).ToList();
        var longer = both.Where(p => p.Now.Usual == p.Was.Usual && p.Now.Longest != p.Was.Longest).Select(p => (p.Name, Now: p.Now.Longest, Was: p.Was.Longest, By: Dearer(p.Now.Longest, p.Was.Longest))).OrderByDescending(p => p.By).ToList();
        foreach (var (name, time, old, by) in changed) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"{time}, was {old} ({100 * by:+0;-0;0} %)")));
        foreach (var (name, time, old, by) in longer) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"only at the longest: {time}, was {old} ({100 * by:+0;-0;0} %)")));
        if (was.Count > 0) foreach (var name in now.Keys.Except(was.Keys)) say(Line(name, $"{now[name]}, new"));
        foreach (var name in was.Keys.Except(now.Keys)) say(Line(name, $"removed, was {was[name]}"));
        var removed = was.Keys.Except(now.Keys).Count();
        say($"{changed.Count(c => c.By > 0)} usually slower and {changed.Count(c => c.By < 0)} faster than in {Board}; {longer.Count} changed only at the longest" +
            $"{(removed > 0 ? $"; {removed} removed" : "")}{(carried.Count > 0 ? $"; {carried.Count} withdrawn, kept as they were" : "")}");
        if (measured.Refused.Count > 0) return measured.Refused;
        if (keep) Files.Whole(file, Encoding.UTF8.GetBytes(text));
        return [];
    }

    /// <summary>
    /// <c>puckc prices --weave [--upper]</c>: each `usual` block of the standard modules (or of those named), priced twice on the same cases, woven as
    /// the board prices it and with every call kept a call, so that each function it reaches runs as its own body: for the low end on Zen 2, or with
    /// <paramref name="upper"/> for the upper end on Zen 4. The gap between them is what weaving the functions together gives, or costs where it is
    /// negative.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Weave(string home, IReadOnlyCollection<string> named, bool upper, Action<string> say) {
        var made = new Session().Compile([.. Files.Find([Programs.Standard!]).Select(f => Files.Read(home, f))], true);
        if (made.All.Count > 0) return made.All;
        var (tier, core, end) = upper ? (X64.Tier.Upper, X64.Zen4.Core, "upper") : (X64.Tier.Low, X64.Zen2.Core, "low");
        var rows = new List<string[]>();
        rows.Add([$"block, the {end} end on {core.Name}", "woven", "alone", "gap", "alone/woven"]);
        foreach (var m in made.Modules.Values.Where(m => named.Count == 0 || named.Contains(m.Name)).OrderBy(m => m.Name, StringComparer.Ordinal)) {
            var (woven, alone) = (Usuals.Price(made.Modules, m, core, tier), Usuals.Price(made.Modules, m, core, tier, woven: false));
            for (var i = 0; i < woven.Count; i++) {
                var b = woven[i];
                var (w, a) = (Nanoseconds(b.Usual), Nanoseconds(alone[i].Usual));
                rows.Add([$"{m.Name}.{b.Function} usual{(b.Name is null ? "" : " " + b.Name)}", $"{w:0.0}", $"{a:0.0}", $"{a - w:0.0}", $"{a / Math.Max(w, 0.1):0.00}"]);
            }
        }
        var widths = Enumerable.Range(0, rows[0].Length).Select(k => rows.Max(r => r[k].Length)).ToArray();
        foreach (var r in rows) say(string.Join("  ", r.Select((c, k) => k == 0 ? c.PadRight(widths[k]) : c.PadLeft(widths[k]))).TrimEnd());
        return [];
    }

    /// <summary>
    /// Prices every line of the board on <paramref name="core"/>: the worlds' ticks, and each standard function alone, by its `usual` blocks and by
    /// the worlds' calls, all compiled for the low end.
    /// </summary>
    static Measured Measure(string home, X64.Core core) {
        var (session, now) = (new Session(), new SortedDictionary<string, Price>(StringComparer.Ordinal));
        // What the cases of each `usual` block did, beside its price.
        var shares = new Dictionary<string, string>(StringComparer.Ordinal);
        var refused = new Diagnostics();
        // Each function that the worlds call is priced again by their calls, as recorded (spec/budget.md §2), on a line beside its own.
        var pooled = CallRecords.Pooled(home);
        // Lines by the worlds whose replay parts from the run that recorded the calls, and why: they stay off the board until the replay is faithful.
        var withdrawn = new List<(string Line, IReadOnlyList<string> Why)>();
        foreach (var directory in Directory.GetDirectories(Path.Combine(home, "worlds")).Prepend(Programs.Standard!)) {
            var made = session.Compile([.. Files.Find([directory]).Select(f => Files.Read(home, f))], true);
            if (made.All.Count > 0) return new(now, shares, withdrawn, [], made.All);
            foreach (var w in made.Worlds) now.Add($"world {w.World}", new(new(Nanoseconds(w.Tick(core, false)), 0), new(Nanoseconds(w.Tick(core, true)), 0)));
            if (directory != Programs.Standard) continue;
            // Each module is priced alone and side by side, for no line of one reads another's. A product makes its machine code, PIR and
            // symbol on first touch, so each is made here first.
            var modules = made.Modules.Values.ToArray();
            foreach (var m in modules) _ = (m.Machine, m.Pir, m.Symbol);
            var lots = new (SortedDictionary<string, Price> Now, Dictionary<string, string> Shares, List<(string Line, IReadOnlyList<string> Why)> Withdrawn, Diagnostics Refused)[modules.Length];
            Parallel.For(0, modules.Length, k => lots[k] = Lot(modules[k]));
            foreach (var lot in lots) {
                foreach (var (line, price) in lot.Now) now.Add(line, price);
                foreach (var (line, said) in lot.Shares) shares[line] = said;
                withdrawn.AddRange(lot.Withdrawn);
                refused.AddRange(lot.Refused.All);
            }
            (SortedDictionary<string, Price>, Dictionary<string, string>, List<(string Line, IReadOnlyList<string> Why)>, Diagnostics) Lot(ModuleProduct m) {
                var (board, told, off, refusals) = (new SortedDictionary<string, Price>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal),
                    new List<(string Line, IReadOnlyList<string> Why)>(), new Diagnostics());
                // Each function and each generic's widest versions are priced side by side and once, and the worlds' calls of each right after its
                // price, beside the `usual` blocks.
                string Line(InterfaceGeneric g, Choice choice) => $"{m.Name}.{g.Name} for {(g.Type.Length > 0 ? choice.Name : $"{choice.Lanes} lanes")}";
                var functions = m.Symbol!.Functions.Where(f => f.Exported && !f.Effect.HasFlag(Pir.Effect.Gpu)).ToArray();
                // Price each generic standalone using its widest 64-bit-fitting type (or first), for each number of lanes.
                var widest = m.Interface.Generics.SelectMany(g => g.Versions.Where(v => v.Choice.Kind == g.Versions.Where(v => Pir.PType.Of(v.Choice.Kind).Width <= 64)
                    .DefaultIfEmpty(g.Versions[0]).MaxBy(v => Pir.PType.Of(v.Choice.Kind).Width).Choice.Kind).Select(v => (Line: Line(g, v.Choice), Export: v.As))).ToArray();
                var lines = functions.Select(f => $"{m.Name}.{f.Name}").Concat(widest.Select(w => w.Line)).ToArray();
                var prices = new Price[lines.Length];
                // The worlds' calls of each function, and of every version that they call, the widest or not.
                var standard = made.Modules.Values.Where(x => x.Symbol?.Source.Standard == true).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
                var called = functions.Where(f => f.Of is null).Select(f => (Line: $"{m.Name}.{f.Name}", Function: f.Name))
                    .Concat(m.Interface.Generics.SelectMany(g => g.Versions.Select(v => (Line: Line(g, v.Choice), Function: v.As.Name))))
                    .Where(c => pooled.TryGetValue($"{m.Name}.{c.Function}", out var calls) && calls.Tuples.Count > 0).ToArray();
                var worlds = new (IReadOnlyList<string>? Departed, double Usual, string Said)[called.Length];
                // A call's line, if it is priced here, is the first price of that line.
                var after = called.Select(c => Array.IndexOf(lines, c.Line)).ToArray();
                var usuals = Task.Run(() => Usuals.Price(made.Modules, m, core, X64.Tier.Low).ToList());
                Parallel.For(0, lines.Length + called.Length, k => {
                    if (k >= lines.Length) {
                        if (after[k - lines.Length] < 0) World(k - lines.Length);
                        return;
                    }
                    if (k < functions.Length) {
                        prices[k] = Of(made.Modules, m, m.Machine!, functions[k].Name, core);
                    } else {
                        var export = widest[k - functions.Length].Export;
                        var alone = X64.Linker.Compile(Inliner.Run(Bodies.Linked(m.Pir!, [export.Name], n => made.Modules.GetValueOrDefault(n)?.Pir), [export.Name]), [export.Name], false);
                        prices[k] = Of(made.Modules, m, alone, export.Name, core);
                    }
                    for (var j = 0; j < called.Length; j++) {
                        if (after[j] == k) World(j);
                    }
                });
                void World(int k) {
                    var (line, function) = called[k];
                    var calls = pooled[$"{m.Name}.{function}"];
                    if (Usuals.Departures(m, function, made.Modules, calls, standard, core, X64.Tier.Low) is { Count: > 0 } departed) {
                        worlds[k] = (departed, 0, "");
                        return;
                    }
                    var by = Usuals.Worlds(m, function, made.Modules, calls.Names, calls.Tuples, calls.Written, core, X64.Tier.Low);
                    var said = new List<string> { string.Create(CultureInfo.InvariantCulture, $"{(double)calls.Calls / calls.Ticks:0.00} a tick") };
                    if (by.Alone.Why is { } why) said.Add("not run again: " + why);
                    else if (by.Written is { } written) said.Add(string.Create(CultureInfo.InvariantCulture, $"{Nanoseconds(written):0.0} with {string.Join(", ", by.Names.Select(n => $"`{n}`"))} written in"));
                    var usual = by.Alone.Why is null ? Nanoseconds(by.Alone.Usual) : after[k] >= 0 ? prices[after[k]].Usual.Call : 0;
                    worlds[k] = (null, usual, string.Join(", ", said));
                }
                for (var k = 0; k < lines.Length; k++) board.Add(lines[k], prices[k]);
                // Each `usual` block is priced alone, as the copy that a caller gets, on its own line beside the function's: a block describes some
                // calls, and the versions or calls it does not describe keep their price.
                foreach (var b in usuals.Result) {
                    if (b.Refusal is { } no) {
                        refusals.AddRange([no]);
                        continue;
                    }
                    var line = $"{m.Name}.{b.Function} usual{(b.Name is null ? "" : " " + b.Name)}";
                    // The cases say what a caller usually gives, not how long the longest call takes: a function over a view keeps its own
                    // longest, so much for each element, where the copy's longest would run to the bound of a view.
                    var longest = new Time(Nanoseconds(Math.Max(b.Usual, b.Longest)), 0);
                    if (m.Symbol!.Functions.Any(f => f.Name == b.Function && f.Exported && f.Of is null)
                        && (board.TryGetValue($"{m.Name}.{b.Function}", out var own) ? own : Of(made.Modules, m, m.Machine!, b.Function, core)).Longest is { Each: > 0 } each) {
                        longest = each;
                    }
                    board.Add(line, new(new(Nanoseconds(b.Usual), 0), longest));
                    told[line] = b.Shares;
                }
                for (var k = 0; k < called.Length; k++) {
                    var line = called[k].Line + " by the worlds";
                    if (worlds[k].Departed is { } departed) {
                        off.Add((line, departed));
                        continue;
                    }
                    board.Add(line, new(new(worlds[k].Usual, 0), board.TryGetValue(called[k].Line, out var own) ? own.Longest : new(0, 0)));
                    told[line] = worlds[k].Said;
                }
                return (board, told, off, refusals);
            }
        }
        return new(now, shares, withdrawn, refused.All, []);
    }

    /// <summary>A board's lines by name: what follows each name, its price and what its cases did.</summary>
    public static Dictionary<string, string> Lines(IEnumerable<string> board) =>
        board.Where(l => !l.StartsWith('#') && l.Contains("  ")).Select(l => l.Split("  ", 2)).ToDictionary(l => l[0].TrimEnd(), l => l[1].Trim(), StringComparer.Ordinal);

    /// <summary>
    /// The lines to keep: each line priced now, and each withdrawn line as <paramref name="stored"/> has it, for a withdrawn line says that the
    /// replay cannot price the function now, not that its price is gone. A line neither priced nor withdrawn is gone.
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

    static double Nanoseconds(ulong picoseconds) => picoseconds == ulong.MaxValue ? double.PositiveInfinity : picoseconds / 1e3;

    /// <summary>The usual and longest times of <paramref name="function"/> in <paramref name="code"/>, as the board writes them.</summary>
    public static (string Usual, string Longest) Priced(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.MachineCode code, string function, X64.Core core) =>
        Of(modules, module, code, function, core) is var p ? ($"{p.Usual}", $"{p.Longest}") : default;

    /// <summary>Makes <paramref name="a"/> and <paramref name="b"/> side by side.</summary>
    static (T, T) Both<T>(Func<T> a, Func<T> b) {
        var later = Task.Run(b);
        var first = a();
        return (first, later.Result);
    }

    static Price Of(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.MachineCode code, string function, X64.Core core) {
        (double Time, bool IsUnknown, bool IsTurned) Run(bool longest, ulong? elements, double? turns = null) {
            var costs = new Dictionary<string, Cost>(StringComparer.Ordinal);
            Cost Of(ModuleProduct m) => costs.TryGetValue(m.Name, out var c) ? c : costs[m.Name] = new(m.Machine!, core) { Elements = elements, Turns = turns, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
            var cost = costs[module.Name] = new(code, core) { Elements = elements, Turns = turns, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
            return (Nanoseconds(cost.Time(function, longest)), cost.IsUnknown || costs.Values.Any(c => c.IsUnknown), costs.Values.Any(c => c.IsTurned));
        }
        Time Of(bool longest) {
            var once = Run(longest, null);
            if (once is { IsUnknown: false, IsTurned: false }) return new(once.Time, 0);
            if (once.IsUnknown) {
                var (hundred, two) = Both(() => Run(longest, 100).Time, () => Run(longest, 200).Time);
                var each = (two - hundred) / 100;
                return new(Math.Max(0, hundred - 100 * each), each);
            }
            // Only the data ends a loop: no count is known without cases, so the board gives the time of a turn.
            var (ten, twenty) = Both(() => Run(longest, null, 10).Time, () => Run(longest, null, 20).Time);
            var turn = (twenty - ten) / 10;
            return new(Math.Max(0, ten - 10 * turn), turn, true);
        }
        // The usual and the longest, and each pair of runs that a count is drawn from, are priced side by side.
        var (usual, longest) = Both(() => Of(false), () => Of(true));
        // Scheduling can save a cycle or two, so clamp call and per-element times separately. A count of turns is the usual estimate's alone: the longest takes the limit.
        return new(usual, usual.Turned ? longest : new(Math.Max(usual.Call, longest.Call), Math.Max(usual.Each, longest.Each)));
    }
}
