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

    /// <summary>Reads the <c>where</c> clauses that say facts. A name is a parameter, by its place in <paramref name="names"/>, or the result, as −1.</summary>
    List<Fact> Declared(IEnumerable<Syntax> clauses, IReadOnlyList<Variable> names, Variable? result) {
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
            foreach (var clause in all) {
                Collect(Fit(clause.Nodes[0], Ty.Bool), clause.Nodes[0]);
            }
            (where, current, flow) = outer;
        });
        return facts;

        void Collect(Expr e, Syntax s) {
            if (e.Type.IsUnknown) return;
            while (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) s = s.Nodes[0];
            if (e is Logic { And: true } l && s is { Kind: SyntaxKind.Binary, Nodes.Count: 2 }) {
                Collect(l.A, s.Nodes[0]);
                Collect(l.B, s.Nodes[1]);
                return;
            }
            if (e is not Comparison { Op: not Cmp.Ne } c || Terms(c.A) is not var (few, plus) || Terms(c.B) is not var (more, added)) {
                NoFact(s, new($"A fact compares sums of names and numbers, and {Quoted(s.Text, "this")} is something else") {
                    Help = "Write a comparison such as `taken <= bag`, `start + count <= length(v)` or `result < n`. Join several with `and`.",
                });
                return;
            }
            void Add(IEnumerable<(Term Of, BigInteger Times)> of, BigInteger by) {
                var sum = Sum.Of(of);
                if (sum.Names.Any(n => n.Key.Leaf < 0 || n.Key.Lane >= 0 || PlaceIn(n.Key.Root!.Type, n.Key.Leaf) is not Ty.Plain { IsWhole: true, Type: { IsVector: false, Width: <= 64 } })) {
                    NoFact(s, new($"A fact speaks of whole numbers up to 64 bits, and {Quoted(s.Text, "this")} names another") { Help = "Compare the numbers that it is made from." });
                    return;
                }
                facts.Add(new Fact(sum.Names.Select(n => new FactName(n.Key.Root == result ? -1 : IndexOf(n.Key.Root!), n.Key.Leaf, (long)n.Value)).OrderBy(n => (n.Of, n.Leaf)).ToArray(), by, s.Text));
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
        if (f.Asker is not null || f.Inbound != Convention.Puck) {
            Error("T047", clauses[0].Span, new($"{FunctionSymbol.Said(f.Name)} is called from outside, where nothing can prove a fact") { Help = "Check its arguments in the body." }, Stand(clauses[0].Span, ""));
            return;
        }
        var facts = Declared(clauses, f.Parameters, result);
        // What the ranges alone rule out can never be called.
        var outer = flow;
        flow = new Flow();
        foreach (var fact in facts.Where(x => !x.OfResult)) Learned(fact, OfParameters(f));
        var never = f.Parameters.Any(p => Enumerable.Range(0, p.Type.Leaves.Count()).Any(leaf => PlaceIn(p.Type, leaf) is Ty.Plain { IsWhole: true, Type.IsVector: false } t && flow.Of(new Place(p, leaf, 1, -1, t)).IsEmpty));
        flow = outer;
        if (never) {
            Error("T047", clauses[0].Span, new($"No arguments of {FunctionSymbol.Said(f.Name)} satisfy its `where`") { Help = "Compare it with the ranges of the parameters." }, Stand(clauses[0].Span, ""));
            return;
        }
        f.Facts = f.Facts.Concat(facts).ToArray();
    }

    // ---- facts of a struct

    /// <summary>Reads what a struct says of its members. Its start values have to satisfy it, so that memory that begins as they say is right.</summary>
    Seq<Fact> FactsOf(Syntax s, Ty.Record r) {
        var members = r.Members.Select((m, i) => new Variable(m.Name, m.Type, VariableKind.Local, s.Span, i)).ToArray();
        var clauses = s.All(SyntaxKind.Fact).ToList();
        if (members.Any(m => m.Type.IsBroken)) return Seq<Fact>.Empty;
        var facts = Declared(clauses, members, null);
        if (r.Begins) {
            var starts = r.Members.Select(m => Began(m.Type, new(m.Start ?? m.Type.Starts))).ToArray();
            if (facts.FirstOrDefault(f => !Holds(f, i => starts[i])) is { } wrong) {
                Error("R021", clauses[0].Span, new($"The start values of `{r.Name}` do not satisfy `{wrong.Said}`") { Help = "Give the members defaults that do." }, Stand(clauses[0].Span, ""));
                return Seq<Fact>.Empty;
            }
        }
        return facts.ToArray();
    }

    static bool HoldsFacts(Ty t) => t switch {
        Ty.Record r => r.Facts.Count > 0 || r.Members.Any(m => HoldsFacts(m.Type)), Ty.Array a => HoldsFacts(a.Element), Ty.Maybe m => HoldsFacts(m.Of),
        Ty.Enum e => e.Values.Any(v => v.Of is { } of && HoldsFacts(of)), _ => false,
    };

    /// <summary>Refuses to keep a struct that says facts where a save, a migration or another world could bring a value that nothing has proved.</summary>
    Ty NotKept(Ty type, Span at) {
        Error("T047", at, new($"`{type}` says facts of its members, and cannot stand in `state` or an `input` yet") { Help = "Keep the members apart there, and make the struct where it is used." }, Stand(at, "u32"));
        return Ty.Unknown;
    }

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

    /// <summary>Whether a write of <paramref name="value"/> to <paramref name="left"/>, or the target of that assignment, leaves standing what its struct says.</summary>
    bool Keeps(Syntax left, Expr value) {
        if (left.Kind == SyntaxKind.Assign) left = left.Nodes[0];
        if (left is not { Kind: SyntaxKind.Select, Nodes.Count: > 0 } || left.Token(TokenKind.Name) is not { } name || Quietly(left.Nodes[0], null) is not { Type: Ty.Record { Facts.Count: > 0 } r } owner) return true;
        var member = r.Find(left.TextOf(name));
        if (owner is not (Read or MemoryRead { Viewed: true }) || !r.Facts.Any(f => f.Names.Any(n => n.Of == member))) return true;
        Expr Now(int i) => MemberOf(owner, r, i);
        foreach (var fact in r.Facts) Learned(fact, Now);
        foreach (var fact in r.Facts.Where(f => f.Names.Any(n => n.Of == member))) {
            if (Holds(Plants.Has(Plants.MemberShort) ? fact with { Plus = fact.Plus - 1 } : fact, i => i == member ? value : Now(i))) continue;
            Broken(left.Span, r, fact, left.Text, Stand(left.Span, left.Text));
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
    (Expr A, BigInteger Plus, Expr B)? Sides(Fact fact, Func<int, Expr?> of) {
        Expr? a = null, b = null;
        foreach (var n in fact.Names) {
            if (of(n.Of) is not { } whole || LeafOf(whole, n.Leaf) is not { Type: Ty.Plain { IsWhole: true } } part) return null;
            var times = Math.Abs(n.Times);
            var one = times == 1 ? part : Exactly(Arith.Mul, part, Constant(Ty.I128, times));
            if (n.Times > 0) a = a is null ? one : Exactly(Arith.Add, a, one);
            else b = b is null ? one : Exactly(Arith.Add, b, one);
        }
        return (a ?? Constant(Ty.I128, 0), fact.Plus, b ?? Constant(Ty.I128, 0));
    }

    /// <summary>An operation in a type that holds its result, whatever the operands.</summary>
    static Operate Exactly(Arith op, Expr a, Expr b) {
        var range = Range.Arith(op, a.Range, b.Range);
        var type = new[] { a.Range, b.Range, range }.All(r => r.Within(Range.Of(PType.Of(Kind.I64)))) ? Ty.I64 : Ty.I128;
        return new(type, op, Mode.Proved, In(a, type), In(b, type)) { Range = range };
    }

    bool Holds(Fact fact, Func<int, Expr?> of) => Sides(fact, of) is var (a, plus, b) && Proves(a, plus, b);

    /// <summary>Takes a fact as known: what it says of the names beside each other, and what that leaves of the range of each.</summary>
    void Learned(Fact fact, Func<int, Expr?> of) {
        if (Sides(fact, of) is not var (a, plus, b)) return;
        Learn(a, Plants.Has(Plants.FactShort) ? plus + 1 : plus, b);
        foreach (var n in fact.Names.Where(n => Math.Abs(n.Times) == 1)) {
            var rest = fact.Names.Where(x => x != n).Aggregate(fact.Plus, (sum, x) => LeafOf(of(x.Of)!, x.Leaf)!.Range is var r ? sum + x.Times * (x.Times > 0 ? r.Low : r.High) : sum);
            Refine(LeafOf(of(n.Of)!, n.Leaf)!, n.Times > 0 ? new(Range.Any.Low, -rest) : new(rest, Range.Any.High));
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
        if (failing is null || where == Where.Shader || Sides(fact, of) is not var (a, plus, b)) return false;
        asked = true;
        Fail(plus.IsZero && a.Type.Bare == b.Type.Bare ? new Comparison(Cmp.Le, a, b) : Over(a, plus, b));
        return true;

        static Comparison Over(Expr a, BigInteger plus, Expr b) {
            var more = plus.IsZero ? a : Exactly(Arith.Add, a, Constant(Ty.I128, plus));
            var type = more.Range.Within(Range.Of(PType.Of(Kind.I64))) && b.Range.Within(Range.Of(PType.Of(Kind.I64))) ? Ty.I64 : Ty.I128;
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
        var known = facts.Where(f => f.OfResult && f.Names.Where(n => n.Of >= 0).All(n => LeafOf(args[n.Of], n.Leaf) is { } part && !(writes && InState(part)) && (blocks.Count == 0 || Plants.Has(Plants.BlockUnseen) || !Changed(part)))
            && f.Names.Where(n => n.Of >= 0).Any(n => LeafOf(args[n.Of], n.Leaf) is { } part && (Terms(part) is not null || part.Range.High < part.Type.Domain.High || part.Range.Low > part.Type.Domain.Low))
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
            var end = fact.Names is [{ Of: -1, Leaf: 0, Times: 1 }, { Times: -1 } last] && result.Pir is not null ? last : (FactName?)null;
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
