using Puck.Formats;

namespace Puck.Compiler;

// Types left open (spec/lang.md §4): `where K in any, V in any` on a function or a struct. The declaration is checked once, with types that say
// nothing of themselves (`Ty.Open`), so an author never meets a mistake inside code of somebody else. A struct is closed here, where a type is
// given: `Queue(Card)` is a struct as any other. A function is closed after linking (`Pir.Versions`), since only PIR reaches other modules.
public sealed partial class Checker {
    /// <summary>The group of all types.</summary>
    internal const string Anything = "any";

    /// <summary>The names of the types that the declaration being checked leaves open, and what each stands for there.</summary>
    Seq<(string Name, Ty Is)> leftOpen = [];

    static Seq<(string Name, Ty Is)> Named(Seq<Ty.Open> any) => [.. any.Select(o => (o.Name, (Ty)o))];
    Ty? LeftOpen(string name) => leftOpen.FirstOrDefault(o => o.Name == name).Is;

    /// <summary>The group of all types of which all-zero bytes are a value. A function can make room of such a type (<c>room</c>).</summary>
    internal const string OfZeros = "zeroed";

    static bool IsAny(Syntax clause) => clause.Nodes is [{ Text: Anything or OfZeros }] && clause.Token(TokenKind.Range) is null && clause.Token(TokenKind.Inclusive) is null && ParameterOf(clause) is not null;

    /// <summary>Returns the types that a function or struct leaves open, in the order of its clauses.</summary>
    internal static Seq<Ty.Open> AnyOf(Syntax declaration) => [.. declaration.All(SyntaxKind.Where).Where(IsAny).Select((c, i) => new Ty.Open(c.TextOf(ParameterOf(c)!.Value), i) { Zeroed = c.Nodes[0].Text == OfZeros })];

    /// <summary>Names several types in a sentence: `K` and `V`.</summary>
    static string Listed(IEnumerable<Ty.Open> any) => string.Join(" and ", any.Select(o => $"`{o}`"));

    // ---- Declarations

    /// <summary>Declares a function that leaves types open.</summary>
    void OpenFunction(Syntax s, string name, Seq<Ty.Open> any) {
        if (!Alone(s, name)) {
            return;
        }
        if (s.Exported && module.Raw) {
            Error("T040", s.Operator!.Value.Span, new($"A `raw` module cannot export `{name}`, which leaves a type open") {
                Note = "Versions of its body are made in callers, while a `raw` module keeps its code private.",
                Help = "Remove `export` or move the function to a non-`raw` module.",
            }, Stand(new Span(s.Span.Start, s.Token(TokenKind.Name, 1)!.Value.Start), ""));
        }
        var parameters = s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Where(p => p.Nodes.Count > 0).Select(p => p.Nodes[^1]).ToList() ?? [];
        foreach (var (clause, open) in s.All(SyntaxKind.Where).Zip(any)) {
            // The place that takes the result can say it too.
            if (new[] { ResultNode(s) }.OfType<Syntax>().Concat(parameters).Any(n => n.Kind != SyntaxKind.BehaviourType && Mentions(n, open.Name))) continue;
            Error("T040", clause.Span, new($"Neither a parameter nor the result of `{name}` says what `{open}` is") {
                Note = $"A call finds the type from the values, views and structs that it passes, or from the place that takes the result{(parameters.Any(n => Mentions(n, open.Name)) ? ", and not from a block" : "")}.",
                Help = $"Use `{open}` in the type of a parameter or of the result, or remove its clause.",
            }, Stand(clause.Span, ""));
            return;
        }
        var f = new FunctionSymbol(name, s) { Exported = s.Exported, Any = any };
        Header(f);
        if (f.Asker is not null) {
            var clause = s.All(SyntaxKind.Where).First();
            Error("T040", clause.Span, new($"`{name}` cannot be asked by other worlds and leave a type open") {
                Note = "What another world asks is stored, so its types are fixed.",
                Help = "Write the types out.",
            }, Stand(clause.Span, ""));
        }
    }

    /// <summary>Refuses a clause of another kind beside <c>where T in any</c>, and a name that means something already.</summary>
    bool Alone(Syntax s, string name) {
        var clauses = s.All(SyntaxKind.Where).ToList();
        foreach (var other in clauses.Where(c => !IsAny(c)).Take(1)) {
            Error("T040", other.Span, new($"`{name}` cannot choose among types or numbers of lanes beside a type in `{Anything}`") {
                Note = $"A body is checked once for all types in `{Anything}`, and once for each choice of any other clause.",
                Help = "Remove one of the clauses.",
            }, Stand(other.Span, ""));
            return false;
        }
        var names = clauses.Select(c => c.TextOf(ParameterOf(c)!.Value)).ToList();
        return !clauses.Where((c, i) => Conflicts(c, false, names[..i])).Any();
    }

    static bool Mentions(Syntax type, string name) => type.Kind is SyntaxKind.NamedType or SyntaxKind.Name && NameOf(type, 0) == name && type.Token(TokenKind.Dot) is null || type.Nodes.Any(n => Mentions(n, name));

    /// <summary>Checks the declaration of a struct that leaves types open, once.</summary>
    Ty OpenStruct(string name, Syntax s, Seq<Ty.Open> any) {
        // The name of a declaration has no parenthesis, so the key is no struct's.
        var key = $"{name}(";
        if (types.TryGetValue(key, out var made)) {
            return made;
        }
        if (!Alone(s, name)) {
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
        leftOpen = Named(any);
        var record = Struct(s, name);
        leftOpen = saved;
        making.Remove(key);
        if (!record.IsBroken) {
            foreach (var (clause, open) in s.All(SyntaxKind.Where).Zip(any).Where(x => !record.Members.Any(m => m.Type.Opens.Contains(x.Second)))) {
                Error("T040", clause.Span, new($"Type parameter `{open}` is unused in struct `{name}`") {
                    Help = $"Give a member the type `{open}`, or remove its clause.",
                }, Stand(clause.Span, ""));
            }
        }
        return types[key] = record.IsBroken ? Ty.Unknown : record with { Of = [.. any] };
    }

    // ---- Types given

    /// <summary>The struct with types left open that <paramref name="s"/> names here or in another module, or null.</summary>
    (Ty Struct, string Name, Span At)? OpenNamed(Syntax s) {
        if (s.Kind is not (SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.NamedType) || s.Token(TokenKind.Name) is not { } n || s.Kind == SyntaxKind.Select && s.Nodes is not [{ Kind: SyntaxKind.Name }]) {
            return null;
        }
        var from = s.Kind == SyntaxKind.Select ? s.Nodes[0].Text : s.Token(TokenKind.Dot) is null ? null : s.TextOf(n);
        if (from is null) {
            return module.Declarations.TryGetValue(s.TextOf(n), out var own) && AnyOf(own) is { Count: > 0 } any ? (OpenStruct(s.TextOf(n), own, any), s.TextOf(n), n.Span) : null;
        }
        return IsImport(from) && s.Token(TokenKind.Name, s.Kind == SyntaxKind.Select ? 0 : 1) is { } member && doors.To(from)?.Type(s.TextOf(member)) is Ty.Record { Of: [Ty.Open, ..] } open ? (open, $"{from}.{open.Name}", member.Span) : null;
    }

    /// <summary>Resolves <c>Queue(Card)</c> or <c>Maps.Map(Item, u32)</c>, as a type or in an expression, or returns null if it names no struct with types left open.</summary>
    Ty? GivenStruct(Syntax s) {
        var said = s.Kind != SyntaxKind.Invoke ? [.. s.Nodes] : ArgumentsOf(s) is var args && args.All(a => a.Name is null) ? args.Select(a => a.Value).ToList() : [];
        if (said.Count == 0 || OpenNamed(s.Kind == SyntaxKind.Invoke ? s.Nodes[0] : s) is not var (open, name, at)) {
            return null;
        }
        if (open is not Ty.Record r) {
            return Ty.Unknown;
        }
        Noted(at, r, null, Uses.Types);
        if (said.Count != r.Of.Count) {
            var example = $"{name}({string.Join(", ", r.Of.Select((_, i) => i < said.Count ? said[i].Text : "u32"))})";
            Error("T040", s.Span, new($"Struct `{name}` takes {Many(Range.Exactly(r.Of.Count), "type")}, but {(said.Count == 1 ? "1 is" : $"{said.Count} are")} given") {
                Note = $"It leaves {Listed(r.Opens)} open.",
                Help = $"Write a type for each, as in `{example}`.",
            }, Stand(s.Span, example));
            return Ty.Unknown;
        }
        var with = said.Select(TypeSaid).ToArray();
        return with.Any(t => t.IsUnknown) ? Ty.Unknown : Closing(r, name, with, [.. said.Select(t => t.Span)]);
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
            return type is Ty.Record { Of: [Ty.Open, ..] left } && s.Kind == SyntaxKind.Select ? Ungiven(s.Span, s.Text, left) : type;
        }
        if (s is { Kind: SyntaxKind.List, Nodes: [var one] }) {
            return TypeSaid(one) is { IsUnknown: false } element ? new Ty.View(element, false) : Ty.Unknown;
        }
        Error("N001", s.Span, new($"Expected a type, found {Quoted(s.Text, "this expression")}") {
            Name = s.Kind == SyntaxKind.Name ? s.Text : null,
            Help = "Give a struct, an enum or a number type, such as `u32`.",
        }, Stand(s.Span, "u32"));
        return Ty.Unknown;
    }

    /// <summary>Refuses the name of a struct with types left open where none are given.</summary>
    Ty Ungiven(Span at, string name, IReadOnlyList<Ty> open) {
        var (plain, one) = (string.Join(", ", open.Select(_ => "u32")), open.Count == 1);
        var example = $"{name}({(leftOpen.Count == open.Count ? string.Join(", ", leftOpen.Select(o => o.Name)) : plain)})";
        Error("T040", at, new($"Struct `{name}` needs {(one ? "a type" : $"{open.Count} types")}") {
            Note = $"It leaves {Listed(open.Cast<Ty.Open>())} open, and `{name}({plain})` is the struct for `u32`.",
            Help = $"Write the {(one ? "type" : "types")} in parentheses, as in `{example}`.",
        }, Stand(at, example));
        return Ty.Unknown;
    }

    /// <summary>Returns the struct <paramref name="open"/> for the types <paramref name="with"/>, each said at its place in <paramref name="at"/>.</summary>
    Ty Closing(Ty.Record open, string name, Seq<Ty> with, IReadOnlyList<Span> at) {
        foreach (var (left, i) in open.Of.Cast<Ty.Open>().Select((o, i) => (o, i))) {
            if (!Fits(with[i], left.Name, name, at[i], "u32") || !Begins(left, with[i], name, at[i], at[i], "u32")) return Ty.Unknown;
        }
        var made = open.Closed(with);
        try {
            _ = Measure.Of(made.InMemory(), LayoutRule.State);
            return made;
        } catch (OverflowException) {
            Error("R008", at[0], new($"Struct `{made}` exceeds the {int.MaxValue}-byte size limit") { Help = "Give a smaller type, or shorten the arrays of the struct." }, Stand(at[0], "u8"));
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
                Ty.Behaviour => "Behaviour exists while compiling. Nothing holds it.",
                _ => $"`{any}` stands for numbers, vectors, `bool`, enums, views and structs of these.",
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

    /// <summary>Refuses a value whose bytes are packed by the size of a type left open.</summary>
    Ty Packed(Ty type, Span at) {
        var any = Letter(type);
        Error("T049", at, new($"This function cannot hold a `{type}`") {
            Note = $"An optional value is packed by its size, and the size of `{any}` is not known here. Only a result can be `{any}?`.",
            Help = $"Keep a `{any}` and a `bool`, or an index of type `u32?`.",
        }, Stand(at, any));
        return Ty.Unknown;
    }

    /// <summary>Refuses code that needs the size of a type left open.</summary>
    Expr Unsized(Ty type, Span at, Span all) => Bad("T049", at, new($"The size of `{type}` is not known here") {
        Note = $"`{Letter(type)} in {Anything}` stands for every type, and each call gives one of its own.",
        Help = "Count elements, or do this in the caller.",
    }, Stand(all, "0"));

    /// <summary>Refuses what a body cannot know of a type left open.</summary>
    Expr Unsaid(Ty.Open type, Span at, string problem, Span all) => Bad("T049", at, new(problem) {
        Note = $"`{type} in {Anything}` stands for every type. This code can move a `{type}`, keep it, compare it with `==` and take its `hash`.",
        Help = $"Take the rule from the caller, as in `before: fn(a: {type}, b: {type}) -> bool`.",
    }, Stand(all, "0"));

    // ---- What compares

    /// <summary>Tells that a type with views cannot stand for one whose values <paramref name="name"/> compares. Returns false for any other type.</summary>
    bool Unlike(Ty type, Ty.Open any, string name, Span at, Span all) {
        if (!type.HoldsView) return false;
        Error("T011", at, new($"`{type}` cannot stand for `{any}` of `{name}`") {
            Note = $"`{name}` compares values of `{any}` or takes their `hash`, and a view is an address and a length, which say nothing of what it shows.",
            Help = "Compare by a rule, as in `Views.find_index(items = parts, predicate = (it) { it.key == key })`. For keys that are texts, use `Maps.Index`.",
        }, Stand(all, "0"));
        return true;
    }

    /// <summary>
    /// Finds which types each function here leaves open and compares, itself or in what it calls, and refuses a call that gives one of them a type with
    /// views. A call of another module's function was refused where it stands, since the interface says so.
    /// </summary>
    void Comparing() {
        var open = module.Functions.Where(f => f.Any.Count > 0).Select(f => (Of: f, Parts: f.Body.SelectMany(All).ToList())).ToList();
        // A body that was kept calls the functions of the check that made it. What those are now is found by their names.
        var here = open.ToDictionary(f => f.Of.Name, f => f.Of, StringComparer.Ordinal);
        for (var grows = true; grows;) {
            grows = false;
            foreach (var (f, parts) in open) {
                foreach (var o in parts.SelectMany(Compared).SelectMany(t => t.Opens)) grows |= f.Compared.Add(o.At);
            }
        }
        foreach (var c in module.Functions.SelectMany(f => f.Calls).Where(c => c.With is not null)) {
            foreach (var any in c.Callee.Any.Where(o => c.Callee.Compared.Contains(o.At))) {
                if (Unlike(c.With![any.At], any, c.Callee.Name, c.Span, c.Span)) break;
            }
        }

        static IEnumerable<Expr> All(Statement s) => Parts(s).SelectMany(Of).Concat(Inside(s).SelectMany(All));
        static IEnumerable<Expr> Of(Expr e) => Escapes.Children(e).SelectMany(Of).Concat((e is Sequence q ? q.First : e is Handed h ? h.Body : []).SelectMany(All)).Prepend(e);
        IEnumerable<Ty> Compared(Expr e) => e switch {
            Comparison x => [x.A.Type], Hashed x => [x.A.Type],
            Invoke { Callee: Callee.Local { With: { } with, Function: var f } } => here.GetValueOrDefault(f.Name, f).Compared.Select(at => with[at]),
            Invoke { Callee: Callee.Outside { With: { } with, External: var to } } => to.Parameters.Append(to.Result).SelectMany(t => t.Opens).Where(o => o.Compared).Select(o => with[o.At]),
            _ => [],
        };
    }

    // ---- What keeps

    /// <summary>Finds which views each function here may keep of those that it is given, also by what it calls, and refuses each that would outlive its buffer.</summary>
    void Keeping() {
        // Of a generic function that nothing calls, one version is looked at.
        var unused = generics.Values.Except(module.Functions.Select(f => f.Of)).Where(g => g?.Sample is not null).ToDictionary(g => g!.Sample!, g => g!.Forms[0].Syntax);
        var all = module.Functions.Concat(new[] { module.Entry, module.Begin, module.Tick, module.Migrate }.OfType<FunctionSymbol>()).Concat(unused.Keys).DistinctBy(f => f.Name).ToList();
        var here = all.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var walks = all.Where(f => f.Walked is not null).Select(f => (Of: f, Walk: new Escapes(f.Walked!, (f.Kept?.Symbol ?? f).Parameters, g => here.GetValueOrDefault(g.Name, g)))).ToList();
        var lending = walks.Where(w => w.Walk.Lends && !w.Of.Bare).ToList();
        lending.ForEach(w => w.Of.Keeps = []);
        foreach (var w in walks.Where(w => !w.Walk.Lends)) w.Of.Keeps = [];
        for (var waiting = lending; waiting.Count > 0;) {
            // What a walk finds of the others is what they were known to keep before this round, so the walks of a round go side by side.
            var found = waiting.AsParallel().AsOrdered().Select(w => (w.Of, Keeps: w.Walk.Walk().ToList())).ToList();
            var grown = found.Where(w => !w.Of.Keeps!.IsSupersetOf(w.Keeps) && Union(w.Of.Keeps, w.Keeps)).Select(w => w.Of).ToHashSet();
            waiting = lending.Where(w => w.Of.Calls.Any(c => grown.Contains(c.Callee))).ToList();
        }
        var told = new HashSet<Span>();
        Parallel.ForEach(walks, w => _ = w.Walk.Walk().Count());
        foreach (var (f, walk) in walks) {
            // A body that was kept has the places that it had in its source.
            var (of, by) = (f.Walked!, unused.GetValueOrDefault(f, f.Syntax).Span.Start - (f.Kept?.Symbol ?? f).Syntax.Span.Start);
            walk.Check((at, message) => {
                var (known, block) = (of.Spans.TryGetValue(at, out var span), new Span(of.Block.Start + by, of.Block.End + by));
                span = known ? new Span(span.Start + by, span.End + by) : block;
                // The versions of a function say the same.
                if (told.Add(span)) Outlived(at, message, span);
            });
        }

        static bool Union(HashSet<KeptView> all, List<KeptView> more) {
            all.UnionWith(more);
            return true;
        }
    }

    void Outlived(object at, Message? message, Span span) => Error("E011", span, message ?? at switch {
        Leave => new("Returned value may contain a view of a local `stack` buffer") {
            Note = "Stack buffers are freed when this function returns.",
            Help = "Use caller-provided storage instead.",
        },
        Handed => new("A view of a `stack` buffer made in this block may outlive it") {
            Note = "The block's buffers are freed each time it ends.",
            Help = "Make the buffer before the call.",
        },
        _ => new("A view of a local `stack` buffer may reach longer-lived storage") {
            Note = "Stack buffers are freed when this function returns.",
            Help = "Store the view only in storage local to this function, or use caller-provided storage.",
        },
    }, Stand(span, ""));

    /// <summary>Makes an optional view of the two values that a version gave for it (<see cref="Callee.Apart"/>), and leaves any other result as it is.</summary>
    Expr Whole(Expr e) {
        if (e.Type is not Ty.Record { Name: Callee.Apart } given) return e;
        var (store, name) = Keep(e);
        var length = new Choose(Ty.U64, Part(name, Ty.Bool, 2, 1, -1), Part(name, Ty.U64, 1, 1, -1), Number(ulong.MaxValue));
        return After(store, new Build(new Ty.Maybe(given.Members[0].Type), new Expr[] { Part(name, Ty.Ptr, 0, 1, -1), length }));
    }

    // ---- What a call gives

    /// <summary>Reads the types that <paramref name="said"/> gives for those left open in <paramref name="takes"/>, and whether each must be exactly that, as for the elements of a view.</summary>
    static IEnumerable<(Ty.Open Of, Ty Is, bool Exactly)> Reads(Ty takes, Ty said, bool exactly = false) => (takes, said) switch {
        (Ty.Open o, _) => said.IsUnknown || said is Ty.Exact || said == Ty.None ? [] : [(o, exactly ? said : said is Ty.View { One: false } v ? v with { Count = null } : said.Bare, exactly)],
        (Ty.View a, Ty.View b) => Reads(a.Element, b.Writes ? b.Element : ReadOnly(b.Element), true),
        (Ty.View a, Ty.Array b) => Reads(a.Element, b.Element, true),
        (Ty.View a, Ty.Table b) => Reads(a.Element, b.Element, true),
        (Ty.Array a, Ty.Array b) => Reads(a.Element, b.Element, true),
        (Ty.Ref a, Ty.Ref b) => Reads(a.Target, b.Target, true),
        (Ty.Ref a, Ty.Record b) => Reads(a.Target, b, true),
        (Ty.View { One: true } a, Ty.Record b) => Reads(a.Element, b, true),
        (Ty.Record a, Ty.Record b) when a.Name == b.Name && a.Home == b.Home => a.Of.Zip(b.Of).SelectMany(t => Reads(t.First, t.Second, true)),
        (Ty.Maybe a, Ty.Maybe b) => Reads(a.Of, b.Of, exactly),
        (Ty.Maybe a, Ty.Enum { Optional: true } b) => Reads(a.Of, b.Some.Of!, exactly),
        (Ty.Maybe a, _) => Reads(a.Of, said, exactly),
        (Ty.Enum { Optional: true } a, Ty.Enum { Optional: true } b) => Reads(a.Some.Of!, b.Some.Of!, exactly),
        (Ty.Enum { Optional: true } a, Ty.Maybe b) => Reads(a.Some.Of!, b.Of, exactly),
        _ => [],
    };

    /// <summary>
    /// Finds the types that a call gives for those that <paramref name="takes"/> leave open. For each, what a view, a reference or a struct holds
    /// decides, then the values, which must agree, then the expected result. Returns null after a message.
    /// </summary>
    Seq<Ty>? GivenBy(Syntax s, string name, IReadOnlyList<(Ty Type, Syntax Value)> takes, Ty result, Ty? want) {
        // Each element of a list says what a value says.
        takes = [.. takes.SelectMany(t => t.Type is Ty.View view && t.Value.Kind == SyntaxKind.List ? t.Value.Nodes.Select(n => (view.Element, n)) : [t])];
        var args = takes.Where(t => t.Type is { IsOpen: true } and not Ty.Behaviour).Select(t => (t.Type, At: t.Value, Gives: Unwrapped(() => Own(t.Value)) is { } has ? Reads(t.Type, has).ToList() : [])).ToList();
        var with = new List<Ty>();
        foreach (var any in takes.SelectMany(t => t.Type.Opens).Concat(result.Opens).DistinctBy(o => o.At).OrderBy(o => o.At)) {
            if (GivenBy(s, name, any, args, result, want) is not { } one) return null;
            with.Add(one);
        }
        return with.ToArray();
    }

    Ty? GivenBy(Syntax s, string name, Ty.Open any, IReadOnlyList<(Ty Type, Syntax At, List<(Ty.Open Of, Ty Is, bool Exactly)> Gives)> args, Ty result, Ty? want) {
        // The elements of a view say an integer type. Then a value is in a place that takes a number of any integer type.
        var said = args.SelectMany(a => a.Gives.Where(g => g.Of.At == any.At).Select(g => (a.At, g.Is, g.Exactly))).OrderBy(x => !x.Exactly).ToList();
        if (said.Count > 0) {
            var first = said[0];
            foreach (var other in said.Skip(1).Where(x => x.Exactly ? x.Is != first.Is : x.Is.Bare != first.Is.Bare)) {
                var numbers = first.Is is Ty.Plain { IsWhole: true } && other.Is is Ty.Plain { IsWhole: true };
                if (first.Exactly && !other.Exactly && (numbers || first.Is is Ty.View or Ty.Record { HoldsView: true } && Quiet() is var quiet && !quiet.Fit(other.At, first.Is).Type.IsUnknown && !quiet.diagnostics.Any)) continue;
                Error("T001", other.At.Span, new(other.At.Span == first.At.Span ? $"{Quoted(first.At.Text, "This argument")} says that `{any}` of `{name}` is `{first.Is}` and also `{other.Is}`"
                        : $"{Quoted(first.At.Text, "An argument before")} says that `{any}` of `{name}` is `{first.Is}`, but {Quoted(other.At.Text, "this argument")} has `{other.Is}`") {
                    Places = other.At.Span == first.At.Span ? [] : [(first.At.Span, $"`{first.Is}` here")],
                    Help = numbers && !other.Exactly ? $"Convert one of them, as in `{first.Is}({other.At.Text})`." : $"Pass arguments that agree on `{any}`.",
                }, Stand(other.At.Span, numbers && !other.Exactly ? $"{first.Is}({other.At.Text})" : first.Is.InPlace ? "0" : Zero(first.Is)));
                return null;
            }
            return Fits(first.Is, any.Name, name, first.At.Span, "0") && Begins(any, first.Is, name, first.At.Span, s.Span, "0") && !(any.Compared && Unlike(first.Is, any, name, first.At.Span, s.Span)) ? first.Is : null;
        }
        var silent = args.Where(a => a.Type.Opens.Any(o => o.At == any.At)).Select(a => a.At).ToList();
        var told = diagnostics.All.Count;
        foreach (var at in silent.Where(a => !Flexible(a))) {
            Unwrapped(() => Bind(at, null));
        }
        if (diagnostics.All.Count > told) {
            return null;
        }
        if (want is { IsUnknown: false } && Reads(result, want).Where(g => g.Of.At == any.At).Select(g => g.Is).FirstOrDefault() is { Stands: true } from) {
            return Begins(any, from.Bare, name, s.Span, s.Span, "0") && !(any.Compared && Unlike(from, any, name, s.Span, s.Span)) ? from.Bare : null;
        }
        var bare = silent.Where(Flexible).SelectMany(BareNumbers).Where(n => n.TakesSuffix).ToList();
        Error("T041", s.Span, new($"Cannot infer `{any}` in call to `{name}`") {
            Note = silent.Any(Flexible) ? "A bare number has no type of its own here." : silent.Count == 0 ? $"Only the result says `{any}`, and this place has no type of its own." : null,
            Help = silent.Count == 0 ? $"Write the type on the name, as in `let x: {result.Closed(ForInstance(result))} = ...`." : "Give an argument a type, as in `5u32`, or bind it with one.",
        }, bare.Count > 0 ? WithType(bare[0], "u32") : Stand(s.Span, result.IsOpen || result == Ty.None ? "0" : Zero(result)));
        return null;
    }

    /// <summary>A type for each that <paramref name="type"/> leaves open, to show how it is written.</summary>
    static Seq<Ty> ForInstance(Ty type) => [.. Enumerable.Repeat<Ty>(Ty.U32, type.Opens.Select(o => o.At + 1).DefaultIfEmpty(0).Max())];

    /// <summary>The name of a type that <paramref name="type"/> leaves open.</summary>
    static string Letter(Ty type) => type.Opens.FirstOrDefault()?.Name ?? "T";

    /// <summary>Closes the parameters of a function that leaves types open, for one call. Returns null after a message.</summary>
    (List<Ty> Types, Seq<Ty> With)? FilledIn(Syntax s, string name, List<Ty> types, Ty result, Ty? want) {
        if (types.Any(t => t.IsBroken) || result.IsBroken) {
            return null;
        }
        if (where == Where.Constant) {
            Error("T049", s.Span, new($"A constant cannot call `{name}`, which leaves a type open") { Help = "Work the value out in a function where it is used." }, Stand(s.Span, "0"));
            return null;
        }
        if (GivenBy(s, name, [.. types.Zip(InOrder(s), (t, a) => (t, a.Value))], result, want) is not { } with) {
            return null;
        }
        // The version works on such values, also where this function only passes a view of them.
        foreach (var one in with) Touch(one, s.Span, current);
        return ([.. types.Select(t => t.Closed(with))], with);
    }

    /// <summary>Builds a struct with types left open from the expected type or from its members.</summary>
    Expr OpenBuilt(Syntax s, Ty.Record open, string name, Ty? want) {
        if ((want is Ty.Enum { Optional: true } maybe ? maybe.Some.Of : want is Ty.Maybe m ? m.Of : want) is Ty.Record asked && asked.Name == open.Name && asked.Home == open.Home) {
            return TypeCall(s, asked);
        }
        var members = ArgumentsOf(s).Select((a, i) => (At: a.Name is not null ? open.Find(a.Name) : open.Positional && i < open.Members.Count ? i : -1, a.Value)).Where(a => a.At >= 0).Select(a => (open.Members[a.At].Type, a.Value)).ToList();
        return GivenBy(s, name, members, open, want) is { } with && Closing(open, name, with, [.. with.Select(_ => s.Span)]) is Ty.Record made ? TypeCall(s, made) : UnknownValue;
    }
}
