using System.Numerics;
using Puck.Formats;

namespace Puck.Compiler;

// Behaviour handed to a function (spec/lang.md §4): a parameter of type `fn(a: T) -> R`, and the block that a call gives for it. The callee is
// checked once and knows only the types. The block is checked where it stands, as the body of a loop that runs an unknown number of times,
// and reads and writes the variables around it. `Pir.Versions` puts the two together after linking.
public sealed partial class Checker {
    /// <summary>The <c>loops</c> of the block that is being checked for a behaviour, outside any loop of its own; null elsewhere.</summary>
    int? handing;

    /// <summary>Resolves the type <c>fn(a: T) -&gt; R</c> of a parameter, or returns null for any other type.</summary>
    Ty? Behaving(Syntax s, FunctionSymbol f) {
        if (s.Kind != SyntaxKind.BehaviourType) {
            return null;
        }
        Ty Plain(Syntax type) {
            var made = type.Kind == SyntaxKind.BehaviourType ? NotHere(type) : Type(type);
            if (made is not (Ty.View or Ty.Ref or Ty.Owner or Ty.Table or Ty.Behaviour) && !made.HoldsView && !made.InPlace) return made;
            Error("T045", type.Span, new($"A behaviour cannot take or give `{made}`") {
                Note = "Its parameters and result are values: numbers, vectors, enums and structs without views or arrays.",
                Help = "Pass an index, and read the element in the block.",
            }, Stand(type.Span, "u32"));
            return Ty.Unknown;
        }
        var takes = (s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []).Where(p => p.Nodes.Count > 0 && NameOf(p, 0) is not null).Select(p => (NameOf(p, 0)!, Plain(p.Nodes[^1]))).ToArray();
        var made = new Ty.Behaviour(takes, ResultNode(s) is { } r ? Plain(r) : Ty.None);
        foreach (var type in made.Takes.Select(t => t.Type).Append(made.Gives)) {
            Touch(type, s.Span, f);
        }
        return made;
    }

    /// <summary>Forgets what <paramref name="block"/> may change, however often it runs.</summary>
    void Changed(Syntax block) {
        // The fault planted here forgets all but the variable that the block writes last.
        var last = Plants.Has(Plants.LastKept) && Written(block).LastOrDefault() is { Tree: not null } to && Spot(to) is { Type.Pir.IsFloat: false } p ? (p, flow.Of(p)) : ((Place Of, Range Was)?)null;
        Havoc(block);
        if (last is var (of, was)) flow.Know(of, was);

        static IEnumerable<Syntax> Written(Syntax s) => s.Nodes.SelectMany(Written).Concat(s.Kind == SyntaxKind.Assign && s.Nodes.Count > 0 ? [s.Nodes[0]] : []);
    }

    /// <summary>Refuses the type of a behaviour where no parameter stands.</summary>
    Ty NotHere(Syntax s) {
        Error("T045", s.Span, new($"`{s.Text}` can only be the type of a function's parameter") {
            Note = "Behaviour exists while compiling. No variable, member, result or array holds it.",
            Help = "Hand the behaviour to a function instead of storing it.",
        }, Stand(s.Span, "u32"));
        return Ty.Unknown;
    }

    /// <summary>The behaviour that <paramref name="name"/> stands for here, or null.</summary>
    (Variable Of, Ty.Behaviour Type)? BehaviourIn(string name) => locals.TryGetValue(name, out var v) && v.Type is Ty.Behaviour b ? (v, b) : null;

    /// <summary>Checks a call of what this function was given.</summary>
    Expr BehaviourCall(Syntax s, Variable v, Ty.Behaviour b) {
        var (types, names) = (b.Takes.Select(t => t.Type).ToList(), b.Takes.Select(t => t.Name).ToArray());
        Local(v, s.Nodes[0].Span);
        if (b.IsBroken || !Counted(s, v.Name, types.Count, types, names: names) || !ByName(s, v.Name, names) || Arguments(s, types) is not { } args) {
            return UnknownValue;
        }
        var call = new Invoke(new Callee.Given(v), args);
        flow.Wrote();  // The block may write what a view here shows.
        said[call] = s.Span;
        return call;
    }

    /// <summary>Checks the arguments of a call that gives behaviour: the values first, as they are worked out before the call.</summary>
    Seq<Expr>? Handing(Syntax s, IReadOnlyList<Ty> types) {
        var args = ArgumentsOf(s);
        if (args.FirstOrDefault(a => IsOwnState(a.Value)) is { Node.Tree: not null } state) {
            Bad("T036", state.Node.Span, new("A call cannot take both `&state` and a block") {
                Note = "The block would read and write fields that the callee changes at the same time.",
                Help = "Give the callee what it needs as values, and change the fields in the block.",
            }, Stand(s.Span, ""));
            return null;
        }
        var values = new Expr[args.Count];
        foreach (var (a, i) in args.Select((a, i) => (a, i)).Where(x => types[x.i] is not Ty.Behaviour)) {
            values[i] = Fit(a.Value, types[i]);
        }
        var writes = types.Any(t => t is Ty.Ref || Writable(t));
        foreach (var (a, i) in args.Select((a, i) => (a, i)).Where(x => types[x.i] is Ty.Behaviour)) {
            values[i] = GivenFor(a.Value, (Ty.Behaviour)types[i], a.Name ?? "", s, writes);
        }
        return values.Any(v => v.Type.IsUnknown) ? null : new Seq<Expr>(values);
    }

    /// <summary>Checks what a call gives for the parameter <paramref name="name"/> of type <paramref name="type"/>.</summary>
    /// <param name="writes">Whether the callee may write memory between two runs of the block.</param>
    Expr GivenFor(Syntax s, Ty.Behaviour type, string name, Syntax call, bool writes) {
        if (type.IsBroken) {
            return UnknownValue;
        }
        var callee = call.Nodes[0].Text;
        if (where == Where.Constant) {
            return Bad("T046", s.Span, new("A constant cannot hand over behaviour") { Help = "Put the call in a function, and call that one here." }, Stand(call.Span, "0"));
        }
        if (s.Kind == SyntaxKind.Name && BehaviourIn(s.Text) is var (own, has)) {
            Local(own, s.Span);
            return has.IsBroken ? UnknownValue : Stands(has, type) ? new Handed(type, [], [], own) : Bad("T046", s.Span, new($"`{s.Text}` cannot stand for `{name}` of `{callee}`") {
                Note = $"`{s.Text}` is `{has}`, and `{name}` is `{type}`.",
                Help = "Give a block that calls it with what it needs.",
            }, Stand(s.Span, Block()));
        }
        if (NamedFor(s, type, name, callee) is { } standing) {
            return standing;
        }
        if (s.Kind != SyntaxKind.Handed || s.Child(SyntaxKind.Block) is not { } block) {
            return Bad("T046", s.Span, new($"`{name}` of `{callee}` needs a block or a function") {
                Note = $"Its type is `{type}`.",
                Help = $"Name a function of that type, or write the names of its parameters and a block, as in `{name} = ({string.Join(", ", type.Takes.Select(t => t.Name))}) {{ ... }}`.",
            }, Stand(s.Span, Block()));
        }
        var tokens = Enumerable.Range(0, type.Takes.Count + 1).Select(i => s.Token(TokenKind.Name, i)).OfType<Token>().ToList();
        if (tokens.Count != type.Takes.Count) {
            return Bad("T046", s.Span, new($"The block for `{name}` of `{callee}` needs {type.Takes.Count} {(type.Takes.Count == 1 ? "name" : "names")}") {
                Note = $"The type of `{name}` is `{type}`.",
                Help = $"Begin it with `({string.Join(", ", type.Takes.Select(t => t.Name))})`. Use `_` for one that it does not need.",
            }, Stand(s.Span, Block()));
        }
        if (Leaves(block, false) is { } way) {
            return Bad("T044", way.Span, new($"`{way.Text.Split(' ', '\n')[0]}` cannot leave a block handed to `{callee}`") {
                Note = $"The block runs inside `{callee}`, once for each call of `{name}`.",
                Help = "Put the rest of the block under an `if`.",
            }, Stand(s.Span, Block()));
        }
        var given = tokens.Select((t, i) => new Variable(s.TextOf(t), type.Takes[i].Type, VariableKind.Local, t.Span)).ToArray();
        var all = Accumulators(block);
        Changed(block);
        if (writes) {
            flow.Wrote();
        }
        var outer = (open, showing, tried, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, last, wrapping, alone, statementStart, compound, reached, summing, bare, usual, handing, current.End);
        var kept = asItIs;
        (open, showing, tried, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting) = (false, false, tried || showing, 0, 0, null, null, null, null, Span.At(-1), null, null, null);
        (wrapping, alone, statementStart, compound, reached, summing, bare, usual, handing, current.End, asItIs) = (false, null, null, null, null, false, false, null, loops + 1, null, []);
        var flowBefore = flow;
        flow = flowBefore.Clone();
        flow.Dead = false;  // A `return` counts as left while its value is checked.
        foreach (var v in given.Where(v => v.Name != "_")) {
            Introduce(v);
        }
        foreach (var v in given) {
            flow.Assign(v);
        }
        var (wrong, ends) = (wrongs, false);
        var body = Loop(block, type.Gives, all, -1, () => ends = flow.Dead);
        foreach (var v in given) {
            Retire(v);
        }
        flow = flowBefore;
        (open, showing, tried, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, last, wrapping, alone, statementStart, compound, reached, summing, bare, usual, handing, current.End) = outer;
        asItIs = kept;
        Changed(block);
        Unfollowed(block, all);
        if (type.Gives != Ty.None && !ends && wrong == wrongs) {
            return Bad("A007", Span.At(Math.Max(block.Span.Start, block.Span.End - 1)), new($"The block for `{name}` of `{callee}` can end without a value") {
                Help = $"End it with a `{type.Gives}` on every path.",
            }, Stand(Span.At(block.Span.End - 1), $" {Zero(type.Gives)} "));
        }
        if (alone != call.Span && Changes(body, [.. locals.Values, .. module.Fields.Select(f => f.Variable)])) {
            return Bad("T036", s.Span, new($"A call whose block changes something must stand alone") {
                Note = "The surrounding expression could read a variable before or after the block changes it.",
                Help = "Use the call as a statement, an `if` condition, or the whole right-hand side of `let` or an assignment.",
            }, Stand(s.Span, Block()));
        }
        return new Handed(type, given, body);

        string Block() => $"({string.Join(", ", type.Takes.Select(t => t.Name))}) {{{(type.Gives == Ty.None ? "" : $" {Zero(type.Gives)}")} }}";
    }

    /// <summary>Checks a function named for a behaviour, as a block that only calls it, or returns null where <paramref name="s"/> names none.</summary>
    Expr? NamedFor(Syntax s, Ty.Behaviour type, string name, string callee) {
        // The overload for shaders is asked where the other does not fit.
        var made = s switch {
            { Kind: SyntaxKind.Name } when Find(s.Text) is null => new[] { s.Text, s.Text + FunctionSymbol.Float }.Select(n => functions.GetValueOrDefault(n)).OfType<FunctionSymbol>()
                .Select(f => (Has: new Ty.Behaviour(f.Parameters.Select(p => (p.Name, p.Type)).ToArray(), f.Result), Call: (Func<Callee>)(() => {
                    Noted(s.Span, "", f.Name.Split(FunctionSymbol.Made)[0], null, Uses.Calls);
                    current.Calls.Add((f, s.Span));
                    return new Callee.Local(f);
                }))).ToList(),
            { Kind: SyntaxKind.Select, Nodes: [var of] } when s.Token(TokenKind.Name) is { } member && ModuleNamed(of) && IsImport(of.Text) && doors.To(of.Text) is { } door =>
                new[] { door.Function(s.TextOf(member)), door.FloatForm(s.TextOf(member)) }.OfType<InterfaceExport>().Select(e => (Has: new Ty.Behaviour(e.Parameters.Select((p, i) => (e.Names?[i] ?? "", p)).ToArray(), e.Result),
                    Call: (Func<Callee>)(() => new Callee.Outside(Elsewhere(of.Text, e, member.Span, s.Span))))).ToList(),
            _ => [],
        };
        if (made.Count == 0) {
            return null;
        }
        if (made.FirstOrDefault(m => Stands(m.Has, type)) is not { Has: not null } fits) {
            return made[0].Has.IsBroken ? UnknownValue : Bad("T046", s.Span, new($"`{s.Text}` cannot stand for `{name}` of `{callee}`") {
                Note = $"`{s.Text}` is `{made[0].Has}`, and `{name}` is `{type}`.",
                Help = "Give a block that calls it with what it needs.",
            }, Stand(s.Span, $"({string.Join(", ", type.Takes.Select(t => t.Name))}) {{{(type.Gives == Ty.None ? "" : $" {Zero(type.Gives)}")} }}"));
        }
        var given = type.Takes.Select(t => new Variable(t.Name, t.Type, VariableKind.Local, s.Span)).ToArray();
        var call = new Invoke(fits.Call(), given.Select(v => (Expr)new Read(Whole(v))).ToArray());
        said[call] = s.Span;
        return new Handed(type, given, [type.Gives == Ty.None ? new Do(call) : new Leave(call)]);
    }

    /// <summary>Whether a behaviour of type <paramref name="has"/> can be called where <paramref name="needs"/> is: it takes all that it can be given, and gives no more than is expected.</summary>
    static bool Stands(Ty.Behaviour has, Ty.Behaviour needs) {
        static bool Into(Ty from, Ty to) => from is Ty.Plain a && to is Ty.Plain b ? a.Type == b.Type && a.Domain.Within(b.Domain) : from == to;
        return has.Takes.Count == needs.Takes.Count && needs.Takes.Zip(has.Takes).All(t => Into(t.First.Type, t.Second.Type)) && Into(has.Gives, needs.Gives);
    }

    /// <summary>The first statement in <paramref name="s"/> that would leave the block around it, or null. A block in it is asked for itself.</summary>
    static Syntax? Leaves(Syntax s, bool turning) => s.Kind switch {
        SyntaxKind.Handed => null,
        SyntaxKind.Return or SyntaxKind.Discard => s,
        SyntaxKind.Break or SyntaxKind.Continue => turning ? null : s,
        _ => s.Nodes.Select(n => Leaves(n, turning || s.Kind is SyntaxKind.For or SyntaxKind.While)).FirstOrDefault(n => n is not null),
    };

    /// <summary>
    /// Whether running <paramref name="list"/> can change one of the variables <paramref name="around"/> it, which an expression could read before or
    /// after. What it writes in memory, or by what it was given itself, is as with any function called in an expression.
    /// </summary>
    static bool Changes(IEnumerable<Statement> list, HashSet<Variable> around) {
        bool In(Expr e) => e is Puck.Compiler.OwnState || e is Sequence q && Changes(q.First, around) || e is Handed h && Changes(h.Body, around) || Escapes.Children(e).Any(In);
        return list.Any(s => s switch {
            Store x => around.Contains(x.Place.Root) || In(x.Value), MemoryWrite x => In(x.At) || In(x.Value), Do x => In(x.Call), Leave { Value: { } value } => In(value),
            Branch b => In(b.Condition) || Changes(b.Then, around) || Changes(b.Else, around), Count c => In(c.First) || In(c.Last) || Changes(c.Body, around), Repeat r => In(r.Condition) || Changes(r.Body, around),
            _ => false,
        });
    }

    /// <summary>Whether the statement gives the value of the block for a behaviour, as the last one of each of its ways does.</summary>
    bool Hands(Syntax s, Ty result) => handing == loops && result != Ty.None && s.Nodes.Count > 0
        && (s.Kind == SyntaxKind.Value || s.Kind == SyntaxKind.Call && Quietly(s.Nodes[^1], result is Ty.Maybe ? null : result).Type != Ty.None);
}
