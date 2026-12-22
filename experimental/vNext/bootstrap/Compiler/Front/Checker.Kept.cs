using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// A checked body that a session keeps: a function, one version of a generic function, <c>begin</c>, <c>tick</c>, or an <c>example</c>,
/// <c>property</c> or <c>workload</c> block. Holds the PIR lowered from it and what checking it changed in its module, to be done again
/// where the body is taken instead of checked.
/// </summary>
/// <remarks>Only a body without any message is kept, so every message is found afresh. Spans are those of <see cref="Symbol"/>'s source.</remarks>
internal sealed class KeptBody {
    internal required FunctionSymbol Symbol { get; init; }
    /// <summary>The module as it was checked. Its fields and inputs are the variables that the body names.</summary>
    internal required ModuleSymbol Module { get; init; }
    internal IReadOnlyList<(string Module, string Name, Digest Answer)> Asked { get; init; } = [];
    internal IReadOnlyList<Deed> Deeds { get; init; } = [];
    internal IReadOnlyList<CallSite> Calls { get; init; } = [];
    internal IReadOnlyList<(string Script, Span At)> Starts { get; init; } = [];
    internal IReadOnlyList<(ExternalSymbol Callee, Span At)> OutsideCalls { get; init; } = [];
    internal Effect Effect { get; init; }
    internal string? Node { get; init; }
    internal (Span At, string Why)? Beyond { get; init; }
    internal (Span Span, string Name)? Shades { get; init; }
    internal (Span Span, string Type)? OutsideGpu { get; init; }
    /// <summary>For a generic function, the choices whose signature and whose body are right, instead of a body.</summary>
    internal (IReadOnlyList<Choice> Heads, IReadOnlyList<Choice> Fit)? Choices { get; init; }
    /// <summary>What the names in it refer to, for each piece of its text with where that began.</summary>
    internal IReadOnlyList<(int From, Reference[] Names)> Notes { get; init; } = [];

    sealed record Made(Seq<Seq<UInt128>> Numbers, string? Again, Function Function);
    // One reference, since the blocks of a build are tried on another thread than the next build is made on.
    Made? lowered;

    /// <summary>Returns the PIR of this body for the given module numbers, lowering it once.</summary>
    /// <param name="again">Which calls in it are recursive and what they count. That follows from other bodies too.</param>
    internal Function Lowered(Seq<Seq<UInt128>> numbers, string? again, Func<Function> lower) {
        if (lowered is { } known && known.Again == again && known.Numbers.SequenceEqual(numbers)) {
            return known.Function;
        }
        var made = lower();
        lowered = new(numbers, again, made);
        return made;
    }

    /// <summary>One change to the module besides the body itself, in the order made. The order decides the order of tables, imports and versions.</summary>
    internal abstract record Deed {
        /// <summary>Interned a string as a table.</summary>
        public sealed record Interned(string Text) : Deed;
        /// <summary>Put the numbers of a list into the module.</summary>
        public sealed record Listed(PType Kind, Seq<UInt128> Values) : Deed;
        /// <summary>Used the built-in table of the host interface's digest.</summary>
        public sealed record HostHashed : Deed;
        /// <summary>Copied a table of another module.</summary>
        public sealed record Tabled(string Name, Ty Element, InterfaceConstant From) : Deed;
        /// <summary>Called a function of another module, or a foreign one.</summary>
        public sealed record Imported(ExternalSymbol Symbol) : Deed;
        /// <summary>Asked for one version of a generic function of this module.</summary>
        public sealed record Versioned(string Generic, Choice Choice) : Deed;
        /// <summary>Asked for the function that writes a question to another world into an input.</summary>
        public sealed record Questioned(string Home, string Function) : Deed;
        /// <summary>Asked for the function that fills a buffer with a module's first state.</summary>
        public sealed record Begun(string Of, bool Begins) : Deed;
        /// <summary>Looked a text up in the slots of a column of a table.</summary>
        public sealed record Looked(string Table, int Column) : Deed;
        /// <summary>Asked for the function that compares bytes.</summary>
        public sealed record Matched : Deed;
        /// <summary>Asked for the function that starts this module's state over.</summary>
        public sealed record Restarted : Deed;
        /// <summary>Made the copy of a call that a <c>workload</c> block prices.</summary>
        public sealed record Copied(KeptBody Copy) : Deed;
        /// <summary>Drew from a random source for the first time in the module.</summary>
        public sealed record Drew(string Source, bool Counted, Span At) : Deed;
    }
}

// Checking function by function. The result of checking a body follows from its own text, from what each name written in it means in the
// module, and from the answers of other modules; `Key` holds the first two and `KeptBody.Asked` the third (verifying traces: Mokhov,
// Mitchell and Peyton Jones, "Build Systems à la Carte", 2018). A name is the only way to reach a declaration, so a declaration that the
// body does not name cannot change it. What follows from the bodies of callees (effects, recursion, what an example may run) is worked out
// after all bodies, from `FunctionSymbol.Calls`, and is never kept.
public sealed partial class Checker {
    /// <summary>What checking the current body has changed. A speculative checker shares it only to say that a function was run.</summary>
    sealed class Recorder(ModuleSymbol of) {
        public ModuleSymbol Of { get; } = of;
        public List<KeptBody.Deed> Deeds { get; } = [];
        /// <summary>True once a function was run to work out a constant: the result then depends on its body.</summary>
        public bool Ran { get; set; }
    }

    /// <summary>Bodies kept by the session, or null to check every body.</summary>
    Pieces? pieces;
    Recorder? recorder;
    /// <summary>Errors found so far, whether reported or held back.</summary>
    int wrongs;

    void Did(KeptBody.Deed deed) {
        if (recorder is { } r && ReferenceEquals(r.Of, module)) {
            r.Deeds.Add(deed);
        }
    }

    /// <summary>Checks the body of <paramref name="f"/> by <paramref name="read"/>, or takes the one kept under the same key.</summary>
    /// <param name="kind">What the body stands in, such as <c>function</c> or <c>property</c>.</param>
    void Body(FunctionSymbol f, string kind, Action read) {
        var key = Key(kind, f.Name, f.Chosen, [f.Syntax]);
        if (key is { } known && pieces!.Checked(module.Name, known) is { } kept && kept.Asked.All(doors.Stands)) {
            Take(f, kept);
            return;
        }
        var (made, asked) = Recorded(read);
        var body = new KeptBody {
            Symbol = f, Module = module, Asked = asked, Deeds = made.Deeds, Calls = [.. f.Calls], Starts = [.. f.Starts], OutsideCalls = [.. f.OutsideCalls],
            Effect = f.Effect, Node = f.Node, Beyond = f.Beyond, Shades = f.Shades, OutsideGpu = f.OutsideGpu, Notes = NotesOf([f.Syntax]),
        };
        f.Kept = body;
        if (key is { } right && clean && !made.Ran) {
            pieces!.Check(module.Name, right, body);
        }
    }

    /// <summary>
    /// The name of a variable that <paramref name="s"/> needs and no program writes. It counts the place from where the function begins: a line
    /// above the function would else rename the variable, and the body would no longer be the one that is kept.
    /// </summary>
    string Unwritten(string what, Syntax s) => $"{what}{FunctionSymbol.Made}{s.Span.Start - current.Syntax.Span.Start}";

    /// <summary>Whether the last recorded check found nothing to say.</summary>
    bool clean;

    (Recorder Made, IReadOnlyList<(string, string, Digest)> Asked) Recorded(Action read) {
        var (outer, said, wrong) = (recorder, diagnostics.All.Count, wrongs);
        var made = recorder = new Recorder(module);
        doors.Follow();
        read();
        var asked = doors.Followed();
        recorder = outer;
        outer?.Ran |= made.Ran;
        clean = said == diagnostics.All.Count && wrong == wrongs;
        return (made, asked);
    }

    IReadOnlyList<(int, Reference[])> NotesOf(IEnumerable<Syntax> text) => pieces is null ? [] : [.. text.Select(s => (s.Span.Start, notes.Values.Where(n => s.Span.Start <= n.At.Start && n.At.End <= s.Span.End).ToArray()))];

    /// <summary>Notes the names of a kept body where its text stands now.</summary>
    void Noted(KeptBody kept, IEnumerable<Syntax> text) {
        foreach (var ((from, names), s) in kept.Notes.Zip(text)) {
            var by = s.Span.Start - from;
            foreach (var n in names) {
                // The name of a local is the place of its declaration, in the same text.
                var at = new Span(n.At.Start + by, n.At.End + by);
                notes.TryAdd(at, n with { At = at, Name = n.Module == "local" ? $"{int.Parse(n.Name) + by}" : n.Name });
            }
        }
    }

    void Take(FunctionSymbol f, KeptBody kept) {
        Noted(kept, [f.Syntax]);
        var by = f.Syntax.Span.Start - kept.Symbol.Syntax.Span.Start;
        Span Moved(Span s) => new(s.Start + by, s.End + by);
        Variable Placed(Variable v) => new(v.Name, v.Type, v.Kind, Moved(v.Span), v.Index) { Mutable = v.Mutable };
        foreach (var (from, name, _) in kept.Asked) {
            doors.Again(from, name);
        }
        foreach (var deed in kept.Deeds) {
            switch (deed) {
                case KeptBody.Deed.Interned x: Text(x.Text); break;
                case KeptBody.Deed.Listed x: Listed(x.Kind, x.Values); break;
                case KeptBody.Deed.HostHashed: ResolveTable(HostHash, default); break;
                case KeptBody.Deed.Tabled x: Lay(x.Name, x.Element, x.From); break;
                case KeptBody.Deed.Imported x: Use(Own(x.Symbol)); break;
                case KeptBody.Deed.Versioned x: Checked(generics[x.Generic]); Version(generics[x.Generic], x.Choice); break;
                case KeptBody.Deed.Questioned x: Asking(x.Home.Length == 0 ? Line(functions[x.Function]) : doors.To(x.Home)!.Asks(x.Function)!); break;
                case KeptBody.Deed.Begun x: Begun(x.Of, StartOf(x.Of)!.Value, x.Begins); break;
                case KeptBody.Deed.Matched: Matching(); break;
                case KeptBody.Deed.Looked x: SlotsOf(x.Table, x.Column); break;
                case KeptBody.Deed.Restarted: Again(module.State!, OwnState()!); break;
                case KeptBody.Deed.Drew x: drawnBy.TryAdd(module.Sources.First(s => s.Name == x.Source), (x.Counted, Moved(x.At))); break;
                case KeptBody.Deed.Copied { Copy: var c }: {
                    var copy = new FunctionSymbol(c.Symbol.Name, f.Syntax) { Node = c.Node, Result = c.Symbol.Result, Body = c.Symbol.Body, Kept = c };
                    copy.Parameters.AddRange(c.Symbol.Parameters.Select(Placed));
                    copy.Calls.AddRange(c.Calls.Select(Site));
                    functions[copy.Name] = copy;
                    module.Functions.Add(copy);
                    break;
                }
            }
        }
        (f.Kept, f.Body, f.Node, f.Effect) = (kept, kept.Symbol.Body, kept.Node, kept.Effect);
        (f.Walked, f.Bare) = (kept.Symbol.Walked, kept.Symbol.Bare);
        f.Beyond = kept.Beyond is { } b ? (Moved(b.At), b.Why) : null;
        f.Shades = kept.Shades is { } s ? (Moved(s.Span), s.Name) : null;
        f.OutsideGpu = kept.OutsideGpu is { } o ? (Moved(o.Span), o.Type) : null;
        f.Lets.AddRange(kept.Symbol.Lets.Select(Placed));
        f.Calls.AddRange(kept.Calls.Select(Site));
        f.OutsideCalls.AddRange(kept.OutsideCalls.Select(c => (Own(c.Callee), Moved(c.At))));
        f.Starts.AddRange(kept.Starts.Select(s => (s.Script, Moved(s.At))));

        CallSite Site(CallSite c) => c with { Callee = Named(c.Callee.Name), Span = Moved(c.Span) };
        FunctionSymbol Named(string name) => functions.GetValueOrDefault(name) ?? (name == "tick" ? module.Tick : name == "begin" ? module.Begin : null) ?? module.Functions.FirstOrDefault(g => g.Name == name)
            ?? throw new InvalidOperationException($"`{f.Name}` of `{module.Name}` was kept with a call of `{name}`, which is not there");
        // A foreign function of this module holds the place of its declaration.
        ExternalSymbol Own(ExternalSymbol e) => externals.GetValueOrDefault(e.Name) ?? e;
    }

    /// <summary>Checks the versions of <paramref name="g"/> by <paramref name="read"/>, or takes which of them are right.</summary>
    void Choices(GenericSymbol g, Action read) {
        var key = Key("generic", g.Name, null, [.. g.Forms.Select(f => f.Syntax)]);
        if (key is { } known && pieces!.Checked(module.Name, known) is { Choices: { } choices } kept && kept.Asked.All(doors.Stands)) {
            Noted(kept, g.Forms.Select(f => f.Syntax));
            foreach (var (from, name, _) in kept.Asked) {
                doors.Again(from, name);
            }
            foreach (var k in choices.Heads) {
                var f = new FunctionSymbol(g.NameOf(k), g.FormOf(k).Syntax) { Of = g, Chosen = g.FormOf(k).Of(k) };
                var saved = (chosen, wrapping, counting);
                (chosen, wrapping, counting) = (f.Chosen, false, null);
                Header(f);
                (chosen, wrapping, counting) = saved;
                functions.Remove(f.Name);
                module.Functions.Remove(f);
                g.Heads![k] = ([.. f.Parameters.Select(p => p.Type)], f.Result);
            }
            (g.Fit, g.Sample) = ([.. choices.Fit], kept.Symbol.Of?.Name == g.Name ? kept.Symbol : null);
            return;
        }
        var (made, asked) = Recorded(read);
        if (key is { } right && clean && !made.Ran && g.Problems.Count == 0) {
            pieces!.Check(module.Name, right, new KeptBody { Symbol = g.Sample ?? current, Module = module, Asked = asked, Choices = ([.. g.Heads!.Keys], [.. g.Fit]), Notes = NotesOf(g.Forms.Select(f => f.Syntax)) });
        }
    }

    /// <summary>Checks an <c>property</c> block for each version of a function by <paramref name="read"/>, or takes the versions that it holds for.</summary>
    List<Choice> Fitting(Syntax block, GenericSymbol g, IReadOnlyList<Choice> choices, Func<List<Choice>> read) {
        var key = Key($"versions of {string.Join(' ', choices.Select(k => k.Name))}", g.Name, null, [block]);
        if (key is { } known && pieces!.Checked(module.Name, known) is { Choices: { } fits } kept && kept.Asked.All(doors.Stands)) {
            Noted(kept, [block]);
            foreach (var (from, name, _) in kept.Asked) {
                doors.Again(from, name);
            }
            return [.. fits.Fit];
        }
        List<Choice> fit = [];
        var (made, asked) = Recorded(() => fit = read());
        if (key is { } right && clean && !made.Ran) {
            pieces!.Check(module.Name, right, new KeptBody { Symbol = current, Module = module, Asked = asked, Choices = ([], [.. fit]), Notes = NotesOf([block]) });
        }
        return fit;
    }

    // ---- Keys

    /// <summary>Digest of what each name means in this module, for the names whose meaning is settled. Shared with the checkers of single versions.</summary>
    Dictionary<string, Digest?> meanings = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the key of a body: where it stands, its text, and what each name written in it means here. Null where a name has no settled
    /// meaning yet, or a mistake lies in the text.
    /// </summary>
    Digest? Key(string kind, string name, Chosen? chosen, IReadOnlyList<Syntax> text) {
        if (pieces is null || tree.Meant.Count > 0 || text.Any(s => Lost(s.Span) || untold.Any(u => s.Span.Start <= u.End && u.Start <= s.Span.End))) {
            return null;
        }
        var simulates = kind is "tick" or "begin" or "script";
        var shows = kind is "property" or "example" or "workload" || kind.StartsWith("versions", StringComparison.Ordinal);
        var key = new StringBuilder("puck.check.v1\n").Append(module.Name).Append(' ').Append(module.Raw).Append(' ').Append(reachesOs)
            .Append('\n').Append(kind).Append(' ').Append(name).Append(' ').Append(chosen).Append(' ').AppendJoin(' ', leftOpen).Append('\n');
        var names = new SortedSet<string>(StringComparer.Ordinal);
        void Read(Syntax s) {
            key.Append(source.Slice(s.Span)).Append('\n');
            for (var i = s.First; i < s.End; i++) {
                if (tree.TokenAt(i) is { Kind: TokenKind.Name } t) names.Add(s.TextOf(t));
            }
        }
        // A version of a generic function can call another one before all are judged: then the text of each form stands for its name.
        var itself = kind is "function" or "generic" && generics.TryGetValue(name.Split(FunctionSymbol.Made)[0], out var several) ? several.Name : null;
        foreach (var s in itself is null ? text : generics[itself].Forms.Select(f => f.Syntax)) {
            Read(s);
        }
        if (simulates) {
            // A tick loads and stores every field, and finds each input and random source by its place.
            foreach (var s in module.Syntax.Nodes.Where(n => n.Kind is SyntaxKind.State or SyntaxKind.Input or SyntaxKind.Random || kind == "tick" && n.Kind == SyntaxKind.Begin && module.Sources.Count > 0)) {
                Read(s);
            }
            key.Append(module.State?.Hash).Append(' ').Append(module.Previous?.Hash).Append(' ').AppendJoin(' ', scripts.Keys).Append(ShowsLeft).Append(scripts.Count > 0 && Restarts).Append('\n');
            // Which populations hold the struct of each script follows from the types of the fields, and where the reference to it ends hangs on that.
            foreach (var s in scripts.Values) key.Append(s.Many).Append(' ').Append(s.Comes).Append(' ').AppendJoin(' ', s.Crowds.Select(f => f.Variable.Name)).Append(' ').Append(s.Within?.Field).Append('\n');
        }
        if (kind == "script" && text.Any(Seconds) && !Means(key, ScriptSymbol.Rate)) {
            return null;
        }
        foreach (var n in names) {
            if (n == itself) {
                continue;
            }
            if (!meanings.TryGetValue(n, out var means)) {
                var told = new StringBuilder();
                if (!Means(told, n)) {
                    return null;  // Its declaration is wrong or being worked out.
                }
                meanings.Add(n, means = told.Length == 0 ? null : Bodies.Hash(told.ToString()));
            }
            if (means is { } of) {
                key.Append(n).Append(' ').Append(of).Append('\n');
            }
            // Fields and inputs are declared only while `begin` and `tick` are checked.
            if (declared.TryGetValue(n, out var there)) {
                key.Append(n).Append(" is ").Append(there.What).Append('\n');
            }
        }
        if (shows && (names.Contains("State") || names.Contains("tick") || names.Contains("begin"))) {
            // What `stack(State)`, `tick` and `begin` read of the module's blocks.
            foreach (var i in module.Inputs.Concat(module.Numbers.Select(x => x.Variable))) {
                key.Append(i.Name).Append(' ');
                if (!Spell(key, i.Type)) return null;
                key.Append(module.Begin is { } b && Reads(b.Syntax, i.Name)).Append(Played("tick").Any(t => Reads(t, i.Name))).Append('\n');
            }
            key.Append(module.State?.Hash).Append(' ').Append(module.Begin is null).Append(module.Tick is null).Append('\n');
        }
        if (kind == "example" && names.Contains("property")) {
            foreach (var e in versions is { } all ? all.Values : preceding is { } one ? [one] : Enumerable.Empty<FunctionSymbol>()) {
                key.Append(e.Name).Append(' ');
                if (!Signed(key, e)) return null;
            }
        }
        return Bodies.Hash(key.ToString());
    }

    /// <summary>Appends all that code naming <paramref name="n"/> can learn of its declaration in this module, or nothing. Returns false if that is not known.</summary>
    bool Means(StringBuilder to, string n) {
        foreach (var f in new[] { functions.GetValueOrDefault(n), functions.GetValueOrDefault(n + FunctionSymbol.Float) }.OfType<FunctionSymbol>()) {
            if (!Signed(to, f)) return false;
        }
        if (generics.TryGetValue(n, out var g)) {
            Checked(g);
            if (!g.Judged || g.Problems.Count > 0) return false;
            to.Append("generic ").Append(g.Type).Append(' ').Append(g.Span).Append('\n');
            foreach (var form in g.Forms) {
                to.Append(source.Slice(new Span(form.Syntax.Span.Start, form.Syntax.Child(SyntaxKind.Block)?.Span.Start ?? form.Syntax.Span.End))).Append('\n');
            }
            foreach (var (k, head) in g.Heads!) {
                to.Append(k.Name).Append(' ').Append(g.Fit.Contains(k));
                foreach (var p in head.Parameters.Append(head.Result)) {
                    if (!Spell(to.Append(' '), p)) return false;
                }
                to.Append('\n');
            }
        }
        if (externals.TryGetValue(n, out var e)) {
            to.Append("foreign ").Append(e.Convention).Append(' ').Append(e.Library).Append(' ').Append(e.Symbol).Append(' ').Append(e.Version).Append(' ').Append(e.Variadic).Append(' ').Append(e.Names is { } said ? string.Join(' ', said) : "-");
            foreach (var p in e.Parameters.Append(e.Result)) {
                if (!Spell(to.Append(' '), p)) return false;
            }
        }
        if (scripts.TryGetValue(n, out var script)) {
            to.Append("script ").Append(script.Of).Append(' ').Append(string.Join(" and ", script.Facts)).Append(' ').Append(script.Exported).Append('\n');
        }
        if (constants.ContainsKey(n)) {
            if (tableTypes.TryGetValue(n, out var element)) {
                if (miscounted.Contains(n) || !Spell(to.Append("table "), element)) return false;
                IEnumerable<Table> parts = wide.TryGetValue(n, out var columns) ? columns.Columns : tables.TryGetValue(n, out var only) ? [only] : [];
                if (columns?.Pool is { } texts) parts = parts.Append(texts);
                foreach (var t in parts) {
                    to.Append(' ').Append(t.Element).Append(' ').AppendJoin(',', t.Values);
                }
            } else if (constantValues.GetValueOrDefault(n) is not { } value || !Spelled(to.Append("const "), value)) {
                return false;
            }
        }
        if (module.Numbers.FindIndex(x => x.Variable.Name == n) is >= 0 and var at) {
            to.Append("number ").Append(at).Append(' ').Append(module.Numbers[at].Start is { } start ? string.Join(',', start) : "-");
            if (!Spell(to.Append(' '), module.Numbers[at].Variable.Type)) return false;
        }
        if (module.Declarations.TryGetValue(n, out var type)) {
            to.Append(Builder.Tokens(type));
            List<Ty?> forms = AnyOf(type) is { Count: > 0 } any ? [OpenStruct(n, type, any)] : LanesOfStruct(n, type) is { } laned ? [.. laned.Counts.Select(k => Instance(n, type, laned.Span, k))] : [Own(n, default)];
            foreach (var one in forms) {
                if (one is null || !Spell(to.Append('\n'), one)) return false;
            }
        }
        if (n == "State" && OwnState() is { } state && !Spell(to.Append("state "), state)) {
            return false;
        }
        foreach (var f in module.Fields.Where(x => x.Variable.Name == n)) {
            if (!Spell(to.Append("field ").Append(f.Variable.Index).Append(' '), f.Variable.Type)) return false;
            if (f.Variable.Type is Ty.Population { Home: "" } crowd) to.Append(" rows ").Append(ToRows(crowd));
        }
        foreach (var i in module.Inputs.Where(x => x.Name == n)) {
            if (!Spell(to.Append("input ").Append(i.Index).Append(' '), i.Type)) return false;
        }
        foreach (var s in module.Sources.Where(x => x.Name == n)) {
            to.Append("random ").Append(s.Root).Append(' ').Append(s.Timeless);
        }
        if (module.Cells.Contains(n)) {
            to.Append("cell");
        }
        if (module.Imports.Contains(n)) {
            to.Append("import ").Append(broken.Contains(n)).Append(' ').Append(interfaces?.TryGetValue(n, out var platform) == true ? platform : "module");
        }
        return true;
    }

    /// <summary>Appends a function's signature as its callers see it, without the effect, which follows from its body.</summary>
    bool Signed(StringBuilder to, FunctionSymbol f) {
        to.Append("fn ").Append(f.Name).Append(' ').Append(f.Inbound).Append(' ').Append(string.Join(" and ", f.Facts)).Append(' ').Append(f.Limits).Append(' ').Append(f.Names is not null);
        foreach (var p in f.Parameters) {
            if (!Spell(to.Append(' ').Append(p.Name).Append(": "), p.Type)) return false;
        }
        return Spell(to.Append(" -> "), f.Result);
    }

    /// <summary>Appends a constant's type and lanes. Returns false for one that is not worked out.</summary>
    static bool Spelled(StringBuilder to, Expr value) {
        if (!Spell(to, value.Type)) return false;
        switch (value) {
            case Literal l:
                to.Append(" = ").AppendJoin(',', l.Lanes);
                return true;
            case Build b:
                to.Append(" = (");
                foreach (var p in b.Parts) {
                    if (!Spelled(to, p)) return false;
                    to.Append("; ");
                }
                to.Append(')');
                return true;
            case SymbolAddress a:
                to.Append(" = ").Append(a.Symbol);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Appends a type with all that it holds, so that types spelled alike are alike in every use. Returns false for a broken type.</summary>
    static bool Spell(StringBuilder to, Ty type) {
        bool Starts(Seq<Seq<UInt128>>? leaves) {
            to.Append(" = ").Append(leaves is { } all ? string.Join(' ', all.Select(l => string.Join(',', l))) : "-");
            return true;
        }
        switch (type) {
            case Ty.Plain p:
                to.Append(p.Type);
                if (p.Limits is { } b) to.Append(" in ").Append(b.Low).Append("..=").Append(b.High);
                return true;
            case Ty.Open o:
                to.Append(o.Zeroed ? "zeroed " : "any ").Append(o.Compared ? "compared " : "").Append(o.At).Append(' ').Append(o.Name);
                return true;
            case Ty.Special s:
                to.Append(s.Name);
                return !s.IsUnknown;
            case Ty.Exact x:
                to.Append("exact ").Append(x.Over).Append('/').Append(x.Under).Append(' ').Append(x.Whole).Append(' ').Append(x.Long);
                return true;
            case Ty.Table t: return Spell(to.Append("table ").Append(t.Count).Append(' '), t.Element);
            case Ty.Array a: return Spell(to.Append("array ").Append(a.Count).Append(' '), a.Element);
            case Ty.Population p: return Spell(to.Append("population ").Append(p.Home).Append(' ').Append(p.Field).Append(' ').Append(p.Count).Append(' '), p.Element);
            case Ty.Ref r: return Spell(to.Append('&'), r.Target);
            case Ty.Owner o:
                to.Append("owner ").Append(o.Module);
                return true;
            case Ty.View v: return Spell(to.Append(v.Writes ? "&[" : "[").Append(v.One ? "one " : "").Append(v.Count).Append(']'), v.Element);
            case Ty.Maybe m: return Spell(to.Append('?'), m.Of);
            case Ty.Behaviour h:
                to.Append("fn ");
                return h.Takes.All(x => Spell(to.Append(x.Name).Append(": "), x.Type)) && (h.Gives == Ty.None || Spell(to.Append(" -> "), h.Gives));
            case Ty.Record r:
                if (r.Facts.Count > 0) to.Append(" where ").Append(string.Join(" and ", r.Facts)).Append(' ');
                to.Append("struct ").Append(r.Home).Append('.').Append(r.Name);
                if (!r.Of.All(t => Spell(to.Append('('), t))) return false;
                to.Append(" {");
                foreach (var m in r.Members) {
                    if (!Spell(to.Append(m.Name).Append(' ').AppendJoin('|', m.Was).Append(": "), m.Type) || !Starts(m.Start)) return false;
                    to.Append("; ");
                }
                to.Append('}').AppendJoin('|', r.Retired);
                return true;
            case Ty.Enum e:
                to.Append("enum ").Append(e.Home).Append('.').Append(e.Name).Append(' ').Append(e.Whole).Append(' ').Append(e.Set).Append(e.Numbered).Append(e.Optional).Append(" {");
                foreach (var v in e.Values.Concat(e.Retired)) {
                    to.Append(v.Name).Append(' ').Append(v.Number).Append(' ').AppendJoin('|', v.Was).Append(' ').AppendJoin('|', v.Bare).Append(' ').Append(v.Begins);
                    if (v.Of is { } of && !Spell(to.Append(' '), of) || !Starts(v.Start)) return false;
                    to.Append("; ");
                }
                to.Append('}').Append(e.Values.Count);
                return true;
            default:
                return false;
        }
    }
}
