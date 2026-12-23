using System.Collections.Concurrent;

namespace Puck.Compiler;

/// <summary>
/// What the checker written in Puck does with programs that the one in C# refuses, for `puckc both` with files that no program of the checkout has, such as those of
/// <c>cases/refused</c>: each is a program of its own. A checker that takes a wrong program is worse than one that cannot do it yet, so that the command fails then.
/// </summary>
/// <remarks>A stop anywhere may refuse the module. Only messages and edits from Puck count towards the expectations of a case.</remarks>
static class Refusals {
    /// <summary>From the best to the worst that the checker in Puck can do with a mistake.</summary>
    enum Does { Refuses, Stops, Misses, Takes }
    /// <summary>A mistake that C# finds, and what Puck does with it, or null where no checker of a module looks for it, which <paramref name="Why"/> then explains.</summary>
    sealed record Mistake(string File, int Line, string Said, Does? Does, string Why, int At = 0);

    /// <summary>What stopped the checker in Puck: the place in the source, the words, and whether they say that the module is wrong.</summary>
    readonly record struct Stop(int At, string Why) {
        public bool Refuses => Why.StartsWith("not proved", StringComparison.Ordinal);
    }

    // Stops decide whether a module is refused. The second walk can tell several mistakes for a single stop.
    sealed record Answer(List<Stop> Stops, IReadOnlyList<Diagnostic> Messages);

    const string Parser = "found by the parser, which both checkers have", Word = "in a comment", Import = "in a module that imports one with mistakes",
        Around = "between modules, or in the code that is made of one";

    /// <summary>Whether <paramref name="session"/> or what follows it finds the mistakes of a module's code, and which.</summary>
    sealed class Heard {
        readonly HashSet<(Source, string, int)> all = [];
        readonly HashSet<string> silent = new(StringComparer.Ordinal);
        public void Note(ModuleSymbol module, IReadOnlyList<Diagnostic> said) {
            foreach (var d in said) all.Add((d.Source, d.Code, d.Span.Start));
            if (module.Silent is not null) silent.Add(module.Name);
        }
        public bool Has(Diagnostic d, string module) => silent.Contains(module) || all.Contains((d.Source, d.Code, d.Span.Start));
    }

    /// <summary>
    /// Checks each of <paramref name="files"/> as a program with the standard modules that it needs, and says what Puck does with those that C# refuses. Gives those that C# takes,
    /// with the names of their own modules, and whether Puck takes none of the others. <paramref name="named"/> are files to tell all of, and <paramref name="asked"/> has reasons
    /// or `refuses`, `stops`, `misses`, `takes` or `beside`, to list the places of.
    /// </summary>
    public static (List<(Source[] Sources, Compiled Made, string[] Own)> Taken, bool Good) Say(string home, IReadOnlyList<string> files, IReadOnlyCollection<string> named, IReadOnlyList<string> asked, Action<string> say) {
        var programs = files.Select(f => Files.Find([f]).Select(x => Files.Read(home, x)).ToArray()).ToArray();
        // What they share is checked once.
        var shared = new Session { Uncoded = true };
        shared.Check([.. programs.SelectMany(p => p).Where(s => s.Standard).Distinct()]);
        var taken = new ConcurrentBag<(Source[], Compiled, string[])>();
        var mistakes = new ConcurrentBag<Mistake>();
        var cases = new ConcurrentBag<(string File, bool Right, string? Report)>();
        Parallel.For(0, programs.Length, i => {
            var source = programs[i].First(s => s.Path == Path.GetRelativePath(home, files[i]).Replace('\\', '/'));
            var heard = new Heard();
            var session = new Session { Uncoded = true, Rechecks = (module, said, _) => heard.Note(module, said) };
            session.Follow(shared);
            var made = session.Check(programs[i]);
            // Some mistakes only show where code is made.
            if (made.All.Count == 0 && Cases.Speaks(source)) made = new Session().Check(programs[i]);
            var parsed = new Diagnostics();
            using var tree = Front.Parse(source, parsed);
            var answers = new Dictionary<string, Answer>(StringComparer.Ordinal);
            var words = new Diagnostics();
            Answer Ask(string name) {
                if (!answers.TryGetValue(name, out var answer)) answers.Add(name, answer = Check(source, name, made, words));
                return answer;
            }
            if (made.All.Count == 0) taken.Add((programs[i], made, [.. tree.Root.All(SyntaxKind.Module).Select(m => Checker.NameOf(m, 1)!)]));
            else foreach (var m in Judged(tree, parsed.Any, made, heard, Ask)) mistakes.Add(m);
            if (!Cases.Speaks(source)) return;
            // Ask even about items where C# found nothing. Extra messages also fail a case.
            if (parsed.Any) words.AddRange(parsed.All);
            else {
                foreach (var module in tree.Root.All(SyntaxKind.Module)) Ask(Checker.NameOf(module, 1)!);
                Worlds(tree, made.Modules.Values.Select(m => m.Interface), words);
            }
            var said = Group(words);
            var differences = Cases.Differences([source], said);
            // As with check --each, compare remarks too, but only errors need mending.
            Cases.Mend([source], Errors(said), next => Recheck(next[0], made), differences);
            var right = differences.Count == 0;
            var list = named.Contains(source.Path) || !right && asked.Contains("says");
            cases.Add((source.Path, right, list ? $"{source.Path}\nC#:\n{Report(made.Said)}\nPuck:\n{Report(said)}\n{string.Join('\n', differences)}" : null));
        });
        foreach (var item in cases.Where(c => c.Report is not null).OrderBy(c => c.File, StringComparer.Ordinal)) say(item.Report!);
        if (!cases.IsEmpty) say($"Puck says what {cases.Count(c => c.Right)} of {cases.Count} cases expect, including the repairs they ask for (`puckc both <path> says` lists differences)");
        // A program is as bad as the worst that happens to one of its mistakes, and beside this if there is none that a checker of modules finds.
        var all = mistakes.GroupBy(m => m.File).Select(g => (File: g.Key, Worst: g.OrderByDescending(m => m.Does ?? (Does)(-1)).ThenBy(m => m.Line).First(), Of: g.OrderBy(m => m.Line).ToArray())).OrderBy(p => p.File, StringComparer.Ordinal).ToArray();
        bool Wanted(Mistake m) => named.Contains(m.File) || asked.Contains(m.Why) || asked.Contains(m.Does?.ToString().ToLowerInvariant() ?? "beside");
        foreach (var m in all.SelectMany(p => p.Of).Where(m => m.Does == Does.Takes || Wanted(m)))
            say($"{(m.Does switch { Does.Takes => "TAKES  ", Does.Misses => "misses ", Does.Stops => "stops  ", Does.Refuses => "refuses", _ => "beside " })} {m.File}:{m.Line}  {m.Said}{(m.Why.Length > 0 ? $"  |  {(m.At > 0 && m.At != m.Line ? $"line {m.At}: " : "")}{m.Why}" : "")}");
        if (all.Length == 0) return ([.. taken], true);
        (string File, Mistake Worst, Mistake[] Of)[] With(Does? does) => [.. all.Where(p => p.Worst.Does == does)];
        string Reasons(Does? does) => string.Concat(With(does).GroupBy(p => p.Worst.Why).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"\n{g.Count(),5}  {g.Key}  ({string.Join(", ", g.Take(3).Select(p => Path.GetFileNameWithoutExtension(p.File)))})"));
        say($"C# refuses {all.Length} of {files.Count} programs. The checker in Puck");
        say($"  refuses {With(Does.Refuses).Length}, of which {With(Does.Refuses).Count(p => p.Of.Any(m => m.Does == Does.Refuses && m.At != m.Line))} at another line (`puckc both <path> refuses`)");
        say($"  cannot do {With(Does.Stops).Length} yet:{Reasons(Does.Stops)}");
        say($"  stops at something else in {With(Does.Misses).Length}, and says nothing of what is wrong:{Reasons(Does.Misses)}");
        say($"  TAKES {With(Does.Takes).Length}");
        say($"{With(null).Length} are not for a checker of modules, and nobody asked what Puck does with them. What is wrong in them is{Reasons(null)}");
        return ([.. taken], With(Does.Takes).Length == 0);
    }

    static string Report(IReadOnlyList<Diagnostic> said) => said.Count == 0 ? "  (nothing)" : string.Join("\n", said);

    static Diagnostic[] Group(Diagnostics words) => [.. Diagnostic.Once(words.All.OrderBy(d => d.Span.Start))];
    static Diagnostic[] Errors(IEnumerable<Diagnostic> said) => [.. said.Where(d => !d.Remark)];

    // Ask the Puck world checker directly. The surrounding session also adds messages of its own.
    static void Worlds(Tree tree, IEnumerable<ModuleInterface> shown, Diagnostics words) {
        var worlds = tree.Root.Nodes.Where(n => n.Kind is SyntaxKind.World or SyntaxKind.Node).ToArray();
        if (worlds.Length == 0) return;
        var faces = shown.ToDictionary(m => m.Module, m => (ModuleInterface?)m, StringComparer.Ordinal);
        foreach (var module in tree.Root.All(SyntaxKind.Module)) faces.TryAdd(Checker.NameOf(module, 1)!, null);
        var known = Front.Known(faces);
        foreach (var world in worlds) {
            using var declaration = new Front.Declaration(world, known, worlds);
            declaration.Tell(words);
        }
    }

    static IEnumerable<Mistake> Judged(Tree tree, bool wrong, Compiled made, Heard heard, Func<string, Answer> ask) {
        var source = tree.Source;
        var items = tree.Root.Nodes;
        var matched = new HashSet<Diagnostic>();
        foreach (var d in made.All.SelectMany(d => d.Also.Prepend(d))) {
            var line = d.Source.Position(d.Span.Start).Line;
            Mistake Told(Does? does, string why, int at = 0) => new(source.Path, line, $"{d.Code} {d.Problem}", does, why, at);
            if (wrong) { yield return Told(null, Parser); continue; }
            var on = items.FindLastIndex(n => n.Span.Start <= d.Span.Start);
            if (d.Source != source || on < 0) { yield return Told(null, Around); continue; }
            var item = items[on];
            if (item.Kind != SyntaxKind.Module) { yield return Told(null, $"in a `{source.Slice(item.Span).Split(' ')[0]}`, which is no module"); continue; }
            var name = Checker.NameOf(item, 1)!;
            // What a module does not do of its interface is found where its own is made, and said at its name.
            var conforms = item.Has("implements") && item.Token(TokenKind.Name, 1)?.Span == d.Span;
            if (!conforms && !heard.Has(d, name)) { yield return Told(null, d.Code[0] == 'D' ? Word : Around); continue; }
            if (Checker.ImportsOf(item).Any(i => items.Any(o => o.Kind == SyntaxKind.Module && Checker.NameOf(o, 1) == i.Name) && !made.Modules.ContainsKey(i.Name))) { yield return Told(null, Import); continue; }
            var (all, messages) = ask(name);
            if (all.Count == 0) { yield return Told(Does.Takes, ""); continue; }
            var part = item.Nodes.FindLastIndex(n => n.Span.Start <= d.Span.Start);
            // What stands outside of the items, or the whole module, is wrong wherever it stops.
            var here = part < 0 ? all : [.. all.Where(s => item.Nodes.FindLastIndex(n => n.Span.Start <= s.At) == part)];
            // A module that is refused is not taken, whichever item it is that shows it.
            var by = here.Concat(all).Where(s => s.Refuses).Concat(here).Concat(all).First();
            // R011-state-loop has four bad indices in one tick. Match each message once, before grouping
            // repeated names. Where the checker has no message for this error, keep the original stop.
            var at = source.Position(Math.Min(by.At, source.Text.Length)).Line;
            if (by.Refuses) {
                foreach (var message in messages) {
                    if (message.Remark || message.Code != d.Code) continue;
                    var reported = source.Position(message.Span.Start).Line;
                    if (reported != line || !matched.Add(message)) continue;
                    at = reported;
                    break;
                }
            }
            yield return Told(by.Refuses ? Does.Refuses : here.Count > 0 ? Does.Stops : Does.Misses, by.Why, at);
        }
    }

    /// <summary>All that stops the checker in Puck in the module <paramref name="name"/> with its tests, or nothing if it takes that.</summary>
    static Answer Check(Source source, string name, Compiled made, Diagnostics words, Dictionary<string, ModuleInterface>? repaired = null) {
        using var tree = Both.Only(source, name);
        var local = new Diagnostics();
        var shown = repaired?.Values.AsEnumerable() ?? made.Modules.Values.Where(o => o.Name != name).Select(o => o.Interface);
        var (_, face, why, at, stops, _, _) = Front.Checked(tree, [.. shown], names => Bodies.Lent(names, other => made.Modules.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null), tests: true, said: local, interfaces: made.Interfaces.Values);
        // Only blanked the other modules. Convert byte offsets with that tree, but group and edit the original source.
        words.AddRange([.. local.All.Select(d => d with { Source = source })]);
        if (repaired is not null && why is null) repaired[name] = ModuleInterface.Decode(face);
        List<Stop> all = [.. stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(s => new Stop(tree.At(int.Parse(s[1])), s[2]))];
        if (all.Count == 0 && why is not null) all.Add(new(tree.At(at), why));
        return new(all, local.All);
    }

    /// <summary>Check the edited file in import order. A repaired declaration may change what the next module sees.</summary>
    static (IReadOnlyList<Diagnostic>, string?) Recheck(Source source, Compiled made) {
        var words = new Diagnostics();
        using var tree = Front.Parse(source, words);
        if (words.Any) return (Errors(Group(words)), null);
        var left = tree.Root.All(SyntaxKind.Module).ToList();
        var names = left.Select(m => Checker.NameOf(m, 1)!).ToHashSet(StringComparer.Ordinal);
        var shown = made.Modules.Values.Where(m => !names.Contains(m.Name)).ToDictionary(m => m.Name, m => m.Interface, StringComparer.Ordinal);
        string? stopped = null;
        while (left.Count > 0) {
            var at = left.FindIndex(m => Checker.ImportsOf(m).All(i => !names.Contains(i.Name) || shown.ContainsKey(i.Name)));
            if (at < 0) return (Errors(Group(words)), stopped ?? "unresolved imports");
            var name = Checker.NameOf(left[at], 1)!;
            left.RemoveAt(at);
            var stops = Check(source, name, made, words, shown).Stops;
            if (stops.Count > 0) stopped ??= stops[0].Why;
        }
        Worlds(tree, shown.Values, words);
        return (Errors(Group(words)), stopped);
    }
}
