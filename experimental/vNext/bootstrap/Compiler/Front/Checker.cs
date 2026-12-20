using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks one module: names, types, effects, ranges and definite assignment, in one walk that makes the typed tree
/// (Bound.cs). Every refusal is a <see cref="Diagnostic"/> whose fix is edits.
/// </summary>
public sealed partial class Checker {
    /// <summary>Where code stands: it decides which names are visible and what a float may reach.</summary>
    enum Where { Constant, Tick, Migrate, Function, Shader }

    readonly Diagnostics diagnostics;
    readonly Source source;
    bool examples;
    readonly ModuleSymbol module;
    /// <summary>The other modules: nothing else here knows any.</summary>
    readonly Doors doors;
    /// <summary>The modules these sources have that did not check: an import of one is left unsaid, since its own errors are told.</summary>
    readonly IReadOnlyCollection<string> broken;
    /// <summary>Every module and interface these sources have, imported here or not: what a missing import may have meant.</summary>
    const string HostHash = "host_interface_hash";
    static readonly Table HostHashTable = new(HostHash, PType.Of(Kind.U8), HostTable.InterfaceHash.Bytes.ToArray().Select(b => (UInt128)b).ToArray());
    readonly Dictionary<string, (string What, Span Span)> declared = new(StringComparer.Ordinal) {
        [HostHash] = ("the built-in HostTable interface hash", default),
    };
    /// <summary>The types made so far: the language's records, and this module's structs, enums and sets as each is first named.</summary>
    readonly Dictionary<string, Ty> types = new(StringComparer.Ordinal) { ["AddCarry"] = Ty.AddCarry, ["SubBorrow"] = Ty.SubBorrow };
    /// <summary>The types being made, so one that holds itself is found.</summary>
    readonly HashSet<string> making = new(StringComparer.Ordinal);
    readonly Dictionary<string, Syntax> constants = new(StringComparer.Ordinal);
    readonly Dictionary<string, Expr?> constantValues = new(StringComparer.Ordinal);
    readonly Dictionary<string, Table> tables = new(StringComparer.Ordinal);
    /// <summary>What a table's element is, where it is an enum's value and not the number PIR has.</summary>
    readonly Dictionary<string, Ty> tableTypes = new(StringComparer.Ordinal);
    readonly Dictionary<string, FunctionSymbol> functions = new(StringComparer.Ordinal);
    readonly Dictionary<string, ExternalSymbol> externals = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> strings = new(StringComparer.Ordinal);

    Where where = Where.Constant;
    FunctionSymbol current;
    Flow flow = new();

    /// <summary>Whether this module may declare fixed conventions and libraries and call host.sym: a program, or an os
    /// module (one that implements a platform interface, spec/abi.md §2).</summary>
    bool reachesOs;

    readonly IReadOnlyDictionary<string, bool>? interfaces;

    Checker(Syntax syntax, Diagnostics diagnostics, Doors doors, LayoutDescriptor? previous, IReadOnlyDictionary<string, bool>? interfaces, IReadOnlyCollection<string>? broken) {
        this.diagnostics = diagnostics;
        this.doors = doors;
        this.interfaces = interfaces;
        this.broken = broken ?? [];
        source = syntax.Tree.Source;
        lost = [.. syntax.Tree.Lost];
        module = new ModuleSymbol(NameOf(syntax, 1) ?? "Main", syntax) { Previous = previous };
        current = new FunctionSymbol("", syntax);
        var platform = false;
        if (syntax.Has("implements") && syntax.Token(TokenKind.Name, 3) is { } i) {
            var name = syntax.TextOf(i);
            if (interfaces is not null && interfaces.TryGetValue(name, out var p)) {
                module.Implements = name;
                platform = p;
                if (platform) {
                    NeedsRaw(i.Span, "implementing a platform interface", "import the interface instead");
                }
            } else if (interfaces is not null) {
                var near = Nearest.To(name, interfaces.Keys);
                Error("N015", i.Span, $"no interface is named '{name}'", near is null ? Stand(new Span(syntax.Token(TokenKind.Name, 2)!.Value.Start, i.End), "") : Replace(i.Span, near));
            }
        }
        // A module that imports from a library is linked into a program and never mapped as an image (spec/image.md §1).
        var native = syntax.All(SyntaxKind.Foreign).Any(f => f.Token(TokenKind.String) is not null);
        reachesOs = platform || native || syntax.Child(SyntaxKind.Entry) is not null;
    }

    /// <summary>
    /// Checks a module. <paramref name="previous"/> is the state layout <c>old</c> names; without one, what
    /// <c>migrate</c> reads of it has no known type and goes unchecked, and the module cannot be built.
    /// </summary>
    /// <param name="interfaces">The declared interfaces by name, each whether it is a platform's; null where no
    /// implementation is checked against them (a module placed again whose products stand).</param>
    /// <param name="broken">The modules these sources have that did not check.</param>
    /// <param name="known">The names of every module and interface these sources have.</param>
    /// <param name="below">The modules below it as they were built: a constant may be worked out by their functions.</param>
    /// <param name="answers">What this module's constants were worked out to before, which need not be done again.</param>
    /// <param name="examples">Whether its examples are functions of it too: never in what a product is made of.</param>
    /// <param name="settled">Whether its migrate is done or has nothing to come from, so that nobody looks at it.</param>
    /// <param name="given">What the world gives for its numbers: they are constants then, as whoever makes the code wants them. Null where every number is meant.</param>
    public static ModuleSymbol Check(Syntax syntax, Diagnostics diagnostics, IReadOnlyDictionary<string, ModuleInterface> imports, LayoutDescriptor? previous = null, IReadOnlyDictionary<string, bool>? interfaces = null, IReadOnlyCollection<string>? broken = null, IReadOnlyCollection<string>? known = null, bool examples = false, bool settled = false, IReadOnlyDictionary<string, ModuleProduct>? below = null, IReadOnlyDictionary<(Digest Body, string Given), BigInteger[][]>? answers = null, Seq<Seq<UInt128>>? given = null) {
        var c = new Checker(syntax, diagnostics, new Doors(imports, known ?? [.. imports.Keys], below), previous, interfaces, broken) { examples = examples, answered = answers, settled = settled, given = given };
        c.Module();
        if (!diagnostics.Any && c.untold.Count > 0 && c.lost.Count == 0 && !c.IsBeside) {
            c.module.Silent = c.unsaid ?? (() => throw new InvalidOperationException($"'{c.Text(c.untold[0])}' in {c.module.Name} was refused without a word"));
        }
        // A draft's is looked at, and there is no old layout to build it against.
        if (previous is null) c.module.Migrate = null;
        c.module.References = c.Owned();
        c.module.Asked = c.doors.Asked;
        return c.module;
    }

    /// <summary>The functions an interface declares, their heads read as those of a module's exports are.</summary>
    public static IReadOnlyList<FunctionSymbol> Heads(Syntax syntax, Diagnostics diagnostics) {
        var c = new Checker(syntax, diagnostics, new Doors(new Dictionary<string, ModuleInterface>(), []), null, null, null);
        foreach (var s in syntax.All(SyntaxKind.InterfaceFunction)) {
            if (s.Declared is { } n && c.Declare(s.TextOf(n), "a function", n.Span)) {
                var f = new FunctionSymbol(s.TextOf(n), s) { Exported = true };
                c.Header(f);
                c.Exportable(f);
            }
        }
        return c.module.Functions;
    }

    /// <summary>The modules a module's syntax imports, in source order.</summary>
    public static IEnumerable<(string Name, Span Span)> ImportsOf(Syntax syntax) =>
        syntax.Nodes.Where(n => n.Kind is SyntaxKind.Import or SyntaxKind.Input).Select(i => i.Kind == SyntaxKind.Input ? OwnerOf(syntax, i) : i.Token(TokenKind.Name, 1) is { } t ? (syntax.TextOf(t), t.Span) : null)
            .OfType<(string, Span)>().DistinctBy(i => i.Item1);

    /// <summary>The module that an input asks; null where it is a seat's record, of another module or this one's own.</summary>
    static (string Name, Span Span)? OwnerOf(Syntax module, Syntax input) =>
        input.Nodes.Count > 0 && input.Nodes[0] is { Kind: SyntaxKind.NamedType } t && t.Token(TokenKind.Dot) is null && t.Text is var name && !Language.Contains(name)
            && !module.Nodes.Any(n => n.Kind is SyntaxKind.Struct or SyntaxKind.Enum && n.Declared is { } own && n.TextOf(own) == name) ? (name, t.Span) : null;

    public static string? NameOf(Syntax s, int nth) => s.Token(TokenKind.Name, nth) is { } t ? s.TextOf(t) : null;

    /// <summary>Whether it imports a module that did not check, or not whole: what rests on that is told there.</summary>
    bool IsBeside => codeless || module.Imports.Any(broken.Contains) || doors.Every.Any(d => d.IsPartial);
    /// <summary>Whether a constant needs a function of a module that has no code because of its own errors, which are reported there.</summary>
    bool codeless;
    /// <summary>Tells the first thing that was left unsaid.</summary>
    Action? unsaid;
    /// <summary>The places that something refused, here or in a module this one imports, left without a meaning.</summary>
    readonly List<Span> untold = [];
    bool Untold(Span of) => untold.Any(u => of.Start <= u.Start && u.End <= of.End)
        || (locals.Values.Where(v => v.Type.IsBroken).Select(v => v.Name)).Concat(constantValues.Where(c => c.Value is { Type.IsUnknown: true } && !(tableTypes.TryGetValue(c.Key, out var of) && !of.IsBroken)).Select(c => c.Key))
            .Concat(module.Fields.Where(f => f.Variable.Type.IsBroken).Select(f => f.Variable.Name)).Concat(module.Imports.Where(i => broken.Contains(i) || doors.To(i) is null)).Concat(miscounted).Any(n => Names(of, n));

    /// <summary>Whether a name stands in a piece of the source.</summary>
    bool Names(Span of, string name) {
        for (var at = of.Start; (at = source.Text.IndexOf(name, at, of.End - at, StringComparison.Ordinal)) >= 0; at++) {
            if (!Part(at - 1) && !Part(at + name.Length)) {
                return true;
            }
        }
        return false;
        bool Part(int at) => at >= 0 && at < source.Text.Length && (char.IsAsciiLetterOrDigit(source.Text[at]) || source.Text[at] == '_');
    }

    Ty Untold(Ty type, Span at) {
        if (type.IsBroken) untold.Add(at);
        return type;
    }

    /// <summary>
    /// What does not check: one mistake says one thing. Of a place that has something <see cref="untold"/> in it only that is said which is so whatever
    /// that is, and of a range nothing where a variable in it is in doubt.
    /// </summary>
    void Error(string code, Span span, Message message, params Edit[] fix) {
        if (code is not ("T018" or "T033" or "N002" or "N003") && Untold(span) || code[0] == 'R' && (code == "R011" || source.Slice(span).Any(char.IsAsciiLetter)) && Doubtful(Span.Between(Span.At(Math.Min(statementStart ?? span.Start, span.Start)), span)) || Lost(code, span, message.Problem) || Follows(code, span)) {
            unsaid ??= () => diagnostics.Add(code, source, span, message, fix);
            return;
        }
        untold.Add(span);
        if (code is "T001" or "T006" && message.Name is null && Find(source.Slice(span)) is { } wrong) {
            message = message with { Name = $"{wrong.Name} of {wrong.Span.Start}" };  // a local with the wrong type has it wherever it is used
        }
        diagnostics.Add(code, source, span, message, fix);
    }

    /// <summary>Where a declaration has taken a name that another has, or a form another name than its other one: the one that it was meant to have is missing.</summary>
    readonly List<Span> misnamed = [];
    /// <summary>The functions whose two forms name what they take differently, with all these names.</summary>
    readonly Dictionary<string, HashSet<string>> unlike = new(StringComparer.Ordinal);
    /// <summary>The tables that have another number of elements than they say.</summary>
    readonly HashSet<string> miscounted = new(StringComparer.Ordinal);
    /// <summary>Where names begin that were meant to name an argument.</summary>
    readonly HashSet<int> naming = [];
    /// <summary>The muddled places that something was told of.</summary>
    readonly HashSet<Span> muddled = [];

    /// <summary>Whether an error is what another mistake leads to: a second one of a muddled place, or a name that is near to none where a declaration is spoiled.</summary>
    bool Follows(string code, Span span) {
        if (tree.Muddled.Count > 0 && tree.Muddled.Any(m => m.Start <= span.End && span.Start <= m.End && !muddled.Add(m))) {
            return true;
        }
        if (code != "N001") {
            return false;
        }
        var name = source.Slice(span);
        if (module.Imports.Any(i => !broken.Contains(i) && doors.To(i) is null && Nearest.To(name, [i]) is not null) || unlike.Count > 0 && unlike.GetValueOrDefault(current.Name.Split(FunctionSymbol.Float)[0])?.Contains(name) == true) {
            return true;
        }
        if (generics.Values.Any(g => g.Type == name && Untold(g.Syntax.Span))) {
            return true;  // the type that a call chooses, of one whose result was refused
        }
        if (misnamed.Count == 0 && lost.Count == 0 || current.Syntax.Kind is not (SyntaxKind.Function or SyntaxKind.ForeignFunction)) {
            return false;
        }
        var body = current.Syntax.Span;
        if (Lost(new Span(body.Start, current.Syntax.Child(SyntaxKind.Block)?.Span.Start ?? body.End))) {
            return true;  // it may name what the function takes
        }
        return misnamed.Concat(lost).Any(m => body.Start <= m.Start && m.End <= span.Start) && (Nearest.To(name, Visible()) is not { } near || near.Length == 1 && name.Length == 1);
    }

    /// <summary>
    /// Whether the parser lost its way there, or where a name may be declared that is missing here. What such an item declares has no meaning either.
    /// </summary>
    bool Lost(Span span) => lost.Any(l => l.Start <= span.End && span.Start <= l.End);

    bool Lost(string code, Span span, string problem) {
        if (lost.Count == 0) {
            return false;
        }
        var name = source.Slice(span).Split('.')[^1];
        return Lost(span) || Headless.Any(n => Names(span, n) || code is "N001" or "N010" or "N008" && name.Length > 0 && n.StartsWith(name, StringComparison.Ordinal)) || code[0] is 'N' or 'D' && lost.Any(l => Names(l, name) && Declares(l, name, span, problem))
            || code == "A007" && lost.Any(l => current.Syntax.Span.Start <= l.Start && l.Start < current.Syntax.Span.End);
    }

    /// <summary>Whether a name may be declared in a place that the parser lost, so that it has a meaning in another.</summary>
    bool Declares(Span there, string name, Span here, string problem) {
        var item = module.Syntax.Nodes.FirstOrDefault(n => n.Span.Start <= there.Start && there.End <= n.Span.End);
        if (item.Tree is not null && item.Child(SyntaxKind.Block) is { } block && block.Span.Start <= there.Start) {
            // A block keeps its names to itself, and one has no meaning before it.
            var word = System.Text.RegularExpressions.Regex.Escape(name);
            return there.Start <= here.Start && here.End <= item.Span.End
                && System.Text.RegularExpressions.Regex.IsMatch(source.Slice(there), $@"\b(let|var|for)\b[^=]*\b{word}\b|\(?\b{word}\b\)?\s*\{{|\b{word}\s*:");
        }
        return !(item.Tree is not null && item.Kind == SyntaxKind.Struct && item.Declared is { } of && problem.Contains(" has no member ", StringComparison.Ordinal) && !problem.StartsWith(item.TextOf(of) + " ", StringComparison.Ordinal));
    }

    /// <summary>The places that the parser lost, and the ends of lines where a word is missing that the checker misses first.</summary>
    readonly List<Span> lost;
    void LoseLine(Span of) {
        var end = source.Text.IndexOf('\n', of.End);
        lost.Add(new Span(of.Start, end < 0 ? source.Text.Length : end));
    }
    /// <summary>Whether anything here was refused or rests on what was, so that no function is run for a constant.</summary>
    bool Refused => diagnostics.Any || untold.Count > 0 || lost.Count > 0;
    /// <summary>The names whose own declaration the parser lost.</summary>
    HashSet<string> Headless => headless ??= [.. Unread()];
    HashSet<string>? headless;
    IEnumerable<string> Unread() => tree.Lost.Count == 0 ? [] : module.Syntax.Nodes.Concat(module.Syntax.All(SyntaxKind.Foreign).SelectMany(f => f.All(SyntaxKind.ForeignFunction))).Where(n => n.Declared is not null && new Span(n.Span.Start, n.Child(SyntaxKind.Block)?.Span.Start ?? n.Span.End) is var head && tree.Lost.Any(l => l.Start < head.End && head.Start < l.End))
        .Select(n => n.TextOf(n.Declared!.Value));
    Tree tree => module.Syntax.Tree;

    bool Doubtful(Span of) => flow.InDoubt.Any(v => Names(of, v.Name));

    /// <summary>Where a statement or a condition has something untold in it, what is known of its variables may be less than it would be.</summary>
    void Doubt(Syntax s, bool asks = true) {
        if (untold.Count == 0 && !IsBeside) {
            return;
        }
        var of = new HashSet<Variable>();
        void Walk(Syntax x) {
            if (x.Kind == SyntaxKind.Name) {
                if (Find(x.Text) is { } v) of.Add(v);
                // A name that is nothing was meant to be one of these.
                else if (asks && !declared.ContainsKey(x.Text) && Untold(x.Span)) of.UnionWith(Nearest.To(x.Text, locals.Keys) is { } near ? [locals[near]] : locals.Values);
            }
            foreach (var n in x.Nodes) if (n.Kind != SyntaxKind.Block) Walk(n);
        }
        Walk(s);
        foreach (var l in lost.Where(l => l.Start <= s.Span.End && s.Span.Start <= l.End)) {
            of.UnionWith(locals.Values.Where(v => Names(l, v.Name)));
        }
        if (s.Declared is { } made && Find(s.TextOf(made)) is { } own) of.Add(own);
        if (Untold(s.Span)) {
            flow.InDoubt.UnionWith(of);
            Missed(s);
        } else if (of.Any(flow.InDoubt.Contains)) {
            flow.InDoubt.UnionWith(of);
        }
    }

    /// <summary>
    /// What stands beside a mistake and was not looked at for it: a name that is nothing, and a call that is wrong by itself. What names something of its
    /// own for a part of it is passed over.
    /// </summary>
    void Missed(Syntax s) {
        foreach (var n in s.Nodes.Where(n => n.Kind is not (SyntaxKind.Block or SyntaxKind.For or SyntaxKind.Conditional))) {
            if (n.Kind is SyntaxKind.Name ? !naming.Contains(n.Span.Start) && Find(n.Text) is null && !declared.ContainsKey(n.Text) && !(s.Kind == SyntaxKind.Invoke && n.First == s.First) && !Language.Contains(n.Text)
                : n.Kind == SyntaxKind.Invoke && (n.Nodes[0] is { Kind: SyntaxKind.Name } callee ? functions.GetValueOrDefault(callee.Text)?.Result
                    : n.Nodes[0] is { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Name } from] } far && module.Imports.Contains(from.Text) ? doors.To(from.Text)?.Function(NameOf(far, 0) ?? "")?.Result : null) is not (null or Ty.Maybe)) {
                Unwrapped(() => Bind(n, null));
            }
            Missed(n);
        }
    }
    static Edit Replace(Span span, string text) => new(span, text);
    /// <summary>A fix that only makes the program check: it drops what the author wrote, or settles what the author has to, as the value where a range ends.</summary>
    static Edit Stand(Span span, string text) => new(span, text, Trust.Placeholder);
    static Edit Insert(int at, string text) => new(Span.At(at), text);
    static Edit StandAt(int at, string text) => Stand(Span.At(at), text);
    string Text(Span span) => source.Slice(span);

    bool Declare(string name, string what, Span span) {
        if (declared.TryGetValue(name, out var other)) {
            Error("N002", span, new($"'{name}' already names {other.What} here; names are distinct") { Name = other.What is "a local value" or "a parameter" ? null : name }, Replace(span, Fresh(name)));
            return false;
        }
        declared.Add(name, (what, span));
        return true;
    }

    /// <summary>The blocks that a module exports under their own names: a function of that name would stand for the block.</summary>
    bool Taken(string name, Span span) {
        if (name is not ("tick" or "migrate")) {
            return false;
        }
        Error("N002", span, $"'{name}' names a module's {name} block, and no function; names are distinct", Replace(span, Fresh(name)));
        return true;
    }

    string Fresh(string name) => Enumerable.Range(2, 1000).Select(n => name + n).First(n => !declared.ContainsKey(n));

    /// <summary>What a world gives for a number of a module: literals, and constants that modules export. Null where it was refused.</summary>
    internal static Seq<UInt128>? NumberOf(Syntax value, Ty type, string name, IReadOnlyDictionary<string, ModuleInterface> modules, Diagnostics diagnostics) {
        var c = new Checker(value, diagnostics, new Doors(modules, [.. modules.Keys]), null, null, null);
        foreach (var m in modules.Keys) {
            c.declared.Add(m, ("an import", default));
            c.module.Imports.Add(m);
        }
        // Where it lies outside, that is said in the world's words.
        if (c.ConstantExpression(value, type is Ty.Plain p ? p.Bare : type, $"'{name}'") is not { Type.IsUnknown: false } known) {
            return null;
        }
        var lanes = Lanes(known, type);
        if (type is Ty.Plain { Limits: { } within } of && lanes.Select(l => Literals.Value(of.Type.Element, l)).Where(n => n < within.Low || n > within.High).Select(n => (BigInteger?)n).FirstOrDefault() is { } outside) {
            string Said(BigInteger n) => Bounds.Spell(of.Type.Kind, n);
            c.Error("T002", value.Span, $"'{name}' takes {Said(within.Low)} to {Said(within.High)}, and this is {Said(outside)}", of.Type.IsVector ? Stand(value.Span, Zero(type)) : Stand(value.Span, Said(outside < within.Low ? within.Low : within.High)));
            return null;
        }
        return lanes;
    }

    /// <summary>Every lane of a constant, also of one that the source says once for all.</summary>
    static Seq<UInt128> Lanes(Expr known, Ty type) => Constants(known, type)[0] is var l && l.Count == type.Held!.Lanes ? l : Enumerable.Repeat(l[0], type.Held!.Lanes).ToArray();

    static Literal Literally(Ty type, Seq<UInt128> lanes) => new(type, lanes) {
        Range = type.Held!.IsFloat ? default : lanes.Select(l => Range.Exactly(Literals.Value(type.Held!.Element, l))).Aggregate((a, b) => a.Join(b)),
    };
    Seq<Seq<UInt128>>? given;

    /// <summary>Some value of a number's type: 0 where it has that.</summary>
    internal static Seq<UInt128> Least(Ty type) => Enumerable.Repeat(type.HasZero ? 0 : type is Ty.Enum e ? Literals.Bits(e.Whole, e.Values[0].Number) : Literals.Bits(type.Held!.Element, type.Domain.Low), type.Held!.Lanes).ToArray();

    // ---- the module's items

    void NeedsRaw(Span span, string what = "a bare address", string instead = "pass a view [T] or &[T] instead") {
        if (!module.Raw) {
            Error("E012", span, $"{what} requires a raw module; {instead}", Stand(Span.At(module.Syntax.Span.Start), "raw "));
        }
    }

    void Module() {
        var items = module.Syntax.Nodes;
        // Types and constants rest on each other whatever their order, so every name stands before any is made.
        foreach (var s in items.Where(i => i.Kind is SyntaxKind.Struct or SyntaxKind.Enum)) {
            if (s.Declared is { } n && Declare(s.TextOf(n), s.Kind == SyntaxKind.Struct ? "a struct" : "an enum", n.Span)) {
                module.Declarations.Add(s.TextOf(n), s);
            }
        }
        if (module.Declarations.GetValueOrDefault("State") is { Tree: not null } named && module.Syntax.Child(SyntaxKind.State) is not null) {
            Error("N002", named.Declared!.Value.Span, "State is what this module keeps in its state block, for others that ask it too; give the struct another name", Replace(named.Declared!.Value.Span, "State2"));
        }
        foreach (var s in items.Where(i => i.Kind == SyntaxKind.Constant)) {
            if (s.Declared is { } n && Declare(s.TextOf(n), "a constant", n.Span)) {
                constants.Add(s.TextOf(n), s);
            }
        }
        foreach (var i in items) {
            Declaration(i);
        }
        foreach (var name in module.Declarations.Keys) {
            if (Own(name, default) is Ty.Record r) {
                module.Structs[name] = r;
            }
        }
        foreach (var name in constants.Keys.ToList()) {
            Constant(name, constants[name].Span);
        }
        for (var i = 0; i < module.Numbers.Count; i++) {
            var (v, _) = module.Numbers[i];
            if (items.First(s => s.Kind == SyntaxKind.Input && s.Token(TokenKind.Name, 1)?.Span == v.Span) is { Nodes: [_, var start] }
                && ConstantExpression(start, v.Type, $"what '{v.Name}' is where the world gives nothing") is { Type.IsUnknown: false } known) {
                module.Numbers[i] = (v, Lanes(known, v.Type));
            }
        }
        State(items);
        foreach (var g in generics.Values) {
            Checked(g);
            diagnostics.AddRange(g.Problems);
            // Others may call it for any of its types.
            foreach (var k in g.Syntax.Exported && g.Problems.Count == 0 ? g.Kinds.Where(g.Fit.Contains) : []) {
                Version(g, k);
            }
        }
        // Keep fields and inputs in Find for out-of-reach diagnostics, but reserve their names only where they are in scope.
        foreach (var field in module.Fields.Select(f => f.Variable).Concat(module.Inputs).Concat(module.Numbers.Select(n => n.Variable))) {
            declared.Remove(field.Name);
        }
        foreach (var f in module.Functions.ToList()) {
            Function(f);
        }
        Once(items, SyntaxKind.Entry, "entry", Entry);
        foreach (var field in module.Fields) {
            declared.Add(field.Variable.Name, ("a state field visible", field.Variable.Span));
        }
        foreach (var input in module.Inputs.Concat(module.Numbers.Select(n => n.Variable))) {
            declared.Add(input.Name, ("an input visible", input.Span));
        }
        Once(items, SyntaxKind.Begin, "begin", s => {
            if (functions.TryGetValue("begin", out var taken)) {
                Error("N002", taken.Syntax.Declared!.Value.Span, "'begin' names this module's begin block; names are distinct", Replace(taken.Syntax.Declared!.Value.Span, Fresh("begin")));
            }
            module.Begin = Simulated(s, "begin");
        });
        Once(items, SyntaxKind.Tick, "tick", s => module.Tick = Simulated(s, "tick"));
        if (examples) {
            // An example sees neither state nor inputs, and what it makes of them begins as the begin has it.
            var seen = declared.Where(d => module.Fields.Any(f => f.Variable.Name == d.Key) || module.Inputs.Any(i => i.Name == d.Key)).ToList();
            seen.ForEach(d => declared.Remove(d.Key));
            Examples(items);
            seen.ForEach(d => declared[d.Key] = d.Value);
        }
        Once(items, SyntaxKind.Migrate, "migrate", Migrate);
        foreach (var pass in items.Where(i => i.Kind == SyntaxKind.Pass)) {
            Pass(pass);
        }
        Versions();
        Exports();
        Effects();
    }

    /// <summary>The slice has one of each; a second is refused rather than one silently winning.</summary>
    void Once(List<Syntax> items, SyntaxKind kind, string what, Action<Syntax> check) {
        var all = items.Where(i => i.Kind == kind).ToList();
        foreach (var extra in all.Skip(1)) {
            Error("N003", extra.Span, $"a module has one {what}, and this one already has it", Stand(extra.Span, ""));
        }
        if (all.Count > 0) {
            check(all[0]);
        }
    }

    void Declaration(Syntax s) {
        Token? Name(int nth) => s.Token(TokenKind.Name, nth);
        switch (s.Kind) {
            case SyntaxKind.Import when Name(1) is { } n && module.Syntax.All(SyntaxKind.Input).Any(i => OwnerOf(module.Syntax, i)?.Name == s.TextOf(n)):
                Error("N002", s.Span, $"an input already brings in '{s.TextOf(n)}'; remove the import", Replace(s.Span, ""));
                break;
            case SyntaxKind.Import when Name(1) is { } n:
                if (Declare(s.TextOf(n), "an import", n.Span) && doors.To(s.TextOf(n)) is null && !broken.Contains(s.TextOf(n))) {
                    var near = doors.Near(s.TextOf(n), k => k != module.Name && !declared.ContainsKey(k));
                    Error("N004", n.Span, new($"no module is named '{s.TextOf(n)}'" + (near is null ? Further : "")) { Name = s.TextOf(n) }, near is null ? Stand(s.Span, "") : Replace(n.Span, near));
                }
                module.Imports.Add(s.TextOf(n));
                break;
            case SyntaxKind.Input when Name(1) is { } n: {
                var asked = OwnerOf(module.Syntax, s);
                if (asked is { } owner && !declared.ContainsKey(owner.Name)) {
                    declared.Add(owner.Name, ("an import", owner.Span));
                    module.Imports.Add(owner.Name);
                }
                var type = asked is not null ? Asked(s.Nodes[0]) : s.Nodes.Count > 0 ? Stored(s.Nodes[0]) : Ty.Unknown;
                if (type is Ty.Plain { IsUnknown: false } or Ty.Enum { Holds: false, Optional: false }) {
                    if (Declare(s.TextOf(n), "an input", n.Span)) {
                        if (given is { } all) {
                            constants.Add(s.TextOf(n), s);
                            constantValues.Add(s.TextOf(n), Literally(type is Ty.Plain p ? p.Bare : type, all[module.Numbers.Count]));
                        }
                        module.Numbers.Add((new Variable(s.TextOf(n), type, VariableKind.Number, n.Span, module.Numbers.Count), null));
                    }
                    break;
                }
                if (s.Nodes.Count > 1) {
                    Error("T009", s.Nodes[1].Span, $"only a number begins as something where the world gives none; '{s.TextOf(n)}' is given a seat or an instance", Replace(new Span(s.Nodes[0].Span.End, s.Span.End), ""));
                }
                if (type is Ty.Owner) {
                } else if (!type.IsUnknown && !type.IsSeat) {
                    Error("T009", s.Nodes[0].Span, $"an input is a module to ask, what a seat gives, a struct without arrays that is zeros at rest, or places for several, [T?; 4], or a number, a bool or an enum that the world gives; {type} is none of them", Stand(s.Span, ""));
                    type = Ty.Unknown;
                }
                if (Declare(s.TextOf(n), "an input", n.Span)) {
                    module.Inputs.Add(new Variable(s.TextOf(n), type, VariableKind.Input, n.Span, module.Inputs.Count));
                }
                break;
            }
            case SyntaxKind.Cell when Name(1) is { } n:
                NeedsRaw(s.Span, "a cell", "keep data in state or a stack buffer instead");
                if (Declare(s.TextOf(n), "a cell", n.Span)) {
                    module.Cells.Add(s.TextOf(n));
                }
                break;
            case SyntaxKind.Function: {
                if (s.Declared is { } again && functions.TryGetValue(s.TextOf(again), out var first) && Floats(s) && !Floats(first.Syntax) && !functions.ContainsKey(first.Name + FunctionSymbol.Float)) {
                    var form = new FunctionSymbol(first.Name + FunctionSymbol.Float, s) { Exported = s.Exported, Effect = Effect.Gpu };
                    Header(form);
                    if (!form.Parameters.Select(p => p.Name).SequenceEqual(first.Parameters.Select(p => p.Name))) {
                        var absent = first.Parameters.Select(p => p.Name).Except(form.Parameters.Select(p => p.Name)).FirstOrDefault();
                        unlike[first.Name] = [.. form.Parameters.Concat(first.Parameters).Select(p => p.Name)];
                        Error("T033", again.Span, new($"this is the float form of '{first.Name}', so a call has to fit both: it takes {string.Join(", ", first.Parameters.Select(p => p.Name))}") { Name = absent }, Stand(s.Span, ""));
                    }
                } else if (s.Declared is { } n && !Taken(s.TextOf(n), n.Span) && Declare(s.TextOf(n), "a function", n.Span)) {
                    if (s.Child(SyntaxKind.Where) is { } group) {
                        Generic(s, group, s.TextOf(n));
                        break;
                    }
                    Header(new FunctionSymbol(s.TextOf(n), s) { Exported = s.Exported });
                }
                break;
            }
            case SyntaxKind.Foreign:
                NeedsRaw(s.Span, "foreign code", "import a module with a view-based API instead");
                Foreign(s);
                break;
        }
    }

    // ---- structs, enums and sets

    /// <summary>A type of the language's or of this module's, by its name alone; one declared and not yet made is made now.</summary>
    Ty? Own(string name, Span use) {
        if (ChosenBy(name) is { } version) {
            return version;
        }
        if (types.TryGetValue(name, out var made)) {
            return made;
        }
        if (!module.Declarations.TryGetValue(name, out var s)) {
            return null;
        }
        if (!making.Add(name)) {
            Error("N006", use, $"struct '{name}' holds itself, so it has no size; keep a ptr to it", Replace(use, "ptr"));
            return Ty.Unknown;
        }
        made = s.Kind == SyntaxKind.Struct ? Struct(s, name) : Numbered(s, name);
        making.Remove(name);
        return types[name] = made;
    }

    Ty.Record Struct(Syntax s, string name) {
        var members = new List<Ty.Member>();
        long end = 0;
        var align = 1;
        foreach (var m in s.All(SyntaxKind.Member)) {
            if (m.Token(TokenKind.Name) is not { } mn || m.Nodes.Count == 0) {
                continue;
            }
            var type = Stored(m.Nodes[0], field: true);
            if (!type.IsBroken) {
                var (size, a) = Measure.Of(type.InMemory(), LayoutRule.State);
                align = Math.Max(align, a);
                var next = ((end + a - 1) / a * a) + size;
                if ((next + align - 1) / align * align > int.MaxValue) {
                    Error("R008", m.Nodes[0].Span, $"struct '{name}' exceeds {int.MaxValue} bytes", Stand(m.Nodes[0].Span, "u8"));
                    type = Ty.Unknown;
                } else {
                    end = next;
                }
            }
            if (members.Any(x => x.Name == m.TextOf(mn))) {
                Error("N002", mn.Span, $"'{m.TextOf(mn)}' already names a member of '{name}'; names are distinct", Replace(mn.Span, m.TextOf(mn) + "2"));
            } else {
                members.Add(new Ty.Member(m.TextOf(mn), type, EarlierNames(m)) { Start = Begin(m, type, m.TextOf(mn)) });
            }
        }
        if (members.Count == 0) {
            Error("T010", s.Declared!.Value.Span, $"struct '{name}' has no members", StandAt(s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End, " value: i32 "));
        }
        return new Ty.Record(name, members.ToArray(), Lineages(s, SyntaxKind.Member, members.Select(m => m.Name), "a member").Select(r => r.Name).ToArray(), "");
    }

    /// <summary>What a member says that it begins as.</summary>
    Seq<Seq<UInt128>>? Begin(Syntax m, Ty type, string name) {
        if (m.Nodes.Skip(1).Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault() is not { } value || type.IsBroken) {
            return null;
        }
        if (type is Ty.Array { HoldsStream: false } array) {
            if (Elements(value, array, $"the default of '{name}'") is { } elements) {
                return elements;
            }
            if (value.Text == "0" && array.HasZero) {
                return new(array.Flat.Element.Starts.ToArray());
            }
            Error("A004", value.Span, AsElements(array), Begins(array) is { } listed ? Stand(value.Span, listed) : Stand(m.Nodes[0].Span, "u32"));
            return new(array.Flat.Element.Starts.ToArray());  // it was said, though not so that it counts
        }
        if (type.InPlace || type.Held is null && type is not (Ty.Record or Ty.Enum)) {
            Error("A004", value.Span, type.InPlace ? $"{type} holds an array or a stream, which begins as its elements do" : $"{type} names memory, which no default has", Stand(new Span(m.Nodes[0].Span.End, value.Span.End), ""));
            return null;
        }
        return ConstantExpression(value, type, $"the default of '{name}'") is { Type.IsUnknown: false } known ? new Seq<Seq<UInt128>>(Constants(known, type)) : null;
    }

    /// <summary>
    /// What an array begins as, leaf by leaf: each element as a list or a formula says, or all as the one name of their enum. Null where the source
    /// says it in neither way.
    /// </summary>
    Seq<Seq<UInt128>>? Elements(Syntax v, Ty.Array array, string what) {
        if (v.Kind != SyntaxKind.List) {
            var each = array.Flat.Element;
            return each is Ty.Enum { Set: false } ? new(Constants(ConstantExpression(v, each, what), each)) : null;
        }
        if (array.Element is not { InPlace: false } element) {
            return null;
        }
        var listed = Listed(v.Nodes, element, array.Count, what);
        if (!Untold(v.Span) && (listed.Length > array.Count || listed.Length < array.Count && !element.Begins)) {
            Error("T016", v.Span, $"{what} is for {array.Count} elements, and {listed.Length} are written" + (listed.Length > array.Count ? "" : $"; write them all{(element is Ty.Record ? $", or let {element} say what each of its members begins as" : "")}"), Stand(v.Span, Listing(array)));
        }
        return new([.. listed.Take(array.Count).SelectMany(e => e), .. Enumerable.Repeat(element.Starts.ToArray(), Math.Max(0, array.Count - listed.Length)).SelectMany(e => e)]);
    }

    static string AsElements(Ty.Array array) => array.Element.InPlace && !array.HasZero
        ? $"{array} cannot begin as 0, and what lies in an array in an array is not listed; make the inner one a member of a struct, which says what it begins as"
        : $"{array} begins as 0, every byte of it zero" + (array.Element.InPlace ? "" : $", or as {Listing(array)} says");

    /// <summary>What a fix writes as an array's beginning, or null where nothing that can be written is one.</summary>
    static string? Begins(Ty.Array array) => array.Element.InPlace && !array.HasZero && array.Flat.Element is not Ty.Enum { Set: false } ? null : Listing(array);

    /// <summary>An array's beginning as the source writes it: what a fix puts where any will do.</summary>
    static string Listing(Ty.Array array) => array.Flat.Element is Ty.Enum { Set: false } each ? Zero(each)
        : array.Element.InPlace ? "0" : array.Count > 8 ? $"[for i in 0..{array.Count} {{ {Zero(array.Element)} }}]" : $"[{string.Join(", ", Enumerable.Repeat(Zero(array.Element), array.Count))}]";

    /// <summary>The earlier names with empty brackets behind them.</summary>
    Seq<string> BareNames(Syntax item) => item.Child(SyntaxKind.Lineage) is { } l
        ? l.All(SyntaxKind.Name).Where(x => x.Text.Length > 0 && Text(new Span(x.Span.End, l.Span.End)).TrimStart().StartsWith('(')).Select(x => x.Text).ToArray() : Seq<string>.Empty;

    static Seq<string> EarlierNames(Syntax item) => item.Child(SyntaxKind.Lineage) is { } l ? l.All(SyntaxKind.Name).Select(x => x.Text).Where(x => x.Length > 0).ToArray() : Seq<string>.Empty;

    /// <summary>
    /// Names are never reused in what memory keeps (spec/layout.md §5): those that stand, their earlier ones and the retired
    /// are all distinct. Gives the retired ones.
    /// </summary>
    List<(string Name, Span Span)> Lineages(Syntax block, SyntaxKind item, IEnumerable<string> names, string what) {
        var keys = names.ToDictionary(n => n, _ => what, StringComparer.Ordinal);
        foreach (var f in block.Nodes.Where(n => n.Kind == item || n.Kind == SyntaxKind.Retired)) {
            if (f.Child(SyntaxKind.Lineage) is not { } lineage) {
                continue;
            }
            foreach (var n in lineage.All(SyntaxKind.Name).Where(n => n.Span.Length > 0)) {
                if (keys.TryGetValue(n.Text, out var other)) {
                    Error("F001", n.Span, $"'{n.Text}' is {other} here, so it cannot also be an earlier name; a name belongs to one for good", Stand(lineage.Span, ""));
                } else {
                    keys.Add(n.Text, $"the earlier name of '{NameOf(f, f.Kind == SyntaxKind.Retired ? 1 : 0)}'");
                }
            }
        }
        var retired = new List<(string, Span)>();
        foreach (var r in block.All(SyntaxKind.Retired)) {
            // An enum's retired value stands alone, with its number; fields and members are listed.
            var gone = item == SyntaxKind.EnumValue ? new[] { r.Token(TokenKind.Name, 1)?.Span ?? default } : r.All(SyntaxKind.Name).Select(n => n.Span);
            foreach (var span in gone.Where(n => n.Length > 0)) {
                if (keys.TryGetValue(Text(span), out var other)) {
                    Error("F002", span, $"'{Text(span)}' is retired and also {other}; what takes a retired name again is the same one again, so leave 'retired {Text(span)}' out", Stand(r.Span, ""));
                } else {
                    keys.Add(Text(span), "a retired name");
                    retired.Add((Text(span), span));
                }
            }
        }
        return retired;
    }

    /// <summary>
    /// An enum or a set: a whole type and a number for each name, stated, since memory, other modules and what runs now hold
    /// the number. Two names of one number would be one value, so each has its own, the retired ones too.
    /// </summary>
    Ty.Enum Numbered(Syntax s, string name) {
        var set = s.TextOf(s.Token(TokenKind.Name, s.Exported ? 1 : 0)!.Value) == "set";
        var (word, whole) = (set ? "set" : "enum", PType.U32);
        var numbered = set || ResultNode(s) is not null;
        if (!numbered) {
            return Closed(s, name);
        }
        if (ResultNode(s) is { } typed) {
            var type = Type(typed);
            if (type is Ty.Plain { Limits: null } && type.Scalar is { IsInt: true, Width: <= 64 } w) {
                whole = w;
            } else if (!type.IsUnknown) {
                Error("T027", typed.Span, $"{word} '{name}' is over {type}; its numbers are one of i8 to i64 or u8 to u64", Stand(typed.Span, "u32"));
            }
        }
        var (number, full) = (new Ty.Plain(whole), Range.Of(whole));
        var holders = new Dictionary<BigInteger, string>();
        BigInteger? clash = null;
        var (values, gone) = (new List<Ty.Value>(), new List<Ty.Value>());
        BigInteger Free() {
            // A set's next name is its next bit.
            var n = holders.Keys.DefaultIfEmpty(-1).Max() + 1;
            n = set && n > 1 ? BigInteger.One << (int)(n - 1).GetBitLength() : n;
            return n <= full.High ? n : Enumerable.Range(0, holders.Count + 1).Select(i => (BigInteger)i).First(i => !holders.ContainsKey(i));
        }
        foreach (var v in s.Nodes.Where(v => v.Kind is SyntaxKind.EnumValue or SyntaxKind.Retired)) {
            var retired = v.Kind == SyntaxKind.Retired;
            if (v.Token(TokenKind.Name, retired ? 1 : 0) is not { } n) {
                continue;
            }
            var text = v.TextOf(n);
            if (retired && !set) {
                Gone(v, text);
                continue;
            }
            if (!retired && values.Any(x => x.Name == text)) {
                Error("N002", n.Span, $"'{text}' already names a value of '{name}'; names are distinct", Replace(n.Span, text + "2"));
                continue;
            }
            BigInteger? stated = null;
            if (v.Nodes.Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault() is { } at) {
                if (ConstantExpression(at, number, $"the number of '{text}'") is Literal { Type.IsUnknown: false } l) {
                    stated = l.Range.Low;
                    if (holders.TryGetValue(l.Range.Low, out var other)) {
                        // One number too many moves all that follow it.
                        var follows = clash == l.Range.Low - 1;
                        clash = l.Range.Low;
                        if (!follows) Error("T028", at.Span, $"'{other}' has the number {l.Range.Low} already, and each name has its own", Stand(at.Span, $"{Free()}"));
                        stated = null;
                    }
                }
            } else {
                Error("A003", n.Span, set ? $"'{text}' needs its number, which memory and other modules hold for it" : $"'{text}' needs its number, for '{name}' is made of numbers from outside; an enum without a type has none", Insert(n.End, $" = {Free()}"));
            }
            var value = new Ty.Value(text, stated ?? Free(), EarlierNames(v));
            holders.TryAdd(value.Number, text);
            (retired ? gone : values).Add(value);
        }
        if (values.Count == 0) {
            Error("T010", s.Declared!.Value.Span, $"{word} '{name}' has no names", Insert(s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End, " none = 0 "));
            values.Add(new Ty.Value("none", 0, Seq<string>.Empty));
        }
        Lineages(s, SyntaxKind.EnumValue, values.Select(v => v.Name), "a value");
        static Seq<Ty.Value> Sorted(List<Ty.Value> list) => list.OrderBy(v => v.Number).ToArray();
        return new Ty.Enum(name, whole, set, Sorted(values), Sorted(gone), "") { Numbered = !set };
    }

    /// <summary><c>enum At { shelf body deck }</c>: names and no numbers. In memory each is its place in the list, in one byte, which an edit of the list carries over.</summary>
    Ty.Enum Closed(Syntax s, string name) {
        var values = new List<Ty.Value>();
        foreach (var v in s.Nodes.Where(v => v.Kind is SyntaxKind.EnumValue or SyntaxKind.Retired)) {
            if (v.Token(TokenKind.Name, v.Kind == SyntaxKind.Retired ? 1 : 0) is not { } n) {
                continue;
            }
            var text = v.TextOf(n);
            if (v.Kind == SyntaxKind.Retired) {
                Gone(v, text);
                continue;
            }
            var value = new Ty.Value(text, values.Count, EarlierNames(v)) { Bare = BareNames(v) };
            if (v.Nodes.Where(x => IsType(x.Kind)).Select(x => (Syntax?)x).FirstOrDefault() is { } typed) {
                value = Holding(value, v, typed, name);
            } else if (v.Nodes.Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault() is { } number) {
                Error("T028", number.Span, $"the names of '{name}' have no numbers; where something outside gives them, say their type, 'enum {name}: u32'", Stand(new Span(n.End, number.Span.End), ""));
            }
            if (values.Any(x => x.Name == text)) {
                Error("N002", n.Span, $"'{text}' already names a value of '{name}'; names are distinct", Replace(n.Span, text + "2"));
            } else if (values.Count == 256) {
                Error("T010", n.Span, $"enum '{name}' has more than 256 names", Stand(v.Span, ""));
                break;
            } else {
                values.Add(value);
            }
        }
        if (values.Count == 0) {
            Error("T010", s.Declared!.Value.Span, $"enum '{name}' has no names", Insert(s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End, " none "));
            values.Add(new Ty.Value("none", 0, Seq<string>.Empty));
        }
        Lineages(s, SyntaxKind.EnumValue, values.Select(v => v.Name), "a value");
        return new Ty.Enum(name, PType.Of(Kind.U8), false, values.ToArray(), Seq<Ty.Value>.Empty, "");
    }

    /// <summary>A name with what it holds, <c>deck(u8 in 0..4 = 1)</c>: one value of a kind that state can have.</summary>
    Ty.Value Holding(Ty.Value value, Syntax v, Syntax typed, string name) {
        var of = Stored(typed, field: true);
        if (of.IsBroken) {
            return value;
        }
        if (!of.IsKept) {
            Error("T039", typed.Span, $"'{value.Name}' holds one value of a kind that state can have, a number, a vector, a bool, an enum or a struct of them, and this is {of}", Stand(typed.Span, "u32"));
            return value;
        }
        var given = v.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault();
        var start = given is { } g && ConstantExpression(g, of, $"what '{value.Name}' begins with") is { Type.IsUnknown: false } known ? new Seq<Seq<UInt128>>(Constants(known, of)) : of.Starts.ToArray();
        return value with { Of = of, Start = start, Begins = given is not null || of.Begins };
    }

    /// <summary>A name that an enum no longer has: what holds it has to be something.</summary>
    void Gone(Syntax v, string text) => Error("F002", v.Span, $"an enum has only the names that stand in it, and what is '{text}' in a running world has to be another one; say which, as in 'other from {text}'", Stand(v.Span, ""));

    // ---- what other modules see, and what this one sees of them

    /// <summary>The types and constants the module exports. What one rests on is exported too, or an importer could not say what it has.</summary>
    void Exports() {
        foreach (var (name, s) in module.Declarations.Where(d => d.Value.Exported)) {
            if (types.GetValueOrDefault(name) is not { IsUnknown: false } made) {
                continue;
            }
            foreach (var m in s.All(SyntaxKind.Member).Where(m => m.Nodes.Count > 0)) {
                Rests(Stored(m.Nodes[0], field: true), m.Nodes[0].Span, $"struct '{name}' is exported, and its member");
            }
            foreach (var held in (made as Ty.Enum)?.Values.Where(v => v.Of is not null) ?? []) {
                Rests(held.Of!, s.Declared!.Value.Span, $"enum '{name}' is exported, and what its '{held.Name}' holds");
            }
            module.Types[name] = made.Homed(module.Name);
        }
        if (module.Syntax.Child(SyntaxKind.State) is { Exported: true } block && OwnState() is { IsBroken: false } state) {
            foreach (var f in block.All(SyntaxKind.Field).Where(f => f.Nodes.Count > 0)) {
                Rests(Quiet().Stored(f.Nodes[0], field: true), f.Nodes[0].Span, "state is exported, and its field");
            }
            module.Types["State"] = state.Homed(module.Name);
        }
        foreach (var (name, s) in constants.Where(c => c.Value.Exported && c.Value.Nodes.Count > 1)) {
            var table = tables.GetValueOrDefault(name);
            var type = Type(s.Nodes[0]);
            Rests(type, s.Nodes[0].Span, $"constant '{name}' is exported, and it");
            var values = table?.Values;
            if (wide.TryGetValue(name, out var rows)) {
                values = Enumerable.Range(0, rows.Count).SelectMany(rows.At).ToArray();
            } else if (constantValues.GetValueOrDefault(name) is { Type.IsUnknown: false } value && IsConstant(value)) {
                values = Constants(value, type).SelectMany(l => l).ToArray();
            }
            if (values is not null) {
                module.Constants[name] = new InterfaceConstant(name, type.Homed(module.Name), values);
            }
        }
        foreach (var f in module.Functions.Where(Crosses)) {
            foreach (var p in f.Parameters.Where(p => p.Type is not Ty.Ref)) {
                Rests(p.Type, p.Span, $"'{f.Of?.Name ?? f.Name}' is exported, and its parameter");
            }
            Rests(f.Result, ResultNode(f.Syntax)?.Span ?? default, $"'{f.Of?.Name ?? f.Name}' is exported, and its result");
        }
    }

    /// <summary>Whether others see a function. One for several types is asked for the first of them, since all take and give the same but for that.</summary>
    static bool Crosses(FunctionSymbol f) => f.Exported || f.Of is { Syntax.Exported: true } g && f.Chosen!.Value.Kind == g.Kinds.First(g.Fit.Contains);

    /// <summary>Refuses an export that rests on a type of this module's that is not exported.</summary>
    void Rests(Ty type, Span span, string what) {
        while (type is Ty.Array or Ty.Table or Ty.View or Ty.Maybe or Ty.Enum { Optional: true }) {
            type = type switch { Ty.Enum e => e.Some.Of!, Ty.Array a => a.Element, Ty.Table t => t.Element, Ty.View v => v.Element, _ => ((Ty.Maybe)type).Of };
        }
        var name = type switch { Ty.Record { Home: "" } r => r.Name, Ty.Enum { Home: "" } e => e.Name, _ => null };
        if (name is not null && module.Declarations.TryGetValue(name, out var s) && !s.Exported) {
            Error("T029", span, $"{what} is of type {name}, which is not; export it as well", Insert(s.Span.Start, "export "));
        }
    }

    /// <summary>Whether its own text imports a module of this name.</summary>
    bool IsImport(string name) => module.Imports.Contains(name);

    /// <summary>
    /// The interface <paramref name="name"/> imports, or null with the reason told: it is no module, or one this module does
    /// not import. One that did not check says nothing, since its own errors are told.
    /// </summary>
    Doors.Door? Imported(string name, Span span, Edit instead) {
        if (doors.To(name) is { } door) {
            return door;
        }
        if (broken.Contains(name) && ImportsOf(module.Syntax).Any(i => i.Name == name)) {
            return null;
        }
        if (doors.Has(name) && name != module.Name && !declared.ContainsKey(name)) {
            var header = module.Syntax.Has("implements") ? module.Syntax.Token(TokenKind.Name, 3) : module.Syntax.Token(TokenKind.Name, 1);
            Error("N001", span, new($"'{name}' is a module this one does not import") { Name = name }, Insert(header?.End ?? module.Syntax.Span.Start, $"\nimport {name}"));
            return null;
        }
        var near = doors.NearImport(name);
        Error("N001", span, new($"nothing this module imports is named '{name}'" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, near is null ? instead : Replace(span, near));
        return null;
    }

    /// <summary>What a module does not export, with what its exports are near to.</summary>
    Expr NotExported(Doors.Door face, string name, Span span, string what, Edit instead) {
        if (face.Refused(name)) {
            untold.Add(span);
            return UnknownValue;
        }
        var near = Nearest.To(name, face.Names);
        return Bad("N010", span, new($"module '{face.Module}' exports no {what} '{name}'" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, near is null ? instead : Replace(span, near));
    }

    static bool Floats(Syntax function) => function.Child(SyntaxKind.Parameters) is { } p
        && Enumerable.Range(p.First, p.End - p.First).Select(p.Tree.TokenAt).Any(t => t.Kind == TokenKind.Name && p.Tree.Source.Text.AsSpan(t.Start, t.Length) is "float32" or "float32x2" or "float32x3" or "float32x4");

    /// <summary>Reads a function's parameters and result, and adds it to the module.</summary>
    void Header(FunctionSymbol f) {
        foreach (var p in f.Syntax.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) {
            if (p.Token(TokenKind.Name) is { } n && p.Nodes.Count > 0) {
                var type = Viewed(p.Nodes[^1], true) ?? (p.Nodes[^1].Kind == SyntaxKind.ReferenceType ? Reference(p.Nodes[^1]) : p.Nodes[^1] is { Kind: SyntaxKind.NamedType } m && !module.Declarations.ContainsKey(m.Text) && module.Imports.Contains(m.Text) ? Asked(m) : Type(p.Nodes[^1]));
                if (type is Ty.Table) {
                    Error("T011", p.Nodes[^1].Span, "a table is a constant and cannot be passed; pass an element, or name the table in the function", Stand(p.Nodes[^1].Span, "u32"));
                    type = Ty.Unknown;
                } else if (type.InPlace) {
                    Error("T011", p.Nodes[^1].Span, $"{type} contains an array or stream, so it is reached in place; take a reference to it", Replace(p.Nodes[^1].Span, $"&{type}"));
                    type = Ty.Unknown;
                }
                var pname = p.TextOf(n);
                if (f.Parameters.Any(x => x.Name == pname)) {
                    var fresh = Enumerable.Range(2, 1000).Select(k => pname + k).First(k => !declared.ContainsKey(k) && f.Parameters.All(x => x.Name != k));
                    Error("N002", n.Span, $"'{pname}' already names a parameter of {FunctionSymbol.Said(f.Name)}; names are distinct", Replace(n.Span, fresh));
                    misnamed.Add(n.Span);
                    pname = fresh;
                }
                f.Parameters.Add(new Variable(pname, type, VariableKind.Parameter, n.Span, f.Parameters.Count));
            }
        }
        if (ResultNode(f.Syntax) is { } r) {
            var maybe = r.Kind == SyntaxKind.MaybeType;
            var plain = Ended(f, maybe ? r.Nodes[0] : r) ?? Type(maybe ? r.Nodes[0] : r);
            f.Result = maybe ? new Ty.Maybe(plain) : plain;
            var (returned, span) = maybe ? (((Ty.Maybe)f.Result).Of, r.Nodes[0].Span) : (f.Result, r.Span);
            if (returned.InPlace) {
                Error("T011", span, $"{returned} contains an array or stream, so it is reached in place and not returned; take a reference to where it goes", Stand(span, "u32"));
                f.Result = maybe ? new Ty.Maybe(Ty.Unknown) : Ty.Unknown;
            }
            if (returned is Ty.Table) {
                Error("T011", span, "a table is a constant and cannot be returned", Stand(span, "u32"));
                f.Result = maybe ? new Ty.Maybe(Ty.Unknown) : Ty.Unknown;
            }
        }
        if (Lost(new Span(f.Syntax.Span.Start, f.Syntax.Child(SyntaxKind.Block)?.Span.Start ?? f.Syntax.Span.End))) {
            f.Result = Ty.Unknown;
        }
        foreach (var (type, span) in f.Parameters.Select(p => (p.Type, p.Span)).Append((f.Result, f.Syntax.Span))) {
            Touch(type, span, f);
        }
        if (functions.TryAdd(f.Name, f)) {
            module.Functions.Add(f);
        }
    }

    static bool IsLength(Syntax s) => s.Kind == SyntaxKind.Invoke && s.Nodes[0].Text == "length" && ArgumentsOf(s) is [_];

    /// <summary><c>u64 in 0..length(items)</c> and <c>u32 in 0..n</c>: a result that ends at a parameter of its own function. Null where it is any other type.</summary>
    Ty? Ended(FunctionSymbol f, Syntax s) {
        if (s.Kind != SyntaxKind.RangedType || s.Nodes is not [var number, var first, var last]) {
            return null;
        }
        var length = IsLength(last);
        var named = length ? ArgumentsOf(last)[0].Value : last;
        var at = named.Kind == SyntaxKind.Name ? f.Parameters.FindIndex(p => p.Name == named.Text) : -1;
        if (at < 0 || constants.ContainsKey(named.Text)) {
            return null;
        }
        if (Type(number) is not Ty.Plain { IsWhole: true } type || (length ? type != Ty.U64 || f.Parameters[at].Type is not Ty.View { Count: null } : f.Parameters[at].Type.Pir != type.Type)) {
            Error("T035", s.Span, $"a result that is a whole number ends at a parameter of the same type, and a u64 also at the length of a view [T]; {named.Text} is {f.Parameters[at].Type}", Stand(s.Span, number.Text));
            return Ty.Unknown;
        }
        if (ConstantExpression(first, type, "a range end") is not Literal { Type.IsUnknown: false } low) {
            return Ty.Unknown;
        }
        f.End = new((byte)at, length, (byte)(s.Token(TokenKind.Inclusive) is null ? 1 : 0));
        var all = Range.Of(type.Type);
        return low.Range.Low == all.Low ? type : new Ty.Plain(type.Type, new Bounds(low.Range.Low, all.High) { Written = $" in {first.Text}.." });
    }

    internal static Syntax? ResultNode(Syntax s) =>
        s.Nodes.FirstOrDefault(n => IsType(n.Kind)) is { Tree: not null } type ? type : null;

    /// <summary>An operation that no GPU has, or that they do not all answer alike: refused in a shader, and in what one calls.</summary>
    void Outside(Span at, string what, Edit fix) {
        if (where == Where.Shader) {
            Error("E003", at, $"a shader has no {what}", fix);
        }
        current.OutsideGpu ??= (at, $"a {what}");
    }

    void Touch(Ty type, Span span, FunctionSymbol f) {
        // A view answers for the address in it, so that holding one is no node's work, and so does a reference, but in a raw module:
        // what that reads other threads may write, so it keeps its order (spec/pir.md §3.4).
        var refers = type is Ty.Ref or Ty.Owner && !module.Raw;
        if (refers || type.HoldsView || type is Ty.Maybe { Of.HoldsView: true }) {
            f.Effect |= Effect.Sim;
        }
        var viewed = (type as Ty.Maybe)?.Of ?? type;
        viewed = viewed is Ty.View || viewed is Ty.Record { HoldsView: true } r && !r.Members.Any(m => !m.Type.HoldsView && m.Type.Parts.Any(p => p.Kind == Kind.Ptr)) ? viewed : null;
        foreach (var leaf in type.Leaves) {
            if (leaf.IsFloat) {
                f.Effect |= Effect.Floats;
            }
            if (leaf.Kind == Kind.Ptr && viewed is null && !refers) {
                f.Node ??= "it holds an address";
            }
            if (leaf.Kind is not (Kind.Bool or Kind.I32 or Kind.U32 or Kind.Float32 or Kind.Float16)) {
                f.OutsideGpu ??= (span, leaf.ToString());
            }
        }
    }

    void Foreign(Syntax s) {
        var conventionToken = s.Token(TokenKind.Name, 1);
        var text = conventionToken is { } ct ? s.TextOf(ct) : "";
        var convention = text switch { "win64" => Convention.Win64, "puck" => Convention.Puck, "c" => Convention.C, _ => Convention.SysV };
        if (conventionToken is { } bad && text is not ("win64" or "sysv" or "c" or "puck")) {
            Error("N005", bad.Span, $"'{text}' is not a calling convention; they are c, win64, sysv and puck", Replace(bad.Span, Nearest.To(text, ["win64", "sysv", "c", "puck"]) ?? "win64"));
        }
        var library = s.Token(TokenKind.String)?.Value;
        if (!reachesOs && convention is Convention.SysV or Convention.Win64 && conventionToken is { } ct2) {
            Error("E009", ct2.Span, $"only a program or an os module (one that implements a platform interface) declares the fixed convention {text}; call C APIs through pointers with foreign c", Replace(ct2.Span, "c"));
        }
        if (convention == Convention.Puck && s.Token(TokenKind.String) is { } dll) {
            Error("N005", dll.Span, "a Puck call through a pointer takes its address at the call site; remove the library", Stand(dll.Span, ""));
        }
        foreach (var f in s.All(SyntaxKind.ForeignFunction)) {
            if (f.Declared is not { } n || !Declare(f.TextOf(n), "a foreign function", n.Span)) {
                continue;
            }
            var symbol = new FunctionSymbol(f.TextOf(n), f) { Inbound = convention };
            Header(symbol);
            var variadic = f.Child(SyntaxKind.Parameters)?.Token(TokenKind.Ellipsis);
            if (convention == Convention.Puck && variadic is { } dots) {
                var start = symbol.Parameters.Count == 0 ? dots.Start : f.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Last().Span.End;
                Error("T012", dots.Span, "a Puck function takes a fixed number of arguments; declare each one", Stand(new Span(start, dots.End), ""));
            }
            foreach (var (type, span) in symbol.Parameters.Select(p => (p.Type, p.Span)).Append((symbol.Result, n.Span))) {
                if (!type.IsUnknown && type != Ty.None && AbiOf(type) is null) {
                    Error("T012", span, $"{type} cannot cross a foreign boundary; pass an integer, bool, float32 or ptr", TypeEdit(f, span, "ptr"));
                }
            }
            if (f.Child(SyntaxKind.Block) is not null) {
                if (convention == Convention.C) {
                    // One image serves both platforms, so its inbound thunk would have to be chosen at map time too: not in v1.
                    Error("E008", n.Span, $"'{symbol.Name}' would be entered by foreign code in the platform's C convention, which v1 does not make; declare the callback in the os module with its platform's convention (sysv or win64)", Stand(conventionToken!.Value.Span, "sysv"));
                }
                symbol.Node = "foreign code enters it";
                continue;
            }
            functions.Remove(symbol.Name);
            module.Functions.Remove(symbol);
            if (library is null && symbol.Parameters.FirstOrDefault(p => p.Name == "at") is { } taken) {
                Error("N002", taken.Span, $"'at' names the address that a call of '{symbol.Name}' goes to; names are distinct", Replace(taken.Span, "at2"));
            }
            var renamed = f.Has("as");
            var first = f.Token(TokenKind.String);
            var versioned = f.Has("version") ? f.Token(TokenKind.String, renamed ? 1 : 0) : null;
            externals.Add(symbol.Name, new ExternalSymbol(symbol.Name, convention, library, renamed ? first?.Value ?? symbol.Name : symbol.Name,
                versioned?.Value, symbol.Parameters.Select(p => p.Type).ToArray(), symbol.Result,
                variadic is not null, Effect.Node, n.Span) { OutsideGpu = "foreign code", Names = variadic is not null || symbol.Names is not { } names ? null : library is null ? names.Prepend("at").ToArray() : names });
        }
    }

    /// <summary>Replaces the type of the parameter named at <paramref name="name"/>, or else the result's.</summary>
    static Edit TypeEdit(Syntax owner, Span name, string type) {
        foreach (var p in owner.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) {
            if (p.Token(TokenKind.Name)?.Span == name) {
                return Replace(p.Nodes[^1].Span, type);
            }
        }
        return Replace(ResultNode(owner)?.Span ?? name, type);
    }

    /// <summary>The type a value has in a signature (spec/abi.md §4), or null when it has none.</summary>
    public static Kind? AbiOf(Ty type) => type.Held is { IsVector: false } t ? AbiOf(t) : null;

    /// <summary>The values a type crosses a module boundary as: its scalar lanes, including any presence flag. Null where it does not cross.</summary>
    public static Kind[]? Crossing(Ty type) => type switch {
        Ty.View => [.. type.Leaves.Select(l => AbiOf(l)!.Value)],
        Ty.Maybe { Of: Ty.View { Count: null } } => [Kind.Ptr, Kind.U64],
        Ty.Maybe { Of: Ty.Record { InPlace: false, HoldsView: false } or Ty.Enum { Holds: true } } m => Crossing(m.Of) is { } parts ? [.. parts, Kind.Bool] : null,
        Ty.Record { InPlace: false, HoldsView: false } r => r.Members.Select(m => Crossing(m.Type)).ToList() is var all && all.Any(p => p is null) ? null : [.. all.SelectMany(p => p!)],
        Ty.Maybe { Of.Held: { } t } when AbiOf(t) is { } k and not Kind.Float32 => [.. Enumerable.Repeat(k, t.Lanes), Kind.Bool],
        Ty.Enum { Holds: true } e => [.. e.WordTypes.Select(w => AbiOf(w)!.Value)],
        Ty.Plain { Type: { IsVector: true } v } when AbiOf(v) is { } lane => [.. Enumerable.Repeat(lane, v.Lanes)],
        _ => AbiOf(type) is { } single ? [single] : null,
    };

    /// <summary>How an export with these types is called. A type that does not cross, or is not known, is told of elsewhere, and is an i32 here.</summary>
    public static Signature SignatureOf(IEnumerable<Ty> parameters, Ty result) =>
        Signature.Of([.. parameters.SelectMany(p => Crossing(p) ?? [Kind.I32])], result == Ty.None ? [] : Crossing(result) ?? [Kind.I32]);

    public static Kind? AbiOf(PType t) => t.Kind switch { Kind.Fixed64 or Kind.Unit64 => Kind.I64, Kind.Fixed32 => Kind.I32, Kind.Snorm16 => Kind.I16, Kind.I128 or Kind.U128 or Kind.Float16 => null, var same => same };

    // ---- types

    static readonly Dictionary<string, Ty> Plains = MakePlains();
    /// <summary>The words that the language has itself, which any text may name.</summary>
    internal static HashSet<string> Language => language ??= new([.. Parser.Reserved, .. Parser.Items, .. Plains.Keys, .. BuiltIns.Keys, "Host", "State", "none", PictureSize], StringComparer.Ordinal);
    static HashSet<string>? language;

    static Dictionary<string, Ty> MakePlains() {
        var map = new Dictionary<string, Ty>(StringComparer.Ordinal) { ["Host"] = Ty.Host };
        foreach (var k in Enum.GetValues<Kind>().Where(k => k is not (Kind.Snorm16 or Kind.Float16))) {
            map.Add(k.Name, new Ty.Plain(PType.Of(k)));
            for (var n = 2; n <= 4 && k != Kind.Ptr; n++) {
                map.Add($"{k.Name}x{n}", new Ty.Plain(PType.Vec(k, n)));
            }
        }
        return map;
    }

    /// <summary>A type that a state field or a struct's member may have: any other, or an array of one.</summary>
    Ty Stored(Syntax s, bool field = false) {
        if (field && s.Text == "stream") return Ty.Stream;
        if (s.Kind != SyntaxKind.ArrayType || s.Nodes.Count != 2) {
            var type = Type(s);
            if (type != Ty.Host) return type;
            Error("T026", s.Span, "Host belongs in a function parameter; store the data you need from it instead", Stand(s.Span, "u64"));
            return Ty.Unknown;
        }
        var element = Stored(s.Nodes[0], field: true);
        if (element.HoldsStream) {
            Error("LAY14", s.Span, "array elements would share one seed; give each stream its own field", Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        var count = Whole(s.Nodes[1], "an array's length");
        if (element.IsUnknown || element.IsBroken || count is null) {
            return Ty.Unknown;
        }
        var stride = new Ty.View(element, true).Stride;
        var most = int.MaxValue / stride;
        if (count.Value > most) {
            Error("R008", s.Nodes[1].Span, $"an array of {element} holds at most {most} elements of {stride} bytes", Stand(s.Nodes[1].Span, $"{most}"));
            return Ty.Unknown;
        }
        return new Ty.Array(element, (int)count.Value);
    }

    /// <summary>Where a module may be that none of the sources given has.</summary>
    internal const string Further = " in what was given; a further folder can be, as in 'puckc check mine src/std'";

    /// <summary>A module's name as the type of an input or a parameter: an instance of it that is asked.</summary>
    Ty Asked(Syntax s) {
        if (doors.To(s.Text) is not { } face) {
            var near = doors.Near(s.Text, k => k != module.Name);
            if (!broken.Contains(s.Text)) {
                Error("N004", s.Span, new($"no module is named '{s.Text}'" + (near is null ? $"{Further}; an input is a struct that a seat gives or a module to ask" : $"; did you mean '{near}'?")) { Name = s.Text }, near is null ? Stand(s.Span, "u32") : Replace(s.Span, near));
            }
            return Ty.Unknown;
        }
        Noted(s.Span, s.Text, "", null, Uses.Types);
        if (!face.IsOwner) {
            Error("T036", s.Span, $"'{s.Text}' has nothing to ask: it exports neither its state nor a function that takes &State", Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        return new Ty.Owner(s.Text);
    }

    /// <summary><c>&amp;World</c>: a parameter that names a struct in memory; <c>&amp;State</c> is this module's own state.</summary>
    Ty Reference(Syntax s) {
        if (s.Nodes.Count == 0) {
            return Ty.Unknown;
        }
        if (s.Nodes[0].Text == "State" && !module.Declarations.ContainsKey("State") && OwnState() is { } state) {
            return new Ty.Ref(state);
        }
        var target = Type(s.Nodes[0]);
        if (target is Ty.Record r) {
            return new Ty.Ref(r);
        }
        if (!target.IsUnknown) {
            Error("T026", s.Span, $"a reference needs a struct, but this is {target}; pass the value itself", Replace(s.Span, target.Pir is null ? "ptr" : s.Nodes[0].Text));
        }
        return Ty.Unknown;
    }

    Ty.Record? ownState;

    /// <summary>The state block as a struct, before its fields are checked: a function's header may name it first.</summary>
    Ty.Record? OwnState() {
        if (ownState is not null || module.Syntax.Child(SyntaxKind.State) is not { } block) {
            return ownState;
        }
        var quiet = Quiet();
        var members = block.All(SyntaxKind.Field).Where(f => f.Token(TokenKind.Name) is not null && f.Nodes.Count > 0).Select(f => (NameOf(f, 0)!, quiet.Stored(f.Nodes[0], field: true))).DistinctBy(m => m.Item1).ToArray();
        return ownState = new Ty.Record("State", members, "");
    }

    Ty Type(Syntax s) => Untold(Lost(s.Span) ? Ty.Unknown : Typed(s), s.Span);

    Ty Typed(Syntax s) {
        if (s.Kind == SyntaxKind.RangedType && s.Nodes is [var baseType, ..]) {
            var type = Type(baseType);
            if (type.IsUnknown) return type;
            if (type is not Ty.Plain p || !(p.Type.IsInt || p.Type.IsFixed)) {
                Error("T035", s.Span, "only whole and fixed numbers take a range", Replace(s.Span, baseType.Text));
                return Ty.Unknown;
            }
            var lane = p.Lane;
            var open = s.Token(TokenKind.Range);
            var separator = open ?? s.Token(TokenKind.Inclusive);
            if (separator is null || s.Nodes.Count < 2) return Ty.Unknown;
            Syntax? first = s.Nodes[1].Span.Start < separator.Value.Start ? s.Nodes[1] : null;
            Syntax? last = s.Nodes[^1].Span.Start >= separator.Value.End ? s.Nodes[^1] : null;
            var low = lane.Domain.Low;
            if (first is { } start) {
                if (ConstantExpression(start, lane, "a range end") is not Literal { Type.IsUnknown: false } value) return Ty.Unknown;
                low = value.Range.Low;
            }
            // An exclusive sentinel such as 256 for u8 or 2 for unit64 never has to fit in a lane.
            var past = lane.Domain.High + 1;
            var scale = p.Type.IsFixed ? Formats.Fixed.Scale(p.Type.Kind) : 1;
            var high = lane.Domain.High;
            if (last is { } stop && (open is null || stop.Kind != SyntaxKind.Number || !BigInteger.TryParse(stop.Text, out var sentinel) || sentinel * scale != past)) {
                if (ConstantExpression(stop, lane, "a range end") is not Literal { Type.IsUnknown: false } end) return Ty.Unknown;
                high = end.Range.High - (open is null ? 0 : 1);
            }
            var limits = new Bounds(low, high) { Written = chosen is { } c && s.Nodes.Skip(1).Any(n => Names(n, c.Name)) ? null : $" in {first?.Text}{(open is null ? "..=" : "..")}{last?.Text}" };
            if (limits.Low > limits.High) {
                Error("R015", s.Span, "this range contains no numbers", open is { } dots && limits.Low == limits.High + 1 ? Insert(dots.End, "=") : Stand(s.Span, baseType.Text));
                return Ty.Unknown;
            }
            return p with { Limits = limits };
        }
        if (Viewed(s, false) is { } view) {
            return view;
        }
        if (s.Kind == SyntaxKind.MaybeType) {
            var kept = Type(s.Nodes[0]);
            if (kept.IsBroken) {
                return Ty.Unknown;
            }
            if (!kept.IsKept) {
                Error("T032", s.Span, kept is Ty.Table ? $"{kept} stays in its place and is always there; ask of each element, as in [u8?; 3], or keep a bool beside it" : $"what is kept as {kept}? is a number, a vector, a bool, an enum or a struct of them, and only a function's result may be another", Stand(s.Span, s.Nodes[0].Text));
                return Ty.Unknown;
            }
            return Ty.Enum.Perhaps(kept);
        }
        if (s.Kind == SyntaxKind.ReferenceType) {
            var named = s.Nodes.Count > 0 ? s.Nodes[0].Text : "ptr";
            Error("T026", s.Span, "a reference is a function's parameter, and nothing else keeps one: what it names stays where it is", Stand(s.Span, named == "State" ? "ptr" : named));
            return Ty.Unknown;
        }
        if (s.Kind == SyntaxKind.ArrayType && s.Nodes.Count == 2) {
            var element = Type(s.Nodes[0]);
            var count = Whole(s.Nodes[1], "a table's length");
            if (element.IsUnknown || count is null) {
                return Ty.Unknown;
            }
            if (element.InPlace || element.Leaves.ToList() is var leaves && (leaves.Count == 0 || leaves.Any(l => l.Kind == Kind.Ptr))) {
                Error("T011", s.Nodes[0].Span, $"a table holds numbers, bools, an enum's values, vectors and structs of these, not {element}", Stand(s.Nodes[0].Span, "u32"));
                return Ty.Unknown;
            }
            return new Ty.Table(element, (int)Math.Min(count.Value, 1 << 24));
        }
        if (s.Kind != SyntaxKind.NamedType || s.Token(TokenKind.Name) is not { } n) {
            return Ty.Unknown;
        }
        var name = s.TextOf(n);
        if (s.Token(TokenKind.OpenParen) is not null && s.Nodes is [var beside]) {
            return StandingBeside(name, Type(beside), s.Token(TokenKind.Name, 1) is { } more ? s.TextOf(more) : "", s.Span);
        }
        if (s.Token(TokenKind.Dot) is not null) {
            if (Imported(name, n.Span, Stand(s.Span, "ptr")) is not { } face || s.Token(TokenKind.Name, 1) is not { } member) {
                return Ty.Unknown;
            }
            Noted(member.Span, name, s.TextOf(member), null, Uses.Types);
            return face.Type(s.TextOf(member)) ?? NotExported(face, s.TextOf(member), member.Span, "type", Stand(s.Span, "ptr")).Type;
        }
        if (Plains.TryGetValue(name, out var plain)) {
            return plain;
        }
        if (Own(name, s.Span) is { } own) {
            Noted(n.Span, own, null, Uses.Types);
            return own;
        }
        if (name == "stream") {
            Error("T014", s.Span, "a stream needs its own state field; use next on the field to get a u32", Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        if (name is "pool" or "handle" or "array") {
            Error("T014", s.Span, $"'{name}' is not a type; state holds numbers, bools, enums, vectors, structs and arrays written [T; N]", Stand(s.Span, "fixed64"));
            return Ty.Unknown;
        }
        var near = Nearest.To(s.Nodes is [var of] && name is ['v', 'e', 'c', >= '2' and <= '4' and var lanes] ? $"{of.Text}x{lanes}" : name, Plains.Keys.Concat(types.Keys).Concat(module.Declarations.Keys).Where(k => k != "Host"));
        Error("N001", n.Span, new($"no type is named '{name}'" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, Replace(s.Span, near ?? "fixed64"));
        return Ty.Unknown;
    }

    /// <summary>A whole number known when the module compiles, at least 1.</summary>
    long? Whole(Syntax s, string what) {
        var value = InConstant(() => Bind(s, Ty.I64));
        if (value.Type.IsUnknown) {
            return null;
        }
        if (value is Literal l && value.Type.Scalar is { IsInt: true } && l.Range.Low >= 1 && l.Range.Low <= uint.MaxValue) {
            return (long)l.Range.Low;
        }
        Error("R008", s.Span, $"{what} is a whole number from 1 to 4294967295, known when the module compiles", Stand(s.Span, "64"));
        return null;
    }

    Expr InConstant(Func<Expr> bind) {
        var (savedWhere, savedFlow) = (where, flow);
        (where, flow) = (Where.Constant, new Flow());
        var value = bind();
        (where, flow) = (savedWhere, savedFlow);
        return value;
    }

    // ---- constants

    static readonly Expr UnknownValue = new Literal(Ty.Unknown, Seq<UInt128>.Empty);

    Expr Constant(string name, Span use) {
        if (constantValues.TryGetValue(name, out var known)) {
            if (known is null) {
                Error("N006", use, $"constant '{name}' is defined by itself; give it a value of its own", Stand(constants[name].Nodes[^1].Span, "0"));
            }
            return known ?? UnknownValue;
        }
        constantValues.Add(name, null);
        var s = constants[name];
        if (s.Nodes.Count < 2) {
            return (constantValues[name] = UnknownValue)!;
        }
        var type = Type(s.Nodes[0]);
        if (type is Ty.Table t) {
            TableValues(name, t, s.Nodes[1]);
            return (constantValues[name] = UnknownValue)!;
        }
        if (type.InPlace || type == Ty.Ptr || type == Ty.Host || type.HoldsView) {
            Error("T015", s.Nodes[0].Span, $"a constant is a number, bool, vector, table or a struct of these, not {type}", Stand(s.Nodes[0].Span, "fixed64"));
            type = Ty.Unknown;
        }
        return (constantValues[name] = ConstantExpression(s.Nodes[1], type, $"constant '{name}'") with { Exact = null, LongNumber = null })!;
    }

    /// <summary>An expression whose value the compiler must know: a constant's or a default's.</summary>
    Expr ConstantExpression(Syntax s, Ty type, string what) {
        var value = InConstant(() => Coerce(Bind(s, type), type, s.Span));
        if (value.Type.IsUnknown || IsConstant(value)) {
            return value;
        }
        if (Folded(value) is { } known) {
            return known;
        }
        Error("A004", s.Span, $"{what} needs a value known when the module compiles", Stand(s.Span, Zero(type)));
        return UnknownValue;
    }

    static bool IsConstant(Expr e) => e is Literal || (e is Build b && b.Parts.All(IsConstant));

    // Resolve both indexed reads and address(table) here. Only modules that use the ABI constant emit its bytes.
    Table? ResolveTable(string name, Span use) {
        if (name == HostHash && tables.TryAdd(name, HostHashTable)) {
            module.Tables.Add(HostHashTable);
        } else if (constants.ContainsKey(name)) {
            Constant(name, use);
        }
        return tables.GetValueOrDefault(name);
    }

    void TableValues(string name, Ty.Table t, Syntax s) {
        if (s is { Kind: SyntaxKind.Invoke, Nodes: [{ Text: "layout" }, ..] } && ArgumentsOf(s) is [var named]) {
            // The name that a plan has for a seat's record, its layout's hash.
            var of = TypeNamed(named.Value) ?? Stored(named.Value, field: true);
            if (!t.IsBroken && !of.IsBroken && (t.Element != new Ty.Plain(PType.Of(Kind.U8)) || t.Count != 32 || !of.IsSeat)) {
                Error("T016", s.Span, "layout(T) is the 32 bytes that name the record of a seat", Stand(s.Span, "[0]"));
            }
            Lay(name, t.Element, [.. (of.IsSeat ? of.SeatLayout.Hash : default).ToString().Chunk(2).Select(b => new UInt128[] { System.Convert.ToByte(new string(b), 16) })]);
            return;
        }
        var parts = s.Kind is SyntaxKind.List or SyntaxKind.Group ? s.Nodes : [s];
        if (s.Kind != SyntaxKind.List) {
            var (open, close) = s.Kind == SyntaxKind.Group ? (new Span(s.Span.Start, s.Span.Start + 1), new Span(s.Span.End - 1, s.Span.End)) : (Span.At(s.Span.Start), Span.At(s.Span.End));
            diagnostics.Rewrite("T016", source, s.Span, "an array is written [1, 2, 3]; parentheses group, and make vectors", Replace(open, "["), Replace(close, "]"));
        }
        var values = Listed(parts, t.Element, t.Count, $"table '{name}'");
        var spoiled = Lost(s.Span) || parts is [{ Kind: SyntaxKind.For }] && Untold(s.Span);
        if (values.Length != t.Count && !spoiled) {
            miscounted.Add(name);
            Error("T016", constants[name].Nodes[0].Span, $"table '{name}' is declared with {t.Count} elements and has {values.Length}", Replace(constants[name].Nodes[0].Span, $"[{t.Element}; {Math.Max(1, values.Length)}]"));
        }
        UInt128[][] laid = [.. values.Select(v => v.SelectMany(l => l).ToArray())];
        // Where some were refused or are missing, what indexes the table is right by the count that it says.
        var missing = Math.Max(t.Count - laid.Length, laid.Length == 0 ? 1 : 0);
        Lay(name, t.Element, missing <= 0 ? laid : [.. laid, .. Enumerable.Repeat<UInt128[]>([.. t.Element.Leaves.SelectMany(l => new UInt128[l.Lanes])], missing)]);
    }

    /// <summary>The elements that a list says, or a formula: each leaf by leaf, as a constant is kept.</summary>
    Seq<UInt128>[][] Listed(IReadOnlyList<Syntax> parts, Ty element, int most, string what) {
        Seq<UInt128>[] One(Syntax p) => Constants(ConstantExpression(p, element, what), element);
        return parts is [{ Kind: SyntaxKind.For } each] ? Each(each, most, One) : parts.Select(One).ToArray();
    }

    /// <summary>A table whose elements are vectors or structs: a table for each number in one, so that a read takes what it needs.</summary>
    sealed record Wide(Ty Element, Seq<Table> Columns) {
        public int Count => Columns[0].Values.Count;
        public IEnumerable<UInt128> At(int i) => Columns.Select(c => c.Values[i]);
    }
    readonly Dictionary<string, Wide> wide = new(StringComparer.Ordinal);

    /// <summary>Keeps a table's elements, each given as all of its numbers in order.</summary>
    void Lay(string name, Ty element, UInt128[][] values) {
        tableTypes.Add(name, element);
        if (element.Held is { IsVector: false } scalar) {
            tables.Add(name, new Table(name, scalar, values.Select(v => v[0]).ToArray()));
            module.Tables.Add(tables[name]);
            return;
        }
        var kinds = element.Leaves.SelectMany(l => Enumerable.Repeat(l.Element, l.Lanes));
        wide.Add(name, new Wide(element, kinds.Select((k, i) => new Table($"{name}{FunctionSymbol.Made}{i}", k, values.Select(v => v[i]).ToArray())).ToArray()));
        foreach (var c in wide[name].Columns) {
            module.Tables.Add(c);
        }
    }

    /// <summary>The table of vectors or structs that a name stands for, this module's or another's.</summary>
    (string Name, Wide Table)? ResolveWide(Syntax s) {
        if (s.Kind == SyntaxKind.Name && constants.ContainsKey(s.Text)) {
            Constant(s.Text, s.Span);
            return wide.TryGetValue(s.Text, out var own) ? (s.Text, own) : null;
        }
        if (Others(s) is not ({ Held: null or { IsVector: true } } element, var c, var name)) {
            return null;
        }
        if (!wide.TryGetValue(name, out var table)) {
            Lay(name, element, [.. c.Values.Chunk(element.Leaves.Sum(l => l.Lanes))]);
            table = wide[name];
        }
        return (name, table);
    }

    /// <summary>A constant as an expression, from all of its numbers in order.</summary>
    static Expr Rebuilt(Ty type, Queue<UInt128> numbers) {
        if (type is Ty.Record r) {
            return new Build(r, r.Members.Select(m => Rebuilt(m.Type, numbers)).ToArray());
        }
        if (type is Ty.Enum { Holds: true } e) {
            return Worded(e, [.. e.WordTypes.Select(_ => numbers.Dequeue())]);
        }
        if (type.Held is not { } held) {
            return UnknownValue;  // refused where it is named, and without a number
        }
        var lanes = Enumerable.Range(0, held.Lanes).Select(_ => numbers.Dequeue()).ToArray();
        var literal = new Literal(type, lanes);
        return held.IsFloat || held.Kind == Kind.Bool ? literal : literal with { Range = lanes.Select(v => Range.Exactly(Literals.Value(held.Element, v))).Aggregate((a, b) => a.Join(b)) };
    }

    /// <summary>A value of an enum that holds something, from its words: one number, or several in a row.</summary>
    static Expr Worded(Ty.Enum e, UInt128[] words) => words.Length == 1 ? new Literal(e, words) { Range = Range.Exactly(words[0]) } : new Build(e, words.Select(w => (Expr)new Literal(Ty.U64, new[] { w }) { Range = Range.Exactly(w) }).ToArray());

    /// <summary>The name that stands for a number in <c>[for k in 0..12 { ... }]</c>, and the number it is now.</summary>
    (string Name, BigInteger Now)? counting;

    /// <summary>A table's values by a formula, one for each number.</summary>
    T[] Each<T>(Syntax s, int most, Func<Syntax, T> one) {
        if (s.Nodes is not [var from, var to, { Kind: SyntaxKind.Block, Nodes: [{ Kind: SyntaxKind.Value, Nodes: [var value] }] }] || NameOf(s, 1) is not { } name) {
            Error("T016", s.Span, "a table by a formula is [for k in 0..8 { k * k }]: one value stands in its block", Stand(s.Span, "0"));
            return [];
        }
        if (ConstantExpression(from, Ty.U32, "a table's first number") is not Literal { Type.IsUnknown: false } first || ConstantExpression(to, Ty.U32, "a table's last number") is not Literal { Type.IsUnknown: false } last) {
            return [];
        }
        var (saved, end) = (counting, last.Range.Low + (s.Token(TokenKind.Inclusive) is null ? 0 : 1));
        var made = new List<T>();
        // One more than there is room for says that there are too many.
        for (var k = first.Range.Low; k < end && made.Count <= most && !Untold(value.Span); k++) {
            counting = (name, k);
            made.Add(one(value));
        }
        counting = saved;
        return made.ToArray();
    }

    /// <summary>A table another module exports, by value: this module's code has it as its own, under the name <c>Module.table</c>.</summary>
    Table? ImportedTable(Syntax s) {
        if (Others(s) is not ({ Held.IsVector: false } element, var c, var name)) {
            return null;
        }
        if (!tables.ContainsKey(name)) {
            Lay(name, element, [.. c.Values.Select(v => new[] { v })]);
        }
        return tables[name];
    }

    /// <summary>The table of an import that an expression names.</summary>
    (Ty Element, InterfaceConstant Table, string Name)? Others(Syntax s) =>
        s.Kind == SyntaxKind.Select && s.Nodes is [{ Kind: SyntaxKind.Name } left] && s.Token(TokenKind.Name) is { } n && IsImport(left.Text) && doors.To(left.Text) is { } face && face.Constant(s.TextOf(n)) is { Type: Ty.Table type } c
            ? (type.Element, c, $"{left.Text}.{c.Name}") : null;

    /// <summary>The zero of a type as the source writes it: what a fix puts where any value will do.</summary>
    internal static string Zero(Ty type) => type switch {
        Ty.Plain { Limits: { } b } p when type.Domain.ExcludesZero => p.Type.IsVector
            ? $"({string.Join(", ", Enumerable.Repeat(Zero(p.Lane), p.Type.Lanes))})" : Bounds.Spell(p.Type.Kind, b.Low),
        Ty.Plain { Type: { IsVector: true } v } => "(" + string.Join(", ", Enumerable.Repeat(v.Kind == Kind.Bool ? "false" : "0", v.Lanes)) + ")",
        Ty.Plain { Type.Kind: Kind.Bool } => "false",
        Ty.Plain { Type.Kind: Kind.Ptr } => "null",
        _ when type.InPlace => "0",
        Ty.Enum e => (e.Values.FirstOrDefault(v => v.Of is null && v.Number.IsZero) ?? e.Values.FirstOrDefault(v => v.Of is null) ?? e.Values[0]) is var v ? $".{v.Name}{(v.Of is null ? "" : $"({Zero(v.Of)})")}" : "",
        Ty.Maybe or Ty.Enum { Optional: true } => "none",
        Ty.View { Writes: false, Count: null, Element: Ty.Plain { Type.Kind: Kind.U8 } } => "\"\"",
        Ty.View v => $"stack([{v.Element}; {v.Count ?? 1}])",
        Ty.Ref r => $"&{r.Target}(null)",
        Ty.Record r => $"{r}({string.Join(", ", r.Members.Where(m => m.Start is null && !m.Type.Begins).Select(m => $"{m.Name} = {Zero(m.Type)}"))})",
        _ => "0",
    };

    // ---- state

    void State(List<Syntax> items) {
        var blocks = items.Where(i => i.Kind == SyntaxKind.State).ToList();
        foreach (var extra in blocks.Skip(1)) {
            Error("N003", extra.Span, "a module has one state block, and this one already has it", Stand(extra.Span, ""));
        }
        if (blocks.Count == 0) {
            return;
        }
        foreach (var f in blocks[0].All(SyntaxKind.Field)) {
            Field(f);
        }
        module.Retired.AddRange(Lineages(blocks[0], SyntaxKind.Field, module.Fields.Select(f => f.Variable.Name), "a field"));
        if (!diagnostics.Any && module.Fields.All(f => !f.Variable.Type.IsBroken)) {
            module.State = Layout();
        }
    }

    void Field(Syntax s) {
        if (s.Token(TokenKind.Name) is not { } n || s.Nodes.Count == 0) {
            return;
        }
        var (name, typeNode) = (s.TextOf(n), s.Nodes[0]);
        var type = Stored(typeNode, field: true);
        if (type.Parts.Any(l => l.IsFloat)) {
            Error("E001", typeNode.Span, $"state field '{name}' is {type}, and state holds no floats: simulation gives the same bits on every machine", Replace(typeNode.Span, FixedFor(type)));
            type = Ty.Unknown;
        } else if (type.Parts.Any(l => l.Kind == Kind.Ptr)) {
            Error("T008", typeNode.Span, $"state field '{name}' holds an address, and state holds values only; store a number that names the thing", Stand(typeNode.Span, type is Ty.Array a ? $"[u64; {a.Count}]" : "u64"));
            type = Ty.Unknown;
        }
        if (name.Length > 64) {
            Error("F003", n.Span, "a field's name is at most 64 characters, since its name is its identity", Replace(n.Span, name[..64]));
        }
        Syntax? value = s.Nodes.Skip(1).Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault();
        Seq<UInt128>[] defaults;
        Seq<Seq<UInt128>>? elements = null;
        // An enum has no zero that goes without saying: each says which of its names it begins as.
        var within = (type as Ty.Array)?.Flat.Element;
        var filled = type is Ty.Array && within is Ty.Enum { Set: false } each0 && (!each0.Optional || value is not null and not { Kind: SyntaxKind.List });
        if (filled && value is null && (!module.Raw || !type.CanStart)) {
            Error("A003", n.Span, $"state field '{name}' needs a default, the name that each element begins as", Insert(typeNode.Span.End, $" = {Zero(within!)}"));
        } else if (type.InPlace && !filled && Unsaid(type) is var (of, never) && never.Type is Ty.Array inner && Begins(inner) is null) {
            Error("A003", n.Span, $"'{never.Name}' of {of} has no beginning: {AsElements(inner)}", Stand(typeNode.Span, "u32"));
        } else if (type.InPlace && !filled && Unsaid(type) is var (owner, member)) {
            var begins = member.Type is Ty.Array all ? Listing(all) : Zero(member.Type);
            // The default stands in the struct, where this module has it.
            Error("A003", n.Span, $"'{member.Name}' of {owner} says nothing of what it begins as; give it a default there, '{member.Name}: {member.Type} = {begins}'",
                owner.Home is "" && module.Declarations.TryGetValue(owner.Name, out var home) && home.All(SyntaxKind.Member).Where(m => NameOf(m, 0) == member.Name).Select(m => (Syntax?)m).FirstOrDefault() is { } said
                    ? Insert(said.Nodes[0].Span.End, $" = {begins}") : Stand(typeNode.Span, "u32"));
        } else if (type is Ty.Array outside && !filled && !type.CanStart && value is null or { Text: "0" }) {
            if (Begins(outside) is null) {
                Error("A003", typeNode.Span, AsElements(outside), Stand(typeNode.Span, "u32"));
            } else Error("A003", typeNode.Span, $"{type} would start outside its range; include zero, or say what each begins as", value is { } wrong ? Stand(wrong.Span, Listing(outside)) : Insert(typeNode.Span.End, $" = {Listing(outside)}"));
        }
        if (value is not { } v) {
            if (!type.IsUnknown && !type.InPlace && !type.Begins) {
                Error("A003", n.Span, $"state field '{name}' needs a default, which a new world and an added field start at", Insert(typeNode.Span.End, $" = {Zero(type)}"));
            }
            defaults = [.. type.Starts];
        } else if (type.InPlace) {
            if (type.HoldsStream) {
                Error("A004", v.Span, "the world seeds streams; omit the default", Stand(new Span(typeNode.Span.End, v.Span.End), ""));
            } else if (type is Ty.Array array && Elements(v, array, $"the default of '{name}'") is { } said) {
                elements = said;
            } else if (v.Text != "0") {
                Error("A004", v.Span, type is Ty.Array of ? AsElements(of) : $"{type} begins as 0, every byte of it zero, or as its struct says where the default is left out",
                    type is not Ty.Array a ? Stand(v.Span, "0") : Begins(a) is { } listed ? Stand(v.Span, listed) : Stand(typeNode.Span, "u32"));
            } else if (type.BeginsApart) {
                Error("A004", v.Span, $"{type} does not begin as zeros but as its struct says; leave the default out", Stand(new Span(typeNode.Span.End, v.Span.End), ""));
            }
            defaults = Constants(UnknownValue, type);
        } else {
            defaults = Constants(ConstantExpression(v, type, $"the default of '{name}'"), type);
        }
        if (Declare(name, "a state field", n.Span)) {
            module.Fields.Add(new FieldSymbol(new Variable(name, type, VariableKind.State, n.Span, module.Fields.Count) { Mutable = true }, EarlierNames(s), defaults, n.Span, typeNode.Span, s.Span) { Elements = elements });
        }
    }

    /// <summary>A member that says nothing of what it begins as and has to, in a struct or in what lies in it: zeros are none of its values, or it is an enum's.</summary>
    (Ty.Record Of, Ty.Member Member)? Unsaid(Ty type) => type switch {
        Ty.Array a => Unsaid(a.Element),
        Ty.Record r => r.Members.Where(m => m.Start is null).Select(m => ((m.Type as Ty.Array)?.Flat.Element ?? m.Type) is not Ty.Record and var each
            && (!each.HasZero || !module.Raw && each is Ty.Enum { Set: false, Optional: false }) ? (r, m) : Unsaid(m.Type)).FirstOrDefault(x => x is not null),
        _ => null,
    };

    static string FixedFor(Ty type) => type is Ty.Plain { Type: { IsVector: true } v } ? $"fixed64x{v.Lanes}" : "fixed64";

    /// <summary>A constant value's lanes, leaf by leaf.</summary>
    static Seq<UInt128>[] Constants(Expr value, Ty type) => value switch {
        Literal { Type.IsUnknown: false } l => [l.Lanes],
        Build { Type: Ty.Enum } b => [.. b.Parts.Select(p => ((Literal)p).Lanes)],
        Build { Type: Ty.Record r } b => [.. b.Parts.Zip(r.Members, (p, m) => Constants(p, m.Type)).SelectMany(x => x)],
        _ => [.. type.Leaves.Select(l => new Seq<UInt128>(new UInt128[l.Lanes]))],
    };

    LayoutDescriptor Layout() {
        var root = new StructType(module.Fields.Select(f => new Field(f.Variable.Name, f.Variable.Name, f.Variable.Type.ToLayout(), f.Was)).ToArray(), module.Retired.Select(r => r.Name).ToArray());
        var bare = new LayoutDescriptor(LayoutRule.State, root);
        var image = new byte[bare.Size];
        // The elements of an array lie one behind the other, those of the arrays in it too.
        void Fill(Ty.Array array, Seq<Seq<UInt128>> begins, int at) {
            var (element, count) = array.Flat;
            var ((size, align), leaves, all) = (Measure.Of(element.ToLayout(), LayoutRule.State), element.Leaves.Count(), begins.ToArray());
            for (var k = 0; k < count; k++) {
                Ty.Image(element, all.AsSpan(all.Length == leaves ? 0 : k * leaves, leaves).ToArray()).CopyTo(image, at + (k * Measure.Round(size, align)));
            }
        }
        // What holds an array lies in place, and each element begins as its struct says.
        void Begin(Ty type, int at) {
            if (type is Ty.Array a && a.BeginsApart) {
                var (size, align) = Measure.Of(a.Element.ToLayout(), LayoutRule.State);
                for (var i = 0; i < a.Count; i++) {
                    Begin(a.Element, at + (i * Measure.Round(size, align)));
                }
            } else if (type is Ty.Record r && r.BeginsApart) {
                var (_, _, offsets) = Measure.Struct((StructType)r.ToLayout(), LayoutRule.State);
                for (var i = 0; i < r.Members.Count; i++) {
                    var (member, from) = (r.Members[i], at + offsets[i]);
                    if (member is { Start: { } each, Type: Ty.Array many }) {
                        Fill(many, each, from);
                    } else if (member.Start is { } start && member.Type is not Ty.Record) {
                        Ty.Image(member.Type, start).CopyTo(image, from);
                    } else {
                        Begin(member.Start is { } given ? Said((Ty.Record)member.Type, new(given)) : member.Type, from);
                    }
                }
            }
        }
        // A struct that begins as the member which holds it says.
        static Ty.Record Said(Ty.Record r, Queue<Seq<UInt128>> given) => r with {
            Members = r.Members.Select(m => m.Type is Ty.Record inner ? m with { Type = Said(inner, given), Start = null } : m with { Start = m.Type.Leaves.Select(_ => given.Dequeue()).ToArray() }).ToArray(),
        };
        var starts = Measure.Struct(root, LayoutRule.State).Offsets;
        for (var i = 0; i < module.Fields.Count; i++) {
            if (module.Fields[i].Variable.Type is { InPlace: true, BeginsApart: true } placed) {
                Begin(placed, starts[i]);
            }
            if (module.Fields[i] is { Elements: { } elements, Variable.Type: Ty.Array array }) {
                Fill(array, elements, starts[i]);
            }
            if (module.Fields[i].Variable.Type is { InPlace: false } type) {
                Ty.Image(type, module.Fields[i].Default).CopyTo(image, starts[i]);
            }
        }
        return new LayoutDescriptor(LayoutRule.State, root, image);
    }

    // ---- effects, inferred (choice 20)

    void Effects() {
        // A function does what those it calls do, and why it is node code travels with it.
        for (var changed = true; changed;) {
            changed = false;
            foreach (var f in module.Functions) {
                foreach (var (callee, span) in f.Calls) {
                    // Node code stays node code, whatever it calls.
                    if (f.Node is null && !f.Effect.HasFlag(callee.Effect)) {
                        f.Effect |= callee.Effect;
                        f.Node ??= callee.Node;
                        changed = true;
                    }
                    if (callee.OutsideGpu is { } o && f.OutsideGpu is null) {
                        f.OutsideGpu = (span, o.Type);
                        changed = true;
                    }
                }
                foreach (var (callee, span) in f.OutsideCalls) {
                    if (f.OutsideGpu is null && callee.OutsideGpu is { } type) {
                        f.OutsideGpu = (span, type);
                        changed = true;
                    }
                }
            }
        }
        foreach (var f in new[] { module.Begin, module.Tick, module.Migrate }.OfType<FunctionSymbol>()) {
            foreach (var (name, effect, result, node, span) in f.Calls.Select(c => (c.Callee.Name, c.Callee.Effect, c.Callee.Result, c.Callee.Node, c.Span))
                .Concat(f.OutsideCalls.Select(c => (c.Callee.Name, c.Callee.Effect, c.Callee.Result, Node: (string?)"it is node code, which reaches raw memory, the host or foreign code", c.Span)))) {
                if (effect == Effect.Node) {
                    Error("E002", span, $"{FunctionSymbol.Said(name)} cannot run in {f.Name} because {node}; move that work outside simulation", Stand(span, result == Ty.None ? "" : Zero(result)));
                } else if (effect.HasFlag(Effect.Floats)) {
                    Error("E001", span, $"{FunctionSymbol.Said(name)} uses floats; use fixed numbers in {f.Name} or move the calculation into a pass", Stand(span, result == Ty.None ? "" : Zero(result)));
                }
            }
        }
        foreach (var f in module.Passes.SelectMany(p => new[] { p.Vertex, p.Fragment }).OfType<FunctionSymbol>()) {
            foreach (var (callee, span) in f.Calls.Where(c => !Effect.Gpu.HasFlag(c.Callee.Effect) || c.Callee.OutsideGpu is not null)) {
                var why = callee.Node ?? (callee.OutsideGpu is { } o ? NoShader(o.Type) : "it uses CPU memory");
                Error("E003", span, $"a shader cannot call '{callee.Name}': {why}", Stand(span, Zero(callee.Result)));
            }
            foreach (var (callee, span) in f.OutsideCalls.Where(c => !Effect.Gpu.HasFlag(c.Callee.Effect) || c.Callee.OutsideGpu is not null)) {
                var why = callee.Effect == Effect.Node ? "it is node code" : callee.Effect.HasFlag(Effect.Sim) ? "it reads memory" : NoShader(callee.OutsideGpu!);
                Error("E003", span, $"a shader cannot call '{callee.Name}': {why}", Stand(span, Zero(callee.Result)));
            }
        }
        // What is a shader's is called by shaders, and reads no memory but what they show.
        foreach (var f in module.Functions.Append(module.Entry).OfType<FunctionSymbol>().Where(f => f.Node is not null || f.Effect.HasFlag(Effect.Sim))) {
            var calls = f.Calls.Where(c => c.Callee.Effect.HasFlag(Effect.Gpu) && c.Callee.Node is null).Select(c => (c.Callee.Name, c.Callee.Result, c.Span))
                .Concat(f.OutsideCalls.Where(c => c.Callee.Effect == Effect.Gpu).Select(c => (c.Callee.Name, c.Callee.Result, c.Span))).ToList();
            foreach (var (name, result, span) in calls) {
                Error("E003", span, $"call {FunctionSymbol.Said(name)} from a shader; {FunctionSymbol.Said(f.Name)} cannot run there because {f.Node ?? "it reads memory"}", Stand(span, result == Ty.None ? "" : Zero(result)));
            }
            if (calls.Count == 0 && f.Shades is { } own) {
                Error("E003", own.Span, $"move '{own.Name}' on floats to a shader; {FunctionSymbol.Said(f.Name)} cannot run there because {f.Node ?? "it reads memory"}", Stand(own.Span, "0"));
            }
        }
        Recursion();
        foreach (var f in module.Functions.Where(Crosses)) {
            Exportable(f);
        }
    }

    static string NoShader(string used) => $"it uses {used}, which no shader has{(used.StartsWith("fixed64", StringComparison.Ordinal) ? "; a decimal is one, unless the function takes or gives a float32 or the name it goes to is one" : "")}";

    /// <summary>Recursion has no static stack bound, so a call that closes a cycle is refused.</summary>
    void Recursion() {
        var state = new Dictionary<FunctionSymbol, int>();
        void Visit(FunctionSymbol f) {
            state[f] = 1;
            foreach (var (callee, span) in f.Calls) {
                if (state.GetValueOrDefault(callee) == 1) {
                    Error("E004", span, $"{FunctionSymbol.Said(callee.Name)} calls itself{(callee == f ? "" : $" through {FunctionSymbol.Said(f.Name)}")}; recursion has no bound on its stack, so write a loop", Stand(span, Zero(callee.Result)));
                } else if (state.GetValueOrDefault(callee) == 0) {
                    Visit(callee);
                }
            }
            state[f] = 2;
        }
        foreach (var f in module.Functions.Where(f => state.GetValueOrDefault(f) == 0)) {
            Visit(f);
        }
    }

    void Exportable(FunctionSymbol f) {
        var name = f.Of?.Name ?? f.Name;
        foreach (var (p, i) in f.Parameters.Select((p, i) => (p, i)).Where(x => !module.Raw && module.IsState(x.p.Type))) {
            if (i > 0) {
                Error("T036", p.Span, $"others ask '{name}' through an input, which stands for its &State; that parameter comes first", Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
            }
            if (f.Result.HoldsView || f.Result is Ty.Maybe { Of.HoldsView: true }) {
                Error("T036", ResultNode(f.Syntax)!.Value.Span, $"'{name}' answers others with {f.Result}, a view that its state may change under; answer with a number or a value", Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
            }
        }
        // What only shaders call, and what is for several types, crosses no boundary: its code goes into its callers'.
        if (f.Effect == Effect.Gpu && f.OutsideGpu is null || f.Of is not null) {
            return;
        }
        // Where its body was refused, what it is for is not known.
        if (f.Effect != Effect.Sim && Untold(f.Syntax.Span) || f.Name.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal)) {
            return;
        }
        foreach (var p in f.Parameters.Where(p => !p.Type.IsBroken && Crossing(p.Type) is null)) {
            Error("T017", p.Span, $"{FunctionSymbol.Said(f.Name)} is exported, and {p.Type} does not cross a module boundary; {(p.Type is Ty.Record ? "take a reference to it, or its parts" : "pass its parts")}", Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
        }
        if (f.Result != Ty.None && !f.Result.IsBroken && Crossing(f.Result) is null) {
            Error("T017", ResultNode(f.Syntax)!.Value.Span, $"{FunctionSymbol.Said(f.Name)} is exported, and {f.Result} does not cross a module boundary; return a number, vector or view, or keep the function inside the module", Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
        }
    }
}
