using Puck.Formats;

namespace Puck.Compiler;

// Types left open (spec/lang.md §4): `where T in any` on a function or a struct. The declaration is checked once, with a type that says
// nothing of itself (`Ty.Open`), so an author never meets a mistake inside code of somebody else. A struct is closed here, where a type is
// given: `Queue(Card)` is a struct as any other. A function is closed after linking (`Pir.Versions`), since only PIR reaches other modules.
public sealed partial class Checker {
    /// <summary>The group of all types.</summary>
    internal const string Anything = "any";

    /// <summary>The name of the type that the declaration being checked leaves open, and what it stands for there.</summary>
    (string Name, Ty Is)? leftOpen;

    /// <summary>The group of all types of which all-zero bytes are a value. A function can make room of such a type (<c>room</c>).</summary>
    internal const string OfZeros = "zeroed";

    static bool IsAny(Syntax clause) => clause.Nodes is [{ Text: Anything or OfZeros }] && clause.Token(TokenKind.Range) is null && clause.Token(TokenKind.Inclusive) is null && ParameterOf(clause) is not null;

    /// <summary>Returns the name of the type that a function or struct leaves open, or null.</summary>
    internal static string? AnyOf(Syntax declaration) => declaration.All(SyntaxKind.Where).Where(IsAny).Select(c => c.TextOf(ParameterOf(c)!.Value)).FirstOrDefault();

    /// <summary>The type that a function or struct leaves open as <paramref name="any"/>, with what its clause says of it.</summary>
    internal static Ty.Open OpenOf(Syntax declaration, string any) => new(any) { Zeroed = declaration.All(SyntaxKind.Where).Where(IsAny).Any(c => c.Nodes[0].Text == OfZeros) };

    // ---- Declarations

    /// <summary>Declares a function with a type left open.</summary>
    void OpenFunction(Syntax s, string name, string any) {
        var clause = s.All(SyntaxKind.Where).First(IsAny);
        if (!Alone(s, name) || Conflicts(clause, lanes: false)) {
            return;
        }
        if (s.Exported && module.Raw) {
            Error("T040", s.Operator!.Value.Span, new($"A `raw` module cannot export `{name}`, which leaves a type open") {
                Note = "Versions of its body are made in callers, while a `raw` module keeps its code private.",
                Help = "Remove `export` or move the function to a non-`raw` module.",
            }, Stand(new Span(s.Span.Start, s.Token(TokenKind.Name, 1)!.Value.Start), ""));
        }
        var parameters = s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Where(p => p.Nodes.Count > 0).Select(p => p.Nodes[^1]).ToList() ?? [];
        if (!parameters.Any(n => n.Kind != SyntaxKind.BehaviourType && Mentions(n, any))) {
            Error("T040", clause.Span, new($"No parameter of `{name}` says what `{any}` is") {
                Note = $"A call finds the type from the values, views and structs that it passes{(parameters.Any(n => Mentions(n, any)) ? ", and not from a block" : "")}.",
                Help = $"Use `{any}` in the type of a parameter, or remove the `where` clause.",
            }, Stand(clause.Span, ""));
            return;
        }
        var f = new FunctionSymbol(name, s) { Exported = s.Exported, Any = any };
        Header(f);
        if (f.Asker is not null) {
            Error("T040", clause.Span, new($"`{name}` cannot be asked by other worlds and leave a type open") {
                Note = "What another world asks is stored, so its types are fixed.",
                Help = "Write the types out.",
            }, Stand(clause.Span, ""));
        }
    }

    /// <summary>Refuses a second clause beside <c>where T in any</c>.</summary>
    bool Alone(Syntax s, string name) {
        var clauses = s.All(SyntaxKind.Where).ToList();
        if (clauses.Count < 2) {
            return true;
        }
        var first = clauses.First(IsAny).Span;
        var other = clauses.First(c => c.Span != first);
        Error("T040", other.Span, new($"`{name}` cannot have another type or a number of lanes beside one in `{Anything}`") {
            Note = $"A body is checked once for a type in `{Anything}`, and once for each choice of any other clause.",
            Help = "Remove one of the clauses.",
        }, Stand(other.Span, ""));
        return false;
    }

    static bool Mentions(Syntax type, string name) => type.Kind is SyntaxKind.NamedType or SyntaxKind.Name && NameOf(type, 0) == name && type.Token(TokenKind.Dot) is null || type.Nodes.Any(n => Mentions(n, name));

    /// <summary>Checks the declaration of a struct with a type left open, once.</summary>
    Ty OpenStruct(string name, Syntax s, string any) {
        // The name of a declaration has no parenthesis, so the key is no struct's.
        var key = $"{name}(";
        if (types.TryGetValue(key, out var made)) {
            return made;
        }
        var clause = s.All(SyntaxKind.Where).First(IsAny);
        if (!Alone(s, name) || Conflicts(clause, lanes: false)) {
            return types[key] = Ty.Unknown;
        }
        if (!making.Add(key)) {
            Error("N006", s.Declared!.Value.Span, new($"Type `{name}` depends on its own definition") {
                Note = "A struct containing itself by value has no finite size.",
                Help = "Store an index instead of a recursive value.",
            }, Stand(s.Declared!.Value.Span, name));
            return Ty.Unknown;
        }
        var saved = leftOpen;
        leftOpen = (any, OpenOf(s, any));
        var record = Struct(s, name);
        leftOpen = saved;
        making.Remove(key);
        if (!record.IsBroken && !record.Members.Any(m => m.Type.IsOpen)) {
            Error("T040", clause.Span, new($"Type parameter `{any}` is unused in struct `{name}`") {
                Help = $"Give a member the type `{any}`, or remove the `where` clause.",
            }, Stand(clause.Span, ""));
        }
        return types[key] = record.IsBroken ? Ty.Unknown : record with { Of = OpenOf(s, any) };
    }

    // ---- Types given

    /// <summary>The struct with a type left open that <paramref name="s"/> names here or in another module, or null.</summary>
    (Ty Struct, string Name, Span At)? OpenNamed(Syntax s) {
        if (s.Kind is not (SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.NamedType) || s.Token(TokenKind.Name) is not { } n || s.Kind == SyntaxKind.Select && s.Nodes is not [{ Kind: SyntaxKind.Name }]) {
            return null;
        }
        var from = s.Kind == SyntaxKind.Select ? s.Nodes[0].Text : s.Token(TokenKind.Dot) is null ? null : s.TextOf(n);
        if (from is null) {
            return module.Declarations.TryGetValue(s.TextOf(n), out var own) && AnyOf(own) is { } any ? (OpenStruct(s.TextOf(n), own, any), s.TextOf(n), n.Span) : null;
        }
        return IsImport(from) && s.Token(TokenKind.Name, s.Kind == SyntaxKind.Select ? 0 : 1) is { } member && doors.To(from)?.Type(s.TextOf(member)) is Ty.Record { Of: Ty.Open } open ? (open, $"{from}.{open.Name}", member.Span) : null;
    }

    /// <summary>Resolves <c>Queue(Card)</c> or <c>Queues.Queue(Card)</c>, as a type or in an expression, or returns null if it names no struct with a type left open.</summary>
    Ty? GivenStruct(Syntax s) {
        var of = s.Kind == SyntaxKind.Invoke ? s.Nodes[0] : s;
        var type = s.Kind != SyntaxKind.Invoke ? s.Nodes is [var inner] ? inner : null : ArgumentsOf(s) is [{ Name: null, Value: var one }] ? one : (Syntax?)null;
        if (type is not { } said || OpenNamed(of) is not var (open, name, at)) {
            return null;
        }
        var with = TypeSaid(said);
        if (open is not Ty.Record r || with.IsUnknown) {
            return Ty.Unknown;
        }
        Noted(at, r, null, Uses.Types);
        return Closing(r, name, with, said.Span);
    }

    /// <summary>Resolves a type written where an expression could stand: <c>Card</c>, <c>Decks.Card</c>, <c>u32</c> or <c>Pair(Card)</c>.</summary>
    Ty TypeSaid(Syntax s) {
        if (s.Kind == SyntaxKind.Name && Plains.TryGetValue(s.Text, out var plain)) {
            return plain;
        }
        if (s is { Kind: SyntaxKind.Select, Nodes: [var home] } && s.Token(TokenKind.Name) is { } id && s.TextOf(id) == MemberName && NamesOf(home.Text, home.Span.Start) is { } names) {
            return names;
        }
        if ((s.Kind == SyntaxKind.Invoke ? GivenStruct(s) : TypeNamed(s)) is { } type) {
            return type is Ty.Record { Of: Ty.Open } && s.Kind == SyntaxKind.Select ? Ungiven(s) : type;
        }
        Error("N001", s.Span, new($"Expected a type, found {Quoted(s.Text, "this expression")}") {
            Name = s.Kind == SyntaxKind.Name ? s.Text : null,
            Help = "Give a struct, an enum or a number type, such as `u32`.",
        }, Stand(s.Span, "u32"));
        return Ty.Unknown;
    }

    /// <summary>Refuses the name of a struct with a type left open where no type is given.</summary>
    Ty Ungiven(Syntax s) {
        var example = $"{s.Text}({leftOpen?.Name ?? "u32"})";
        Error("T040", s.Span, new($"Struct `{s.Text}` needs a type") {
            Note = $"It leaves a type open, and `{s.Text}(u32)` is the struct for `u32`.",
            Help = $"Write the type in parentheses, as in `{example}`.",
        }, Stand(s.Span, example));
        return Ty.Unknown;
    }

    /// <summary>Returns the struct <paramref name="open"/> for the type <paramref name="with"/>.</summary>
    Ty Closing(Ty.Record open, string name, Ty with, Span at) {
        if (!Fits(with, ((Ty.Open)open.Of!).Name, name, at, "u32") || !Begins((Ty.Open)open.Of!, with, name, at, at, "u32")) {
            return Ty.Unknown;
        }
        var made = open.Closed(with);
        try {
            _ = Measure.Of(made.InMemory(), LayoutRule.State);
            return made;
        } catch (OverflowException) {
            Error("R008", at, new($"Struct `{made}` exceeds the {int.MaxValue}-byte size limit") { Help = "Give a smaller type, or shorten the arrays of the struct." }, Stand(at, "u8"));
            return Ty.Unknown;
        }
    }

    /// <summary>Checks that values of <paramref name="type"/> can stand for the type <paramref name="any"/> of <paramref name="name"/>.</summary>
    bool Fits(Ty type, string any, string name, Span at, string instead) {
        if (type.Stands) {
            return true;
        }
        if (type.IsBroken) {
            return false;
        }
        static string? Lies(Ty.Record r) => r.Members.FirstOrDefault(m => m.Type.InPlace) is { } m ? m.Type is Ty.Record inner && Lies(inner) is { } deeper ? $"{m.Name}.{deeper}" : m.Name : null;
        Error("T011", at, new($"`{type}` cannot stand for `{any}` of `{name}`") {
            Note = type switch {
                Ty.Record { InPlace: true } r => Lies(r) is { } member ? $"Its member `{member}` is an array, which must stay in place." : "It must stay in place.",
                Ty.Array or Ty.Table or Ty.View { Count: not null } => "An array must stay in place.",
                Ty.Enum { Optional: true } or Ty.Maybe => $"A result `{any}?` that is `none` would then say two things.",
                { HoldsView: true } => $"A view is good only as long as what it shows, and `{name}` could keep a `{any}` for longer.",
                Ty.Behaviour => "Behaviour exists while compiling. Nothing holds it.",
                _ => $"`{any}` stands for numbers, vectors, `bool`, enums and structs of these.",
            },
            Help = type is Ty.Record { InPlace: true } or Ty.Array or Ty.Table or Ty.View ? "Pass indices, and read the elements where they are." : "Pass a value or an index instead.",
        }, Stand(at, instead));
        return false;
    }

    /// <summary>Checks that all-zero bytes are a value of <paramref name="type"/>, where <paramref name="open"/> of <paramref name="name"/> stands for such types only. The edit puts <paramref name="instead"/> in the place of <paramref name="stand"/>.</summary>
    bool Begins(Ty.Open open, Ty type, string name, Span at, Span stand, string instead) {
        if (!open.Zeroed || type.HasZero) {
            return true;
        }
        Error("T011", at, new($"`{type}` cannot stand for `{open}` of `{name}`") {
            Note = type is Ty.Open ? $"`{open} in {OfZeros}` stands for types of which all-zero bytes are a value, and `{type}` stands for every type." : $"`{open} in {OfZeros}` stands for types of which all-zero bytes are a value, since `{name}` makes room of them, and zero is no `{type}`.",
            Help = type is Ty.Open ? $"Say `where {type} in {OfZeros}` here too." : "Let zero be a value of it: a range that holds zero, an enum whose first value carries nothing that excludes zero.",
        }, Stand(stand, instead));
        return false;
    }

    /// <summary>The type that one of <paramref name="types"/> leaves open, or null.</summary>
    static Ty.Open? Opened(IEnumerable<Ty> types) {
        static Ty.Open? In(Ty t) => t switch {
            Ty.Open o => o, Ty.Record { Of: { } of } => In(of), Ty.Enum { Optional: true } e => In(e.Some.Of!), Ty.Array a => In(a.Element), Ty.Ref r => In(r.Target), Ty.View v => In(v.Element), Ty.Maybe m => In(m.Of), _ => null,
        };
        return types.Select(In).FirstOrDefault(o => o is not null);
    }

    /// <summary>Refuses a value whose bytes are packed by the size of a type left open.</summary>
    Ty Packed(Ty type, Span at) {
        var any = Letter([type]) ?? "T";
        Error("T049", at, new($"This function cannot hold a `{type}`") {
            Note = $"An optional value is packed by its size, and the size of `{any}` is not known here. Only a result can be `{any}?`.",
            Help = $"Keep a `{any}` and a `bool`, or an index of type `u32?`.",
        }, Stand(at, any));
        return Ty.Unknown;
    }

    /// <summary>Refuses code that needs the size of a type left open.</summary>
    Expr Unsized(Ty type, Span at, Span all) => Bad("T049", at, new($"The size of `{type}` is not known here") {
        Note = $"`{Letter([type])} in {Anything}` stands for every type, and each call gives one of its own.",
        Help = "Count elements, or do this in the caller.",
    }, Stand(all, "0"));

    /// <summary>Refuses what a body cannot know of a type left open.</summary>
    Expr Unsaid(Ty.Open type, Span at, string problem, Span all) => Bad("T049", at, new(problem) {
        Note = $"`{type} in {Anything}` stands for every type. This code can move a `{type}`, keep it and compare it with `==`.",
        Help = $"Take the rule from the caller, as in `before: fn(a: {type}, b: {type}) -> bool`.",
    }, Stand(all, "0"));

    // ---- What a call gives

    /// <summary>Reads the type that <paramref name="said"/> gives for the one left open in <paramref name="takes"/>, and whether it must be exactly that, as for the elements of a view.</summary>
    static (Ty Is, bool Exactly)? Reads(Ty takes, Ty said, bool exactly = false) => (takes, said) switch {
        (Ty.Open, _) => said.IsUnknown || said is Ty.Exact || said == Ty.None ? null : (exactly ? said : said.Bare, exactly),
        (Ty.View a, Ty.View b) => Reads(a.Element, b.Element, true),
        (Ty.View a, Ty.Array b) => Reads(a.Element, b.Element, true),
        (Ty.View a, Ty.Table b) => Reads(a.Element, b.Element, true),
        (Ty.Array a, Ty.Array b) => Reads(a.Element, b.Element, true),
        (Ty.Ref a, Ty.Ref b) => Reads(a.Target, b.Target, true),
        (Ty.Ref a, Ty.Record b) => Reads(a.Target, b, true),
        (Ty.Record { Of: { } x } a, Ty.Record { Of: { } y } b) when a.Name == b.Name && a.Home == b.Home => Reads(x, y, true),
        (Ty.Maybe a, Ty.Maybe b) => Reads(a.Of, b.Of, exactly),
        (Ty.Maybe a, Ty.Enum { Optional: true } b) => Reads(a.Of, b.Some.Of!, exactly),
        (Ty.Maybe a, _) => Reads(a.Of, said, exactly),
        (Ty.Enum { Optional: true } a, Ty.Enum { Optional: true } b) => Reads(a.Some.Of!, b.Some.Of!, exactly),
        (Ty.Enum { Optional: true } a, Ty.Maybe b) => Reads(a.Some.Of!, b.Of, exactly),
        _ => null,
    };

    /// <summary>
    /// Finds the type that a call gives for the one that <paramref name="types"/> leave open. What a view, a reference or a struct holds decides,
    /// then the values, which must agree, then the expected result. Returns null after a message.
    /// </summary>
    Ty? GivenBy(Syntax s, string name, IReadOnlyList<(Ty Type, Syntax Value)> types, Ty result, Ty? want) {
        var any = Letter(types.Select(t => t.Type)) ?? "T";
        var said = new List<(Syntax At, Ty Is, bool Exactly)>();
        var silent = new List<Syntax>();
        foreach (var (takes, at) in types.Where(t => t.Type is { IsOpen: true } and not Ty.Behaviour)) {
            if (Unwrapped(() => Own(at)) is { } has && Reads(takes, has) is var (one, exactly)) {
                said.Add((at, one, exactly));
            } else {
                silent.Add(at);
            }
        }
        said = [.. said.OrderBy(x => !x.Exactly)];
        if (said.Count > 0) {
            var first = said[0];
            foreach (var other in said.Skip(1).Where(x => x.Exactly ? x.Is != first.Is : x.Is.Bare != first.Is.Bare)) {
                var numbers = first.Is is Ty.Plain { IsWhole: true } && other.Is is Ty.Plain { IsWhole: true };
                // The elements of a view say an integer type. Then a value is in a place that takes a number of any integer type.
                if (numbers && first.Exactly && !other.Exactly) continue;
                Error("T001", other.At.Span, new($"{Quoted(first.At.Text, "An argument before")} says that `{any}` of `{name}` is `{first.Is}`, but {Quoted(other.At.Text, "this argument")} has `{other.Is}`") {
                    Places = [(first.At.Span, $"`{first.Is}` here")],
                    Help = numbers && !other.Exactly ? $"Convert one of them, as in `{first.Is}({other.At.Text})`." : $"Pass arguments that agree on `{any}`.",
                }, Stand(other.At.Span, numbers && !other.Exactly ? $"{first.Is}({other.At.Text})" : first.Is.InPlace ? "0" : Zero(first.Is)));
                return null;
            }
            return Fits(first.Is, any, name, first.At.Span, "0") && (Opened(types.Select(t => t.Type)) is not { } open || Begins(open, first.Is, name, first.At.Span, s.Span, "0")) ? first.Is : null;
        }
        var told = diagnostics.All.Count;
        foreach (var at in silent.Where(a => !Flexible(a))) {
            Unwrapped(() => Bind(at, null));
        }
        if (diagnostics.All.Count > told) {
            return null;
        }
        if (want is { IsUnknown: false } && Reads(result, want) is var (from, _) && from.Stands) {
            return Opened(types.Select(t => t.Type).Append(result)) is not { } open || Begins(open, from.Bare, name, s.Span, s.Span, "0") ? from.Bare : null;
        }
        var bare = silent.Where(Flexible).SelectMany(BareNumbers).Where(n => n.TakesSuffix).ToList();
        Error("T041", s.Span, new($"Cannot infer `{any}` in call to `{name}`") {
            Note = silent.Any(Flexible) ? "A bare number has no type of its own here." : null,
            Help = "Give an argument a type, as in `5u32`, or bind it with one.",
        }, bare.Count > 0 ? WithType(bare[0], "u32") : Stand(s.Span, result.IsOpen || result == Ty.None ? "0" : Zero(result)));
        return null;
    }

    /// <summary>The name of the type that one of <paramref name="types"/> leaves open.</summary>
    static string? Letter(IEnumerable<Ty> types) {
        static string? In(Ty t) => t switch {
            Ty.Open o => o.Name, Ty.Record { Of: { } of } => In(of), Ty.Enum { Optional: true } e => In(e.Some.Of!), Ty.Array a => In(a.Element), Ty.Ref r => In(r.Target), Ty.View v => In(v.Element), Ty.Maybe m => In(m.Of), _ => null,
        };
        return types.Select(In).FirstOrDefault(n => n is not null);
    }

    /// <summary>Closes the parameters of a function that leaves a type open, for one call. Returns null after a message.</summary>
    (List<Ty> Types, Ty With)? FilledIn(Syntax s, string name, List<Ty> types, Ty result, Ty? want) {
        if (types.Any(t => t.IsBroken) || result.IsBroken) {
            return null;
        }
        if (where == Where.Constant) {
            Error("T049", s.Span, new($"A constant cannot call `{name}`, which leaves a type open") { Help = "Work the value out in a function where it is used." }, Stand(s.Span, "0"));
            return null;
        }
        if (GivenBy(s, name, [.. types.Zip(ArgumentsOf(s), (t, a) => (t, a.Value))], result, want) is not { } with) {
            return null;
        }
        // The version works on such values, also where this function only passes a view of them.
        Touch(with, s.Span, current);
        return ([.. types.Select(t => t.Closed(with))], with);
    }

    /// <summary>Builds a struct with a type left open from the expected type or from its members.</summary>
    Expr OpenBuilt(Syntax s, Ty.Record open, string name, Ty? want) {
        if ((want is Ty.Enum { Optional: true } maybe ? maybe.Some.Of : want is Ty.Maybe m ? m.Of : want) is Ty.Record asked && asked.Name == open.Name && asked.Home == open.Home) {
            return TypeCall(s, asked);
        }
        var members = ArgumentsOf(s).Where(a => a.Name is not null && open.Find(a.Name) >= 0).Select(a => (open.Members[open.Find(a.Name!)].Type, a.Value)).ToList();
        return GivenBy(s, name, members, open, want) is { } with && Closing(open, name, with, s.Span) is Ty.Record made ? TypeCall(s, made) : UnknownValue;
    }
}
