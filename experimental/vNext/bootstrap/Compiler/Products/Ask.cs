using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Locates the vNext checkout and default program file sets for queries and refactorings.</summary>
/// <remarks>Patterns using <c>*.puck</c> select files in one directory.</remarks>
public static class Programs {
    static readonly string[] Ours = [
        "src/node src/std src/os src/gpu",
        "src/stub/*.puck src/stub/win src/stub/test-root src/std",
        "src/stub/*.puck src/stub/linux src/stub/test-root src/std",
        "src/selector src/std src/stub/gates.puck src/stub/faults.puck src/stub/cas.puck src/stub/http.puck src/stub/installs.puck src/stub/terminal.puck src/stub/win",
        "src/compiler src/std",
    ];

    /// <summary>Finds the vNext root or null, searching upward from <paramref name="start"/> (default cwd).</summary>
    /// <remarks>Checks for <c>bootstrap/Compiler/Compiler.csproj</c> both directly and under <c>experimental/vNext</c>.</remarks>
    public static string? Home(string? start = null) {
        for (var at = new DirectoryInfo(start ?? Environment.CurrentDirectory); at is not null; at = at.Parent) {
            foreach (var d in new[] { at.FullName, Path.Combine(at.FullName, "experimental", "vNext") }) {
                if (File.Exists(Path.Combine(d, "bootstrap", "Compiler", "Compiler.csproj"))) return d;
            }
        }
        return null;
    }

    /// <summary>Gets the path to <c>src/std</c> found from the working directory or application base, or null.</summary>
    public static string? Standard { get; } = (Home() ?? Home(AppContext.BaseDirectory)) is { } home ? Path.Combine(home, "src", "std") : null;

    /// <summary>Gets the files of <c>src/std</c> as they are now. Its folders sort them for readers: a module is found by its name in any of them.</summary>
    public static IEnumerable<string> StandardFiles => Standard is null ? [] : Directory.EnumerateFiles(Standard, "*.puck", SearchOption.AllDirectories);

    /// <summary>Gets each file of <c>src/std</c> by the name of its module in lowercase.</summary>
    internal static Dictionary<string, string> StandardModules() {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in StandardFiles) files.TryAdd(Path.GetFileNameWithoutExtension(f), f);
        return files;
    }

    /// <summary>Whether <paramref name="file"/>, a full path, lies in <c>src/std</c>.</summary>
    internal static bool IsStandard(string file) => Standard is not null && file.StartsWith(Standard + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Gets suggested module names from <c>src/std</c> filenames with the first letter capitalized.</summary>
    public static IEnumerable<string> StandardNames => StandardFiles.Select(f => Path.GetFileNameWithoutExtension(f)).Select(n => char.ToUpperInvariant(n[0]) + n[1..]);

    public static List<IReadOnlyList<string>> All(string home) {
        IEnumerable<string> Found(string path) => !path.Contains('*') ? [Path.Combine(home, path)] : Directory.GetFiles(Path.Combine(home, Path.GetDirectoryName(path)!), Path.GetFileName(path));
        return [.. Ours.Select(l => (IReadOnlyList<string>)[.. l.Split(' ').SelectMany(Found)]),
            .. Directory.GetDirectories(Path.Combine(home, "worlds")).Select(w => (IReadOnlyList<string>)[w, Path.Combine(home, "src", "std")])];
    }
}

public sealed partial class ReferencePages {
    /// <summary>Declared symbol, its page, qualified path, and syntax node.</summary>
    readonly record struct Named(Page Page, string[] Path, Syntax Item) {
        public string Text => string.Join('.', Path.Where(p => p.Length > 0));
        /// <summary>Returns whether this path ends with <paramref name="path"/>; <c>state</c> may be omitted.</summary>
        public bool Ends(string[] path) => new[] { Path.Where(p => p.Length > 0), Path.Where(p => p is not ("" or "state")) }.Any(all => all.TakeLast(path.Length).SequenceEqual(path));
    }

    IEnumerable<Named> Names(bool parameters = false) {
        foreach (var p in pages.Values) {
            yield return new(p, [p.Name], p.Syntax);
            foreach (var item in p.Syntax.Nodes.SelectMany(n => n.Kind == SyntaxKind.Foreign ? n.Nodes : [n])) {
                if (item.Kind != SyntaxKind.Import && item.Declared is { } d) yield return new(p, [p.Name, item.TextOf(d)], item);
                if (parameters && item.Declared is { } g) {
                    foreach (var x in item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) yield return new(p, [p.Name, item.TextOf(g), "", Checker.NameOf(x, 0)!], x);
                }
                var of = item.Kind == SyntaxKind.State ? "state" : item.Declared is { } t ? item.TextOf(t) : "";
                foreach (var m in item.Kind is SyntaxKind.State or SyntaxKind.Struct or SyntaxKind.Enum ? item.Nodes : []) {
                    if (m.Kind is SyntaxKind.Field or SyntaxKind.Member or SyntaxKind.EnumValue && Checker.NameOf(m, 0) is { } name) yield return new(p, [p.Name, of, name], m);
                }
            }
        }
    }

    readonly Dictionary<(Page, string, bool, ulong?, double?), Cost> priced = [];

    readonly Dictionary<(Cost, string, bool), ulong> times = [];
    readonly Dictionary<(Page, string), X64.MachineCode> separate = [];

    ulong Time(Cost cost, string name, bool longest) {
        var key = (cost, name, longest);
        if (!times.TryGetValue(key, out var time)) times.Add(key, time = cost.Time(name, longest));
        return time;
    }

    /// <summary>Returns a cached estimator that selects the slowest implementation of each imported interface function by usual time.</summary>
    /// <param name="elements">Iterations for unknown loops, and <paramref name="turns"/> for those that end by their data, or null to keep their limits.</param>
    /// <param name="longest">Whether it is asked for the longest call: what <see cref="Cost.IsUnknown"/> and <see cref="Cost.IsTurned"/> then say is of that alone.</param>
    Cost Priced(Page page, string function, bool longest, ulong? elements = null, double? turns = null) {
        if (!priced.TryGetValue((page, function, longest, elements, turns), out var cost)) {
            // Compile separately if the image omits this function, e.g. after inlining.
            var image = page.Machine;
            if (image is null || !image.Functions.Any(f => f.Name == function)) {
                if (!separate.TryGetValue((page, function), out image)) {
                    image = X64.Linker.Compile(Inliner.Run(Lowering.Lower(page.Symbol!), [function]), [function], false);
                    separate.Add((page, function), image);
                }
            }
            Cost? Slowest(Pir.External e) {
                var made = page.Imports.Where(p => p.Symbol is { } s && (s.Name == e.Library || s.Implements == e.Library)).Select(p => Priced(p, e.Symbol, longest, elements, turns)).ToList();
                return made.Count > 1 ? made.MaxBy(c => Time(c, e.Symbol, false)) : made.FirstOrDefault();
            }
            priced.Add((page, function, longest, elements, turns), cost = new(image, X64.Zen2.Core) { Elements = elements, Turns = turns, Others = Slowest });
        }
        return cost;
    }

    /// <summary>The time of a call in the words of the board (<see cref="CallTime"/>), and the estimator that made it, with <see cref="Cost.Few"/> elements for a loop without a limit.</summary>
    (Cost Cost, string Time) Estimate(Page page, string name) {
        CallTime Of(bool longest) => CallTime.Of((elements, turns) => (Priced(page, name, longest, elements, turns) is var cost ? Time(cost, name, longest) : 0, cost.IsUnknown, cost.IsTurned));
        var usual = Of(false);
        var longest = Of(true).AtLeast(usual);
        var (first, last) = (usual.Text(Told), longest.Text(Told));
        return (Priced(page, name, false) is { IsUnknown: false } cost ? cost : Priced(page, name, false, Cost.Few), first == last ? first : $"{first}, longest {last}");
    }

    IEnumerable<(FunctionSymbol Function, bool Called)> Versions(string name, ModuleSymbol several) {
        var called = several.Functions.Append(several.Tick).Append(several.Begin).OfType<FunctionSymbol>().SelectMany(f => f.Calls).Select(c => c.Callee.Name)
            .Concat(pages.Values.SelectMany(p => p.Symbol?.Externals ?? []).Where(e => e.Library == several.Name).Select(e => e.Symbol)).ToHashSet();
        return several.Functions.Where(f => f.Of?.Name == name).Select(f => (f, called.Contains(f.Name)));
    }

    string Version(Page page, FunctionSymbol f) {
        var chosen = f.Chosen!.Value;
        var kind = chosen.Name.Length > 0 || chosen.Kind == Kind.Float32 ? new Choice(chosen.Kind, chosen.Lanes).TypeName : chosen.Lanes == 1 ? "1 lane" : $"{chosen.Lanes} lanes";
        return f.Effect.HasFlag(Pir.Effect.Gpu) ? kind : $"{kind} ({Estimate(page, f.Name).Time})";
    }

    static string Told(double nanoseconds) => nanoseconds switch { < 1e3 => $"{nanoseconds:0.#} ns", < 1e6 => $"{nanoseconds / 1e3:0.#} us", < 1e9 => $"{nanoseconds / 1e6:0.#} ms", _ => $"{nanoseconds / 1e9:0.#} s" };

    /// <summary>Maximum number of standard-library doc matches printed by <see cref="Ask"/>.</summary>
    const int MostTold = 6;

    /// <summary>Returns up to two sentences from <c>spec/lang.md</c> and <c>spec/arithmetic.md</c> mentioning built-in <paramref name="word"/>, with file and line prefixes.</summary>
    static List<string> Described(string word) {
        var told = new List<(bool Opens, string Text)>();
        if (!Checker.IsWord(word) || Programs.Home() is not { } home) {
            return [];
        }
        var shown = new System.Text.RegularExpressions.Regex($@"`{word}(\([^`]*)?`|\[{word}s?\]");
        foreach (var file in new[] { "lang.md", "arithmetic.md" }) {
            var (path, at, paragraph) = (Path.Combine(home, "spec", file), 0, new List<string>());
            foreach (var line in File.ReadLines(path).Append("")) {
                at++;
                if (line.Trim().Length > 0) {
                    paragraph.Add(line.Trim());
                    continue;
                }
                var (text, first) = (string.Join('\n', paragraph), at - paragraph.Count);
                paragraph.Clear();
                if (text.StartsWith("```", StringComparison.Ordinal) || text[..Math.Min(text.Length, 1)] is "|" or "-" || shown.Match(text) is not { Success: true } match) {
                    continue;
                }
                var (from, to) = (text.LastIndexOfAny(['.', ':'], match.Index) is var dot && dot > 0 && char.IsWhiteSpace(text[dot + 1]) ? dot + 2 : 0, match.Index + match.Length);
                while (to < text.Length && !(text[to - 1] == '.' && char.IsWhiteSpace(text[to]))) {
                    to++;
                }
                var line0 = first + text[..from].Count(c => c == '\n');
                told.Add((match.Index <= from + 12, $"{Path.GetRelativePath(Environment.CurrentDirectory, path).Replace('\\', '/')}:{line0}  {word}\n  {text[from..to].ReplaceLineEndings(" ")}"));
            }
        }
        // Prefer sentences that introduce the word near the start.
        return [.. told.OrderBy(t => !t.Opens).Take(2).Select(t => t.Text)];
    }

    /// <summary>Lists locations matching the name suffix <paramref name="asked"/>. Above 12 matches, omits docs, uses, call and timing details.</summary>
    public static IReadOnlyList<Diagnostic> Ask(IReadOnlyList<IReadOnlyList<string>> programs, string asked, Shelf shelf, Action<string> say) {
        var made = new ReferencePages();
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) return wrong;
        var path = asked.Split('.');
        var all = made.Names().ToList();
        foreach (var page in made.pages.Values) {
            foreach (var item in page.Syntax.Nodes) {
                if (item.Kind is SyntaxKind.Begin or SyntaxKind.Tick or SyntaxKind.State or SyntaxKind.Migrate or SyntaxKind.Entry) {
                    var name = item.Kind == SyntaxKind.State && path[^1] == "State" ? "State" : item.Kind.ToString().ToLowerInvariant();
                    all.Add(new Named(page, [page.Name, name], item));
                }
            }
        }
        // List exported standard-library symbols before node, launcher, and world declarations.
        static bool IsStandard(Named n) => n.Page.Syntax.Tree.Source.Standard && (n.Path.Length != 2 || n.Item.Exported);
        var found = all.Where(n => n.Ends(path)).OrderBy(n => !IsStandard(n)).ToList();
        var told = path.Length == 1 ? Described(path[0]) : [];
        if (path.Length == 1 && asked == asked.ToLowerInvariant()) {
            foreach (var module in made.pages.Values.Select(p => p.Name).Distinct().Where(m => m != asked && m.Equals(asked, StringComparison.OrdinalIgnoreCase))) {
                told.Add($"`{module}` is a module. Run `puckc ask {module}` to list its exports.");
            }
        }
        if (path.Length == 1 && !found.Any(IsStandard)) {
            var word = new System.Text.RegularExpressions.Regex($@"\b{System.Text.RegularExpressions.Regex.Escape(path[0])}s?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            told.AddRange(all.Where(n => IsStandard(n) && (n.Path.Length == 1 || n.Path.Length == 2 && n.Item.Exported) && word.IsMatch(Words.Said(n.Item).Split(". ")[0]))
                .OrderBy(n => n.Path.Length).ThenBy(n => n.Text, StringComparer.Ordinal).DistinctBy(n => n.Text).Take(MostTold)
                .Select(n => $"{Where(n.Page, n.Item.Span.Start)}  {n.Text}\n  {Words.Said(n.Item).TrimEnd().ReplaceLineEndings("\n  ")}"));
        }
        told.ForEach(say);
        if (found.Count == 0 && told.Count == 0) {
            say($"No symbol named `{asked}`" + (Nearest.To(asked, all.Select(n => string.Join('.', n.Path[^Math.Min(path.Length, n.Path.Length)..])).Distinct()) is { } near ? $"; did you mean `{near}`?" : ""));
        }
        string Where(Page p, int at) => $"{Relative(Environment.CurrentDirectory, Path.Combine(root, p.File))}:{p.Line(at)}";
        foreach (var forms in found.GroupBy(n => (n.Page, n.Text))) {
            var n = forms.First();
            var head = n.Item.Child(SyntaxKind.Block) is { } body ? n.Item.Tree.Source.Slice(new Span(n.Item.Span.Start, body.Span.Start)) : n.Path.Length == 1 ? $"module {n.Text}" : n.Item.Text;
            say($"{Where(n.Page, n.Item.Span.Start)}  {n.Text}");
            if (found.Count > 12 && n.Path.Length != 1) continue;
            // References are grouped by name across shader overloads.
            foreach (var form in forms.Skip(1)) say($"  {Where(form.Page, form.Item.Span.Start)}  shader overload: {Words.Said(form.Item)}");
            say($"  {head.TrimEnd().ReplaceLineEndings("\n  ")}");
            if (Words.Said(n.Item) is { Length: > 0 } words) say($"  {words.ReplaceLineEndings("\n  ")}");
            // A constant that is a formula says what the formula gives.
            if (n.Path.Length == 2 && n.Item.Kind == SyntaxKind.Constant && n.Page.Symbol?.Worth.GetValueOrDefault(n.Path[1]) is { } worth && n.Item.Nodes is [.., var formula] && formula.Text.Trim() != worth) {
                say($"  It is worth `{worth}`.");
            }
            if (n.Path.Length == 1) {
                var exports = Words.Seen(n.Item).ToList();
                if (exports.Count == 0) say("  This module has no exports.");
                foreach (var item in exports) {
                    say($"  {Signature(n.Page, item).ReplaceLineEndings("\n  ")}");
                    if (First(Words.Said(item)) is { Length: > 0 } summary) say($"    {summary}");
                }
            }
            var name = n.Path.Length > 1 ? n.Path[1] : null;
            if (n.Path.Length == 2 && n.Item.Child(SyntaxKind.Where) is not null && n.Page.Symbol is { } several) {
                var versions = made.Versions(name!, several).Where(v => v.Called).ToList();
                say(versions.Count == 0 ? "  No callers instantiate this generic function." : $"  Instantiated for {string.Join(", ", versions.Select(v => made.Version(n.Page, v.Function)))}.");
            }
            if (n.Path.Length == 2 && n.Page.Symbol?.Functions.Append(n.Page.Symbol.Tick).Append(n.Page.Symbol.Begin).FirstOrDefault(f => f?.Name == name) is { } function) {
                say($"  This function {Does(function.Effect)}.");
                var calls = n.Page.Out.Where(o => o.Name.Owner == name && o.Name.Use == Uses.Calls).Select(o => o.To == n.Page ? o.Name.Name : $"{o.To.Name}.{o.Name.Name}").Distinct().ToList();
                if (calls.Count > 0) say($"  Calls: {string.Join(", ", calls)}.");
                if (!function.Effect.HasFlag(Pir.Effect.Gpu) && !made.IsCompiler(n.Page)) {
                    var (cost, time) = made.Estimate(n.Page, name!);
                    var of = n.Page.Syntax.Tree.Source;
                    if (n.Page.Symbol.Numbers.Count > 0 && name is "tick" or "begin") time += " (using default module numbers; run `puckc compose` for per-instance estimates)";
                    say($"  Estimated Steam Deck time (spec/budget.md §2): {time}. Top lines by estimated time:");
                    var lines = cost.Lines(name!);
                    foreach (var line in lines.Select(l => l.Key == 0 ? new(n.Item.Span.Start, l.Value) : l)  // Charge code before the first mark to the declaration.
                        .GroupBy(l => of.Position(l.Key).Line, (line, all) => (Line: line, Time: all.Sum(a => a.Value), At: all.Min(a => a.Key))).OrderByDescending(l => l.Time).Take(5)) {
                        say($"    {line.Time / lines.Values.Sum(),4:P0}  {Where(n.Page, line.At)}  {of.Text[line.At..].Split('\n')[0].TrimEnd()}");
                    }
                    // A version made for constant arguments has the loops of the function, and says the same of them.
                    foreach (var d in (n.Page.Loops?.Value ?? []).Where(d => d.Function.Name.Split(FunctionSymbol.Made)[0] == name).DistinctBy(d => d.Loop.Mark.At)) {
                        string Line(int at) => $"{Where(n.Page, at)}  {of.Text[at..].Split('\n')[0].TrimEnd()}";
                        if (d.Why is null) {
                            say($"  Runs on several cores, {d.Grain} {(d.Grain == 1 ? "step" : "steps")} at a time ({Told(d.Time / 1e3)} for {d.Loop.Bound} steps on one):\n    {Line(d.Loop.Mark.At)}");
                        } else {
                            say($"  Runs on one core, as {d.Why}:\n    {Line(d.Because.Mark.At > 0 ? d.Because.Mark.At : d.Loop.Mark.At)}");
                        }
                    }
                }
            }
            var uses = n.Page.In.Where(u => (name is not null || u.From != n.Page) && Is(n, u.Name) && (u.Name.Use != Uses.Links || Ends(u.From, u.Name))).ToLookup(u => u.Name.Use);
            var links = uses[Uses.Links].Count();
            var used = uses.Sum(u => u.Count()) - links;
            say(used == 0 ? "  No references in the loaded programs." : $"  {used} {(used == 1 ? "reference" : "references")}, by line:");
            foreach (var by in uses.OrderBy(g => g.Key)) {
                say(by.Key == Uses.Links ? $"  {links} {(links == 1 ? "link" : "links")} in comments, by line:" : $"  {by.Key.ToString().ToLowerInvariant()}");
                foreach (var m in by.GroupBy(u => u.From).OrderBy(g => g.Key.File, StringComparer.Ordinal)) {
                    say($"    {Where(m.Key, m.Min(u => u.Name.At.Start))}  " + string.Join("; ", m.OrderBy(u => u.Name.At.Start).GroupBy(u => u.Name.Owner).Select(o => $"{(o.Key.Length == 0 ? m.Key.Name : o.Key)} {string.Join(' ', o.Select(u => m.Key.Syntax.Tree.Source.Position(u.Name.At.Start).Line).Distinct())}")));
                }
            }
            if (made.RowOf(n, shelf) is { } row) say($"  {row}");
            // A constant that is made of this one stands for it under another name: what uses that constant uses this one too.
            if (n.Path.Length == 2 && n.Item.Kind == SyntaxKind.Constant) {
                var through = new List<(Named Made, List<(Page From, Reference Name)> Uses)>();
                var seen = new HashSet<(Page, string)> { (n.Page, n.Path[1]) };
                void Follow(Named of) {
                    var made = of.Page.In.Where(u => Is(of, u.Name) && u.Name.Use == Uses.Reads)
                        .SelectMany(u => all.Where(x => x.Page == u.From && x.Path.Length == 2 && x.Path[1] == u.Name.Owner && x.Item.Kind == SyntaxKind.Constant).Take(1)).ToList();
                    foreach (var constant in made) {
                        if (!seen.Add((constant.Page, constant.Path[1]))) continue;
                        through.Add((constant, [.. constant.Page.In.Where(u => Is(constant, u.Name) && u.Name.Use != Uses.Links && !all.Any(x => x.Page == u.From && x.Path.Length == 2 && x.Path[1] == u.Name.Owner && x.Item.Kind == SyntaxKind.Constant))]));
                        Follow(constant);
                    }
                }
                Follow(n);
                if (through.Sum(t => t.Uses.Count) is > 0 and var more) {
                    say($"  {more} more {(more == 1 ? "use" : "uses")} through constants that are made of it:");
                    foreach (var (constant, of) in through.Where(t => t.Uses.Count > 0)) {
                        say($"    {constant.Text}{(constant.Page.Symbol?.Worth.GetValueOrDefault(constant.Path[1]) is { } value ? $" = {value}" : "")}  " + string.Join("; ", of.GroupBy(u => u.From).OrderBy(g => g.Key.File, StringComparer.Ordinal)
                            .Select(m => $"{Where(m.Key, m.Min(u => u.Name.At.Start))} " + string.Join(", ", m.GroupBy(u => u.Name.Owner).Select(o => $"{(o.Key.Length == 0 ? m.Key.Name : o.Key)} {string.Join(' ', o.Select(u => m.Key.Syntax.Tree.Source.Position(u.Name.At.Start).Line).Distinct())}")))));
                    }
                }
            }
        }
        return [];
    }
}
