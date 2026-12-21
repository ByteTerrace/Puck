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
        public ModuleSymbol? Symbol { get; set; }
        public X64.MachineCode? Machine { get; set; }
        /// <summary>What is decided about the long loops of the module's tick, worked out when it is asked for.</summary>
        public Lazy<IReadOnlyList<Splitting.Decision>>? Loops { get; set; }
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
    readonly List<Syntax> tops = [];

    static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');

    ReferencePages() { }

    /// <summary>Checks all programs and merges their symbol references, returning the common root in <paramref name="root"/>.</summary>
    IReadOnlyList<Diagnostic> Load(IReadOnlyList<IReadOnlyList<string>> programs, out string root) {
        var files = new Dictionary<string, Source>(StringComparer.Ordinal);
        Source ReadOnce(string path) {
            if (!files.TryGetValue(path, out var source)) files.Add(path, source = Files.Read(Programs.Standard ?? Environment.CurrentDirectory, path));
            return source;
        }
        var all = programs.Select(paths => Files.Find(paths, ReadOnce)).ToList();
        root = Files.Root([.. files.Keys]);
        foreach (var (path, source) in files) {
            files[path] = new Source(Relative(root, path), source.Text) { Standard = source.Standard };
        }
        var trees = new List<Tree>();
        var mentions = new List<(string File, string Module, Reference Name)>();
        IReadOnlyDictionary<string, ModuleInterface?> faces = new Dictionary<string, ModuleInterface?>();
        var session = new Session {
            CheckedTree = (tree, known) => {
                trees.Add(tree);
                faces = known;
                return (module, name) => mentions.Add((tree.Source.Path, module, name));
            },
        };
        var pending = new List<(Page Page, Reference Name, Dictionary<string, List<Page>> Names)>();
        foreach (var program in all) {
            trees.Clear();
            mentions.Clear();
            var sources = program.Select(f => files[f]).ToList();
            loaded.Add(sources);
            var c = session.Check(sources);
            if (c.All.Count > 0) return c.All;
            var names = new Dictionary<string, List<Page>>(StringComparer.Ordinal);
            Read(trees, c, faces, names, pending);
            foreach (var (file, module, name) in mentions) pending.Add((pages[(file, module)], name, names));
        }
        foreach (var (page, name, names) in pending) Join(page, name, names);
        return [];
    }

    void Read(List<Tree> trees, Compiled c, IReadOnlyDictionary<string, ModuleInterface?> faces, Dictionary<string, List<Page>> names,
        List<(Page, Reference, Dictionary<string, List<Page>>)> told) {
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
                if (c.Modules.GetValueOrDefault(page.Name)?.Symbol is { } symbol) {
                    page.Symbol ??= symbol;
                    page.Machine ??= c.Modules[page.Name].Machine;
                    page.Loops ??= new(() => Builder.Loops(c.Modules[page.Name], c.Modules));
                    var notes = symbol.References.Concat(c.Modules[page.Name].Examples?.References ?? []).Select(r => r.Name.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal) ? r with { Name = r.Name[..^FunctionSymbol.Float.Length] } : r).ToHashSet();
                    page.Notes.UnionWith(notes);
                    told.AddRange(notes.Where(r => r.Module != "local").Select(r => (page, r, names)));
                    if (symbol.Implements is { } face) {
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

    void Join(Page from, Reference name, Dictionary<string, List<Page>> names) {
        // Resolve `host` references to the `Host` declaration when loaded in the same program set.
        var to = name.Module switch { "" => [from], "host" => pages.Values.Where(p => p.Name == "Host").ToList(), var m => names.GetValueOrDefault(m) ?? [] };
        foreach (var p in to) {
            from.Imports.Add(p);
            from.Out.Add((p, name));
            p.In.Add((from, name));
        }
    }

}
