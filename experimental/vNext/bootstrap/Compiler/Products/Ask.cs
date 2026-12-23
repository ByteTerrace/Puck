using System.Text.RegularExpressions;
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
            var image = page.Machine ??= Uncoded ? Builder.Image(page.Placed!, Beside(page)) : null;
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

    /// <summary>The modules of the program that <paramref name="page"/> was checked in.</summary>
    IReadOnlyDictionary<string, ModuleProduct> Beside(Page page) => compiled.First(c => ReferenceEquals(c.Modules.GetValueOrDefault(page.Name), page.Product)).Modules;

    IEnumerable<(FunctionSymbol Function, bool Called)> Versions(string name, ModuleSymbol several) {
        var called = several.Functions.Append(several.Tick).Append(several.Begin).OfType<FunctionSymbol>().SelectMany(f => f.Calls).Select(c => c.Callee.Name)
            .Concat(pages.Values.Where(p => p.Product?.Imports.Contains(several.Name) == true).SelectMany(p => p.Product!.Pir!.Externals).Where(e => e.Library == several.Name).Select(e => e.Symbol)).ToHashSet();
        return several.Functions.Where(f => f.Of?.Name == name).Select(f => (f, called.Contains(f.Name)));
    }

    string Version(Page page, bool named, Choice choice, string name, Pir.Effect effect) {
        var kind = named || choice.Kind == Kind.Float32 ? choice.TypeName : choice.Lanes == 1 ? "1 lane" : $"{choice.Lanes} lanes";
        return effect.HasFlag(Pir.Effect.Gpu) ? kind : $"{kind} ({Estimate(page, name).Time})";
    }

    static string Told(double nanoseconds) => nanoseconds switch { < 1e3 => $"{nanoseconds:0.#} ns", < 1e6 => $"{nanoseconds / 1e3:0.#} us", < 1e9 => $"{nanoseconds / 1e6:0.#} ms", _ => $"{nanoseconds / 1e9:0.#} s" };

    /// <summary>Maximum number of standard-library doc matches printed by <see cref="Ask"/>.</summary>
    const int MostTold = 6;

    /// <summary>Returns up to two sentences from <c>spec/lang.md</c> and <c>spec/arithmetic.md</c> mentioning built-in <paramref name="word"/>, with file and line prefixes.</summary>
    static List<string> Described(string word) {
        var told = new List<(bool Opens, bool Alone, string Text)>();
        if (!Checker.IsWord(word) || Programs.Home() is not { } home) {
            return [];
        }
        var shown = new Regex($@"`{word}( \w+|\([^`]*)?`|\[{word}s?\]");
        foreach (var file in new[] { "lang.md", "arithmetic.md" }) {
            var (path, at, paragraph, begun) = (Path.Combine(home, "spec", file), 0, new List<string>(), false);
            foreach (var line in File.ReadLines(path).Append("")) {
                at++;
                // The table of contents stands before the first chapter.
                begun |= line.StartsWith("## ", StringComparison.Ordinal);
                if (line.Trim().Length > 0) {
                    paragraph.Add(line.Trim());
                    continue;
                }
                var (text, first) = (string.Join('\n', paragraph), at - paragraph.Count);
                paragraph.Clear();
                if (!begun || text.StartsWith("```", StringComparison.Ordinal) || text[..Math.Min(text.Length, 1)] is "|" or "-" || shown.Match(text) is not { Success: true } match) {
                    continue;
                }
                var (from, to) = (text.LastIndexOfAny(['.', ':'], match.Index) is var dot && dot > 0 && char.IsWhiteSpace(text[dot + 1]) ? dot + 2 : 0, match.Index + match.Length);
                while (to < text.Length && !(text[to - 1] == '.' && char.IsWhiteSpace(text[to]))) {
                    to++;
                }
                var line0 = first + text[..from].Count(c => c == '\n');
                told.Add((match.Index <= from + 12, !match.Value.Contains(' '), $"{Path.GetRelativePath(Environment.CurrentDirectory, path).Replace('\\', '/')}:{line0}  {word}\n  {text[from..to].ReplaceLineEndings(" ")}"));
            }
        }
        // Prefer sentences that introduce the word near the start, and the word alone to one with a name after it.
        return [.. told.OrderBy(t => !t.Opens).ThenBy(t => !t.Alone).Take(2).Select(t => t.Text)];
    }

    /// <summary>The names of the modules that each file mentions in its code, whose files a check of it needs.</summary>
    Dictionary<string, HashSet<string>> Mentioned() {
        var names = pages.Values.Select(p => p.Name).ToHashSet(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();
        return Trees.AsParallel().Select(t => (t.Key, Names: t.Value.Tokens.Where(x => x.Kind == TokenKind.Name && names.Contains(t.Value.Source.Slice(x.Span))).Select(x => t.Value.Source.Slice(x.Span).ToString()).ToHashSet(StringComparer.Ordinal)))
            .ToDictionary(t => t.Key, t => t.Names, StringComparer.Ordinal);
    }

    /// <summary>Whether other modules can use <paramref name="n"/>. Of a type and of state they can come to a member without its name.</summary>
    static bool IsSeen(Named n) => n.Page.Name == "Host" || n.Path.Length != 2 || n.Item.Exported || n.Item.Kind is not (SyntaxKind.Function or SyntaxKind.Constant or SyntaxKind.Begin or SyntaxKind.Tick or SyntaxKind.Migrate or SyntaxKind.Entry) || !n.Page.Syntax.Nodes.Contains(n.Item);

    /// <summary>
    /// The part of each program that a check needs to find every use of some names. A use in code looks as <see cref="Use"/> says, and its file comes to the file of the
    /// declaration through the modules that it mentions, and that those mention. A link needs no import. <paramref name="users"/> are the files of which that is so. A part has them and all that they mention.
    /// </summary>
    List<List<Source>> Narrowed(IReadOnlyList<Named> asked, out HashSet<string> users) {
        users = [];
        var mentioned = Mentioned();
        var wanted = asked.Select(n => (Of: n, Use: Use(n))).ToList();
        var parts = new List<HashSet<string>>();
        foreach (var program in loaded) {
            var files = program.SelectMany(s => Trees[s.Path].Root.Nodes.Where(t => t.Kind is SyntaxKind.Module or SyntaxKind.Interface).Select(t => (Name: Checker.NameOf(t, 1), s.Path))).ToLookup(m => m.Name, m => m.Path, StringComparer.Ordinal);
            var to = program.ToDictionary(s => s.Path, s => mentioned[s.Path].SelectMany(m => files[m]).ToList(), StringComparer.Ordinal);
            var from = to.SelectMany(t => t.Value.Select(f => (f, t.Key))).ToLookup(t => t.f, t => t.Key, StringComparer.Ordinal);
            var part = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (n, (code, link)) in wanted) {
                // What the node gives its worlds is named `host` in them, and `Host` is no module of theirs.
                var hosts = n.Page.Name == "Host";
                var near = !to.ContainsKey(n.Page.File) ? [] : Reached([n.Page.File, .. n.Page.Syntax.Has("implements") ? files[Checker.NameOf(n.Page.Syntax, 3)] : []], f => from[f]);
                part.UnionWith(program.Where(s => s.Path == n.Page.File || IsSeen(n) && ((hosts || near.Contains(s.Path)) && code.IsMatch(s.Text) || link.IsMatch(s.Text))).Select(s => s.Path));
            }
            if (part.Count == 0) continue;
            users.UnionWith(part);
            // These three are called for what is written without their names.
            parts.Add(Reached([.. part, .. files[Checker.PlacesIn], .. files[Checker.ViewsIn], .. files[Pir.Hashing.In]], f => to[f]));
        }
        var sources = loaded.SelectMany(l => l).DistinctBy(s => s.Path).ToList();
        return [.. parts.Where((p, k) => !parts.Where((q, j) => j != k && p.IsSubsetOf(q) && (j < k || p.Count < q.Count)).Any()).Select(p => sources.Where(s => p.Contains(s.Path)).ToList())];

        static HashSet<string> Reached(IEnumerable<string> begin, Func<string, IEnumerable<string>> next) {
            var (seen, waiting) = (begin.ToHashSet(StringComparer.Ordinal), new Queue<string>(begin));
            while (waiting.TryDequeue(out var at)) foreach (var f in next(at)) if (seen.Add(f)) waiting.Enqueue(f);
            return seen;
        }
    }

    /// <summary>
    /// What a use of <paramref name="n"/> in another module looks like: an item stands after the name of its module, and a function that takes a type of its module first also after a value of it.
    /// A member can stand alone, as where one gives it.
    /// </summary>
    static (Regex Code, Regex Link) Use(Named n) {
        var name = Regex.Escape(n.Path[^1]);
        // `host` is what a world calls the module `Host`.
        string[] homes = [n.Page.Name, n.Page.Name.ToLowerInvariant(), .. n.Page.Syntax.Has("implements") ? [Checker.NameOf(n.Page.Syntax, 3)!] : Array.Empty<string>()];
        string[] members = [.. (n.Path.Length > 2 ? [n.Path[^1]] : Words.Members(n.Item).Select(m => Checker.NameOf(m, 0)!)).Select(Regex.Escape)];
        // A type that the function leaves open can be one of the module's as well.
        var types = n.Page.Syntax.Nodes.Where(t => t.Kind is SyntaxKind.Struct or SyntaxKind.Enum && t.Declared is not null).Select(t => t.TextOf(t.Declared!.Value)).Append("State").ToList();
        var leads = n.Item.Child(SyntaxKind.Parameters)?.Child(SyntaxKind.Parameter) is { } first && (n.Item.Child(SyntaxKind.Where) is not null || types.Exists(first.Text.Contains));
        return (new(string.Join('|', [$@"\b(?:{string.Join('|', homes)})\s*\.\s*{name}\b", .. leads ? [$@"\.\s*{name}\s*\("] : Array.Empty<string>(), .. members.Select(m => $@"\b{m}\b")])),
            new($@"\[(?:{string.Join('|', homes)})\.(?:\w+\.)*{name}\b"));
    }

    /// <summary>The constants that are made of <paramref name="n"/>, of those, and so on. They stand for it under other names.</summary>
    static List<Named> MadeOf(Named n, IEnumerable<Named> all) {
        var (found, constants) = (new List<Named> { n }, all.Where(x => x.Path.Length == 2 && x.Item is { Kind: SyntaxKind.Constant, Nodes.Count: > 0 }).ToList());
        for (var k = 0; k < found.Count; k++) {
            var (inside, outside) = (new Regex($@"\b{Regex.Escape(found[k].Path[1])}\b"), Use(found[k]).Code);
            found.AddRange(constants.Where(x => (x.Page == found[k].Page ? inside : outside).IsMatch(x.Item.Text) && !found.Contains(x)).ToList());
        }
        return found;
    }

    /// <summary>
    /// Says what a name is that ends with <paramref name="asked"/>. Its declaration, its comment and the exports of a module come from the sources alone and are said at once. Then the files that can use
    /// the name are checked with what they need, for its effects, its uses and its time. Above <see cref="MostAsked"/> matches it lists only where they are.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Ask(IReadOnlyList<IReadOnlyList<string>> programs, string asked, Shelf shelf, Pieces? pieces, Action<string> say) {
        var made = new ReferencePages { Uncoded = true, Shelf = shelf, Pieces = pieces };
        var root = made.Open(programs);
        foreach (var (file, tree) in made.Trees) {
            foreach (var top in tree.Root.Nodes.Where(t => t.Kind is SyntaxKind.Module or SyntaxKind.Interface)) made.pages.TryAdd((file, Checker.NameOf(top, 1) ?? ""), new Page(file, top));
        }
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
            var word = new Regex($@"\b{Regex.Escape(path[0])}s?\b", RegexOptions.IgnoreCase);
            told.AddRange(all.Where(n => IsStandard(n) && (n.Path.Length == 1 || n.Path.Length == 2 && n.Item.Exported) && word.IsMatch(Words.Said(n.Item).Split(". ")[0]))
                .OrderBy(n => n.Path.Length).ThenBy(n => n.Text, StringComparer.Ordinal).DistinctBy(n => n.Text).Take(MostTold)
                .Select(n => $"{Where(n.Page, n.Item.Span.Start)}  {n.Text}\n  {Words.Said(n.Item).TrimEnd().ReplaceLineEndings("\n  ")}"));
        }
        told.ForEach(say);
        if (found.Count == 0 && told.Count == 0) {
            say($"No symbol named `{asked}`" + (Nearest.To(asked, all.Select(n => string.Join('.', n.Path[^Math.Min(path.Length, n.Path.Length)..])).Distinct()) is { } near ? $"; did you mean `{near}`?" : ""));
        }
        string Where(Page p, int at) => $"{Relative(Environment.CurrentDirectory, Path.Combine(root, p.File))}:{p.Line(at)}";
        // References are grouped by name across shader overloads.
        var names = found.GroupBy(n => (n.Page, n.Text)).ToList();
        foreach (var forms in names) {
            var n = forms.First();
            var head = n.Item.Child(SyntaxKind.Block) is { } body ? n.Item.Tree.Source.Slice(new Span(n.Item.Span.Start, body.Span.Start)) : n.Path.Length == 1 ? $"module {n.Text}" : n.Item.Text;
            say($"{Where(n.Page, n.Item.Span.Start)}  {n.Text}");
            if (found.Count > MostAsked && n.Path.Length != 1) continue;
            foreach (var form in forms.Skip(1)) say($"  {Where(form.Page, form.Item.Span.Start)}  shader overload: {Words.Said(form.Item)}");
            say($"  {head.TrimEnd().ReplaceLineEndings("\n  ")}");
            if (Words.Said(n.Item) is { Length: > 0 } words) say($"  {words.ReplaceLineEndings("\n  ")}");
            if (n.Path.Length == 1) {
                var exports = Words.Seen(n.Item).ToList();
                if (exports.Count == 0) say("  This module has no exports.");
                foreach (var item in exports) {
                    say($"  {Signature(n.Page, item).ReplaceLineEndings("\n  ")}");
                    if (First(Words.Said(item)) is { Length: > 0 } summary) say($"    {summary}");
                }
                var from = made.Importing(n.Page).ToList();
                say(from.Count == 0 ? "  Nothing in the loaded programs imports it." : $"  Imported by {from.Count} of the loaded modules, worlds and nodes:");
                foreach (var (page, at) in from) say($"    {Where(page, at)}  {page.Name}");
                // A comment names a module in brackets.
                var link = new Regex($@"\[{n.Page.Name}\]");
                var links = made.Trees.Values.Select(t => (t.Source, Ats: link.Matches(t.Source.Text).Select(m => t.Source.Position(m.Index).Line).ToList())).Where(l => l.Ats.Count > 0).OrderBy(l => l.Source.Path, StringComparer.Ordinal).ToList();
                if (links.Sum(l => l.Ats.Count) is > 0 and var count) say($"  {count} {(count == 1 ? "link" : "links")} in comments, by line:");
                foreach (var (source, ats) in links) say($"    {Relative(Environment.CurrentDirectory, Path.Combine(root, source.Path))}:{string.Join(' ', ats.Distinct())}");
            }
        }
        names.RemoveAll(n => n.First().Path.Length == 1);
        if (names.Count == 0 || found.Count > MostAsked) return [];
        var constants = names.ToDictionary(n => n.Key, n => MadeOf(n.First(), all));
        if (made.Load(made.Narrowed([.. constants.Values.SelectMany(m => m)], out var users), users) is { Count: > 0 } wrong) return wrong;
        foreach (var n in names.Select(f => f.First())) {
            if (names.Count > 1) say($"{Where(n.Page, n.Item.Span.Start)}  {n.Text}");
            made.Tell(n, constants[(n.Page, n.Text)], Where, say);
        }
        return [];
    }

    /// <summary>The number of matches up to which <see cref="Ask"/> tells of each.</summary>
    const int MostAsked = 12;

    /// <summary>Where the modules of the loaded programs import <paramref name="of"/>, and where their worlds and nodes first name it.</summary>
    IEnumerable<(Page From, int At)> Importing(Page of) => loaded.Where(l => l.Any(s => s.Path == of.File)).SelectMany(l => l).DistinctBy(s => s.Path).OrderBy(s => s.Path, StringComparer.Ordinal)
        .SelectMany(s => Trees[s.Path].Root.Nodes.Where(t => t != of.Syntax).Select(t => (Page: new Page(s.Path, t),
            At: t.Kind is SyntaxKind.World or SyntaxKind.Node ? t.Tree.Tokens.Where(x => x.Start >= t.Span.Start && x.End <= t.Span.End && t.TextOf(x) == of.Name).Select(x => (int?)x.Start).FirstOrDefault()
                : Checker.ImportsOf(t).Where(i => i.Name == of.Name).Select(i => (int?)i.Span.Start).FirstOrDefault())))
        .Where(t => t.At is not null).Select(t => (t.Page, t.At!.Value));

    /// <summary>Says of a declaration what only a check knows, from what <see cref="Load(IReadOnlyList{List{Source}}, HashSet{string})"/> found of it and of the <paramref name="constants"/> that may be made of it.</summary>
    void Tell(Named n, IReadOnlyList<Named> constants, Func<Page, int, string> where, Action<string> say) {
        var (name, symbol, item) = (n.Path[1], n.Page.Symbol, n.Path.Length == 2);
        // A constant that is a formula says what the formula gives.
        if (item && n.Item.Kind == SyntaxKind.Constant && symbol?.Worth.GetValueOrDefault(name) is { } worth && n.Item.Nodes is [.., var formula] && formula.Text.Trim() != worth) {
            say($"  It is worth `{worth}`.");
        }
        var function = item ? symbol?.Functions.Append(symbol.Tick).Append(symbol.Begin).FirstOrDefault(f => f?.Name == name) : null;
        if (function is not null) {
            say($"  This function {Does(function.Effect)}.");
            var calls = n.Page.Out.Where(o => o.Name.Owner == name && o.Name.Use == Uses.Calls).Select(o => o.To == n.Page ? o.Name.Name : $"{o.To.Name}.{o.Name.Name}").Distinct().ToList();
            if (calls.Count > 0) say($"  Calls: {string.Join(", ", calls)}.");
        }
        var uses = n.Page.In.Where(u => Is(n, u.Name) && (u.Name.Use != Uses.Links || Ends(u.From, u.Name))).ToLookup(u => u.Name.Use);
        var links = uses[Uses.Links].Count();
        var used = uses.Sum(u => u.Count()) - links;
        say(used == 0 ? "  No references in the loaded programs." : $"  {used} {(used == 1 ? "reference" : "references")}, by line:");
        foreach (var by in uses.OrderBy(g => g.Key)) {
            say(by.Key == Uses.Links ? $"  {links} {(links == 1 ? "link" : "links")} in comments, by line:" : $"  {by.Key.ToString().ToLowerInvariant()}");
            foreach (var m in by.GroupBy(u => u.From).OrderBy(g => g.Key.File, StringComparer.Ordinal)) say($"    {Lines(m, "  ", "; ")}");
        }
        // A constant that is made of this one stands for it under another name: what uses that constant uses this one too.
        Named? Constant(Page from, Reference r) => constants.Where(c => c.Page == from && c.Path[1] == r.Owner).Select(c => (Named?)c).FirstOrDefault();
        var made = new List<Named> { n };
        for (var k = 0; k < made.Count && constants.Count > 0; k++) {
            made.AddRange(made[k].Page.In.Where(u => Is(made[k], u.Name) && u.Name.Use == Uses.Reads).Select(u => Constant(u.From, u.Name)).OfType<Named>().Distinct().Where(c => !made.Contains(c)).ToList());
        }
        var through = made.Skip(1).Select(c => (Made: c, Uses: c.Page.In.Where(u => Is(c, u.Name) && u.Name.Use != Uses.Links && Constant(u.From, u.Name) is null).ToList())).Where(t => t.Uses.Count > 0).ToList();
        if (through.Sum(t => t.Uses.Count) is > 0 and var more) {
            say($"  {more} more {(more == 1 ? "use" : "uses")} through constants that are made of it:");
            foreach (var (constant, of) in through) {
                say($"    {constant.Text}{(constant.Page.Symbol?.Worth.GetValueOrDefault(constant.Path[1]) is { } value ? $" = {value}" : "")}  " + string.Join("; ", of.GroupBy(u => u.From).OrderBy(g => g.Key.File, StringComparer.Ordinal).Select(m => Lines(m, " ", ", "))));
            }
        }
        if (item && symbol is not null && n.Item.Child(SyntaxKind.Where) is not null) {
            var versions = Versions(name, symbol).Where(v => v.Called).ToList();
            say(versions.Count == 0 ? "  No callers instantiate this generic function." : $"  Instantiated for {string.Join(", ", versions.Select(v => v.Function.Chosen!.Value is var c ? Version(n.Page, c.Name.Length > 0, new Choice(c.Kind, c.Lanes), v.Function.Name, v.Function.Effect) : ""))}.");
        }
        if (function is not null && !function.Effect.HasFlag(Pir.Effect.Gpu) && !IsCompiler(n.Page)) {
            var (cost, time) = Estimate(n.Page, name);
            var of = n.Page.Syntax.Tree.Source;
            string Line(int at) => $"{where(n.Page, at)}  {of.Text[at..].Split('\n')[0].TrimEnd()}";
            if (symbol!.Numbers.Count > 0 && name is "tick" or "begin") time += " (using default module numbers; run `puckc compose` for per-instance estimates)";
            say($"  Estimated Steam Deck time (spec/budget.md §2): {time}. Top lines by estimated time:");
            var lines = cost.Lines(name);
            foreach (var line in lines.Select(l => l.Key == 0 ? new(n.Item.Span.Start, l.Value) : l)  // Charge code before the first mark to the declaration.
                .GroupBy(l => of.Position(l.Key).Line, (line, all) => (Line: line, Time: all.Sum(a => a.Value), At: all.Min(a => a.Key))).OrderByDescending(l => l.Time).Take(5)) {
                say($"    {line.Time / lines.Values.Sum(),4:P0}  {Line(line.At)}");
            }
            // A version made for constant arguments has the loops of the function, and says the same of them.
            foreach (var d in Builder.Loops(n.Page.Placed!, Beside(n.Page), name).DistinctBy(d => d.Loop.Mark.At)) {
                say(d.Why is null ? $"  Runs on several cores, {d.Grain} {(d.Grain == 1 ? "step" : "steps")} at a time ({Told(d.Time / 1e3)} for {d.Loop.Bound} steps on one):\n    {Line(d.Loop.Mark.At)}"
                    : $"  Runs on one core, as {d.Why}:\n    {Line(d.Because.Mark.At > 0 ? d.Because.Mark.At : d.Loop.Mark.At)}");
            }
        }

        string Lines(IGrouping<Page, (Page From, Reference Name)> uses, string first, string then) => where(uses.Key, uses.Min(u => u.Name.At.Start)) + first + string.Join(then, uses.OrderBy(u => u.Name.At.Start).GroupBy(u => u.Name.Owner)
            .Select(o => $"{(o.Key.Length == 0 ? uses.Key.Name : o.Key)} {string.Join(' ', o.Select(u => uses.Key.Line(u.Name.At.Start)).Distinct())}"));
    }
}
