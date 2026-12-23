using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Output of a single compilation: diagnostics, built modules, composed plans, rebuilt names, and stage timings.</summary>
public sealed record Compiled(IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyDictionary<string, ModuleProduct> Modules, IReadOnlyList<WorldProduct> Worlds, IReadOnlyList<string> Rebuilt, Stages Stages) {
    public bool Succeeded => Diagnostics.Count == 0;

    /// <summary>Gets documentation and example diagnostics. These do not block code generation for running worlds.</summary>
    public required IReadOnlyList<Diagnostic> Words { get; init; }
    public IReadOnlyList<Diagnostic> All => [.. Diagnostics, .. Words];

    /// <summary>Gets non-blocking informational diagnostics (such as completed migrations or misplaced doc comments).</summary>
    public required IReadOnlyList<Diagnostic> Remarks { get; init; }
    public IReadOnlyList<Diagnostic> Said => [.. All, .. Remarks];
    /// <summary>Gets the declared interfaces, which modules can implement.</summary>
    public required IReadOnlyDictionary<string, DeclaredInterface> Interfaces { get; init; }

    /// <summary>Gets all encoded module and world artifacts keyed by content digest.</summary>
    public IEnumerable<KeyValuePair<Digest, byte[]>> Products => Modules.Values.SelectMany(m => m.Bytes).Concat(Worlds.SelectMany(w => w.Bytes)).DistinctBy(p => p.Key);

    internal Pir.Module Linked(Pir.Module pir, IReadOnlyList<string> roots) => Bodies.Linked(pir, roots, name => Modules.GetValueOrDefault(name)?.Pir);
}

/// <summary>Incremental compilation session shared by the CLI, <c>serve</c>, and tests.</summary>
/// <remarks>Caches module products by text key and tracks running plans for migration. When given a <paramref name="shelf"/> build cache, reuses and persists artifacts across processes. <paramref name="pieces"/> are those that an earlier session made and no other uses now.</remarks>
public sealed class Session(Shelf? shelf = null, Pieces? pieces = null) {
    /// <summary>Caches each function's post-inlining body and machine code across builds in this session (<see cref="Compiler.Pieces"/>).</summary>
    public Pieces FunctionPieces { get; } = pieces ?? new();
    /// <summary>Where the checker stopped in this compile.</summary>
    readonly List<string> untaken = [];

    /// <summary>Test-only: generates the code of each module before the next one is checked, and not beside it.</summary>
    public bool InOrder { get; init; }

    /// <summary>Leaves each module at its PIR, without machine code and shaders, for one who asks only what its names and functions mean.</summary>
    internal bool Uncoded { get; init; }

    /// <summary>Minimum module cache capacity. Allow twice the current module count to accommodate successive edits.</summary>
    const int MostBuilt = 64;
    /// <summary>The module products to keep at least. A session that checks one edit after the other and goes back to none of them needs few.</summary>
    internal int Kept { get; init; } = MostBuilt;
    /// <summary>Most edits tried one by one for each source.</summary>
    const int MostTried = 16;
    int most;

    /// <summary>Cached module products keyed by text key, ordered least- to most-recently used.</summary>
    readonly OrderedDictionary<Digest, ModuleProduct> built = [];
    /// <summary>Most recent product per module name, used for incremental reuse.</summary>
    readonly Dictionary<string, ModuleProduct> latest = new(StringComparer.Ordinal);
    internal Func<Tree, IReadOnlyDictionary<string, ModuleInterface?>, Action<Syntax, Reference>>? CheckedTree { get; init; }
    /// <summary>Finds a module that the program does not hold, by its name, for the links that lead to it.</summary>
    internal Func<string, Source?> Beyond { get; init; } = name => Programs.StandardModules().GetValueOrDefault(name.ToLowerInvariant()) is { } file ? Files.Read(Programs.Standard!, file) : null;
    sealed class Parsed(Tree tree, IReadOnlyList<Diagnostic> errors) {
        public Tree Tree { get; } = tree;
        public IReadOnlyList<Diagnostic> Errors { get; } = errors;
        /// <summary>What <see cref="Words"/> says of the comments, and the modules that it asked for.</summary>
        public (Dictionary<string, Syntax?> Asked, IReadOnlyList<Diagnostic> Said)? Comments { get; set; }
    }
    readonly Dictionary<Source, Parsed> parsed = [];
    /// <summary>What <see cref="Beyond"/> found, read once for the session.</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Syntax?> beyond = new(StringComparer.Ordinal);
    readonly Dictionary<string, WorldProduct> running = new(StringComparer.Ordinal);
    /// <summary>True for standard sources alone. Mixed programs skip running standard-library examples.</summary>
    bool ours;

    /// <summary>Gets the accepted running plans used as migration predecessors.</summary>
    public IReadOnlyDictionary<string, WorldProduct> Running => running;
    public void Accept(WorldProduct world) => running[world.World] = world;

    /// <summary>Takes over the products and the pieces of <paramref name="other"/>, a session of the same options that nothing uses any more.</summary>
    /// <remarks>Its keys are of content, so what it holds stands here too.</remarks>
    internal void Adopt(Session other) {
        FunctionPieces.Adopt(other.FunctionPieces);
        foreach (var (key, whole) in other.built) {
            if (built.TryGetValue(key, out var known) && known.Source == whole.Source) {
                // What this session said and still has to say of the module's blocks stands.
                built[key] = whole with { Reached = known.Reached, Held = known.Held, Aside = known.Aside, Remark = known.Remark };
                if (latest.GetValueOrDefault(whole.Name)?.TextKey == key) latest[whole.Name] = built[key];
            }
        }
    }

    /// <summary>Begins with the modules that <paramref name="first"/> has compiled, so that several sessions compile what they share once. <paramref name="first"/> may compile nothing after this.</summary>
    /// <param name="alone">Whether this session is the only one that follows and has the pieces of <paramref name="first"/> itself.</param>
    internal void Follow(Session first, bool alone = false) {
        foreach (var (source, tree) in first.parsed) parsed.TryAdd(source, new(tree.Tree, tree.Errors));
        foreach (var (key, product) in first.built) {
            built.TryAdd(key, product);
        }
        if (alone) {
            foreach (var (name, product) in first.latest) latest.TryAdd(name, product);
        }
    }

    readonly HashSet<(string Path, string Code, string Of)> told = [];
    /// <summary>Returns the remarks not returned before for the same text, so that a message at every save repeats none.</summary>
    internal IEnumerable<Diagnostic> Unsaid(Compiled result) => result.Remarks.Where(d => told.Add((d.Source.Path, d.Code, d.Source.Slice(d.Span).ToString())));

    /// <summary>Allows local migrations to truncate arrays and clamp values to narrower ranges.</summary>
    public bool Cuts { get; init; }

    /// <summary>Checks draft sources without requiring a previous layout for authored <c>migrate</c> blocks.</summary>
    public Compiled Check(IReadOnlyList<Source> sources) => Compile(sources, false, null, true, !InOrder);

    /// <summary>Compiles <paramref name="sources"/>, and composes world/node plans when <paramref name="compose"/> is true without accepting them.</summary>
    public Compiled Compile(IReadOnlyList<Source> sources, bool compose, Stages? stages = null) => Compile(sources, compose, stages, false, !InOrder);

    /// <param name="beside">Whether modules generate their code beside the checks of those that follow.</param>
    Compiled Compile(IReadOnlyList<Source> sources, bool compose, Stages? stages, bool checking, bool beside) {
        stages ??= new Stages();
        var errors = new Diagnostics();
        var words = new Diagnostics();
        var modules = new Dictionary<string, Syntax>(StringComparer.Ordinal);
        var worlds = new Dictionary<string, Syntax>(StringComparer.Ordinal);  // and nodes: each has a plan and a head by its name
        var interfaces = new Dictionary<string, Syntax>(StringComparer.Ordinal);
        var trees = new List<Tree>();
        var unparsed = new HashSet<Source>();
        var flawed = new HashSet<string>(StringComparer.Ordinal);
        var live = sources.ToHashSet();
        foreach (var stale in parsed.Keys.Where(k => !live.Contains(k)).ToList()) {
            parsed.Remove(stale);
        }
        stages.Run("parse", () => {
            Source[] unread = [.. live.Where(s => !parsed.ContainsKey(s))];
            var read = new Parsed[unread.Length];
            Parallel.For(0, unread.Length, i => read[i] = Parse(unread[i]));
            foreach (var (s, known) in unread.Zip(read)) parsed.Add(s, known);
        });
        foreach (var s in sources.OrderBy(s => !s.Standard).ThenBy(s => s.Path, StringComparer.Ordinal)) {
            if (errors.Full) {
                break;
            }
            var (tree, found) = (parsed[s].Tree, parsed[s].Errors);
            // A complete example has no part in the program. A missing boundary still makes the draft unsafe to publish.
            if (found.Count > 0) {
                var blocks = tree.Root.All(SyntaxKind.Module).SelectMany(m => m.All(SyntaxKind.Example))
                    .Select(e => e.Child(SyntaxKind.Block)).OfType<Syntax>()
                    .Where(b => b.Token(TokenKind.OpenBrace) != null && b.Token(TokenKind.CloseBrace) != null).ToList();
                foreach (var error in found) {
                    if (blocks.Any(b => b.Span.Start < error.Span.Start && error.Span.End <= b.Span.End)) {
                        words.AddRange([error]);
                    } else {
                        unparsed.Add(s);
                        errors.AddRange([error]);
                    }
                }
            }
            trees.Add(tree);
            foreach (var n in tree.Root.Nodes.Where(n => n.Kind is SyntaxKind.Module or SyntaxKind.World or SyntaxKind.Node or SyntaxKind.Interface)) {
                // Missing names already have S001 and an insertion. They declare no symbol until repaired.
                if (n.Token(TokenKind.Name, 1) is not { } token) {
                    continue;
                }
                var name = n.TextOf(token);
                var moduleName = n.Kind is SyntaxKind.Module or SyntaxKind.Interface;
                var group = n.Kind == SyntaxKind.Module ? modules : n.Kind == SyntaxKind.Interface ? interfaces : worlds;
                if (moduleName && (modules.ContainsKey(name) || interfaces.ContainsKey(name))) {
                    flawed.Add(name);
                } else if (group.TryAdd(name, n)) {
                    continue;
                }
                var kind = moduleName ? "module or interface" : worlds[name].Kind == SyntaxKind.Node ? "node" : "world";
                var same = new[] { group, modules, interfaces }.First(g => g.ContainsKey(name))[name];
                var other = same.Tree.Source;
                errors.Add("N002", tree.Source, token.Span,
                    new(other.Standard && !tree.Source.Standard ? $"Module name `{name}` conflicts with a standard-library module" : $"Duplicate {kind} name `{name}`") {
                        Name = name,
                        Places = other == tree.Source ? [(same.Token(TokenKind.Name, 1)!.Value.Span, "first declared here")] : [],
                        Note = other != tree.Source && !other.Standard ? $"Also declared in `{other.Shown}`." : null,
                        Help = "Choose a distinct name.",
                    }, new Edit(token.Span, name + "2", Trust: Trust.Placeholder));
            }
        }
        var declared = new Dictionary<string, DeclaredInterface>(StringComparer.Ordinal);
        foreach (var (name, syntax) in interfaces) {
            if (stages.Run("check", () => Taken.Declared(syntax, errors)) is { } i) {
                declared.Add(name, i);
            }
        }
        most = Math.Max(Kept, 2 * modules.Count);
        ours = sources.All(s => s.Standard);
        var products = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
        var faces = modules.Keys.ToDictionary(n => n, _ => (ModuleInterface?)null, StringComparer.Ordinal);
        var rebuilt = new List<string>();
        var changes = new List<Change>();
        // Others call a module that implements an interface by that, which its name says to the checker here.
        string[] names = [.. modules.Select(m => m.Value.Has("implements") && m.Value.Name(3) is { } face ? $"{m.Key} implements {face}" : m.Key), .. interfaces.Keys, .. Programs.StandardNames.Where(n => !modules.ContainsKey(n))];
        foreach (var name in Order(modules, errors, flawed)) {
            if (errors.Full) {
                break;
            }
            var d = new Diagnostics();
            string[] failed = [.. modules.Keys.Where(m => faces[m] is null), .. interfaces.Keys.Where(k => !declared.ContainsKey(k))];
            var brokenHere = unparsed.Contains(modules[name].Tree.Source) || flawed.Contains(name);
            // Skip building modules whose imports failed, but still type-check them for independent errors.
            var unbuilt = brokenHere || Imports.Of(modules[name]).Any(i => !products.ContainsKey(i.Name) && !declared.ContainsKey(i.Name));
            if (Module(modules[name], name, worlds, products, faces, declared, d, words, stages, checking, brokenHere, unbuilt, rebuilt, changes, beside, failed, names) is { } p) {
                products.Add(name, p);
                faces[name] = p.Interface;
            }
            if (flawed.Contains(name)) {
                faces[name] = null;
            }
            errors.AddRange(d.All);
        }
        if (untaken.Count > 0) {
            string[] all = [.. untaken.Distinct()];
            untaken.Clear();
            throw Taken.Lacking(string.Join('\n', all));
        }
        // A module without code stops those that import it. The build says so where it does all in order, so it begins again that way.
        if (products.Values.Where(p => !Generates(p)).ToList() is { Count: > 0 } codeless) {
            kept.Clear();
            foreach (var p in codeless) {
                built.Remove(p.TextKey);
                latest.Remove(p.Name);
            }
            return Compile(sources, compose, stages, checking, false);
        }
        rebuilt.AddRange(changes.Where(c => c.Differs).Select(c => c.Now.Name).Distinct());
        foreach (var (key, made) in kept) {
            shelf?.Keep(Uncoded ? Bare : "module", key, () => Records.Of(made));
            shelf?.Keep("reach", key, () => made.Reached!.To(new ByteWriter()).ToArray());
            if (!Uncoded) shelf?.Keep("marks", Records.MarksOf(made), () => Records.Marks(made.Pir!));
        }
        kept.Clear();
        foreach (var (name, i) in declared) {
            faces.TryAdd(name, i.Face);
        }
        stages.Run("words", () => {
            // Each file is checked by itself against interfaces that change no more. A caller that is told of each reference is told in order.
            if (CheckedTree is null) Parallel.ForEach(trees, tree => Comments(tree));
            foreach (var tree in trees) {
                words.AddRange(Comments(tree));
            }
            foreach (var p in products.Values) {
                words.AddRange(p.Aside);
            }
            return 0;
        });
        if (errors.Any) words = words.Without(Compiler.Words.Unstarted);
        (errors, words) = Tried(errors, words);
        var planned = new List<WorldProduct>();
        // A world can read what another one exports, so all of them are checked before any is composed.
        var around = new Surroundings(faces, worlds.Values);
        var read = new List<(string Name, Declared World)>();
        foreach (var (name, syntax) in worlds) {
            if (errors.Full) {
                break;
            }
            var d = new Diagnostics();
            read.Add((name, stages.Run("check", () => around.Check(syntax, d))));
            errors.AddRange(d.All);
        }
        if (compose && !errors.Any) {
            foreach (var (name, world) in read) {
                var d = new Diagnostics();
                // Specialize each instance with its world-supplied numeric parameters.
                var made = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
                foreach (var i in world.Instances) {
                    try {
                        made.Add(i.Key, Given(i, products[i.Module]));
                    } catch (Refusal no) {
                        d.Add(no.Code, i.Syntax.Tree.Source, i.Span, no.Text);
                    }
                }
                if (!d.Any && stages.Run("link", () => world.Compose(name, products, made, running.GetValueOrDefault(name), Cuts, d)) is { } plan) planned.Add(plan);
                errors.AddRange(d.All);
            }
        }
        foreach (var (_, world) in read) world.Read.Dispose();

        // Checks the comments of a tree, or says again what was found while the modules that its links name were the same.
        IReadOnlyList<Diagnostic> Comments(Tree tree) {
            var mention = CheckedTree?.Invoke(tree, faces);
            if (mention is null && parsed[tree.Source].Comments is { } known && known.Asked.All(a => Named(a.Key) == a.Value)) return known.Said;
            var (told, asked) = (new Diagnostics(), new Dictionary<string, Syntax?>(StringComparer.Ordinal));
            Words.Check(tree, name => asked.TryGetValue(name, out var it) ? it : asked[name] = Named(name), names, told, mention);
            parsed[tree.Source].Comments = (asked, told.All);
            return told.All;
        }
        Syntax? Named(string name) => modules.TryGetValue(name, out var it) || interfaces.TryGetValue(name, out it) ? it : beyond.GetOrAdd(name, Unread);
        Syntax? Unread(string name) {
            if (Beyond(name) is not { } source) return null;
            var top = Parse(source).Tree.Root.Nodes.Find(n => n.Kind is SyntaxKind.Module or SyntaxKind.Interface && n.Name(1) == name);
            return top.Tree is null ? null : top;
        }

        // Calls an edit a fix, or shows it after a syntax error, only if the edited source brings no new message.
        (Diagnostics, Diagnostics) Tried(Diagnostics errors, Diagnostics words) {
            static bool Claims(Diagnostic d) => !d.Remark && d.Fix.Count > 0 && (d.Trust == Trust.Fix || d.Trust == Trust.Suggestion && d.Code is "S001" or "S002") && d.Code[0] != 'D';
            var claims = errors.All.Concat(words.All).Where(Claims).ToList();
            var untried = errors.All.Concat(words.All).Where(d => d.Message.Untried is not null).Take(MostTried).ToList();
            if (claims.Count == 0 && untried.Count == 0) {
                return (errors, words);
            }
            var passed = untried.Where(d => Left(d.Source, [d with { Fix = d.Message.Untried!.Value.Edits }], d) == Trust.Fix).ToHashSet<Diagnostic>(ReferenceEqualityComparer.Instance);
            var trusted = new Dictionary<Diagnostic, Trust>(ReferenceEqualityComparer.Instance);
            foreach (var same in claims.GroupBy(d => d.Source)) {
                var all = same.ToList();
                if (all.Count > 1 && Left(same.Key, all) == Trust.Fix) {
                    continue;
                }
                // Further fixes are tried in the next round of `--fix`.
                for (var i = 0; i < all.Count; i++) {
                    // A refused fix may still show the intent. A refused suggestion shows nothing.
                    var trust = i < MostTried ? Left(same.Key, [all[i]]) : all[i].Trust == Trust.Fix ? Trust.Suggestion : Trust.Fix;
                    if (trust < Trust.Fix) {
                        trusted.Add(all[i], all[i].Trust == Trust.Suggestion ? Trust.Placeholder : trust);
                    }
                }
            }
            return (Told(errors), Told(words));

            Diagnostics Told(Diagnostics of) {
                var told = new Diagnostics();
                told.AddRange([.. of.All.Select(d => trusted.TryGetValue(d, out var trust) ? d with { Fix = [.. d.Fix.Select(e => e with { Trust = trust })] }
                    : passed.Contains(d) && d.Message.Untried is { } better ? d with { Message = d.Message with { Note = $"{d.Message.Note} {better.Note}", Help = better.Help }, Fix = better.Edits } : d)]);
                return told;
            }

            // What the edits may claim: a new syntax error leaves a placeholder, any other new message a suggestion. So does `refused` if it stays.
            Trust Left(Source source, List<Diagnostic> fixes, Diagnostic? refused = null) {
                var now = source.WithText(Diagnostics.Apply(source, fixes.Select(d => d with { Fix = [.. d.Fix.Select(e => e with { Trust = Trust.Fix })] }), false));
                var (d, beside, unused) = (new Diagnostics(), new Diagnostics(), new Stages());
                var tree = Front.Parse(now, d);
                if (New(d)) {
                    return Trust.Placeholder;
                }
                var broken = d.Any;
                var known = new Dictionary<string, ModuleInterface?>(faces, StringComparer.Ordinal);
                string[] failed = [.. modules.Keys.Where(m => known[m] is null), .. interfaces.Keys.Where(k => !declared.ContainsKey(k))];
                foreach (var n in tree.Root.Nodes) {
                    if (n.Kind == SyntaxKind.Interface) {
                        _ = Taken.Declared(n, d);
                    } else if (n.Kind is SyntaxKind.World or SyntaxKind.Node) {
                        new Surroundings(known, worlds.Values).Check(n, d).Read.Dispose();
                    } else if (n.Kind == SyntaxKind.Module && n.Token(TokenKind.Name, 1) is { } named) {
                        Module(n, n.TextOf(named), worlds, products, known, declared, d, beside, unused, true, broken, true, [], [], false, failed, names);
                    }
                }
                return New(d) || New(beside) || refused is not null && d.All.Concat(beside.All).Any(x => x.Code == refused.Code && x.Span.Start == refused.Span.Start) ? Trust.Suggestion : Trust.Fix;
            }

            bool New(Diagnostics found) => found.All.Any(f => !f.Remark && !errors.All.Concat(words.All).Any(d => d.Code == f.Code && d.Problem == f.Problem));
        }

        static Diagnostic[] Placed(Diagnostics d) => [.. d.All.OrderBy(e => e.Source.Path, StringComparer.Ordinal).ThenBy(e => e.Span.Start)];
        var said = Diagnostic.Once(Placed(errors).Concat(Placed(words))).ToLookup(d => errors.All.Contains(d with { Also = [] }));
        return new Compiled([.. said[true]], products, planned, rebuilt, stages) { Interfaces = declared, Words = [.. said[false].Where(d => !d.Remark)], Remarks = [.. said[false].Where(d => d.Remark), .. products.Values.Select(p => p.Remark).OfType<Diagnostic>()] };
    }

    /// <summary>The kind of the products in the build cache that have no code.</summary>
    const string Bare = "bare module";

    // What this build made, under the keys that a later process finds it by.
    readonly List<(Digest Key, ModuleProduct Made)> kept = [];

    /// <summary>A product of a build, and the last one of its module before it.</summary>
    readonly record struct Change(ModuleProduct Now, ModuleProduct? Before) {
        public bool Differs => Before is null || !Now.Bytes.Keys.ToHashSet().SetEquals(Before.Bytes.Keys);
    }

    /// <summary>Waits for the code of a product. False if it was refused.</summary>
    static bool Generates(ModuleProduct p) {
        try {
            _ = p.Made;
            return true;
        } catch (Refusal) {
            return false;
        }
    }

    /// <summary>Per-module specialization factories cached from the latest compile.</summary>
    readonly Dictionary<string, Func<ModuleProduct, Seq<Seq<UInt128>>, string, ModuleProduct>> versions = new(StringComparer.Ordinal);

    /// <summary>Returns the compiled product specialized for <paramref name="i"/>'s numeric parameters, reusing <paramref name="p"/> when unchanged.</summary>
    ModuleProduct Given(Instance i, ModuleProduct p) {
        var numbers = i.Numbers.Zip(p.Interface.Numbers, (given, number) => given ?? number.Values).ToArray();
        return numbers.SequenceEqual(p.Interface.Numbers.Select(n => n.Values)) ? p : versions[p.Name](p, numbers, i.Key);
    }

    /// <summary>Returns deduplicated module specializations whose effective world-supplied numbers differ from declared defaults.</summary>
    internal IReadOnlyList<(string World, string Instance, ModuleProduct Product, Seq<Seq<UInt128>> Numbers)> WorldVersions(Compiled made, IReadOnlyList<Source> sources) {
        var worldNodes = new List<(string Name, Syntax Syntax)>();
        foreach (var s in sources) {
            if (!parsed.TryGetValue(s, out var known)) continue;
            foreach (var n in known.Tree.Root.Nodes.Where(n => n.Kind is SyntaxKind.World or SyntaxKind.Node)) {
                if (n.Token(TokenKind.Name, 1) is { } tok) worldNodes.Add((n.TextOf(tok), n));
            }
        }
        if (worldNodes.Count == 0) return [];
        var faces = made.Modules.ToDictionary(p => p.Key, p => (ModuleInterface?)p.Value.Interface, StringComparer.Ordinal);
        foreach (var (name, i) in made.Interfaces) faces.TryAdd(name, i.Face);
        var around = new Surroundings(faces, worldNodes.Select(w => w.Syntax));
        var seen = new HashSet<(string Module, string Given)>();
        var list = new List<(string World, string Instance, ModuleProduct Product, Seq<Seq<UInt128>> Numbers)>();
        foreach (var (worldName, syntax) in worldNodes) {
            var d = new Diagnostics();
            var read = around.Check(syntax, d);
            try {
                if (d.Any) continue;
                foreach (var inst in read.Instances) {
                    if (!made.Modules.TryGetValue(inst.Module, out var baseProduct) || baseProduct.Interface.Numbers.Count == 0) continue;
                    var numbers = inst.Numbers.Zip(baseProduct.Interface.Numbers, (given, number) => given ?? number.Values).ToArray();
                    if (numbers.SequenceEqual(baseProduct.Interface.Numbers.Select(n => n.Values))) continue;
                    var givenKey = string.Join(' ', numbers.Select(n => string.Join(',', n)));
                    if (!seen.Add((inst.Module, givenKey))) continue;
                    list.Add((worldName, inst.Key, Given(inst, baseProduct), numbers));
                }
            } finally {
                read.Read.Dispose();
            }
        }
        return list;
    }

    static Parsed Parse(Source s) {
        var d = new Diagnostics();
        return new(Front.Parse(s, d), d.All);
    }

    /// <summary>Returns modules in topological dependency order and reports import cycles.</summary>
    static List<string> Order(Dictionary<string, Syntax> modules, Diagnostics errors, HashSet<string> flawed) {
        var order = new List<string>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Visit(string name) {
            state[name] = 1;
            foreach (var (import, span) in Imports.Of(modules[name])) {
                if (!modules.ContainsKey(import)) {
                    continue;  // the checker says so
                }
                if (state.GetValueOrDefault(import) == 1) {
                    var node = modules[name].Nodes.First(n => n.Kind is SyntaxKind.Import or SyntaxKind.Input && n.Span.Start <= span.Start && span.End <= n.Span.End);
                    errors.Add("N013", modules[name].Tree.Source, span, name == import
                        ? new($"Module `{name}` cannot import itself") { Help = "Remove the self-import; local declarations are already in scope." }
                        : new($"Import of `{import}` by `{name}` closes a cycle") { Help = "Remove one dependency or move shared declarations into a third module." }, new Edit(node.Span, "", Trust: Trust.Placeholder));
                    flawed.Add(name);
                    flawed.Add(import);
                } else if (state.GetValueOrDefault(import) == 0) {
                    Visit(import);
                }
            }
            state[name] = 2;
            order.Add(name);
        }
        // What `==` and `hash` call is there for every module.
        foreach (var name in modules.Keys.Order(StringComparer.Ordinal).OrderBy(n => n == Imports.Views ? 0 : n == Hashing.In ? 1 : 2)) {
            if (state.GetValueOrDefault(name) == 0) {
                Visit(name);
            }
        }
        return order;
    }

    ModuleProduct? Module(Syntax syntax, string name, Dictionary<string, Syntax> worlds, Dictionary<string, ModuleProduct> products, Dictionary<string, ModuleInterface?> faces, Dictionary<string, DeclaredInterface> declared, Diagnostics d, Diagnostics words, Stages stages, bool checking, bool brokenHere, bool unbuilt, List<string> rebuilt, List<Change> changes, bool beside, IReadOnlyCollection<string> failed, IReadOnlyCollection<string> names) {
        var source = syntax.Tree.Source;
        // Imports target either a module or a declared interface (shared across all implementations).
        var imports = Imports.Of(syntax).Where(i => faces.GetValueOrDefault(i.Name) is not null || declared.ContainsKey(i.Name)).Select(i => i.Name).Distinct()
            .ToDictionary(i => i, i => declared.TryGetValue(i, out var face) ? face.Face : faces[i]!, StringComparer.Ordinal);
        var from = new List<(string, Digest)>();
        var implemented = syntax.Has("implements") && syntax.Token(TokenKind.Name, 3) is { } it && declared.TryGetValue(syntax.TextOf(it), out var di) ? di : null;
        if (implemented is not null) {
            // Record platform status because implementing a platform interface grants OS access.
            from.Add(((implemented.Platform ? "implements platform " : "implements ") + implemented.Name, implemented.Face.Hash));
        }
        // Follow transitive dependencies because images and shaders can include imported bodies.
        var below = ModuleProduct.Reach(Imports.Of(syntax).Select(i => i.Name).Append(Imports.Views).Append(Hashing.In), products.GetValueOrDefault).ToDictionary(p => p.Name, StringComparer.Ordinal);
        if (below.ContainsKey(Imports.Places) && faces.GetValueOrDefault(Imports.Places) is { } places) imports.TryAdd(Imports.Places, places);
        var migrate = syntax.Child(SyntaxKind.Migrate);
        var text = Builder.Source(syntax, name);
        var (previous, two, done) = migrate is { } own ? Previous(name, worlds, Builder.Tokens(own)) : default;
        if (two) {
            var node = migrate!.Value;
            d.Add("F005", source, node.Span, new($"Running worlds have conflicting layouts for `{name}`") { Note = "A `migrate` block can read only one predecessor layout at a time.", Help = "Upgrade all affected worlds to the same layout before running this migration." }, new Edit(node.Span, "", Trust: Trust.Placeholder));
            return null;
        }
        // Key migrating modules by the predecessor layout they convert from.
        if (previous is not null) {
            from.Add(("old", previous.Hash));
        }
        var settled = done || migrate is not null && previous is null && !checking;
        if (settled) {
            from.Add(("migrated", Digest.Zero));
        }
        versions[name] = Version;
        // Of an interface that it imports the module knows all that is declared there.
        var asked = Imports.Of(syntax).Where(i => declared.ContainsKey(i.Name)).Select(i => i.Name).Distinct().Select(i => ($"interface {i}", declared[i].Face.Hash));
        var key = Builder.Key(default, text, [.. from, .. asked, .. below.Values.Select(p => ($"all of {p.Name}", p.TextKey))]);
        if (!unbuilt && built.TryGetValue(key, out var stands) && stands.Source == source) {
            changes.Add(new(stands, latest.GetValueOrDefault(name) ?? stands));
            return Used(stands);
        }
        // It checks no module whose text has a mistake, and none that implements an interface with one.
        if (brokenHere || syntax.Has("implements") && syntax.Token(TokenKind.Name, 3) is { } face && failed.Contains(syntax.TextOf(face)) && !faces.ContainsKey(syntax.TextOf(face))) return null;
        // What an import with mistakes would show is missing here, so that this module has no code, and only its own mistakes are told.
        var cut = Imports.Of(syntax).Any(i => failed.Contains(i.Name));
        ModuleProduct[] seen = [.. products.Values];
        Taken Handed(string stage, bool tests) => stages.Run(stage, () => Taken.Of(source, name, seen, declared.Values, tests, before: previous, settled: settled, known: names));
        var blocks = syntax.All(SyntaxKind.Example).ToArray();
        var written = Written(key);
        if (!unbuilt && Found(written) is { } found && (blocks.Length == 0 || source.Standard && !ours || shelf!.Take("right", written) is not null) && shelf!.Take("reach", written) is { } reach) {
            var (once, tried) = (Builder.Once(() => Handed("check", false)), Builder.Once(() => blocks.Length > 0 ? Handed("examples", true) : null));
            var r = Records.Reader(reach);
            found = found with {
                TextKey = key, Migrated = migrate is { } was ? Builder.Tokens(was) : null, Reached = Reach.From(ref r),
                TestsCached = (ours || !source.Standard) && blocks.Any(s => !Usuals.IsWorkload(s)),
                LateInternals = Builder.Once(() => tried()?.Internals ?? once().Internals), LateNames = () => tried() is { Names.Count: > 0 } all ? all.Names : once().Names,
                LateExplained = () => Taken.Explained(source, name, seen, declared.Values, before: previous),
                LateInside = Builder.Once(() => Inside.Of(syntax, once().Pir!, once().Face!, (tried()?.Internals ?? once().Internals)!)),
            };
            found = found with { Remark = Idle(found) };
            changes.Add(new(found, latest.GetValueOrDefault(name) ?? found));
            return Used(found);
        }
        var made = Handed("check", false);
        d.AddRange(made.Said);
        words.AddRange(made.Remarks);
        // Without a message for the author the reason stands for one.
        if (!d.Any && !cut) untaken.AddRange(made.Stops);
        var tests = blocks.Length > 0 && (d.Any || made.Pir is not null) ? Handed("examples", true) : null;
        // Some remarks are of what only the tests have.
        words.AddRange((tests?.Remarks ?? []).Where(e => !made.Remarks.Any(m => m.Code == e.Code && m.Span == e.Span)).ToArray());
        Diagnostic[] aside = [.. (tests?.Said ?? []).Where(e => blocks.Any(x => x.Span.Start <= e.Span.Start && e.Span.End <= x.Span.End))];
        if (cut || d.Any || made.Pir is not { } pir) {
            words.AddRange(aside);
            return null;
        }
        if (aside.Length == 0 && tests is { Stops.Count: > 0 }) untaken.AddRange(tests.Stops);
        try {
            var product = Built(made, pir, latest.GetValueOrDefault(name), null) with {
                Source = source, TextKey = key, BuildKey = key, Internals = tests?.Internals ?? made.Internals, Aside = aside, Migrated = migrate is { } was ? Builder.Tokens(was) : null,
                LateNames = () => tests is null || tests.Names.Count == 0 ? made.Names : tests.Names,
                LateExplained = () => Taken.Explained(source, name, [.. seen], declared.Values, before: previous),
                Tests = tests?.Pir is { } code ? Tests.Of(code, syntax) : null, Inside = Inside.Of(syntax, pir, made.Face!, (tests?.Internals ?? made.Internals)!),
            };
            product = product with { Remark = Idle(product), Reached = Reach.Of(name, syntax, tests?.Pir ?? pir, (tests ?? made).Names, product.Inside, (tests ?? made).Starts) };
            changes.Add(new(product, latest.GetValueOrDefault(name)));
            // What a build has to say again is worked out again.
            if (shelf is not null && aside.Length == 0 && made.Remarks.Count == 0 && tests is not { Remarks.Count: > 0 }) {
                kept.Add((written, product));
                if (blocks.Length > 0) product = product with { Held = () => shelf.Keep("right", written, () => [1]) };
            }
            return Used(product);
        } catch (Refusal r) when (r.Code != Taken.Code) {
            d.Add(r.Code, source, syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, r.Text);
            return null;
        }

        // The key of a product in the build cache. Its places are those of the source as it stands.
        Digest Written(Digest key) => Digest.Of(new ByteWriter().D(key).Text(source.Path).Text(source.Text).ToArray());

        // Finds a product in the build cache.
        ModuleProduct? Found(Digest written) {
            if (shelf is null || (shelf.Take("module", written) ?? (Uncoded ? shelf.Take(Bare, written) : null)) is not { } bytes || Records.Product(bytes) is not { } p) return null;
            p = p with { Source = source, Syntax = syntax };
            if (X64.Emitter.Keeps.Value) {
                // Who asks for the notes of the back end asks for the statements too.
                if (shelf.Take("marks", Records.MarksOf(p)) is not { } marks) return null;
                var bare = p;
                p = p with { LatePir = Builder.Once(() => Records.Marked(bare.Pir!, marks) ?? throw new InvalidOperationException($"the build cache has marks for other code of `{name}`")) };
            }
            return Builder.Coded(p, below, stages, shelf, FunctionPieces);
        }

        // Builds what the checker made, with the numbers that a world gives or with the module's own.
        ModuleProduct Built(Taken made, Module pir, ModuleProduct? before, Seq<Seq<UInt128>>? numbers) {
            var face = made.Face!;
            // Scripts and passes need a tick where the source has none.
            var ticks = pir.Functions.Any(f => f.Name == "tick");
            return Builder.Build(new Checked(name, syntax, pir, () => face, made.State,
                // The interface that a module implements has the names in the same order.
                [.. implemented is not null && ticks ? ["tick"] : Array.Empty<string>(), .. face.Exports.Select(e => e.Name)],
                [.. face.Askable.Select(e => e.Name)], ticks, syntax.Child(SyntaxKind.Begin) is not null, pir.Functions.Any(f => f.Name == "migrate"),
                [.. Imports.Of(syntax).Select(i => i.Name).Concat(pir.Externals.Where(e => e.Convention == Convention.Puck).Select(e => e.Library)).Distinct()],
                face.Generics.FirstOrDefault() is { } several ? (several.Name, "generic function")
                    : face.Exports.FirstOrDefault(e => e.Parameters.Any(t => t is Ty.Behaviour || t.IsOpen)) is { } open ? (open.Name, open.Parameters.Any(t => t is Ty.Behaviour) ? "a function that takes behaviour," : "a function that leaves a type open,") : null,
                () => made.Passes),
                Face, stages, implemented, below, before, shelf, given: numbers, pieces: FunctionPieces, beside: beside, coded: !Uncoded) with { Syntax = syntax };
        }

        // Makes the product of a module with the numbers supplied by a world instance.
        ModuleProduct Version(ModuleProduct p, Seq<Seq<UInt128>> numbers, string instance) {
            var vkey = Builder.Key(default, p.BuildKey, [("given", Bodies.Hash(string.Join(' ', numbers.Select(n => string.Join(',', n)))))]);
            if (built.Remove(vkey, out var cached)) {
                built.Add(vkey, cached);
                return cached;
            }
            ModuleProduct[] seen = [.. products.Values];
            var written = Written(vkey);
            if (Found(written) is { } found && shelf!.Take("reach", written) is not null) {
                var once = Builder.Once(() => Handed(false) is var bound && bound.Said.Count > 0 && bound.Stops.Count == 0 ? (Of: Handed(true), Unfolded: true) : (Of: bound, Unfolded: false));
                found = found with {
                    TextKey = vkey, Given = numbers, Migrated = p.Migrated, LateInternals = () => once().Of.Internals, LateNames = () => once().Of.Names,
                    LateExplained = () => Taken.Explained(source, name, seen, declared.Values, numbers, once().Unfolded, previous),
                    LateInside = Builder.Once(() => Inside.Of(syntax, once().Of.Pir!, once().Of.Face!, once().Of.Internals!)),
                };
                built.Add(vkey, found);
                return found;
            }
            Taken Handed(bool unfolded) => stages.Run("check", () => Taken.Of(source, name, seen, declared.Values, tests: false, given: numbers, unfolded: unfolded, before: previous, settled: settled));
            var made = Handed(false);
            var unfolded = made.Said.Count > 0 && made.Stops.Count == 0;
            if (unfolded) made = Handed(true);
            if (made.Stops.Count > 0) {
                throw Taken.Lacking($"in `{name}` with the numbers that the world gives `{instance}`:\n{string.Join('\n', made.Stops)}");
            }
            if (made.Pir is not { } pir) {
                throw made.Said.Count > 0 ? new Refusal(made.Said[0].Code, made.Said[0].Problem)
                    : Taken.Lacking($"in `{name}` with the numbers that the world gives `{instance}`");
            }
            var product = Built(made, pir, p, numbers) with {
                Source = source, TextKey = vkey, BuildKey = vkey, Migrated = p.Migrated, Internals = made.Internals,
                LateNames = () => made.Names, LateExplained = () => Taken.Explained(source, name, seen, declared.Values, numbers, unfolded, previous),
                Inside = Inside.Of(syntax, pir, made.Face!, made.Internals!),
            };
            if (instance != name || !rebuilt.Contains(name)) rebuilt.Add(instance == name ? name : $"{name} of {instance}");
            if (shelf is not null) {
                shelf.Keep(Uncoded ? Bare : "module", written, () => Records.Of(product));
                shelf.Keep("reach", written, () => [1]);
                if (!Uncoded) shelf.Keep("marks", Records.MarksOf(product), () => Records.Marks(product.Pir!));
            }
            built.Add(vkey, product);
            return product;
        }

        // Finds the interface of any module or declared interface that has been checked.
        ModuleInterface? Face(string of) => declared.TryGetValue(of, out var face) ? face.Face : faces.GetValueOrDefault(of);

        // Refresh LRU order and evict the oldest entries above cache capacity.
        ModuleProduct Used(ModuleProduct p) {
            built.Remove(p.TextKey);
            built.Add(p.TextKey, p);
            latest[name] = p;
            while (built.Count > most) {
                built.RemoveAt(0);
            }
            return p;
        }

        // Explain why an authored `migrate` block did not run.
        Diagnostic? Idle(ModuleProduct p) => migrate is not { } m || p.Migrates || checking && !done && previous is null ? null : new Diagnostic("F004", source, m.Span,
            done ? new("`migrate` block is already accounted for") { Note = "Each matching layout has a completion marker, even if an instance started with that layout.", Help = "Keep it while older saves still need it; otherwise remove it." }
            : previous is null ? new($"`migrate` block has no predecessor state for `{name}`") { Note = "No running plan holds earlier state for this module, so it starts from defaults.", Help = "Keep it while older saves still need migration; otherwise remove it." }
            : new("`migrate` block does not run because the layout is unchanged") { Note = "Running state already has this layout, so old values cannot be distinguished from new ones.", Help = "Use `from` if a field changed names. Keep the migration while older saves still need it." },
            [new Edit(m.Span, "", Trust: Trust.Placeholder)]) { Remark = true };

    }

    /// <summary>Matches instances by current and earlier keys to find a predecessor layout and detect conflicts or completed migrations.</summary>
    (LayoutDescriptor? Layout, bool Two, bool Done) Previous(string module, Dictionary<string, Syntax> worlds, string migrate) {
        var found = new List<(LayoutDescriptor Layout, bool Done)>();
        foreach (var (name, world) in worlds) {
            if (!running.TryGetValue(name, out var old)) {
                continue;
            }
            foreach (var i in Instance.Of(world).Where(i => i.Module == module)) {
                var keys = i.Was.Prepend(i.Key).ToList();
                if (old.Plan.Blocks.FirstOrDefault(b => keys.Contains(b.Key)) is { } block) {
                    found.Add((old.Layout(block.Layout), old.Plan.Migrations.Any(m => m.From == MigrationEntry.Done(block.Key, migrate).From)));
                }
            }
        }
        // Treat a layout with any completion marker for this migration as settled, including instances created later.
        var open = found.Where(f => !found.Any(d => d.Done && d.Layout.Hash == f.Layout.Hash)).Select(f => f.Layout).FirstOrDefault();
        return (open, open is not null && found.Any(f => f.Layout.Hash != open.Hash), open is null && found.Count > 0);
    }
}
