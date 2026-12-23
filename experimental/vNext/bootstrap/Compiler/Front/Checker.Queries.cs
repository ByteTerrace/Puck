using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// `count`, `sum`, `any`, `all`, `min` and `max` of a loop: `sum(for b in boats where b.moored { b.cargo })`. The loop is
// bound as a `for` statement whose body adds the value of each into a local, which is the answer.
public sealed partial class Checker {
    /// <summary>What a query's loop does with each value, and the local that it adds into once the type of the values is known.</summary>
    sealed class Folding(string op, Syntax loop) {
        public string Op { get; } = op;
        public Syntax Loop { get; } = loop;
        public Syntax Body => Loop.Nodes[^1];
        public Variable? Into, Seen;
        /// <summary>The range of the values, joined over each time the body was checked.</summary>
        public Range? Each;
    }

    /// <summary>The query whose loop body is being checked, or null.</summary>
    Folding? folding;

    static readonly string[] Reducers = ["count", "sum", "any", "all", "min", "max"];

    /// <summary>The answer of a query, or null if <paramref name="s"/> is no call of a reducer with a loop.</summary>
    Expr? Query(Syntax s) {
        if (s.Nodes is not [{ Kind: SyntaxKind.Name } callee, { Kind: SyntaxKind.Arguments, Nodes: [{ Kind: SyntaxKind.Argument, Nodes: [{ Kind: SyntaxKind.For } loop] }] }]
            || !Reducers.Contains(callee.Text)) return null;
        if (where is Where.Shader or Where.Constant) {
            return Bad("E002", s.Span, new($"`{callee.Text}` of a loop runs in a function or a tick") { Help = "Write the loop in a function, and call that." }, Stand(s.Span, "0"));
        }
        var f = new Folding(callee.Text, loop);
        if (f.Op == "count" && f.Body.Nodes.Count > 0 || f.Op == "all" && f.Body.Nodes.Count == 0) {
            return Bad("T018", f.Body.Span, new(f.Op == "count" ? "`count` counts the steps that `where` picks, and takes no block" : "`all` needs a block that says what holds of each") {
                Help = f.Op == "count" ? "Put the test after `where`." : "Write the test in a block, as in `all(for d in depths { d > 0 })`.",
            }, Stand(f.Body.Span, ""));
        }
        // A check in the loop is a step of it, and does not go ahead of the loop to an `else` that stands around the query.
        var (outer, own, around) = (folding, before, (ahead, failing, fallback, asked));
        (folding, before) = (f, null);
        (ahead, failing, fallback) = (null, null, null);
        var statement = For(loop, current.Result);
        // What a loop leaves to come before it, as its end worked out once, comes before it here too.
        var first = before ?? [];
        (folding, before) = (outer, own);
        (ahead, failing, fallback, asked) = around;
        if (statement is null || f.Into is null) return UnknownValue;
        // The most steps: an answer cannot have more in it than that.
        var turns = Bounded(statement);
        flow.Assign(f.Into);
        if (f.Seen is not null) flow.Assign(f.Seen);
        Expr into = new Read(Whole(f.Into)) { Range = f.Into.Type.Domain };
        switch (f.Op) {
            case "count":
                into = into with { Range = new(0, turns) };
                break;
            case "sum" when f.Into.Type.Pir is { IsInt: true } || f.Into.Type.Pir is { IsFixed: true }: {
                var each = f.Each ?? f.Into.Type.Domain;
                var scale = f.Into.Type.Pir!.IsFixed ? Formats.Fixed.Scale(f.Into.Type.Pir.Kind) : BigInteger.One;
                var reach = new Range(BigInteger.Min(0, turns * each.Low), BigInteger.Max(0, turns * each.High));
                if (!reach.Within(Range.Of(f.Into.Type.Pir))) {
                    return Bad("R001", s.Span, new($"A sum of up to {turns} values may leave `{f.Into.Type.Bare}`") {
                        Note = $"Each value lies in `{each.Low / scale}..={each.High / scale}`.",
                        Help = "Convert each value to a wider type in the block, as in `{ u64(b.cargo) }`.",
                    }, Stand(s.Span, "0"));
                }
                into = into with { Range = reach };
                break;
            }
            case "min" or "max":
                into = new Build(new Ty.Maybe(f.Into.Type), [into, new Read(Whole(f.Seen!))]);
                break;
        }
        var start = f.Op switch { "count" => Constant(Ty.U32, 0), "any" => Constant(Ty.Bool, 0), "all" => Constant(Ty.Bool, 1), _ => Constant(f.Into.Type.Bare, 0) };
        Statement[] steps = [.. first, new Store(Whole(f.Into), start), .. f.Seen is null ? [] : new[] { new Store(Whole(f.Seen), Constant(Ty.Bool, 0)) }, statement];
        return new Sequence(steps, into) { Range = into.Range };

        static BigInteger Bounded(Statement s) => s switch {
            Count c => c.Bound, Repeat r => r.Bound, Do { Call: Sequence q } => q.First.Select(Bounded).FirstOrDefault(n => n > 0),
            Branch b => b.Then.Concat(b.Else).Select(Bounded).FirstOrDefault(n => n > 0), _ => 0,
        };
    }

    /// <summary>The body of a query's loop: the value of each step, where `where` picks it, added into the answer.</summary>
    Seq<Statement> Fold(Folding f) {
        var picks = f.Loop.Child(SyntaxKind.Where) is { Nodes: [var test] } ? Fit(test, Ty.Bool) : null;
        var outer = flow;
        flow = flow.Clone();
        if (picks is not null) Narrow(picks, true);
        Expr? value = null;
        if (f.Op != "count" && !(f.Op == "any" && f.Body.Nodes.Count == 0)) {
            if (f.Body.Nodes is [{ Kind: SyntaxKind.Value, Nodes: [var written] }]) {
                value = f.Op is "any" or "all" ? Fit(written, Ty.Bool) : Bind(written, f.Into?.Type);
            } else if (f.Body.Nodes.Count == 0 && f.Loop.Token(TokenKind.Name, f.Loop.Token(TokenKind.OpenParen) is null ? 1 : 2) is { } name && Find(f.Loop.TextOf(name)) is { } each) {
                value = ReadPlace(Whole(each));  // Without a block, the value is what the loop goes over.
            } else {
                Error("T018", f.Body.Span, new($"The block of `{f.Op}` is one value") { Help = "Work out what it needs before the query, and write the value alone." }, Stand(f.Body.Span, "{ 0 }"));
            }
        }
        flow = outer;
        if (value is { Type.IsUnknown: true }) return [];
        var type = f.Op switch { "count" => Ty.U32, "any" or "all" => Ty.Bool, _ => value!.Type.Bare };
        if (f.Op is "sum" or "min" or "max" && type.Pir is not { IsNumeric: true, IsVector: false, IsFloat: false }) {
            Error("T006", f.Body.Span, new($"`{f.Op}` takes numbers, but the values are `{type}`") { Help = "Give it a number for each step." }, Stand(f.Body.Span, "{ 0 }"));
            return [];
        }
        f.Into ??= new Variable(Unwritten(f.Op, f.Loop), type, VariableKind.Local, f.Loop.Span) { Mutable = true };
        if (f.Op is "min" or "max") f.Seen ??= new Variable(Unwritten("seen", f.Loop), Ty.Bool, VariableKind.Local, f.Loop.Span) { Mutable = true };
        if (value is not null) f.Each = f.Each is { } known ? known.Join(value.Range) : value.Range;
        Expr into = new Read(Whole(f.Into)) { Range = f.Into.Type.Domain };
        // `min` and `max` read the value twice, so it is worked out once.
        Statement? kept = null;
        if (f.Op is "min" or "max" && value is { Eager: false }) (kept, value) = Keep(value) is var (store, name) ? (store, name with { Range = value.Range }) : default;
        List<Statement> adds = f.Op switch {
            "count" => [new Store(Whole(f.Into), new Operate(Ty.U32, Arith.Add, Mode.Wrap, into, Constant(Ty.U32, 1)))],
            "any" => [new Store(Whole(f.Into), value is null ? Constant(Ty.Bool, 1) : new Logic(false, into, value))],
            "all" => [new Store(Whole(f.Into), new Logic(true, into, value!))],
            // Whole numbers wrap, and fixed-point ones stop at the ends as their sums do: where the range of the answer fits its type, neither happens.
            "sum" => [new Store(Whole(f.Into), new Operate(type, Arith.Add, type.Pir!.IsFixed ? Mode.Proved : Mode.Wrap, into, value!))],
            _ => [
                new Store(Whole(f.Into), new Choose(type, new Logic(false, new Apply(Ty.Bool, UnaryOp.Not, new Read(Whole(f.Seen!))),
                    new Comparison(f.Op == "min" ? Cmp.Lt : Cmp.Gt, value!, into)), value!, into)),
                new Store(Whole(f.Seen!), Constant(Ty.Bool, 1)),
            ],
        };
        if (kept is not null) adds.Insert(0, kept);
        return picks is null ? adds.ToArray() : [new Branch(picks, adds.ToArray(), Seq<Statement>.Empty)];
    }
}

// `match` as a value: `let price = match kind { worker { 3 } spear { 5 } bow { 9 } }`. The match is bound as the
// statement that it is, and the last expression of each arm goes into a local that is the value.
public sealed partial class Checker {
    /// <summary>The match whose arms are being checked as a value: the last value of each arm, by its place, and the local that they go into.</summary>
    sealed class Valuing(HashSet<Span> ends, Ty? want) {
        public HashSet<Span> Ends { get; } = ends;
        public Ty? Want { get; set; } = want;
        public Variable? Into;
        public Range? Each;
        /// <summary>What begins the row beside <see cref="Into"/>, if an arm gives a reference to a member (<see cref="NoRow"/>).</summary>
        public Statement? Begin;
    }

    Valuing? valuing;

    /// <summary>The whole value of the statement being checked: only a `match` that stands there may have an arm that leaves.</summary>
    Span? entire;

    /// <summary>The value of a `match` written where a value stands.</summary>
    Expr MatchValue(Syntax s, Ty? want) {
        if (where is Where.Shader or Where.Constant) {
            return Bad("E002", s.Span, new("A `match` is a value in a function or a tick") { Help = "Write it in a function, and call that." }, Stand(s.Span, "0"));
        }
        var arms = s.Nodes.Where(n => n.Kind is SyntaxKind.Arm or SyntaxKind.Otherwise).ToList();
        var ends = new HashSet<Span>();
        foreach (var arm in arms) {
            if (arm.Child(SyntaxKind.Block) is not { } block) continue;
            // A struct: an arm without statements has no last one.
            Syntax? last = block.Nodes.Count > 0 ? block.Nodes[^1] : null;
            switch (last?.Kind) {
                case SyntaxKind.Value: ends.Add(last!.Value.Span); break;
                case SyntaxKind.Return or SyntaxKind.Break or SyntaxKind.Continue: break;
                default:
                    return Bad("T022", block.Span, new("Each arm of a `match` that is a value ends with its value") {
                        Help = "End the arm with the value that the match has there, or leave with `return`.",
                    }, Stand(Span.At(block.Span.End - 1), $" {(want is null ? "0" : Zero(want))} "));
            }
        }
        var (outer, own, alone) = (valuing, before, entire == s.Span);
        var v = new Valuing(ends, want);
        (valuing, before) = (v, null);
        var steps = Match(s, Returns).ToList();
        var first = before ?? [];
        (valuing, before) = (outer, own);
        if (v.Into is null) {
            // A value that an arm gives was refused where it stands.
            return ends.Count > 0 ? UnknownValue : Bad("T022", s.Span, new("No arm of this `match` gives it a value") {
                Help = "End an arm with a value, or let the `match` stand alone as a statement.",
            }, Stand(s.Span, want is null ? "0" : Zero(want)));
        }
        flow.Assign(v.Into);
        var value = new Read(Whole(v.Into)) { Range = v.Each ?? v.Into.Type.Domain };
        List<Statement> all = [.. first, new Declare(v.Into), .. v.Begin is { } begin ? [begin] : Array.Empty<Statement>(), .. steps];
        if (!all.Any(Lowering.MayLeave)) return new Sequence(all.ToArray(), value) { Range = value.Range };
        // What follows an arm that leaves must not run, and only a statement can be passed over: the match runs as one, ahead of this one.
        if (!alone) {
            return Bad("T022", s.Span, new("An arm leaves only from a `match` that is the whole value of its statement") {
                Help = "Give the match a `let` of its own before this statement, and use that name here.",
            }, Stand(s.Span, want is null ? "0" : Zero(want)));
        }
        (this.ahead ?? (before ??= [])).AddRange(all);
        return value;
    }

    /// <summary>The last value of an arm of a `match` that is a value, put into what the match gives.</summary>
    Statement? ArmValue(Valuing v, Syntax s) {
        if (s.Nodes is not [var written]) return null;
        var value = v.Want is null ? Bind(written, null) : Fit(written, v.Want);
        if (value.Type.IsUnknown) return null;
        v.Want ??= value.Type is Ty.Plain p ? p.Bare : value.Type;
        if (value.Type.Bare != v.Want.Bare) value = Fit(written, v.Want);
        v.Into ??= new Variable(Unwritten("match", s), v.Want, VariableKind.Local, s.Span) { Mutable = true };
        v.Each = v.Each is { } known ? known.Join(value.Range) : value.Range;
        var store = new Store(Whole(v.Into), value);
        if (value.Type is not (Ty.Ref or Ty.View { One: true }) || RowOf(value) is not { } row) return store;
        if (v.Begin is null) (v.Begin, several[v.Into]) = NoRow();
        return new Branch(Constant(Ty.Bool, 1), new Statement[] { store, new Store(Whole(several[v.Into]), row) }, Seq<Statement>.Empty);
    }
}
