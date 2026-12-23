using System.Collections.Concurrent;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// `puckc both`: runs the checker written in Puck beside the one in C# over the compiler's own source, or over the modules under given paths, and says of each function whether both give the same code. A saved comparison can stand in for the original checker.
/// </summary>
static partial class Both {
    enum Sort { Same, Other, Stopped, Wrong }
    sealed record Row(string Module, string Function, Sort Sort, string Why, string At);
    /// <summary>A program with all that its modules import, checked in C#, and the names of the modules to compare.</summary>
    sealed record Compared(Source[] Sources, Answer Made, HashSet<string> Ours) {
        public IReadOnlyDictionary<string, ModuleProduct> All => Made.Modules;
    }

    /// <summary>The reason of functions that C# makes and that the checker in Puck does not name: the item that they stand for is not for it yet.</summary>
    const string OfItem = "never reached: made of an item that stopped";

    /// <summary>What <paramref name="asked"/> names as files and directories.</summary>
    static string[] Paths(string home, IReadOnlyList<string> asked) =>
        [.. asked.Where(a => !IsName(a)).Select(a => (Said: a, Path: Path.GetFullPath(a, home)))
            // The rest are words that say what to tell. One that is written as a path is a mistake in one.
            .Where(a => Path.Exists(a.Path) || !a.Said.Contains(' ') && (a.Said.Contains('/') || a.Said.EndsWith(".puck", StringComparison.Ordinal))).Select(a => a.Path)];

    /// <summary>Whether this is the name of a module, which begins with a capital, and no path, which can begin with that of a drive.</summary>
    static bool IsName(string asked) => char.IsUpper(asked[0]) && !Path.IsPathRooted(asked);

    static bool Lies(string file, string path) => file == path || file.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>The modules that <paramref name="asked"/> names, by themselves or with a function.</summary>
    static HashSet<string> Named(IReadOnlyList<string> asked) => [.. asked.Where(IsName).Select(a => a.Split('.')[0])];

    /// <summary>
    /// The programs to compare, checked in C#: the compiler's own modules and all that they import, or without what they import the modules under the paths among
    /// <paramref name="asked"/>, each once. Where <paramref name="asked"/> names modules it is these alone. Or null, with what is wrong in them or not there. With
    /// <paramref name="alone"/> the caller looks at the files that are programs of their own itself, so that a path with nothing else is there too.
    /// </summary>
    static List<Compared>? Checked(string home, IReadOnlyList<string> asked, Answers answers, Action<string> say, bool alone = false) {
        var (paths, named) = (Paths(home, asked), Named(asked));
        var all = new List<Compared>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<IReadOnlyList<string>> programs = paths.Length + named.Count == 0 ? [[Path.Combine(home, "src", "compiler"), Path.Combine(home, "src", "std")]] : Programs.All(home);
        foreach (var program in programs) {
            if (named.Count > 0 && seen.IsSupersetOf(named)) break;
            var files = Files.Find(program);
            if (paths.Length > 0 && !files.Any(f => paths.Any(p => Lies(f, p)) && !seen.Contains(f))) continue;
            var root = Files.Root(files);
            Source[] sources = [.. files.Select(f => Files.Read(root, f))];
            if (named.Count > 0) sources = Planting.Needed(sources, m => named.Contains(m));
            if (sources.Length == 0) continue;
            var made = answers.Check(sources);
            if (!made.Product.Succeeded) {
                foreach (var d in made.Product.Diagnostics.Take(5)) say(d.ToString());
                return null;
            }
            var ours = new HashSet<string>(StringComparer.Ordinal);
            void Take(string name) {
                if (!made.Modules.TryGetValue(name, out var m) || !ours.Add(name)) return;
                using var tree = Front.Parse(m.Source!, new Diagnostics());
                foreach (var import in Checker.ImportsOf(tree.Root.All(SyntaxKind.Module).First(n => n.Name(1) == name))) Take(import.Name);
            }
            foreach (var m in made.Modules.Values) {
                if (named.Count > 0) {
                    if (named.Contains(m.Name) && seen.Add(m.Name)) ours.Add(m.Name);
                } else if (paths.Length == 0) {
                    if (m.Source!.Path.Replace('\\', '/').Contains("compiler/", StringComparison.Ordinal)) Take(m.Name);
                } else if (Path.GetFullPath(m.Source!.Path, root) is var file && paths.Any(p => Lies(file, p)) && seen.Add(file)) {
                    ours.Add(m.Name);
                }
            }
            all.Add(new(sources, made, ours));
        }
        // To compare nothing would look as if all of it were the same.
        string[] none = [.. named.Where(n => !seen.Contains(n) && !(alone && Alone(home, paths).Length > 0)), .. paths.Where(p => named.Count == 0 && !seen.Any(f => Lies(f, p)) && !(alone && Path.Exists(p) && Alone(home, [p]).Length > 0))];
        if (none.Length > 0) say($"there is no module {string.Join(", ", none)} here");
        return none.Length > 0 ? null : all;
    }

    /// <summary>The files under <paramref name="paths"/> that no program of the checkout has. Each is a program of its own, such as a case.</summary>
    static string[] Alone(string home, string[] paths) => paths.Length == 0 ? [] : [.. Files.Given(paths).Except(Programs.All(home).SelectMany(Files.Given))];

    /// <summary>Those of <paramref name="files"/> that can be read, and says of the others why not: one that is too long is refused before any checker sees it.</summary>
    static string[] Readable(string home, string[] files, Action<string> say) => [.. files.Where(f => {
        try {
            Files.Read(home, f);
            return true;
        } catch (Refusal e) {
            say($"not read: {e.Code}: {e.Text}");
            return false;
        }
    })];

    /// <summary>The functions that somebody looked at and that stay other than in C#, since what Puck makes of them is right and as good or better.</summary>
    static HashSet<string> Kept(string home) => [.. File.ReadLines(Path.Combine(home, "spec", "kept.txt")).Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0)];

    /// <summary>Whether this is the code of an `example`, a `property` or a `workload`, or of a block in one.</summary>
    static bool IsTest(string function) => function.Split('\'') is [_, .. var parts] && parts.Any(p => p is "example" or "property" || p.StartsWith("workload", StringComparison.Ordinal));


    /// <summary>
    /// The file <paramref name="source"/> with the module or interface <paramref name="name"/> as its only one, which is all that the checker in Puck looks at. Only blanks stand in the
    /// place of the others, so that each byte stays where it is.
    /// </summary>
    internal static Tree Only(Source source, string name) {
        var whole = Front.Parse(source, new Diagnostics());
        var others = whole.Root.Nodes.Where(n => n.Kind is SyntaxKind.Module or SyntaxKind.Interface && n.Name(1) != name).Select(n => n.Span).ToArray();
        if (others.Length == 0) return whole;
        var text = source.Text.ToCharArray();
        foreach (var span in others) for (var i = span.Start; i < span.End; i++) if (text[i] is not ('\n' or '\r')) text[i] = ' ';
        whole.Dispose();
        return Front.Parse(source.WithText(new string(text)), new Diagnostics());
    }

    /// <summary>Keeps in <paramref name="shelf"/> all that C# gives. A process that reads sources with code on trial must not write there: what is kept is named by the compiler alone.</summary>
    public static bool Ready(string home, IReadOnlyList<string> asked, Shelf shelf, Action<string> say) {
        if (Checked(home, asked, From(shelf), say, alone: true) is null) return false;
        shelf.Write();
        return true;
    }

    /// <param name="asked">Modules to tell all of, reasons to list the places of, `Module.function` for its code in both, `other` for the functions that differ but those of <c>spec/kept.txt</c>, `kept` for these, `same` for those that do not differ, `marks` for the steps that stand for another statement, or `whole` for the modules of which all is the same or stands in <c>spec/kept.txt</c>. Nothing asks for the sums. Files and directories are what to compare instead of the compiler. Of files that are programs of their own and that C# refuses, <see cref="Refusals"/> says what Puck does.</param>
    /// <returns>Whether C# takes the modules to compare, and Puck gives only valid PIR and takes no program that C# refuses.</returns>
    public static bool Say(string home, IReadOnlyList<string> asked, Answers reference, Action<string> say) {
        var paths = Paths(home, asked);
        if (Checked(home, asked, reference, say, alone: true) is not { } programs) return false;
        asked = [.. asked.Where(a => IsName(a) || !Path.Exists(Path.GetFullPath(a, home)))];
        var safe = true;
        if (Readable(home, Alone(home, paths), say) is { Length: > 0 } alone) {
            (var taken, safe) = Refusals.Say(reference, home, alone, [.. paths.Where(File.Exists).Select(p => Path.GetRelativePath(home, p).Replace('\\', '/'))], asked, say);
            programs.AddRange(taken.Select(t => new Compared(t.Sources, t.Made, [.. t.Own])));
            if (Named(asked).Where(n => !programs.Any(p => p.Ours.Contains(n))).ToArray() is { Length: > 0 } none) {
                say($"there is no module {string.Join(", ", none)} here");
                return false;
            }
            if (programs.Count == 0) return safe;
        }
        var kept = Kept(home);
        var rows = new ConcurrentBag<Row>();
        // The modules of which all is the same or stands in spec/kept.txt, and whether something of that is there.
        var whole = new ConcurrentBag<(string Name, bool Keeps)>();
        var times = new ConcurrentDictionary<string, TimeSpan>(StringComparer.Ordinal);
        var unasked = new ConcurrentBag<string>();
        // Of each module with a `state`, whether both lay it out alike.
        var lays = new ConcurrentBag<bool>();
        // Of each whole module, whether private and test signatures agree byte-for-byte.
        var privates = new ConcurrentBag<bool>();
        // Of each whole module, whether script wait positions agree.
        var waitChecks = new ConcurrentBag<bool>();
        // Of each whole module, whether script start/stop edges agree.
        var startChecks = new ConcurrentBag<bool>();
        // Of each whole module with passes, whether pass metadata agrees.
        var passChecks = new ConcurrentBag<bool>();
        // Of each version specialized with a world's numbers, whether all checks agree.
        var versionChecks = new ConcurrentBag<bool>();
        var versionRows = new ConcurrentBag<Row>();
        // Of each function with explanation marks, if requested, whether explained PIR matches C#.
        var explainedRows = new ConcurrentBag<(string Module, string Function, string? Diff)>();
        var unexplained = new ConcurrentBag<string>();
        var answers = new ConcurrentBag<string>();
        // Of each function with the same code, if somebody asks, how many steps it has and which of them stand for another statement in Puck.
        var marked = new ConcurrentBag<(string Module, string Function, (int Steps, string[] Other) Marks)>();
        // Of each function that is no test, what C# says of it as a whole, and the fields that are other in Puck, or null where they are not known.
        var together = new ConcurrentBag<(Heading Says, string[]? Fields)>();
        // Before the clock runs, or threads that begin together each write all of them.
        Parallel.ForEach(programs.SelectMany(p => p.All.Values), m => _ = m.Interface.Encoded);
        // Of each module how many names stand for the same in both, and how many there are in C#.
        var names = new ConcurrentBag<(int Same, int All, int More)>();
        // Functions that Puck makes and C# does not.
        var more = new ConcurrentBag<string>();
        // Of each module that reads something of others that is other in Puck, what that is, and what it changes there.
        var (chain, chained) = (new Chain(), new ConcurrentBag<(string Module, string By, string? Apart)>());
        Parallel.ForEach(programs.SelectMany(p => p.Ours.Select(name => (p.Made, name))), one => {
            var (all, name) = (one.Made.Modules, one.name);
            var m = all[name];
            using var tree = Only(m.Source!, name);
            ModuleInterface[] others = [.. all.Values.Where(o => o.Name != name).Select(o => o.Interface)];
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            const Front.Asked everything = Front.Asked.Tests | Front.Asked.Signatures | Front.Asked.Names | Front.Asked.Waits | Front.Asked.Starts | Front.Asked.Passes;
            string[]? lent = null;
            var checkedAll = Front.Checked(tree, others, names => Bodies.Lent(lent = names, other => all.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null), asked: everything, interfaces: one.Made.Interfaces.Values, before: one.Made.Before(name));
            var (text, face, why, where, stops, layout, marks, signatures, notes, scriptWaits, scriptStarts, passShapes) = (checkedAll.Pir, checkedAll.Interface, checkedAll.Why, checkedAll.At, checkedAll.Stops, checkedAll.Layout, checkedAll.Marks, checkedAll.Signatures, checkedAll.Names, checkedAll.Waits, checkedAll.Starts, checkedAll.Passes);
            times[name] = System.Diagnostics.Stopwatch.GetElapsedTime(start);
            if (chain.Again(tree, one.Made.Product, everything, lent, before: one.Made.Before(name)) is var (again, by)) {
                var apart = Unlike(checkedAll, again);
                chained.Add((name, by, apart));
                if (apart is not null) rows.Add(new(name, "", Sort.Other, $"with {by} as Puck makes it: {apart}", m.Source!.Path));
            }
            answers.Add($"{name} {Bodies.Hash($"{text}\n{Convert.ToHexString(face)}\n{Convert.ToHexString(layout)}\n{Convert.ToHexString(signatures)}\n{stops}\n{why}")}");
            var original = one.Made.Of(name);
            var (theirs, beside) = (original.Functions(false), original.Functions(true));
            var meant = original.Names;
            var noted = notes.ToHashSet();
            names.Add((meant.Count(noted.Contains), meant.Count, noted.Count(r => !meant.Contains(r))));
            if (asked.Contains("names")) {
                foreach (var r in meant.Where(r => !noted.Contains(r)).Select(r => (Of: "C#  ", Name: r)).Concat(notes.Where(r => !meant.Contains(r)).Select(r => (Of: "Puck", Name: r))).OrderBy(r => r.Name.At.Start)) {
                    say($"{r.Of} {m.Source!.Path}:{m.Source.Position(r.Name.At.Start).Line} `{m.Source.Slice(r.Name.At)}` in {r.Name.Owner}: {r.Name.Use} {r.Name.Module}.{r.Name.Name} {r.Name.Member}");
                }
            }
            string At(int at) => $"{m.Source!.Path}:{m.Source.Position(Math.Min(at, m.Source.Text.Length)).Line}";
            // The blocks written in a function are functions of their own, which stand behind it.
            string With(string f) => string.Join("\n\n", theirs.Where(t => t.Key == f || t.Key.StartsWith(f + "'block", StringComparison.Ordinal)).Select(t => t.Value));
            var stopped = stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToArray();
            foreach (var s in stopped.Where(s => s[0].Length > 0 && theirs.ContainsKey(s[0])).DistinctBy(s => s[0])) rows.Add(new(name, s[0], Sort.Stopped, s[2], At(int.Parse(s[1]))));
            foreach (var s in stopped.Where(s => !theirs.ContainsKey(s[0]))) rows.Add(new(name, "", Sort.Stopped, s[2], At(int.Parse(s[1]))));
            foreach (var s in stopped.Where(s => asked.Contains($"{name}.{s[0]}") && theirs.ContainsKey(s[0])).DistinctBy(s => s[0])) say($"{name}.{s[0]} in C#:\n{With(s[0])}\n\n{name}.{s[0]} stops: {s[2]}");
            // What stopped behind all functions, such as in a type of the interface, has no function to be told of.
            if (why is not null && stopped.Length == 0) rows.Add(new(name, "", Sort.Stopped, why, At((int)where)));
            // A module is whole by its functions, whatever its tests do.
            if (stopped.Length > 0 && stopped.All(s => IsTest(s[0]))) why = null;
            // A world and a node have no other checker than the one in Puck.
            foreach (var other in tree.Root.Nodes.Where(n => n.Kind is not (SyntaxKind.Module or SyntaxKind.World or SyntaxKind.Node))) unasked.Add(m.Source!.Slice(other.Span).Split(' ')[0]);
            var (good, keeps) = (true, false);
            if (tree.Root.All(SyntaxKind.Module).First().Child(SyntaxKind.State) is not null) {
                // The layout says what the state begins with too.
                var isLaid = layout.AsSpan().SequenceEqual(m.State.Encode());
                lays.Add(isLaid);
                if (layout.Length == 0) unasked.Add("layout of a `state`");
                else if (!isLaid) rows.Add(new(name, "", Sort.Other, $"the layout of its `state` differs {Apart(m.State, layout)}", m.Source!.Path));
                good = isLaid;
            }
            var taken = text.Split("\n}\n").Select(t => t.Trim('\n')).Where(t => t.Contains("fn @", StringComparison.Ordinal)).ToDictionary(t => t[(t.IndexOf("fn @", StringComparison.Ordinal) + 4)..].Split('(')[0].Trim(), t => t[t.IndexOf("fn @", StringComparison.Ordinal)..], StringComparer.Ordinal);
            // A test that stopped changes nothing for the functions.
            var (made, wrong) = Valid(text, marks, why is null, f => theirs.TryGetValue(f, out var his) || beside.TryGetValue(f, out his) ? Parser.Parse($"{text.Split('\n')[0]}\n{Empty(his)}").Functions[0] : null, name => theirs.Values.Any(t => t.Contains($"address @{name}\n", StringComparison.Ordinal)));
            foreach (var (f, fault) in wrong) rows.Add(new(name, f, Sort.Wrong, fault, m.Source!.Path));
            if (wrong.Count > 0) good = false;
            // The text of a function names a table and says none of its numbers.
            foreach (var apart in Beside(original, made)) {
                rows.Add(new(name, "", Sort.Other, apart, m.Source!.Path));
                good = false;
            }
            var said = Headings(made, why is null);
            Dictionary<string, Function>? unpassed = null;
            foreach (var (f, code) in taken) {
                if (!theirs.TryGetValue(f, out var wanted)) {
                    // Versions that only tests ask for stand beside the module in C#.
                    if (!beside.ContainsKey(f) && !IsPart(f)) more.Add($"{name}.{f}");
                    continue;
                }
                if (asked.Contains($"{name}.{f}")) say($"{name}.{f} in C#:\n{wanted}\n\n{name}.{f} in Puck:\n{code}");
                var ((his, bare), (_, own)) = (Header(wanted), Header(code.TrimEnd('\n', '}')));
                if (wrong.ContainsKey(f)) continue;
                // How deep a cycle goes is only known where all of the module is.
                string[]? fields = !said.TryGetValue(f, out var ours) || why is not null && his.Depth > 0 ? null : [.. his.Unlike(ours)];
                if (!IsTest(f)) together.Add((his, fields));
                var differs = string.Join("\n", new[] { fields is { Length: > 0 } ? string.Join(", ", fields) : null, Differs(bare, own) }.OfType<string>()) is { Length: > 0 } both ? both : null;
                if (differs is not null && !IsTest(f)) {
                    if (kept.Contains($"{name}.{f}")) keeps = true;
                    else good = false;
                }
                rows.Add(new(name, f, differs is null ? Sort.Same : Sort.Other, differs ?? "", m.Source!.Path));
                if (differs is null && asked.Contains("marks") && !IsMade(f)) {
                    unpassed ??= original.Main.Functions.Concat(original.All.Functions).DistinctBy(x => x.Name).ToDictionary(x => x.Name, StringComparer.Ordinal);
                    if (unpassed.TryGetValue(f, out var whose)) marked.Add((name, f, Unlike(m.Source!, whose, made.Functions.First(x => x.Name == f))));
                }
            }
            foreach (var (f, code) in theirs.Where(t => IsTest(t.Key) && !taken.ContainsKey(t.Key) && !stopped.Any(s => s[0] == t.Key))) {
                rows.Add(new(name, f, Sort.Stopped, "tests that it does not see", m.Source!.Path));
                if (asked.Contains($"{name}.{f}")) say($"{name}.{f} in C#:\n{code}\n\n{name}.{f} is not seen");
            }
            // Nothing may be left out in silence: what C# makes and Puck neither gives nor says anything of is not taken.
            var told = taken.Keys.Concat(stopped.Select(s => s[0])).ToHashSet(StringComparer.Ordinal);
            foreach (var f in theirs.Keys.Where(f => !IsTest(f) && !told.Contains(f) && !(f.Split('\'')[0] is var whole && whole != f && theirs.ContainsKey(whole)))) rows.Add(new(name, f, Sort.Stopped, OfItem, m.Source!.Path));
            // Also where a function differs, or what is wrong in the interface would hide behind that.
            if (why is null) {
                if (!m.Interface.Encode().AsSpan().SequenceEqual(face)) rows.Add(new(name, "", Sort.Other, $"the interface differs {Apart(m.Interface, face)}", m.Source!.Path));
                else if (good) whole.Add((name, keeps));
            }
            if (why is null && stopped.Length == 0) {
                var expectedPrivate = m.Internals!;
                var samePrivate = expectedPrivate.Encode().AsSpan().SequenceEqual(signatures);
                privates.Add(samePrivate);
                if (!samePrivate) rows.Add(new(name, "", Sort.Other, $"the private and test signatures differ {Apart(expectedPrivate, signatures)}", m.Source!.Path));
                var (expectedWaits, expectedStarts) = original.Scripts;
                var sameWaits = SameWaits(expectedWaits, scriptWaits);
                waitChecks.Add(sameWaits);
                if (!sameWaits) rows.Add(new(name, "", Sort.Other, $"the script waits differ (C# {expectedWaits.Length}, Puck {scriptWaits.Length})", m.Source!.Path));
                (string From, string[] To)[] gotStarts = [.. scriptStarts.Select(s => (s.From.Length == 0 ? "" : $"{name}.{s.From}", To: s.To.Select(t => $"{name}.{t}").ToArray()))];
                var sameStarts = SameStarts(expectedStarts, gotStarts);
                startChecks.Add(sameStarts);
                if (!sameStarts) rows.Add(new(name, "", Sort.Other, $"the script starts differ (C# {FormatStarts(expectedStarts)}, Puck {FormatStarts(gotStarts)})", m.Source!.Path));
                var expectedPasses = PassShapesOf(m, original.Main);
                if (expectedPasses.Length > 0 || passShapes.Length > 0) {
                    var samePasses = SamePasses(expectedPasses, passShapes);
                    passChecks.Add(samePasses);
                    if (!samePasses) rows.Add(new(name, "", Sort.Other, $"the passes differ {Apart(expectedPasses, passShapes)}", m.Source!.Path));
                }
                var csExp = asked.Contains("explained") ? original.Explained() : null;
                if (asked.Contains("explained") && csExp is null) unexplained.Add(name);
                if (csExp is not null) {
                    var exp = Front.Checked(tree, others, names => Bodies.Lent(names, other => all.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null), asked: Front.Asked.Explained | Front.Asked.Waits, interfaces: one.Made.Interfaces.Values, before: one.Made.Before(name));
                    if (exp.Why is null && exp.Stops.Length == 0) {
                        var puckExp = Marked(Parser.Parse(exp.Pir), exp.Marks);
                        Verifier.Verify(puckExp);
                        var puckBy = puckExp.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
                        foreach (var cf in csExp.Functions) {
                            if (!puckBy.TryGetValue(cf.Name, out var pf)) {
                                explainedRows.Add((name, cf.Name, "missing in Puck explained PIR"));
                                continue;
                            }
                            var (_, his) = Header(Printer.Print(new Module(name, [], [cf])).Split("fn @", 2)[1] is var h ? "fn @" + h.TrimEnd('\n', '}') : "");
                            var (_, own) = Header(Printer.Print(new Module(name, [], [pf])).Split("fn @", 2)[1] is var o ? "fn @" + o.TrimEnd('\n', '}') : "");
                            explainedRows.Add((name, cf.Name, Differs(his, own)));
                        }
                    } else {
                        explainedRows.Add((name, "", $"stopped: {exp.Why ?? exp.Stops}"));
                    }
                }
            }
        });
        Parallel.ForEach(programs.SelectMany(p => p.Made.Versions.Where(v => p.Ours.Contains(v.Product.Name)).Select(v => (p.Made, Version: v))), one => {
            var (all, v) = (one.Made.Modules, one.Version);
            var m = v.Product;
            var name = m.Name;
            var label = $"{name}({v.World}.{v.Instance})";
            using var tree = Only(m.Source!, name);
            ModuleInterface[] others = [.. all.Values.Where(o => o.Name != name).Select(o => o.Interface)];
            var checkedAll = Front.Checked(tree, others, names => Bodies.Lent(names, other => all.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null), asked: Front.Asked.Signatures | Front.Asked.Names | Front.Asked.Waits | Front.Asked.Starts | Front.Asked.Passes, interfaces: one.Made.Interfaces.Values, given: v.Numbers, before: one.Made.Before(name));
            var (text, face, why, where, stops, layout, marks, signatures, notes, scriptWaits, scriptStarts, passShapes) = (checkedAll.Pir, checkedAll.Interface, checkedAll.Why, checkedAll.At, checkedAll.Stops, checkedAll.Layout, checkedAll.Marks, checkedAll.Signatures, checkedAll.Names, checkedAll.Waits, checkedAll.Starts, checkedAll.Passes);
            answers.Add($"{label} {Bodies.Hash($"{text}\n{Convert.ToHexString(face)}\n{Convert.ToHexString(layout)}\n{Convert.ToHexString(signatures)}\n{stops}\n{why}")}");
            var original = v.Original.Value;
            var (theirs, beside) = (original.Functions(false), original.Functions(true));
            var meant = original.Names;
            var noted = notes.ToHashSet();
            names.Add((meant.Count(noted.Contains), meant.Count, noted.Count(r => !meant.Contains(r))));
            if (asked.Contains("names")) {
                foreach (var r in meant.Where(r => !noted.Contains(r)).Select(r => (Of: "C#  ", Name: r)).Concat(notes.Where(r => !meant.Contains(r)).Select(r => (Of: "Puck", Name: r))).OrderBy(r => r.Name.At.Start)) {
                    say($"{r.Of} {label} {m.Source!.Path}:{m.Source.Position(r.Name.At.Start).Line} `{m.Source.Slice(r.Name.At)}` in {r.Name.Owner}: {r.Name.Use} {r.Name.Module}.{r.Name.Name} {r.Name.Member}");
                }
            }
            string At(int at) => $"{m.Source!.Path}:{m.Source.Position(Math.Min(at, m.Source.Text.Length)).Line}";
            var stopped = stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToArray();
            var ok = why is null && stopped.Length == 0;
            foreach (var s in stopped) versionRows.Add(new(label, s[0].Length > 0 && theirs.ContainsKey(s[0]) ? s[0] : "", Sort.Stopped, s[2], At(int.Parse(s[1]))));
            if (why is not null && stopped.Length == 0) versionRows.Add(new(label, "", Sort.Stopped, why, At(where)));
            if (tree.Root.All(SyntaxKind.Module).First().Child(SyntaxKind.State) is not null) {
                var isLaid = layout.AsSpan().SequenceEqual(m.State.Encode());
                if (!isLaid) {
                    ok = false;
                    versionRows.Add(new(label, "", Sort.Other, $"the layout of its `state` differs {Apart(m.State, layout)}", m.Source!.Path));
                }
            }
            var taken = text.Split("\n}\n").Select(t => t.Trim('\n')).Where(t => t.Contains("fn @", StringComparison.Ordinal)).ToDictionary(t => t[(t.IndexOf("fn @", StringComparison.Ordinal) + 4)..].Split('(')[0].Trim(), t => t[t.IndexOf("fn @", StringComparison.Ordinal)..], StringComparer.Ordinal);
            var (made, wrong) = Valid(text, marks, why is null, f => theirs.TryGetValue(f, out var his) || beside.TryGetValue(f, out his) ? Parser.Parse($"{text.Split('\n')[0]}\n{Empty(his)}").Functions[0] : null, n => theirs.Values.Any(t => t.Contains($"address @{n}\n", StringComparison.Ordinal)));
            foreach (var (f, fault) in wrong) {
                ok = false;
                versionRows.Add(new(label, f, Sort.Wrong, fault, m.Source!.Path));
            }
            foreach (var apart in Beside(original, made)) {
                ok = false;
                versionRows.Add(new(label, "", Sort.Other, apart, m.Source!.Path));
            }
            var said = Headings(made, why is null);
            foreach (var (f, code) in taken) {
                if (!theirs.TryGetValue(f, out var wanted)) continue;
                if (asked.Contains($"{name}.{f}")) say($"{label}.{f} in C#:\n{wanted}\n\n{label}.{f} in Puck:\n{code}");
                if (wrong.ContainsKey(f)) continue;
                var ((his, bare), (_, own)) = (Header(wanted), Header(code.TrimEnd('\n', '}')));
                string[]? fields = !said.TryGetValue(f, out var ours) || why is not null && his.Depth > 0 ? null : [.. his.Unlike(ours)];
                var differs = string.Join("\n", new[] { fields is { Length: > 0 } ? string.Join(", ", fields) : null, Differs(bare, own) }.OfType<string>()) is { Length: > 0 } both ? both : null;
                if (differs is not null && !IsTest(f) && !kept.Contains($"{name}.{f}")) ok = false;
                versionRows.Add(new(label, f, differs is null ? Sort.Same : Sort.Other, differs ?? "", m.Source!.Path));
            }
            var told = taken.Keys.Concat(stopped.Select(s => s[0])).ToHashSet(StringComparer.Ordinal);
            foreach (var f in theirs.Keys.Where(f => !IsTest(f) && !told.Contains(f) && !(f.Split('\'')[0] is var w && w != f && theirs.ContainsKey(w)))) {
                ok = false;
                versionRows.Add(new(label, f, Sort.Stopped, OfItem, m.Source!.Path));
            }
            if (why is null && !m.Interface.Encode().AsSpan().SequenceEqual(face)) {
                ok = false;
                versionRows.Add(new(label, "", Sort.Other, $"the interface differs {Apart(m.Interface, face)}", m.Source!.Path));
            }
            if (why is null && stopped.Length == 0) {
                var expectedPrivate = m.Internals!;
                if (!expectedPrivate.Encode().AsSpan().SequenceEqual(signatures)) {
                    ok = false;
                    versionRows.Add(new(label, "", Sort.Other, $"the private and test signatures differ {Apart(expectedPrivate, signatures)}", m.Source!.Path));
                }
                var (expectedWaits, expectedStarts) = original.Scripts;
                if (!SameWaits(expectedWaits, scriptWaits)) {
                    ok = false;
                    versionRows.Add(new(label, "", Sort.Other, $"the script waits differ (C# {expectedWaits.Length}, Puck {scriptWaits.Length})", m.Source!.Path));
                }
                (string From, string[] To)[] gotStarts = [.. scriptStarts.Select(s => (s.From.Length == 0 ? "" : $"{name}.{s.From}", To: s.To.Select(t => $"{name}.{t}").ToArray()))];
                if (!SameStarts(expectedStarts, gotStarts)) {
                    ok = false;
                    versionRows.Add(new(label, "", Sort.Other, $"the script starts differ (C# {FormatStarts(expectedStarts)}, Puck {FormatStarts(gotStarts)})", m.Source!.Path));
                }
                var expectedPasses = PassShapesOf(m, original.Main);
                if ((expectedPasses.Length > 0 || passShapes.Length > 0) && !SamePasses(expectedPasses, passShapes)) {
                    ok = false;
                    versionRows.Add(new(label, "", Sort.Other, $"the passes differ {Apart(expectedPasses, passShapes)}", m.Source!.Path));
                }
                var csExp = asked.Contains("explained") ? original.Explained() : null;
                if (asked.Contains("explained") && csExp is null) unexplained.Add(label);
                if (csExp is not null) {
                    var exp = Front.Checked(tree, others, names => Bodies.Lent(names, other => all.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null), asked: Front.Asked.Explained | Front.Asked.Waits, interfaces: one.Made.Interfaces.Values, given: v.Numbers, before: one.Made.Before(name));
                    if (exp.Why is null && exp.Stops.Length == 0) {
                        var puckExp = Marked(Parser.Parse(exp.Pir), exp.Marks);
                        Verifier.Verify(puckExp);
                        var puckBy = puckExp.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
                        foreach (var cf in csExp.Functions) {
                            if (!puckBy.TryGetValue(cf.Name, out var pf)) {
                                explainedRows.Add((label, cf.Name, "missing in Puck explained PIR"));
                                continue;
                            }
                            var (_, his) = Header(Printer.Print(new Module(name, [], [cf])).Split("fn @", 2)[1] is var h ? "fn @" + h.TrimEnd('\n', '}') : "");
                            var (_, own) = Header(Printer.Print(new Module(name, [], [pf])).Split("fn @", 2)[1] is var o ? "fn @" + o.TrimEnd('\n', '}') : "");
                            explainedRows.Add((label, cf.Name, Differs(his, own)));
                        }
                    } else {
                        explainedRows.Add((label, "", $"stopped: {exp.Why ?? exp.Stops}"));
                    }
                }
            }
            versionChecks.Add(ok);
        });
        if (asked.Contains("explained")) {
            foreach (var (module, function, diff) in explainedRows.Where(o => o.Diff is not null).OrderBy(o => o.Module, StringComparer.Ordinal).ThenBy(o => o.Function, StringComparer.Ordinal))
                say($"EXPLAINED {module}.{function}  {diff}");
            say($"explained PIR checked for {explainedRows.Count} functions, {explainedRows.Count(o => o.Diff is null)} identical, {explainedRows.Count(o => o.Diff is not null)} differ");
            if (!unexplained.IsEmpty) say($"C# makes no explained PIR of {unexplained.Count} modules: {string.Join(", ", unexplained.Order(StringComparer.Ordinal))}");
        }
        if (asked.Contains("marks")) {
            foreach (var (module, function, (_, other)) in marked.Where(o => o.Marks.Other.Length > 0).OrderBy(o => o.Module, StringComparer.Ordinal).ThenBy(o => o.Function, StringComparer.Ordinal))
                say($"MARKS {module}.{function}  {other.Length} steps: {string.Join("; ", other.Take(4))}");
            say($"of {marked.Sum(o => o.Marks.Steps)} steps in {marked.Count} functions with the same code, {marked.Sum(o => o.Marks.Other.Length)} in {marked.Count(o => o.Marks.Other.Length > 0)} functions stand for another statement than in C#");
        }
        // The interfaces that these modules implement, each as a file on its own.
        var declared = programs.SelectMany(p => p.Ours.Select(name => p.All[name].Implements).OfType<string>().Select(name => p.Made.Interfaces[name])).DistinctBy(i => i.Name).ToArray();
        var alike = 0;  // Not counted by name: a module can have that of an interface.
        foreach (var i in declared) {
            using var tree = Only(i.Syntax.Tree.Source, i.Name);
            var r = Front.Checked(tree, []);
            var at = $"{i.Syntax.Tree.Source.Shown}:{i.Syntax.Tree.Source.Position(tree.At(r.At)).Line}";
            if (r.Why is not null) rows.Add(new(i.Name, "", Sort.Stopped, r.Why, at));
            else if (!i.Face.Encoded.AsSpan().SequenceEqual(r.Interface)) rows.Add(new(i.Name, "", Sort.Other, $"the interface differs {Apart(i.Face, r.Interface)}", at));
            else alike++;
        }
        var functions = rows.Where(r => r.Function.Length > 0 && !IsTest(r.Function)).ToArray();
        var tests = rows.Where(r => IsTest(r.Function)).ToArray();
        if (asked.Contains("whole")) say($"whole (* with functions of spec/kept.txt): {string.Join(", ", whole.Select(w => w.Keeps ? $"{w.Name}*" : w.Name).Order(StringComparer.Ordinal))}");
        if (asked.Count > 0) {
            foreach (var r in rows.Where(r => r.Sort != Sort.Wrong && (asked.Contains(r.Module) || asked.Any(a => r.Sort == Sort.Stopped && r.Why == a) || r.Sort == Sort.Other && asked.Contains(kept.Contains($"{r.Module}.{r.Function}") ? "kept" : "other") || asked.Contains("same") && r.Sort == Sort.Same)).OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Function, StringComparer.Ordinal))
                say($"{(r.Sort == Sort.Same ? "same " : r.Sort == Sort.Other ? "OTHER" : "stops")} {r.Module}.{r.Function}  {(r.Sort == Sort.Same ? "" : $"{r.At}  {r.Why}")}");
            foreach (var r in versionRows.Where(r => r.Sort != Sort.Wrong && (asked.Contains(r.Module.Split('(')[0]) || asked.Any(a => r.Sort == Sort.Stopped && r.Why == a) || r.Sort == Sort.Other && asked.Contains(kept.Contains($"{r.Module.Split('(')[0]}.{r.Function}") ? "kept" : "other") || asked.Contains("same") && r.Sort == Sort.Same)).OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Function, StringComparer.Ordinal))
                say($"{(r.Sort == Sort.Same ? "same " : r.Sort == Sort.Other ? "OTHER" : "stops")} {r.Module}.{r.Function}  {(r.Sort == Sort.Same ? "" : $"{r.At}  {r.Why}")}");
        } else {
            foreach (var g in rows.Concat(versionRows).Where(r => r.Sort == Sort.Stopped).GroupBy(r => r.Why).OrderByDescending(g => g.Count(r => r.Function.Length > 0)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                say($"{g.Count(r => r.Function.Length > 0),5} functions, {g.Count(r => r.Function.Length == 0),3} others  {g.Key}  ({string.Join(", ", g.OrderBy(r => r.At, StringComparer.Ordinal).Take(2).Select(r => r.At))})");
        }
        foreach (var r in rows.Concat(versionRows).Where(r => r.Sort == Sort.Wrong).OrderBy(r => r.Module, StringComparer.Ordinal).ThenBy(r => r.Function, StringComparer.Ordinal)) say(NoPir(r.Module, r.Function, r.Why));
        var others = rows.Where(r => r.Sort == Sort.Other).Select(r => $"{r.Module}.{r.Function}").ToHashSet(StringComparer.Ordinal);
        if (paths.Length + Named(asked).Count == 0 && kept.Where(k => !others.Contains(k) && programs.Any(p => p.Ours.Contains(k.Split('.')[0]))).Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } past) say($"spec/kept.txt names what is not other than in C#: {string.Join(", ", past)}");
        var seed = Front.Seed;
        say($"the checker that did this is {Digest.Of(seed).ToString()[..12]}, {(seed.AsSpan().SequenceEqual(Front.Built()) ? "the seed that puckc was built with" : "grown for this and not the seed of puckc")}");
        say($"all that it says of these modules is {Bodies.Hash(string.Join('\n', answers.Order(StringComparer.Ordinal))).ToString()[..12]}");
        say($"the checker in Puck takes {functions.Count(r => r.Sort != Sort.Stopped)} of {functions.Length} functions and {whole.Count} of {programs.Sum(p => p.Ours.Count)} modules, {whole.Count(w => !w.Keeps)} of them the same and {whole.Count(w => w.Keeps)} with functions of spec/kept.txt; {rows.Count(r => r.Sort == Sort.Other && !IsTest(r.Function))} are other than in C# (`puckc both other`), and {others.Count(kept.Contains)} of them stay so (spec/kept.txt)");
        var (compared, apart) = (together.Where(t => t.Fields is not null).ToArray(), together.Where(t => t.Fields is null).ToArray());
        string[] differing = [.. compared.SelectMany(t => t.Fields!).GroupBy(t => t.Split(':')[0]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} of {g.Count()}")];
        say($"effect, inbound, depth, counted and calls are compared of {compared.Length} functions, of which foreign code enters {compared.Count(t => t.Says.Inbound != "puck")} and {compared.Count(t => t.Says.Depth > 0)} call themselves; other are {(differing.Length > 0 ? string.Join(", ", differing) : "none")}. Not compared: {apart.Count(t => t.Says.Depth > 0)} that call themselves in a module that is not taken whole, and {apart.Count(t => t.Says.Depth == 0)} that call what is not taken");
        say($"it takes {tests.Count(r => r.Sort != Sort.Stopped)} of {tests.Length} tests, of which {tests.Count(r => r.Sort == Sort.Other)} are other");
        if (declared.Length > 0) say($"it reads {alike} of {declared.Length} declared interfaces as C# does");
        say($"it says of {names.Sum(n => n.Same)} of {names.Sum(n => n.All)} names what C# says, and {names.Sum(n => n.More)} more that C# does not say (`puckc both names`)");
        if (!more.IsEmpty) say($"it makes {more.Count} functions that C# does not make: {string.Join(", ", more.Order(StringComparer.Ordinal).Take(8))}{(more.Count > 8 ? ", ..." : "")}");
        if (!lays.IsEmpty) say($"it lays out {lays.Count(isLaid => isLaid)} of {lays.Count} states as C# does");
        if (!privates.IsEmpty) say($"it agrees on private and test signatures of {privates.Count(ok => ok)} of {privates.Count} modules");
        if (!waitChecks.IsEmpty) say($"it agrees on script waits of {waitChecks.Count(ok => ok)} of {waitChecks.Count} modules");
        if (!startChecks.IsEmpty) say($"it agrees on script starts of {startChecks.Count(ok => ok)} of {startChecks.Count} modules");
        if (!passChecks.IsEmpty) say($"it agrees on passes of {passChecks.Count(ok => ok)} of {passChecks.Count} modules with passes");
        if (!versionChecks.IsEmpty) say($"it checks {versionChecks.Count(ok => ok)} of {versionChecks.Count} versions with a world's numbers");
        say(chained.IsEmpty ? "what these modules read of others is the same in both" : $"{chained.Count} modules read something of others that is other in Puck, and with that of Puck {chained.Count(c => c.Apart is not null)} come out otherwise: {string.Join("; ", chained.OrderBy(c => c.Apart is null).ThenBy(c => c.Module, StringComparer.Ordinal).Take(8).Select(c => $"{c.Module} ({c.By})"))}");
        if (!unasked.IsEmpty) say($"not looked at: {string.Join(", ", unasked.GroupBy(w => w).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {(g.Key.Contains(' ') ? g.Key : $"`{g.Key}`")}"))}");
        var slowest = times.OrderByDescending(t => t.Value).Take(3).Select(t => $"{t.Key} {t.Value.TotalMilliseconds:0} ms");
        Console.Error.WriteLine($"it worked {times.Values.Sum(t => t.TotalMilliseconds):0} ms on all of them together; the longest: {string.Join(", ", slowest)}");
        return safe && !rows.Any(r => r.Sort == Sort.Wrong) && !versionRows.Any(r => r.Sort == Sort.Wrong);
    }

    /// <summary>The first thing that two layouts of a state say otherwise.</summary>
    static string Apart(LayoutDescriptor wanted, byte[] layout) {
        try {
            var got = LayoutDescriptor.Decode(layout);
            var (his, own) = (wanted.Root.Fields, got.Root.Fields);
            for (var i = 0; i < Math.Max(his.Count, own.Count); i++) {
                var (a, b) = (i < his.Count ? $"{his[i].Key}: {his[i].Type}" : "nothing", i < own.Count ? $"{own[i].Key}: {own[i].Type}" : "nothing");
                if (a != b) return $"in field {i + 1}: C# {a}, Puck {b}";
            }
            var at = wanted.Defaults.AsSpan().CommonPrefixLength(got.Defaults);
            return at < wanted.Defaults.Length ? $"in byte {at} of what it begins with: C# {wanted.Defaults[at]}, Puck {got.Defaults[at]}" : "in what a type of it says";
        } catch (Exception e) when (e is Refusal or FormatException or InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
            return $"and cannot be read: {e.Message}";
        }
    }

    /// <summary>The first thing that two interfaces say otherwise.</summary>
    internal static string Apart(ModuleInterface wanted, byte[] face) {
        try {
            var got = ModuleInterface.Decode(face);
            foreach (var one in wanted.Exports) {
                if (got.Exports.FirstOrDefault(e => e.Name == one.Name) is not { } other) return $"in `{one.Name}`, which is missing";
                static string Call(InterfaceExport e) => $"({string.Join(", ", e.Parameters)}) -> {e.Result} effect {e.Effect}{string.Concat(e.Facts.Select(f => $" where {f.Said}"))}{string.Concat(e.Parameters.Append(e.Result).SelectMany(Opens).Distinct().Select(o => $", {o.Name} is{(o.Zeroed ? "" : " not")} zeroed and{(o.Compared ? "" : " not")} compared"))}";
                static IEnumerable<Ty.Open> Opens(Ty t) => t switch {
                    Ty.Open o => [o], Ty.View v => Opens(v.Element), Ty.Array a => Opens(a.Element), Ty.Ref f => Opens(f.Target), Ty.Maybe m => Opens(m.Of),
                    Ty.Record { Of: var of } => of.SelectMany(Opens), Ty.Behaviour b => b.Takes.Select(p => p.Type).Append(b.Gives).SelectMany(Opens), _ => [],
                };
                if (one.Signature != other.Signature) return $"in the registers of `{one.Name}`: C# {one.Signature.Text}, Puck {other.Signature.Text}";
                if (Call(one) != Call(other)) return $"in how `{one.Name}` is called: C# {Call(one)}, Puck {Call(other)}";
                if (one.OutsideGpu != other.OutsideGpu) return $"in why no shader calls `{one.Name}`: C# {one.OutsideGpu ?? "it does"}, Puck {other.OutsideGpu ?? "it does"}";
                if (one != other) return $"in `{one.Name}`";
                if (one.Names is not null && (other.Names is null || !one.Names.SequenceEqual(other.Names))) return $"in the parameter names of `{one.Name}`";
                static string Kept(InterfaceExport e) => e.Keeps is { } keeps ? $"({string.Join(") (", keeps)})" : "all";
                if (Kept(one) != Kept(other)) return $"in what `{one.Name}` keeps: C# {Kept(one)}, Puck {Kept(other)}";
            }
            if (got.Exports.FirstOrDefault(e => wanted.Exports.All(w => w.Name != e.Name)) is { } extra) return $"in `{extra.Name}`, which is extra in Puck";
            foreach (var (one, other) in wanted.Generics.Zip(got.Generics)) {
                if (one == other) continue;
                foreach (var (a, b) in one.Versions.Zip(other.Versions)) if (a != b) return $"in the version `{a.As.Name}`: C# {a}, Puck {b}";
                return $"in the versions of `{one.Name}`: C# {string.Join(" ", one.Versions.Select(v => v.As.Name))}, Puck {string.Join(" ", other.Versions.Select(v => v.As.Name))}";
            }
            if (wanted.Generics.Count != got.Generics.Count) return "in its generic functions";
            if (!wanted.Types.Select(t => $"{t}").SequenceEqual(got.Types.Select(t => $"{t}"))) return "in its types";
            foreach (var one in wanted.Constants) {
                if (got.Constants.FirstOrDefault(c => c.Name == one.Name) is not { } other) return $"in `{one.Name}`, which is missing";
                if (!one.Values.SequenceEqual(other.Values)) return $"in the {one.Values.Count} and {other.Values.Count} numbers of `{one.Name}`";
            }
        } catch (Exception e) when (e is Refusal or FormatException or InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
            return $"and cannot be read: {e.Message}";
        }
        return "in the order of its types or in what they begin with";
    }

    /// <summary>The first thing that the checker in Puck says otherwise of a module when it reads its own interfaces of the others, or null.</summary>
    static string? Unlike(Front.CheckResult one, Front.CheckResult two) {
        if (one.Stops != two.Stops || one.Why != two.Why) {
            var was = one.Stops.Split('\n').ToHashSet();
            var more = two.Stops.Split('\n').Where(l => !was.Contains(l)).Select(l => l.Split('\t')).FirstOrDefault(l => l.Length > 2);
            return more is null ? "it takes what it stops at otherwise" : $"it stops at `{more[0]}`: {more[2]}";
        }
        if (one.Pir != two.Pir) return $"other code {Differs(one.Pir, two.Pir)}";
        return !one.Interface.AsSpan().SequenceEqual(two.Interface) ? "another interface" : !one.Layout.AsSpan().SequenceEqual(two.Layout) ? "another layout" : !one.Signatures.AsSpan().SequenceEqual(two.Signatures) ? "other signatures" : !SamePasses(one.Passes, two.Passes) ? "other passes" : null;
    }

    /// <summary>Whether this is a block, which stands apart from its function only where the function does not take it in.</summary>
    static bool IsPart(string function) => function.Contains("'block", StringComparison.Ordinal);

    /// <summary>What stands in both modules beside the functions and is other in Puck: the numbers of tables, and what the module calls outside.</summary>
    static IEnumerable<string> Beside(Original original, Module made) {
        Module[] his = original.Tests is { } tests ? [original.Main, tests] : [original.Main];
        var tables = his.SelectMany(m => m.Tables).DistinctBy(t => t.Name).ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var t in made.Tables) {
            if (!tables.TryGetValue(t.Name, out var wanted) || wanted == t) continue;
            var at = wanted.Values.Zip(t.Values).TakeWhile(v => v.First == v.Second).Count();
            yield return wanted.Element != t.Element || at == Math.Min(wanted.Values.Count, t.Values.Count) ? $"the table `{t.Name}` has {t.Values.Count} numbers of {t.Element}, and in C# {wanted.Values.Count} of {wanted.Element}"
                : $"the table `{t.Name}` differs at {at}: C# {wanted.Values[at]}, Puck {t.Values[at]}";
        }
        var externals = his.SelectMany(m => m.Externals).DistinctBy(e => e.Name).ToDictionary(e => e.Name, StringComparer.Ordinal);
        // Of the effect both say what the interface of the other module says, which is compared there.
        foreach (var e in made.Externals.Where(e => externals.TryGetValue(e.Name, out var wanted) && e with { Effect = wanted.Effect } != wanted)) yield return $"it calls `{e.Name}` in another way: C# {externals[e.Name]}, Puck {e}";
        foreach (var p in made.PushBlocks.Where(p => his.SelectMany(m => m.PushBlocks).FirstOrDefault(b => b.Name == p.Name) is { } wanted && wanted != p)) yield return $"the push block `{p.Name}` differs";
    }

    /// <summary>What the header of a function says of it as a whole, which hangs on the functions that it calls.</summary>
    readonly record struct Heading(string Effect, string Inbound, uint Depth, bool Counted, ulong Calls) {
        /// <summary>The fields that are other in Puck.</summary>
        public IEnumerable<string> Unlike(Heading puck) => new[] { ("effect", Effect, puck.Effect), ("inbound", Inbound, puck.Inbound), ("depth", $"{Depth}", $"{puck.Depth}"), ("counted", $"{Counted}", $"{puck.Counted}"), ("calls", $"{Calls}", $"{puck.Calls}") }
            .Where(f => f.Item2 != f.Item3).Select(f => $"{f.Item1}: C# {f.Item2}, Puck {f.Item3}");
    }

    /// <summary>What the header of a function's text says of it as a whole, and the text without that.</summary>
    static (Heading Says, string Code) Header(string text) {
        var m = Heads().Match(text);
        if (!m.Success) throw new InvalidDataException($"No header of a function: {text.Split('\n')[0]}");
        string Of(string name, string none) => m.Groups[name] is { Success: true, Value: var value } ? value : none;
        return (new(Of("effect", ""), Of("inbound", "puck"), uint.Parse(Of("depth", "0")), m.Groups["counted"].Success, ulong.Parse(Of("calls", "0"))), $"{m.Groups["first"].Value}{m.Groups["shader"].Value}{text[(m.Index + m.Length)..]}");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<first>fn @[^\n]*?\)) effect (?<effect>\w+)(?<shader>( stage [^\n]*?)?( push \S+)?)( inbound (?<inbound>\w+))?( depth (?<depth>\d+)(?<counted> counted)? calls (?<calls>\d+))?(?= takes | \{)")]
    private static partial System.Text.RegularExpressions.Regex Heads();

    static string NoPir(string module, string function, string fault) => $"WRONG {module}{(function.Length > 0 ? "." : "")}{function}: the checker in Puck gives no valid PIR: {fault}";

    /// <summary>
    /// The module that the checker in Puck wrote as <paramref name="text"/>, with each function that is no valid PIR giving zeros instead, and what is wrong with these by their names.
    /// </summary>
    /// <param name="whole">Whether it takes the whole module. Elsewhere it does not know what a function does as a whole, so that this is taken from C#.</param>
    /// <param name="theirs">The function as C# gives it, whose code nobody asks for.</param>
    /// <param name="has">Whether C# has a table of this name. The checker in Puck writes the messages of recursion only where it takes the whole module.</param>
    static (Module Made, Dictionary<string, string> Wrong) Valid(string text, int[] marks, bool whole, Func<string, Function?> theirs, Func<string, bool> has) {
        var wrong = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text.Length == 0) return (new("m", [], []), wrong);
        Module made;
        try {
            made = Marked(Parser.Parse(text), marks);
        } catch (Refusal) {
            // The parser says a line and not the function, so each is read alone.
            var first = text.IndexOf("fn @", StringComparison.Ordinal);
            if (first < 0) throw;
            made = Parser.Parse(text[..first] + string.Join('\n', text[first..].Split("\n}\n").Select(t => t.Trim('\n')).Where(t => t.Length > 0).Select(t => {
                var alone = $"{text[..first]}{t}\n}}\n";
                try {
                    Parser.Parse(alone);
                    return $"{t}\n}}\n";
                } catch (Refusal e) {
                    // Nobody sees the text that the line is one of.
                    var line = Lines().Match(e.Text);
                    wrong.Add(t[4..t.IndexOf('(')], $"{e.Code}: {(line.Success ? $"`{alone.Split('\n')[int.Parse(line.Groups[1].Value) - 1].Trim()}`{e.Text[line.Length..]}" : e.Text)}");
                    return Empty(t);
                }
            })));
        }
        made = made with { Functions = [.. made.Functions.Select(f => wrong.ContainsKey(f.Name) ? Zeros(f) : f)] };
        var known = made.Functions.Select(f => f.Name).Concat(made.Tables.Select(t => t.Name)).Concat(made.Externals.Select(e => e.Name)).Concat(made.Cells).ToHashSet(StringComparer.Ordinal);
        string[] missing = [.. made.Functions.SelectMany(f => Bodies.Uses(f).Except(f.Takes.OfType<Behaviour>().Select(t => t.Name))).Where(known.Add)];
        Function[] outside = [.. missing.Select(theirs).OfType<Function>().Select(Zeros)];
        Table[] messages = whole ? [] : [.. missing.Where(has).Select(name => new Table(name, PType.Of(Kind.U8), [0]))];
        Function As(Function f) => whole ? f : theirs(f.Name) is { } his ? f with { Effect = his.Effect, Inbound = his.Inbound, Depth = his.Depth, Counted = his.Counted, Calls = his.Calls } : f with { Effect = theirs(Whole(f.Name))?.Effect ?? f.Effect };
        var asked = made.Functions.ToDictionary(f => f.Name, As, StringComparer.Ordinal);
        var cleaned = new HashSet<string>(StringComparer.Ordinal);
        while (true) {
            try {
                Verifier.Verify(made with { Functions = [.. asked.Values, .. outside], Tables = [.. made.Tables, .. messages] });
                return (made with { Functions = [.. made.Functions.Select(f => wrong.ContainsKey(f.Name) ? Zeros(f) : f)] }, wrong);
            } catch (Refusal e) when (Named().Match(e.Text) is { Success: true } at && asked.GetValueOrDefault(at.Groups[1].Value) is { } bad && !wrong.ContainsKey(bad.Name)) {
                // What nothing reads does not count for the effect: the compiler drops it before it verifies.
                if (e.Code == "PIR08" && cleaned.Add(bad.Name)) {
                    asked[bad.Name] = Rows.Cleaned(bad);
                } else {
                    wrong.Add(bad.Name, e.Message);
                    asked[bad.Name] = Zeros(bad);
                }
            } catch (Refusal e) {
                // What is wrong with the module and with no function of it.
                wrong.TryAdd("", e.Message);
                return (made, wrong);
            }
        }
    }

    /// <summary>The text of a function without its code.</summary>
    static string Empty(string code) => $"{code.Split('\n')[0]}\n  return\n}}\n";

    [System.Text.RegularExpressions.GeneratedRegex("^Line ([0-9]+)")]
    private static partial System.Text.RegularExpressions.Regex Lines();

    [System.Text.RegularExpressions.GeneratedRegex("@([^` ,:(]+)")]
    private static partial System.Text.RegularExpressions.Regex Named();

    /// <summary>The function without its code, which gives a zero for each result.</summary>
    static Function Zeros(Function f) {
        Value[] gives = [.. f.Results.Select((t, k) => new Value($"zero'{k}", t))];
        return f with { Body = f.Body with { Body = [.. gives.Select(v => new Const(v, new UInt128[v.Type.Lanes])), new Return(gives)] } };
    }

    /// <summary>
    /// What the checker in Puck says of each function as a whole. It adds up effects over calls only where it takes the <paramref name="whole"/> module. Elsewhere this
    /// does, for the functions that reach nothing that is not taken.
    /// </summary>
    static Dictionary<string, Heading> Headings(Module module, bool whole) {
        var known = new Dictionary<string, Heading>(StringComparer.Ordinal);
        var outside = module.Externals.ToDictionary(e => e.Name, e => e.Effect, StringComparer.Ordinal);
        var named = module.Tables.Select(t => t.Name).Concat(module.Cells).ToHashSet(StringComparer.Ordinal);
        // A block runs with the effect of its function, and the one that begins the counts of a cycle calls the other.
        var parts = module.Functions.GroupBy(f => Whole(f.Name)).ToDictionary(g => g.Key, g => (Effect: g.Aggregate(Effect.Pure, (e, f) => e | f.Effect),
            Uses: g.SelectMany(f => Bodies.Uses(f).Except(f.Takes.OfType<Behaviour>().Select(t => t.Name))).Where(n => !named.Contains(n)).Distinct().ToArray()), StringComparer.Ordinal);
        foreach (var f in module.Functions) {
            var effect = f.Effect;
            if (!whole) {
                var (seen, next, open) = (new HashSet<string>(StringComparer.Ordinal), new Stack<string>([Whole(f.Name)]), false);
                while (next.TryPop(out var name)) {
                    if (!seen.Add(name)) continue;
                    effect |= parts[name].Effect;
                    foreach (var use in parts[name].Uses) {
                        if (outside.TryGetValue(use, out var from)) effect |= from;
                        else if (parts.ContainsKey(Whole(use))) next.Push(Whole(use));
                        else open = true;
                    }
                }
                if (open) continue;
            }
            known[f.Name] = new(effect.ToString().ToLowerInvariant(), f.Inbound.ToString().ToLowerInvariant(), f.Depth, f.Counted, f.Calls);
        }
        return known;
    }

    /// <summary>The scripts of <paramref name="symbol"/> with their declaration and wait statement offsets.</summary>
    internal static Front.ScriptWait[] WaitsOf(ModuleSymbol symbol) =>
        [.. symbol.Functions.Select(f => f.Script).OfType<ScriptSymbol>().Select(s =>
            new Front.ScriptWait(s.Name, s.Syntax.Span.Start, [.. s.Stands.Select(w => w.Wait.Span.Start)]))];

    static bool SameWaits(Front.ScriptWait[] a, Front.ScriptWait[] b) =>
        a.Length == b.Length && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.NodeAt == p.Second.NodeAt && p.First.Waits.SequenceEqual(p.Second.Waits));

    static bool SameStarts((string From, string[] To)[] a, (string From, string[] To)[] b) =>
        FormatStarts(a) == FormatStarts(b);

    static string FormatStarts((string From, string[] To)[] edges) =>
        string.Join("; ", edges.GroupBy(e => e.From, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}->[{string.Join(",", g.SelectMany(x => x.To).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}]"));

    static PassShape[] PassShapesOf(ModuleProduct m, Module pir) =>
        [.. m.Passes.Select(p => {
            var kernel = $"{p.Name}{Function.Made}kernel";
            var isCompute = pir.Functions.Any(f => f.Name == kernel);
            return new PassShape(p, isCompute ? kernel : $"{p.Name}{Function.Made}vertex", isCompute ? null : $"{p.Name}{Function.Made}fragment");
        })];

    static bool SameClear(float[]? a, float[]? b) =>
        a is null && b is null
        || a is not null && b is not null && a.Length == b.Length && a.Zip(b).All(p => BitConverter.SingleToUInt32Bits(p.First) == BitConverter.SingleToUInt32Bits(p.Second));

    static bool SamePass(PassShape a, PassShape b) =>
        a.Of.Name == b.Of.Name
        && a.Vertex == b.Vertex
        && a.Fragment == b.Fragment
        && SameClear(a.Of.Clear, b.Of.Clear)
        && a.Of.Depth == b.Of.Depth
        && a.Of.Blend == b.Of.Blend
        && a.Of.Vertices == b.Of.Vertices
        && a.Of.Instances == b.Of.Instances
        && a.Of.Size == b.Of.Size
        && a.Of.Fields.SequenceEqual(b.Of.Fields);

    static bool SamePasses(PassShape[] a, PassShape[] b) =>
        a.Length == b.Length && a.Zip(b).All(p => SamePass(p.First, p.Second));

    static string FormatPass(PassShape p) =>
        $"{p.Of.Name}({p.Vertex},{p.Fragment ?? "-"} clear={(p.Of.Clear is null ? "none" : string.Join(",", p.Of.Clear.Select(BitConverter.SingleToUInt32Bits)))} depth={p.Of.Depth} blend={p.Of.Blend} v={p.Of.Vertices} i={p.Of.Instances} size={p.Of.Size} fields=[{string.Join(",", p.Of.Fields)}])";

    static string Apart(PassShape[] expected, PassShape[] got) {
        if (expected.Length != got.Length) return $"(C# {expected.Length} passes, Puck {got.Length})";
        for (var i = 0; i < expected.Length; i++) {
            if (!SamePass(expected[i], got[i])) return $"in pass {i + 1}: C# {FormatPass(expected[i])}, Puck {FormatPass(got[i])}";
        }
        return "";
    }

    static string? Differs(string wanted, string got) {
        if (wanted == got) return null;
        var (a, b) = (wanted.Split('\n'), got.Split('\n'));
        var at = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        static string Around(string[] lines, int at) => string.Join('\n', lines.Skip(Math.Max(at - 3, 0)).Take(6).Select(l => "      " + l));
        return $"from line {at + 1} on. C#:\n{Around(a, at)}\n    Puck:\n{Around(b, at)}";
    }
}
