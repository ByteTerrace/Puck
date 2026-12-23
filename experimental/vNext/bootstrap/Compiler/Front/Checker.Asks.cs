using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Checks functions that other worlds can ask for and the inputs that ask for them (<c>spec/lang.md §8</c>).</summary>
/// <remarks>
/// Each place of an asking world's input has one open question, numbered by the tick that asked it, and the deciding world keeps the last
/// answer to each place until its next question. This is the call discipline of Birrell and Nelson, "Implementing
/// Remote Procedure Calls" (1984), and of the slot table in NFSv4.1 (RFC 8881, section 2.10.6): a repeated question is
/// answered again without a second decision, and no separate acknowledgement exists.
/// </remarks>
public sealed partial class Checker {
    const string AskerType = "asker";

    /// <summary>Resolves the type of an <c>asker in 0..n</c> parameter as a ranged <c>u32</c>, or returns null for any other type.</summary>
    Ty? Asker(FunctionSymbol f, Syntax parameter) {
        var said = parameter.Nodes[^1];
        var ranged = said is { Kind: SyntaxKind.RangedType, Nodes: [var number, ..] } && number.Text == AskerType;
        if (!ranged && said.Text != AskerType || module.Declarations.ContainsKey(AskerType)) {
            return null;
        }
        if (!ranged) {
            Error("T035", said.Span, new($"Parameter `{NameOf(parameter, 0)}` of type `asker` has no range") {
                Note = "The range is the number of askers, and each gets one number in it: a world that asks, or each place of its input if that is an array.",
                Help = "Write the number of askers, such as `asker in 0..8`.",
            }, Stand(said.Span, "asker in 0..4"));
            return Ty.Unknown;
        }
        if (Ranged(said, Ty.U32) is not Ty.Plain { Limits: { } limits } type) {
            return Ty.Unknown;
        }
        if (limits.Low != 0 || f.Asker is not null) {
            Error("T035", said.Span, limits.Low != 0 ? new($"Range of `asker` parameter `{NameOf(parameter, 0)}` starts at `{limits.Low}`") { Help = $"Start it at 0: `asker in 0..{limits.High + 1}`." }
                : new($"{FunctionSymbol.Said(f.Name)} has two `asker` parameters") { Help = "Keep one. A question comes from one asker." }, Stand(said.Span, "u32"));
            return Ty.Unknown;
        }
        f.Asker = f.Parameters.Count;
        return type;
    }

    /// <summary>Checks that the module exports <paramref name="f"/>, that it takes the module's state first, and that its other types can cross between worlds.</summary>
    void Askable(FunctionSymbol f) {
        var at = f.Parameters[f.Asker!.Value].Span;
        if (f.Parameters.Skip(1).FirstOrDefault(p => Waiting(p.Type)) is { } waits || Waiting(f.Result)) {
            Error("T036", at, new($"{FunctionSymbol.Said(f.Name)} cannot pass a struct with a script to another world") {
                Note = "A script waits for a tick of its own world.",
                Help = "Pass what the other world needs as members, and start a script there.",
            }, Stand(f.Syntax.Token(TokenKind.Name)!.Value.Span, ""));
            f.Asker = null;
            return;
        }
        if (!f.Exported || f.Names is null || f.Asker == 0 || f.Parameters[0].Type != (OwnState() is { } own ? new Ty.Ref(own) : null)) {
            Error("T036", at, new($"{FunctionSymbol.Said(f.Name)} has an `asker` parameter but cannot be asked for") {
                Note = "Another world asks for an exported function that takes the module's `&State` first and its other arguments by name.",
                Help = $"Write `export fn {f.Name}(own: &State, {f.Parameters[f.Asker.Value].Name}: asker in 0..8, ...)`, or give the parameter another type.",
            }, Stand(at, f.Parameters[f.Asker.Value].Name));
            f.Asker = null;
            return;
        }
        if (!Crosses(f, f.Parameters.Where((_, i) => i != 0 && i != f.Asker))) f.Asker = null;
    }

    /// <summary>Checks an exported script, which other worlds ask for: it belongs to the module, returns something, and that and what it takes can cross between worlds.</summary>
    void Askable(ScriptSymbol s, FunctionSymbol head) {
        var name = s.Syntax.Declared!.Value.Span;
        if (s.Of is { } each) {
            Error("T036", name, new($"Other worlds cannot ask for script `{s.Name}`, which each `{each}` has") { Help = $"Export a script or a function of the module, and start `{s.Name}` there." }, Stand(new Span(s.Syntax.Span.Start, s.Syntax.Span.Start + "export ".Length), ""));
        } else if (head.Result == Ty.None) {
            Error("T036", name, new($"Script `{s.Name}` is exported but returns nothing") {
                Note = "Other worlds ask for it, and its answer tells them that it has ended.",
                Help = "Give it a result, such as `-> bool`.",
            }, Stand(Span.At(s.Syntax.Child(SyntaxKind.Parameters)?.Span.End ?? name.End), " -> bool"));
        } else {
            Crosses(head, head.Parameters.Where((_, i) => i != head.Asker));
        }
    }

    /// <summary>Checks that what a function or script takes from another world and gives back can cross between worlds.</summary>
    bool Crosses(FunctionSymbol f, IEnumerable<Variable> takes) {
        var said = diagnostics.All.Count;
        var wrong = takes.Where(p => !p.Type.IsUnknown && !p.Type.IsKept).Select(p => (p.Type, p.Span, What: $"Parameter `{p.Name}`"))
            .Concat(f.Result != Ty.None && !f.Result.IsBroken && !ModuleInterface.Stored(f.Result).IsKept ? [(f.Result, ResultNode(f.Syntax)!.Value.Span, "Result")] : []).ToList();
        foreach (var (type, span, what) in wrong) {
            Error("T036", span, new($"{what} of type `{type}` cannot cross between worlds") {
                Note = $"Other worlds can ask for {FunctionSymbol.Said(f.Name)}.",
                Help = "Use a number, vector, `bool`, enum or a struct of them without an array.",
            }, Stand(span, "u32"));
        }
        foreach (var p in takes.Where(p => !GoesNameless(p.Type))) {
            Error("T048", p.Span, new($"Parameter `{p.Name}` of type `{p.Type}` cannot cross between worlds without the name that a variant in it holds") {
                Help = "Give the variant a value without a name.",
            }, Stand(p.Span, "u32"));
        }
        if (f.Result.HoldsName) {
            Error("T048", ResultNode(f.Syntax)!.Value.Span, new($"An answer to another world cannot hold the name of a member, as `{f.Result}` does") {
                Note = "It names a member of a population in this world, and there it would name another or nobody.",
                Help = "Answer whether it was done, or with a number that this world knows it by.",
            }, Stand(ResultNode(f.Syntax)!.Value.Span, "bool"));
        }
        return diagnostics.All.Count == said;
    }

    /// <summary>Returns whether an input's type names a function of its own module, alone or as the element of an array.</summary>
    static bool AsksOwn(Syntax of, Syntax? s) => s is { Kind: SyntaxKind.ArrayType, Nodes: [var each, ..] } ? AsksOwn(of, each) : s is { Kind: SyntaxKind.NamedType or SyntaxKind.Name } named && named.Token(TokenKind.Dot) is null
        && of.All(SyntaxKind.Function).Concat(of.All(SyntaxKind.Script)).Any(f => f.Declared is { } n && f.TextOf(n) == named.Text);

    /// <summary>
    /// Returns the type of an input or a <c>stack</c> buffer that asks for a function, such as <c>Tide.cast</c> or <c>[Tide.cast; 40]</c>, or null for any other type.
    /// A function of this module is named without it.
    /// </summary>
    Ty? AsksFor(Syntax? s) {
        if (s is { Kind: SyntaxKind.ArrayType, Nodes: [var each, var length] }) {
            return AsksFor(each) switch { Ty.Record record => Whole(length, "an array's length") is { } n ? Places(record, n, length) : Ty.Unknown, null => null, _ => Ty.Unknown };
        }
        if (s is not { Kind: SyntaxKind.NamedType or SyntaxKind.Select or SyntaxKind.Name } named) {
            return null;
        }
        if (named.Token(TokenKind.Dot) is null) {
            if (scripts.GetValueOrDefault(named.Text) is { Exported: true, Of: null } script) {
                Noted(named.Span, "", script.Name, null, Uses.Types);
                return Line(script);
            }
            if (named.Kind == SyntaxKind.NamedType && scripts.GetValueOrDefault(named.Text) is { Exported: false } inner) {
                Error("T036", named.Span, new($"Other worlds cannot ask for script `{inner.Name}`, which is not exported") {
                    Help = $"Write `export script {inner.Name}(...)` with a result, or give the input another type.",
                }, Stand(named.Span, "u32"));
                return Ty.Unknown;
            }
            if (!functions.TryGetValue(named.Text, out var own) || own.Syntax.Span.Length == 0) {
                return null;
            }
            Noted(named.Span, "", own.Name, null, Uses.Types);
            return own.Asker is null ? NotAsked(named, named.Text, own.Name) : Line(own);
        }
        var from = named.Kind == SyntaxKind.Select ? named.Nodes is [{ Kind: SyntaxKind.Name } left] ? left.Text : null : named.TextOf(named.Token(TokenKind.Name)!.Value);
        if (named.Token(TokenKind.Name, named.Kind == SyntaxKind.Select ? 0 : 1) is not { } member || from is null || !IsImport(from) || doors.To(from) is not { } door || door.Asks(named.TextOf(member)) is not { } line) {
            return null;
        }
        Noted(member.Span, from, named.TextOf(member), null, Uses.Types);
        return line;
    }

    /// <summary>The record of an ask for an askable function of this module, which a world of the same kind decides.</summary>
    static Ty.Record Line(FunctionSymbol own) => ModuleInterface.Asks(own.Name, [.. own.Parameters.Where((_, i) => i != 0 && i != own.Asker).Select(p => (p.Name, p.Type))], own.Result, "");

    static Ty.Record Line(ScriptSymbol own) => ModuleInterface.Asks(own.Name, [.. own.Parameters.Where((_, i) => i != own.Asker).Select(p => (p.Name, p.Type))], own.Result, "");

    Ty Places(Ty.Record record, BigInteger n, Syntax length) {
        if (n >= 1 && n <= Formats.Answer.Most) {
            return new Ty.Array(record, (int)n);
        }
        Error("R008", length.Span, new($"An input cannot ask from {n} places") { Help = $"Use a length from 1 to `{Formats.Answer.Most}`." }, Stand(length.Span, "8"));
        return Ty.Unknown;
    }

    Ty NotAsked(Syntax s, string said, string name) {
        Error("T036", s.Span, new($"Other worlds cannot ask for `{said}`") {
            Note = "An input asks for a function that has a parameter for the number of the asker.",
            Help = $"Give `{name}` one after `&State`, such as `who: asker in 0..8`.",
        }, Stand(s.Span, "u32"));
        return Ty.Unknown;
    }

    /// <summary>Reports a function used as a type where no input asks for it, or returns null if <paramref name="name"/> is no function.</summary>
    Ty? NotAType(Doors.Door face, Syntax s, string name) {
        if (face.Function(name) is not { } f) {
            return null;
        }
        if (f.Asker is null) {
            return NotAsked(s, $"{face.Module}.{name}", name);
        }
        Error("T036", s.Span, new($"`{face.Module}.{name}` is a function, which only an input can have as its type") {
            Note = "An input that asks has the members `answer`, `waits` and `question`.",
            Help = $"Declare `input name: {face.Module}.{name}` without `?`.",
        }, Stand(s.Span, "u32"));
        return Ty.Unknown;
    }

    static Expr Member(Ty.Record record, string name, Expr at) {
        var i = record.Find(name);
        return Past(at, Measure.Struct((StructType)record.ToLayout(), LayoutRule.State).Offsets[i]);
    }

    /// <summary>Checks <c>input.ask(...)</c>, which returns false and asks nothing while the last question has no answer.</summary>
    Expr Asks(Syntax s, Syntax callee, Token member, Ty.Record line, Expr at) {
        var name = callee.TextOf(member);
        if (name != "ask") {
            return Bad("N010", member.Span, new($"`{callee.Nodes[0].Text}` has no function `{name}`") {
                Name = name, Help = $"Ask with `{callee.Nodes[0].Text}.ask(...)`, and read `answer` or `waits`.",
            }, Replace(member.Span, "ask"));
        }
        var question = Question(line);
        var types = question?.Members.Select(m => m.Type).ToList() ?? [];
        var names = new Seq<string>(question?.Members.Select(m => m.Name) ?? []);
        if (!Counted(s, callee.Text, types.Count, types, names: names) || !ByName(s, callee.Text, names) || Arguments(s, types) is not { } args) {
            return UnknownValue;
        }
        Noted(member.Span, line.Home, line.Name, null, Uses.Calls);
        var ask = Asking(line);
        current.Calls.Add((ask, s.Span));
        flow.Wrote();
        return new Invoke(new Callee.Local(ask), args.Select(Abroad).Prepend(new Retyped(Ty.Ptr, at)).ToArray());
    }

    /// <summary>The record of what an ask passes, or null if the function takes nothing.</summary>
    static Ty.Record? Question(Ty.Record line) => line.Find("question") is >= 0 and var i ? (Ty.Record)((Ty.Enum)line.Members[i].Type).Some.Of! : null;

    readonly Dictionary<Ty.Record, FunctionSymbol> asking = [];

    /// <summary>Returns the function that writes a question into the record of an input: <c>if waits { return false }</c>, then the question and <c>waits</c>. The node numbers it after the tick.</summary>
    FunctionSymbol Asking(Ty.Record line) {
        Did(new KeptBody.Deed.Questioned(line.Home!, line.Name));
        var question = Question(line);
        if (asking.TryGetValue(line, out var known)) {
            return known;
        }
        var f = asking[line] = new FunctionSymbol($"{line.Home}_{line.Name}{FunctionSymbol.Ask}", module.Syntax) { Result = Ty.Bool, Effect = Effect.Sim };
        var at = new Variable("at", Ty.Ptr, VariableKind.Parameter, default);
        f.Parameters.Add(at);
        f.Parameters.AddRange((question?.Members ?? Seq<Ty.Member>.Empty).Select((m, i) => new Variable(m.Name, m.Type, VariableKind.Parameter, default, i + 1)));
        Expr To(string name) => Member(line, name, new Read(Whole(at)));
        Expr waits = new MemoryRead(Ty.Bool, To("waits"));
        var body = new List<Statement> {
            new Branch(waits, new Statement[] { new Leave(Truth(false)) }, Seq<Statement>.Empty),
            new MemoryWrite(Ty.Bool, To("waits"), Truth(true)),
        };
        if (question is not null) {
            var held = (Ty.Enum)line.Members[line.Find("question")].Type;
            body.Add(new MemoryWrite(held, To("question"), new Filled(held, held.Some, new Build(question, f.Parameters.Skip(1).Select(p => (Expr)new Read(Whole(p))).ToArray()))));
        }
        body.Add(new Leave(Truth(true)));
        f.Body = body.ToArray();
        module.Functions.Add(f);
        return f;
    }

    static Expr Truth(bool value) => new Literal(Ty.Bool, new UInt128[] { value ? 1u : 0u }) { Range = Range.Exactly(value ? 1 : 0) };

    /// <summary>Adds the entry <c>fn(own, question, answer, asker)</c> that runs <paramref name="f"/> on a question and writes its optional answer (<c>spec/abi.md §1</c>).</summary>
    void Entered(FunctionSymbol f) {
        if (f.Asker is not { } asker || f.Parameters.Any(p => p.Type.IsUnknown) || f.Result.IsBroken) {
            return;
        }
        var entry = new FunctionSymbol(f.Name + FunctionSymbol.Asked, f.Syntax) { Effect = f.Effect };
        Variable[] takes = [new("own", f.Parameters[0].Type, VariableKind.Parameter, default), new("question", Ty.Ptr, VariableKind.Parameter, default, 1),
            new("answer", Ty.Ptr, VariableKind.Parameter, default, 2), new("asker", f.Parameters[asker].Type, VariableKind.Parameter, default, 3)];
        entry.Parameters.AddRange(takes);
        var given = f.Parameters.Where((_, i) => i != 0 && i != asker).ToList();
        var question = new Ty.Record("question", [.. given.Select(p => (p.Name, p.Type))]);
        var room = given.Count == 0 ? 0 : Ty.Enum.Perhaps(question).Placed.Room;
        Expr Argument(Variable p, int i) => i == 0 ? new Read(Whole(takes[0])) : i == asker ? new Read(Whole(takes[3]))
            : new MemoryRead(p.Type, Past(Member(question, p.Name, new Read(Whole(takes[1]))), room));
        var call = new Invoke(new Callee.Local(f), f.Parameters.Select(Argument).ToArray());
        entry.Calls.Add((f, f.Syntax.Span));
        if (f.Result == Ty.None) {
            entry.Body = new Statement[] { new Do(call) };
        } else {
            var held = Ty.Enum.Perhaps(ModuleInterface.Stored(f.Result));
            var body = new List<Statement>();
            Expr value = call;
            if (f.Result is Ty.Maybe maybe) {
                var kept = new Variable("kept", maybe, VariableKind.Local, default);
                var stored = (Ty.Enum)held.Some.Of!;
                var (there, some) = Answer(new Read(Whole(kept)), maybe);
                body.Add(new Store(Whole(kept), call));
                value = new Choose(stored, there, new Filled(stored, stored.Some, some), Worded(stored, stored.Worded(stored.Values[0], [])));
            }
            body.Add(new MemoryWrite(held, new Read(Whole(takes[2])), new Filled(held, held.Some, value)));
            entry.Body = body.ToArray();
        }
        module.Functions.Add(entry);
    }

    /// <summary>
    /// Adds the entry <c>fn(own, question, answer, asker) -&gt; bool</c> of a script that other worlds ask for (<c>spec/abi.md §1</c>). It starts the script with a
    /// question. Without one it writes the optional answer, and returns whether the script still runs.
    /// </summary>
    void Entered(ScriptSymbol s) {
        if (s.Of is not null || s.Type!.Find(ScriptSymbol.Answer) is not (>= 0 and var gives) || s.Parameters.Any(p => p.Type.IsBroken || !Keeps(p.Type)) || OwnState() is not { } state) {
            return;
        }
        var entry = new FunctionSymbol(s.Name + FunctionSymbol.Asked, s.Syntax) { Effect = Effect.Sim, Result = Ty.Bool };
        Variable[] takes = [new("own", new Ty.Ref(state), VariableKind.Parameter, default), new("question", Ty.Ptr, VariableKind.Parameter, default, 1),
            new("answer", Ty.Ptr, VariableKind.Parameter, default, 2), new("asker", Ty.U32, VariableKind.Parameter, default, 3)];
        entry.Parameters.AddRange(takes);
        Expr Taken(int i) => new Read(Whole(takes[i]));
        Expr Mine(int member) => Past(Taken(0), Offset(state, state.Find(s.Name)) + Offset(s.Type!, member));
        var given = s.Parameters.Where((_, i) => i != s.Asker).ToList();
        var question = new Ty.Record("question", [.. given.Select(p => (p.Name, p.Type))]);
        var room = given.Count == 0 ? 0 : Ty.Enum.Perhaps(question).Placed.Room;
        var begins = s.Places.Values[1];
        var args = s.Parameters.Select((p, i) => i == s.Asker ? Taken(3) : new MemoryRead(p.Type, Past(Member(question, p.Name, Taken(1)), room))).ToArray();
        var starts = Held(s, Constant(Ty.U64, 0), begins.Of is Ty.Record of ? new Filled(s.Places, begins, new Build(of, args)) : Worded(s.Places, s.Places.Worded(begins, [])));
        var held = s.Type.Members[gives].Type;
        entry.Body = new Statement[] {
            new Branch(new Comparison(Cmp.Ne, new Cast(Ty.U64, ConvertOp.Convert, Taken(1)), Constant(Ty.U64, 0)), new Statement[] { new MemoryWrite(s.Type, Mine(0), starts), new Leave(Truth(true)) }, Seq<Statement>.Empty),
            new MemoryWrite(held, Taken(2), new MemoryRead(held, Mine(gives)) { Viewed = true }),
            new Leave(new Comparison(Cmp.Ne, new MemoryRead(PlaceType, Mine(1)) { Viewed = true }, Constant(PlaceType, 0))),
        };
        module.Functions.Add(entry);
    }
}
