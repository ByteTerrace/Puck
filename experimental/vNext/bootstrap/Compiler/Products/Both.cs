using System.Collections.Concurrent;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// `puckc both`: runs the checker written in Puck beside the one in C# over the compiler's own source, or over the modules under given paths, and says of each function whether both give the same code. It goes when the C# does.
/// </summary>
static partial class Both {
    enum Sort { Same, Other, Stopped }
    sealed record Row(string Module, string Function, Sort Sort, string Why, string At);
    /// <summary>A program with all that its modules import, checked in C#, and the names of the modules to compare.</summary>
    sealed record Compared(Source[] Sources, Compiled Made, HashSet<string> Ours) {
        public IReadOnlyDictionary<string, ModuleProduct> All => Made.Modules;
    }

    /// <summary>The reasons of functions that C# makes and that the checker in Puck does not name: the item that they stand for, or their whole file, is not for it yet.</summary>
    const string OfItem = "never reached: made of an item that stopped", OfFile = "never reached: beside a `world` or `node` in one file, which is not looked at at all";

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
    static List<Compared>? Checked(string home, IReadOnlyList<string> asked, Shelf shelf, Action<string> say, bool alone = false) {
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
            var made = new Session(shelf) { Uncoded = true }.Check(sources);
            if (!made.Succeeded) {
                foreach (var d in made.Diagnostics.Take(5)) say(d.ToString());
                return null;
            }
            var ours = new HashSet<string>(StringComparer.Ordinal);
            void Take(string name) {
                if (!made.Modules.TryGetValue(name, out var m) || !ours.Add(name)) return;
                using var tree = Front.Parse(m.Source!, new Diagnostics());
                foreach (var import in Checker.ImportsOf(tree.Root.Nodes[0])) Take(import.Name);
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
        string[] none = [.. named.Where(n => !seen.Contains(n)), .. paths.Where(p => named.Count == 0 && !seen.Any(f => Lies(f, p)) && !(alone && Path.Exists(p) && Alone(home, [p]).Length > 0))];
        if (none.Length > 0) say($"there is no module {string.Join(", ", none)} here");
        return none.Length > 0 ? null : all;
    }

    /// <summary>The files under <paramref name="paths"/> that no program of the checkout has. Each is a program of its own, such as a case.</summary>
    static string[] Alone(string home, string[] paths) => paths.Length == 0 ? [] : [.. Files.Given(paths).Except(Programs.All(home).SelectMany(Files.Given))];

    /// <summary>The functions that somebody looked at and that stay other than in C#, since what Puck makes of them is right and as good or better.</summary>
    static HashSet<string> Kept(string home) => [.. File.ReadLines(Path.Combine(home, "spec", "kept.txt")).Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0)];

    /// <summary>Whether this is the code of an `example`, a `property` or a `workload`, or of a block in one.</summary>
    static bool IsTest(string function) => function.Split('\'') is [_, .. var parts] && parts.Any(p => p is "example" or "property" || p.StartsWith("workload", StringComparison.Ordinal));

    /// <summary>The code of each function and test as the checker in C# gives it, before any pass.</summary>
    static Dictionary<string, string> Theirs(ModuleProduct m, Shelf shelf) {
        // The build key does not know the tests, which no image has.
        var tests = Digest.Of(Encoding.UTF8.GetBytes($"{m.BuildKey}\n{m.Source!.Text}"));
        return Read(Known("unpassed", m.BuildKey, () => m.Symbol, _ => true)).Concat(Read(Known("unpassed tests", tests, () => m.Examples ?? m.LateExamples?.Invoke(), IsTest))).ToDictionary(StringComparer.Ordinal);

        byte[] Known(string kind, Digest key, Func<ModuleSymbol?> of, Func<string, bool> takes) {
            var known = shelf.Take(kind, key);
            if (known is null) {
                known = of() is not { } symbol ? [] : Encoding.UTF8.GetBytes(string.Join('\0', Lowering.Unpassed(symbol).Functions.Where(f => takes(f.Name)).Select(f => Printer.Print(new Module(m.Name, [], new[] { f })) is var t ? $"{f.Name}\n{t[t.IndexOf("fn @", StringComparison.Ordinal)..].TrimEnd('\n', '}')}" : "")));
                shelf.Keep(kind, key, () => known);
            }
            return known;
        }
        static IEnumerable<KeyValuePair<string, string>> Read(byte[] known) => Encoding.UTF8.GetString(known).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Split('\n', 2)).Select(t => KeyValuePair.Create(t[0], t[1]));
    }

    /// <summary>Keeps in <paramref name="shelf"/> all that C# gives. A process that reads sources with code on trial must not write there: what is kept is named by the compiler alone.</summary>
    public static bool Ready(string home, IReadOnlyList<string> asked, Shelf shelf, Action<string> say) {
        if (Checked(home, asked, shelf, say, alone: true) is not { } programs) return false;
        Parallel.ForEach(programs.SelectMany(p => p.Ours.Select(name => p.All[name])), m => Theirs(m, shelf));
        shelf.Write();
        return true;
    }

    /// <param name="asked">Modules to tell all of, reasons to list the places of, `Module.function` for its code in both, `other` for the functions that differ but those of <c>spec/kept.txt</c>, `kept` for these, `same` for those that do not differ, or `whole` for the modules of which all is the same. Nothing asks for the sums. Files and directories are what to compare instead of the compiler. Of files that are programs of their own and that C# refuses, <see cref="Refusals"/> says what Puck does.</param>
    /// <returns>Whether C# takes the modules to compare, and Puck no program that C# refuses.</returns>
    public static bool Say(string home, IReadOnlyList<string> asked, Shelf shelf, Action<string> say) {
        var paths = Paths(home, asked);
        if (Checked(home, asked, shelf, say, alone: true) is not { } programs) return false;
        asked = [.. asked.Where(a => IsName(a) || !Path.Exists(Path.GetFullPath(a, home)))];
        var safe = true;
        if (Alone(home, paths) is { Length: > 0 } alone) {
            (var taken, safe) = Refusals.Say(home, alone, [.. paths.Where(File.Exists).Select(p => Path.GetRelativePath(home, p).Replace('\\', '/'))], asked, say);
            programs.AddRange(taken.Select(t => new Compared(t.Sources, t.Made, [.. t.Own])));
            if (programs.Count == 0) return safe;
        }
        var kept = Kept(home);
        var rows = new ConcurrentBag<Row>();
        var whole = new ConcurrentBag<string>();
        var times = new ConcurrentDictionary<string, TimeSpan>(StringComparer.Ordinal);
        var unasked = new ConcurrentBag<string>();
        var answers = new ConcurrentBag<string>();
        // Before the clock runs, or threads that begin together each write all of them.
        Parallel.ForEach(programs.SelectMany(p => p.All.Values), m => _ = m.Interface.Encoded);
        Parallel.ForEach(programs.SelectMany(p => p.Ours.Select(name => (p.All, name))), one => {
            var (all, name) = one;
            var m = all[name];
            using var tree = Front.Parse(m.Source!, new Diagnostics());
            ModuleInterface[] others = [.. all.Values.Where(o => o.Name != name).Select(o => o.Interface)];
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            var (text, face, why, where, stops) = Front.Checked(tree, others, names => Bodies.Lent(names, other => all.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null), tests: true);
            times[name] = System.Diagnostics.Stopwatch.GetElapsedTime(start);
            answers.Add($"{name} {Bodies.Hash($"{text}\n{Convert.ToHexString(face)}\n{stops}\n{why}")}");
            var theirs = Theirs(m, shelf);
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
            foreach (var other in tree.Root.Nodes.Where(n => n.Kind != SyntaxKind.Module)) unasked.Add(m.Source!.Slice(other.Span).Split(' ')[0]);
            // The checker in Puck gives no layout of a state yet, so that such a module is not whole.
            var lays = tree.Root.Nodes[0].Child(SyntaxKind.State) is not null;
            if (lays) unasked.Add("layout of a `state`");
            var good = true;
            var taken = text.Split("\n}\n").Select(t => t.Trim('\n')).Where(t => t.Contains("fn @", StringComparison.Ordinal)).ToDictionary(t => t[(t.IndexOf("fn @", StringComparison.Ordinal) + 4)..].Split('(')[0].Trim(), t => t[t.IndexOf("fn @", StringComparison.Ordinal)..], StringComparer.Ordinal);
            foreach (var (f, code) in taken) {
                if (!theirs.TryGetValue(f, out var wanted)) continue;
                if (asked.Contains($"{name}.{f}")) say($"{name}.{f} in C#:\n{wanted}\n\n{name}.{f} in Puck:\n{code}");
                // What a function does as a whole hangs on those that it calls, and is only known where all are taken.
                var differs = Differs(Bare(wanted, why is null), Bare(code.TrimEnd('\n', '}'), why is null));
                if (differs is not null && !IsTest(f)) good = false;
                rows.Add(new(name, f, differs is null ? Sort.Same : Sort.Other, differs ?? "", m.Source!.Path));
            }
            foreach (var (f, code) in theirs.Where(t => IsTest(t.Key) && !taken.ContainsKey(t.Key) && !stopped.Any(s => s[0] == t.Key))) {
                rows.Add(new(name, f, Sort.Stopped, "tests that it does not see", m.Source!.Path));
                if (asked.Contains($"{name}.{f}")) say($"{name}.{f} in C#:\n{code}\n\n{name}.{f} is not seen");
            }
            // Nothing may be left out in silence: what C# makes and Puck neither gives nor says anything of is not taken.
            var told = taken.Keys.Concat(stopped.Select(s => s[0])).ToHashSet(StringComparer.Ordinal);
            foreach (var f in theirs.Keys.Where(f => !IsTest(f) && !told.Contains(f) && !(f.Split('\'')[0] is var whole && whole != f && theirs.ContainsKey(whole)))) rows.Add(new(name, f, Sort.Stopped, tree.Root.Nodes.Count() > 1 ? OfFile : OfItem, m.Source!.Path));
            if (why is null && good) {
                if (m.Interface.Encode().AsSpan().SequenceEqual(face)) { if (!lays) whole.Add(name); }
                else rows.Add(new(name, "", Sort.Other, $"the interface differs {Apart(m.Interface, face)}", m.Source!.Path));
            }
        });
        var functions = rows.Where(r => r.Function.Length > 0 && !IsTest(r.Function)).ToArray();
        var tests = rows.Where(r => IsTest(r.Function)).ToArray();
        if (asked.Contains("whole")) say($"whole: {string.Join(", ", whole.Order(StringComparer.Ordinal))}");
        if (asked.Count > 0) {
            foreach (var r in rows.Where(r => asked.Contains(r.Module) || asked.Any(a => r.Sort == Sort.Stopped && r.Why == a) || r.Sort == Sort.Other && asked.Contains(kept.Contains($"{r.Module}.{r.Function}") ? "kept" : "other") || asked.Contains("same") && r.Sort == Sort.Same).OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Function, StringComparer.Ordinal))
                say($"{(r.Sort == Sort.Same ? "same " : r.Sort == Sort.Other ? "OTHER" : "stops")} {r.Module}.{r.Function}  {(r.Sort == Sort.Same ? "" : $"{r.At}  {r.Why}")}");
        } else {
            foreach (var g in rows.Where(r => r.Sort == Sort.Stopped).GroupBy(r => r.Why).OrderByDescending(g => g.Count(r => r.Function.Length > 0)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                say($"{g.Count(r => r.Function.Length > 0),5} functions, {g.Count(r => r.Function.Length == 0),3} others  {g.Key}  ({string.Join(", ", g.OrderBy(r => r.At, StringComparer.Ordinal).Take(2).Select(r => r.At))})");
        }
        var others = rows.Where(r => r.Sort == Sort.Other).Select(r => $"{r.Module}.{r.Function}").ToHashSet(StringComparer.Ordinal);
        if (paths.Length + Named(asked).Count == 0 && kept.Where(k => !others.Contains(k)).Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } past) say($"spec/kept.txt names what is not other than in C#: {string.Join(", ", past)}");
        var seed = Front.Seed;
        say($"the checker that did this is {Digest.Of(seed).ToString()[..12]}, {(seed.AsSpan().SequenceEqual(Front.Built()) ? "the seed that puckc was built with" : "grown for this and not the seed of puckc")}");
        say($"all that it says of these modules is {Bodies.Hash(string.Join('\n', answers.Order(StringComparer.Ordinal))).ToString()[..12]}");
        say($"the checker in Puck takes {functions.Count(r => r.Sort != Sort.Stopped)} of {functions.Length} functions and {whole.Count} of {programs.Sum(p => p.Ours.Count)} modules; {rows.Count(r => r.Sort == Sort.Other && !IsTest(r.Function))} are other than in C# (`puckc both other`), and {others.Count(kept.Contains)} of them stay so (spec/kept.txt)");
        say($"it takes {tests.Count(r => r.Sort != Sort.Stopped)} of {tests.Length} tests, of which {tests.Count(r => r.Sort == Sort.Other)} are other");
        if (!unasked.IsEmpty) say($"not looked at: {string.Join(", ", unasked.GroupBy(w => w).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {(g.Key.Contains(' ') ? g.Key : $"`{g.Key}`")}"))}");
        var slowest = times.OrderByDescending(t => t.Value).Take(3).Select(t => $"{t.Key} {t.Value.TotalMilliseconds:0} ms");
        say($"it worked {times.Values.Sum(t => t.TotalMilliseconds):0} ms on all of them together; the longest: {string.Join(", ", slowest)}");
        return safe;
    }

    /// <summary>The first thing that two interfaces say otherwise.</summary>
    internal static string Apart(ModuleInterface wanted, byte[] face) {
        try {
            var got = ModuleInterface.Decode(face);
            foreach (var one in wanted.Exports) {
                if (got.Exports.FirstOrDefault(e => e.Name == one.Name) is not { } other) return $"in `{one.Name}`, which is missing";
                if ($"{one.Signature} {string.Join(", ", one.Parameters)} {one.Result} {one.Effect}" != $"{other.Signature} {string.Join(", ", other.Parameters)} {other.Result} {other.Effect}") return $"in how `{one.Name}` is called";
                static string Kept(InterfaceExport e) => e.Keeps is { } keeps ? $"({string.Join(") (", keeps)})" : "all";
                if (Kept(one) != Kept(other)) return $"in what `{one.Name}` keeps: C# {Kept(one)}, Puck {Kept(other)}";
            }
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

    static string Bare(string text, bool all) => all ? text : System.Text.RegularExpressions.Regex.Replace(text, @"^(fn @[^\n]*?\)) *(?:->[^\n]*?)?(effect|depth)[^\n]*\{", "$1 {");

    static string? Differs(string wanted, string got) {
        if (wanted == got) return null;
        var (a, b) = (wanted.Split('\n'), got.Split('\n'));
        var at = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        static string Around(string[] lines, int at) => string.Join('\n', lines.Skip(Math.Max(at - 3, 0)).Take(6).Select(l => "      " + l));
        return $"from line {at + 1} on. C#:\n{Around(a, at)}\n    Puck:\n{Around(b, at)}";
    }
}
