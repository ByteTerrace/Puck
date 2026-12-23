using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks one module's names, types, effects, ranges, and definite assignments while building its typed tree (<c>Bound.cs</c>).
/// </summary>
/// <remarks>Diagnostics can carry edits. Recovery suppresses errors that depend on earlier failures.</remarks>
public sealed partial class Checker {
    /// <summary>Enclosing construct kind, determining which names are in scope and whether floats are allowed.</summary>
    enum Where { Constant, Tick, Migrate, Function, Shader }

    readonly Diagnostics diagnostics;
    readonly Source source;
    bool examples;
    readonly ModuleSymbol module;
    /// <summary>Tracks dependencies on declarations to imported and sibling modules.</summary>
    readonly Doors doors;
    /// <summary>Modules in this compilation that failed to check; imports of them suppress cascading errors.</summary>
    readonly IReadOnlyCollection<string> broken;
    /// <summary>Built-in table of the host interface digest.</summary>
    const string HostHash = "host_interface_hash";
    static readonly Table HostHashTable = new(HostHash, PType.Of(Kind.U8), HostTable.InterfaceHash.Bytes.ToArray().Select(b => (UInt128)b).ToArray());
    /// <summary>Human-readable kind phrases for diagnostic messages about declaration name rules.</summary>
    static class What {
        public const string Function = "a function", Foreign = "a foreign function", Local = "a local value", Parameter = "a parameter";
    }
    readonly Dictionary<string, (string What, Span Span)> declared = new(StringComparer.Ordinal) {
        [HostHash] = ("the built-in HostTable interface hash", default),
    };
    /// <summary>Types resolved so far: built-in records plus this module's structs, enums, and flag sets.</summary>
    readonly Dictionary<string, Ty> types = new(StringComparer.Ordinal) { ["AddCarry"] = Ty.AddCarry, ["SubBorrow"] = Ty.SubBorrow };
    /// <summary>Type names currently being constructed, used to detect cyclic definitions.</summary>
    readonly HashSet<string> making = new(StringComparer.Ordinal);
    readonly Dictionary<string, Syntax> constants = new(StringComparer.Ordinal);
    readonly Dictionary<string, Expr?> constantValues = new(StringComparer.Ordinal);
    readonly Dictionary<string, Table> tables = new(StringComparer.Ordinal);
    /// <summary>Source element types for scalar tables, including enums lowered to integers in PIR.</summary>
    readonly Dictionary<string, Ty> tableTypes = new(StringComparer.Ordinal);
    readonly Dictionary<string, FunctionSymbol> functions = new(StringComparer.Ordinal);
    readonly Dictionary<string, ExternalSymbol> externals = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> strings = new(StringComparer.Ordinal);

    Where where = Where.Constant;
    FunctionSymbol current;
    Flow flow = new();

    /// <summary>True for a program, native library importer, or platform implementation; these may use fixed calling conventions and <c>host.sym</c>.</summary>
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
                Error("N015", i.Span, new($"Cannot find interface `{name}`") {
                    Help = near is null ? "Include the file declaring that interface on the command line." : $"Did you mean `{near}`?",
                }, near is null ? Stand(new Span(syntax.Token(TokenKind.Name, 2)!.Value.Start, i.End), "") : Replace(i.Span, near));
            }
        }
        // Modules importing a native library are linked into a program rather than mapped as an image.
        var native = syntax.All(SyntaxKind.Foreign).Any(f => f.Token(TokenKind.String) is not null);
        reachesOs = platform || native || syntax.Child(SyntaxKind.Entry) is not null;
    }

    /// <summary>Checks a module and returns its typed symbol tree.</summary>
    /// <param name="previous">Layout for <c>old</c>. Without it the checker discards the migration after checking what it can.</param>
    /// <param name="interfaces">Declared interfaces mapped to whether each is a platform interface; null skips implementation checks.</param>
    /// <param name="broken">Modules in this compilation that failed to check.</param>
    /// <param name="known">Names of every module and interface in the source set.</param>
    /// <param name="below">Built dependency modules available for compile-time constant evaluation.</param>
    /// <param name="answers">Cached constant-evaluation results from a previous check.</param>
    /// <param name="examples">True to include <c>example</c> and <c>property</c> blocks as functions (excluded from build artifacts).</param>
    /// <param name="settled">True if <c>migrate</c> is finished or has no previous state, skipping its check.</param>
    /// <param name="given">Concrete module number inputs supplied by the world; null leaves them symbolic.</param>
    /// <param name="pieces">Takes each body kept there whose text and names mean what they did, and keeps each body checked without a message.</param>
    /// <param name="beyond">Finds the interface of a module that is not imported, for a call through a value of its types.</param>
    public static ModuleSymbol Check(Syntax syntax, Diagnostics diagnostics, IReadOnlyDictionary<string, ModuleInterface> imports, LayoutDescriptor? previous = null, IReadOnlyDictionary<string, bool>? interfaces = null, IReadOnlyCollection<string>? broken = null, IReadOnlyCollection<string>? known = null, bool examples = false, bool settled = false, IReadOnlyDictionary<string, ModuleProduct>? below = null, IReadOnlyDictionary<(Digest Body, string Given), BigInteger[][]>? answers = null, Seq<Seq<UInt128>>? given = null, Pieces? pieces = null, Func<string, ModuleInterface?>? beyond = null) {
        var c = new Checker(syntax, diagnostics, new Doors(imports, known ?? [.. imports.Keys], below, beyond), previous, interfaces, broken) { examples = examples, answered = answers, settled = settled, given = given, pieces = pieces };
        c.Module();
        if (!diagnostics.Any && c.untold.Count > 0 && c.lost.Count == 0 && !c.IsBeside) {
            c.module.Silent = c.unsaid ?? (() => throw new InvalidOperationException($"'{c.Text(c.untold[0])}' in {c.module.Name} was refused without a word"));
        }
        // Draft checks still inspect `migrate`, but have no prior layout to compile it against.
        if (previous is null) c.module.Migrate = null;
        c.module.References = c.Owned();
        c.module.Asked = [.. c.doors.Asked];
        return c.module;
    }

    /// <summary>Parses and validates the function signatures declared by an interface.</summary>
    public static IReadOnlyList<FunctionSymbol> Heads(Syntax syntax, Diagnostics diagnostics) {
        var c = new Checker(syntax, diagnostics, new Doors(new Dictionary<string, ModuleInterface>(), []), null, null, null);
        foreach (var s in syntax.All(SyntaxKind.InterfaceFunction)) {
            if (s.Declared is { } n && c.Declare(s.TextOf(n), What.Function, n.Span)) {
                var f = new FunctionSymbol(s.TextOf(n), s) { Exported = true };
                c.Header(f);
                c.Exportable(f);
            }
        }
        return c.module.Functions;
    }

    /// <summary>Returns the modules imported by <paramref name="syntax"/> (including owner inputs) in source order.</summary>
    public static IEnumerable<(string Name, Span Span)> ImportsOf(Syntax syntax) =>
        syntax.Nodes.Where(n => n.Kind is SyntaxKind.Import or SyntaxKind.Input).Select(i => i.Kind == SyntaxKind.Input ? OwnerOf(syntax, i) : i.Token(TokenKind.Name, 1) is { } t ? (syntax.TextOf(t), t.Span) : null)
            .OfType<(string, Span)>().Concat(PopulationsOf(syntax).Take(1).Select(x => (PlacesIn, x.Field.Nodes[0].Span)))
            .Concat(LocalPopulations(syntax).Take(1).Select(t => (PlacesIn, t.Span))).DistinctBy(i => i.Item1);

    /// <summary>The types of the populations that the bodies of a module declare as locals, as `var units: [Unit; ..=8]`.</summary>
    static IEnumerable<Syntax> LocalPopulations(Syntax s) => s.Nodes.SelectMany(n => n.Kind is SyntaxKind.Var or SyntaxKind.Let ? n.Nodes.Where(IsPopulation) : LocalPopulations(n));

    /// <summary>Returns a candidate owner module for an unqualified input type not defined locally or by the language.</summary>
    static (string Name, Span Span)? OwnerOf(Syntax module, Syntax input) =>
        input.Nodes.Count > 0 && input.Nodes[0] is { Kind: SyntaxKind.NamedType } t && t.Token(TokenKind.Dot) is null && t.Text is var name && !Language.Contains(name)
            && !module.Nodes.Any(n => n.Kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.Function or SyntaxKind.Script && n.Declared is { } own && n.TextOf(own) == name) ? (name, t.Span) : null;

    public static string? NameOf(Syntax s, int nth) => s.Token(TokenKind.Name, nth) is { } t ? s.TextOf(t) : null;

    /// <summary>Returns whether any imported module failed to check, exposes only a partial interface, or lacks code needed for constant evaluation.</summary>
    bool IsBeside => codeless || module.Imports.Any(broken.Contains) || doors.Every.Any(d => d.IsPartial);
    /// <summary>True when something here needs a module that reported errors of its own: a constant its code, a call through a value the functions of its type.</summary>
    bool codeless;
    /// <summary>Deferred callback that reports the first suppressed diagnostic if checking produced no other error.</summary>
    Action? unsaid;
    /// <summary>Spans whose meaning is broken due to an earlier error in this or an imported module.</summary>
    readonly List<Span> untold = [];
    bool Untold(Span of) => untold.Any(u => of.Start <= u.Start && u.End <= of.End)
        || (locals.Values.Where(v => v.Type.IsBroken).Select(v => v.Name)).Concat(constantValues.Where(c => c.Value is { Type.IsUnknown: true } && !(tableTypes.TryGetValue(c.Key, out var of) && !of.IsBroken)).Select(c => c.Key))
            .Concat(module.Fields.Where(f => f.Variable.Type.IsBroken).Select(f => f.Variable.Name)).Concat(module.Imports.Where(i => broken.Contains(i) || doors.To(i) is null)).Concat(miscounted).Any(n => Names(of, n));

    /// <summary>Returns whether identifier <paramref name="name"/> occurs as a whole word within <paramref name="of"/>.</summary>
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

    /// <summary>Suppresses dependent errors in spans containing a failure, range checks involving uncertain variables and errors caused by recovery.</summary>
    void Error(string code, Span span, Message message, params Edit[] fix) {
        wrongs++;
        if (code is not ("T018" or "T033" or "N002" or "N003") && Untold(span) || code[0] == 'R' && (code == "R011" || source.Slice(span).Any(char.IsAsciiLetter)) && Doubtful(Span.Between(Span.At(Math.Min(statementStart ?? span.Start, span.Start)), span)) || Lost(code, span, message) || Follows(code, span)) {
            unsaid ??= () => diagnostics.Add(code, source, span, message, fix);
            return;
        }
        untold.Add(span);
        if (summing && compound is { Compound: { } value } sum && span.Start >= value.Span.Start && span.End <= value.Span.End) {
            fix = Lengthened(sum, fix);
        }
        if (code is "T001" or "T006" && message.Name is null && Find(source.Slice(span)) is { } wrong) {
            message = message with { Name = $"{wrong.Name} of {wrong.Span.Start}" };  // Group repeated errors for the same mistyped local.
        }
        diagnostics.Add(code, source, span, message, fix);
    }

    /// <summary>Declarations whose name is taken or disagrees with their overload, so references to the intended name are missing.</summary>
    readonly List<Span> misnamed = [];
    /// <summary>Functions whose fixed-point and floating-point overloads have mismatched parameter names, storing all names from both.</summary>
    readonly Dictionary<string, HashSet<string>> unlike = new(StringComparer.Ordinal);
    /// <summary>Tables whose element count disagrees with the declared length.</summary>
    readonly HashSet<string> miscounted = new(StringComparer.Ordinal);
    /// <summary>Start offsets of tokens parsed as argument names.</summary>
    readonly HashSet<int> naming = [];
    /// <summary>Spans in <see cref="Tree.Muddled"/> that have already reported an error.</summary>
    readonly HashSet<Span> muddled = [];

    /// <summary>Returns whether an error is a consequence of an earlier error (duplicate in a muddled span, or unknown name after a failed declaration).</summary>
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
            return true;  // The type parameter of a generic function whose signature was rejected.
        }
        if (misnamed.Count == 0 && lost.Count == 0 || current.Syntax.Kind is not (SyntaxKind.Function or SyntaxKind.ForeignFunction)) {
            return false;
        }
        var body = current.Syntax.Span;
        if (Lost(new Span(body.Start, current.Syntax.Child(SyntaxKind.Block)?.Span.Start ?? body.End))) {
            return true;  // The name may be a parameter in the part of the signature that was lost.
        }
        return misnamed.Concat(lost).Any(m => body.Start <= m.Start && m.End <= span.Start) && Nearest.To(name, Visible()) is null;
    }

    /// <summary>Returns whether a recovery span touches <paramref name="span"/>.</summary>
    bool Lost(Span span) => lost.Any(l => l.Start <= span.End && span.Start <= l.End);

    bool Lost(string code, Span span, Message message) {
        if (lost.Count == 0) {
            return false;
        }
        var name = source.Slice(span).Split('.')[^1];
        return Lost(span) || Headless.Any(n => Names(span, n) || code is "N001" or "N010" or "N008" && name.Length > 0 && n.StartsWith(name, StringComparison.Ordinal)) || code[0] is 'N' or 'D' && lost.Any(l => Names(l, name) && Declares(l, name, span, message))
            || code == "A007" && lost.Any(l => current.Syntax.Span.Start <= l.Start && l.Start < current.Syntax.Span.End);
    }

    /// <summary>Returns whether a damaged region <paramref name="there"/> may declare <paramref name="name"/> for the use at <paramref name="here"/>.</summary>
    bool Declares(Span there, string name, Span here, Message message) {
        var item = module.Syntax.Nodes.FirstOrDefault(n => n.Span.Start <= there.Start && there.End <= n.Span.End);
        if (item.Tree is not null && item.Child(SyntaxKind.Block) is { } block && block.Span.Start <= there.Start) {
            // Block-scoped names cannot apply before the damaged region or outside the enclosing item.
            var word = System.Text.RegularExpressions.Regex.Escape(name);
            return there.Start <= here.Start && here.End <= item.Span.End
                && System.Text.RegularExpressions.Regex.IsMatch(source.Slice(there), $@"\b(let|var|for)\b[^=]*\b{word}\b|\(?\b{word}\b\)?\s*\{{|\b{word}\s*:");
        }
        return !(item.Tree is not null && item.Kind == SyntaxKind.Struct && item.Declared is { } of && message.Owner is { } owner && owner != item.TextOf(of));
    }

    /// <summary>Source spans damaged during parsing or checker recovery.</summary>
    readonly List<Span> lost;
    void LoseLine(Span of) {
        wrongs++;
        // A mistake in the last word of a file names the place after it, which is past the text.
        var length = source.Text.Length;
        var end = source.Text.IndexOf('\n', Math.Min(of.End, length));
        lost.Add(new Span(Math.Min(of.Start, length), end < 0 ? length : end));
    }
    /// <summary>True if any error, broken span, or parse recovery occurred (suppressing compile-time evaluation).</summary>
    bool Refused => diagnostics.Any || untold.Count > 0 || lost.Count > 0;
    /// <summary>Names of declarations whose headers were damaged during parsing.</summary>
    HashSet<string> Headless => headless ??= [.. Unread()];
    HashSet<string>? headless;
    IEnumerable<string> Unread() => tree.Lost.Count == 0 ? [] : module.Syntax.Nodes.Concat(module.Syntax.All(SyntaxKind.Foreign).SelectMany(f => f.All(SyntaxKind.ForeignFunction))).Where(n => n.Declared is not null && new Span(n.Span.Start, n.Child(SyntaxKind.Block)?.Span.Start ?? n.Span.End) is var head && tree.Lost.Any(l => l.Start < head.End && head.Start < l.End))
        .Select(n => n.TextOf(n.Declared!.Value));
    Tree tree => module.Syntax.Tree;

    bool Doubtful(Span of) => flow.InDoubt.Any(v => Names(of, v.Name));

    /// <summary>Propagates uncertainty to variables mentioned in a statement or condition containing a broken subexpression.</summary>
    void Doubt(Syntax s, bool asks = true) {
        if (untold.Count == 0 && !IsBeside) {
            return;
        }
        var of = new HashSet<Variable>();
        void Walk(Syntax x) {
            if (x.Kind == SyntaxKind.Name) {
                if (Find(x.Text) is { } v) of.Add(v);
                // Assume an unresolved identifier meant its nearest local (or any local).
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

    /// <summary>Checks independent subexpressions (unresolved names and malformed calls) skipped beside an earlier error.</summary>
    void Missed(Syntax s) {
        foreach (var n in s.Nodes.Where(n => n.Kind is not (SyntaxKind.Block or SyntaxKind.Bindings or SyntaxKind.For or SyntaxKind.Conditional or SyntaxKind.Arm))) {
            if (n.Kind is SyntaxKind.Name ? !naming.Contains(n.Span.Start) && Find(n.Text) is null && !declared.ContainsKey(n.Text) && !(s.Kind == SyntaxKind.Invoke && n.First == s.First) && !Language.Contains(n.Text)
                : n.Kind == SyntaxKind.Invoke && (n.Nodes[0] is { Kind: SyntaxKind.Name } callee ? functions.GetValueOrDefault(callee.Text)?.Result
                    : n.Nodes[0] is { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Name } from] } far && module.Imports.Contains(from.Text) ? doors.To(from.Text)?.Function(NameOf(far, 0) ?? "")?.Result : null) is not (null or Ty.Maybe)) {
                Unwrapped(() => Bind(n, null));
            }
            Missed(n);
        }
    }
    static Edit Replace(Span span, string text) => new(span, text);
    /// <summary>Creates an edit that tools can try but must not show as a suggested repair.</summary>
    static Edit Stand(Span span, string text) => new(span, text, Trust.Placeholder);
    static Edit Insert(int at, string text) => new(Span.At(at), text);
    static Edit StandAt(int at, string text) => Stand(Span.At(at), text);
    string Text(Span span) => source.Slice(span);

    /// <summary>Module functions shadowed by a local value or parameter. A name before <c>(</c> calls the function; elsewhere it reads the value (spec/lang.md §4).</summary>
    readonly Dictionary<string, (string What, Span Span)> beside = new(StringComparer.Ordinal);

    bool Declare(string name, string what, Span span) {
        if (what is What.Local or What.Parameter && declared.TryGetValue(name, out var function) && function.What is What.Function or What.Foreign) {
            beside[name] = function;
            declared[name] = (what, span);
            return true;
        }
        if (declared.TryGetValue(name, out var other)) {
            Error("N002", span, new($"Name `{name}` is already declared") {
                Name = other.What is What.Local or What.Parameter ? null : name,
                Note = $"`{name}` already names {other.What} in this scope.",
                Places = other.Span.Length > 0 ? [(other.Span, "first declared here")] : [],
                Help = "Rename one of the declarations.",
            }, Stand(span, Fresh(name)));
            return false;
        }
        declared.Add(name, (what, span));
        return true;
    }

    /// <summary>Rejects function names reserved for a module's <c>tick</c> or <c>migrate</c> block.</summary>
    bool Taken(string name, Span span, Syntax s) {
        if (name is not ("tick" or "migrate")) {
            return false;
        }
        Error("N002", span, new($"Function name `{name}` is reserved for a `{name}` block") {
            Help = $"Write `{name} {{ ... }}` for the block that {(name == "tick" ? "runs in each tick" : "takes over an earlier state")}, or give the function another name.",
        }, s.Child(SyntaxKind.Parameters)?.Nodes.Count is null or 0 && ResultNode(s) is null && s.Child(SyntaxKind.Block) is { } body ? Stand(new Span(s.Span.Start, body.Span.Start), $"{name} ") : Stand(span, Fresh(name)));
        return true;
    }

    string Fresh(string name) => Enumerable.Range(2, 1000).Select(n => name + n).First(n => !declared.ContainsKey(n));

    /// <summary>Evaluates a world-supplied module number argument, or returns null after reporting an error.</summary>
    internal static Seq<UInt128>? NumberOf(Syntax value, Ty type, string name, IReadOnlyDictionary<string, ModuleInterface> modules, Diagnostics diagnostics) {
        var c = new Checker(value, diagnostics, new Doors(modules, [.. modules.Keys]), null, null, null);
        foreach (var m in modules.Keys) {
            c.declared.Add(m, ("an import", default));
            c.module.Imports.Add(m);
        }
        // Out-of-range checks use the world's error wording below.
        if (c.ConstantExpression(value, type is Ty.Plain p ? p.Bare : type, $"input `{name}`") is not { Type.IsUnknown: false } known) {
            return null;
        }
        var lanes = Lanes(known, type);
        if (type is Ty.Plain { Limits: { } within } of && Literals.Numbers(of.Type, lanes).Where(n => n < within.Low || n > within.High).Select(n => (BigInteger?)n).FirstOrDefault() is { } outside) {
            string Said(BigInteger n) => Bounds.Spell(of.Type.Kind, n);
            c.Error("T002", value.Span, new($"Value `{Said(outside)}` for `{name}` is outside `{Said(within.Low)}..={Said(within.High)}`") { Help = $"Pass a value in `{Said(within.Low)}..={Said(within.High)}`." }, of.Type.IsVector ? Stand(value.Span, Zero(type)) : Stand(value.Span, Said(outside < within.Low ? within.Low : within.High)));
            return null;
        }
        return lanes;
    }

    /// <summary>Returns all lanes of a constant expression, broadcasting scalars to fill vectors.</summary>
    static Seq<UInt128> Lanes(Expr known, Ty type) => type.Pir is { IsWide: true } ? Constants(known, type).SelectMany(w => w).ToArray() : Constants(known, type)[0] is var l && l.Count == type.Held!.Lanes ? l : Enumerable.Repeat(l[0], type.Held!.Lanes).ToArray();

    static Literal Literally(Ty type, Seq<UInt128> lanes) => new(type, lanes) {
        Range = type.Held!.IsFloat ? default : Literals.Numbers(type.Held!, lanes).Select(Range.Exactly).Aggregate((a, b) => a.Join(b)),
    };
    Seq<Seq<UInt128>>? given;

    /// <summary>Returns placeholder lane values for a type (0 when representable).</summary>
    internal static Seq<UInt128> Least(Ty type) => type.Pir is { IsWide: true } wide ? Literals.Words(wide, type.HasZero ? 0 : type.Domain.Low) : Enumerable.Repeat(type.HasZero ? 0 : type is Ty.Enum e ? Literals.Bits(e.Whole, e.Values[0].Number) : Literals.Bits(type.Held!.Element, type.Domain.Low), type.Held!.Lanes).ToArray();

    // ---- Module items

    void NeedsRaw(Span span, string what = "a bare address", string instead = "pass a view [T] or &[T] instead") {
        current.Bare = true;
        if (!module.Raw) {
            Error("E012", span, new(what switch {
                "a bare address" => "`ptr` requires a `raw` module",
                "a cell" => "`cell` requires a `raw` module",
                "implementing a platform interface" => "Only a `raw` module can implement a platform interface",
                "an atomic on an address" => "Atomic operation on a pointer requires a `raw` module",
                "view_from_pointer" => "`view_from_pointer` requires a `raw` module",
                "foreign code" => "`foreign` declarations require a `raw` module",
                _ => $"{char.ToUpperInvariant(what[0])}{what[1..]} requires a `raw` module",
            }) {
                Help = what switch {
                    "a bare address" => "Use a view (`[T]` or `&[T]`) instead.",
                    "a cell" => "Store data in `state` or a `stack` buffer instead.",
                    "implementing a platform interface" => "Import the interface if you only need to call it.",
                    "an atomic on an address" => "Call a function in the module that owns the shared data instead.",
                    "view_from_pointer" => "Accept a view parameter and slice it instead.",
                    "foreign code" => "Import a module with a view-based API instead.",
                    _ => $"{char.ToUpperInvariant(instead[0])}{instead[1..]}.",
                },
            }, Stand(Span.At(module.Syntax.Span.Start), "raw "));
        }
    }

    /// <summary>Gives the inputs that ask for a function of this module, or for a script of it, their types.</summary>
    void Ask(bool forScripts) {
        foreach (var (i, type) in askingOwn.Where(a => scripts.ContainsKey((a.Item2 is { Kind: SyntaxKind.ArrayType, Nodes: [var each, ..] } ? each : a.Item2).Text) == forScripts)) {
            module.Inputs[i] = new Variable(module.Inputs[i].Name, AsksFor(type) ?? Ty.Unknown, VariableKind.Input, module.Inputs[i].Span, i);
        }
    }

    void Module() {
        var items = module.Syntax.Nodes;
        // Register names before resolving definitions so forward references work and cycles can be diagnosed.
        foreach (var s in items.Where(i => i.Kind is SyntaxKind.Struct or SyntaxKind.Enum)) {
            if (s.Declared is { } n && Declare(s.TextOf(n), s.Kind == SyntaxKind.Struct ? "a struct" : "an enum", n.Span)) {
                module.Declarations.Add(s.TextOf(n), s);
            }
        }
        if (module.Declarations.GetValueOrDefault("State") is { Tree: not null } named && module.Syntax.Child(SyntaxKind.State) is not null) {
            Error("N002", named.Declared!.Value.Span, new("Type name `State` conflicts with the module's `state` block") {
                Places = module.Syntax.Child(SyntaxKind.State) is { Span.Length: > 0 } st ? [(st.Span, "`state` block declared here")] : [],
                Help = "Give the type a different name.",
            }, Stand(named.Declared!.Value.Span, "State2"));
        }
        foreach (var s in items.Where(i => i.Kind == SyntaxKind.Constant)) {
            if (s.Declared is { } n && Declare(s.TextOf(n), "a constant", n.Span)) {
                constants.Add(s.TextOf(n), s);
            }
        }
        foreach (var s in items.Where(i => i.Kind == SyntaxKind.Script)) {
            if (s.Declared is { } n && Declare(s.TextOf(n), "a script", n.Span)) {
                scripts.Add(s.TextOf(n), new ScriptSymbol(s.TextOf(n), s));
            }
        }
        foreach (var i in items) {
            Declaration(i);
        }
        Ask(false);
        foreach (var name in module.Declarations.Keys) {
            if (AnyOf(module.Declarations[name]) is { Count: > 0 } any) {
                if (OpenStruct(name, module.Declarations[name], any) is Ty.Record open) module.Structs[name] = open;
                continue;
            }
            if (LanesOfStruct(name, module.Declarations[name]) is { } laned) {
                foreach (var k in laned.Counts) {
                    if (Instance(name, module.Declarations[name], laned.Span, k) is Ty.Record one) {
                        module.Structs[one.Name] = one;
                    }
                }
                continue;
            }
            if (module.Declarations[name].Kind == SyntaxKind.Struct && module.Declarations[name].Child(SyntaxKind.Where) is not null) {
                continue;  // Invalid `where` clause was already reported.
            }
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
                && ConstantExpression(start, v.Type, $"the default for input `{v.Name}`") is { Type.IsUnknown: false } known) {
                module.Numbers[i] = (v, Lanes(known, v.Type));
            }
        }
        if (items.Any(i => i.Kind == SyntaxKind.Script && Seconds(i))) {
            var rate = new Variable(ScriptSymbol.Rate, new Ty.Plain(PType.U32, new Bounds(1, ScriptSymbol.MostRate)), VariableKind.Number, default, module.Numbers.Count);
            if (given is { } all) {
                constants.Add(rate.Name, module.Syntax);
                constantValues.Add(rate.Name, Literally(Ty.U32, all[module.Numbers.Count]));
            }
            module.Numbers.Add((rate, new UInt128[] { ScriptSymbol.UsualRate }));
        }
        State(items);
        Ask(true);  // What a script takes and returns is known with the state.
        meanings.Clear();  // A constant call can ask for them before the state and its inputs are read.
        foreach (var g in generics.Values) {
            Checked(g);
            diagnostics.AddRange(g.Problems);
            // Exported generics are checked and specialized for every valid type in their group.
            foreach (var k in g.Syntax.Exported && g.Problems.Count == 0 ? g.Choices.Where(g.Fit.Contains) : []) {
                Version(g, k);
            }
        }
        // Keep fields and inputs in Find for out-of-reach diagnostics, but reserve their names only where they are in scope.
        foreach (var field in module.Fields.Select(f => f.Variable).Concat(module.Inputs).Concat(module.Numbers.Select(n => n.Variable))) {
            declared.Remove(field.Name);
        }
        foreach (var f in module.Functions.ToList()) {
            Function(f);
            if (f is { Asker: not null, Exported: true }) Entered(f);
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
                Error("N002", taken.Syntax.Declared!.Value.Span, new("Function name `begin` conflicts with the module's `begin` block") {
                    Places = s.Span.Length > 0 ? [(s.Span, "`begin` block declared here")] : [],
                    Help = "Rename the function.",
                }, Replace(taken.Syntax.Declared!.Value.Span, Fresh("begin")));
            }
            module.Begin = Simulated(s, "begin");
        });
        foreach (var s in scripts.Values) {
            Stepped(s);
            if (s.Exported) Entered(s);
        }
        Once(items, SyntaxKind.Tick, "tick", s => module.Tick = Simulated(s, "tick"));
        if (module.Tick is null && (scripts.Count > 0 || ShowsLeft)) {
            module.Tick = new FunctionSymbol("tick", scripts.Count > 0 ? scripts.GetAt(0).Value.Syntax : items.First(i => i.Kind == SyntaxKind.Pass)) { Effect = Effect.Sim };
            module.Tick.After = Pass(module.Tick);
        }
        if (examples) {
            // Examples pass state and inputs explicitly. The state they create can run `begin`.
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

    /// <summary>Checks that at most one declaration of <paramref name="kind"/> appears in the module.</summary>
    void Once(List<Syntax> items, SyntaxKind kind, string what, Action<Syntax> check) {
        var all = items.Where(i => i.Kind == kind).ToList();
        foreach (var extra in all.Skip(1)) {
            Error("N003", extra.Span, new($"Duplicate `{what}` block in module") {
                Places = all[0].Span.Length > 0 ? [(all[0].Span, "first declared here")] : [],
                Help = $"Keep only one `{what}` block in the module.",
            }, Stand(extra.Span, ""));
        }
        if (all.Count > 0) {
            check(all[0]);
        }
    }

    /// <summary>Inputs that ask for a function of this module, by index, with their types.</summary>
    readonly List<(int Input, Syntax Type)> askingOwn = [];

    void Declaration(Syntax s) {
        Token? Name(int nth) => s.Token(TokenKind.Name, nth);
        switch (s.Kind) {
            case SyntaxKind.Import when Name(1) is { } n && module.Syntax.All(SyntaxKind.Input).Any(i => OwnerOf(module.Syntax, i)?.Name == s.TextOf(n)):
                Error("N002", s.Span, new($"Redundant `import {s.TextOf(n)}`") {
                    Note = $"An `input` declaration already imports `{s.TextOf(n)}`.",
                    Help = "Remove this `import`. See `puckc explain N002.import`.",
                }, Replace(s.Span, ""));
                break;
            case SyntaxKind.Import when Name(1) is { } n:
                if (Declare(s.TextOf(n), "an import", n.Span) && doors.To(s.TextOf(n)) is null && !broken.Contains(s.TextOf(n))) {
                    var near = doors.Near(s.TextOf(n), k => k != module.Name && !declared.ContainsKey(k));
                    Error("N004", n.Span, new($"Cannot find module `{s.TextOf(n)}`") {
                        Name = s.TextOf(n),
                        Help = near is null ? "Pass its file or directory on the command line (for example `puckc check mine src/std`)." : $"Did you mean `{near}`?",
                    }, near is null ? Stand(s.Span, "") : Replace(n.Span, near));
                }
                module.Imports.Add(s.TextOf(n));
                break;
            case SyntaxKind.Input when Name(1) is { } n && AsksOwn(module.Syntax, s.Nodes.FirstOrDefault()):
                if (Declare(s.TextOf(n), "an input", n.Span)) {
                    askingOwn.Add((module.Inputs.Count, s.Nodes[0]));  // Its function may stand further down.
                    module.Inputs.Add(new Variable(s.TextOf(n), Ty.Unknown, VariableKind.Input, n.Span, module.Inputs.Count));
                }
                break;
            case SyntaxKind.Input when Name(1) is { } n: {
                var asked = OwnerOf(module.Syntax, s);
                if (asked is { } owner && !declared.ContainsKey(owner.Name)) {
                    declared.Add(owner.Name, ("an import", owner.Span));
                    module.Imports.Add(owner.Name);
                    // Who looks at the members of another module's population asks the same places.
                    if (doors.To(owner.Name)?.Type("State") is { } state && PopulationsIn(state).Any() && !module.Imports.Contains(PlacesIn)) module.Imports.Add(PlacesIn);
                }
                var type = asked is not null ? Asked(s.Nodes[0]) : AsksFor(s.Nodes.FirstOrDefault()) is { } line ? line : s.Nodes.Count > 0 ? Shown(s.Nodes[0]) ?? Stored(s.Nodes[0]) : Ty.Unknown;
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
                    Error("T009", s.Nodes[1].Span, new($"Input `{s.TextOf(n)}` cannot have a default value") {
                        Note = "Only numeric, boolean, and enum inputs accept defaults.",
                        Help = "Remove the default value.",
                    }, Stand(new Span(s.Nodes[0].Span.End, s.Span.End), ""));
                }
                if (type is Ty.Owner) {
                } else if (!type.IsUnknown && !type.IsSeat && !type.IsPort && type.Asking is null) {
                    Error("T009", s.Nodes[0].Span, type is Ty.Array ? new($"Invalid input type `{type}`") {
                        Note = "A port has no value until the other world's export arrives, and a seat supplies an array of optional structs.",
                        Help = $"Declare `{type}?` to read an array of another world.",
                    } : new($"Invalid input type `{type}`") {
                        Note = "Use a number, vector, `bool`, payload-free enum, owner module, zero-initialized seat struct, array of optional structs or, for a port, an optional value or a function of another world.",
                        Help = "Change the input type to a supported input type.",
                    }, Stand(s.Span, ""));
                    type = Ty.Unknown;
                }
                if (Declare(s.TextOf(n), "an input", n.Span)) {
                    module.Inputs.Add(new Variable(s.TextOf(n), type, VariableKind.Input, n.Span, module.Inputs.Count));
                }
                break;
            }
            case SyntaxKind.Random when Name(1) is { } n:
                Source(s, n);
                break;
            case SyntaxKind.Cell when Name(1) is { } n:
                NeedsRaw(s.Span, "a cell", "keep data in state or a stack buffer instead");
                if (Declare(s.TextOf(n), "a cell", n.Span)) {
                    module.Cells.Add(s.TextOf(n));
                }
                break;
            case SyntaxKind.Function: {
                if (s.Declared is { } over && generics.TryGetValue(s.TextOf(over), out var several) && s.Child(SyntaxKind.Where) is not null && Floats(s) && !Floats(several.Syntax) && several.Forms.Count == 1) {
                    Generic(s, several.Name, several);
                } else if (s.Declared is { } again && functions.TryGetValue(s.TextOf(again), out var first) && Floats(s) && !Floats(first.Syntax) && !functions.ContainsKey(first.Name + FunctionSymbol.Float)) {
                    var form = new FunctionSymbol(first.Name + FunctionSymbol.Float, s) { Exported = s.Exported, Effect = Effect.Gpu };
                    Header(form);
                    if (!form.Parameters.Select(p => p.Name).SequenceEqual(first.Parameters.Select(p => p.Name))) {
                        var absent = first.Parameters.Select(p => p.Name).Except(form.Parameters.Select(p => p.Name)).FirstOrDefault();
                        unlike[first.Name] = [.. form.Parameters.Concat(first.Parameters).Select(p => p.Name)];
                        Error("T033", again.Span, new($"Floating-point overload `{first.Name}` must share parameter names with the first declaration") {
                            Name = absent,
                            Note = $"Expected parameters {string.Join(", ", first.Parameters.Select(p => $"`{p.Name}`"))}.",
                            Places = first.Syntax.Span.Length > 0 ? [(first.Syntax.Span, "first declaration here")] : [],
                            Help = "Match the floating-point overload's parameter names to the fixed-point declaration.",
                        }, Stand(s.Span, ""));
                    }
                } else if (s.Declared is { } n && !Taken(s.TextOf(n), n.Span, s) && Declare(s.TextOf(n), What.Function, n.Span)) {
                    if (AnyOf(s) is { Count: > 0 } any) {
                        OpenFunction(s, s.TextOf(n), any);
                        break;
                    }
                    if (s.Child(SyntaxKind.Where) is not null) {
                        Generic(s, s.TextOf(n));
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

    // ---- Structs, enums, and flag sets

    /// <summary>Resolves a built-in or module-local type by name, building its definition on first use.</summary>
    Ty? Own(string name, Span use) {
        if (ChosenBy(name) is { } version) {
            return version;
        }
        if (LeftOpen(name) is { } stands) {
            return stands;
        }
        if (types.TryGetValue(name, out var made)) {
            return made;
        }
        if (!module.Declarations.TryGetValue(name, out var s)) {
            return null;
        }
        if (AnyOf(s) is { Count: > 0 } any) {
            return Ungiven(use, name, any);
        }
        if (LanesOfStruct(name, s) is { } laned) {
            var first = $"{name}({laned.Counts[0]})";
            Error("T040", use, new($"Struct `{name}` requires a lane count") {
                Help = $"Write `{first}`, or `{name}({laned.Span})` inside a function parameterized over `{laned.Span}`.",
            }, Stand(use, first));
            return Ty.Unknown;
        }
        if (!making.Add(name)) {
            Error("N006", use, new($"Type `{name}` depends on its own definition") {
                Note = "A type containing itself by value would have no finite size.",
                Help = "Break the dependency, for example by storing an index instead of a nested value.",
            }, Stand(use, "ptr"));
            return Ty.Unknown;
        }
        // The declaration stands outside the function or struct that names it.
        var saved = leftOpen;
        leftOpen = [];
        made = s.Kind == SyntaxKind.Struct ? Struct(s, name) : Numbered(s, name);
        leftOpen = saved;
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
            var type = InState(m, name);
            if (type is Ty.Population && (leftOpen.Count > 0 || s.Child(SyntaxKind.Where) is not null)) {
                Error("T048", m.Nodes[0].Span, new("A struct that leaves something open cannot hold a population") { Help = "Declare one struct for each kind of member." }, Stand(m.Nodes[0].Span, "u32"));
                type = Ty.Unknown;
            }
            if (!type.IsBroken) {
                var (size, a) = Measure.Of(type.InMemory(), LayoutRule.State);
                align = Math.Max(align, a);
                var next = ((end + a - 1) / a * a) + size;
                if ((next + align - 1) / align * align > int.MaxValue) {
                    Error("R008", m.Nodes[0].Span, new($"Struct `{name}` exceeds the {int.MaxValue}-byte size limit") { Help = "Reduce member sizes or array lengths so the struct fits in 2147483647 bytes." }, Stand(m.Nodes[0].Span, "u8"));
                    type = Ty.Unknown;
                } else {
                    end = next;
                }
            }
            if (members.Any(x => x.Name == m.TextOf(mn))) {
                Error("N002", mn.Span, new($"Duplicate member `{m.TextOf(mn)}` in struct `{name}`") { Help = $"Rename one of the `{m.TextOf(mn)}` members." }, Stand(mn.Span, m.TextOf(mn) + "2"));
            } else {
                members.Add(new Ty.Member(m.TextOf(mn), type, EarlierNames(m)) { Start = Begin(m, type, m.TextOf(mn)) });
            }
        }
        foreach (var script in scripts.Values.Where(x => x.Of == name)) {
            Shapes();
            if (members.Any(x => x.Name == script.Name)) {
                Error("N002", script.Syntax.Declared!.Value.Span, new($"`{name}` has a member `{script.Name}`, and its script needs that name") { Help = "Rename one of them." }, Stand(script.Syntax.Declared!.Value.Span, script.Name + "2"));
                continue;
            }
            members.Add(new Ty.Member(script.Name, script.Type!, EarlierNames(script.Syntax)) { Start = script.Type!.Starts.ToArray() });
        }
        // A tick finds who is due by rows that lie behind each population whose members have scripts: those of the state in the
        // state, those of a struct in the struct, so that each struct holds the rows of its own populations.
        if (members.Count > 0 && RowsOf(members.Select(x => x.Type)) is { } due) members.Add(new Ty.Member(Scripts.Rows, due, Seq<string>.Empty) { Start = due.Starts.ToArray() });
        if (members.Count == 0) {
            Error("T010", s.Declared!.Value.Span, new($"Struct `{name}` must declare at least one member") { Help = "Add at least one member to the struct." }, StandAt(s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End, " value: i32 "));
        }
        var made = new Ty.Record(name, members.ToArray(), Lineages(s, SyntaxKind.Member, members.Select(m => m.Name), "a member").Select(r => r.Name).ToArray(), "") { Positional = s.Positional };
        if (made.Positional && (s.All(SyntaxKind.Member).Count() == 1 || members.Count > 0 && members[0].Type == Ty.Ptr && members.Skip(1).All(m => m.Start is not null || m.Type.Begins))) {
            Error("T010", s.Declared!.Value.Span, new($"`positional struct {name}` can be written with one value") {
                Note = $"`{name}(p)` with one value reads a `{name}` at the address `p`.",
                Help = "Leave out `positional`, and name the member where a value is written.",
            }, Stand(s.Token(TokenKind.Name, s.Exported ? 1 : 0)!.Value.Span, ""));
        }
        return s.Child(SyntaxKind.Fact) is null ? made : made with { Facts = FactsOf(s, made) };
    }

    /// <summary>Evaluates a struct member's default value, if declared.</summary>
    Seq<Seq<UInt128>>? Begin(Syntax m, Ty type, string name) {
        if (m.Nodes.Skip(1).Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault() is not { } value || type.IsBroken) {
            return null;
        }
        if (type is Ty.Array array) {
            if (Elements(value, array, $"the default of `{name}`") is { } elements) {
                return elements;
            }
            if (value.Text == "0" && array.HasZero) {
                return new(array.Flat.Element.Starts.ToArray());
            }
            Error("A004", value.Span, AsElements(array), Begins(array) is { } listed ? Stand(value.Span, listed) : Stand(m.Nodes[0].Span, "u32"));
            return new(array.Flat.Element.Starts.ToArray());  // Default was supplied but invalid; avoid cascading A003.
        }
        if (type is Ty.View) {
            // It begins as zeros, which show nothing.
            if (value is { Kind: SyntaxKind.List, Nodes.Count: 0 } || type.IsText && value.Kind == SyntaxKind.Text && string.IsNullOrEmpty(value.Tree.ValueAt(value.First))) return new(type.Starts.ToArray());
            Error("A004", value.Span, new($"A view begins with nothing to show, and {Quoted(value.Text, "this default")} is more") {
                Note = "A default is the same in each struct and lies nowhere, so a view has none but the empty one.",
                Help = $"Write `= {(type.IsText ? "\"\"" : "[]")}`, and give `{name}` where a value is made.",
            }, Stand(value.Span, type.IsText ? "\"\"" : "[]"));
            return new(type.Starts.ToArray());
        }
        if (type.InPlace || type.Held is null && type is not (Ty.Record or Ty.Enum)) {
            Error("A004", value.Span, type.InPlace ? new($"`{type}` cannot have a whole-value default here") {
                    Note = "In-place array types cannot take a struct-member default here.",
                    Help = "Set defaults on individual members instead.",
                }
                : new($"Type `{type}` cannot have a default value") { Help = "Remove the default value." }, Stand(new Span(m.Nodes[0].Span.End, value.Span.End), ""));
            return null;
        }
        return ConstantExpression(value, type, $"the default of `{name}`") is { Type.IsUnknown: false } known ? new Seq<Seq<UInt128>>(Constants(known, type)) : null;
    }

    /// <summary>Evaluates an array default initializer (element list, formula, or uniform enum variant).</summary>
    Seq<Seq<UInt128>>? Elements(Syntax v, Ty.Array array, string what) {
        static Ty.Table AsTable(Ty.Array a) => new(a.Element is Ty.Array row ? AsTable(row) : a.Element, a.Count);
        var listing = AsTable(array);
        var (cell, sizes) = listing.Flat;
        if (v.Kind is SyntaxKind.Name or SyntaxKind.Select && TableNamed(v) is var (type, rows)) {
            if (type == listing) return new(rows.SelectMany(r => r).ToArray());
            Error("T001", v.Span, new($"Expected `{listing}`, but `{v.Text}` is `{type}`"), Stand(v.Span, Listing(array)));
            return new(cell.Starts.ToArray());
        }
        if (!cell.InPlace && (sizes.Length > 1 && v.Kind == SyntaxKind.List || v.Kind == SyntaxKind.Text && IsBytes(cell))) {
            var all = RowsOf(listing, v, what);
            var total = sizes.Aggregate(1, (a, b) => a * b);
            return new([.. all.Take(total).SelectMany(e => e), .. Enumerable.Repeat(cell.Starts.ToArray(), Math.Max(0, total - all.Count)).SelectMany(e => e)]);
        }
        if (v.Kind != SyntaxKind.List) {
            // One value fills the array, whatever its shape.
            return cell is Ty.Plain or Ty.Enum { Set: false } && v.Kind != SyntaxKind.Text ? new(Constants(ConstantExpression(v, cell, what), cell)) : null;
        }
        if (array.Element is not { InPlace: false } element) {
            return null;
        }
        var listed = Listed(v.Nodes, element, array.Count, what);
        if (!Untold(v.Span) && (listed.Length > array.Count || listed.Length < array.Count && !element.Begins)) {
            Error("T016", v.Span, new($"{(what.StartsWith("the default of `", StringComparison.Ordinal) ? $"Default for `{what[16..^1]}`" : char.ToUpperInvariant(what[0]) + what[1..])} expects {array.Count} element{(array.Count == 1 ? "" : "s")}, but found {listed.Length}") {
                Help = listed.Length > array.Count ? "Remove the extra elements." : element is Ty.Record ? $"Specify all elements, or give every member of `{element}` a default." : "Specify all elements.",
            }, Stand(v.Span, Listing(array)));
        }
        return new([.. listed.Take(array.Count).SelectMany(e => e), .. Enumerable.Repeat(element.Starts.ToArray(), Math.Max(0, array.Count - listed.Length)).SelectMany(e => e)]);
    }

    static string AsElements(Ty.Array array) => array.Element.InPlace && !array.HasZero
        ? $"`{array}` cannot start at zero or take an element list here"
        : array.Element.InPlace ? $"Omit the default for `{array}` and set defaults on its members" : $"`{array}` accepts a list such as `{Listing(array)}`";

    /// <summary>Returns a placeholder initializer string for an array default, or null if none can be written directly.</summary>
    static string? Begins(Ty.Array array) => array.Element.InPlace && !array.HasZero && array.Flat.Element is not Ty.Enum { Set: false } ? null : Listing(array);

    /// <summary>Formats an array initializer literal or comprehension for placeholder edits.</summary>
    static string Listing(Ty.Array array) => array.Flat.Element is Ty.Enum { Set: false } each ? Zero(each)
        : array.Element.InPlace ? "0" : array.Count > 8 ? $"[for i in 0..{array.Count} {{ {Zero(array.Element)} }}]" : $"[{string.Join(", ", Enumerable.Repeat(Zero(array.Element), array.Count))}]";

    /// <summary>Returns prior names in a <c>from</c> clause followed by empty parentheses (discarded payloads).</summary>
    Seq<string> BareNames(Syntax item) => item.Child(SyntaxKind.Lineage) is { } l
        ? l.All(SyntaxKind.Name).Where(x => x.Text.Length > 0 && Text(new Span(x.Span.End, l.Span.End)).TrimStart().StartsWith('(')).Select(x => x.Text).ToArray() : Seq<string>.Empty;

    internal static Seq<string> EarlierNames(Syntax item) => item.Child(SyntaxKind.Lineage) is { } l ? l.All(SyntaxKind.Name).Select(x => x.Text).Where(x => x.Length > 0).ToArray() : Seq<string>.Empty;

    /// <summary>
    /// Checks that active, <c>from</c>, and <c>retired</c> names in a saved type are pairwise distinct, returning retired names.
    /// </summary>
    List<(string Name, Span Span)> Lineages(Syntax block, SyntaxKind item, IEnumerable<string> names, string what) {
        var keys = names.ToDictionary(n => n, _ => what, StringComparer.Ordinal);
        foreach (var f in block.Nodes.Where(n => n.Kind == item || n.Kind == SyntaxKind.Retired)) {
            if (f.Child(SyntaxKind.Lineage) is not { } lineage) {
                continue;
            }
            foreach (var n in lineage.All(SyntaxKind.Name).Where(n => n.Span.Length > 0)) {
                if (keys.TryGetValue(n.Text, out var other)) {
                    Error("F001", n.Span, new($"`{n.Text}` cannot be used in `from` because it is already {other}") {
                        Note = "Saved identities cannot be reused.",
                        Help = $"Remove `from {n.Text}`, or replace the old declaration to rename it.",
                    }, Stand(lineage.Span, ""));
                } else {
                    keys.Add(n.Text, $"the earlier name of `{NameOf(f, f.Kind == SyntaxKind.Retired ? 1 : 0)}`");
                }
            }
        }
        var retired = new List<(string, Span)>();
        foreach (var r in block.All(SyntaxKind.Retired)) {
            // Retired flags carry individual numbers. A single clause can retire several fields or members.
            var gone = item == SyntaxKind.EnumValue ? new[] { r.Token(TokenKind.Name, 1)?.Span ?? default } : r.All(SyntaxKind.Name).Select(n => n.Span);
            foreach (var span in gone.Where(n => n.Length > 0)) {
                if (keys.TryGetValue(Text(span), out var other)) {
                    Error("F002", span, new($"Cannot retire `{Text(span)}` because it is already {other}") {
                        Note = "Declaring a retired name again reuses its saved identity.",
                        Help = $"Keep only one declaration for the saved name `{Text(span)}`.",
                    }, Stand(r.Span, ""));
                } else {
                    keys.Add(Text(span), "a retired name");
                    retired.Add((Text(span), span));
                }
            }
        }
        return retired;
    }

    /// <summary>Checks a numbered enum or flag set. Explicit numbers must be distinct even after retirement because saves and callers retain them.</summary>
    Ty.Enum Numbered(Syntax s, string name) {
        var set = s.TextOf(s.Token(TokenKind.Name, s.Exported ? 1 : 0)!.Value) == "flags";
        var (word, whole) = (set ? "flags" : "enum", PType.U32);
        var numbered = set || ResultNode(s) is not null;
        if (!numbered) {
            return Closed(s, name);
        }
        if (ResultNode(s) is { } typed) {
            var type = Type(typed);
            if (type is Ty.Plain { Limits: null } && type.Scalar is { IsInt: true, Width: <= 64 } w) {
                whole = w;
            } else if (!type.IsUnknown) {
                Error("T027", typed.Span, new($"Invalid underlying type `{type}` for {(set ? "flag set" : "enum")} `{name}`") {
                    Note = "Supported underlying types are `i8`..`i64` and `u8`..`u64`.",
                    Help = "Use an integer type from `i8`..`i64` or `u8`..`u64`.",
                }, Stand(typed.Span, "u32"));
            }
        }
        var (number, full) = (new Ty.Plain(whole), Range.Of(whole));
        var holders = new Dictionary<BigInteger, string>();
        BigInteger? clash = null;
        var (values, gone) = (new List<Ty.Value>(), new List<Ty.Value>());
        BigInteger Free() {
            // For a flag, prefer the bit above the largest positive value, falling back to a free number.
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
                Error("N002", n.Span, new($"Duplicate {(set ? "flag" : "variant")} `{text}` in `{name}`") { Help = $"Rename one of the `{text}` {(set ? "flags" : "variants")}." }, Stand(n.Span, text + "2"));
                continue;
            }
            BigInteger? stated = null;
            if (v.Nodes.Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault() is { } at) {
                if (ConstantExpression(at, number, $"the number of `{text}`") is Literal { Type.IsUnknown: false } l) {
                    stated = l.Range.Low;
                    if (holders.TryGetValue(l.Range.Low, out var other)) {
                        // Suppress cascading collisions from consecutive shifted numbers.
                        var follows = clash == l.Range.Low - 1;
                        clash = l.Range.Low;
                        if (!follows) Error("T028", at.Span, new($"Number `{l.Range.Low}` is already used by `{other}` in `{name}`") {
                            Help = $"Assign a distinct value to `{text}`.",
                        }, Stand(at.Span, $"{Free()}"));
                        stated = null;
                    }
                }
            } else {
                Error("A003", n.Span, set ? new($"Flag `{text}` in `{name}` requires an explicit value") {
                        Help = "Assign an unused bit with `= value`.",
                    }
                    : new($"Variant `{text}` in numbered enum `{name}` requires an explicit number") {
                        Help = "Assign a distinct integer with `= value`.",
                    }, StandAt(n.End, $" = {Free()}"));
            }
            var value = new Ty.Value(text, stated ?? Free(), EarlierNames(v));
            holders.TryAdd(value.Number, text);
            (retired ? gone : values).Add(value);
        }
        if (values.Count == 0) {
            Error("T010", s.Declared!.Value.Span, new($"{(set ? "Flag set" : "Enum")} `{name}` must declare at least one {(set ? "flag" : "variant")}") { Help = $"Add at least one {(set ? "flag" : "variant")} to `{name}`." }, StandAt(s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End, " none = 0 "));
            values.Add(new Ty.Value("none", 0, Seq<string>.Empty));
        }
        Lineages(s, SyntaxKind.EnumValue, values.Select(v => v.Name), set ? "a flag" : "a variant");
        static Seq<Ty.Value> Sorted(List<Ty.Value> list) => list.OrderBy(v => v.Number).ToArray();
        return new Ty.Enum(name, whole, set, Sorted(values), Sorted(gone), "") { Numbered = !set };
    }

    /// <summary>Builds an unnumbered enum with optional payloads. Each tag is the zero-based position in one byte, so migration maps variants by name.</summary>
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
                Error("T028", number.Span, new($"Unnumbered enum `{name}` cannot assign an explicit value to `{text}`") {
                    Help = "Remove the number, or use a numbered enum with a distinct integer for each variant and no payloads.",
                }, Stand(new Span(n.End, number.Span.End), ""));
            }
            if (values.Any(x => x.Name == text)) {
                Error("N002", n.Span, new($"Duplicate variant `{text}` in `{name}`") { Help = $"Rename one of the `{text}` variants." }, Stand(n.Span, text + "2"));
            } else if (values.Count == 256) {
                Error("T010", n.Span, new($"Enum `{name}` exceeds the limit of 256 variants") { Help = "Keep at most 256 variants in an unnumbered enum." }, Stand(v.Span, ""));
                break;
            } else {
                values.Add(value);
            }
        }
        if (values.Count == 0) {
            Error("T010", s.Declared!.Value.Span, new($"Enum `{name}` must declare at least one variant") { Help = $"Add at least one variant to `{name}`." }, StandAt(s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End, " none "));
            values.Add(new Ty.Value("none", 0, Seq<string>.Empty));
        }
        Lineages(s, SyntaxKind.EnumValue, values.Select(v => v.Name), "a variant");
        return new Ty.Enum(name, PType.Of(Kind.U8), false, values.ToArray(), Seq<Ty.Value>.Empty, "");
    }

    /// <summary>Checks an enum variant payload declaration such as <c>deck(u8 in 0..4 = 1)</c>.</summary>
    Ty.Value Holding(Ty.Value value, Syntax v, Syntax typed, string name) {
        var of = Stored(typed, field: true);
        if (of.IsBroken) {
            return value;
        }
        if (!of.IsKept) {
            Error("T039", typed.Span, new($"Variant `{value.Name}` cannot carry payload type `{of}`") {
                Note = "Use an integer, fixed-point number, vector of those, `bool`, enum or struct of such values.",
                Help = "Change the payload to a supported value type without arrays or views.",
            }, Stand(typed.Span, "u32"));
            return value;
        }
        var given = v.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault();
        var start = given is { } g && ConstantExpression(g, of, $"the default payload of `{value.Name}`") is { Type.IsUnknown: false } known ? new Seq<Seq<UInt128>>(Constants(known, of)) : of.Starts.ToArray();
        return value with { Of = of, Start = start, Begins = given is not null || of.Begins };
    }

    /// <summary>Reports F002 when an enum retires a variant instead of mapping it with <c>from</c>.</summary>
    void Gone(Syntax v, string text) => Error("F002", v.Span, new($"Retired enum variant `{text}` must map to an active variant") {
        Help = $"Remove `retired {text}` and add `from {text}` on the replacement variant (for example `other from {text}`).",
    }, Stand(v.Span, ""));

    // ---- Module exports and imports

    /// <summary>Validates exported types, state, constants, and functions, requiring referenced types to be exported too.</summary>
    void Exports() {
        foreach (var (name, s) in module.Declarations.Where(d => d.Value.Exported)) {
            if (AnyOf(s) is { Count: > 0 } any) {
                if (OpenStruct(name, s, any) is Ty.Record open) {
                    foreach (var (m, node) in open.Members.Zip(s.All(SyntaxKind.Member).Where(m => m.Nodes.Count > 0))) {
                        Rests(m.Type, node.Nodes[0].Span, $"member `{name}.{m.Name}`");
                    }
                    module.Types[name] = open.Homed(module.Name);
                }
                continue;
            }
            if (LanesOfStruct(name, s) is { } laned) {
                foreach (var k in laned.Counts) {
                    if (Instance(name, s, laned.Span, k) is { IsUnknown: false } one) {
                        var saved = chosen;
                        chosen = new Chosen("", Kind.Fixed64, laned.Span, k);
                        foreach (var m in s.All(SyntaxKind.Member).Where(m => m.Nodes.Count > 0)) {
                            Rests(InState(m, name), m.Nodes[0].Span, $"member `{name}({k}).{NameOf(m, 0)}`");
                        }
                        chosen = saved;
                        module.Types[$"{name}({k})"] = one.Homed(module.Name);
                    }
                }
                continue;
            }
            if (types.GetValueOrDefault(name) is not { IsUnknown: false } made) {
                continue;
            }
            foreach (var m in s.All(SyntaxKind.Member).Where(m => m.Nodes.Count > 0)) {
                Rests(InState(m, name), m.Nodes[0].Span, $"member `{name}.{NameOf(m, 0)}`");
            }
            foreach (var held in (made as Ty.Enum)?.Values.Where(v => v.Of is not null) ?? []) {
                Rests(held.Of!, s.Declared!.Value.Span, $"payload of `{name}.{held.Name}`");
            }
            module.Types[name] = made.Homed(module.Name);
        }
        if (module.Syntax.Child(SyntaxKind.State) is { Exported: true } block && OwnState() is { IsBroken: false } state) {
            foreach (var f in block.All(SyntaxKind.Field).Where(f => f.Nodes.Count > 0)) {
                Rests(Quiet().InState(f), f.Nodes[0].Span, $"state field `{NameOf(f, 0)}`");
            }
            module.Types["State"] = state.Homed(module.Name);
        }
        foreach (var (name, s) in constants.Where(c => c.Value.Exported && (c.Value.Nodes.Count > 1 || Untyped(c.Value)))) {
            var table = tables.GetValueOrDefault(name);
            var type = Untyped(s) ? Constant(name, s.Span).Type : Declared(s);
            Rests(type, s.Nodes[0].Span, $"constant `{name}`");
            var values = table?.Values;
            if (wide.TryGetValue(name, out var rows)) {
                values = Enumerable.Range(0, rows.Count).SelectMany(rows.At).ToArray();
            } else if (constantValues.GetValueOrDefault(name) is { Type.IsUnknown: false } value && IsConstant(value)) {
                UInt128[] row = [.. Constants(value, type).SelectMany(l => l)];
                byte[] texts = type.HoldsView ? Pooled(type, [row]) : [];  // Puts the places of the texts into the row.
                values = [.. row, .. Packed(texts)];
            }
            if (PoolOf(name) is { } pool) values = values!.Concat(Packed(pool)).ToArray();
            if (values is not null) {
                module.Constants[name] = new InterfaceConstant(name, type.Homed(module.Name), values);
            }
        }
        foreach (var (name, value) in constantValues) {
            if (value is { Type: { IsUnknown: false, HoldsView: false } type } known && IsConstant(known) && type.Pir is { IsVector: false, IsWide: false } scalar
                && Constants(known, type) is { Length: 1 } lanes && lanes[0] is { Count: 1 } words) {
                module.Worth[name] = Pir.Literals.Print(scalar, words[0]);
                module.WorthBits[name] = (scalar, words[0]);
            }
        }
        foreach (var f in module.Functions.Where(Crosses)) {
            foreach (var p in f.Parameters.Where(p => p.Type is not Ty.Ref)) {
                Rests(p.Type, p.Span, $"parameter `{p.Name}` of {FunctionSymbol.Said(f.Of?.Name ?? f.Name)}");
            }
            Rests(f.Result, ResultNode(f.Syntax)?.Span ?? default, $"result of {FunctionSymbol.Said(f.Of?.Name ?? f.Name)}");
        }
    }

    /// <summary>Returns whether a function is exported (checking only the first fitting specialization of a generic).</summary>
    static bool Crosses(FunctionSymbol f) => f.Exported || f.Of is { Syntax.Exported: true } g && f.Name == g.NameOf(g.Choices.First(g.Fit.Contains));

    /// <summary>Reports T029 if an exported declaration references an unexported type from this module.</summary>
    void Rests(Ty type, Span span, string what) {
        while (type is Ty.Array or Ty.Table or Ty.View or Ty.Maybe or Ty.Enum { Optional: true }) {
            type = type switch { Ty.Enum e => e.Some.Of!, Ty.Array a => a.Element, Ty.Table t => t.Element, Ty.View v => v.Element, _ => ((Ty.Maybe)type).Of };
        }
        foreach (var given in type is Ty.Record all ? all.Of : []) {
            Rests(given, span, what);
        }
        // `Box(2)` is declared as `Box`.
        var name = type switch { Ty.Record { Home: "" } r => r.Name.Split('(')[0], Ty.Enum { Home: "" } e => e.Name, _ => null };
        if (name is not null && module.Declarations.TryGetValue(name, out var s) && !s.Exported) {
            Error("T029", span, new($"Exported {what} uses private type `{name}`") {
                Places = s.Span.Length > 0 ? [(s.Span, "private type declared here")] : [],
                Help = $"Add `export` to `{name}` or change the type.",
            }, StandAt(s.Span.Start, "export "));
        }
    }

    /// <summary>Returns whether <paramref name="name"/> is imported by this module.</summary>
    bool IsImport(string name) => module.Imports.Contains(name);

    /// <summary>
    /// Returns the door for imported module <paramref name="name"/>, or null after reporting N001 (suppressed if
    /// the imported module already failed to check).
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
            Error("N001", span, new($"Module `{name}` is not imported") {
                Name = name,
                Help = $"Add `import {name}` at the top of this module.",
            }, Insert(header?.End ?? module.Syntax.Span.Start, $"\nimport {name}"));
            return null;
        }
        var near = doors.NearImport(name);
        Error("N001", span, new($"Cannot find imported module `{name}`") {
            Name = name,
            Help = near is null ? null : $"Did you mean `{near}`?",
        }, near is null ? instead : Replace(span, near));
        return null;
    }

    /// <summary>Reports N010 when an imported module does not export <paramref name="name"/>.</summary>
    Expr NotExported(Doors.Door face, string name, Span span, string what, Edit instead) {
        if (face.Refused(name)) {
            untold.Add(span);
            return UnknownValue;
        }
        var near = Nearest.To(name, face.Names);
        return Bad("N010", span, new($"Module `{face.Module}` does not export {what} `{name}`") {
            Name = name,
            Help = near is null ? null : $"Did you mean `{near}`?",
        }, near is null ? instead : Replace(span, near));
    }

    static bool Floats(Syntax function) => function.Child(SyntaxKind.Parameters) is { } p
        && Enumerable.Range(p.First, p.End - p.First).Select(p.Tree.TokenAt).Any(t => t.Kind == TokenKind.Name && p.Tree.Source.Text.AsSpan(t.Start, t.Length) is var word && (word is "float32" || word.StartsWith("float32x", StringComparison.Ordinal)));

    /// <summary>Parses a function's parameters and return type and registers it in the module.</summary>
    void Header(FunctionSymbol f) {
        var around = leftOpen;
        leftOpen = f.Any.Count > 0 ? Named(f.Any) : f.Test is null ? [] : leftOpen;
        foreach (var p in f.Syntax.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) {
            if (p.Token(TokenKind.Name) is { } n && p.Nodes.Count > 0) {
                var type = Asker(f, p) ?? Behaving(p.Nodes[^1], f) ?? Crowded(p.Nodes[^1]) ?? Viewed(p.Nodes[^1], true) ?? (p.Nodes[^1].Kind == SyntaxKind.ReferenceType ? Reference(p.Nodes[^1]) : p.Nodes[^1] is { Kind: SyntaxKind.NamedType } m && !module.Declarations.ContainsKey(m.Text) && module.Imports.Contains(m.Text) ? Asked(m) : Type(p.Nodes[^1]));
                if (type is Ty.Table) {
                    Error("T011", p.Nodes[^1].Span, new("Cannot pass a table as a parameter") {
                        Help = "Pass a single element, or read the table directly inside the function.",
                    }, Stand(p.Nodes[^1].Span, "u32"));
                    type = Ty.Unknown;
                } else if (type is Ty.Record { InPlace: true, HoldsView: false, Asks: false } placed) {
                    type = Ty.View.Of(placed);  // Read where it lies.
                } else if (type.InPlace) {
                    Error("T011", p.Nodes[^1].Span, new($"Parameter cannot take `{type}` by value because it contains an array") {
                        Help = "Pass the struct by reference or pass a view of its array elements. See `puckc explain T011.struct`.",
                    }, Stand(p.Nodes[^1].Span, $"&{type}"));
                    type = Ty.Unknown;
                } else if (type.Packs) {
                    type = Packed(type, p.Nodes[^1].Span);
                }
                var pname = p.TextOf(n);
                if (f.Parameters.Any(x => x.Name == pname)) {
                    var fresh = Enumerable.Range(2, 1000).Select(k => pname + k).First(k => !declared.ContainsKey(k) && f.Parameters.All(x => x.Name != k));
                    Error("N002", n.Span, new($"Duplicate parameter `{pname}` in {FunctionSymbol.Said(f.Name)}") {
                        Places = f.Parameters.First(x => x.Name == pname).Span.Length > 0 ? [(f.Parameters.First(x => x.Name == pname).Span, "first declared here")] : [],
                    }, Replace(n.Span, fresh));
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
                Error("T011", span, new($"Cannot return `{returned}` by value because it contains an array") {
                    Help = "Pass a writable reference parameter for the destination instead.",
                }, Stand(span, "u32"));
                f.Result = maybe ? new Ty.Maybe(Ty.Unknown) : Ty.Unknown;
            }
            if (returned is Ty.Table) {
                Error("T011", span, new("Cannot return a table from a function") { Help = "Return a single element or copy values into caller-provided storage." }, Stand(span, "u32"));
                f.Result = maybe ? new Ty.Maybe(Ty.Unknown) : Ty.Unknown;
            }
        }
        if (Lost(new Span(f.Syntax.Span.Start, f.Syntax.Child(SyntaxKind.Block)?.Span.Start ?? f.Syntax.Span.End))) {
            f.Result = Ty.Unknown;
        }
        FactsOf(f);
        LimitsOf(f);
        foreach (var (type, span) in f.Parameters.Select(p => (p.Type, p.Span)).Append((f.Result, f.Syntax.Span))) {
            Touch(type, span, f);
        }
        if (f.Asker is not null) {
            Askable(f);
        }
        if (functions.TryAdd(f.Name, f)) {
            module.Functions.Add(f);
        }
        leftOpen = around;
    }

    static bool IsLength(Syntax s) => s.Kind == SyntaxKind.Invoke && s.Nodes[0].Text == "length" && ArgumentsOf(s) is [_];

    /// <summary>Parses a symbolic return upper bound such as <c>u64 in 0..length(items)</c> or <c>u32 in 0..n</c>.</summary>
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
            Error("T035", s.Span, new($"Return range bound `{named.Text}` has incompatible type `{f.Parameters[at].Type}`") {
                Note = "Use an integer parameter of the return type, or `length(v)` for a `u64` result and an unsized view parameter `v`.",
                Help = "Match the bound parameter type to the return type, or remove the symbolic bound.",
            }, Stand(s.Span, number.Text));
            return Ty.Unknown;
        }
        if (ConstantExpression(first, type, "a range end") is not Literal { Type.IsUnknown: false } low) {
            return Ty.Unknown;
        }
        var inclusive = s.Token(TokenKind.Inclusive) is not null;
        f.Facts = new[] { new Fact(new FactName[] { new(-1, 0, 1), new(at, length ? 1 : 0, -1) }, inclusive ? 0 : 1, $"{ResultName} {(inclusive ? "<=" : "<")} {last.Text}") };
        var all = Range.Of(type.Type);
        return low.Range.Low == all.Low ? type : new Ty.Plain(type.Type, new Bounds(low.Range.Low, all.High) { Written = $" in {first.Text}.." });
    }

    internal static Syntax? ResultNode(Syntax s) =>
        s.Nodes.FirstOrDefault(n => IsType(n.Kind)) is { Tree: not null } type ? type : null;

    /// <summary>Records an operation disallowed in shaders and reports E003 if currently inside one.</summary>
    void Outside(Span at, string what, Edit fix) {
        if (where == Where.Shader) {
            Error("E003", at, new($"Shaders do not support {what}"), fix);
        }
        current.OutsideGpu ??= (at, $"{what} in the function body");
    }

    void Touch(Ty type, Span span, FunctionSymbol f) {
        // Views and non-raw references are bounds-checked (effect Sim); raw-module references
        // may alias memory written by other threads and keep Node ordering.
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
            // A type left open is judged where a call gives one.
            if (!leaf.OnGpu && leaf.Kind is not (Kind.Float16 or Kind.Open)) {
                f.OutsideGpu ??= (span, leaf.ToString());
            }
        }
    }

    void Foreign(Syntax s) {
        var conventionToken = s.Token(TokenKind.Name, 1);
        var text = conventionToken is { } ct ? s.TextOf(ct) : "";
        var convention = text switch { "win64" => Convention.Win64, "puck" => Convention.Puck, "c" => Convention.C, _ => Convention.SysV };
        if (conventionToken is { } bad && text is not ("win64" or "sysv" or "c" or "puck")) {
            Error("N005", bad.Span, new($"Unknown calling convention `{text}`") {
                Note = "Valid calling conventions are `c`, `win64`, `sysv`, and `puck`.",
                Help = Nearest.To(text, ["win64", "sysv", "c", "puck"]) is { } near ? $"Did you mean `{near}`?" : "Use `c`, `win64`, `sysv`, or `puck`.",
            }, Stand(bad.Span, Nearest.To(text, ["win64", "sysv", "c", "puck"]) ?? "win64"));
        }
        var library = s.Quoted();
        if (!reachesOs && convention is Convention.SysV or Convention.Win64 && conventionToken is { } ct2) {
            Error("E009", ct2.Span, new($"Calling convention `{text}` requires a program or `os` module") {
                Note = "Fixed conventions require an entry point, a native library import or a platform implementation.",
                Help = "For an indirect C call use `foreign c`. Put platform callbacks in a platform implementation.",
            }, Stand(ct2.Span, "c"));
        }
        if (convention == Convention.Puck && s.Token(TokenKind.String) is { } dll) {
            Error("N005", dll.Span, new("`foreign puck` declaration cannot specify a library name") {
                Note = "A Puck call through a pointer receives its target address at the call site.",
                Help = "Remove the library name.",
            }, Stand(dll.Span, ""));
        }
        foreach (var f in s.All(SyntaxKind.ForeignFunction)) {
            if (f.Declared is not { } n || !Declare(f.TextOf(n), What.Foreign, n.Span)) {
                continue;
            }
            var symbol = new FunctionSymbol(f.TextOf(n), f) { Inbound = convention };
            Header(symbol);
            var variadic = f.Child(SyntaxKind.Parameters)?.Token(TokenKind.Ellipsis);
            if (convention == Convention.Puck && variadic is { } dots) {
                var start = symbol.Parameters.Count == 0 ? dots.Start : f.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Last().Span.End;
                Error("T012", dots.Span, new("`foreign puck` function cannot be variadic") {
                    Note = "A Puck function requires a fixed number of parameters.",
                    Help = "Declare each parameter explicitly.",
                }, Stand(new Span(start, dots.End), ""));
            }
            foreach (var (type, span) in symbol.Parameters.Select(p => (p.Type, p.Span)).Append((symbol.Result, n.Span))) {
                if (!type.IsUnknown && type != Ty.None && AbiOf(type) is null) {
                    Error("T012", span, new($"Type `{type}` cannot cross a foreign boundary") {
                        Note = "Foreign signatures accept scalar integers up to 64 bits, fixed-point numbers, `bool`, `float32`, and `ptr`.",
                        Help = "Pass a supported scalar type or a `ptr` to memory instead.",
                    }, TypeEdit(f, span, "ptr") with { Trust = Trust.Placeholder });
                }
            }
            if (f.Child(SyntaxKind.Block) is not null) {
                if (convention == Convention.C) {
                    // One image serves both platforms, so inbound callbacks need a fixed platform convention.
                    Error("E008", n.Span, new($"Callback `{symbol.Name}` cannot use calling convention `c`") {
                        Note = "One image serves both platforms, so an inbound callback requires a fixed platform convention.",
                        Help = "Declare the callback in a platform implementation with `sysv` or `win64`.",
                    }, Stand(conventionToken!.Value.Span, "sysv"));
                }
                symbol.Node = "foreign code enters it";
                continue;
            }
            functions.Remove(symbol.Name);
            module.Functions.Remove(symbol);
            if (library is null && symbol.Parameters.FirstOrDefault(p => p.Name == "at") is { } taken) {
                Error("N002", taken.Span, new($"`at` cannot be a parameter name of foreign function `{symbol.Name}`") {
                    Note = "Without a library name, `at` names the target address passed at the call site.",
                    Places = [(n.Span, $"declared on `{symbol.Name}`")],
                    Help = "Rename the parameter so `at` remains free for the target address.",
                }, Replace(taken.Span, "at2"));
            }
            var renamed = f.Has("as");
            var versioned = f.Has("version") ? f.Quoted(renamed ? 1 : 0) : null;
            externals.Add(symbol.Name, new ExternalSymbol(symbol.Name, convention, library, renamed ? f.Quoted() ?? symbol.Name : symbol.Name,
                versioned, symbol.Parameters.Select(p => p.Type).ToArray(), symbol.Result,
                variadic is not null, Effect.Node, n.Span) { OutsideGpu = "foreign code", Names = variadic is not null || symbol.Names is not { } names ? null : library is null ? names.Prepend("at").ToArray() : names });
        }
    }

    /// <summary>Replaces the type annotation of parameter <paramref name="name"/>, or of the return type if no parameter matches.</summary>
    static Edit TypeEdit(Syntax owner, Span name, string type) {
        foreach (var p in owner.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) {
            if (p.Token(TokenKind.Name)?.Span == name) {
                return Replace(p.Nodes[^1].Span, type);
            }
        }
        return Replace(ResultNode(owner)?.Span ?? name, type);
    }

    /// <summary>Returns the ABI scalar kind of <paramref name="type"/> (<c>spec/abi.md</c> §4), or <see langword="null"/> if it has none.</summary>
    public static Kind? AbiOf(Ty type) => type.Held is { IsVector: false } t ? AbiOf(t) : null;

    /// <summary>Returns the scalar lanes <paramref name="type"/> crosses a module boundary as, including any presence flag, or <see langword="null"/> if it cannot cross.</summary>
    public static Kind[]? Crossing(Ty type) => type switch {
        Ty.View => [.. type.Leaves.Select(l => AbiOf(l)!.Value)],
        Ty.Maybe { Of: Ty.View { Count: null } } => [Kind.Ptr, Kind.U64],
        Ty.Maybe { Of: Ty.Record { InPlace: false, HoldsView: false } or Ty.Enum { Holds: true } } m => Crossing(m.Of) is { } parts ? [.. parts, Kind.Bool] : null,
        Ty.Record { InPlace: false, HoldsView: false } r => r.Members.Select(m => Crossing(m.Type)).ToList() is var all && all.Any(p => p is null) ? null : [.. all.SelectMany(p => p!)],
        Ty.Maybe { Of.Held: { } t } when Words(t) is { } words and not [Kind.Float32, ..] => [.. words, Kind.Bool],
        Ty.Enum { Holds: true } e => [.. e.WordTypes.Select(w => AbiOf(w)!.Value)],
        _ => type.Held is { } held ? Words(held) : null,
    };

    /// <summary>What the registers of a number are in a signature: one for each lane, and for an integer of more than 64 bits one for each word, the lowest first. Null for what cannot cross.</summary>
    public static Kind[]? Words(PType t) {
        Kind[]? lane = t.Kind.IsInt && t.Kind.Size > Kind.U64.Size ? [.. Enumerable.Repeat(Kind.U64, t.Kind.Size / Kind.U64.Size)] : AbiOf(t) is { } k ? [k] : null;
        return lane is null ? null : [.. Enumerable.Repeat(lane, t.Lanes).SelectMany(l => l)];
    }

    /// <summary>Builds an export ABI signature, substituting <see cref="Kind.I32"/> for types that cannot cross or are unknown.</summary>
    public static Signature SignatureOf(IEnumerable<Ty> parameters, Ty result) =>
        Signature.Of([.. parameters.Where(p => p is not Ty.Behaviour).SelectMany(p => Crossing(p) ?? [Kind.I32])], result == Ty.None ? [] : Crossing(result) ?? [Kind.I32]);

    public static Kind? AbiOf(PType t) => t.Kind switch {
        Kind.Fixed64 or Kind.Unit64 => Kind.I64, Kind.Fixed32 => Kind.I32, Kind.Snorm16 => Kind.I16, Kind.I128 or Kind.U128 or Kind.I256 or Kind.U256 or Kind.Float16 or Kind.Open => null,
        Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.Float32 or Kind.Ptr => t.Kind,
    };

    // ---- types

    static readonly Dictionary<string, Ty> Plains = MakePlains();
    /// <summary>Gets all built-in language keywords, types, and intrinsic names allowed in backticks in doc comments.</summary>
    internal static HashSet<string> Language => language ??= new([.. Tokens.Reserved, .. Tokens.Items, .. Plains.Keys, .. BuiltIns.Keys, "Host", "State", "none", "timeless", PictureSize], StringComparer.Ordinal);
    static HashSet<string>? language;

    static Dictionary<string, Ty> MakePlains() {
        var map = new Dictionary<string, Ty>(StringComparer.Ordinal) { ["Host"] = Ty.Host };
        foreach (var k in Enum.GetValues<Kind>().Where(k => k is not (Kind.Snorm16 or Kind.Float16 or Kind.Open))) {
            map.Add(k.Name, new Ty.Plain(PType.Of(k)));
            for (var n = 2; n <= 4 && k != Kind.Ptr && !k.IsWide; n++) {
                map.Add($"{k.Name}x{n}", new Ty.Plain(PType.Vec(k, n)));
            }
        }
        return map;
    }

    /// <summary>Resolves a type allowed in a state field or struct member, including fixed-size arrays.</summary>
    Ty Stored(Syntax s, bool field = false) {
        if (s.Kind != SyntaxKind.ArrayType || s.Nodes.Count != 2) {
            var type = Type(s);
            if (type != Ty.Host) return type;
            Error("T026", s.Span, new("`Host` cannot be stored in a state field or struct member") {
                Note = "`Host` is only valid as a function parameter.",
                Help = "Store the specific data needed from `Host` instead.",
            }, Stand(s.Span, "u64"));
            return Ty.Unknown;
        }
        if (Elsewhere(s)) return Ty.Unknown;
        var element = Stored(s.Nodes[0], field: true);
        var count = Whole(s.Nodes[1], "an array's length");
        if (element.IsUnknown || element.IsBroken || count is null) {
            return Ty.Unknown;
        }
        var stride = new Ty.View(element, true).Stride;
        var most = int.MaxValue / stride;
        if (count.Value > most) {
            Error("R008", s.Nodes[1].Span, new($"Array of `{element}` exceeds maximum length `{most}`") {
                Note = $"Each element has a stride of {Many(Range.Exactly(stride), "byte")}, and the array size limit is 2147483647 bytes.",
                Help = $"Use a length of at most `{most}`.",
            }, Stand(s.Nodes[1].Span, $"{most}"));
            return Ty.Unknown;
        }
        return new Ty.Array(element, (int)count.Value);
    }

    /// <summary>Command-line help for a missing module.</summary>
    internal const string Further = "Include its file or directory, for example `puckc check mine src/std`.";

    /// <summary>Resolves a module name used as an owner input or parameter type.</summary>
    Ty Asked(Syntax s) {
        if (doors.To(s.Text) is not { } face) {
            var near = doors.Near(s.Text, k => k != module.Name);
            if (!broken.Contains(s.Text)) {
                Error("N004", s.Span, new($"Unknown module `{s.Text}`") {
                    Name = s.Text,
                    Note = near is null ? "An unqualified input type can name a local type or an owner module." : null,
                    Help = near is null ? "Pass the folder containing that module, for example `puckc check mine src/std`." : $"Did you mean `{near}`?",
                }, near is null ? Stand(s.Span, "u32") : Replace(s.Span, near));
            }
            return Ty.Unknown;
        }
        Noted(s.Span, s.Text, "", null, Uses.Types);
        if (!face.IsOwner) {
            Error("T036", s.Span, new($"Module `{s.Text}` cannot be used as an owner input") {
                Note = $"`{s.Text}` exports neither its state nor a function taking `&State` first.",
                Help = $"Export `state` or a function taking `&State` first in `{s.Text}`.",
            }, Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        return new Ty.Owner(s.Text);
    }

    /// <summary>Resolves a reference parameter type (<c>&amp;T</c>); <c>&amp;State</c> refers to this module's own state.</summary>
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
            Error("T026", s.Span, new($"Reference target must be a struct, but `{target}` is not") {
                Help = "Use a value parameter for a copy, or put the data in a struct to pass by reference.",
            }, Stand(s.Span, target.Pir is null ? "ptr" : s.Nodes[0].Text));
        }
        return Ty.Unknown;
    }

    Ty.Record? ownState;

    /// <summary>Builds a placeholder <see cref="Ty.Record"/> for this module's <c>state</c> block before field checks run.</summary>
    Ty.Record? OwnState() {
        var block = module.Syntax.Child(SyntaxKind.State);
        if (ownState is not null || block is null && scripts.Count == 0 && !ShowsLeft) {
            return ownState;
        }
        var quiet = Quiet();
        Shapes();
        var members = (block?.All(SyntaxKind.Field) ?? []).Where(f => f.Token(TokenKind.Name) is not null && f.Nodes.Count > 0).Select(f => (NameOf(f, 0)!, quiet.InState(f)))
            .Concat(scripts.Values.Where(s => s.Of is null).Select(s => (s.Name, (Ty)s.Type!))).Concat(ShowsLeft ? [(Scripts.Clock, Ty.U32)] : []).DistinctBy(m => m.Item1).ToArray();
        if (RowsOf(members.Select(m => m.Item2)) is { } rows) members = [.. members, (Scripts.Rows, rows)];
        return ownState = new Ty.Record("State", members, "");
    }

    Ty Type(Syntax s) => Untold(Lost(s.Span) ? Ty.Unknown : Typed(s), s.Span);

    /// <summary>Limits <paramref name="type"/> to the bounds of the ranged type <paramref name="s"/>.</summary>
    Ty Ranged(Syntax s, Ty type) {
        var baseType = s.Nodes[0];
        if (type.IsUnknown) return type;
        if (type is not Ty.Plain p || !(p.Type.IsInt || p.Type.IsFixed)) {
            Error("T035", s.Span, new("Range bounds apply only to integers and fixed-point numbers") { Help = $"Remove the range from `{baseType.Text}`, or use an integer or fixed-point type." }, Replace(s.Span, baseType.Text));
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
        // An exclusive sentinel such as 256 for u8 or 2 for unit64 does not need to fit in the lane.
        var past = lane.Domain.High + 1;
        var scale = p.Type.IsFixed ? Formats.Fixed.Scale(p.Type.Kind) : 1;
        var high = lane.Domain.High;
        if (last is { } stop && (open is null || Exactly(stop) * scale != past)) {
            if (ConstantExpression(stop, lane, "a range end") is not Literal { Type.IsUnknown: false } end) return Ty.Unknown;
            high = end.Range.High - (open is null ? 0 : 1);
        }
        var limits = new Bounds(low, high) { Written = chosen is { } c && s.Nodes.Skip(1).Any(n => Names(n, c.Name, c.Span) || Spans(n, c.Span)) ? null : $" in {first?.Text}{(open is null ? "..=" : "..")}{last?.Text}" };
        if (limits.Low > limits.High) {
            Error("R015", s.Span, new("Range contains no values") {
                Note = $"Lower bound `{Bounds.Spell(p.Type.Kind, limits.Low)}` exceeds upper bound `{Bounds.Spell(p.Type.Kind, limits.High)}`.",
                Help = open is not null && limits.Low == limits.High + 1 ? "Use `..=` to include the upper bound." : "Adjust the bounds so the lower bound does not exceed the upper bound.",
            }, open is { } dots && limits.Low == limits.High + 1 ? Insert(dots.End, "=") : Stand(s.Span, baseType.Text));
            return Ty.Unknown;
        }
        return p with { Limits = limits };
    }

    /// <summary>Resolves the type <c>[T; n]?</c> of an input that reads an array of another world, or returns null for any other type.</summary>
    Ty? Shown(Syntax s) => s is { Kind: SyntaxKind.MaybeType, Nodes: [{ Kind: SyntaxKind.ArrayType } many, ..] } ? Stored(many) switch {
        Ty.Array { IsBroken: false } array => Ty.Enum.Perhaps(array), var broken => broken.IsUnknown ? broken : null,
    } : null;

    Ty Typed(Syntax s) {
        if (s.Kind == SyntaxKind.BehaviourType) return NotHere(s);
        if (s.Kind == SyntaxKind.RangedType && s.Nodes is [var baseType, ..]) {
            return Ranged(s, Type(baseType));
        }
        if (Viewed(s, false) is { } view) {
            return view;
        }
        if (s.Kind == SyntaxKind.MaybeType) {
            var kept = Type(s.Nodes[0]);
            if (kept.IsBroken) {
                return Ty.Unknown;
            }
            if (kept.IsOpen && !making.Any(m => m.EndsWith('('))) {
                return Packed(new Ty.Maybe(kept), s.Span);
            }
            if (!kept.IsKept) {
                Error("T032", s.Span, new($"Type `{kept}` cannot be optional (`{kept}?`)") {
                    Note = kept is Ty.Table
                        ? "A table stays in place and always exists."
                        : "Stored optional values require a valid enum payload type. Optional results can also return views.",
                    Help = kept is Ty.Table ? "Make each element optional (for example `[u8?; 3]`) or track presence with a separate `bool`." : "Use a valid enum payload type, or return an optional view from a function.",
                }, Stand(s.Span, s.Nodes[0].Text));
                return Ty.Unknown;
            }
            return Ty.Enum.Perhaps(kept);
        }
        if (s.Kind == SyntaxKind.ReferenceType) {
            var named = s.Nodes.Count > 0 ? s.Nodes[0].Text : "ptr";
            Error("T026", s.Span, new("Only a parameter can declare a struct reference type") {
                Help = "Remove the type annotation on a local `let` binding, or pass the reference as a parameter.",
            }, Stand(s.Span, named == "State" ? "ptr" : named));
            return Ty.Unknown;
        }
        if (s.Kind == SyntaxKind.ArrayType && s.Nodes.Count == 2) {
            if (Elsewhere(s)) return Ty.Unknown;
            var element = Type(s.Nodes[0]);
            var count = Whole(s.Nodes[1], "a table's length");
            if (element.IsUnknown || count is null) {
                return Ty.Unknown;
            }
            return TableOf(s, element, count.Value);
        }
        if (s.Kind != SyntaxKind.NamedType || s.Token(TokenKind.Name) is not { } n) {
            return Ty.Unknown;
        }
        var name = s.TextOf(n);
        if (name == AskerType && !module.Declarations.ContainsKey(name)) {
            Error("T036", s.Span, new("Only a function's parameter can have the type `asker`") {
                Note = "It is the number of the world that asks for the function.",
                Help = "Store it as `u32`.",
            }, Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        if (s.Token(TokenKind.OpenParen) is not null && s.Nodes.Count > 0 && !Beside.Contains(name)) {
            return LanedType(s, n, name);
        }
        if (s.Token(TokenKind.OpenParen) is not null && s.Nodes is [var beside]) {
            return StandingBeside(name, Type(beside), s.Token(TokenKind.Name, 1) is { } more ? s.TextOf(more) : "", s.Span);
        }
        if (s.Token(TokenKind.Dot) is not null) {
            if (s.Text.EndsWith($".{MemberName}", StringComparison.Ordinal) && NamesOf(s.Text[..^(MemberName.Length + 1)], n.Start) is { } own_) return own_;
            if (Imported(name, n.Span, Stand(s.Span, "ptr")) is not { } face || s.Token(TokenKind.Name, 1) is not { } member) {
                return Ty.Unknown;
            }
            if (s.Token(TokenKind.Name, 2) is { }) {
                var written = s.Text[(name.Length + 1)..];
                var population = written.EndsWith($".{MemberName}", StringComparison.Ordinal) ? written[..^(MemberName.Length + 1)] : "";
                if (face.NameIn(population) is { } names) {
                    PopulationNoted(name, population, member.Start);
                    return names;
                }
                Error("N010", new(member.Start, s.Span.End), new($"Module `{name}` exports nothing with a name `{written}`") {
                    Note = $"`{name}.flock.Id` is the type of a member's name in the population `flock` of `{name}`.",
                }, Stand(s.Span, "u32"));
                return Ty.Unknown;
            }
            Noted(member.Span, name, s.TextOf(member), null, Uses.Types);
            if (face.Type(s.TextOf(member)) is Ty.Record { Of: [Ty.Open, ..] left }) return Ungiven(s.Span, s.Text, left);
            return face.Type(s.TextOf(member)) ?? NotAType(face, s, s.TextOf(member)) ?? NotExported(face, s.TextOf(member), member.Span, "type", Stand(s.Span, "ptr")).Type;
        }
        if (Plains.TryGetValue(name, out var plain)) {
            return plain;
        }
        if (Own(name, s.Span) is { } own) {
            Noted(n.Span, own, null, Uses.Types);
            return own;
        }
        if (name is "pool" or "handle" or "array") {
            Error("T014", s.Span, new($"Unknown type `{name}`") {
                Help = "Use `[T; N]` for a fixed-size array in state, or declare a `struct` for related values.",
            }, Stand(s.Span, "fixed64"));
            return Ty.Unknown;
        }
        if (MisspelledNumber(name, n.Span)) {
            return Ty.Unknown;
        }
        if (name == "State" && module.Syntax.Child(SyntaxKind.State) is not null) {
            Error("N001", n.Span, new("`State` is no type of a value") {
                Name = name,
                Note = "The state of a module lies in one place, and a function reaches it there.",
                Help = "Take it as `&State`, and pass `&state` in `tick`.",
            }, Insert(s.Span.Start, "&"));
            return Ty.Unknown;
        }
        var near = Nearest.To(name, Plains.Keys.Concat(types.Keys).Concat(module.Declarations.Keys).Where(k => k != "Host"));
        Error("N001", n.Span, new($"Unknown type `{name}`") {
            Name = name,
            Help = near is null ? "Check the spelling and qualify imported types with their module name." : $"Did you mean `{near}`?",
        }, near is null ? Stand(s.Span, "fixed64") : Stand(s.Span, near));
        return Ty.Unknown;
    }

    bool MisspelledNumber(string name, Span span) {
        if (!name.EndsWith("x1", StringComparison.Ordinal) || Plains.GetValueOrDefault(name[..^2])?.Pir is not { IsNumeric: true, IsVector: false } number) return false;
        Error("N001", span, new($"Unknown type `{name}`") {
            Name = name, Help = $"Write `{number}` for one lane.",
        }, Replace(span, number.ToString()));
        return true;
    }

    /// <summary>Evaluates a compile-time integer expression that must be at least 1 and fit in <c>u32</c>.</summary>
    long? Whole(Syntax s, string what) {
        var value = InConstant(() => Bind(Reduced(s), Ty.I64));
        if (value.Type.IsUnknown) {
            return null;
        }
        if (value is Literal l && value.Type.Scalar is { IsInt: true } && l.Range.Low >= 1 && l.Range.Low <= uint.MaxValue) {
            return (long)l.Range.Low;
        }
        Error("R008", s.Span, new($"Expected a compile-time integer in `1..=4294967295` for {what}") { Help = "Use a constant integer expression in `1..=4294967295`." }, Stand(s.Span, "64"));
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

    /// <summary>The table of <paramref name="count"/> elements that <paramref name="s"/> writes, or <see cref="Ty.Unknown"/> where a table cannot hold them.</summary>
    Ty TableOf(Syntax s, Ty element, long count) {
        if (element is Ty.Table row) {
            var rows = new Ty.Table(row, (int)Math.Min(count, 1 << 24));
            if (rows.Flat.Levels.Aggregate(BigInteger.One, (a, b) => a * b) <= 1 << 24) return rows;
            Error("T011", s.Span, new($"Table `{rows}` has more than {1 << 24} elements"), Stand(s.Span, $"[{row}; 1]"));
            return Ty.Unknown;
        }
        if (!element.IsConstant) {
            Error("T011", s.Nodes[0].Span, new($"Table element type cannot be `{element}`") {
                Note = "Tables hold numbers, `bool`, enum values, vectors, texts (`[u8]`), lists of numbers or enums (`[u32]`) and structs of those.",
                Help = "Use a supported table element type.",
            }, Stand(s.Nodes[0].Span, "u32"));
            return Ty.Unknown;
        }
        return new Ty.Table(element, (int)Math.Min(count, 1 << 24));
    }

    /// <summary>The type that a constant declares. <c>[T]</c> leaves the count to the list that fills the table.</summary>
    Ty Declared(Syntax constant) {
        if (constant.Nodes is [{ Kind: SyntaxKind.List } alone]) {
            if (!constant.Exported && Listing(alone) is { IsUnknown: false } told) return told;
            // The elements say what is wrong with them. Where nothing is, the type is missing.
            if (!constant.Exported && alone.Nodes is [{ Kind: not SyntaxKind.For } first, ..] && InConstant(() => Bind(first, null)).Type.IsUnknown) return Ty.Unknown;
            Error("S001", constant.Token(TokenKind.Assign)!.Value.Span, new("Expected `:`, found `=`") {
                Note = constant.Exported ? "Other modules see the type of an exported table, so it is written there." : "The first element does not say what type the elements of this table have.",
                Help = $"Write the type of an element, as in `const {constant.TextOf(constant.Declared!.Value)}: [{(Listing(alone) as Ty.Table)?.Element.ToString() ?? "u32"}]`. The list counts itself.",
            }, StandAt(constant.Declared!.Value.Span.End, $": [{(Listing(alone) as Ty.Table)?.Element.ToString() ?? "u32"}]"));
            return Ty.Unknown;
        }
        if (constant.Nodes is not [{ Kind: SyntaxKind.ViewType, Nodes: [var of] } written, var filled, ..] || CountOf(filled) is not { } count) return Type(constant.Nodes[0]);
        if (count == 0) {
            Error("T016", filled.Span, new("A table needs at least one element") { Help = "Add an element, or give the count, as in `[u32; 4]`, and fill it with a `for`." }, Stand(filled.Span, Type(of) is { IsUnknown: false } one ? $"[{Zero(one)}]" : "[0]"));
            return Ty.Unknown;
        }
        return Type(of) is { IsUnknown: false } element ? TableOf(written, element, (long)BigInteger.Min(count, 1L << 40)) : Ty.Unknown;
    }

    /// <summary>How many elements a list, a list made with <c>for</c> or a text has, or null for anything else.</summary>
    BigInteger? CountOf(Syntax filled) {
        if (filled.Kind == SyntaxKind.Text) return System.Text.Encoding.UTF8.GetByteCount(filled.Tree.ValueAt(filled.First) ?? "");
        if (filled.Kind != SyntaxKind.List) return null;
        if (filled.Nodes is not [{ Kind: SyntaxKind.For, Nodes: [var from, var to, ..] } each]) return filled.Nodes.Count;
        return ConstantExpression(from, Ty.U32, "a table's first number") is Literal { Type.IsUnknown: false } first && ConstantExpression(to, Ty.U32, "a table's last number") is Literal { Type.IsUnknown: false } last
            ? BigInteger.Max(0, last.Range.Low - first.Range.Low + (each.Token(TokenKind.Inclusive) is null ? 0 : 1)) : null;
    }

    Expr Constant(string name, Span use) {
        if (constantValues.TryGetValue(name, out var known)) {
            if (known is null) {
                Error("N006", use, new($"Constant `{name}` depends on itself") {
                    Help = "Give the constant a value that does not refer to itself.",
                    Places = [(constants[name].Span, "declared here")],
                }, Stand(constants[name].Nodes[^1].Span, "0"));
            }
            return known ?? UnknownValue;
        }
        constantValues.Add(name, null);
        var s = constants[name];
        if (Untyped(s)) {
            return (constantValues[name] = Untyped(name, s))!;
        }
        if (s.Nodes.Count < 2 && s.Nodes is not [{ Kind: SyntaxKind.List }]) {
            return (constantValues[name] = UnknownValue)!;
        }
        var type = Declared(s);
        if (s.Nodes.Count < 2 && type is not Ty.Table) {
            return (constantValues[name] = UnknownValue)!;  // A list without a type, already told.
        }
        if (type is Ty.Table t) {
            TableValues(name, t, s.Nodes[^1]);
            return (constantValues[name] = UnknownValue)!;
        }
        if (!type.IsUnknown && (!type.IsConstant || type.IsRun && !type.IsText)) {
            Error("T015", s.Nodes[0].Span, new($"Constant cannot have type `{type}`") {
                Note = "A constant holds no address, no array and no view but a text (`[u8]`).",
                Help = "Use a scalar, vector, enum, value struct, or table type instead.",
            }, Stand(s.Nodes[0].Span, "fixed64"));
            type = Ty.Unknown;
        }
        return (constantValues[name] = ConstantExpression(s.Nodes[1], type, $"constant `{name}`") with { Exact = null, LongNumber = null })!;
    }

    /// <summary>Evaluates an expression whose value must be known at compile time, such as a constant or default.</summary>
    Expr ConstantExpression(Syntax s, Ty type, string what) {
        if (s.Kind == SyntaxKind.Block) return InConstant(() => BlockValue(s, type));
        var value = InConstant(() => Fit(Reduced(s), type));
        if (value.Type.IsUnknown || IsConstant(value)) {
            return value;
        }
        if (Folded(value) is { } known) {
            return known;
        }
        Error("A004", s.Span, new($"Expected a compile-time value for {what}") { Help = "Use literals, constants, or pure functions that evaluate at compile time." }, Stand(s.Span, Zero(type)));
        return UnknownValue;
    }

    static bool IsConstant(Expr e) => e is Literal || e is Build b && (b.Type.IsRun ? b.Parts is [var at, Literal] && (at is Literal || at is SymbolAddress run && (run.Symbol.StartsWith(TextName, StringComparison.Ordinal) || run.Symbol.StartsWith(ListName, StringComparison.Ordinal))) : b.Parts.All(IsConstant));

    // Resolve both indexed reads and address(table) here. Only modules that use the ABI constant emit its bytes.
    Table? ResolveTable(string name, Span use) {
        if (name == HostHash) {
            Did(new KeptBody.Deed.HostHashed());
            if (tables.TryAdd(name, HostHashTable)) {
                module.Tables.Add(HostHashTable);
            }
        } else if (constants.ContainsKey(name)) {
            Constant(name, use);
        }
        return tables.GetValueOrDefault(name);
    }

    /// <summary>How many rows or elements each level of a table of tables has, by its name; a plain table is not here.</summary>
    readonly Dictionary<string, int[]> levels = new(StringComparer.Ordinal);

    /// <summary>The levels of the table of tables that <paramref name="s"/> names, or null.</summary>
    (string Name, int[] Levels)? LevelsOf(Syntax s) {
        if (s.Kind == SyntaxKind.Name) {
            if (locals.ContainsKey(s.Text) || !constants.ContainsKey(s.Text)) return null;
            Constant(s.Text, s.Span);
            return levels.TryGetValue(s.Text, out var own) ? (s.Text, own) : null;
        }
        return Others(s) is (_, { Type: Ty.Table { Element: Ty.Table } type }, var name) ? (name, type.Flat.Levels) : null;
    }

    /// <summary>The type and the elements of the constant table that <paramref name="s"/> names, or null.</summary>
    (Ty.Table Type, Seq<UInt128>[][] Elements)? TableNamed(Syntax s) {
        Ty element;
        UInt128[][] rows;
        string name;
        if ((s.Kind == SyntaxKind.Name ? ResolveTable(s.Text, s.Span) : ImportedTable(s)) is { } table) {
            (name, element, rows) = (table.Name, tableTypes.GetValueOrDefault(table.Name) ?? new Ty.Plain(table.Element), [.. table.Values.Select(v => new[] { v })]);
        } else if (ResolveWide(s) is var (named, wides)) {
            (name, element, rows) = (named, wides.Element, [.. Enumerable.Range(0, wides.Count).Select(i => wides.At(i).ToArray())]);
        } else {
            return null;
        }
        Tabled(s, name, s.Span);
        var sizes = LevelsOf(s) is var (_, many) ? many : [rows.Length];
        var type = sizes.Reverse().Skip(1).Aggregate(new Ty.Table(element, sizes[^1]), (of, count) => new Ty.Table(of, count));
        return (type, [.. rows.Select(r => Constants(Rebuilt(element, new(r), PoolOf(name)), element))]);
    }

    /// <summary>A list of zeros of the shape of <paramref name="t"/>, for placeholder edits.</summary>
    static string Zeros(Ty.Table t) => (t.Element is Ty.Table row ? Zeros(row) : Zero(t.Element)) is var one && t.Count > 8 ? $"[for _{t.Flat.Levels.Length} in 0..{t.Count} {{ {one} }}]" : $"[{string.Join(", ", Enumerable.Repeat(one, t.Count))}]";

    static bool IsBytes(Ty element) => element is Ty.Plain { Limits: null, Type: { Kind: Kind.U8, IsVector: false } };

    /// <summary>
    /// Evaluates a table's elements, or the rows of a table of tables one after another, into the elements of the innermost rows. Bytes may be written
    /// as text. A wrong count is told where the row ends too soon, or at the first element too many.
    /// </summary>
    List<Seq<UInt128>[]> RowsOf(Ty.Table t, Syntax s, string of, int? nth = null) {
        var called = nth is { } n ? $"Row {n} of {of}" : char.ToUpperInvariant(of[0]) + of[1..];
        if (s.Kind == SyntaxKind.Text && IsBytes(t.Element)) {
            var text = s.Tree.ValueAt(s.First) ?? "";
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            // One character stands for one byte of the source unless the text has escapes or lines; then the whole of it is shown.
            var plain = bytes.Length == text.Length && s.Span.Length == text.Length + 2;
            Counted(bytes.Length, plain ? new Span(s.Span.Start + 1 + Math.Min(t.Count, text.Length), bytes.Length > t.Count ? s.Span.End - 1 : s.Span.End) : s.Span, "byte");
            return [.. bytes.Select(b => new Seq<UInt128>[] { new UInt128[] { b } })];
        }
        if (s.Kind != SyntaxKind.List) {
            Error("T016", s.Span, new($"{called} must be a list in brackets, such as `[1, 2, 3]`") {
                Note = IsBytes(t.Element) ? null : s.Kind == SyntaxKind.Text ? "Only a row of `u8` can be written as text." : null,
            }, Stand(s.Span, Zeros(t)));
            return [];
        }
        if (t.Element is not Ty.Table row) {
            var values = Listed(s.Nodes, t.Element, t.Count, of);
            Counted(values.Length, Beyond(), "element");
            return [.. values];
        }
        var k = 0;
        var rows = s.Nodes is [{ Kind: SyntaxKind.For } each] ? Each(each, t.Count, r => RowsOf(row, r, of, ++k)) : [.. s.Nodes.Select(r => RowsOf(row, r, of, ++k))];
        Counted(rows.Length, Beyond(), "row");
        return [.. rows.SelectMany(r => r)];

        Span Beyond() => s.Nodes is [{ Kind: SyntaxKind.For }] ? s.Span : s.Nodes.Count > t.Count ? new(s.Nodes[t.Count].Span.Start, s.Nodes[^1].Span.End) : new(s.Span.End - 1, s.Span.End);

        void Counted(int count, Span at, string what) {
            if (count == t.Count || Lost(s.Span) || Untold(s.Span)) return;
            Error("T016", at, new($"{called} has {Many(Range.Exactly(count), what)} and needs {t.Count}") {
                Help = count < t.Count ? $"Add {Many(Range.Exactly(t.Count - count), what)} here, or change the declared size." : $"Remove {Many(Range.Exactly(count - t.Count), what)}, or change the declared size.",
            }, Stand(s.Span, Zeros(t)));
        }
    }

    void TableValues(string name, Ty.Table t, Syntax s) {
        if (t.Element is Ty.Table || s.Kind == SyntaxKind.Text && IsBytes(t.Element)) {
            var (cell, sizes) = t.Flat;
            var (all, total) = (RowsOf(t, s, $"table `{name}`").Select(v => v.SelectMany(l => l).ToArray()).ToList(), sizes.Aggregate(1, (a, b) => a * b));
            if (sizes.Length > 1) levels.Add(name, sizes);
            // Keep the declared size for recovery, as below.
            if (all.Count != total) miscounted.Add(name);
            while (all.Count < total) all.Add([.. cell.Leaves.SelectMany(l => new UInt128[l.Lanes])]);
            Lay(name, cell, [.. all.Take(total)]);
            return;
        }
        if (s is { Kind: SyntaxKind.Invoke, Nodes: [{ Text: "layout" }, ..] } && ArgumentsOf(s) is [var named]) {
            // Content digest identifying a seat record in a plan.
            var of = TypeNamed(named.Value) ?? Stored(named.Value, field: true);
            if (!t.IsBroken && !of.IsBroken && (t.Element != new Ty.Plain(PType.Of(Kind.U8)) || t.Count != 32 || !of.IsSeat)) {
                Error("T016", s.Span, new("`layout(T)` requires a `[u8; 32]` table and a seat record type") {
                    Note = "`layout(T)` produces the 32-byte content digest identifying a seat record.",
                    Help = "Declare the table as `[u8; 32]` and pass a valid seat struct type.",
                }, Stand(s.Span, "[0]"));
            }
            Lay(name, t.Element, [.. (of.IsSeat ? of.InputLayout.Hash : default).ToString().Chunk(2).Select(b => new UInt128[] { System.Convert.ToByte(new string(b), 16) })]);
            return;
        }
        if (s.Kind == SyntaxKind.Text) {
            Error("T016", s.Span, new($"Table `{name}` cannot be written as text") {
                Help = $"In a function write `let {name} = {s.Text}`, which can be indexed like a table.",
            }, Stand(s.Span, $"[{string.Join(", ", Enumerable.Repeat("0", t.Count))}]"));
            return;
        }
        var parts = s.Kind is SyntaxKind.List or SyntaxKind.Group ? s.Nodes : [s];
        if (s.Kind != SyntaxKind.List) {
            var (open, close) = s.Kind == SyntaxKind.Group ? (new Span(s.Span.Start, s.Span.Start + 1), new Span(s.Span.End - 1, s.Span.End)) : (Span.At(s.Span.Start), Span.At(s.Span.End));
            diagnostics.Fix("T016", source, s.Span, new("Table literal must use brackets `[1, 2, 3]`") {
                Note = "Parentheses group expressions or construct vectors.",
            }, Replace(open, "["), Replace(close, "]"));
        }
        var values = Listed(parts, t.Element, t.Count, $"table `{name}`");
        var spoiled = Lost(s.Span) || parts is [{ Kind: SyntaxKind.For }] && Untold(s.Span);
        if (values.Length != t.Count && !spoiled) {
            miscounted.Add(name);
            Error("T016", constants[name].Nodes[0].Span, new($"Table `{name}` expects {Many(Range.Exactly(t.Count), "element")}, but got {values.Length}") { Help = $"Provide exactly {t.Count} elements or change the declared length to `{values.Length}`." }, Stand(constants[name].Nodes[0].Span, $"[{t.Element}; {Math.Max(1, values.Length)}]"));
        }
        UInt128[][] laid = [.. values.Select(v => v.SelectMany(l => l).ToArray())];
        // Keep the declared length for recovery, so that rejected or missing elements cause no spurious index errors.
        var missing = Math.Max(t.Count - laid.Length, laid.Length == 0 ? 1 : 0);
        Lay(name, t.Element, missing <= 0 ? laid : [.. laid, .. Enumerable.Repeat<UInt128[]>([.. t.Element.Leaves.SelectMany(l => new UInt128[l.Lanes])], missing)]);
    }

    /// <summary>Evaluates a table's element expressions or <c>for</c> formula into constant leaf values.</summary>
    Seq<UInt128>[][] Listed(IReadOnlyList<Syntax> parts, Ty element, int most, string what) {
        Seq<UInt128>[] One(Syntax p) => Constants(ConstantExpression(p, element, what), element);
        return parts is [{ Kind: SyntaxKind.For } each] ? Each(each, most, One) : parts.Select(One).ToArray();
    }

    /// <summary>Stores a table of multi-lane values, structs or 256-bit integers as one scalar column table per leaf value.</summary>
    /// <param name="Pool">The bytes of all texts of the table. A text is where it begins there, and its length.</param>
    sealed record Wide(Ty Element, Seq<Table> Columns, Table? Pool = null) {
        public int Count => Columns[0].Values.Count;
        public IEnumerable<UInt128> At(int i) => Columns.Select(c => c.Values[i]);
    }
    readonly Dictionary<string, Wide> wide = new(StringComparer.Ordinal);

    /// <summary>Records a table's flattened numeric elements in the module.</summary>
    /// <param name="pool">The bytes of its texts, if the values count from there already.</param>
    void Lay(string name, Ty element, UInt128[][] values, byte[]? pool = null) {
        tableTypes.Add(name, element);
        if (element.Held is { IsVector: false, IsWide: false } scalar) {
            tables.Add(name, new Table(name, scalar, values.Select(v => v[0]).ToArray()));
            module.Tables.Add(tables[name]);
            return;
        }
        PType[] kinds = [.. element.Leaves.SelectMany(l => Enumerable.Repeat(l.Element, l.Lanes))];
        Table? texts = null;
        if (element.HoldsView) {
            pool ??= Pooled(element, values);
            texts = new Table($"{name}{FunctionSymbol.Made}text", PType.Of(Kind.U8), pool.Select(b => (UInt128)b).ToArray());
            module.Tables.Add(texts);
            // A start and a length take the smallest type that holds those of all rows.
            foreach (var (begins, i) in element.TextLanes.Select((t, i) => (t, i)).Where(x => x.t)) {
                foreach (var k in new[] { i, i + 1 }) kinds[k] = PType.Of(values.Max(v => v[k]) is var most && most <= byte.MaxValue ? Kind.U8 : most <= ushort.MaxValue ? Kind.U16 : Kind.U32);
            }
        }
        wide.Add(name, new Wide(element, kinds.Select((k, i) => new Table($"{name}{FunctionSymbol.Made}{i}", k, values.Select(v => v[i]).ToArray())).ToArray(), texts));
        foreach (var c in wide[name].Columns) {
            module.Tables.Add(c);
        }
    }

    /// <summary>Records an imported table under <c>Module.table</c> where a body first uses it.</summary>
    void Lay(string name, Ty element, InterfaceConstant from) {
        Did(new KeptBody.Deed.Tabled(name, element, from));
        if (!tableTypes.ContainsKey(name)) {
            var (stride, rows) = (element.Leaves.Sum(l => l.Lanes), ((Ty.Table)from.Type).Flat.Levels.Aggregate(1, (a, b) => a * b));
            Lay(name, element, [.. from.Values.Take(rows * stride).Chunk(stride)], element.HoldsView ? Unpacked(from.Values.Skip(rows * stride)) : null);
        }
    }

    // ---- texts in constants

    /// <summary>How the name of a text's table begins; the digest of its bytes follows.</summary>
    const string TextName = $"{FunctionSymbol.Made}text";

    /// <summary>What stands for a text among the numbers of a constant until its table is laid: the digest in the name of its bytes.</summary>
    static UInt128 TextOf(string symbol) => UInt128.Parse(symbol.AsSpan(symbol.Length - 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>
    /// Puts the texts of <paramref name="rows"/> into one run of bytes and says of each where it begins there. A text that lies in another one takes no room
    /// of its own, and one begins in the end of the one before where the bytes are the same.
    /// </summary>
    byte[] Pooled(Ty element, UInt128[][] rows) {
        var known = strings.ToDictionary(s => TextOf(s.Value), s => (Bytes: System.Text.Encoding.UTF8.GetBytes(s.Key), Size: 1));
        foreach (var t in tables.Values.Where(t => t.Name.StartsWith(ListName, StringComparison.Ordinal))) {
            known[TextOf(t.Name)] = ([.. t.Values.SelectMany(v => BitConverter.GetBytes(v)[..t.Element.Kind.Size])], t.Element.Kind.Size);
        }
        int[] starts = [.. element.TextLanes.Select((t, i) => t ? i : -1).Where(i => i >= 0)];
        var pool = new List<byte>();
        var places = new Dictionary<UInt128, int> { [0] = 0 };
        // The longest first, so that a text finds those that it lies in; else in the order of the table.
        foreach (var id in rows.SelectMany(r => starts.Select(i => r[i])).Where(id => id != 0).Distinct().OrderByDescending(id => known[id].Size == 1 ? known[id].Bytes.Length : int.MaxValue)) {
            var (text, size) = known[id];
            if (size > 1) {
                // Numbers wider than a byte come first, each run at a multiple of their size.
                while (pool.Count % size != 0) pool.Add(0);
                places.Add(id, pool.Count);
                pool.AddRange(text);
                continue;
            }
            var at = CollectionsMarshal.AsSpan(pool).IndexOf(text);
            if (at < 0) {
                var shared = Math.Min(pool.Count, text.Length - 1);
                while (!CollectionsMarshal.AsSpan(pool)[^shared..].SequenceEqual(text.AsSpan(0, shared))) shared--;
                at = pool.Count - shared;
                pool.AddRange(text.AsSpan(shared));
            }
            places.Add(id, at);
        }
        foreach (var r in rows) foreach (var i in starts) r[i] = (UInt128)places[r[i]];
        return pool.Count == 0 ? [0] : [.. pool];
    }

    /// <summary>The bytes of the texts of the constant or table <paramref name="name"/>, or null if it has none.</summary>
    byte[]? PoolOf(string name) => wide.GetValueOrDefault(name)?.Pool is { } pool ? [.. pool.Values.Select(b => (byte)b)] : null;

    /// <summary>The bytes of texts as an interface has them behind a constant's numbers: sixteen in each, the first one lowest.</summary>
    static IEnumerable<UInt128> Packed(byte[] pool) => pool.Chunk(16).Select(c => c.Reverse().Aggregate(UInt128.Zero, (n, b) => n << 8 | b));
    static byte[] Unpacked(IEnumerable<UInt128> packed) => [.. packed.SelectMany(BitConverter.GetBytes)];

    /// <summary>Resolves a local or imported table of vectors or structs.</summary>
    (string Name, Wide Table)? ResolveWide(Syntax s) {
        if (s.Kind == SyntaxKind.Name && constants.ContainsKey(s.Text)) {
            Constant(s.Text, s.Span);
            return wide.TryGetValue(s.Text, out var own) ? (s.Text, own) : null;
        }
        if (Others(s) is not ({ Held: null or { IsVector: true } or { IsWide: true } } element, var c, var name)) {
            return null;
        }
        Lay(name, element, c);
        return (name, wide[name]);
    }

    /// <summary>Reconstructs a constant expression of <paramref name="type"/> from its flattened leaf values.</summary>
    /// <param name="pool">The bytes of its texts, if it has any.</param>
    Expr Rebuilt(Ty type, Queue<UInt128> numbers, byte[]? pool) {
        if (type.IsText) {
            var (at, length) = ((int)numbers.Dequeue(), (int)numbers.Dequeue());
            return View((Ty.View)type, Text(System.Text.Encoding.UTF8.GetString(pool!, at, length)), Number(length));
        }
        if (type is Ty.View { IsRun: true } run) {
            var (at, length, size) = ((int)numbers.Dequeue(), (int)numbers.Dequeue(), run.Element.Held!.Kind.Size);
            return Run(run, new([.. Enumerable.Range(0, length).Select(k => pool.AsSpan(at + (k * size), size).ToArray().Reverse().Aggregate(UInt128.Zero, (n, b) => n << 8 | b))]));
        }
        return type is Ty.Record { HoldsView: true } r ? new Build(r, r.Members.Select(m => Rebuilt(m.Type, numbers, pool)).ToArray()) : Rebuilt(type, numbers);
    }

    static Expr Rebuilt(Ty type, Queue<UInt128> numbers) {
        if (type is Ty.Record r) {
            return new Build(r, r.Members.Select(m => Rebuilt(m.Type, numbers)).ToArray());
        }
        if (type is Ty.Enum { Holds: true } e) {
            return Worded(e, [.. e.WordTypes.Select(_ => numbers.Dequeue())]);
        }
        if (type.Held is not { } held) {
            return UnknownValue;  // already rejected where named
        }
        var lanes = Enumerable.Range(0, held.IsWide ? PType.WideWords : held.Lanes).Select(_ => numbers.Dequeue()).ToArray();
        var literal = new Literal(type, lanes);
        return held.IsFloat || held.Kind == Kind.Bool ? literal : literal with { Range = literal.Numbers.Select(Range.Exactly).Aggregate((a, b) => a.Join(b)) };
    }

    /// <summary>Constructs an enum value holding a payload from its encoded word values.</summary>
    static Expr Worded(Ty.Enum e, UInt128[] words) => words.Length == 1 ? new Literal(e, words) { Range = Range.Exactly(words[0]) } : new Build(e, words.Select(w => (Expr)new Literal(Ty.U64, new[] { w }) { Range = Range.Exactly(w) }).ToArray());

    /// <summary>Tracks the active loop variable and value while evaluating <c>[for k in a..b { ... }]</c>.</summary>
    Counting? counting;
    /// <summary>The counter of a table formula and its number now, inside that of the rows around it.</summary>
    /// <param name="Turns">The numbers that the counter takes, for a block that makes a function of its own.</param>
    sealed record Counting(string Name, BigInteger Now, Counting? Outer, Range Turns = default) {
        public BigInteger? Of(string name) => name == Name ? Now : Outer?.Of(name);
    }

    /// <summary>Evaluates a table-generating <c>for</c> formula element by element.</summary>
    T[] Each<T>(Syntax s, int most, Func<Syntax, T> one) {
        if (s.Nodes is not [var from, var to, { Kind: SyntaxKind.Block } block] || NameOf(s, 1) is not { } name) {
            Error("T016", s.Span, new("Table formula must have the form `[for k in a..b { ... }]`") {
                Help = "End the block with the value of the element.",
            }, Stand(s.Span, "0"));
            return [];
        }
        // A block of one value is that value; a longer one makes a function of its own.
        var value = block.Nodes is [{ Kind: SyntaxKind.Value, Nodes: [var only] }] ? only : block;
        if (ConstantExpression(from, Ty.U32, "a table's first number") is not Literal { Type.IsUnknown: false } first || ConstantExpression(to, Ty.U32, "a table's last number") is not Literal { Type.IsUnknown: false } last) {
            return [];
        }
        var (saved, end) = (counting, last.Range.Low + (s.Token(TokenKind.Inclusive) is null ? 0 : 1));
        var made = new List<T>();
        // Collect one past the limit to detect overflow.
        for (var k = first.Range.Low; k < end && made.Count <= most && !Untold(value.Span); k++) {
            counting = new(name, k, saved, new(first.Range.Low, end - 1));
            made.Add(one(value));
        }
        counting = saved;
        return made.ToArray();
    }

    /// <summary>Materializes an exported scalar table from an imported module under <c>Module.table</c>.</summary>
    Table? ImportedTable(Syntax s) {
        if (Others(s) is not ({ Held: { IsVector: false, IsWide: false } } element, var c, var name)) {
            return null;
        }
        Lay(name, element, c);
        return tables[name];
    }

    /// <summary>Returns the element type, constant metadata, and qualified name if <paramref name="s"/> names an imported table.</summary>
    (Ty Element, InterfaceConstant Table, string Name)? Others(Syntax s) =>
        s.Kind == SyntaxKind.Select && s.Nodes is [{ Kind: SyntaxKind.Name } left] && s.Token(TokenKind.Name) is { } n && IsImport(left.Text) && doors.To(left.Text) is { } face && face.Constant(s.TextOf(n)) is { Type: Ty.Table type } c
            ? (type.Flat.Element, c, $"{left.Text}.{c.Name}") : null;

    /// <summary>Formats a source-level default expression for <paramref name="type"/>, used in placeholder edits.</summary>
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
        // The place that takes it says the type that is left open.
        Ty.Record { Positional: true } r => $"{r with { Of = [] }}({Zeros(r)})",
        Ty.Record r => $"{r with { Of = [] }}({string.Join(", ", r.Members.Where(m => m.Start is null && !m.Type.Begins).Select(m => $"{m.Name} = {Zero(m.Type)}"))})",
        _ => "0",
    };

    /// <summary>Zeros for the members of a positional struct from number <paramref name="from"/> to the last that has no default.</summary>
    static string Zeros(Ty.Record r, int from = 0) => string.Join(", ", r.Members.Take(1 + Enumerable.Range(0, r.Members.Count).LastOrDefault(i => r.Members[i].Start is null && !r.Members[i].Type.Begins, -1)).Skip(from).Select(m => Zero(m.Type)));

    // ---- state

    void State(List<Syntax> items) {
        var blocks = items.Where(i => i.Kind == SyntaxKind.State).ToList();
        foreach (var extra in blocks.Skip(1)) {
            Error("N003", extra.Span, new("Duplicate `state` block in module") {
                Note = "A module can declare only one `state` block.",
                Places = [(blocks[0].Span, "first `state` block")],
                Help = "Combine all state fields into a single `state` block.",
            }, Stand(extra.Span, ""));
        }
        if (blocks.Count == 0 && scripts.Count == 0 && !ShowsLeft) {
            return;
        }
        foreach (var f in blocks.Take(1).SelectMany(b => b.All(SyntaxKind.Field))) {
            Field(f);
        }
        if (blocks.Count > 0) FactsOfState(blocks[0]);
        Shapes();
        foreach (var s in scripts.Values) {
            var at = s.Syntax.Declared!.Value.Span;
            var head = Head(s);  // Says what is wrong with a type, which working out the scripts leaves out.
            if (s.Exported) Askable(s, head);
            if (s.Result != Ty.None && !s.Result.IsBroken && s.Type!.Find(ScriptSymbol.Answer) < 0) {
                Error("T011", ResultNode(s.Syntax)!.Value.Span, new($"Script `{s.Name}` cannot return `{s.Result}`") {
                    Note = "What a script returns is kept in state until it starts again.",
                    Help = "Return a number, vector, `bool`, enum or a struct of these.",
                }, Stand(ResultNode(s.Syntax)!.Value.Span, "u32"));
            }
            if (s.Syntax.Child(SyntaxKind.Fact) is not null && s.Parameters.All(p => !p.Type.IsBroken)) {
                head.Result = Ty.None;  // Facts are of what it takes.
                FactsOf(head);
                s.Facts = head.Facts;
            }
            if (s.Of is { } of) {
                Shared(s, of);
                continue;
            }
            module.Fields.Add(new FieldSymbol(new Variable(s.Name, s.Type!, VariableKind.State, at, module.Fields.Count) { Mutable = true }, EarlierNames(s.Syntax), [.. s.Type!.Starts], at, at, at));
            module.Functions.Add(s.Step = new FunctionSymbol(s.Name, s.Syntax) { Effect = Effect.Sim, Script = s });
        }
        if (ShowsLeft) {
            module.Fields.Add(new FieldSymbol(new Variable(Scripts.Clock, Ty.U32, VariableKind.State, default, module.Fields.Count), Seq<string>.Empty, [.. Ty.U32.Starts], default, default, default));
        }
        if (RowsOf(module.Fields.Select(f => f.Variable.Type)) is { } rows) {
            module.Fields.Add(new FieldSymbol(new Variable(Scripts.Rows, rows, VariableKind.State, default, module.Fields.Count), Seq<string>.Empty, Constants(UnknownValue, rows), default, default, default));
        }
        module.Retired.AddRange(blocks.Count == 0 ? [] : Lineages(blocks[0], SyntaxKind.Field, module.Fields.Select(f => f.Variable.Name), "a state field"));
        // What a script was given twice under one name is told with its body, and no layout can hold it.
        var givenOnce = scripts.Values.All(s => s.Parameters.DistinctBy(p => p.Name).Count() == s.Parameters.Count());
        if (!diagnostics.Any && givenOnce && module.Fields.All(f => !f.Variable.Type.IsBroken)) {
            module.State = Layout();
        }
    }

    void Field(Syntax s) {
        if (s.Token(TokenKind.Name) is not { } n || s.Nodes.Count == 0) {
            return;
        }
        var (name, typeNode) = (s.TextOf(n), s.Nodes[0]);
        var type = InState(s);
        if (type.Parts.Any(l => l.IsFloat)) {
            Error("E001", typeNode.Span, new($"State field `{name}` cannot contain floating-point numbers") {
                Note = "Simulation state must produce identical bits across machines.",
                Help = "Use fixed-point numbers for the floating-point parts of this field.",
            }, Stand(typeNode.Span, FixedFor(type)));
            type = Ty.Unknown;
        } else if (type.Parts.Any(l => l.Kind == Kind.Ptr)) {
            Error("T008", typeNode.Span, new($"State field `{name}` cannot contain an address or view") {
                Note = "State stores values only, not addresses.",
                Help = "Store an integer identifier instead.",
            }, Stand(typeNode.Span, type is Ty.Array a ? $"[u64; {a.Count}]" : "u64"));
            type = Ty.Unknown;
        }
        if (name.Length > 64) {
            Error("F003", n.Span, new("State field name exceeds 64 characters") {
                Note = "A field's name is its persistent identity.",
                Help = "Shorten the field name to at most 64 characters.",
            }, Stand(n.Span, name[..64]));
        }
        Syntax? value = s.Nodes.Skip(1).Where(x => x.Kind != SyntaxKind.Lineage).Select(x => (Syntax?)x).FirstOrDefault();
        Seq<UInt128>[] defaults;
        Seq<Seq<UInt128>>? elements = null;
        // Outside raw modules, arrays of non-optional enums need an explicit initial variant even if zero is valid.
        var within = (type as Ty.Array)?.Flat.Element;
        var filled = type is Ty.Array && within is Ty.Enum { Set: false } each0 && (!each0.Optional || value is not null and not { Kind: SyntaxKind.List });
        if (filled && value is null && (!module.Raw || !type.CanStart)) {
            Error("A003", n.Span, new($"State field `{name}` requires a default variant") {
                Note = "Each array element starts as that variant.",
                Help = $"Write one after the type, as in `= {Zero(within!)}`.",
            }, StandAt(typeNode.Span.End, $" = {Zero(within!)}"));
        } else if (type.InPlace && !filled && Unsaid(type) is var (of, never) && never.Type is Ty.Array inner && Begins(inner) is null) {
            Error("A003", n.Span, new($"Member `{never.Name}` of `{of}` has no valid default") {
                Note = $"{AsElements(inner)}.",
                Help = $"Give `{never.Name}` a valid default in `{of}`.",
            }, Stand(typeNode.Span, "u32"));
        } else if (type.InPlace && !filled && Unsaid(type) is var (owner, member)) {
            var begins = member.Type is Ty.Array all ? Listing(all) : Zero(member.Type);
            // Place the default on the struct definition when declared in this module.
            Error("A003", n.Span, new($"Member `{member.Name}` of `{owner}` has no default value") {
                Help = $"Give `{member.Name}` a valid default in the definition of `{owner}`.",
            },
                owner.Home is "" && module.Declarations.TryGetValue(owner.Name, out var home) && home.All(SyntaxKind.Member).Where(m => NameOf(m, 0) == member.Name).Select(m => (Syntax?)m).FirstOrDefault() is { } said
                    ? StandAt(said.Nodes[0].Span.End, $" = {begins}") : Stand(typeNode.Span, "u32"));
        } else if (type is Ty.Array outside && !filled && !type.CanStart && value is null or { Text: "0" }) {
            if (Begins(outside) is null) {
                Error("A003", typeNode.Span, AsElements(outside), Stand(typeNode.Span, "u32"));
            } else if (Unmet(outside) is var (says, unmet, _)) {
                Error("A003", typeNode.Span, new($"Array `{type}` would start with values that break `{unmet.Said}` of `{says.Name}`") {
                    Help = $"Give the members of `{says.Name}` defaults that satisfy it, or list the elements.",
                }, Stand(typeNode.Span, "u32"));
            } else Error("A003", typeNode.Span, new($"Array `{type}` would start outside its declared range") {
                Help = "Include zero in the range or specify element defaults.",
            }, value is { } wrong ? Stand(wrong.Span, Listing(outside)) : StandAt(typeNode.Span.End, $" = {Listing(outside)}"));
        }
        if (value is not { } v) {
            if (!type.IsBroken && !type.InPlace && !type.Begins) {
                Error("A003", n.Span, new($"State field `{name}` requires a default value") {
                    Note = "New worlds and newly added fields start from this value.",
                    Help = Unmet(type) is var (says, unmet, _) ? $"Add a default value after the type, one with `{unmet.Said}` in its `{says.Name}`." : $"Add a default value after the type, such as `= {Zero(type)}`.",
                }, Unmet(type) is null ? StandAt(typeNode.Span.End, $" = {Zero(type)}") : Stand(typeNode.Span, "u32"));
            }
            defaults = [.. type.Starts];
        } else if (type.InPlace) {
            if (type is Ty.Array array && Elements(v, array, $"the default of `{name}`") is { } said) {
                elements = said;
            } else if (v.Text != "0") {
                Error("A004", v.Span, new($"Invalid default for `{type}`") {
                    Note = type is Ty.Array of && !of.Element.InPlace ? $"{AsElements(of)}." : "Omit the field default and set defaults on the struct members.",
                    Help = type is Ty.Array { Element.InPlace: false } ? "Provide a valid element list or comprehension." : "Remove the field default.",
                },
                    type is not Ty.Array a ? Stand(v.Span, "0") : Begins(a) is { } listed ? Stand(v.Span, listed) : Stand(typeNode.Span, "u32"));
            } else if (type.BeginsApart) {
                Error("A004", v.Span, new($"`{type}` does not start as all zeros") {
                    Note = "Its struct defines non-zero member defaults.",
                    Help = "Omit the `= 0` default.",
                }, Stand(new Span(typeNode.Span.End, v.Span.End), ""));
            }
            defaults = Constants(UnknownValue, type);
        } else {
            defaults = Constants(ConstantExpression(v, type, $"the default of `{name}`"), type);
        }
        if (Foreign(type) is { } elsewhere) {
            Error("T026", typeNode.Span, new($"`{elsewhere}` is a script of another module, which this state cannot run") {
                Note = "The scripts of a struct go on in the state of the module that declares it.",
                Help = "Keep these structs in the state of that module, or declare one here.",
            }, Stand(typeNode.Span, "u32"));
            type = Ty.Unknown;
        }
        if (Declare(name, "a state field", n.Span)) {
            module.Fields.Add(new FieldSymbol(new Variable(name, type, VariableKind.State, n.Span, module.Fields.Count) { Mutable = true }, EarlierNames(s), defaults, n.Span, typeNode.Span, s.Span) { Elements = elements });
        }
    }

    /// <summary>Finds a member inside a struct or nested array that lacks a required default value.</summary>
    (Ty.Record Of, Ty.Member Member)? Unsaid(Ty type) => type switch {
        Ty.Array a => Unsaid(a.Element),
        Ty.Record r => r.Members.Where(m => m.Start is null).Select(m => ((m.Type as Ty.Array)?.Flat.Element ?? m.Type) is not Ty.Record and var each
            && (!each.HasZero || !module.Raw && each is Ty.Enum { Set: false, Optional: false }) ? (r, m) : Unsaid(m.Type)).FirstOrDefault(x => x is not null),
        _ => null,
    };

    static string FixedFor(Ty type) => type is Ty.Plain { Type: { IsVector: true } v } ? $"fixed64x{v.Lanes}" : "fixed64";

    /// <summary>Extracts a constant expression's lane values, leaf by leaf.</summary>
    static Seq<UInt128>[] Constants(Expr value, Ty type) => value switch {
        Literal { Type.Pir.IsWide: true } l => [.. l.Lanes.Select(word => new Seq<UInt128>(new[] { word }))],
        Literal { Type.IsUnknown: false } l => [l.Lanes],
        Build { Type: Ty.Enum } b => [.. b.Parts.Select(p => ((Literal)p).Lanes)],
        Build { Type: Ty.Record r } b => [.. b.Parts.Zip(r.Members, (p, m) => Constants(p, m.Type)).SelectMany(x => x)],
        // Until its table is laid, a run is the digest in the name of its bytes.
        Build { Type.IsRun: true, Parts: [var at, Literal length] } => [new UInt128[] { at is SymbolAddress a ? TextOf(a.Symbol) : 0 }, length.Lanes],
        _ => [.. type.Leaves.Select(l => new Seq<UInt128>(new UInt128[l.Lanes]))],
    };

    LayoutDescriptor Layout() {
        var root = new StructType(module.Fields.Select(f => new Field(f.Variable.Name, f.Variable.Name, f.Variable.Type.ToLayout(), f.Was)).ToArray(), module.Retired.Select(r => r.Name).ToArray());
        // What the state says of its fields is part of its layout, as what a struct says of its members is: a save from
        // before the sentence does not fit by itself, and has to be brought over as for any other change of the layout.
        if (module.StateFacts.Count > 0 && module.StateFacts.All(f => f.Names.All(n => module.Fields[n.Of].Variable.Type is Ty.Plain))) {
            var at = Measure.Struct(root, LayoutRule.State).Offsets;
            LayoutTerm Term(FactName n) => ((Ty.Plain)module.Fields[n.Of].Variable.Type).Type.Element.Kind is var kind ? new((uint)(at[n.Of] + Math.Max(n.Lane, 0) * kind.Size), kind, n.Times) : null!;
            root = root with { Facts = module.StateFacts.Select(f => new LayoutFact(f.Names.Select(Term).OrderBy(x => x.At).ToArray(), (Int128)f.Plus)).ToArray() };
        }
        var bare = new LayoutDescriptor(LayoutRule.State, root);
        var image = new byte[bare.Size];
        var starts = Measure.Struct(root, LayoutRule.State).Offsets;
        for (var i = 0; i < module.Fields.Count; i++) {
            if (module.Fields[i].Variable.Type is { InPlace: true, BeginsApart: true } placed) {
                placed.Begun().CopyTo(image, starts[i]);
            }
            if (module.Fields[i] is { Elements: { } elements, Variable.Type: Ty.Array array }) {
                Ty.Listed(array, elements).CopyTo(image, starts[i]);
            }
            if (module.Fields[i].Variable.Type is { InPlace: false } type) {
                Ty.Image(type, module.Fields[i].Default).CopyTo(image, starts[i]);
            }
        }
        return new LayoutDescriptor(LayoutRule.State, root, image);
    }

    // ---- effects, inferred

    void Effects() {
        Recursion();
        Comparing();
        Keeping();
        // Propagate effects and node-code reasons from callees to callers.
        for (var changed = true; changed;) {
            changed = false;
            foreach (var f in module.Functions) {
                foreach (var (callee, span) in f.Calls) {
                    // Node code stays node code regardless of what it calls.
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
        foreach (var f in new[] { module.Begin, module.Tick, module.Migrate }.OfType<FunctionSymbol>().Concat(module.Functions.Where(f => f.Steps))) {
            // Of an imported function only the effect is known, and not why. All of std's `Cpu` asks for the processor.
            foreach (var (name, effect, result, node, asks, span) in f.Calls.Select(c => (c.Callee.Name, c.Callee.Effect, c.Callee.Result, c.Callee.Node, Asks: c.Callee.Node is AsksWhich or AsksStates, c.Span))
                .Concat(f.OutsideCalls.Select(c => (c.Callee.Name, c.Callee.Effect, c.Callee.Result, Node: (string?)"it requires node code", Asks: c.Callee.Library == "Cpu", c.Span)))) {
                if (effect == Effect.Node) {
                    Error("E002", span, new($"{FunctionSymbol.Said(name)} cannot run in `{f.Name}`") {
                        Note = $"Simulation excludes node code. Here {node ?? "the call requires node code"}.",
                        Help = asks ? AnyProcessor : "Move this work outside simulation.",
                    }, Stand(span, result == Ty.None ? "" : Zero(result)));
                } else if (effect.HasFlag(Effect.Floats)) {
                    Error("E001", span, new($"{FunctionSymbol.Said(name)} uses floating-point numbers and cannot run in `{f.Name}`") {
                        Help = "Use fixed-point numbers or move the calculation into a shader pass.",
                    }, Stand(span, result == Ty.None ? "" : Zero(result)));
                }
            }
        }
        foreach (var f in module.Passes.SelectMany(p => p.Stages)) {
            foreach (var (callee, span) in f.Calls.Where(c => !Effect.Gpu.HasFlag(c.Callee.Effect) || c.Callee.OutsideGpu is not null)) {
                var why = callee.Node ?? (callee.OutsideGpu is { } o ? NoShader(o.Type) : "it uses CPU memory");
                Error("E003", span, new($"Shader cannot call {FunctionSymbol.Said(callee.Name)}") {
                    Note = $"The call cannot run on the GPU because {why}.",
                    Help = "Move this call into simulation code, or use a shader-compatible alternative.",
                }, Stand(span, Zero(callee.Result)));
            }
            foreach (var (callee, span) in f.OutsideCalls.Where(c => !Effect.Gpu.HasFlag(c.Callee.Effect) || c.Callee.OutsideGpu is not null)) {
                var why = callee.Effect == Effect.Node ? "it is node code" : callee.Effect.HasFlag(Effect.Sim) ? "it reads memory" : NoShader(callee.OutsideGpu!);
                Error("E003", span, new($"Shader cannot call {FunctionSymbol.Said(callee.Name)}") {
                    Note = $"The call cannot run on the GPU because {why}.",
                    Help = "Move this call into simulation code, or use a shader-compatible alternative.",
                }, Stand(span, Zero(callee.Result)));
            }
        }
        // Shader functions can only be called from shaders and cannot read CPU memory.
        foreach (var f in module.Functions.Append(module.Entry).OfType<FunctionSymbol>().Where(f => f.Node is not null || f.Effect.HasFlag(Effect.Sim))) {
            var calls = f.Calls.Where(c => c.Callee.Effect.HasFlag(Effect.Gpu) && c.Callee.Node is null).Select(c => (c.Callee.Name, c.Callee.Result, c.Span))
                .Concat(f.OutsideCalls.Where(c => c.Callee.Effect == Effect.Gpu).Select(c => (c.Callee.Name, c.Callee.Result, c.Span))).ToList();
            foreach (var (name, result, span) in calls) {
                Error("E003", span, new($"{FunctionSymbol.Said(f.Name)} cannot call shader function {FunctionSymbol.Said(name)}") {
                    Note = $"This function requires the CPU because {f.Node ?? "it reads memory"}.",
                    Help = "Move the call into a shader pass, or use a fixed-point simulation version.",
                }, Stand(span, result == Ty.None ? "" : Zero(result)));
            }
            if (calls.Count == 0 && f.Shades is { } own) {
                Error("E003", own.Span, new($"Shader intrinsic `{own.Name}` cannot run in {FunctionSymbol.Said(f.Name)}") {
                    Note = $"{FunctionSymbol.Said(f.Name)} requires the CPU because {f.Node ?? "it reads memory"}.",
                    Help = $"Move `{own.Name}` into a shader pass or shader-only helper.",
                }, Stand(own.Span, "0"));
            }
        }
        Selves();
        foreach (var f in module.Functions.Where(Crosses)) {
            Exportable(f);
        }
    }

    static string NoShader(string used) => used == CallsItself ? "it calls itself, and SPIR-V, the language of Vulkan shaders, allows no function to do so" : $"it uses {used}, which shaders do not support";

    void Exportable(FunctionSymbol f) {
        var name = f.Of?.Name ?? f.Name;
        foreach (var (p, i) in f.Parameters.Select((p, i) => (p, i)).Where(x => !module.Raw && module.IsState(x.p.Type))) {
            if (i > 0) {
                Error("T036", p.Span, new($"Owner parameter `&State` of `{name}` must come first") {
                    Note = "Callers invoke this function through an owner input standing for `&State`.",
                    Help = "Move the `&State` parameter to be the first parameter.",
                }, Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
            }
            if (f.Result.HoldsView || f.Result is Ty.Maybe { Of.HoldsView: true }) {
                Error("T036", ResultNode(f.Syntax)!.Value.Span, new($"`{name}` cannot return a view in `{f.Result}` to callers") {
                    Note = "The owner's state can change while the view is held.",
                    Help = "Return a copy of the data without any views.",
                }, Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
            }
        }
        // Shader and generic bodies travel to callers and need no separate ABI signature here.
        if (f.Effect == Effect.Gpu && f.OutsideGpu is null || f.Of is not null || f.Any.Count > 0) {
            return;
        }
        // Skip export checks when the body failed checking and its effect is unknown.
        if (f.Effect != Effect.Sim && Untold(f.Syntax.Span) || f.Name.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal)) {
            return;
        }
        foreach (var p in f.Parameters.Where(p => p.Type is not Ty.Behaviour && !p.Type.IsBroken && Crossing(p.Type) is null)) {
            Error("T017", p.Span, new($"Exported function {FunctionSymbol.Said(f.Name)} cannot take `{p.Type}` across modules") {
                Help = p.Type is Ty.Record ? "Pass a reference or individual members instead." : "Pass its parts instead.",
            }, Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
        }
        if (f.Result != Ty.None && !f.Result.IsBroken && Crossing(f.Result) is null) {
            Error("T017", ResultNode(f.Syntax)!.Value.Span, new($"Exported function {FunctionSymbol.Said(f.Name)} cannot return `{f.Result}` across modules") {
                Help = "Return a number, vector, or view, or keep the function private to the module.",
            }, Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
        }
    }
}
