using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Collects declarations and resolved references shared by queries, refactorings, and reference page generation.</summary>
public sealed partial class ReferencePages {
    /// <summary>A module or interface collected from one or more programs.</summary>
    sealed partial class Page(string file, Syntax syntax) {
        public string File { get; } = file;
        public Syntax Syntax { get; } = syntax;
        public string Name { get; } = Checker.NameOf(syntax, 1) ?? "";
        public int Line(int at) => Syntax.Tree.Source.Position(at).Line;
        public ModuleInterface? Face { get; set; }
        /// <summary>What the module came to in the first program that has it, or null for an interface. One from the build cache is checked when its <see cref="Symbol"/> is asked for.</summary>
        public ModuleProduct? Product { get; set; }
        public ModuleSymbol? Symbol => Product?.Symbol;
        public X64.MachineCode? Machine { get; set; }
        /// <summary><see cref="Product"/> with the places in its code as its source stands. In the build cache they can be those before an edit of a comment.</summary>
        public ModuleProduct? Placed => field ??= Product is { } p ? p with { Pir = Lowering.Lower(p.Symbol!) } : null;
        /// <summary>All resolved references in this module, including locals.</summary>
        public HashSet<Reference> Notes { get; } = [];
        /// <summary>Outgoing and incoming cross-item references across loaded programs.</summary>
        public HashSet<(Page To, Reference Name)> Out { get; } = [];
        public HashSet<(Page From, Reference Name)> In { get; } = [];
        public HashSet<Page> Imports { get; } = [];
        /// <summary>Entry functions invoked by a node.</summary>
        public HashSet<string> Entered { get; } = [];
    }

    readonly Dictionary<(string File, string Name), Page> pages = [];
    /// <summary>Loaded program source lists and all top-level syntax nodes.</summary>
    List<List<Source>> loaded = [];
    /// <summary>What each of them came to, where an edit is to be compared with it.</summary>
    readonly List<Compiled> compiled = [];
    readonly List<Syntax> tops = [];

    /// <summary>The syntax of each file that <see cref="Open"/> read, in the order in which a check reads them.</summary>
    Dictionary<string, Tree> Trees => field ??= loaded.SelectMany(l => l.OrderBy(s => !s.Standard).ThenBy(s => s.Path, StringComparer.Ordinal)).DistinctBy(s => s.Path)
        .AsParallel().AsOrdered().Select(s => (s.Path, Tree: Front.Parse(s, new Diagnostics()))).ToDictionary(t => t.Path, t => t.Tree, StringComparer.Ordinal);

    /// <summary>Leaves out the machine code, which holds all products of each program.</summary>
    bool NamesOnly { get; init; }

    /// <summary>Checks without making machine code, which the pages then lack, for an edit that asks only what names mean.</summary>
    bool Uncoded { get; init; }
    /// <summary>What checked the programs. An edit begins from it, so that only what the edit reaches is checked again.</summary>
    Session session = new();
    /// <summary>The build cache, and what was kept of functions by an earlier command, for what checks without code.</summary>
    Shelf? Shelf { get; init; }
    Pieces? Pieces { get; init; }

    static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');

    ReferencePages() { }

    /// <summary>Reads the files of all programs into <see cref="loaded"/>, each once, and returns the root that they have in common. Nothing is checked yet.</summary>
    string Open(IReadOnlyList<IReadOnlyList<string>> programs) {
        var files = new Dictionary<string, Source>(StringComparer.Ordinal);
        Source ReadOnce(string path) {
            if (!files.TryGetValue(path, out var source)) files.Add(path, source = Files.Read(Programs.Standard ?? Environment.CurrentDirectory, path));
            return source;
        }
        var all = programs.Select(paths => Files.Find(paths, ReadOnce)).ToList();
        var root = Files.Root([.. files.Keys]);
        foreach (var (path, source) in files) {
            files[path] = new Source(Relative(root, path), source.Text) { Standard = source.Standard, File = path };
        }
        loaded = [.. all.Select(program => program.Select(f => files[f]).ToList())];
        return root;
    }

    /// <summary>Checks all programs and merges their symbol references, returning the common root in <paramref name="root"/>.</summary>
    IReadOnlyList<Diagnostic> Load(IReadOnlyList<IReadOnlyList<string>> programs, out string root) {
        root = Open(programs);
        return Load();
    }

    /// <summary>Checks the programs that <see cref="Open"/> read, or only <paramref name="parts"/> of them.</summary>
    /// <param name="users">The files whose references are wanted, or null for all.</param>
    IReadOnlyList<Diagnostic> Load(IReadOnlyList<List<Source>>? parts = null, HashSet<string>? users = null) {
        var trees = new List<Tree>();
        var links = new List<(Syntax Top, Reference Name)>();
        IReadOnlyDictionary<string, ModuleInterface?> faces = new Dictionary<string, ModuleInterface?>();
        var beyond = session.Beyond;
        session = new Session(Shelf, Pieces) {
            Uncoded = Uncoded,
            // A link can lead out of the part of a program that is checked.
            Beyond = name => pages.Values.FirstOrDefault(p => p.Name == name)?.Syntax.Tree.Source ?? beyond(name),
            CheckedTree = (tree, known) => {
                trees.Add(tree);
                faces = known;
                return (top, name) => links.Add((top, name));
            },
        };
        // A node may name a host that a later program declares, and a link a module that its program does not hold. Every other name is of its own program, and what that told is dropped with it.
        var later = new HashSet<(Page Page, Reference Name)>();
        // Worlds and nodes have no page, but their comments link too.
        var worlds = new Dictionary<(string File, string Name), Page>();
        foreach (var sources in parts ?? loaded) {
            trees.Clear();
            links.Clear();
            var c = session.Check(sources);
            if (c.All.Count > 0) return c.All;
            if (Uncoded) compiled.Add(c);
            var names = new Dictionary<string, List<Page>>(StringComparer.Ordinal);
            var told = new List<(Page Page, Reference Name)>();
            Read(trees, c, faces, names, told, users);
            foreach (var page in names.Values.SelectMany(p => p)) page.Imports.UnionWith((page.Product?.Imports ?? []).SelectMany(i => names.GetValueOrDefault(i) ?? []));
            foreach (var (top, name) in links) {
                var key = (top.Tree.Source.Path, Checker.NameOf(top, 1)!);
                var page = pages.GetValueOrDefault(key) ?? (worlds.TryGetValue(key, out var world) ? world : worlds[key] = new Page(key.Path, top));
                if (name.Module == "local") page.Notes.Add(name);
                else told.Add((page, name));
            }
            foreach (var (page, name) in told) {
                if (name.Module == "host" || name.Use == Uses.Links && name.Module.Length > 0 && !names.ContainsKey(name.Module)) later.Add((page, name));
                else Join(page, name, names.GetValueOrDefault);
            }
        }
        foreach (var (page, name) in later) Join(page, name, m => [.. pages.Values.Where(p => p.Name == m).Take(1)]);
        return [];
    }

    void Read(List<Tree> trees, Compiled c, IReadOnlyDictionary<string, ModuleInterface?> faces, Dictionary<string, List<Page>> names,
        List<(Page, Reference)> told, HashSet<string>? users) {
        foreach (var top in trees.SelectMany(t => t.Root.Nodes)) {
            tops.Add(top);
            if (top.Kind is SyntaxKind.Module or SyntaxKind.Interface) {
                var key = (top.Tree.Source.Path, Checker.NameOf(top, 1)!);
                if (!pages.TryGetValue(key, out var page)) {
                    pages.Add(key, page = new Page(key.Path, top));
                }
                page.Face ??= faces.GetValueOrDefault(page.Name);
                names.TryAdd(page.Name, []);
                names[page.Name].Add(page);
                if (c.Modules.GetValueOrDefault(page.Name) is { } product) {
                    var known = page.Product is { } first && first.BuildKey == product.BuildKey && first.ExamplesAsked.SequenceEqual(product.ExamplesAsked) && page.Notes.Count > 0;
                    page.Product ??= product;
                    if (!NamesOnly && !Uncoded) page.Machine ??= c.Modules[page.Name].Machine;
                    // A module of the library is in many programs and has the same references in each.
                    if (!known && users?.Contains(page.File) != false) {
                        page.Notes.UnionWith(session.NamesOf(product).Select(r => r.Name.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal) ? r with { Name = r.Name[..^FunctionSymbol.Float.Length] } : r).ToHashSet());
                    }
                    told.AddRange(page.Notes.Where(r => r.Module != "local").Select(r => (page, r)));
                    if (product.Implements is { } face) {
                        names.TryAdd(face, []);
                        names[face].Add(page);
                    }
                }
            }
            foreach (var entry in top.All(SyntaxKind.NodeEntry).Select(e => e.Child(SyntaxKind.Instance)!.Value)) {
                names.GetValueOrDefault(Checker.NameOf(entry, entry.Token(TokenKind.Colon) is null ? 0 : 1)!)?.ForEach(p => p.Entered.Add("run"));
            }
        }
    }

    void Join(Page from, Reference name, Func<string, List<Page>?> names) {
        // Resolve `host` references to the `Host` declaration when loaded in the same program set.
        var to = name.Module switch { "" => [from], "host" => pages.Values.Where(p => p.Name == "Host").ToList(), var m => names(m) ?? [] };
        foreach (var p in to) {
            if (name.Use != Uses.Links) from.Imports.Add(p);
            from.Out.Add((p, name));
            p.In.Add((from, name));
        }
    }
    /// <summary>Whether <paramref name="r"/> is what a link leads to, and not a name on the way there.</summary>
    static bool Ends(Page from, Reference r) => r.Use == Uses.Links && from.Syntax.Tree.Source.Text[r.At.End] == ']';
}
