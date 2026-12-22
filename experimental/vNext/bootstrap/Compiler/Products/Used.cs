using System.Globalization;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc uses</c>: the functions, constants and tables of the code, the places that use them and how often those run, ranked by the runs of
/// all uses together. A thing is what a name means, so two constants of one value are two rows. <c>numbers</c> ranks the numbers as they are written instead.
/// </summary>
public sealed partial class ReferencePages {
    /// <summary>The words that narrow the table.</summary>
    public static readonly string[] Kinds = ["functions", "constants", "tables", "numbers", "pieces"];

    /// <summary>What the node is called as a place, for the calls that the records hold of it.</summary>
    const string TheNode = "the node";
    /// <summary>The module that runs the node: a program that has it is the node.</summary>
    const string NodeModule = "Scheduler";

    /// <summary>A thing with a name, by its number, and every reference to it that is code or a declaration.</summary>
    sealed record Thing(int Number, Named Of, string Kind, List<(Page From, Reference Name)> Uses);

    static bool IsTest(Page from, int at) => ItemAt(from, at) is { Kind: SyntaxKind.Example };

    static Syntax? ItemAt(Page from, int at) => from.Syntax.Nodes.Where(n => n.Span.Start <= at && at < n.Span.End).Select(n => (Syntax?)n).FirstOrDefault();

    static string Kinded(Page page, string name, Syntax item) => item.Kind == SyntaxKind.Function ? "function"
        : TableOf(page, name) is not null || item.Nodes is [.., { Kind: SyntaxKind.List }] ? "table" : "constant";

    static Table? TableOf(Page page, string name) => page.Symbol?.Tables.FirstOrDefault(t => t.Name == name);

    List<Thing> Things(Func<Named, bool>? only = null) {
        var things = new List<Thing>();
        foreach (var n in Names().Where(n => n.Path.Length == 2 && n.Item.Kind is SyntaxKind.Function or SyntaxKind.Constant && only?.Invoke(n) != false).DistinctBy(n => (n.Page, n.Path[1]))) {
            // An export is reached by the interface that its module implements too, under the same name.
            var uses = n.Page.In.Where(u => u.Name.Name == n.Path[1] && u.Name.Use is not (Puck.Compiler.Uses.Mentions or Puck.Compiler.Uses.Types) && !IsTest(u.From, u.Name.At.Start)).ToList();
            things.Add(new(things.Count, n, Kinded(n.Page, n.Path[1], n.Item), uses));
        }
        return things;
    }

    ModuleSymbol? StandardModule(string name) => pages.Values.FirstOrDefault(p => p.Name == name && p.Syntax.Tree.Source.Standard)?.Symbol;

    /// <summary>One of the programs, without the modules of the library that it does not import.</summary>
    /// <param name="Worlds">The names of its worlds.</param>
    /// <param name="Library">Whether it is the standard library, or part of it.</param>
    /// <param name="Standard">All files of the library that it was opened with.</param>
    internal sealed record Program(IReadOnlyList<Source> Sources, IReadOnlyList<string> Worlds, bool Library, IReadOnlyList<Source> Standard);

    /// <summary>Reads programs as <see cref="Program"/>s. It reads the syntax alone, before anything is checked.</summary>
    /// <param name="library">Whether the library that they use comes first, as a program of its own.</param>
    internal static List<Program> Opened(IReadOnlyList<IReadOnlyList<string>> programs, bool library) {
        var made = new ReferencePages { NamesOnly = true };
        made.Open(programs);
        if (library && made.loaded.SelectMany(l => l).Where(s => s.Standard).DistinctBy(s => s.Path).ToList() is { Count: > 0 } standard) made.loaded.Insert(0, standard);
        return made.Each();
    }

    List<Program> Each() {
        var trees = loaded.SelectMany(l => l).DistinctBy(s => s.Path).ToDictionary(s => s.Path, s => Front.Parse(s, new Diagnostics()).Root.Nodes.ToList(), StringComparer.Ordinal);
        return [.. loaded.Select(program => {
            var modules = program.SelectMany(s => trees[s.Path].Where(t => t.Kind is SyntaxKind.Module or SyntaxKind.Interface).Select(t => (Name: Checker.NameOf(t, 1), s.Path, Syntax: t))).ToLookup(m => m.Name, StringComparer.Ordinal);
            var library = program.All(s => s.Standard);
            var reached = program.Where(s => library || !s.Standard).Select(s => s.Path).ToHashSet(StringComparer.Ordinal);
            var waiting = new Queue<string>(reached);
            while (waiting.TryDequeue(out var path)) {
                foreach (var to in trees[path].SelectMany(Checker.ImportsOf).SelectMany(i => modules[i.Name]).Where(m => reached.Add(m.Path))) waiting.Enqueue(to.Path);
            }
            return new Program([.. program.Where(s => reached.Contains(s.Path))], [.. program.SelectMany(s => trees[s.Path]).Where(t => t.Kind == SyntaxKind.World).Select(t => Checker.NameOf(t, 1)!)], library, [.. program.Where(s => s.Standard)]);
        }).DistinctBy(p => string.Join('\n', p.Sources.Select(s => s.Path)))];
    }

    /// <summary>The sources of each program with a world.</summary>
    List<IReadOnlyList<Source>> Played() => [.. Each().Where(p => p.Worlds.Count > 0).Select(p => p.Sources)];

    /// <summary>What was counted: the ticks of the worlds, and the job of the compiler where its modules are among these programs. Null for a count that is only wanted if it is kept, and is not.</summary>
    /// <param name="ticks">What the worlds did, counted before the programs were checked.</param>
    List<Often>? Counted(Often? ticks, Shelf shelf, bool only) {
        if (Programs.Home() is { } home) ticks?.Recorded(home, StandardModule);
        var all = new List<Often?> { ticks };
        if (pages.Values.FirstOrDefault(p => p.Name == "Front" && IsCompiler(p)) is not null) {
            List<Source> Sources(Func<Page, bool> which) => [.. pages.Values.Where(which).Select(p => p.Syntax.Tree.Source).DistinctBy(s => s.Path)];
            var by = pages.Values.Where(p => p.Symbol is not null && (IsCompiler(p) || p.Syntax.Tree.Source.Standard)).DistinctBy(p => p.Name).ToDictionary(p => p.Name, StringComparer.Ordinal);
            all.Add(Often.Reading(Sources(IsCompiler), Sources(p => p.Syntax.Tree.Source.Standard), n => by.TryGetValue(n, out var p) ? (Lowering.Lower(p.Symbol!), p.File) : null, shelf, only));
        }
        if (!only) shelf.Write();
        return all.Contains(null) ? null : [.. all.OfType<Often>()];
    }

    /// <summary>The files, without those of the library, of the programs that have the module <paramref name="named"/>.</summary>
    HashSet<string> With(string named) => [.. loaded.Where(l => pages.Values.Any(p => p.Name == named && l.Any(s => s.Path == p.File))).SelectMany(l => l.Where(s => !s.Standard).Select(s => s.Path))];

    /// <summary>Whether <paramref name="page"/> is of the compiler.</summary>
    bool IsCompiler(Page page) => (compilers ??= With("Front")).Contains(page.File);
    HashSet<string>? compilers;

    /// <summary>Whether <paramref name="page"/> is of the node, whose calls of the library the records hold.</summary>
    bool IsNode(Page page) => (nodes ??= With(NodeModule)).Contains(page.File);
    HashSet<string>? nodes;

    /// <summary>How often what stands at <paramref name="at"/> runs, in thousandths a tick or a job, or null where nobody counted. A declaration never runs, and a test not in a tick.</summary>
    ulong? Runs(Often often, Page from, int at, string? callee = null) {
        if (often is { Reads: false, Worlds.Count: 0 }) return null;
        // Ticks run nothing of the compiler, and the job of the compiler nothing of worlds and the node.
        if (often.Reads ? !IsCompiler(from) && !from.Syntax.Tree.Source.Standard : IsCompiler(from)) return 0;
        if (ItemAt(from, at) is not { } item || item.Child(SyntaxKind.Block) is not { } body || at < body.Span.Start) return IsPass(ItemAt(from, at)) ? null : 0;
        if (item.Kind == SyntaxKind.Example) return 0;
        var name = item.Kind switch { SyntaxKind.Tick => "tick", SyntaxKind.Begin => "begin", _ => item.Declared is { } d ? item.TextOf(d) : null };
        if (name is null) return null;
        if (often.Files.TryGetValue(from.File, out var file) && file.Functions.TryGetValue(name, out var calls)) {
            return often.At(from.Syntax, at, callee, callee is null ? null : start => from.Notes.Count(r => r.Use == Puck.Compiler.Uses.Calls && $"{(r.Module.Length == 0 ? from.Name : r.Module)}.{r.Name}" == callee && often.Place(from.Syntax, r.At.Start) == start)) ?? calls;
        }
        // The node runs, but the records hold only what it calls of the library: that has a row of its own.
        if (often.Reads) return IsCompiler(from) ? null : 0;
        if (IsNode(from)) return callee is not null && often.Node.ContainsKey(callee) ? 0 : null;
        // A function that no world reaches does not run. One that only shaders or frames call was not looked for.
        var plays = often.Files.ContainsKey(from.File) || from.Syntax.Tree.Source.Standard;
        return plays && from.Symbol?.Functions.FirstOrDefault(f => Reach.Written(f.Name) == name) is { } f && (f.Effect & Pir.Effect.Floats) == 0 ? 0 : null;
        static bool IsPass(Syntax? s) => s is { Kind: SyntaxKind.Pass or SyntaxKind.Draw or SyntaxKind.Vertex or SyntaxKind.Fragment or SyntaxKind.Kernel };
    }

    static string PlaceOf(Page from, Reference r) => r.Owner.Length == 0 ? from.Name : $"{from.Name}.{r.Owner}";

    /// <summary>Ranks <paramref name="things"/>. The number of a row is that of its thing.</summary>
    Front.Ranked Rank(IReadOnlyList<Thing> things, Often often) {
        var uses = new List<(ulong, string, ulong?, int)>();
        foreach (var t in things) {
            var callee = t.Kind == "function" ? t.Of.Text : null;
            foreach (var (from, r) in t.Uses) uses.Add(((ulong)t.Number, PlaceOf(from, r), Runs(often, from, r.At.Start, r.Use == Puck.Compiler.Uses.Calls ? callee : null), 1));
            if (callee is not null && often.Node.TryGetValue(callee, out var calls)) uses.Add(((ulong)t.Number, TheNode, calls, 0));
        }
        return Front.Tally(uses);
    }

    static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    /// <summary>Thousandths of a run as runs, or a dash where nobody counted any of the uses.</summary>
    static string Ran(Front.Sum s) => s.Runs == 0 && s.Unknown > 0 && s.Unknown == s.Count ? "-" : (s.Runs / Often.Unit) switch { 0 => "0", < 0.1 => "<0.1", < 10 and var few => few.ToString("0.0", CultureInfo.InvariantCulture), var many => many.ToString("N0", CultureInfo.InvariantCulture) };

    static string Most(Front.Thing row, int places) {
        var running = row.Ways.Where(w => w.All.Runs > 0).ToList();
        if (running.Count == 0) return string.Join(", ", row.Ways.Take(places).Select(w => w.All.Count > 1 ? $"{w.Text} ({w.All.Count} uses)" : w.Text)) + (row.Ways.Count > places ? $", and {row.Ways.Count - places} more" : "");
        return string.Join(", ", running.Take(places).Select(w => $"{w.Text} {Ran(w.All)}")) + (row.Ways.Count > Math.Min(places, running.Count) ? $", and {row.Ways.Count - Math.Min(places, running.Count)} more" : "");
    }

    static string Said(Thing t) {
        var (page, name) = (t.Of.Page, t.Of.Path[1]);
        if (t.Kind == "table" && TableOf(page, name) is { } table) return $"{t.Of.Text} [{table.Element}; {N(table.Values.Count / Math.Max(1, table.Element.Lanes))}]";
        return t.Kind == "constant" && page.Symbol?.Worth.GetValueOrDefault(name) is { } worth ? $"{t.Of.Text} = {worth}" : t.Of.Text;
    }

    /// <summary>Prints the table that <paramref name="what"/> narrows, or all three kinds of named things for an empty one.</summary>
    public static IReadOnlyList<Diagnostic> SayUses(IReadOnlyList<IReadOnlyList<string>> programs, IReadOnlyList<string> paths, string what, bool upper, int most, Shelf shelf, Action<string> say) {
        var made = new ReferencePages { NamesOnly = true };
        made.Open(programs);
        // The plays come first: a program is held only while its worlds play, and the checked programs stay to the end.
        if (what == "pieces") return UsedPieces.Say(made.Played(), [.. made.loaded.SelectMany(l => l).Where(s => s.Standard).DistinctBy(s => s.Path)], Programs.Home(), most, say);
        var ticks = Often.Of(made.Played(), shelf, false);
        if (made.Load() is { Count: > 0 } wrong) return wrong;
        var often = made.Counted(ticks, shelf, false)!;
        if (what == "numbers") return made.Written(paths, often, upper, most, say);
        var things = made.Things().Where(t => what.Length == 0 || t.Kind + "s" == what).Select((t, k) => t with { Number = k }).ToList();
        var of = what.Length > 0 ? what : $"{N(things.Count(t => t.Kind == "function"))} functions, {N(things.Count(t => t.Kind == "constant"))} constants and {N(things.Count(t => t.Kind == "table"))} tables";
        say($"{(what.Length > 0 ? N(things.Count) + " " : "")}{of} have {N(things.Sum(t => (long)t.Uses.Count))} uses.");
        var used = new HashSet<int>();
        foreach (var one in often) {
            var ranked = made.Rank(things, one);
            say("");
            made.SayHow(one, ranked.Rows.Sum(r => (long)r.All.Unknown), say);
            say("");
            say($"{(one.Reads ? "runs a job" : "runs a tick"),12} {"uses",6} {"uncounted",10}  {(what.Length > 0 ? "" : $"{"kind",-9} ")}{"name",-44}  where it runs most");
            foreach (var row in ranked.Rows.Take(most)) {
                var t = things[(int)row.Worth];
                say($"{Ran(row.All),12} {N(row.All.Count),6} {(row.All.Unknown > 0 ? N(row.All.Unknown) : ""),10}  {(what.Length > 0 ? "" : $"{t.Kind,-9} ")}{Said(t),-44}  {Most(row, 3)}");
            }
            used.UnionWith(ranked.Rows.Select(r => (int)r.Worth));
        }
        var idle = things.Where(t => !used.Contains(t.Number)).ToList();
        if (idle.Count > 0) {
            say("");
            say($"In these programs nothing but tests uses {N(idle.Count)} of them: {string.Join(", ", idle.Take(8).Select(t => t.Of.Text))}{(idle.Count > 8 ? $", and {N(idle.Count - 8)} more" : "")}.");
        }
        return [];
    }

    /// <summary>Says what was counted and what was not.</summary>
    void SayHow(Often often, long unknown, Action<string> say) {
        if (often.Reads) {
            say("Ranked by how often all uses of one thing run together in one job of the compiler: its modules in Puck read and format each file of the library once. Counted in the interpreter.");
            if (unknown > 0) say($"Nobody counted {N(unknown)} uses, in what the compiler does in other jobs.");
            return;
        }
        var ticks = Often.Ticks;
        say(often.Worlds.Count == 0 ? "No world among these programs played, so nobody counted how often anything runs."
            : $"Ranked by how often all uses of one thing run together in a tick: {N(often.Worlds.Count)} {(often.Worlds.Count == 1 ? "world" : "worlds")} played {ticks} ticks{(often.Worlds.Count == 1 ? "" : " each")}, alone, from the beginning and without input, and the runs of all are added ({string.Join(", ", often.Worlds.Order(StringComparer.Ordinal))}).");
        if (often.Node.Count > 0) say($"\"{TheNode}\" is what the node called of the library while it ran them, by `{CallRecords.Folder}`.{(often.Changed.Count > 0 ? $" What {N(often.Changed.Count)} of those functions did inside is left out, since they changed after that: {string.Join(", ", often.Changed.Take(4))}{(often.Changed.Count > 4 ? ", ..." : "")}." : "")}");
        foreach (var why in often.Silent) say($"Did not play: {why}");
        if (unknown > 0 && often.Worlds.Count > 0) say($"Nobody counted {N(unknown)} uses: those in shaders, in what a frame works out, and in the code of the node and the launcher. A dash says that this is so of all uses of one thing.");
    }

    /// <summary>The row of one thing for <c>puckc ask</c>, or null where nothing is kept of the plays.</summary>
    string? RowOf(Named n, Shelf shelf) {
        if (n.Path.Length != 2 || n.Item.Kind is not (SyntaxKind.Function or SyntaxKind.Constant)) return null;
        often ??= (Counted(Often.Of(Played(), shelf, true), shelf, true), true);
        if (often.Value.Of is not { } all) return "How often it runs is not counted for these sources yet. `puckc uses` counts it.";
        var things = Things(x => x.Page == n.Page && x.Path[1] == n.Path[1]);
        var said = new List<string>();
        foreach (var counted in all) {
            if (Rank(things, counted).Rows is not [var row]) continue;
            // A place that the other count is about says nothing here.
            if (row.All is { Runs: 0, Unknown: 0 } && all.Count > 1) continue;
            var runs = Ran(row.All);
            var often = counted.Reads ? "times while the compiler reads and formats the library" : "times a tick";
            said.Add((runs == "-" ? $"Nobody counted how often it runs{(counted.Reads ? " in the compiler" : "")}" : $"All uses together run {runs} {often}") + (runs != "-" && row.All.Unknown > 0 ? $", without {N(row.All.Unknown)} that nobody counted" : "")
                + (row.Ways.Any(w => w.All.Runs > 0) ? $": {Most(row, 5)}." : "."));
        }
        return said.Count > 0 ? string.Join("\n  ", said) : things.Any(t => t.Uses.Count > 0) ? "None of its uses runs in what was counted." : null;
    }
    (List<Often>? Of, bool Asked)? often;

    /// <summary>Prints the numbers as sources write them, ranked by how often they run, beside what the code makes of them.</summary>
    IReadOnlyList<Diagnostic> Written(IReadOnlyList<string> paths, IReadOnlyList<Often> often, bool upper, int most, Action<string> say) {
        var sources = loaded.SelectMany(l => l).DistinctBy(s => s.Path).Where(s => paths.Count == 0 || !s.Standard || loaded.All(l => l.All(x => x.Standard))).ToList();
        var by = pages.Values.ToLookup(p => p.File, StringComparer.Ordinal);
        if (MadeNumbers.Of(paths, upper, out var made) is { Count: > 0 } wrong) return wrong;
        static string Worth(ulong v) => v < 1_000_000_000_000 ? N((long)v) : $"0x{v:X}";
        IReadOnlyList<int> shapes = [];
        foreach (var one in often) {
            var counted = Front.Count(sources, (source, at) => by[source.Path].FirstOrDefault(p => p.Syntax.Span.Start <= at && at < p.Syntax.Span.End) is { } page ? Runs(one, page, at) : null, out var unread);
            if (shapes.Count == 0) {
                shapes = counted.Shapes;
                say($"{N(counted.Uses)} whole numbers in {N(sources.Count - unread)} files are {N(counted.Rows.Count)} values, and {N(counted.Rows.Count(r => r.All.Count == 1))} of them are written once.");
                say($"Not in it: {N(counted.Fractions)} numbers with a fraction, {N(counted.Wide)} past 64 bits{(unread > 0 ? $", and {unread} files with a mistake" : "")}.");
                say($"`made` is how often the code holds the number after the passes that run before instructions are chosen: {made.Scope}.");
            }
            say("");
            SayHow(one, counted.Rows.Sum(r => (long)r.All.Unknown), say);
            say("");
            say($"{"value",18} {(one.Reads ? "runs a job" : "runs a tick"),12} {"written",8} {"uncounted",10} {"made",7}  spellings");
            foreach (var n in counted.Rows.Take(most)) {
                say($"{Worth(n.Worth),18} {Ran(n.All),12} {N(n.All.Count),8} {(n.All.Unknown > 0 ? N(n.All.Unknown) : ""),10} {N(made.Values.GetValueOrDefault(n.Worth)),7}  {string.Join(", ", n.Ways.OrderByDescending(w => w.All.Count).Take(4).Select(w => $"{w.Text} ({N(w.All.Count)})"))}{(n.Ways.Count > 4 ? $", and {n.Ways.Count - 4} more" : "")}");
            }
        }
        // A number that several constants name is either one thing defined more than once, which wants one definition and
        // other names made of it, or several things that happen to be equal. Only the author knows which; the list shows where to look.
        var named = pages.Values.Where(p => p.Symbol is not null).SelectMany(p => p.Symbol!.Worth.Select(w => (Name: $"{p.Name}.{w.Key}", Worth: w.Value))).Distinct().OrderBy(w => w.Name, StringComparer.Ordinal)
            .GroupBy(w => w.Worth).Where(g => g.Count() > 1).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        if (named.Count > 0) {
            say("");
            say($"The numbers that more than one constant names ({N(named.Count)}). Each constant has its own row under `puckc uses constants`:");
            say($"{"value",18} {"names",8}  constants");
            foreach (var g in named.Take(most)) say($"{g.Key,18} {N(g.Count()),8}  {string.Join(", ", g.Take(6).Select(w => w.Name))}{(g.Count() > 6 ? $", and {g.Count() - 6} more" : "")}");
        }
        made.Say(shapes, most, say);
        return [];
    }
}
