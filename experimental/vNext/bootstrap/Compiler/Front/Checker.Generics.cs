using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Represents one instantiation of a generic function by element kind and lane count (<c>0</c> without a lane parameter).</summary>
/// <remarks>Without a type parameter, <see cref="Kind"/> distinguishes a floating-point overload (<c>float32</c>) from the primary body (<c>fixed64</c>).</remarks>
public readonly record struct Choice(Kind Kind, int Lanes = 0) {
    /// <summary>Gets the version key used in symbols and timing baselines.</summary>
    public string Name => Lanes == 0 ? Kind.Name : $"{Kind.Name}x{Lanes}";
    /// <summary>Reads what <see cref="Name"/> wrote, or gives null for another word.</summary>
    internal static Choice? Parse(string name) {
        var at = name.LastIndexOf('x');
        var (kind, lanes) = at > 0 && int.TryParse(name[(at + 1)..], out var n) ? (name[..at], n) : (name, 0);
        return Checker.Choosable.Where(k => k.Name == kind).Select(k => (Choice?)new Choice(k, lanes)).FirstOrDefault();
    }
    internal string TypeName => new PType(Kind, Math.Max(1, Lanes)).ToString();
}

/// <summary>Binds a generic function's type and lane parameters for one instantiation. Empty names indicate omitted parameters.</summary>
public readonly record struct Chosen(string Name, Kind Kind, string Span, int Lanes);

/// <summary>Represents one body of a generic function and its <c>where</c> clauses (a floating-point overload is a second form).</summary>
internal sealed record GenericForm(Syntax Syntax, Syntax? Group, Syntax? Limits, string Type, string Span, IReadOnlyList<Choice> Choices) {
    public Chosen Of(Choice k) => new(Type, k.Kind, Span, k.Lanes);
    /// <summary>Gets the source span covering the <c>where</c> clauses.</summary>
    public Span Clause => new((Group ?? Limits)!.Value.Span.Start, (Limits ?? Group)!.Value.Span.End);
}

/// <summary>Represents a generic function (<c>fn f(a: T) -&gt; T where T in integer</c>) instantiated per concrete type and number of lanes.</summary>
public sealed class GenericSymbol(string name, Syntax syntax) {
    public string Name { get; } = name;
    /// <summary>Gets the primary declaration without any floating-point overload.</summary>
    public Syntax Syntax { get; } = syntax;
    internal List<GenericForm> Forms { get; } = [];
    /// <summary>Gets the type parameter name, or an empty string.</summary>
    public string Type => Forms.Select(f => f.Type).FirstOrDefault(t => t.Length > 0) ?? "";
    /// <summary>Gets the lane parameter name, or an empty string.</summary>
    public string Span => Forms.Select(f => f.Span).FirstOrDefault(t => t.Length > 0) ?? "";
    /// <summary>Gets the instantiations in declaration group order.</summary>
    public IReadOnlyList<Choice> Choices => [.. Forms.SelectMany(f => f.Choices)];
    internal GenericForm FormOf(Choice k) => Forms.First(f => f.Choices.Contains(k));
    /// <summary>Maps each valid choice to its concrete parameter and return types; null until checked.</summary>
    internal Dictionary<Choice, (Ty[] Parameters, Ty Result)>? Heads { get; set; }
    /// <summary>Choices whose body checked cleanly (recursive self-calls assume validity).</summary>
    internal HashSet<Choice> Fit { get; set; } = [];
    internal IReadOnlyList<Diagnostic> Problems { get; set; } = [];
    /// <summary>True once every version has been checked, so that <see cref="Fit"/> and <see cref="Problems"/> are final.</summary>
    internal bool Judged { get; set; }
    /// <summary>One of its versions as it was checked, which is looked at for all if nothing calls it (<see cref="Escapes"/>).</summary>
    internal FunctionSymbol? Sample { get; set; }
    public string NameOf(Choice k) => $"{Name}{Pir.Function.Made}{k.Name}";
}

// Generic functions are checked once per type in their `where` group using isolated checkers,
// so errors are reported at the declaration rather than at call sites. Each instantiated
// specialization becomes an ordinary function past the checker.
public sealed partial class Checker {
    readonly Dictionary<string, GenericSymbol> generics = new(StringComparer.Ordinal);
    /// <summary>Specializations created by call sites whose bodies are queued for checking after the current body finishes.</summary>
    readonly Queue<FunctionSymbol> awaiting = [];
    /// <summary>Gets the active type-parameter binding for the specialization currently being checked.</summary>
    Chosen? chosen;

    static readonly Kind[] Wholes = [Kind.I8, Kind.I16, Kind.I32, Kind.I64, Kind.I128, Kind.I256, Kind.U8, Kind.U16, Kind.U32, Kind.U64, Kind.U128, Kind.U256];
    static readonly Kind[] Fractions = [Kind.Fixed64, Kind.Unit64, Kind.Float32];
    internal static readonly Kind[] Choosable = [.. Wholes, .. Fractions];
    static readonly Dictionary<string, Kind[]> Groups = new(StringComparer.Ordinal) {
        ["integer"] = Wholes, ["unsigned"] = [.. Wholes.Where(k => !PType.Of(k).IsSigned)], ["signed"] = [.. Wholes.Where(k => PType.Of(k).IsSigned)],
        ["fractional"] = Fractions, ["number"] = Choosable,
    };
    /// <summary>Names of derived type operators: <c>unsigned</c>, <c>signed</c>, <c>wide</c>, and <c>unit</c>.</summary>
    internal static readonly string[] Beside = ["unsigned", "signed", "wide", "unit"];

    /// <summary>Maximum lane count of a vector.</summary>
    const int MostLanes = 4;

    static string Listed(IEnumerable<Kind> kinds) => string.Join(", ", kinds.Select(k => k.Name));
    static string Grouped(IReadOnlyList<Kind> kinds) => Groups.FirstOrDefault(g => g.Value.Length == kinds.Count && g.Value.All(kinds.Contains)).Key ?? Listed(kinds);

    // ---- Declaration parsing

    /// <summary>Declares a generic function, or adds its floating-point overload to <paramref name="first"/>.</summary>
    void Generic(Syntax s, string name, GenericSymbol? first = null) {
        var clauses = s.All(SyntaxKind.Where).ToList();
        Syntax? group = null, limits = null;
        foreach (var clause in clauses) {
            if (ParameterOf(clause) is not { } typed || clause.Nodes.Count == 0) {
                return;
            }
            var lanes = clause.Token(TokenKind.Range) ?? clause.Token(TokenKind.Inclusive);
            if ((lanes is null ? group : limits) is { } twice) {
                Error("T040", clause.Span, new($"`where` has two {(lanes is null ? "type" : "lane")} parameters, `{twice.TextOf(ParameterOf(twice)!.Value)}` and `{clause.TextOf(typed)}`") {
                    Help = "Use at most one type parameter and one lane parameter.",
                }, Stand(clause.Span, ""));
                return;
            }
            if (Conflicts(clause, lanes is not null, group is { } other1 ? [other1.TextOf(ParameterOf(other1)!.Value)] : [])) {
                return;
            }
            if (lanes is null) {
                group = clause;
            } else {
                limits = clause;
            }
        }
        var type = group is { } g0 ? g0.TextOf(ParameterOf(g0)!.Value) : "";
        var span = limits is { } l0 ? l0.TextOf(ParameterOf(l0)!.Value) : "";
        if (s.Exported && module.Raw) {
            Error("T040", s.Operator!.Value.Span, new($"A `raw` module cannot export generic function `{name}`") {
                Note = "Generic function bodies are instantiated in callers, while a `raw` module keeps its code private.",
                Help = "Remove `export` or move the function to a non-`raw` module.",
            }, Stand(new Span(s.Span.Start, s.Token(TokenKind.Name, 1)!.Value.Start), ""));
        }
        var parameters = s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Where(p => p.Nodes.Count > 0).Select(p => p.Nodes[^1]).ToList() ?? [];
        var head = parameters.Append(ResultNode(s) ?? default).Where(n => n.Tree is not null).ToList();
        foreach (var clause in clauses) {
            var word = clause.TextOf(ParameterOf(clause)!.Value);
            if (!head.Any(n => word == type ? Names(n, type, span) : Spans(n, span))) {
                Error("T040", clause.Span, new($"{(word == type ? "Type" : "Lane")} parameter `{word}` does not appear in `{name}`'s signature") {
                    Note = $"Calls cannot infer a {(word == type ? "type" : "lane")} parameter that appears in no parameter or return type.",
                    Help = word == type ? $"Use `{word}` in a parameter or return type, or remove the `where` clause." : $"Write `{(type.Length > 0 ? type : "fixed64")}x{word}` for a vector of `{word}` lanes, or remove the clause.",
                }, Stand(clause.Span, ""));
                return;
            }
        }
        var counts = new List<int> { 0 };
        if (limits is { } ends) {
            if (Lanes(ends) is not { } some) {
                return;
            }
            counts = some;
        }
        // Without a type parameter, Kind only distinguishes the primary body from its floating-point overload.
        var kinds = group is { } types ? KindsIn(types, parameters, type, span) : [first is null ? Kind.Fixed64 : Kind.Float32];
        var symbol = first ?? new GenericSymbol(name, s);
        symbol.Forms.Add(new GenericForm(s, group, limits, type, span, [.. kinds.SelectMany(k => counts.Select(n => new Choice(k, n)))]));
        if (first is null) {
            generics.Add(name, symbol);
        } else if (symbol.Choices.GroupBy(k => k).FirstOrDefault(k => k.Count() > 1) is { } same) {
            symbol.Forms.RemoveAt(1);
            Error("T040", s.Declared!.Value.Span, new($"Floating-point overload of `{name}` repeats `{same.Key.Kind.Name}`") {
                Note = "Each type can have only one implementation.",
                Help = "List the fixed-point types in the first `where` clause, for example `where T in fixed64, unit64`.",
            }, Stand(s.Span, ""));
        }
    }

    /// <summary>Refuses a parameter of a <c>where</c> clause whose name means something else already.</summary>
    /// <param name="beside">The parameters of the clauses before this one.</param>
    bool Conflicts(Syntax clause, bool lanes, IReadOnlyList<string> beside) {
        var typed = ParameterOf(clause)!.Value;
        var named = clause.TextOf(typed);
        if (!Tokens.Language.Contains(named) && !declared.ContainsKey(named) && !beside.Contains(named)) {
            return false;
        }
        var free = (lanes ? new[] { "N", "M" } : ["T", "U", "V"]).FirstOrDefault(n => !declared.ContainsKey(n) && !beside.Contains(n)) ?? Fresh(lanes ? "N" : "T");
        Error("N002", typed.Span, new($"{(lanes ? "Lane" : "Type")} parameter `{named}` conflicts with an existing name") {
            Note = declared.TryGetValue(named, out var other) ? $"`{named}` already names {other.What}." : beside.Contains(named) ? $"A clause before this one names `{named}`." : $"`{named}` is a built-in language name.",
            Places = declared.TryGetValue(named, out var before) && before.Span.Length > 0 ? [(before.Span, "first declared here")] : [],
            Help = $"Rename the parameter, for example to `{free}`.",
        }, Stand(typed.Span, free));
        return true;
    }

    /// <summary>Returns the name that a <c>where</c> clause declares. Clauses after the first begin with a comma.</summary>
    static Token? ParameterOf(Syntax clause) => clause.Token(TokenKind.Name, clause.Token(TokenKind.Comma) is { } comma && comma.Start == clause.Span.Start ? 0 : 1);

    /// <summary>Parses the inclusive or exclusive bounds of a lane parameter.</summary>
    List<int>? Lanes(Syntax clause) {
        var open = clause.Token(TokenKind.Range);
        if (clause.Nodes is not [var from, var to] || InConstant(() => Bind(Reduced(from), Ty.I64)) is not { Type.IsUnknown: false } low || InConstant(() => Bind(Reduced(to), Ty.I64)) is not { Type.IsUnknown: false } high) {
            return null;
        }
        var (least, most) = (low.Range.Low, high.Range.High - (open is null ? 0 : 1));
        if (low is not Literal || high is not Literal || least < 1 || most > MostLanes || least > most) {
            Error("T040", new Span(from.Span.Start, to.Span.End), new($"Lane range must be a nonempty constant range within `1..={MostLanes}`") {
                Note = "A lane count of `1` represents a scalar value.",
                Help = $"Use a nonempty range within `1..={MostLanes}`, such as `2..={MostLanes}`.",
            }, Stand(new Span(from.Span.Start, to.Span.End), $"2..={MostLanes}"));
            return null;
        }
        return [.. Enumerable.Range((int)least, (int)(most - least) + 1)];
    }

    /// <summary>Returns the types that a <c>where</c> clause allows, reporting unknown ones.</summary>
    List<Kind> KindsIn(Syntax group, List<Syntax> parameters, string type, string span) {
        var kinds = new List<Kind>();
        if (group.Nodes is [var only] && Groups.TryGetValue(only.Text, out var all)) {
            // A range on a parameter involving the type variable excludes float32 from the group.
            var ranged = parameters.Any(n => Ranged(n, type, span));
            // There are no vectors of 256-bit integers, so a function that has vectors of the type is not for them.
            var vectors = module.Syntax.Nodes.Where(n => n.Span.Start <= group.Span.Start && group.Span.End <= n.Span.End).Any(n => Vectors(n, type, span));
            kinds.AddRange(all.Where(k => (!ranged || k != Kind.Float32) && !(vectors && k.IsWide)));
        } else {
            foreach (var n in group.Nodes) {
                var at = Array.FindIndex(Choosable, k => k.Name == n.Text);
                if (at < 0 || kinds.Contains(Choosable[at])) {
                    var near = Nearest.To(n.Text, group.Nodes.Count > 1 ? Choosable.Select(k => k.Name) : Groups.Keys.Concat(Choosable.Select(k => k.Name)));
                    Error("T040", n.Span, at >= 0 ? new($"Duplicate type `{n.Text}` in `where` clause") { Help = $"Remove the duplicate `{n.Text}`." }
                        : Groups.ContainsKey(n.Text) ? new($"Type group `{n.Text}` cannot be combined with other types in `where`") { Help = "Use a single group name or list individual numeric types." }
                        : new($"Unknown type or group `{n.Text}` in `where` clause") {
                            Help = near is null ? "Use `any`, `integer`, `unsigned`, `signed`, `fractional`, `number`, or a list of supported numeric types." : $"Did you mean `{near}`?",
                            Note = near is null ? $"Supported numeric types are {string.Join(", ", Choosable.Select(k => $"`{k.Name}`"))}." : null,
                        },
                        at >= 0 || near is null || Groups.ContainsKey(n.Text) ? Stand(group.Nodes.Count == 1 ? n.Span : group.Nodes[0] == n ? new Span(n.Span.Start, group.Nodes[1].Span.Start) : new Span(group.Nodes[group.Nodes.IndexOf(n) - 1].Span.End, n.Span.End), group.Nodes.Count == 1 ? "integer" : "")
                            : Stand(n.Span, near));
                } else {
                    kinds.Add(Choosable[at]);
                }
            }
        }
        return kinds;
    }

    /// <summary>Returns whether a type syntax node mentions <paramref name="type"/> or a vector of it.</summary>
    static bool Names(Syntax s, string type, string span) => type.Length > 0 && (s.Kind is SyntaxKind.NamedType or SyntaxKind.Name && s.Name() is { } n && LanesOf(n, type, span, 1) > 0 || s.Nodes.Any(n => Names(n, type, span)));
    /// <summary>Returns whether a type syntax node mentions the lane parameter, as <c>TxN</c>, <c>fixed64xN</c> or <c>unit(T)xN</c>.</summary>
    static bool Spans(Syntax s, string span) => s.Kind == SyntaxKind.NamedType && Enumerable.Range(0, 2).Any(i => s.Token(TokenKind.Name, i) is { } n && s.TextOf(n).EndsWith("x" + span, StringComparison.Ordinal))
        || s.Kind == SyntaxKind.Name && s.Text == span || s.Nodes.Any(n => Spans(n, span));
    /// <summary>Returns whether a type syntax node mentions a vector of <paramref name="type"/>.</summary>
    static bool Vectors(Syntax s, string type, string span) => type.Length > 0 && (s.Kind is SyntaxKind.NamedType or SyntaxKind.Name && s.Name() is { } n && LanesOf(n, type, span, 2) > 1 || s.Nodes.Any(n => Vectors(n, type, span)));
    static bool Ranged(Syntax s, string type, string span) => s.Kind == SyntaxKind.RangedType && Names(s.Nodes[0], type, span) || s.Nodes.Any(n => Ranged(n, type, span));
    /// <summary>Returns the lane count of <paramref name="type"/>, <c>{type}x2..4</c> or <c>{type}x{span}</c>, or 0 otherwise.</summary>
    static int LanesOf(string name, string type, string span, int lanes) => type.Length == 0 || !name.StartsWith(type, StringComparison.Ordinal) ? 0 : name.Length == type.Length ? 1
        : name[type.Length] != 'x' ? 0 : name[(type.Length + 1)..] is var tail && span.Length > 0 && tail == span ? lanes : tail is ['2' or '3' or '4'] ? tail[0] - '0' : 0;
    static Ty.Plain Lanes(Kind k, int lanes) => new(new PType(k, lanes));

    /// <summary>Replaces scalar reductions before checking the enclosing statement (for example, <c>sum((v, v))</c> still adds two lanes when <c>v</c> is a scalar).</summary>
    Syntax Reduced(Syntax s) => s.RewriteCalls(call => {
        if (call.Nodes is not [{ Kind: SyntaxKind.Name } name, ..] || !LaneWords.TryGetValue(name.Text, out var word)
            || CalleeOf(call) != word || ArgumentsOf(call) is not [{ Name: null, Value: var inner }]) return call;
        if (word == Called.Sum) return Number(inner) ? inner : call;
        return Ungroup(inner) is { Kind: SyntaxKind.Binary, Operator: { } op, Nodes: [var a, var b] }
            && CompareOf(op.Kind) is not null && Number(a) && Number(b) ? inner : call;

        // Arithmetic and conversions preserve width. Their bounds depend on the enclosing expression,
        // so use the operands alone to find the width. Resolve other calls and selections by their result type.
        bool Number(Syntax value) {
            if (value.Kind == SyntaxKind.Number) return true;
            if (value.Kind == SyntaxKind.Name && Find(value.Text) is { } local) return local.Type.Scalar is { IsNumeric: true };
            if (value.Kind == SyntaxKind.Group) return value.Nodes is [var part] && Number(part);
            if (value is { Kind: SyntaxKind.Binary, Operator: { } op } && ArithOf(op.Kind) is not null) return value.Nodes.All(Number);
            if (Alike(value) is { } parts) return parts.All(Number);
            if (value.Kind == SyntaxKind.Invoke && ConversionOf(value) is not null && ArgumentsOf(value) is [{ Value: var arg }] && Number(arg)) return true;
            var probe = Quiet();
            var scalar = false;
            probe.ambiguous = (at, results) => {
                if (at == value) scalar = results.All(t => t.Scalar is { IsNumeric: true });
            };
            return probe.Bind(value, null).Type.Scalar is { IsNumeric: true } || scalar;
        }
    });

    /// <summary>Resolves the active type parameter, a vector of it, or a vector with the active number of lanes to its concrete type, or null if unrelated.</summary>
    Ty? ChosenBy(string name) {
        if (chosen is not { } c) {
            return null;
        }
        if (LanesOf(name, c.Name, c.Span, c.Lanes) is > 0 and var lanes) {
            if (lanes > 1 && c.Kind.IsWide) return null;
            return Lanes(c.Kind, lanes);
        }
        return c.Span.Length > 0 && name.EndsWith("x" + c.Span, StringComparison.Ordinal) && Plains.GetValueOrDefault(name[..^(c.Span.Length + 1)]) is Ty.Plain { Limits: null, Type: { IsVector: false, IsNumeric: true } t } ? Lanes(t.Kind, c.Lanes) : null;
    }

    /// <summary>Resolves <c>unsigned(T)</c>, <c>signed(T)</c>, <c>wide(T)</c>, or <c>unit(T)</c> to a concrete type.</summary>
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
            Error("T040", span, new($"`{what}({of})` is not defined for `{of}`") {
                Note = what switch {
                    "unit" => "`unit` supports `fixed64`, `unit64`, and `float32`.",
                    "wide" => "`wide` supports scalar integer types of 8 to 128 bits without a declared range.",
                    _ => $"`{what}` supports scalar integer types without a declared range.",
                },
                Help = "Pass a supported numeric type to the type operator.",
            }, Stand(span, of.ToString()!));
            return Ty.Unknown;
        }
        if (lanes.Length == 0) {
            return new Ty.Plain(PType.Of(found));
        }
        if (LanesOf("T" + lanes, "T", chosen?.Span ?? "", chosen?.Lanes ?? 0) is > 0 and var count && !(count > 1 && found.IsWide)) {
            return Lanes(found, count);
        }
        Error("T040", span, new($"Invalid lane suffix `{lanes}`") { Help = "Use `x2`, `x3` or `x4`, or `xN` with `N` from a `where` clause." }, Stand(span, $"{what}({of})"));
        return Ty.Unknown;
    }

    /// <summary>Returns the target numeric type name if <paramref name="call"/> is a conversion such as <c>u8(x)</c>, <c>T(x)</c>, or <c>wide(T)(x)</c>.</summary>
    string? ConversionOf(Syntax call) {
        var callee = call.Nodes[0];
        if (callee.Kind == SyntaxKind.Name) {
            return Conversions.Contains(callee.Text) ? callee.Text : ChosenBy(callee.Text) is Ty.Plain { Type: { IsVector: false } number } ? number.Kind.Name : null;
        }
        return callee.Kind == SyntaxKind.Invoke && BesideIn(callee) is Ty.Plain { Type: { IsVector: false } t } ? t.Kind.Name : null;
    }

    /// <summary>Evaluates a derived type operator such as <c>wide(T)</c> in expression position, or returns null.</summary>
    Ty? BesideIn(Syntax s) => s is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name } what, ..] } && Beside.Contains(what.Text) && ArgumentsOf(s) is [{ Name: null, Value: var of }] && NumberNamed(of) is { } t
        ? StandingBeside(what.Text, t, "", s.Span) : null;

    /// <summary>Resolves a numeric type name (<c>u32</c>, <c>T</c>, or <c>wide(T)</c>) in expression position.</summary>
    Ty.Plain? NumberNamed(Syntax s) => (s.Kind == SyntaxKind.Name ? Plains.GetValueOrDefault(s.Text) ?? ChosenBy(s.Text) : BesideIn(s)) as Ty.Plain;

    // ---- Checking

    /// <summary>
    /// Checks a generic function once for every kind in its <c>where</c> group, merging diagnostics with the same code and start offset.
    /// </summary>
    /// <remarks>
    /// Runs during constant evaluation or before regular function bodies are checked, while state fields are out of scope.
    /// </remarks>
    void Checked(GenericSymbol g) {
        if (g.Heads is not null) {
            return;
        }
        g.Heads = [];
        Choices(g, () => Judge(g));
        g.Judged = true;
    }

    void Judge(GenericSymbol g) {
        var forms = new List<(GenericForm Form, List<(Choice Choice, Checker By, FunctionSymbol Version)> All)>();
        foreach (var form in g.Forms) {
            var all = new List<(Choice Choice, Checker By, FunctionSymbol Version)>();
            foreach (var k in form.Choices) {
                var by = Apart(new Diagnostics());
                foreach (var (word, clause) in new[] { (form.Type, form.Group), (form.Span, form.Limits) }) {
                    if (clause is { } at) {
                        by.declared.TryAdd(word, (word == form.Type ? "the type that a call chooses" : "the number of lanes that a call chooses", ParameterOf(at)!.Value.Span));
                    }
                }
                var f = by.Version(g, k);
                all.Add((k, by, f));
                if (f.Parameters.All(p => !p.Type.IsUnknown) && !f.Result.IsUnknown && (f.Result as Ty.Maybe)?.Of.IsUnknown != true) {
                    g.Heads![k] = ([.. f.Parameters.Select(p => p.Type)], f.Result);
                }
            }
            forms.Add((form, all));
        }
        g.Fit = [.. g.Heads!.Keys];
        var (problems, fits) = (new List<Diagnostic>(), new HashSet<Choice>());
        foreach (var (form, all) in forms) {
            problems.AddRange(Together(form.Syntax, form, all, f => {
                if (g.Heads!.ContainsKey(f.Choice)) {
                    f.By.Function(f.Version);
                }
            }, out var fit));
            fits.UnionWith(fit);
        }
        if (g.Forms is [var one, var two] && !Labels(one.Syntax).SequenceEqual(Labels(two.Syntax))) {
            problems.Add(new Diagnostic("T033", source, two.Syntax.Declared!.Value.Span, new($"Floating-point overload `{g.Name}` must share parameter names with the first declaration") {
                Note = $"Expected parameters {string.Join(", ", Labels(one.Syntax).Select(p => $"`{p}`"))}.",
                Places = [(one.Syntax.Declared!.Value.Span, "first declaration here")],
                Help = "Match the parameter names and order of the first declaration.",
            }, [Stand(two.Syntax.Span, "")]));
        }
        g.Problems = problems;
        g.Fit.IntersectWith(fits);
        g.Sample = forms[0].All.Select(a => a.Version).FirstOrDefault(f => f.Walked is not null);
        // Reject pairs that collapse to the same signature (for example, unsigned(T) for i32 and u32).
        var twins = g.Heads.GroupBy(h => g.Heads.First(o => Takes(o.Value.Result, h.Value.Result) && o.Value.Parameters.Zip(h.Value.Parameters).All(p => Takes(p.First, p.Second))).Key, h => h.Key).ToList();
        if (g.Problems.Count == 0 && twins.FirstOrDefault(t => t.Count() > 1) is { } same) {
            var at = g.Forms[0].Clause;
            g.Problems = [new Diagnostic("T040", source, at, new($"`{g.Name}` has indistinguishable signatures for {string.Join(" and ", same.Select(k => $"`{k.TypeName}`"))}") {
                Note = "Calls cannot distinguish between these type arguments.",
                Help = "Differentiate the signatures or remove one of the choices.",
            }, [g.Forms[0].Group is { } types && g.Span.Length == 0 ? Stand(new Span(types.Nodes[0].Span.Start, types.Nodes[^1].Span.End), Grouped([.. twins.Select(t => t.Key.Kind)])) : Stand(at, "")])];
        }
    }

    /// <summary>Returns the parameter names of a function as written.</summary>
    static string[] Labels(Syntax function) => [.. function.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Where(p => p.Nodes.Count > 0).Select(p => p.Name()!) ?? []];

    /// <summary>Creates a checker sharing this module's declarations with a fresh flow and no enclosing locals.</summary>
    Checker Apart(Diagnostics to) {
        var apart = Quiet(to);
        (apart.where, apart.flow, apart.wrapping, apart.tried, apart.chosen, apart.leftOpen, apart.ahead, apart.failing) = (Where.Constant, new Flow(), false, false, null, [], null, null);
        (apart.pieces, apart.meanings, apart.recorder) = (pieces, meanings, null);
        foreach (var name in locals.Keys) {
            apart.locals.Remove(name);
            apart.declared.Remove(name);
        }
        return apart;
    }

    /// <summary>Runs <paramref name="read"/> across all candidate checkers and merges diagnostics reported within <paramref name="item"/>.</summary>
    List<Diagnostic> Together(Syntax item, GenericForm form, List<(Choice Choice, Checker By, FunctionSymbol Version)> all, Action<(Choice Choice, Checker By, FunctionSymbol Version)> read, out List<Choice> fit) {
        var found = new List<(Choice Choice, Diagnostic Of)>();
        foreach (var one in all) {
            read(one);
            one.By.Recursion();
            foreach (var (at, note) in one.By.notes) {
                notes.TryAdd(at, note);
            }
            // Diagnostics outside this item are reported at their own declarations.
            found.AddRange(one.By.diagnostics.All.Where(d => d.Source == source && item.Span.Start <= d.Span.Start && d.Span.End <= item.Span.End).Select(d => (one.Choice, d)));
        }
        var choices = all.Select(a => a.Choice).ToList();
        // An `else` is unreachable only if every version rules out the failure.
        static bool Idle(Diagnostic d) => d.Code == "T032" && d.Message.Problem.Contains("branch to `else`", StringComparison.Ordinal);
        found.RemoveAll(f => Idle(f.Of) && found.Where(g => Idle(g.Of) && g.Of.Span.Start == f.Of.Span.Start).Select(g => g.Choice).Distinct().Count() < choices.Count);
        fit = [.. choices.Where(k => found.All(f => f.Choice != k))];
        // Offer narrower type lists only when lane counts do not affect validity.
        var left = fit;
        var kinds = left.Select(k => k.Kind).Distinct().ToList();
        var narrows = form.Group is not null && left.Count > 0 && left.Count == choices.Count(k => kinds.Contains(k.Kind));
        return [.. found.GroupBy(f => (f.Of.Code, f.Of.Span.Start)).Select(same => {
            var failing = same.Select(f => f.Choice).Distinct().ToList();
            var first = same.First().Of;
            var message = failing.Count == choices.Count && same.All(f => f.Of.Problem == first.Problem) ? first.Message : first.Message with { For = Which(form, failing, choices) };
            // Keep a common edit in terms of T and N if it preserves meaning or no choice succeeded.
            // Otherwise offer the successful kinds as a placeholder, or fall back to the first edit.
            string Open(string text, Choice k) {
                if (k.Lanes > 1) {
                    text = text.Replace($"{k.Kind.Name}x{k.Lanes}", $"{(form.Type.Length > 0 ? form.Type : k.Kind.Name)}x{form.Span}", StringComparison.Ordinal);
                }
                return form.Type.Length > 0 ? Renamed(text, k.Kind.Name, form.Type) : text;
            }
            var written = same.Select(f => f.Of.Fix.Select(e => e with { Text = Open(e.Text, f.Choice) }).ToList()).ToList();
            IReadOnlyList<Edit> fix = written.All(w => w.SequenceEqual(written[0])) && (left.Count == 0 || first.Trust == Trust.Fix) ? written[0]
                : narrows ? [Stand(new Span(form.Group!.Value.Nodes[0].Span.Start, form.Group.Value.Nodes[^1].Span.End), Grouped(kinds))] : first.Fix;
            return first with { Message = message, Fix = fix };
        }).OrderBy(d => d.Span.Start)];
    }

    /// <summary>Returns the parameter name and failing values to report, naming only the parameter that varies.</summary>
    static (string, IReadOnlyList<string>, bool) Which(GenericForm form, List<Choice> some, List<Choice> all) {
        var (kinds, lanes) = (some.Select(k => k.Kind).Distinct().ToList(), some.Select(k => k.Lanes).Distinct().ToList());
        var whole = some.Count == all.Count;
        return form.Type.Length > 0 && (form.Span.Length == 0 || some.Count == all.Count(k => kinds.Contains(k.Kind))) ? (form.Type, [.. kinds.Select(k => k.Name)], whole)
            : form.Type.Length == 0 || some.Count == all.Count(k => lanes.Contains(k.Lanes)) ? (form.Span, [.. lanes.Select(n => $"{n}")], whole)
            : ($"{form.Type}x{form.Span}", [.. some.Select(k => k.TypeName)], whole);
    }

    /// <summary>Replaces standalone occurrences of <paramref name="word"/> (retaining any vector suffix) with <paramref name="with"/>.</summary>
    static string Renamed(string text, string word, string with) {
        for (var at = 0; (at = text.IndexOf(word, at, StringComparison.Ordinal)) >= 0;) {
            var end = at + word.Length;
            static bool Letter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
            // Vector names such as u32x4 begin with their element type name.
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

    // ---- Specializations and calls

    /// <summary>Returns the specialization for <paramref name="k"/> with its header parsed, queuing its body to be checked later.</summary>
    FunctionSymbol Version(GenericSymbol g, Choice k) {
        Did(new KeptBody.Deed.Versioned(g.Name, k));
        if (functions.TryGetValue(g.NameOf(k), out var made)) {
            return made;
        }
        var f = new FunctionSymbol(g.NameOf(k), g.FormOf(k).Syntax) { Of = g, Chosen = g.FormOf(k).Of(k) };
        var saved = (chosen, wrapping, counting);
        (chosen, wrapping, counting) = (f.Chosen, false, null);
        Header(f);
        (chosen, wrapping, counting) = saved;
        awaiting.Enqueue(f);
        return f;
    }

    /// <summary>Checks the bodies of all queued generic specializations, including any triggered transitively.</summary>
    void Versions() {
        while (awaiting.TryDequeue(out var f)) {
            Function(f);
        }
    }

    Expr GenericCall(Syntax s, GenericSymbol g, Ty? want) {
        Checked(g);
        Noted(s.Leads ? NamedIn(s).Span : s.Nodes[0].Span, "", g.Name, null, Uses.Calls);
        if (g.Heads!.Count == 0) {
            return UnknownValue;
        }
        string[]? names = g.Syntax.Positional ? null : Labels(g.Syntax);
        var first = g.Heads.First().Value.Parameters;
        if (!Counted(s, g.Name, first.Length, first, names: names) || !ByName(s, g.Name, names)) {
            return UnknownValue;
        }
        return Found(s, g.Name, (g.Type, g.Span), g.Heads, want) is { } k && g.Fit.Contains(k) ? FunctionCall(s, Version(g, k), want) : UnknownValue;
    }

    /// <summary>
    /// Returns whether <paramref name="s"/> is a generic call (possibly combined with untyped literals) whose type
    /// parameter awaits context to resolve, such as <c>low_mask(count = 5)</c>.
    /// </summary>
    bool Open(Syntax s) {
        bool Within(IEnumerable<Syntax> parts) => parts.ToList() is var all && all.Any(Open) && all.All(p => Flexible(p) || Open(p));
        bool Asks(IEnumerable<(Choice Choice, Ty[] Parameters, Ty Result)> all, int skip) {
            // Constants may have type `float32`, specified by their declared type.
            var heads = all.Where(h => where == Where.Constant || Stands(h.Choice)).Select(h => (h.Parameters, h.Result)).ToList();
            bool Differs(Func<(Ty[] Parameters, Ty Result), Ty> of) => heads.Any(h => !Takes(of(h), of(heads[0])));
            var args = ArgumentsOf(s);
            return heads.Count > 1 && args.Count == heads[0].Parameters.Length - skip && Differs(h => h.Result)
                && args.Select((a, i) => (a.Value, At: i + skip)).All(a => Flexible(a.Value) || !Differs(h => h.Parameters[a.At]) || Open(a.Value))
                // Bare literals have known lane counts, so only the element type can remain ambiguous.
                && heads.Select(h => h.Result.Pir?.Element).Distinct().Count() > 1;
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
                    return Asks(own.Heads!.Select(h => (h.Key, h.Value.Parameters, h.Value.Result)), 0);
                }
                return callee.Kind == SyntaxKind.Select && callee.Nodes is [{ Kind: SyntaxKind.Name } from] && callee.Token(TokenKind.Name) is { } member && IsImport(from.Text)
                    ? doors.To(from.Text)?.Generic(callee.TextOf(member)) is { } several && Asks(several.Versions.Select(v => (v.Choice, v.As.Parameters.ToArray(), v.As.Result)), 0)
                    : LedBy(s) is { Forms: { Count: > 1 } forms } && Asks(forms, 1);
            default: return false;
        }
    }

    /// <summary>Returns whether values of <paramref name="k"/> can occur here: no <c>float32</c> in simulation code.</summary>
    bool Stands(Choice k) => where switch {
        Where.Shader => true,
        Where.Function when !(showing || tried) => true,
        Where.Function or Where.Constant or Where.Tick or Where.Migrate => k.Kind != Kind.Float32,
    };

    // A call can have a known width while its element type still depends on the enclosing expression.
    Action<Syntax, IEnumerable<Ty>>? ambiguous;

    /// <summary>
    /// Infers the concrete type argument matching typed arguments and expected return type; returns null after
    /// reporting an error if none or multiple match.
    /// </summary>
    Choice? Found(Syntax s, string name, (string Type, string Span) of, IReadOnlyDictionary<Choice, (Ty[] Parameters, Ty Result)> heads, Ty? want) {
        var args = InOrder(s);
        var left = heads.Keys.ToList();
        bool Tells(int i) => heads.Values.Any(h => !Takes(h.Parameters[i], heads[left[0]].Parameters[i]));
        (Syntax At, Ty Type, int Index)? wrong = null;
        var unsaid = new List<Syntax>();
        var typed = false;
        if (Unequal(s, args, of.Span, heads)) {
            return null;
        }
        void Hear(int i) {
            var outer = choosing;
            choosing = true;
            var given = Unwrapped(() => Own(args[i].Value));
            choosing = outer;
            if (i == 0 && s.Leads && given is Ty.Record held && heads[left[0]].Parameters[0] is Ty.Ref) given = new Ty.Ref(held);
            if (given is not { IsUnknown: false }) {
                unsaid.Add(args[i].Value);
                return;
            }
            typed = true;
            if (left.Where(k => Takes(heads[k].Parameters[i], given)).ToList() is { Count: > 0 } fit) {
                left = fit;
            } else if (given is Ty.Plain { IsWhole: true, Type.IsVector: false } && heads.Values.Select(h => h.Parameters[i].Pir?.Kind).Distinct().Count() == 1
                && left.Where(k => TakesWhole(heads[k].Parameters[i])).ToList() is { Count: > 0 } single) {
                // A parameter of one type, of which only the lanes are open, is a typed place: a single number says that it is one lane.
                left = single;
            } else {
                wrong ??= (args[i].Value, given, i);
            }
        }
        // Bare numeric literals distinguish lane counts regardless of their eventual element type.
        for (var i = 0; i < args.Count; i++) {
            if (Flexible(args[i].Value) && heads.Values.Select(h => LanesIn(h.Parameters[i])).Distinct().Count() > 1 && left.Where(k => LanesIn(heads[k].Parameters[i]) == LanesOf(args[i].Value)).ToList() is { Count: > 0 } as_many) {
                left = as_many;
            }
        }
        var telling = Enumerable.Range(0, args.Count).Where(i => !Flexible(args[i].Value) && Tells(i)).ToLookup(i => Open(args[i].Value));
        foreach (var i in telling[false]) {
            Hear(i);
        }
        // If the result is still ambiguous, try the expected type and then its lane type.
        foreach (var to in want is { IsUnknown: false } ? new[] { want, ElementOf(want) } : []) {
            if (left.Count > 1 && left.Where(k => Takes(to, heads[k].Result)).ToList() is { Count: > 0 } wanted) {
                left = wanted;
            }
        }
        // A call that still awaits context is checked after arguments with concrete types.
        foreach (var i in left.Count > 1 ? telling[true] : []) {
            Hear(i);
        }
        // No integer takes a bare decimal.
        var decimals = Enumerable.Range(0, args.Count).Where(i => Flexible(args[i].Value) && BareNumbers(args[i].Value).Any(n => Numbers(n) == Bare.Fraction)).ToList();
        if (left.Count > 1 && left.Where(k => !decimals.Any(i => heads[k].Parameters[i].Pir is { IsInt: true })).ToList() is { Count: > 0 } divided) {
            left = divided;
        }
        if (left.Count > 1 && left.Where(Stands).ToList() is { Count: > 0 } standing) {
            left = standing;
        }
        // Without typed arguments, bare decimals default to `fixed64` over `unit64`. In a plain function where `float32` is
        // allowed, they choose a fixed-point type only when the expected type is known and the result is independent of the choice.
        var expects = want is { IsUnknown: false };
        var silent = !typed && unsaid.Count == 0 && (!expects || left.All(k => Takes(heads[k].Result, heads[left[0]].Result)));
        if (silent && left.Count > 1 && left.All(k => Fractions.Contains(k.Kind) && k.Lanes == left[0].Lanes) && (expects || !Stands(new Choice(Kind.Float32)))) {
            return left.FirstOrDefault(k => k.Kind == Kind.Fixed64, left.First(k => k.Kind != Kind.Float32));
        }
        if (left.Count == 1) {
            // The types of the arguments choose the version, and those that say its type must agree: none goes in by its range alone.
            if (wrong is ({ } at, Ty.Plain { IsWhole: true } said, var i) && heads[left[0]].Parameters[i] is Ty.Plain { IsWhole: true } to) {
                Message message = $"Expected `{to.Bare}` as chosen by the other arguments of `{name}`, but {Quoted(at.Text, "this argument")} has type `{said.Bare}`";
                var cure = Cured(at.Span, said, to, ref message);
                Error("T001", at.Span, message, cure);
                return null;
            }
            return left[0];  // Other argument mismatches are reported by the normal call check.
        }
        ambiguous?.Invoke(s, left.Select(k => heads[k].Result));
        var several = left.Select(k => k.Kind).Distinct().Count() > 1;
        var open = several ? of.Type : of.Span;
        if (wrong is { } bad) {
            Error("T041", bad.At.Span, new($"Argument of type `{bad.Type}` fits no remaining choice of `{open}` in `{name}`") {
                Note = of.Type.Length > 0 ? $"The type parameter has the constraint `where {of.Type} in {Grouped([.. heads.Keys.Select(k => k.Kind).Distinct()])}`." : null,
                Help = $"Convert the argument to a type matching `{name}`, or check the other arguments.",
            },
                bad.Type.Scalar is { IsInt: true } && heads.Keys.Any(k => k.Kind == Kind.Fixed64) ? Stand(bad.At.Span, $"fixed64({bad.At.Text})") : Stand(bad.At.Span, "0"));
            return null;
        }
        var told = diagnostics.All.Count;
        foreach (var at in unsaid) {
            Unwrapped(() => Bind(at, null));
        }
        if (diagnostics.All.Count > told) {
            return null;
        }
        // A literal in a parameter typed directly as `T` can take a suffix to disambiguate. Prefer `u8` for a character literal if all arguments fit.
        var bare = !several ? [] : args.Where((a, i) => Flexible(a.Value) && heads.All(h => h.Value.Parameters[i] is Ty.Plain p && p.Type.Kind == h.Key.Kind)).SelectMany(a => BareNumbers(a.Value)).ToList();
        Kind[] preferred = [Kind.U32, Kind.I32, Kind.U64, Kind.I64, Kind.Fixed64];
        if (bare is [{ Letter: not null }, ..]) preferred = [Kind.U8, .. preferred];
        // Prefer a common type that accepts the literals. The last candidate is a fallback even if none fit.
        var usual = preferred.SelectMany(k => left.Where(c => c.Kind == k)).Concat(left).First(k =>
            args.Select((a, i) => (a.Value, Type: heads[k].Parameters[i])).All(x => !Flexible(x.Value) || Quiet() is var q && q.Coerce(q.Bind(x.Value, x.Type), x.Type, default) is { Type.IsUnknown: false } && !q.diagnostics.Any || k == left[^1]));
        var missed = want is { IsUnknown: false } && left.All(k => !Takes(want, heads[k].Result));
        var candidates = several ? $"Candidate types are {string.Join(", ", left.Select(k => k.Kind).Distinct().Select(k => $"`{k.Name}`"))}." : $"`{of.Span}` can be {string.Join(", ", left.Select(k => $"`{k.Lanes}`"))}.";
        Error("T041", s.Span, missed ? new($"No remaining choice of `{open}` makes `{name}` return `{want}`") {
                Note = candidates,
                Help = $"Convert the result to `{want}`, or pass arguments matching a version that returns `{want}`.",
            }
            : new($"Cannot infer `{open}` in call to `{name}`") {
                Note = candidates,
                Help = bare.Count > 0 ? bare[0].TakesSuffix ? "Add a type suffix to a literal argument." : $"Give the argument a type here, for example `{usual.Kind.Name}({bare[0].Text})`." : "Specify the result type if it depends on the parameter, or type an argument that does.",
            },
            bare.Count > 0 ? WithType(bare[0], usual.Kind.Name) : several && heads[usual].Result.Scalar is { } scalar ? Stand(s.Span, $"{scalar}({s.Text})") : Stand(s.Span, Zero(heads[usual].Result)));
        return null;
    }

    static int LanesIn(Ty t) => t is Ty.Maybe m ? LanesIn(m.Of) : t.Pir?.Lanes ?? 0;

    /// <summary>Reports arguments whose numbers of lanes differ, or fit no version, naming them.</summary>
    bool Unequal(Syntax s, List<Argument> args, string span, IReadOnlyDictionary<Choice, (Ty[] Parameters, Ty Result)> heads) {
        if (span.Length == 0) {
            return false;
        }
        (Syntax At, string Name, int Lanes)? first = null;
        var counts = heads.Keys.Select(k => k.Lanes).Distinct().Order().ToList();
        // A fixed width needs no inference. The ordinary argument check reports any type mismatch.
        if (counts.Count < 2) return false;
        for (var i = 0; i < args.Count; i++) {
            // Only parameters whose lanes are exactly `N`.
            if (!heads.All(h => h.Value.Parameters[i].Pir is { IsNumeric: true } p && p.Lanes == h.Key.Lanes)) {
                continue;
            }
            var actual = Flexible(args[i].Value) ? heads.Values.First().Parameters[i].Pir! with { Lanes = LanesOf(args[i].Value) } : Unwrapped(() => Own(args[i].Value))?.Pir;
            if (actual is not { IsNumeric: true, Lanes: > 0 and var lanes }) {
                continue;
            }
            string Example(int count) => Zero(heads.First(h => h.Key.Lanes == count).Value.Parameters[i]);
            var label = args[i].Name is { } n ? $"`{n}`" : "this argument";
            if (first is { } one && one.Lanes != lanes) {
                var each = actual.IsVector ? null : Unwrapped(() => Own(one.At)) is { IsUnknown: false, Pir: { IsVector: true } vector } ? $"`{vector}({args[i].Value.Text})`, or " : "";
                Error("T041", args[i].Value.Span, new($"{(one.Name[0] == '`' ? one.Name : "First argument")} has {Many(Range.Exactly(one.Lanes), "lane")}, but {label} has {lanes}") {
                    Help = each is null ? $"Pass vectors with the same lane count for `{span}`." : $"To broadcast the scalar across all {one.Lanes} lanes, write {each}`({string.Join(", ", Enumerable.Repeat(args[i].Value.Text, one.Lanes))})`.",
                    Note = $"Both take `{span}` lanes.",
                    Places = [(one.At.Span, $"{Many(Range.Exactly(one.Lanes), "lane")} here")],
                }, Stand(args[i].Value.Span, Example(one.Lanes)));
                return true;
            }
            if (!counts.Contains(lanes)) {
                Error("T041", args[i].Value.Span, new($"{(label[0] == '`' ? label : "This argument")} has {Many(Range.Exactly(lanes), "lane")}, but `{span}` lies in `{counts[0]}..={counts[^1]}`") {
                        Help = $"Pass a value with `{counts[0]}..={counts[^1]}` lanes.",
                    },
                    Stand(args[i].Value.Span, Example(counts[0])));
                return true;
            }
            first ??= (args[i].Value, label, lanes);
        }
        return false;
    }

    /// <summary>Matches types for generic inference, ignoring numeric ranges and view length and writability.</summary>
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
