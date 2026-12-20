using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What a type that a call chooses is in one version of its function: <c>T</c> as <c>u32</c>.</summary>
public readonly record struct Chosen(string Name, Kind Kind);

/// <summary>A function for several types: <c>fn f(a: T) -> T where T in whole</c>. Each type that a call finds for it has a version, an ordinary function.</summary>
public sealed class GenericSymbol(string name, string type, Syntax syntax, Syntax group) {
    public string Name { get; } = name;
    /// <summary>What it calls its type.</summary>
    public string Type { get; } = type;
    public Syntax Syntax { get; } = syntax;
    /// <summary>Its <c>where</c>.</summary>
    public Syntax Group { get; } = group;
    /// <summary>The types that its group has, in the language's order.</summary>
    public IReadOnlyList<Kind> Kinds { get; internal set; } = [];
    /// <summary>What it takes and gives for each type; one that its signature does not fit is not there. Null until it is checked.</summary>
    internal Dictionary<Kind, (Ty[] Parameters, Ty Result)>? Heads { get; set; }
    /// <summary>The types that its body is right for. One that comes back to itself while it is checked takes all of them to be.</summary>
    internal HashSet<Kind> Fit { get; set; } = [];
    internal IReadOnlyList<Diagnostic> Problems { get; set; } = [];
    public string NameOf(Kind k) => $"{Name}{FunctionSymbol.Made}{k.Name}";
}

// One function for several kinds of number (spec/lang.md §4). Its body is checked for every type of its group where it is written, by
// checkers that report to it, so that no call is told of a mistake in it. A call finds the type and takes the version for it, which from
// there on is a function like any other: nothing past the checker knows that it had a T.
public sealed partial class Checker {
    readonly Dictionary<string, GenericSymbol> generics = new(StringComparer.Ordinal);
    /// <summary>The versions that calls have made and whose bodies are not read yet: none is read while another body is.</summary>
    readonly Queue<FunctionSymbol> awaiting = [];
    /// <summary>What T is in what is being read.</summary>
    Chosen? chosen;

    static readonly Kind[] Wholes = [Kind.I8, Kind.I16, Kind.I32, Kind.I64, Kind.I128, Kind.U8, Kind.U16, Kind.U32, Kind.U64, Kind.U128];
    static readonly Dictionary<string, Kind[]> Groups = new(StringComparer.Ordinal) {
        ["whole"] = Wholes, ["unsigned"] = [.. Wholes.Where(k => !PType.Of(k).IsSigned)], ["fraction"] = [Kind.Fixed64, Kind.Unit64, Kind.Float32],
    };
    static readonly Kind[] Choosable = [.. Wholes, .. Groups["fraction"]];
    /// <summary>The types that stand beside another: of its width with and without a sign, of twice its width, and what holds a direction in it.</summary>
    internal static readonly string[] Beside = ["unsigned", "signed", "wide", "unit"];

    static string Listed(IEnumerable<Kind> kinds) => string.Join(", ", kinds.Select(k => k.Name));
    static string Grouped(IReadOnlyList<Kind> kinds) => Groups.FirstOrDefault(g => g.Value.Length == kinds.Count && g.Value.All(kinds.Contains)).Key ?? Listed(kinds);

    // ---- what is written

    void Generic(Syntax s, Syntax group, string name) {
        if (group.Declared is not { } typed || group.Nodes.Count == 0) {
            return;
        }
        var type = s.TextOf(typed);
        if (Language.Contains(type) || declared.ContainsKey(type)) {
            var free = new[] { "T", "N", "U", "V" }.FirstOrDefault(n => !declared.ContainsKey(n)) ?? Fresh("T");
            Error("N002", typed.Span, $"'{type}' already names {(declared.TryGetValue(type, out var other) ? other.What : "something of the language")}; name the type that a call chooses {free}", Stand(typed.Span, free));
            return;
        }
        if (s.Exported && module.Raw) {
            Error("T040", s.Operator!.Value.Span, $"'{name}' is for several types, so its code goes into its callers', and a raw module's stays in it; export it from a module that is not raw", Stand(new Span(s.Span.Start, s.Token(TokenKind.Name, 1)!.Value.Start), ""));
        }
        var parameters = s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Where(p => p.Nodes.Count > 0).Select(p => p.Nodes[^1]).ToList() ?? [];
        if (!parameters.Append(ResultNode(s) ?? default).Any(n => n.Tree is not null && Names(n, type))) {
            Error("T040", group.Span, $"nothing that '{name}' takes or gives is of {type}, so no call can choose it", Stand(group.Span, ""));
            return;
        }
        var kinds = new List<Kind>();
        if (group.Nodes is [var only] && Groups.TryGetValue(only.Text, out var all)) {
            // A range proves nothing of a float, so a function that asks for one is not for floats.
            var ranged = parameters.Any(n => Ranged(n, type));
            kinds.AddRange(all.Where(k => !ranged || k != Kind.Float32));
        } else {
            foreach (var n in group.Nodes) {
                var at = Array.FindIndex(Choosable, k => k.Name == n.Text);
                if (at < 0 || kinds.Contains(Choosable[at])) {
                    var near = Nearest.To(n.Text, group.Nodes.Count > 1 ? Choosable.Select(k => k.Name) : Groups.Keys.Concat(Choosable.Select(k => k.Name)));
                    Error("T040", n.Span, at >= 0 ? $"{n.Text} stands here twice" : Groups.ContainsKey(n.Text) ? $"{n.Text} is a group and stands alone; list types, or name one group"
                        : $"{n.Text} is no type that a call can choose; they are whole, unsigned, fraction, or a list of {Listed(Choosable)}",
                        at >= 0 || near is null || Groups.ContainsKey(n.Text) ? Stand(group.Nodes.Count == 1 ? n.Span : group.Nodes[0] == n ? new Span(n.Span.Start, group.Nodes[1].Span.Start) : new Span(group.Nodes[group.Nodes.IndexOf(n) - 1].Span.End, n.Span.End), group.Nodes.Count == 1 ? "whole" : "")
                            : Replace(n.Span, near));
                } else {
                    kinds.Add(Choosable[at]);
                }
            }
        }
        generics.Add(name, new GenericSymbol(name, type, s, group) { Kinds = kinds });
    }

    /// <summary>Whether a type's text names <paramref name="type"/>, or a vector of it.</summary>
    static bool Names(Syntax s, string type) => s.Kind is SyntaxKind.NamedType or SyntaxKind.Name && NameOf(s, 0) is { } n && (n == type || LanesOf(n, type) > 1) || s.Nodes.Any(n => Names(n, type));
    static bool Ranged(Syntax s, string type) => s.Kind == SyntaxKind.RangedType && Names(s.Nodes[0], type) || s.Nodes.Any(n => Ranged(n, type));
    /// <summary>How many lanes <c>T</c> or <c>Tx3</c> has, or 0 for another name.</summary>
    static int LanesOf(string name, string type) => name == type ? 1 : name.Length == type.Length + 2 && name.StartsWith(type, StringComparison.Ordinal) && name[^2] == 'x' && name[^1] is >= '2' and <= '4' ? name[^1] - '0' : 0;

    /// <summary>T, or a vector of it, where a function that has one is read.</summary>
    Ty? ChosenBy(string name) => chosen is { } c && LanesOf(name, c.Name) is > 0 and var lanes ? new Ty.Plain(lanes == 1 ? PType.Of(c.Kind) : PType.Vec(c.Kind, lanes)) : null;

    /// <summary><c>unsigned(T)</c>, <c>signed(T)</c>, <c>wide(T)</c> and <c>unit(T)</c>, of any type that has one.</summary>
    Ty StandingBeside(string what, Ty of, string lanes, Span span) {
        if (of.IsUnknown) {
            return of;
        }
        Kind? Whole(int width, bool sign) => Wholes.Cast<Kind?>().FirstOrDefault(k => PType.Of(k!.Value) is var t && t.Width == width && t.IsSigned == sign);
        var kind = of is not Ty.Plain { Limits: null, Type: { IsVector: false } t } ? null : what switch {
            "unit" => t.Kind is Kind.Fixed64 or Kind.Unit64 ? Kind.Unit64 : t.Kind == Kind.Float32 ? Kind.Float32 : (Kind?)null,
            _ when !t.IsInt => null,
            "wide" => Whole(2 * t.Width, t.IsSigned),
            _ => Whole(t.Width, what == "signed"),
        };
        if (kind is not { } found) {
            Error("T040", span, $"{of} has no type that is {what}({of}); {(what switch { "unit" => "fixed64, unit64 and float32 have", "wide" => "whole numbers of 8 to 64 bits have", _ => "whole numbers have" })}", Stand(span, of.ToString()!));
            return Ty.Unknown;
        }
        return new Ty.Plain(lanes is ['x', >= '2' and <= '4' and var n] ? PType.Vec(found, n - '0') : PType.Of(found));
    }

    /// <summary>The number type that converts where a call stands: <c>u8(x)</c>, <c>T(x)</c> and <c>wide(T)(x)</c>. Null where the call is another.</summary>
    string? ConversionOf(Syntax call) {
        var callee = call.Nodes[0];
        if (callee.Kind == SyntaxKind.Name) {
            return Conversions.Contains(callee.Text) ? callee.Text : chosen is { } c && c.Name == callee.Text ? c.Kind.Name : null;
        }
        return callee.Kind == SyntaxKind.Invoke && BesideIn(callee) is Ty.Plain { Type: { IsVector: false } t } ? t.Kind.Name : null;
    }

    /// <summary><c>wide(T)</c> where a value could stand; null where it is none of these.</summary>
    Ty? BesideIn(Syntax s) => s is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name } what, ..] } && Beside.Contains(what.Text) && ArgumentsOf(s) is [{ Name: null, Value: var of }] && NumberNamed(of) is { } t
        ? StandingBeside(what.Text, t, "", s.Span) : null;

    /// <summary>A number's type that stands where a value could: <c>u32</c>, <c>T</c> and <c>wide(T)</c>.</summary>
    Ty.Plain? NumberNamed(Syntax s) => (s.Kind == SyntaxKind.Name ? Plains.GetValueOrDefault(s.Text) ?? ChosenBy(s.Text) : BesideIn(s)) as Ty.Plain;

    // ---- its check

    /// <summary>
    /// Checks a function for each type of its group, once. What fails in one place is told once, with the types it fails for. This is done while
    /// constants are made, or after them and before the module reads any body, and the state's names are in no function's sight yet.
    /// </summary>
    void Checked(GenericSymbol g) {
        if (g.Heads is not null) {
            return;
        }
        g.Heads = [];
        var all = new List<(Kind Kind, Checker By, FunctionSymbol Version)>();
        foreach (var k in g.Kinds) {
            var by = Apart(new Diagnostics { Rewritten = diagnostics.Rewritten });
            by.declared.TryAdd(g.Type, ("the type that a call chooses", g.Group.Declared!.Value.Span));
            var f = by.Version(g, k);
            all.Add((k, by, f));
            if (f.Parameters.All(p => !p.Type.IsUnknown) && !f.Result.IsUnknown && (f.Result as Ty.Maybe)?.Of.IsUnknown != true) {
                g.Heads[k] = ([.. f.Parameters.Select(p => p.Type)], f.Result);
            }
        }
        g.Fit = [.. g.Heads.Keys];
        g.Problems = Together(g.Syntax, g.Group, all, f => {
            if (g.Heads.ContainsKey(f.Kind)) {
                f.By.Function(f.Version);
            }
        }, out var fit);
        g.Fit.IntersectWith(fit);
        // unsigned(T) alone is one type for two of T.
        var twins = g.Heads.GroupBy(h => g.Heads.First(o => Takes(o.Value.Result, h.Value.Result) && o.Value.Parameters.Zip(h.Value.Parameters).All(p => Takes(p.First, p.Second))).Key, h => h.Key).ToList();
        if (g.Problems.Count == 0 && twins.FirstOrDefault(t => t.Count() > 1) is { } same) {
            var at = new Span(g.Group.Nodes[0].Span.Start, g.Group.Nodes[^1].Span.End);
            g.Problems = [new Diagnostic("T040", source, at, $"'{g.Name}' takes and gives the same for {string.Join(" and ", same.Select(k => k.Name))}, so no call can choose between them", [Stand(at, Grouped([.. twins.Select(t => t.Key)]))])];
        }
    }

    /// <summary>A checker that knows what this module declares, and nothing of the body that this one may be in.</summary>
    Checker Apart(Diagnostics to) {
        var apart = Quiet(to);
        (apart.where, apart.flow, apart.wrapping, apart.chosen, apart.ahead, apart.failing) = (Where.Constant, new Flow(), false, null, null, null);
        foreach (var name in locals.Keys) {
            apart.locals.Remove(name);
            apart.declared.Remove(name);
        }
        return apart;
    }

    /// <summary>What checkers that each took T for another type found in <paramref name="item"/>, told once for each place.</summary>
    List<Diagnostic> Together(Syntax item, Syntax group, List<(Kind Kind, Checker By, FunctionSymbol Version)> all, Action<(Kind Kind, Checker By, FunctionSymbol Version)> read, out List<Kind> fit) {
        var found = new List<(Kind Kind, Diagnostic Of)>();
        foreach (var one in all) {
            read(one);
            one.By.Recursion();
            foreach (var (at, note) in one.By.notes) {
                notes.TryAdd(at, note);
            }
            foreach (var (at, type) in one.By.module.Decimals) {
                module.Decimals.TryAdd(at, type);
            }
            // What lies elsewhere is told there.
            found.AddRange(one.By.diagnostics.All.Where(d => d.Source == source && item.Span.Start <= d.Span.Start && d.Span.End <= item.Span.End).Select(d => (one.Kind, d)));
        }
        var kinds = all.Select(a => a.Kind).ToList();
        fit = [.. kinds.Where(k => found.All(f => f.Kind != k))];
        var left = fit;
        return [.. found.GroupBy(f => (f.Of.Code, f.Of.Span.Start)).Select(same => {
            var failing = same.Select(f => f.Kind).ToList();
            var first = same.First().Of;
            var problem = failing.Count == kinds.Count && same.All(f => f.Of.Problem == first.Problem) ? first.Problem : $"{(failing.Count == kinds.Count && kinds.Count > 2 ? $"for every {chosenName(group)}, as {failing[0].Name}" : $"with {chosenName(group)} as {Listed(failing)}")}: {first.Problem}";
            // A fix that is the same for all but for the type's name is written with T. One that settles what the author has to gives way to
            // another, that the types which fail go.
            var written = same.Select(f => f.Of.Fix.Select(e => e with { Text = Renamed(e.Text, f.Kind.Name, chosenName(group)) }).ToList()).ToList();
            IReadOnlyList<Edit> fix = written.All(w => w.SequenceEqual(written[0])) && (left.Count == 0 || !first.StandIn) ? written[0]
                : left.Count > 0 ? [Stand(new Span(group.Nodes[0].Span.Start, group.Nodes[^1].Span.End), Grouped(left))] : first.Fix;
            return first with { Problem = problem, Fix = fix };
        }).OrderBy(d => d.Span.Start)];
        string chosenName(Syntax where) => where.TextOf(where.Declared!.Value);
    }

    /// <summary>A text with a word put for another, where that stands by itself.</summary>
    static string Renamed(string text, string word, string with) {
        for (var at = 0; (at = text.IndexOf(word, at, StringComparison.Ordinal)) >= 0;) {
            var end = at + word.Length;
            static bool Letter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
            // A vector's name begins with its lane's.
            var last = end + 1 < text.Length && text[end] == 'x' && text[end + 1] is >= '2' and <= '4' ? end + 2 : end;
            if (at > 0 && Letter(text[at - 1]) || last < text.Length && Letter(text[last])) {
                at = end;
            } else {
                text = text[..at] + with + text[end..];
                at += with.Length;
            }
        }
        return text;
    }

    // ---- its versions and its calls

    /// <summary>The version of a function for one type, its signature read; its body is, when nothing else is being read.</summary>
    FunctionSymbol Version(GenericSymbol g, Kind k) {
        if (functions.TryGetValue(g.NameOf(k), out var made)) {
            return made;
        }
        var f = new FunctionSymbol(g.NameOf(k), g.Syntax) { Of = g, Chosen = new Chosen(g.Type, k) };
        var saved = (chosen, wrapping, counting);
        (chosen, wrapping, counting) = (f.Chosen, false, null);
        Header(f);
        (chosen, wrapping, counting) = saved;
        awaiting.Enqueue(f);
        return f;
    }

    /// <summary>Reads the bodies of the versions that were called, and of those that they call.</summary>
    void Versions() {
        while (awaiting.TryDequeue(out var f)) {
            Function(f);
        }
    }

    Expr GenericCall(Syntax s, GenericSymbol g, Ty? want) {
        Checked(g);
        Noted(s.Nodes[0].Span, "", g.Name, null, Uses.Calls);
        if (g.Heads!.Count == 0) {
            return UnknownValue;
        }
        string[]? names = g.Syntax.Positional ? null : [.. g.Syntax.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Where(p => p.Nodes.Count > 0).Select(p => NameOf(p, 0)!)];
        var first = g.Heads.First().Value.Parameters;
        if (!Counted(s, g.Name, first.Length, first, names: names) || !ByName(s, g.Name, names)) {
            return UnknownValue;
        }
        return Found(s, g.Name, g.Type, g.Heads, want) is { } k && g.Fit.Contains(k) ? FunctionCall(s, Version(g, k), want) : UnknownValue;
    }

    /// <summary>
    /// Whether an expression waits for its type as a bare number does: a call gives T and its arguments do not say which, as <c>low_mask(count = 5)</c>,
    /// alone or among bare numbers.
    /// </summary>
    bool Open(Syntax s) {
        bool Within(IEnumerable<Syntax> parts) => parts.ToList() is var all && all.Any(Open) && all.All(p => Flexible(p) || Open(p));
        bool Asks(IReadOnlyList<(Ty[] Parameters, Ty Result)> heads, int skip) {
            bool Differs(Func<(Ty[] Parameters, Ty Result), Ty> of) => heads.Any(h => !Takes(of(h), of(heads[0])));
            var args = ArgumentsOf(s);
            return heads.Count > 1 && args.Count == heads[0].Parameters.Length - skip && Differs(h => h.Result)
                && args.Select((a, i) => (a.Value, At: i + skip)).All(a => Flexible(a.Value) || !Differs(h => h.Parameters[a.At]) || Open(a.Value));
        }
        switch (s.Kind) {
            case SyntaxKind.Group when s.Nodes.Count == 1: return Open(s.Nodes[0]);
            case SyntaxKind.Unary when !s.Has("not"): return Within(s.Nodes);
            case SyntaxKind.Binary when s.Operator is { } op && ArithOf(op.Kind) is not null && !Doubled(s): return Within(s.Nodes);
            case SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is var callee:
                if (callee is { Kind: SyntaxKind.Name, Text: "min" or "max" or "wrap" or "sat" or "abs" }) {
                    return Within(ArgumentsOf(s).Select(a => a.Value));
                }
                if (callee.Kind == SyntaxKind.Name && generics.TryGetValue(callee.Text, out var own)) {
                    Checked(own);
                    return Asks([.. own.Heads!.Values], 0);
                }
                return callee.Kind == SyntaxKind.Select && callee.Nodes is [{ Kind: SyntaxKind.Name } from] && callee.Token(TokenKind.Name) is { } member && IsImport(from.Text)
                    && doors.To(from.Text)?.Generic(callee.TextOf(member)) is { } several && Asks([.. several.Versions.Select(v => (v.As.Parameters.ToArray(), v.As.Result))], 0);
            default: return false;
        }
    }

    /// <summary>
    /// The type that a call is for: one that fits the arguments that have a type and the place its result goes to. Bare numbers say nothing, and
    /// are checked against what the others said. Null where none or several are left, with the reason told.
    /// </summary>
    Kind? Found(Syntax s, string name, string type, IReadOnlyDictionary<Kind, (Ty[] Parameters, Ty Result)> heads, Ty? want) {
        var args = ArgumentsOf(s);
        var left = heads.Keys.ToList();
        bool Tells(int i) => heads.Values.Any(h => !Takes(h.Parameters[i], heads[left[0]].Parameters[i]));
        (Syntax At, Ty Type)? wrong = null;
        var unsaid = new List<Syntax>();
        for (var i = 0; i < args.Count; i++) {
            if (Flexible(args[i].Value) || !Tells(i)) {
                continue;
            }
            if (Unwrapped(() => Own(args[i].Value)) is not { IsUnknown: false } given) {
                unsaid.Add(args[i].Value);
            } else if (left.Where(k => Takes(heads[k].Parameters[i], given)).ToList() is { Count: > 0 } fit) {
                left = fit;
            } else {
                wrong ??= (args[i].Value, given);
            }
        }
        // What meets a vector has the type of its lanes.
        foreach (var to in want is { IsUnknown: false } ? new[] { want, ElementOf(want) } : []) {
            if (left.Count > 1 && left.Where(k => Takes(to, heads[k].Result)).ToList() is { Count: > 0 } wanted) {
                left = wanted;
            }
        }
        if (left.Count == 1) {
            return left[0];  // an argument that does not fit is told of as in any call
        }
        if (wrong is { } bad) {
            Error("T041", bad.At.Span, $"'{name}' takes {type} in {Grouped([.. heads.Keys])} here, and this is {bad.Type}",
                bad.Type.Scalar is { IsInt: true } && heads.ContainsKey(Kind.Fixed64) ? Replace(bad.At.Span, $"fixed64({bad.At.Text})") : Stand(bad.At.Span, "0"));
            return null;
        }
        var told = diagnostics.All.Count;
        foreach (var at in unsaid) {
            Unwrapped(() => Bind(at, null));
        }
        if (diagnostics.All.Count > told) {
            return null;
        }
        // The type is the author's to choose; the fix takes a usual one that the numbers fit.
        var usual = new[] { Kind.U32, Kind.I32, Kind.U64, Kind.I64, Kind.Fixed64 }.Concat(left).First(k => left.Contains(k)
            && args.Select((a, i) => (a.Value, Type: heads[k].Parameters[i])).All(x => !Flexible(x.Value) || Quiet() is var q && q.Coerce(q.Bind(x.Value, x.Type), x.Type, default) is { Type.IsUnknown: false } && !q.diagnostics.Any || k == left[^1]));
        // A number that is given as T, alone or among others, which then have its type too.
        var bare = args.Where((a, i) => Flexible(a.Value) && heads.All(h => h.Value.Parameters[i] is Ty.Plain p && p.Type.Kind == h.Key)).SelectMany(a => BareNumbers(a.Value)).ToList();
        var missed = want is { IsUnknown: false } && left.All(k => !Takes(want, heads[k].Result));
        Error("T041", s.Span, missed ? $"{want} is needed here, and '{name}' gives it for no {type} in {Listed(left)}" : $"nothing here says which type '{name}' is for; it can be {Listed(left)}",
            bare.Count > 0 ? new Edit(Span.At(bare[0].Span.End), usual.Name, true) : Stand(s.Span, $"{heads[usual].Result.Scalar?.ToString() ?? usual.Name}({s.Text})"));
        return null;
    }

    /// <summary>Whether a place of one type takes a value of another, but for their ranges.</summary>
    static bool Takes(Ty to, Ty given) => (to, given) switch {
        (Ty.Plain a, Ty.Plain b) => a.Type == b.Type,
        (Ty.View a, Ty.View b) => Takes(a.Element, b.Element),
        (Ty.View a, Ty.Array b) => Takes(a.Element, b.Element),
        (Ty.View a, Ty.Table b) => Takes(a.Element, b.Element),
        (Ty.Maybe a, Ty.Maybe b) => Takes(a.Of, b.Of),
        (Ty.Maybe a, _) => Takes(a.Of, given),
        (Ty.Enum { Optional: true } a, Ty.Enum { Optional: true } b) => Takes(a.Some.Of!, b.Some.Of!),
        (Ty.Enum { Optional: true } a, Ty.Maybe b) => Takes(a.Some.Of!, b.Of),
        (Ty.Enum { Optional: true } a, _) => Takes(a.Some.Of!, given),
        _ => Same(to, given),
    };
}
