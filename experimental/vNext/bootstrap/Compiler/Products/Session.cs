using Puck.Formats;

namespace Puck.Compiler;

/// <summary>What one compile gave: every module that built, every world that composed, what was rebuilt, and why not.</summary>
public sealed record Compiled(IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyDictionary<string, ModuleProduct> Modules, IReadOnlyList<WorldProduct> Worlds, IReadOnlyList<string> Rebuilt, Stages Stages) {
    public bool Succeeded => Diagnostics.Count == 0;

    /// <summary>What is wrong with the sources' documentation and examples. It hinders no product, so a running world takes a save that has it.</summary>
    public required IReadOnlyList<Diagnostic> Words { get; init; }
    public IReadOnlyList<Diagnostic> All => [.. Diagnostics, .. Words];

    /// <summary>What is wrong nowhere: a migrate whose work is done, or a comment for others where nobody else sees it. It is said, and stops nothing.</summary>
    public required IReadOnlyList<Diagnostic> Remarks { get; init; }
    public IReadOnlyList<Diagnostic> Said => [.. All, .. Remarks];

    /// <summary>Every product's bytes by hash.</summary>
    public IEnumerable<KeyValuePair<Digest, byte[]>> Products => Modules.Values.SelectMany(m => m.Bytes).Concat(Worlds.SelectMany(w => w.Bytes)).DistinctBy(p => p.Key);

    /// <summary>Link the examples to the pure functions they call, without a plan or host.</summary>
    public Pir.Module ExampleCode(ModuleSymbol examples, out string[] roots) {
        var pir = Lowering.Lower(examples);
        roots = [.. pir.Functions.Select(f => f.Name).Where(n => n.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal))];
        return Linked(pir, roots);
    }

    internal Pir.Module Linked(Pir.Module pir, IReadOnlyList<string> roots) => Bodies.Linked(pir, roots, name => Modules.GetValueOrDefault(name)?.Pir);
}

/// <summary>
/// A compile session: the one path the command line, <c>serve</c> and the laws all take. It keeps each module's products
/// by the key of its text, so a compile checks the modules whose text changed, or the answer to something that they ask of others, and of what is
/// made from functions it makes again what has one that changed. It keeps the plans that run, which the next ones migrate from. With a
/// <paramref name="shelf"/> it begins with what other sessions made, and leaves there what it makes.
/// </summary>
public sealed class Session(Shelf? shelf = null) {
    /// <summary>For a law: into how many pieces a formula's name is cut. With one, ranges are those that spec/lang.md §5 promises.</summary>
    public int? Pieces { get; init; }

    /// <summary>
    /// How many modules' products a session holds, or twice what its sources have when that is more: a resident one meets a
    /// new build key with every save.
    /// </summary>
    const int MostBuilt = 64;
    int most = MostBuilt;

    /// <summary>The products by the key of their text, those used last at the end.</summary>
    readonly OrderedDictionary<Digest, ModuleProduct> built = [];
    /// <summary>What each module was last: of it the next one takes what did not change.</summary>
    readonly Dictionary<string, ModuleProduct> latest = new(StringComparer.Ordinal);
    readonly Dictionary<Source, (Tree Tree, IReadOnlyList<Diagnostic> Errors)> parsed = [];
    readonly Dictionary<string, WorldProduct> running = new(StringComparer.Ordinal);
    /// <summary>Whether the sources are the standard modules alone, whose examples are tried only then.</summary>
    bool ours;

    /// <summary>The plans the next compile's worlds may be switched from: what the last accepted one gave.</summary>
    public IReadOnlyDictionary<string, WorldProduct> Running => running;
    public void Accept(WorldProduct world) => running[world.World] = world;

    /// <summary>Whether a world's switch cuts what is smaller now and says so, as where authors play their own. A release refuses such a plan.</summary>
    public bool Cuts { get; init; }

    /// <summary>Check a draft without requiring a previous layout for an authored migrate.</summary>
    public Compiled Check(IReadOnlyList<Source> sources) => Compile(sources, false, null, true);

    /// <summary>Compiles the sources; <paramref name="compose"/> also plans their worlds. Nothing is accepted yet.</summary>
    public Compiled Compile(IReadOnlyList<Source> sources, bool compose, Stages? stages = null) => Compile(sources, compose, stages, false);

    /// <summary>
    /// The sources with each old form of the language written as it is now (<c>puckc convert</c>), and what is wrong with them after that. Only what the
    /// checker knows is written: an argument's name where it found the function. All of it at once, so a source is read and checked twice, whatever its size.
    /// </summary>
    public static (IReadOnlyList<Source> Sources, IReadOnlyList<Diagnostic> Left) Convert(IReadOnlyList<Source> sources) {
        var rewritten = new Dictionary<(Source Source, Span Of, string Code), Edit[]>();
        new Session { rewritten = rewritten }.Check(sources);
        var edits = rewritten.SelectMany(r => r.Value.Select(e => (r.Key.Source, r.Key.Of, Edit: e))).ToLookup(r => r.Source);
        var now = sources.Select(s => edits[s].Any() ? new Source(s.Path, Rewrite(s.Text, edits[s].Select(e => (e.Of, e.Edit)))) : s).ToList();
        return (now, new Session().Check(now).All);
    }

    /// <summary>
    /// A text with every edit made. Where several stand at one place, what ends there closes before anything opens, and of two parts that begin or end
    /// together the larger is outside: <c>f(a + b ^ c)</c> becomes <c>f(x = (a + b) ^ c)</c>.
    /// </summary>
    static string Rewrite(string text, IEnumerable<(Span Of, Edit Edit)> edits) {
        var (made, at) = (new System.Text.StringBuilder(), 0);
        foreach (var (_, e) in edits.OrderBy(e => e.Edit.Span.Start).ThenBy(e => e.Edit.Span.Start == e.Of.Start).ThenBy(e => e.Edit.Span.Start == e.Of.Start ? -e.Of.Length : e.Of.Length)) {
            made.Append(text, at, e.Span.Start - at).Append(e.Text);
            at = e.Span.End;
        }
        return made.Append(text, at, text.Length - at).ToString();
    }

    Dictionary<(Source, Span, string), Edit[]>? rewritten;

    Compiled Compile(IReadOnlyList<Source> sources, bool compose, Stages? stages, bool checking) {
        Formula.Asked.Value = Pieces;
        stages ??= new Stages();
        var errors = new Diagnostics();
        var words = new Diagnostics { Rewritten = rewritten };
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
        foreach (var s in sources.OrderBy(s => !s.Standard).ThenBy(s => s.Path, StringComparer.Ordinal)) {
            if (errors.Full && rewritten is null) {
                break;
            }
            var (tree, found) = stages.Run("parse", () => Parse(s));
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
                var other = (group.TryGetValue(name, out var same) ? same : modules.TryGetValue(name, out same) ? same : interfaces[name]).Tree.Source;
                errors.Add("N002", tree.Source, token.Span, new($"`{name}` already names a {kind}") {
                    Note = other.Standard && !tree.Source.Standard ? "The standard library supplies this name." : other == tree.Source ? null : $"The other declaration is in `{other.Path}`.",
                    Help = "Choose a distinct name.",
                }, new Edit(token.Span, name + "2", Trust: Trust.Placeholder));
            }
        }
        var declared = new Dictionary<string, DeclaredInterface>(StringComparer.Ordinal);
        foreach (var (name, syntax) in interfaces) {
            if (stages.Run("check", () => InterfaceChecker.Check(syntax, errors)) is { } i) {
                declared.Add(name, i);
            }
        }
        most = Math.Max(MostBuilt, 2 * modules.Count);
        ours = sources.All(s => s.Standard);
        var products = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
        var faces = modules.Keys.ToDictionary(n => n, _ => (ModuleInterface?)null, StringComparer.Ordinal);
        var rebuilt = new List<string>();
        string[] names = [.. modules.Keys, .. interfaces.Keys, .. Programs.StandardNames.Where(n => !modules.ContainsKey(n))];
        foreach (var name in Order(modules, errors, flawed)) {
            if (errors.Full && rewritten is null) {
                break;
            }
            var d = new Diagnostics { Rewritten = rewritten };
            string[] failed = [.. modules.Keys.Where(m => faces[m] is null), .. interfaces.Keys.Where(k => !declared.ContainsKey(k))];
            var brokenHere = unparsed.Contains(modules[name].Tree.Source) || flawed.Contains(name);
            // What such a module exports is unknown here, so one that imports it is checked, for mistakes of its own, and not built.
            var unbuilt = rewritten is not null || brokenHere || Checker.ImportsOf(modules[name]).Any(i => !products.ContainsKey(i.Name) && !declared.ContainsKey(i.Name));
            if (Module(modules[name], name, worlds, products, faces, declared, d, words, stages, checking, brokenHere, unbuilt, rebuilt, failed, names) is { } p) {
                products.Add(name, p);
                faces[name] = p.Interface;
            }
            if (flawed.Contains(name)) {
                faces[name] = null;
            }
            errors.AddRange(d.All);
        }
        foreach (var (name, i) in declared) {
            faces.TryAdd(name, i.Face);
        }
        stages.Run("words", () => {
            trees.ForEach(t => Words.Check(t, faces, words));
            foreach (var p in products.Values) {
                words.AddRange(p.Aside);
            }
            return 0;
        });
        var planned = new List<WorldProduct>();
        foreach (var (name, syntax) in worlds) {
            if (errors.Full && rewritten is null) {
                break;
            }
            var d = new Diagnostics();
            var world = stages.Run("check", () => WorldChecker.Check(syntax, d, faces, worlds));
            if (compose && !errors.Any && !d.Any) {
                var old = running.TryGetValue(name, out var r) ? new[] { r } : [];
                // Each instance has its module's code, with the numbers in it that the world gives it.
                var made = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
                foreach (var i in world.Instances) {
                    try {
                        made.Add(i.Key, Given(i, products[i.Module]));
                    } catch (Refusal no) {
                        d.Add(no.Code, world.Source, i.Span, no.Text);
                    }
                }
                if (!d.Any && stages.Run("compose", () => Composer.Compose(world, products, made, old, d, Cuts)) is { } plan) {
                    planned.Add(plan);
                }
            }
            errors.AddRange(d.All);
        }
        static Diagnostic[] Placed(Diagnostics d) => [.. d.All.OrderBy(e => e.Source.Path, StringComparer.Ordinal).ThenBy(e => e.Span.Start)];
        var said = Diagnostic.Once(Placed(errors).Concat(Placed(words))).ToLookup(d => errors.All.Contains(d with { Also = [] }));
        return new Compiled([.. said[true]], products, planned, rebuilt, stages) { Words = [.. said[false].Where(d => !d.Remark)], Remarks = [.. said[false].Where(d => d.Remark), .. products.Values.Select(p => p.Remark).OfType<Diagnostic>()] };
    }

    /// <summary>How each module is made again with other numbers, as the last compile saw it.</summary>
    readonly Dictionary<string, Func<ModuleProduct, Seq<Seq<UInt128>>, string, ModuleProduct>> versions = new(StringComparer.Ordinal);

    /// <summary>The module as this instance has it: the same one for all that are given the same, also where one leaves out what another writes.</summary>
    ModuleProduct Given(InstanceSymbol i, ModuleProduct p) {
        var numbers = i.Given.Zip(p.Interface.Numbers, (given, number) => given ?? number.Values).ToArray();
        return numbers.SequenceEqual(p.Interface.Numbers.Select(n => n.Values)) ? p : versions[p.Name](p, numbers, i.Key);
    }

    (Tree, IReadOnlyList<Diagnostic>) Parse(Source s) {
        if (!parsed.TryGetValue(s, out var known)) {
            var d = new Diagnostics { Rewritten = rewritten };
            known = (Parser.Parse(s, d), d.All);
            parsed.Add(s, known);
        }
        return known;
    }

    /// <summary>Modules after the modules they import; an import that closes a cycle is refused.</summary>
    static List<string> Order(Dictionary<string, Syntax> modules, Diagnostics errors, HashSet<string> flawed) {
        var order = new List<string>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Visit(string name) {
            state[name] = 1;
            foreach (var (import, span) in Checker.ImportsOf(modules[name])) {
                if (!modules.ContainsKey(import)) {
                    continue;  // the checker says so
                }
                if (state.GetValueOrDefault(import) == 1) {
                    var node = modules[name].Nodes.First(n => n.Kind is SyntaxKind.Import or SyntaxKind.Input && n.Span.Start <= span.Start && span.End <= n.Span.End);
                    errors.Add("N013", modules[name].Tree.Source, span, name == import ? new($"Module `{name}` depends on itself") {
                        Help = "Remove the self-dependency and use local declarations directly.",
                    } : new($"Dependency from `{name}` to `{import}` closes a cycle") {
                        Help = "Break the cycle, for example by moving shared declarations into a separate module.",
                    }, new Edit(node.Span, "", Trust: Trust.Placeholder));
                    flawed.Add(name);
                    flawed.Add(import);
                } else if (state.GetValueOrDefault(import) == 0) {
                    Visit(import);
                }
            }
            state[name] = 2;
            order.Add(name);
        }
        foreach (var name in modules.Keys.Order(StringComparer.Ordinal)) {
            if (state.GetValueOrDefault(name) == 0) {
                Visit(name);
            }
        }
        return order;
    }

    ModuleProduct? Module(Syntax syntax, string name, Dictionary<string, Syntax> worlds, Dictionary<string, ModuleProduct> products, Dictionary<string, ModuleInterface?> faces, Dictionary<string, DeclaredInterface> declared, Diagnostics d, Diagnostics words, Stages stages, bool checking, bool brokenHere, bool unbuilt, List<string> rebuilt, IReadOnlyCollection<string> failed, IReadOnlyCollection<string> names) {
        var source = syntax.Tree.Source;
        // An import names a module, or a declared interface, whose hash any implementation shares.
        var imports = Checker.ImportsOf(syntax).Where(i => faces.GetValueOrDefault(i.Name) is not null || declared.ContainsKey(i.Name)).Select(i => i.Name).Distinct()
            .ToDictionary(i => i, i => declared.TryGetValue(i, out var face) ? face.Face : faces[i]!, StringComparer.Ordinal);
        var from = new List<(string, Digest)>();
        var implemented = syntax.Has("implements") && syntax.Token(TokenKind.Name, 3) is { } it && declared.TryGetValue(syntax.TextOf(it), out var di) ? di : null;
        if (implemented is not null) {
            // Only a platform implementation may reach the OS. The callable interface alone cannot tell us that.
            from.Add(((implemented.Platform ? "implements platform " : "implements ") + implemented.Name, implemented.Face.Hash));
        }
        // An image and a shader have the code of what they call, but for a module whose functions stay behind its interface.
        var below = ModuleProduct.Reach(Checker.ImportsOf(syntax).Select(i => i.Name), products.GetValueOrDefault).ToDictionary(p => p.Name, StringComparer.Ordinal);
        var platforms = declared.ToDictionary(x => x.Key, x => x.Value.Platform, StringComparer.Ordinal);
        var migrate = syntax.Child(SyntaxKind.Migrate);
        var text = Builder.Source(syntax, name);
        var (previous, two, done) = migrate is { } own ? Previous(name, worlds, Builder.Tokens(own)) : default;
        if (two) {
            var node = migrate!.Value;
            d.Add("F005", source, node.Span, $"the running worlds hold '{name}' in two layouts, and one migrate reads one; bring them to one version first", new Edit(node.Span, ""));
            return null;
        }
        // One that migrates is made for the layout that it comes from.
        if (previous is not null) {
            from.Add(("old", previous.Hash));
        }
        var settled = done || migrate is not null && previous is null && !checking;
        if (settled) {
            from.Add(("migrated", Digest.Zero));
        }
        versions[name] = Version;
        var key = Builder.Key(default, text, from);
        if (!unbuilt && built.TryGetValue(key, out var known) && Holds(known.Asked)) {
            return Standing(known);
        }
        if (!unbuilt && shelf?.Take("module", key) is { } kept && Records.Product(kept, Holds) is { } taken) {
            Changed(taken, latest.GetValueOrDefault(name) ?? taken);
            return Used(Shown(Builder.Coded(Moved(taken) with { TextKey = key }, below, stages, shelf)));
        }
        var symbol = stages.Run("check", () => Checker.Check(syntax, d, imports, previous, platforms, failed, names, settled: settled, below: below, answers: latest.GetValueOrDefault(name)?.Answers));
        if (!brokenHere && !d.Any && !(syntax.Child(SyntaxKind.Migrate) is not null && previous is null)) {  // what a migrate finds is not known without the layout before
            symbol.Silent?.Invoke();
        }
        // What imports a broken one has no product to carry its examples. Neither has convert.
        if (rewritten is not null || checking && !brokenHere && !d.Any && unbuilt) {
            Examples(words, symbol.Answers);
        }
        if (rewritten is not null) {
            faces[name] = Builder.FaceOf(symbol, implemented);
            return null;
        }
        if (d.Any || brokenHere) {
            // The mistakes of its examples are told with its own.
            var beside = new Diagnostics();
            Examples(beside, symbol.Answers);
            words.AddRange([.. beside.All.Where(e => syntax.All(SyntaxKind.Example).Any(x => x.Span.Start <= e.Span.Start && e.Span.End <= x.Span.End))]);
            // What it shows that is whole others are checked against, so their mistakes are told with its own.
            try {
                // What a block that was refused is for is not known.
                symbol.Functions.ForEach(f => f.Effect = Pir.Effect.Pure);
                faces[name] = Whole(syntax, Builder.FaceOf(symbol, implemented), d.All.Select(e => e.Span).Concat(syntax.Tree.Lost).ToList());
            } catch (Refusal) {
                // Nothing of it is.
            }
            return null;
        }
        if (unbuilt) {
            if (Checker.ImportsOf(syntax).All(i => !failed.Contains(i.Name))) {
                try {
                    var draft = Whole(syntax, Builder.FaceOf(symbol), []);
                    faces[name] = implemented is null || draft is null ? draft : InterfaceChecker.Conform(draft, implemented);
                } catch (Refusal r) {
                    d.Add(r.Code, source, syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, r.Text);
                }
            }
            return null;
        }
        if (Made(symbol, latest.GetValueOrDefault(name)) is not { } product) {
            return null;
        }
        return Used(Shown(product));

        // The module was checked for every number that may be given. To make code it is read once more with these as constants, since a formula is as short as
        // what is known of its parts. What that would refuse is none of the author's: then the code of the first check does, with the numbers in it.
        ModuleSymbol With(ModuleSymbol of, Seq<Seq<UInt128>>? numbers) {
            if (of.Numbers.Count == 0) {
                return of;
            }
            var refused = new Diagnostics();
            var known = stages.Run("check", () => Checker.Check(syntax, refused, imports, previous, platforms, failed, names, settled: settled, below: below, answers: of.Answers,
                given: numbers ?? of.Numbers.Select(n => n.Start ?? Checker.Least(n.Variable.Type)).ToArray()));
            return refused.Any ? of : known;
        }

        // Only the machine code is another, the shaders and the image.
        ModuleProduct Version(ModuleProduct p, Seq<Seq<UInt128>> numbers, string instance) {
            var key = Builder.Key(default, p.BuildKey, [("given", Bodies.Hash(string.Join(' ', numbers.Select(n => string.Join(',', n)))))]);
            if (!built.Remove(key, out var made) && shelf?.Take("module", key) is { } kept && Records.Product(kept, _ => true) is { } taken) {
                made = Builder.Coded(taken with { TextKey = key, Migrated = p.Migrated }, below, stages, shelf);
            }
            if (made is null) {
                made = Builder.Build(With(p.Symbol!, numbers), imports, stages, implemented, below, p, shelf, numbers) with { Source = source, TextKey = key, BuildKey = key, Migrated = p.Migrated };
                shelf?.Keep("module", key, () => Records.Of(made));
                if (instance != name || !rebuilt.Contains(name)) rebuilt.Add(instance == name ? name : $"{name} of {instance}");
            }
            built.Add(key, made);
            return made;
        }

        // What was checked is right while all that it asked has the answer that it had.
        bool Holds(IReadOnlyList<(string, Digest)> asked) => asked.All(q => Doors.Holds(q, imports, names, below));

        void Changed(ModuleProduct made, ModuleProduct? before) {
            if (before is null || !made.Bytes.Keys.ToHashSet().SetEquals(before.Bytes.Keys)) {
                rebuilt.Add(name);
            }
        }

        // What was made before stands wherever the functions that it was made from do.
        ModuleProduct? Made(ModuleSymbol of, ModuleProduct? before) {
            try {
                var made = Builder.Build(With(of, null), imports, stages, implemented, below, before, shelf) with { Symbol = of };
                var calls = Doors.Calls(of, imports, below);
                Changed(made, before);
                made = made with { Source = source, Asked = of.Asked, Calls = calls, Answers = of.Answers, TextKey = key, BuildKey = Builder.Key(shelf?.Compiler ?? CompilerIdentity.Own, text, from.Concat(of.Asked).Concat(calls)) };
                shelf?.Keep("module", key, () => Records.Of(made));
                return made;
            } catch (Refusal r) {
                d.Add(r.Code, source, syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, r.Text);
                return null;
            }
        }

        // Its own text stands, and so does the product unless a function below it or an interface changed.
        ModuleProduct? Standing(ModuleProduct p) {
            p = Placed(p);
            return Holds(p.Calls) ? p
                : Made(p.Symbol!, p) is { } again ? Used(Shown(again)) : null;
        }

        // The products stand, but the file around the module may have moved it: a refusal must point at today's lines. One of its examples may say what
        // name is near, which any module may change.
        ModuleProduct Placed(ModuleProduct p) => Used(p.Source != source ? Shown(Moved(p)) : p.Aside.Count > 0 || !Holds(p.ExamplesAsked) ? Shown(p) : p);

        // The same text in another place: who wants the checked module has it checked again.
        ModuleProduct Moved(ModuleProduct p) {
            // Not the product itself: each would hold the one before it.
            var answers = p.Answers;
            return p with {
                Source = source, Symbol = null,
                LateSymbol = () => stages.Run("check", () => Checker.Check(syntax, new Diagnostics(), imports, previous, platforms, failed, names, settled: settled, below: below, answers: answers)),
            };
        }

        // What a compile uses outlives what none has used for longest, however often one module is saved.
        ModuleProduct Used(ModuleProduct p) {
            built.Remove(p.TextKey);
            built.Add(p.TextKey, p);
            latest[name] = p;
            while (built.Count > most) {
                built.RemoveAt(0);
            }
            return p;
        }

        // The examples are checked beside the module, which is whole without them, so nothing of theirs is in a product.
        ModuleSymbol? Examples(Diagnostics wrong, IReadOnlyDictionary<(Digest, string), System.Numerics.BigInteger[][]>? answers) => syntax.Child(SyntaxKind.Example) is null ? null
            : stages.Run("examples", () => Checker.Check(syntax, wrong, imports, previous, platforms, failed, names, true, settled, below, answers));

        // Why the migrate of a product that has none does not run.
        Diagnostic? Idle(ModuleProduct p) => migrate is not { } m || p.Migrates || checking && !done && previous is null ? null : new Diagnostic("F004", source, m.Span,
            done ? "this migrate is done: the world that runs has gone through it, or began after it. Leave it for older saves, or take it out"
            : previous is null ? $"this migrate has nothing to do: nothing of '{name}' ran before, so it begins as its state says"
            : "this migrate does not run: the state that runs has this layout, and nothing tells its old numbers from new ones. What has another unit takes another name, as in 'cm: fixed64 = 0 from m', and then cm = old.m * 100",
            [new Edit(m.Span, "", Trust: Trust.Placeholder)]) { Remark = true };

        // Examples that were right, and held where they are tried, are so while the module, their text and all that they ask are the same.
        ModuleProduct Shown(ModuleProduct p) {
            p = p with { Examples = null, Held = null, ExamplesAsked = [], Aside = [], Migrated = migrate is { } own ? Builder.Tokens(own) : null, Remark = Idle(p) };
            if (syntax.Child(SyntaxKind.Example) is null) {
                return p;
            }
            var (wrong, right) = (new Diagnostics(), Builder.Key(p.BuildKey, Builder.Source(syntax, name, true), []));
            if (shelf?.Take("right", right) is { } kept && Right(kept) is { } asked) {
                return p with { ExamplesAsked = asked };
            }
            var examples = Examples(wrong, p.Answers);
            p = p with { Examples = examples, ExamplesAsked = examples!.Asked, Aside = wrong.All };
            if (wrong.Any || shelf is null) {
                return p;
            }
            var rests = p.ExamplesAsked.Concat(Doors.Calls(examples, imports, below)).ToList();
            void Keep(bool held) => shelf.Keep("right", right, () => new ByteWriter().U8(held ? 1 : 0).Questions(rests).ToArray());
            Keep(false);
            return p with { Held = () => Keep(true) };
        }

        (string, Digest)[]? Right(byte[] kept) {
            var r = Records.Reader(kept);
            return (r.U8("whether they held") != 0 || source.Standard && !ours) && r.Questions() is var asked && Holds(asked) ? asked : null;
        }
    }

    /// <summary>
    /// The interface of a module that did not check, without what rests on a mistake: what has one in its own head, or a type that has. Null where what its
    /// instances are given does.
    /// </summary>
    static ModuleInterface? Whole(Syntax module, ModuleInterface face, IReadOnlyList<Span> mistakes) {
        var (untold, names) = (new HashSet<string>(StringComparer.Ordinal), face.Names.ToHashSet(StringComparer.Ordinal));
        foreach (var n in module.Nodes) {
            var head = new Span(n.Span.Start, n.Child(SyntaxKind.Block)?.Span.Start ?? n.Span.End);
            var wrong = mistakes.Where(m => m.Start <= head.End && head.Start <= m.End).ToList();
            if (n.Kind is SyntaxKind.Input or SyntaxKind.State && (n.Kind == SyntaxKind.Input || n.Exported) && wrong.Count > 0) {
                return null;
            }
            if (n.Declared is { } named ? n.Exported && (wrong.Count > 0 || !names.Contains(n.TextOf(named))) : wrong.Count > 0) {
                untold.UnionWith(n.Declared is { } of ? [n.TextOf(of)] : wrong.SelectMany(m => Words(module.Tree.Source.Slice(m))));
            }
        }
        untold.UnionWith(face.Exports.Where(e => e.Parameters.Append(e.Result).Any(t => t.IsBroken)).Select(e => e.Name.Split(FunctionSymbol.Made)[0]));
        untold.UnionWith(face.Generics.Where(g => g.Versions.Any(v => v.As.Parameters.Append(v.As.Result).Any(t => t.IsBroken))).Select(g => g.Name));
        untold.UnionWith(face.Types.Where(t => t.IsBroken).Select(t => t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name));
        untold.UnionWith(face.Constants.Where(c => c.Type.IsBroken).Select(c => c.Name));
        return face.Inputs.Any(i => i.Type.IsBroken) ? null : face.Without(untold);

        static IEnumerable<string> Words(string text) => text.Split([.. text.Where(c => !char.IsAsciiLetterOrDigit(c) && c != '_').Distinct()], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The state layout that a module's instances have in the running plans, found by each instance's key and its earlier ones, whether it is two, and whether all are behind its migrate.</summary>
    (LayoutDescriptor? Layout, bool Two, bool Done) Previous(string module, Dictionary<string, Syntax> worlds, string migrate) {
        var found = new List<(LayoutDescriptor Layout, bool Done)>();
        foreach (var (name, world) in worlds) {
            if (!running.TryGetValue(name, out var old)) {
                continue;
            }
            foreach (var i in WorldSymbol.Placed(world)) {
                var aliased = i.Token(TokenKind.Colon) is not null;
                if (Checker.NameOf(i, aliased ? 1 : 0) != module) {
                    continue;
                }
                var keys = (i.Child(SyntaxKind.Lineage)?.All(SyntaxKind.Name).Select(n => n.Text) ?? []).Prepend(Checker.NameOf(i, 0)).ToList();
                if (old.Plan.Blocks.FirstOrDefault(b => keys.Contains(b.Key)) is { } block) {
                    found.Add((old.Layout(block.Layout), old.Plan.Migrations.Any(m => m.From == MigrationEntry.Done(block.Key, migrate).From)));
                }
            }
        }
        // One with the layout of another that is done began after the migrate.
        var open = found.Where(f => !found.Any(d => d.Done && d.Layout.Hash == f.Layout.Hash)).Select(f => f.Layout).FirstOrDefault();
        return (open, open is not null && found.Any(f => f.Layout.Hash != open.Hash), open is null && found.Count > 0);
    }
}
