using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Facts that cross a function (spec/lang.md §4): what a <c>where</c> says of parameters and of the result beside each other. They are proved at
/// each call and each <c>return</c>, and known in the body and after the call.
/// </summary>
public sealed partial class Checker {
    /// <summary>What a fact calls the result of its function.</summary>
    const string ResultName = "result";
    /// <summary>The most names of one fact: with their factors, any sum of them fits 128 bits.</summary>
    const int MostNames = 4;

    /// <summary>Reads the <c>where</c> clauses that say facts. A name is a parameter, by its place in <paramref name="names"/>, or the result, as −1.</summary>
    /// <param name="inside">Whether the names are the members of a struct.</param>
    /// <param name="sites">Takes, for each fact, where its comparison stands.</param>
    List<Fact> Declared(IEnumerable<Syntax> clauses, IReadOnlyList<Variable> names, Variable? result, bool inside = false, List<Span>? sites = null) {
        var facts = new List<Fact>();
        var all = clauses.Where(c => c.Nodes.Count > 0).ToList();
        if (all.Count == 0) return facts;
        Aside(() => {
            var outer = (where, current, flow);
            (where, current, flow) = (Where.Function, new FunctionSymbol("", all[0]), new Flow());
            foreach (var v in result is null ? names : names.Append(result)) {
                locals[v.Name] = v;
                flow.Assign(v);
            }
            // A fact is read and never worked out, so its formulas stay whole where all others are cut apart (front/examples).
            var apart = Scattered.Value;
            Scattered.Value = false;
            foreach (var clause in all) {
                Collect(Fit(clause.Nodes[0], Ty.Bool), clause.Nodes[0]);
            }
            Scattered.Value = apart;
            // They are names here only: a state field called the same must be found again.
            locals.Clear();
            (where, current, flow) = outer;
        });
        return facts;

        void Collect(Expr e, Syntax s) {
            if (e.Type.IsUnknown) return;
            while (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) s = s.Nodes[0];
            if (e is Logic { And: true } l) {
                var two = s is { Kind: SyntaxKind.Binary, Nodes.Count: 2 } && s.Has("and");
                Collect(l.A, two ? s.Nodes[0] : s);
                Collect(l.B, two ? s.Nodes[1] : s);
                return;
            }
            // `all(least <= greatest)` says it of each lane.
            if (e is Lanewise { All: true } lanes) {
                Collect(lanes.Each, s);
                return;
            }
            if (e is not Comparison { Op: not Cmp.Ne } c || InSteps(c.A, c.B) is not var (one, other) || Terms(one) is not var (few, plus) || Terms(other) is not var (more, added)) {
                NoFact(s, new($"A fact compares sums of names and numbers, and {Quoted(s.Text, "this")} is something else") {
                    Help = "Write a comparison such as `taken <= bag`, `start + count <= length(v)` or `result < n`. Join several with `and`.",
                });
                return;
            }
            void Add(IEnumerable<(Term Of, BigInteger Times)> of, BigInteger by) {
                var sum = Sum.Of(of);
                if (sum.Names.Any(n => n.Key.Root != result && !names.Contains(n.Key.Root!))) {
                    NoFact(s, new($"A fact speaks of what a call hands over, and {Quoted(s.Text, "this")} reads memory") { Help = "Compare parameters, members of a struct that is passed by value, lengths of views, or `result`." });
                    return;
                }
                if (inside && sum.Names.Any(n => n.Key.Root!.Type is Ty.Record)) {
                    NoFact(s, new($"A struct's fact speaks of its own members, and {Quoted(s.Text, "this")} names a member of a member") { Note = "Whoever writes the inner struct alone could not know of it.", Help = "Say it in the inner struct, or keep the number here." });
                    return;
                }
                if (sum.Names.Count > MostNames || sum.Names.Values.Any(times => BigInteger.Abs(times) > int.MaxValue) || BigInteger.Abs(by) > BigInteger.One << 96) {
                    NoFact(s, new($"{Quoted(s.Text, "This")} counts too far for a fact") { Note = $"A fact has up to {MostNames} names, each times at most {int.MaxValue}." });
                    return;
                }
                if (sum.Names.Any(n => n.Key.Leaf < 0 || PlaceIn(n.Key.Root!.Type, n.Key.Leaf) is not Ty.Plain { Type: { IsFloat: false, Kind: not (Kind.Bool or Kind.Ptr), Width: <= 64 } })) {
                    NoFact(s, new($"A fact speaks of whole and fixed-point numbers up to 64 bits, and {Quoted(s.Text, "this")} names another") { Help = "Compare the numbers that it is made from." });
                    return;
                }
                sites?.Add(s.Span);
                facts.Add(new Fact(sum.Names.Select(n => new FactName(n.Key.Root == result ? -1 : IndexOf(n.Key.Root!), n.Key.Leaf, (long)n.Value, n.Key.Lane)).OrderBy(n => (n.Of, n.Leaf, n.Lane)).ToArray(), by, s.Text));
            }
            var (left, right) = ((IEnumerable<(Term, BigInteger)>)[.. few, .. more.Select(n => (n.Of, -n.Times))], (IEnumerable<(Term, BigInteger)>)[.. more, .. few.Select(n => (n.Of, -n.Times))]);
            if (c.Op is Cmp.Lt or Cmp.Le or Cmp.Eq) Add(left, plus - added + (c.Op == Cmp.Lt ? 1 : 0));
            if (c.Op is Cmp.Gt or Cmp.Ge or Cmp.Eq) Add(right, added - plus + (c.Op == Cmp.Gt ? 1 : 0));
        }

        int IndexOf(Variable v) => Enumerable.Range(0, names.Count).First(i => names[i] == v);
    }

    void NoFact(Syntax s, Message said) => Error("T047", s.Span, said, Stand(s.Span, "true"));

    /// <summary>Reads what a function says of its parameters and its result.</summary>
    void FactsOf(FunctionSymbol f) {
        var clauses = f.Syntax.All(SyntaxKind.Fact).ToList();
        if (clauses.Count == 0) return;
        var result = f.Result == Ty.None ? null : new Variable(ResultName, f.Result is Ty.Maybe m ? m.Of : f.Result, VariableKind.Local, f.Syntax.Span);
        if (f.Parameters.FirstOrDefault(p => p.Name == ResultName) is { } taken && result is not null) {
            Error("T047", taken.Span, new($"A parameter cannot be named `{ResultName}` beside a `where` that says facts") { Note = $"There `{ResultName}` is what the function returns." }, Stand(taken.Span, "given"));
            return;
        }
        if (f.Asker is not null || f.Inbound != Convention.Puck || f.Syntax is { Kind: SyntaxKind.Script, Exported: true }) {
            Error("T047", clauses[0].Span, new($"{FunctionSymbol.Said(f.Name)} is called from outside, where nothing can prove a fact") { Help = "Check its arguments in the body." }, Stand(clauses[0].Span, ""));
            return;
        }
        var sites = new List<Span>();
        var facts = Declared(clauses, f.Parameters, result, sites: sites);
        // A function that nothing can call is refused here, where its comparisons stand, and not at each call that fails to prove them.
        var asked = Enumerable.Range(0, facts.Count).Where(i => !facts[i].OfResult).ToList();
        if (Never(f, [.. asked.Select(i => facts[i])])) {
            // The fewest that still cannot hold together: one is left out wherever the rest stay impossible without it.
            foreach (var i in asked.ToList()) {
                if (asked.Count > 1 && Never(f, [.. asked.Where(k => k != i).Select(k => facts[k])])) asked.Remove(i);
            }
            var apart = asked.Select(i => (At: sites[i], facts[i].Said)).DistinctBy(a => a.At).OrderBy(a => a.At.Start).ToList();
            var said = apart.Select(a => $"`{a.Said}`").ToList();
            Error("T047", apart[^1].At, new($"No arguments of {FunctionSymbol.Said(f.Name)} satisfy its `where`") {
                Note = apart.Count == 1 ? $"{said[0]} cannot hold for numbers in the ranges of the parameters."
                    : $"{string.Join(", ", said.SkipLast(1))} and {said[^1]} cannot {(apart.Count == 2 ? "both" : "all")} hold for numbers in the ranges of the parameters.",
                Places = [.. apart.SkipLast(1).Select(a => (a.At, "cannot hold together with this"))],
                Help = "Change one of these comparisons, or widen the range of a parameter.",
            }, Stand(clauses[0].Span, ""));
            return;
        }
        f.Facts = f.Facts.Concat(facts).ToArray();
    }

    /// <summary>
    /// Whether no arguments can meet these facts of the parameters of <paramref name="f"/>: together they leave a parameter no number in its range,
    /// or all but one of them prove the opposite of that one, as <c>x &lt; y</c> does of <c>y &lt; x</c>.
    /// </summary>
    bool Never(FunctionSymbol f, IReadOnlyList<Fact> facts) {
        var (outer, of) = (flow, OfParameters(f));
        try {
            flow = new Flow();
            foreach (var fact in facts) Learned(fact, of);
            if (f.Parameters.Any(p => Enumerable.Range(0, p.Type.Leaves.Count()).Any(leaf => PlaceIn(p.Type, leaf) is Ty.Plain { IsWhole: true, Type.IsVector: false } t && flow.Of(new Place(p, leaf, 1, -1, t)).IsEmpty))) {
                return true;
            }
            if (Plants.Has(Plants.OppositeUnasked)) return false;
            for (var k = 0; k < facts.Count; k++) {
                flow = new Flow();
                for (var i = 0; i < facts.Count; i++) {
                    if (i != k) Learned(facts[i], of);
                }
                // A fact says that a sum is at most 0. Among whole numbers and the steps of fixed-point ones, its opposite is that the sum is at least 1.
                if (Holds(new Fact(facts[k].Names.Select(n => n with { Times = -n.Times }).ToArray(), 1 - facts[k].Plus, facts[k].Said), of)) return true;
            }
            return false;
        } finally {
            flow = outer;
        }
    }

    // ---- facts of a struct

    /// <summary>Reads what a struct says of its members. Its start values have to satisfy it, so that memory that begins as they say is right.</summary>
    Seq<Fact> FactsOf(Syntax s, Ty.Record r) {
        var members = r.Members.Select((m, i) => new Variable(m.Name, m.Type, VariableKind.Local, s.Span, i)).ToArray();
        var clauses = s.All(SyntaxKind.Fact).ToList();
        if (members.Any(m => m.Type.IsBroken)) return Seq<Fact>.Empty;
        var facts = Declared(clauses, members, null, true);
        void Mentioned(Syntax at) {
            if (at.Kind == SyntaxKind.Name && r.Find(at.Text) >= 0) {
                notes.Remove(at.Span);  // It was read as a name of its own while the fact was bound.
                Noted(at.Span, r, at.Text, Uses.Reads);
            }
            foreach (var n in at.Nodes) Mentioned(n);
        }
        clauses.ForEach(Mentioned);
        var made = r with { Facts = facts.ToArray() };
        // Where a member has to be given, the values are asked where one is made.
        if (r.Begins && made.Failing(true) is { } wrong) {
            Error("R021", clauses[0].Span, new($"The start values of `{r.Name}` do not satisfy `{wrong.Said}`") { Help = "Give the members defaults that do." }, Stand(clauses[0].Span, ""));
            return Seq<Fact>.Empty;
        }
        return made.Facts;
    }

    // ---- facts of a module's state

    /// <summary>
    /// Reads what a module says of its state fields beside each other, after the <c>}</c> of its <c>state</c>. The start values have to satisfy it. It is
    /// known where `begin`, `tick` or a function that takes the state begins, and proved where they end, return or hand the state on; between those places
    /// the fields may be written one after the other.
    /// </summary>
    void FactsOfState(Syntax block) {
        var clauses = block.Nodes.Where(n => n.Kind == SyntaxKind.Fact).ToList();
        if (clauses.Count == 0) return;
        if (module.Raw) {
            Error("T047", clauses[0].Span, new("The state of a `raw` module can say nothing of its fields") { Note = "Other code may write its memory beside the module's own.", Help = "Ask for it where the fields are read." }, Stand(clauses[0].Span, ""));
            return;
        }
        // In a fact they are names of numbers, as the members of a struct are in its own: no code reads the fields there.
        var fields = module.Fields.Select((f, i) => new Variable(f.Variable.Name, f.Variable.Type, VariableKind.Local, f.Name, i)).ToArray();
        if (fields.Any(v => v.Type.IsBroken)) return;
        var facts = Declared(clauses, fields, null);
        void Mentioned(Syntax at) {
            if (at.Kind == SyntaxKind.Name && fields.Any(f => f.Name == at.Text)) {
                notes.Remove(at.Span);  // It was read as a name of its own while the fact was bound.
                Noted(at.Span, "", "state", at.Text, Uses.Reads);
            }
            foreach (var n in at.Nodes) Mentioned(n);
        }
        clauses.ForEach(Mentioned);
        // A field that is a number is written by name, or through the state as a whole: both are seen. A member of a struct can be written through a reference to the struct.
        if (facts.FirstOrDefault(f => f.Names.Any(n => n.Leaf != 0 || n.Lane >= 0 || fields[n.Of].Type is not Ty.Plain)) is { } inner) {
            Error("T047", clauses[0].Span, new($"The state says something of whole fields that are numbers, and `{inner.Said}` names a part of one") { Help = "Say it of a struct's members after the struct, or keep the numbers as fields of their own." }, Stand(clauses[0].Span, ""));
            return;
        }
        if (facts.FirstOrDefault(f => !f.Holds(n => Literals.Value(fields[n.Of].Type.Leaves.ElementAt(n.Leaf).Element, module.Fields[n.Of].Default[n.Leaf][0]))) is { } wrong) {
            Error("R021", clauses[0].Span, new($"The start values of the state do not satisfy `{wrong.Said}`") { Help = "Give the fields start values that do." }, Stand(clauses[0].Span, ""));
            return;
        }
        module.StateFacts = facts.ToArray();
    }

    /// <summary>The parameter through which a function has its module's state, where the state says something of its fields.</summary>
    Variable? StateOf(FunctionSymbol f) => module.StateFacts.Count == 0 ? null : f.Parameters.FirstOrDefault(p => module.IsState(p.Type));

    /// <summary>Whether what the state says names this field.</summary>
    bool StateNames(Variable field) => module.StateFacts.Any(f => f.Names.Any(n => module.Fields[n.Of].Variable == field));

    /// <summary>The fields as they are now: by their names, or behind a reference to the state.</summary>
    Func<int, Expr?> StateNow(Expr? own) {
        if (own is null) return i => ReadPlace(Whole(module.Fields[i].Variable));
        var state = (Ty.Record)((Ty.Ref)own.Type).Target;
        return i => MemberOf(Through(state, own, false), state, i);
    }

    void StateKnown(Variable? own) => StateKnown(own is null ? null : (Expr)new Read(Whole(own)));
    void StateKept(Span at, string when, Variable? own) => StateKept(at, when, own is null ? null : (Expr)new Read(Whole(own)));

    /// <summary>
    /// Whether what the state says is proved here of the state that this function has behind a reference, or this place is never reached.
    /// False for code that has its state by name, where a write keeps what is known of the other fields.
    /// </summary>
    bool StateStands() => where == Where.Function && StateOf(current) is { } own && (flow.Dead || module.StateFacts.All(f => Holds(f, StateNow(new Read(Whole(own))))));

    /// <summary>Takes what the state says as known, here.</summary>
    void StateKnown(Expr? own) {
        if (module.StateFacts.Count == 0) return;
        var now = StateNow(own);
        foreach (var fact in module.StateFacts) Learned(fact, now);
    }

    /// <summary>Proves what the state says, here, or refuses.</summary>
    void StateKept(Span at, string when, Expr? own = null) {
        if (module.StateFacts.Count == 0) return;
        var now = StateNow(own);
        foreach (var fact in module.StateFacts) {
            if (Holds(fact, now)) continue;
            Error("R021", at, new($"Cannot prove `{fact.Said}` of the state {when}") {
                Note = "The fields may be written one after the other. Here the module's other code, and the next tick, take what the state says for granted.",
                Help = "Write the fields so that it holds again, or ask for it first with an `if`.",
            }, Stand(at, ""));
            return;
        }
    }

    /// <summary>Finds a struct in <paramref name="type"/> that begins as its own facts forbid, the fact, and the value of an enum that carries it.</summary>
    static (Ty.Record Of, Fact Wrong, string? In)? Unmet(Ty type) => type switch {
        Ty.Record r => r.Failing(true) is { } wrong ? (r, wrong, null) : r.Members.Where(m => m.Start is null).Select(m => Unmet(m.Type)).FirstOrDefault(x => x is not null),
        Ty.Array a => Unmet(a.Element),
        // An enum begins as zeros, and those are a value of it, with zeros for what it carries.
        Ty.Enum { Set: false } e when e.Values.FirstOrDefault(v => v.Number.IsZero) is { Of: Ty.Record r } first && r.Failing(false) is { } wrong => (r, wrong, $"{e.Name}.{first.Name}"),
        _ => null,
    };

    Expr Broken(Span at, Ty.Record r, Fact fact, string? member, Edit fix) => Bad("R021", at, new($"Cannot prove `{fact.Said}` of `{r.Name}`{(member is null ? "" : $" after `{member}` is written")}") {
        Note = member is null ? null : $"It has to hold after each write. To change more than one member, write them together.",
        Help = member is null ? "Ask for it first with an `if`, or give the value an `else`." : $"Assign the whole struct, as `{r.Name}({string.Join(", ", r.Members.Select(m => $"{m.Name} = ..."))})`, or ask for it first with an `if`.",
    }, fix);

    /// <summary>What a struct says of the member that is read, beside the others: it holds in every value of the struct, whatever has been written since.</summary>
    Expr Told(Ty.Record r, int member, Func<int, Expr> read) {
        var value = read(member);
        var facts = r.Facts.Where(f => f.Names.Any(n => n.Of == member)).ToList();
        if (facts.Count == 0 || value.Type.IsUnknown) return value;
        foreach (var fact in facts) Learned(fact, i => i == member ? value : read(i));
        return read(member);
    }

    /// <summary>Whether a write of <paramref name="value"/>, which is written as <paramref name="right"/>, to <paramref name="left"/> leaves standing what its struct says.</summary>
    bool Keeps(Syntax left, Syntax right, Expr value) {
        var statement = new Span(left.Span.Start, right.Span.End);
        if (left is not { Kind: SyntaxKind.Select, Nodes.Count: > 0 } || left.Token(TokenKind.Name) is not { } name || Quietly(left.Nodes[0], null) is not { } owner) return true;
        // A write of one lane is a write of the member, with the other lanes as they are.
        if (owner.Type is Ty.Plain { Type: { IsVector: true } vector } && left.Nodes[0] is { Kind: SyntaxKind.Select, Nodes.Count: > 0 } of && of.Token(TokenKind.Name) is { } whole && "xyzw".IndexOf(left.TextOf(name)[0]) is >= 0 and var lane && lane < vector.Lanes) {
            value = new Build(owner.Type, Enumerable.Range(0, vector.Lanes).Select(i => i == lane ? value : LaneOf(owner, i) ?? UnknownValue).ToArray());
            (left, name) = (of, whole);
            owner = Quietly(of.Nodes[0], null);
        }
        if (owner is not { Type: Ty.Record { Facts.Count: > 0 } r }) return true;
        var member = r.Find(left.TextOf(name));
        // In a raw module others may write beside this one, so nothing is known there of the members that stay, and the struct is written whole.
        if (!r.Facts.Any(f => f.Names.Any(n => n.Of == member))) return true;
        Expr Now(int i) => MemberOf(owner, r, i);
        foreach (var fact in r.Facts) Learned(fact, Now);
        foreach (var fact in r.Facts.Where(f => f.Names.Any(n => n.Of == member))) {
            if (Holds(Plants.Has(Plants.MemberShort) ? fact with { Plus = fact.Plus - 1 } : fact, i => i == member ? value : Now(i))) continue;
            Broken(left.Span, r, fact, left.Text, Stand(statement, ""));
            return false;
        }
        return true;
    }

    /// <summary>The type of one leaf of a value, where it is a number or the length of a view.</summary>
    static Ty? PlaceIn(Ty type, int leaf) {
        while (type is Ty.Record r) {
            var i = 0;
            for (int count; i < r.Members.Count && leaf >= (count = r.Members[i].Type.Leaves.Count()); i++) leaf -= count;
            if (i == r.Members.Count) return null;
            type = r.Members[i].Type;
        }
        return type is Ty.View { Count: null } ? leaf == 1 ? Ty.U64 : null : leaf == 0 && type is Ty.Plain ? type : null;
    }

    /// <summary>
    /// Two numbers that are compared, as whole numbers of the steps that they are kept in; whole numbers as they are. Null where one of them is not made of
    /// names and constants, or the two count different steps.
    /// </summary>
    /// <param name="stored">Whether they are what a place holds, where a sum stops at the ends of its type. In a comparison it is exact.</param>
    static (Expr, Expr)? InSteps(Expr a, Expr b, bool stored = false) => a.Type.Pir is not { } t || b.Type.Pir is not { } u ? null
        : !t.IsFixed && !u.IsFixed ? (a, b)
        : (t.IsFixed ? t.Element : u.Element) is var of && (!t.IsFixed || !u.IsFixed || t.Element == u.Element) && Steps(a, of, stored) is { } x && Steps(b, of, stored) is { } y ? (x, y) : null;

    /// <summary>A number of fixed-point type <paramref name="of"/>, as the whole number of steps that it is exactly, or null.</summary>
    static Expr? Steps(Expr e, PType of, bool stored) {
        if (e.Type.Pir is { IsVector: true } or null) return null;
        var scale = Fixed.Scale(of.Kind);
        return Unled(e) switch {
            Literal l when l.Type.Pir!.IsFixed => !stored && l.Exact is { } plan && !(plan.At(scale) is var at && at.Low == at.High && plan.To(scale).D.IsOne) ? null : Constant(Ty.I64, l.Range.Low),
            Literal l when l.Type.Pir!.IsInt => Constant(Ty.I128, l.Range.Low * scale),
            Read or MemoryRead or Sampled when e.Type.Pir is { IsFixed: true } own && own == of && TermOf(e) is not null => new Cast(Ty.I64, ConvertOp.Raw, e) { Range = e.Range },
            Cast { Op: ConvertOp.Convert, A: { Type.Pir: { IsInt: true, IsVector: false } } n } when n.Range.Through(x => x * scale).Within(Range.Of(of)) => Exactly(Arith.Mul, n, Constant(Ty.I128, scale)),
            Cast { Op: ConvertOp.Raw, A: { Type: Ty.Plain { IsWhole: true, Type.IsVector: false } } n } when n.Range.Low > long.MinValue => n,
            Limit l when l.Type.Pir == of && Steps(l.X, of, stored) is { } x && Steps(l.Low, of, stored) is { } low && Steps(l.High, of, stored) is { } high => new Limit(Ty.I128, In(x, Ty.I128), In(low, Ty.I128), In(high, Ty.I128)) { Range = l.Range },
            Operate { Op: Arith.Min or Arith.Max } o when o.Type.Pir == of && Steps(o.A, of, stored) is { } a && Steps(o.B, of, stored) is { } b => Exactly(o.Op, a, b),
            Operate { Op: Arith.Add or Arith.Sub } o when o.Type.Pir == of && Steps(o.A, of, false) is { } a && Steps(o.B, of, false) is { } b => Summed(o.Op, a, b),
            _ => null,
        };

        Expr? Summed(Arith op, Expr a, Expr b) {
            var made = Exactly(op, a, b);
            // The formula can know more of the sum than its two parts do.
            if (e.Exact is { } plan) made = made with { Range = made.Range.Meet(plan.At(scale)) };
            var (full, whole) = (Range.Of(of), Range.Of(PType.Of(Kind.I64)));
            return made.Range.Within(full) || (!stored || Plants.Has(Plants.SumUnstopped)) && e.Exact is not null ? made
                : a.Range.Within(whole) && b.Range.Within(whole) ? new Operate(Ty.I64, op, Mode.Sat, In(a, Ty.I64), In(b, Ty.I64)) { Range = made.Range.Saturate(full) } : null;
        }
    }

    /// <summary>One leaf of a value, or null where it has no name and is not a number itself.</summary>
    Expr? LeafOf(Expr e, int leaf) {
        while (e is Build { Type: Ty.Record r, Parts: var parts }) {
            var i = 0;
            for (int count; leaf >= (count = r.Members[i].Type.Leaves.Count()); i++) leaf -= count;
            e = parts[i];
        }
        return e.Type is Ty.View ? leaf == 1 ? LengthOf(e) : null
            : e.Type is Ty.Plain ? leaf == 0 ? e : null
            : e is MemoryRead { Viewed: true, Type: Ty.Record there } m ? MemberLeaf(there, m, leaf)
            : e is Read { Place: var p } && PlaceIn(e.Type, leaf) is { } type ? ReadPlace(new Place(p.Root, p.Leaf + leaf, 1, -1, type)) : null;
    }

    Expr? MemberLeaf(Ty.Record r, MemoryRead m, int leaf) {
        var i = 0;
        for (int count; i < r.Members.Count && leaf >= (count = r.Members[i].Type.Leaves.Count()); i++) leaf -= count;
        return i < r.Members.Count ? LeafOf(MemberOf(m, r, i), leaf) : null;
    }

    static Func<int, Expr?> With(Func<int, Expr?> parameters, Expr? result) => i => i < 0 ? result : parameters(i);
    Func<int, Expr?> OfParameters(FunctionSymbol f) => i => i < 0 ? null : ReadPlace(Whole(f.Parameters[i]));
    static Func<int, Expr?> OfArguments(Seq<Expr> args) => i => i < 0 ? null : args[i];

    /// <summary>A fact about these values, as <c>A + Plus &lt;= B</c>, or null where one of them cannot be named.</summary>
    /// <param name="run">Whether they are worked out in a test, from what is stored, and not only proved from their parts.</param>
    (Expr A, BigInteger Plus, Expr B)? Sides(Fact fact, Func<int, Expr?> of, bool run = false) {
        Expr? a = null, b = null;
        foreach (var n in fact.Names) {
            if (PartOf(n, of, run) is not { } part) return null;
            var times = Math.Abs(n.Times);
            var one = times == 1 ? part : Exactly(Arith.Mul, part, Constant(Ty.I128, times));
            if (n.Times > 0) a = a is null ? one : Exactly(Arith.Add, a, one);
            else b = b is null ? one : Exactly(Arith.Add, b, one);
        }
        return (a ?? Constant(Ty.I128, 0), fact.Plus, b ?? Constant(Ty.I128, 0));
    }

    /// <summary>The number that a fact names, whole or in steps.</summary>
    Expr? PartOf(FactName n, Func<int, Expr?> of, bool run = false) {
        if (of(n.Of) is not { } whole || LeafOf(whole, n.Leaf) is not { } leaf || LaneOf(leaf, n.Lane) is not { } part) return null;
        return part.Type is Ty.Plain { IsWhole: true } ? part : part.Type.Pir is not { IsFixed: true } own ? null : run ? new Cast(Ty.I64, ConvertOp.Raw, part) { Range = part.Range } : Steps(part, own, true);
    }

    Expr? LaneOf(Expr leaf, int lane) => lane < 0 ? leaf : leaf.Type is not Ty.Plain { Type.IsVector: true } v ? null : leaf switch {
        Build { Parts: var parts } when parts.Count == v.Type.Lanes => parts[lane],
        Literal or Read => Part(leaf, v.Lane, 0, 1, lane),
        MemoryRead { Viewed: true } m => LaneRead(m, v.Lane, lane, default),
        Sampled { Source: { } place } => Unlisted(() => ShownAt(default, default, LaneIn(place, lane))),
        Operate { Op: Arith.Add or Arith.Sub or Arith.Min or Arith.Max } o when (o.A.Type.Pir is { IsVector: true } ? LaneOf(o.A, lane) : o.A) is { } a && (o.B.Type.Pir is { IsVector: true } ? LaneOf(o.B, lane) : o.B) is { } b => new Operate(v.Lane, o.Op, o.Mode, a, b) { Range = o.Range },
        _ => null,
    };

    /// <summary>The first of the signed types that holds all of these, or the widest.</summary>
    static Ty Holding(params Range[] all) => new[] { Ty.I64, Ty.I128 }.FirstOrDefault(t => all.All(r => r.Within(Range.Of(t.Pir!)))) ?? Ty.I256;

    /// <summary>An operation in a type that holds its result, whatever the operands.</summary>
    static Operate Exactly(Arith op, Expr a, Expr b) {
        var range = Range.Arith(op, a.Range, b.Range);
        var type = Holding(a.Range, b.Range, range);
        return new(type, op, Mode.Proved, In(a, type), In(b, type)) { Range = range };
    }

    bool Holds(Fact fact, Func<int, Expr?> of) => Sides(fact, of) is var (a, plus, b) && Proves(a, plus, b);

    /// <summary>Takes a fact as known: what it says of the names beside each other, and what that leaves of the range of each.</summary>
    void Learned(Fact fact, Func<int, Expr?> of) {
        if (Sides(fact, of) is not var (a, plus, b)) return;
        Learn(a, Plants.Has(Plants.FactShort) ? plus + 1 : plus, b);
        foreach (var n in fact.Names.Where(n => Math.Abs(n.Times) == 1)) {
            var rest = fact.Names.Where(x => x != n).Aggregate(fact.Plus, (sum, x) => PartOf(x, of)!.Range is var r ? sum + x.Times * (x.Times > 0 ? r.Low : r.High) : sum);
            Refine(LaneOf(LeafOf(of(n.Of)!, n.Leaf)!, n.Lane)!, n.Times > 0 ? new(Range.Any.Low, -rest) : new(rest, Range.Any.High));
        }
    }

    /// <summary>Proves what a function asks of its arguments, takes the <c>else</c> of the call where one fails, or refuses the call.</summary>
    bool Satisfies(Syntax call, string name, Seq<Fact> facts, Seq<Expr> args) {
        // The arguments are handed over before a block of this call runs, so they are held to what was known then.
        var (outer, there) = (flow, atCall);
        atCall = null;
        flow = there ?? flow;
        var right = Satisfied(call, name, facts, args);
        flow = outer;
        return right;
    }

    bool Satisfied(Syntax call, string name, Seq<Fact> facts, Seq<Expr> args) {
        foreach (var fact in facts.Where(f => !f.OfResult)) {
            var of = OfArguments(args);
            if (Holds(fact, of)) continue;
            if (Otherwise(fact, of)) continue;
            var given = ArgumentsOf(call);
            var seen = fact.Names.Where(n => given.Count == args.Count && args[n.Of] is { Type: Ty.Plain } and not Literal && given[n.Of].Value.Text.Length <= 40).Select(n => $"`{given[n.Of].Value.Text}` is {Said(args[n.Of])}").Distinct().ToList();
            Error("R020", call.Span, new($"Cannot prove `{fact.Said}`, which {FunctionSymbol.Said(name)} needs") {
                Note = seen.Count == 0 ? null : $"Here {string.Join(" and ", seen)}.",
                Help = where == Where.Shader ? "Ask for it first with an `if`." : "Ask for it first with an `if`, or give the call an `else`.",
            }, Stand(call.Span, "0"));
            return false;
        }
        return true;
    }

    /// <summary>Takes the active <c>else</c> where a fact does not hold; false where there is none to take.</summary>
    bool Otherwise(Fact fact, Func<int, Expr?> of) {
        if (failing is null || where == Where.Shader || Asked(fact, of) is not { } holds) return false;
        asked = true;
        Fail(holds);
        Learned(fact, of);
        return true;
    }

    /// <summary>Asks a fact while the program runs, or null where it cannot be asked.</summary>
    Comparison? Asked(Fact fact, Func<int, Expr?> of) {
        return Sides(fact, of, true) is not var (a, plus, b) ? null : plus.IsZero && a.Type.Bare == b.Type.Bare ? new Comparison(Cmp.Le, a, b) : Over(a, plus, b);

        static Comparison Over(Expr a, BigInteger plus, Expr b) {
            var more = plus.IsZero ? a : Exactly(Arith.Add, a, Constant(Ty.I128, plus));
            var type = Holding(more.Range, b.Range);
            return new(Cmp.Le, In(more, type), In(b, type));
        }
    }

    /// <summary>What an optional result of a call will be known to satisfy once it is there.</summary>
    readonly Dictionary<Expr, (Seq<Fact> Facts, Func<int, Expr?> Of)> ending = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gives the result of a call what its function says of it.</summary>
    Expr Ending(Invoke call, Seq<Fact> facts, Seq<Expr> args) {
        // Calls receiving `&state` may write the field that an argument was read from.
        static bool InState(Expr e) => e is Read { Place.Root.Kind: VariableKind.State } || Escapes.Children(e).Any(InState);
        // So does a block with a variable that an argument was read from: the fact speaks of what it was.
        var blocks = args.OfType<Handed>().Select(Stores).ToList();
        bool Changed(Expr e) => e is Read { Place.Root: var v } && blocks.Any(b => b.Named.Contains(v)) || Escapes.Children(e).Any(Changed);
        var writes = args.Any(a => a is OwnState) || blocks.Any(b => b.State);
        var known = facts.Where(f => f.OfResult && f.Names.Where(n => n.Of >= 0).All(n => PartOf(n, OfArguments(args)) is { } part && !(writes && InState(part)) && (blocks.Count == 0 || Plants.Has(Plants.BlockUnseen) || !Changed(part)))
            && f.Names.Where(n => n.Of >= 0).Any(n => PartOf(n, OfArguments(args)) is { } part && (Terms(part) is not null || part.Range.High < part.Type.Domain.High || part.Range.Low > part.Type.Domain.Low))
            || f.OfResult && f.Names.All(n => n.Of < 0)).ToArray();
        if (bare || known.Length == 0) return call;
        if (call.Type is Ty.Maybe) {
            ending.Add(call, (known, OfArguments(args)));
            return call;
        }
        var (store, name) = Keep(call);
        return After(store, Known(name, known, OfArguments(args)));
    }

    /// <summary>Takes facts about a result as known, and gives it back with what they leave of its range.</summary>
    Expr Known(Expr result, Seq<Fact> facts, Func<int, Expr?> of) {
        foreach (var f in facts) Learned(f, With(of, result));
        return result is Read { Place: var p } ? ReadPlace(p) : result;
    }

    /// <summary>Whether what a callee says of its optional result gives all that the current function says of its own.</summary>
    bool Passes(Expr answer, Ty of) {
        var (outer, here) = (flow, current.Facts.Where(f => f.OfResult).ToArray());
        if (here.Length == 0) return true;
        if (!ending.TryGetValue(answer, out var known)) return false;
        flow = flow.Clone();
        var result = Known(ReadPlace(Whole(new Variable(ResultName, of, VariableKind.Local, current.Syntax.Span))), known.Facts, known.Of);
        var all = here.All(f => Holds(f, With(OfParameters(current), result)));
        flow = outer;
        return all;
    }

    /// <summary>Proves what the function says of its result, in what it returns. Short <c>clamp</c> stops at an end that is a name.</summary>
    Expr AtEnd(Expr value, Ty result, Syntax node) {
        foreach (var fact in current.Facts.Where(f => f.OfResult)) {
            if (value.Type.IsUnknown) return value;
            var of = With(OfParameters(current), value);
            if (Holds(fact, of)) continue;
            // `result` at most a name, less 1 where the end is left out.
            var end = fact.Names is [{ Of: -1, Leaf: 0, Times: 1, Lane: < 0 }, { Times: -1 } last] && result.Pir is { IsInt: true } ? last : (FactName?)null;
            if (end is not { } at || Sides(fact, of) is not var (_, more, stop) || more != 0 && more != 1 || stop.Type.Bare != new Ty.Plain(result.Pir!)) {
                return Bad("R020", node.Span, new($"Cannot prove `{fact.Said}` of {Quoted(node.Text, "what is returned")}, which {FunctionSymbol.Said(current.Name)} promises") {
                    Note = value.Type is Ty.Plain ? $"The inferred range is {Said(value)}." : null,
                    Help = "Ask for it first with an `if`, or take the promise out of the `where`.",
                }, Stand(node.Span, Zero(current.Result)));
            }
            var low = result.Domain.Low;
            var room = Proves(Constant(new Ty.Plain(result.Pir!), low), more, stop);
            if (room && ShortClamp(Ungroup(node))) {
                var type = new Ty.Plain(result.Pir!);
                var high = more.IsZero ? stop : new Operate(type, Arith.Sub, Mode.Proved, stop, Constant(type, 1)) { Range = new(low, stop.Range.High - 1) };
                value = new Operate(type, Arith.Min, Mode.Proved, value, high) { Range = Range.Arith(Arith.Min, value.Range, high.Range) };
                continue;
            }
            var name = current.Parameters[at.Of].Name;
            var said = (current.Parameters[at.Of].Type is Ty.View ? $"length({name})" : name) + (more.IsZero ? "" : " - 1");
            return Bad("R015", node.Span, new($"Cannot prove that {Quoted(node.Text, "this result")} is in the range `{low}..={said}`") {
                    Note = $"The inferred range is {Said(value)}.{(room ? "" : $" The declared range `{low}..={said}` may be empty.")}",
                    Help = room ? "Use `clamp(...)` to clamp the result to the range, or guard the return with `if`." : "Ensure the range is nonempty, or make the result optional and return `none` for an empty range.",
                },
                room ? Stand(node.Span, $"clamp({node.Text})") : current.Result is Ty.Maybe ? Stand(node.Span, "none") : Stand(ResultNode(current.Syntax)!.Value.Span, $"{new Ty.Plain(result.Pir!)}"));
        }
        return value;
    }
}
