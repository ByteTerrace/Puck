using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// A script becomes one state field and one function, which enters its structured body again (as Binaryen's Asyncify does, instead of the flat
// states of C#'s iterators, which need a jump into a loop). The function keeps the loops and branches of its source. `place` is 0 while the script
// runs, and else the variant at which it stood: then every statement before that `wait` is skipped, and each loop and branch around it is entered
// without asking. So no code stands twice, and after the checker only the end of a tick knows of scripts (`Lowering.Simulation`).
public sealed partial class Checker {
    /// <summary>The script whose body is being checked.</summary>
    ScriptSymbol? scripting;
    /// <summary>The variant at which the script stood, until its <c>wait</c> is found again. Then 0.</summary>
    Variable place = null!;
    /// <summary>Locals that more than one guarded part of a script's body uses, which therefore live in all of it.</summary>
    readonly HashSet<Variable> hoisted = [];
    /// <summary>The <c>for</c> loops around the statement being checked that hold a <c>wait</c>, by where they start: the counter, the end that is kept, and 1 if the end counts.</summary>
    readonly Dictionary<int, (Variable Counter, Variable? Stop, int Extra)> turned = [];
    /// <summary>The member of a population whose script is being checked, and its name. They are found again whenever the script goes on, so nothing keeps them.</summary>
    readonly List<Variable> whose = [];

    /// <summary>How many <c>until</c>s stand around the statement being checked with it in their body. A <c>wait</c> there is asked every tick.</summary>
    int untils;

    static readonly Ty.Plain PlaceType = new(PType.Of(Kind.U8));

    /// <summary>Checks the body of a script as code of a tick, and makes the function that goes on with it from any place.</summary>
    void Stepped(ScriptSymbol script) {
        if (script.Syntax.Child(SyntaxKind.Block) is not { } block || script.Type is null || script.Step is null) {
            return;
        }
        var f = script.Step;
        Body(f, "script", () => {
            (scripting, place) = (script, new Variable("place", PlaceType, VariableKind.Local, script.Syntax.Span) { Mutable = true });
            hoisted.Clear();
            turned.Clear();
            whose.Clear();
            Code(f, block, Where.Tick);
            scripting = null;
            Drawn(f);
        });
    }

    /// <summary>The statements of a script's function: find the place, take the parameters, run on to the next <c>wait</c>.</summary>
    Seq<Statement> Scripted(ScriptSymbol script, Syntax block) {
        foreach (var p in script.Parameters.Where(p => !p.Type.IsBroken && !Keeps(p.Type))) {
            var says = p.Type.IsKept;
            Error(says ? "T047" : "T011", p.At, new($"Script `{script.Name}` cannot keep `{p.Name}`, which is `{p.Type}`") {
                Note = says ? $"A script holds its parameters in state until it begins, and nothing would prove there what `{p.Type}` says of its members." : "A script holds its parameters in state until it begins.",
                Help = says ? "Pass the members apart, and make the struct in the script." : "Pass a number, vector, `bool`, enum or a struct of these.",
            }, Stand(script.Syntax.Child(SyntaxKind.Parameters)!.Value.Span, "()"));
        }
        var found = Whose(script).ToArray();
        var given = new List<Variable>();
        foreach (var (name, type, at) in script.Parameters) {
            var v = new Variable(name, type, VariableKind.Local, at);
            Introduce(v);
            flow.Assign(v);
            given.Add(v);
        }
        // A start has proved the facts. Only an edit since then can have changed what they say, and such a script does not begin.
        Expr? Given(int i) => ReadPlace(Whole(given[i]));
        var asks = script.Facts.Select(f => (Statement)new Branch(Asked(f, Given)!, Seq<Statement>.Empty, new Statement[] { Rests(script), new Leave(null) })).ToArray();
        foreach (var f in script.Facts) Learned(f, Given);
        var body = Statements(block, script.Result).ToList();
        if (!flow.Dead && script.Result == Ty.None) {
            body.Add(Rests(script));
        }
        given.ForEach(Retire);
        whose.ForEach(Retire);
        hoisted.UnionWith(given);
        var begun = Taking(script, script.Places.Values[1], given.Where(v => Keeps(v.Type)).Select(v => (v, v.Name))).Concat(Marks(script)).Concat(asks).Append(Going).ToArray();
        Statement[] whole = [.. hoisted.Select(v => new Declare(v)), .. found, new Store(Whole(place), Tag(script)), new Branch(Stands(1, 1), begun, Seq<Statement>.Empty), .. body];
        return whole;
    }

    /// <summary>
    /// Names the member of a population for which the script goes on. The reference is one into its population: it ends where a member may be removed, and is
    /// there again after a <c>wait</c>, since only the script of a member that lives goes on.
    /// </summary>
    IEnumerable<Statement> Whose(ScriptSymbol script) {
        if (script.Crowds.Count == 0 && script.Within is null) {
            yield break;
        }
        var (each, number, parameters) = (current.Parameters[0], current.Parameters[1], script.Syntax.Child(SyntaxKind.Parameters)!.Value);
        Place Named(Syntax parameter, Ty type) {
            var v = new Variable(parameter.TextOf(parameter.Token(TokenKind.Name)!.Value), type, VariableKind.Local, parameter.Token(TokenKind.Name)!.Value.Span);
            Introduce(v);
            flow.Assign(v);
            whose.Add(v);
            return Whole(v);
        }
        if (script.Id is { } id) {
            // A population of the state lies where its field does; one in a struct lies where the tick found it, and the place comes with it.
            var (p, at, nth) = script.Within is { } within
                ? (within, new MemoryRead(within, new Retyped(Ty.Ptr, new Read(Whole(current.Parameters[2])))) { Viewed = true }, new Read(Whole(current.Parameters[3])) { Range = new(0, within.Count - 1) })
                : ((Ty.Population)script.Crowds[0].Variable.Type, new MemoryRead(script.Crowds[0].Variable.Type, new StateAddress(script.Crowds[0].Variable)) { Viewed = true },
                    new Read(Whole(number)) { Range = new(0, ((Ty.Population)script.Crowds[0].Variable.Type).Count - 1) });
            yield return new Store(Named(id, p.Name), new Build(p.Name, new Expr[] { nth, GenerationOf(at, p, nth), NumberOf(at, p) }));
        }
        var member = parameters.Nodes[script.Skips - 1];
        Expr address = new Read(Whole(each));
        var homes = script.Within is { } one ? one.Field : string.Join("` or `", script.Crowds.Select(f => f.Variable.Name));
        foreach (var f in script.Crowds) address = new HeldPlace((Ty.Ref)each.Type, address, f.Variable.Type, homes, member.Nodes[^1].Span);
        if (script.Within is { } crowd) address = new HeldPlace((Ty.Ref)each.Type, address, crowd, homes, member.Nodes[^1].Span);
        ends = true;
        yield return new Store(Named(member, each.Type), address);
    }

    /// <summary>The state field of a script of the module, as the code of a tick reads it.</summary>
    Place Field(ScriptSymbol script) => Whole(module.Fields.First(f => f.Variable.Name == script.Name).Variable);
    /// <summary>The address of a member of the script of the struct that the function was given.</summary>
    Expr Itself(ScriptSymbol script, int member) {
        var each = current.Parameters[0];
        var of = ((Ty.Ref)each.Type).Target;
        return Past(new Read(Whole(each)), Offset(of, of.Find(script.Name)) + Offset(script.Type!, member));
    }
    static int Offset(Ty.Record of, int member) => Measure.Struct((StructType)of.ToLayout(), LayoutRule.State).Offsets[member];
    /// <summary>The variant at which the script stands, with what it holds.</summary>
    Expr AtOf(ScriptSymbol script) => script.Of is null ? new Read(Member(Field(script), script.Type!, 1)) : new MemoryRead(script.Places, Itself(script, 1)) { Viewed = true };
    /// <summary>The number of that variant.</summary>
    Expr Tag(ScriptSymbol script) => script.Of is null ? new Retyped(PlaceType, script.Places.Holds ? new Taken(script.Places.Bared, AtOf(script), null) : AtOf(script)) : new MemoryRead(PlaceType, Itself(script, 1)) { Viewed = true };
    /// <summary>Writes where the running script stands.</summary>
    /// <remarks>
    /// A struct that was given a new value meanwhile, as in <c>cars[i] = Car()</c>, has another script or none, and this run writes over neither. It is known by
    /// what <see cref="Marks"/> wrote, which no other value holds. So does a script of the module where some code starts the whole state over.
    /// </remarks>
    Statement Set(ScriptSymbol script, Expr value) => script.Of is null
        ? Restarts ? new Branch(new Comparison(Cmp.Eq, new Read(Member(Field(script), script.Type!, 0)), Constant(Ty.U64, ScriptSymbol.Runs)), new Statement[] { new Store(Field(script), value) }, Seq<Statement>.Empty)
            : new Store(Field(script), value)
        : new Branch(new Comparison(Cmp.Eq, new MemoryRead(Ty.U64, Itself(script, 0)) { Viewed = true }, Constant(Ty.U64, ScriptSymbol.Runs)), new Statement[] { new MemoryWrite(script.Type!, Itself(script, 0), value) }, Seq<Statement>.Empty);

    static Expr Rested(ScriptSymbol script, Expr? answer = null) => Held(script, Constant(Ty.U64, 0), Worded(script.Places, script.Places.Worded(script.Places.Values[0], [])), answer);
    /// <summary>What the state holds of a script: when it goes on, where it stands, and once it has returned what it gave.</summary>
    static Expr Held(ScriptSymbol script, Expr due, Expr at, Expr? answer = null) {
        if (script.Type!.Find(ScriptSymbol.Answer) is not (>= 0 and var i)) return new Build(script.Type, new[] { due, at });
        var gives = (Ty.Enum)script.Type.Members[i].Type;
        return new Build(script.Type, new[] { due, at, answer is null ? Worded(gives, gives.Worded(gives.Values[0], [])) : new Filled(gives, gives.Some, answer) });
    }
    /// <summary>Marks a script that can be started over while it runs as this run's own, once it goes on. A script that only waits, or asks in vain, writes nothing.</summary>
    IEnumerable<Statement> Marks(ScriptSymbol script) => script.Of is null ? Restarts ? [new Store(Member(Field(script), script.Type!, 0), Constant(Ty.U64, ScriptSymbol.Runs))] : [] : [new MemoryWrite(Ty.U64, Itself(script, 0), Constant(Ty.U64, ScriptSymbol.Runs))];

    /// <summary>Writes that a script no longer runs.</summary>
    Statement Rests(ScriptSymbol script) => Set(script, Rested(script));

    /// <summary>Whether the script goes on from one of the places numbered <paramref name="first"/> to <paramref name="last"/>.</summary>
    Expr Stands(int first, int last) {
        var now = new Read(Whole(place));
        return first == last ? new Comparison(Cmp.Eq, now, Constant(PlaceType, first)) : new Logic(true, new Comparison(Cmp.Ge, now, Constant(PlaceType, first)), new Comparison(Cmp.Le, now, Constant(PlaceType, last)));
    }
    Expr StandsIn(Syntax s) => Numbered(s) is var (first, last) ? Stands(first, last) : Constant(Ty.Bool, 0);
    Expr Running => new Comparison(Cmp.Eq, new Read(Whole(place)), Constant(PlaceType, 0));
    Store Going => new(Whole(place), Constant(PlaceType, 0));

    /// <summary>The numbers of the first and the last <c>wait</c> within <paramref name="s"/>, or null.</summary>
    (int First, int Last)? Numbered(Syntax s) {
        var all = scripting!.Stands.Select((w, i) => (w.Wait.Span, Number: i + ScriptSymbol.First)).Where(w => s.Span.Start <= w.Span.Start && w.Span.End <= s.Span.End).ToList();
        return all.Count == 0 ? null : (all[0].Number, Math.Min(all[^1].Number, byte.MaxValue));
    }

    /// <summary>Reads what a variant holds into the locals that it was kept from.</summary>
    IEnumerable<Statement> Taking(ScriptSymbol script, Ty.Value from, IEnumerable<(Variable To, string Member)> locals) {
        if (from.Of is not Ty.Record of) yield break;
        var held = Whole(new Variable("held", of, VariableKind.Local, script.Syntax.Span));
        yield return new Store(held, new Taken(of, AtOf(script), from));
        foreach (var (to, member) in locals) {
            if (of.Find(member) is >= 0 and var i) yield return new Store(Whole(to), new Read(Member(held, of, i)));
        }
    }

    /// <summary>Lets the statements from <paramref name="from"/> on run only while the script runs, and not on the way to the place where it stood.</summary>
    void Guard(List<Statement> list, ref int from) {
        if (from < list.Count) {
            var group = list.Skip(from).ToArray();
            hoisted.UnionWith(group.Select(s => s switch { Store { Place.Root: var v } => v, Declare { Variable: var v } => v, _ => null }).OfType<Variable>().Where(v => v.Kind == VariableKind.Local && v != place));
            list.RemoveRange(from, group.Length);
            list.Add(new Branch(Running, group, Seq<Statement>.Empty) { Start = group[0].Start, Guards = true });
        }
        from = list.Count;
    }

    /// <summary>What is known where a script goes on: nothing of the state, since other code has run, and of its locals the ranges that they declare.</summary>
    Flow Resumed(IEnumerable<Variable> assigned) {
        derived.Clear();
        var known = new Flow();
        known.InDoubt.UnionWith(flow.InDoubt);
        foreach (var v in assigned.Concat(whose)) {
            known.Assign(v);
        }
        foreach (var (counter, stop, extra) in turned.Values) {
            if (stop is not null) known.Learn(new Term(counter, 0), 1 - extra, new Term(stop, 0));
        }
        return known;
    }

    /// <summary>Reports a <c>wait</c> where nothing can wait.</summary>
    bool CanWait(Syntax s) {
        if (handing is not null) {
            Error("E015", s.Span, new("A block handed to a function cannot wait") {
                Note = "The function that calls it returns within the same tick.",
                Help = "Note in a typed local what the block found, and wait after the call.",
            }, Stand(s.Span, ""));
            return false;
        }
        if (scripting is not null && otherwises == 0) {
            return true;
        }
        if (scripting is not null) {
            Error("E015", s.Span, new("`wait` cannot stand in the `else` of a `let` or an assignment") {
                Note = "That branch must leave the statement around it.",
                Help = "Ask with `if let`, and wait in its `else`.",
            }, Stand(s.Span, ""));
            return false;
        }
        var name = current.Name.Split(Pir.Function.Made)[0];
        Error("E015", s.Span, new(where == Where.Tick || showing ? "`wait` can stand only in a script" : $"`wait` can stand only in a script, and `{name}` is a function") {
            Note = where == Where.Tick ? "`begin` and `tick` end within the tick in which they began." : showing ? "An example goes on by calling `tick`." : "A function returns to its caller within the same tick.",
            Help = where == Where.Tick ? IntoScript : showing ? "Write `for i in 0..n { tick(own = &own) }` to let time pass."
                : $"Make `{name}` a script, start it, and write `wait until not {name}.running` where its end matters.",
        }, Stand(s.Span, ""));
        return false;
    }

    /// <summary>How code of a tick that has to wait becomes a script. One that each tick starts would begin anew in each and never get past a <c>wait</c>.</summary>
    string IntoScript => current.Name == "tick" ? "Move this code into a `script`, such as `walk`, and start it with `if not walk.running { walk() }`. Each start begins it anew." : "Move this code into a `script` and start it here.";

    /// <summary>What a <c>return</c> gives where the checker is now.</summary>
    Ty Returns => scripting?.Result ?? current.Result;

    /// <summary>Checks a <c>wait</c>: what is written before the script stops there, and what is read when it goes on.</summary>
    void Wait(Syntax s, List<Statement> list, ref int guarded) {
        if (!CanWait(s) || s.Nodes.Count == 0) {
            return;
        }
        var script = scripting!;
        var number = script.Stands.FindIndex(w => w.Wait.Span.Start == s.Span.Start);
        if (number < 0 && valuing is not null) {
            Error("E015", s.Span, new("A script cannot wait inside a `match` that is a value") { Help = "Give the arms a local to assign to, and write the `match` as a statement." }, Stand(s.Span, ""));
            return;
        }
        if (number is < 0 or >= ScriptSymbol.Most) {
            Error("T010", s.Span, new($"Script `{script.Name}` exceeds the limit of {ScriptSymbol.Most} `wait` statements") { Help = "Split it into two scripts, of which one starts the other." }, Stand(s.Span, ""));
            return;
        }
        var stand = script.Stands[number];
        var wake = untils > 0 ? locals.GetValueOrDefault(ScriptSymbol.Wake) : null;
        var until = s.Has("until");
        var lasts = until ? Constant(Ty.U32, 1) : Lasting(s);
        if (before is { } checks) {
            list.AddRange(checks);
            before = null;
        }
        var kept = new List<(Variable Local, string Member, bool Assigned)>();
        foreach (var l in stand.Locals) {
            var local = l.Loop < 0 ? locals.GetValueOrDefault(l.Name) : turned.GetValueOrDefault(l.Loop).Stop;
            if (local is null || local.Type.IsUnknown) {
                continue;
            }
            if (l.Type.IsUnknown || !Keeps(l.Type)) {
                Unkept(local, l, s);
            }
            kept.Add((local, l.Member, flow.Assigned(local)));
        }
        var variant = script.Places.Values[number + ScriptSymbol.First];
        var holds = variant.Of is not Ty.Record of ? Worded(script.Places, script.Places.Worded(variant, []))
            : new Filled(script.Places, variant, new Build(of, of.Members.Select(m => kept.FirstOrDefault(k => k.Member == m.Name) is { Local: { } v, Assigned: true } && v.Type.Leaves.SequenceEqual(m.Type.Leaves)
                ? new Read(Whole(v)) : Zeroed(m.Type)).ToArray()));
        if (!flow.Dead) {
            Expr due = new Operate(Ty.U64, Arith.Add, Mode.Wrap, Clock(script), new Cast(Ty.U64, ConvertOp.Convert, lasts));
            if (wake is not null) {
                // Inside an `until` the script goes on in the next tick to be asked, and keeps the tick at which this wait is over.
                list.Add(new Store(Whole(wake), due) { Start = s.Span.Start });
                due = new Operate(Ty.U64, Arith.Add, Mode.Wrap, Clock(script), Constant(Ty.U64, 1));
            }
            var stands = Set(script, Held(script, due, holds));
            stands.Start = s.Span.Start;
            list.Add(stands);
            list.Add(new Leave(null) { Start = s.Span.Start });
        }
        Guard(list, ref guarded);
        flow = Resumed(kept.Where(k => k.Assigned).Select(k => k.Local));
        hoisted.UnionWith(kept.Select(k => k.Local));
        var goes = Taking(script, variant, kept.Select(k => (k.Local, k.Member))).ToList();
        if (wake is not null && variant.Of is Ty.Record again) {
            // The `until` around it did not end it, and its own time is not over: it stands here again, with what it kept, for one more tick.
            var still = new Filled(script.Places, variant, new Build(again, again.Members.Select(m => kept.FirstOrDefault(k => k.Member == m.Name) is { Local: { } v, Assigned: true } && v.Type.Leaves.SequenceEqual(m.Type.Leaves)
                ? new Read(Whole(v)) : Zeroed(m.Type)).ToArray()));
            var next = new Operate(Ty.U64, Arith.Add, Mode.Wrap, Clock(script), Constant(Ty.U64, 1));
            goes.AddRange(Marks(script));
            goes.Add(new Branch(new Comparison(Cmp.Lt, Clock(script), new Read(Whole(wake))), new Statement[] { Set(script, Held(script, next, still)), new Leave(null) }, Seq<Statement>.Empty));
        }
        var writes = until && Changes(s.Nodes[0]);
        if (!until || writes) goes.AddRange(Marks(script));
        if (until) {
            alone = s.Nodes[0].Span;
            var condition = Fit(s.Nodes[0], Ty.Bool);
            Doubt(s.Nodes[0]);
            Narrow(condition, true);
            if (!condition.Type.IsUnknown) {
                goes.Add(new Branch(condition, Seq<Statement>.Empty, new Statement[] { new Leave(null) }) { Guessed = true, ChecksWait = true });
            }
        }
        if (until && !writes) goes.AddRange(Marks(script));
        goes.Add(Going);
        list.Add(new Branch(Stands(number + ScriptSymbol.First, number + ScriptSymbol.First), goes.ToArray(), Seq<Statement>.Empty) { Start = s.Span.Start, Resumes = true });
        guarded = list.Count;
    }

    /// <summary>Whether a condition hands on something that can be written, and so could give the struct of the script a new value while it is asked.</summary>
    bool Changes(Syntax s) => s.Kind is SyntaxKind.Handed || s is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand } || LedBy(s) is { First: Ty.Ref } || s.Nodes.Any(Changes);

    /// <summary>Says after a refusal that other code has run since a field was looked at, where that was before the last <c>wait</c>.</summary>
    void Waited(Syntax s, int said) {
        const string Ran = "Other code has run";
        if (scripting is not { } script || diagnostics.All.Count == said || script.Stands.LastOrDefault(w => w.Wait.Span.End <= s.Span.Start) is not { } last) {
            return;
        }
        var block = script.Syntax.Child(SyntaxKind.Block)!.Value;
        var field = module.Fields.FirstOrDefault(f => !f.Variable.Type.InPlace && Reads(s, f.Variable.Name) && !locals.ContainsKey(f.Variable.Name) && ReadBefore(block, f.Variable.Name));
        if (field is not null) {
            diagnostics.Amend(said, m => m.Note?.Contains(Ran, StringComparison.Ordinal) == true ? m : m with { Note = $"{m.Note}{(m.Note is null ? "" : " ")}{Ran} during the `wait` on line {source.Position(last.Wait.Span.Start).Line}, so what was known of `{field.Variable.Name}` before it no longer holds." });
        }
        bool ReadBefore(Syntax n, string name) => n.Span.Start < last.Wait.Span.Start && (n.Kind == SyntaxKind.Name && n.Text == name || n.Nodes.Any(x => ReadBefore(x, name)));
    }

    /// <summary>A value of any type, to fill the place of a local that has none yet.</summary>
    static Expr Zeroed(Ty type) {
        switch (type) {
            case Ty.Record { Begins: true } r: return Rebuilt(r, new(r.Starts.SelectMany(l => l)));
            case Ty.Record r: return new Build(r, r.Members.Select(m => Zeroed(m.Type)).ToArray());
            case Ty.Enum e:
                var plain = e.Values.FirstOrDefault(v => v.Of is null) ?? e.Values[0];
                return Worded(e, e.Worded(plain, plain.Start));
            default:
                var p = (Ty.Plain)type;
                return new Literal(p, Enumerable.Repeat(Literals.Bits(p.Type.Element, BigInteger.Clamp(0, p.Domain.Low, p.Domain.High)), p.Type.Lanes).ToArray());
        }
    }

    static bool Seconds(Syntax s) => s.Kind is SyntaxKind.Wait or SyntaxKind.Until && (s.Has("seconds") || s.Has("second")) || s.Nodes.Any(Seconds);

    /// <summary>The number of ticks of <c>wait n seconds</c>: the nearest to it at the world's rate, half of one counting as one, and at least one.</summary>
    Expr InSeconds(Syntax n) {
        var span = Numbers(n) switch { Bare.Whole => Fit(n, Ty.U32), Bare.Fraction => Fit(n, Ty.Fixed64), _ => Bind(n, null) };
        if (span.Type.IsUnknown) {
            return span;
        }
        if (span.Type.Pir is not { IsVector: false } type || !(type.IsInt && type.Width <= 64 || type.Kind == Kind.Fixed64)) {
            return Bad("T001", n.Span, new($"Expected a number of seconds, found `{span.Type}`") { Help = "Use an integer or a `fixed64`." }, Stand(n.Span, "1"));
        }
        if (span.Range.Low < 1) {
            return Bad("R015", n.Span, new("A `wait` lasts at least one tick") {
                Note = $"The inferred range of {Quoted(n.Text, "this number")} is {Said(span)}.",
                Help = "Declare a range above zero, or wait only if the number is above zero.",
            }, Stand(n.Span, "1"));
        }
        // In steps of the number, so that a tick is `scale` of them: (steps * rate + scale / 2) / scale.
        var scale = type.IsInt ? BigInteger.One : Fixed.Scale(type.Kind);
        BigInteger Ticks(BigInteger steps, BigInteger rate) => BigInteger.Max(1, (steps * rate + scale / 2) / scale);
        var rate = constantValues.GetValueOrDefault(ScriptSymbol.Rate) ?? new Read(Whole(module.Numbers.First(x => x.Variable.Name == ScriptSymbol.Rate).Variable));
        var lasts = new Range(Ticks(span.Range.Low, rate.Range.Low), Ticks(span.Range.High, rate.Range.High));
        if (lasts.High > uint.MaxValue) {
            return Bad("R015", n.Span, new("Cannot prove that this `wait` fits its count of ticks") {
                Note = $"It can last `{lasts.High}` ticks at {ScriptSymbol.MostRate} ticks per second, and a `wait` lasts `{uint.MaxValue}` at most.",
                Help = $"Declare a range for the number of seconds, up to `{uint.MaxValue / ScriptSymbol.MostRate}`.",
            }, Stand(n.Span, "1"));
        }
        if (lasts.Low == lasts.High) {
            return Constant(Ty.U32, lasts.Low);
        }
        Expr Of(Arith op, Expr a, BigInteger b, Range range) => new Operate(Ty.I128, op, Mode.Proved, a, Constant(Ty.I128, b)) { Range = range };
        Expr Long(Expr e) => new Cast(Ty.I128, ConvertOp.Convert, e) { Range = e.Range };
        Expr steps = Long(type.IsInt ? span : new Cast(Ty.I64, ConvertOp.Raw, span) { Range = span.Range });
        var made = new Range(steps.Range.Low * rate.Range.Low, steps.Range.High * rate.Range.High);
        Expr ticks = new Operate(Ty.I128, Arith.Mul, Mode.Proved, steps, Long(rate)) { Range = made };
        if (scale > 1) {
            var half = scale / 2;
            ticks = Of(Arith.Max, Of(Arith.Div, Of(Arith.Add, ticks, half, new(made.Low + half, made.High + half)), scale, new((made.Low + half) / scale, (made.High + half) / scale)), 1, lasts);
        }
        return new Cast(Ty.U32, ConvertOp.Wrap, ticks) { Range = lasts };
    }

    /// <summary>The number of ticks of <c>wait n</c>, at least one.</summary>
    Expr Lasting(Syntax s) => Lasts(s.Nodes[0], s.Has("seconds") || s.Has("second"), "wait");

    /// <summary>The number of ticks that <paramref name="n"/> says, in seconds or in ticks, for a <c>wait</c> or an <c>until</c>.</summary>
    Expr Lasts(Syntax n, bool seconds, string what) {
        if (seconds) {
            return InSeconds(n);
        }
        var ticks = Fit(n, Ty.U32);
        if (!ticks.Type.IsUnknown && ticks.Range.Low < 1) {
            Error("R015", n.Span, new($"A `{what}` lasts at least one tick") {
                Note = $"The inferred range of {Quoted(n.Text, "this number")} is {Said(ticks)}.",
                Help = "Declare a range that starts at 1, or wait only if the number is above zero.",
            }, Stand(n.Span, "1"));
        }
        return ticks;
    }

    /// <summary>Reports a local that is read after a <c>wait</c> and cannot be kept until then, once.</summary>
    void Unkept(Variable local, ScriptSymbol.Kept l, Syntax wait) {
        if (diagnostics.All.Any(d => d.Code == "A013" && d.Span == l.Declared)) {
            return;
        }
        var line = source.Position(wait.Span.Start).Line;
        if (local.Type.IsKept && !Keeps(local.Type)) {
            Error("A013", l.Declared, new($"`{l.Name}` cannot be kept over the `wait` on line {line}") {
                Note = $"Until it has a value, it is kept as `{local.Type}` begins, and that breaks what the struct says of its members.",
                Help = "Give the members of the struct start values that satisfy it.",
            }, Stand(wait.Span, ""));
            return;
        }
        if (!local.Type.IsKept) {
            Error("A013", l.Declared, new($"`{l.Name}` cannot be kept over the `wait` on line {line}") {
                Note = $"It is `{local.Type}`, which refers to storage that other code can change while the script waits.",
                Help = "Copy what you need of it into a typed local before the `wait`, or look it up again after it.",
            }, Stand(wait.Span, ""));
            return;
        }
        Error("A013", l.Declared, new($"`{l.Name}` is kept over the `wait` on line {line} and must declare its type") {
            Note = "While a script waits, its locals are part of the saved state.",
            Help = $"Write `: {local.Type}` after the name, with a range if later code relies on one.",
        }, StandAt(l.Declared.End, $": {local.Type}"));
    }

    // ---- loops and branches that hold a `wait`

    bool Waits(Syntax s) => scripting is not null && s.Holds(SyntaxKind.Wait);

    /// <summary>
    /// Returns whether a turn of a loop can end without a <c>wait</c>. If none can, one tick runs two turns of it at most: the rest of one, and the next up to its <c>wait</c>.
    /// </summary>
    static bool Passes(Syntax body) {
        var again = false;
        return Runs(body) | again;
        // Whether control can reach the end of a statement without a wait. A `continue` before any wait ends the turn.
        bool Runs(Syntax s) {
            switch (s.Kind) {
                case SyntaxKind.Block: return s.Nodes.All(Runs);
                case SyntaxKind.Wait or SyntaxKind.Return or SyntaxKind.Break: return false;
                case SyntaxKind.Continue:
                    again = true;
                    return false;
                case SyntaxKind.If:
                    var then = s.Nodes.Count > 1 && Runs(s.Nodes[1]);
                    return (s.Nodes.Count < 3 || Runs(s.Nodes[2])) | then;
                case SyntaxKind.Match: return s.All(SyntaxKind.Arm).Select(a => a.Child(SyntaxKind.Block) is not { } b || Runs(b)).ToList().Contains(true);
                case SyntaxKind.For or SyntaxKind.While: return true;  // It may not turn at all, and its `continue` is its own.
                default:
                    foreach (var b in s.All(SyntaxKind.Block)) Runs(b);  // The `else` of a `let` ends in an exit.
                    return true;
            }
        }
    }

    /// <summary>Checks an <c>if</c> that holds a <c>wait</c>. A script that stood in one of its branches enters that branch again.</summary>
    Branch? WaitingIf(Syntax s, Ty result) {
        alone = s.Nodes[0].Span;
        var condition = Fit(s.Nodes[0], Ty.Bool);
        Doubt(s.Nodes[0]);
        var outside = flow;
        flow = outside.Clone();
        Narrow(condition, true);
        var then = Statements(s.Nodes[1], result);
        var afterThen = flow;
        flow = outside.Clone();
        Narrow(condition, false);
        var otherwise = s.Nodes.Count > 2 ? Else(s.Nodes[2], result) : Seq<Statement>.Empty;
        flow = Flow.Join(afterThen, flow);
        if (condition.Type.IsUnknown) {
            return null;
        }
        var goes = Whole(new Variable("goes", Ty.Bool, VariableKind.Local, s.Span));
        before = [new Store(goes, StandsIn(s.Nodes[1])), new Branch(Running, new Statement[] { new Store(goes, condition) }, Seq<Statement>.Empty)];
        return new Branch(new Read(goes), then, otherwise) { Guessed = Branch.ByData(condition, turning.Contains) };
    }

    /// <summary>
    /// Checks <c>until cond { } else { }</c> and <c>until n seconds { }</c>: a part of a script that ends when the condition holds or the time is over, asked
    /// where the script enters it and in every tick in which it waits inside. It then leaves the body from wherever it stood and runs the <c>else</c> in the same tick.
    /// </summary>
    /// <remarks>
    /// A script that goes on looks for the place where it stood from the top of its body, so it passes this statement on the way to any <c>wait</c> inside.
    /// There it reads the locals from before the body out of the place where it stood, and asks. If the answer ends the body it runs from here, as after a
    /// <c>wait</c>, and takes the <c>else</c>. So an outer <c>until</c> is asked before an inner one, and nothing has to unwind.
    /// </remarks>
    Statement? Until(Syntax s, Ty result) {
        if (s.Nodes.Count < 2 || s.Nodes[1].Kind != SyntaxKind.Block) {
            return null;
        }
        if (scripting is not { } script || handing is not null) {
            var word = tree.TokenAt(s.First).Span;
            Error("E015", word, new("`until` can stand only in a script") {
                Note = "It ends a part of a script at one of its `wait`s, and only a script waits.",
                Help = where == Where.Tick ? IntoScript : "Ask with `if`, or make this a script.",
            }, Stand(word, "if not"));
            return null;
        }
        var (body, timed) = (s.Nodes[1], ScriptSymbol.Timed(s));
        untils++;
        var mine = new List<Variable>();
        Variable Hidden(string name) {
            if (locals.GetValueOrDefault(name) is { } there) return there;
            var v = new Variable(name, Ty.U64, VariableKind.Local, s.Span) { Mutable = true };
            Introduce(v);
            flow.Assign(v);
            hoisted.Add(v);
            mine.Add(v);
            return v;
        }
        Hidden(ScriptSymbol.Wake);
        Expr ended;
        Statement? begins = null;
        if (timed) {
            var deadline = Hidden(ScriptSymbol.Ends + untils);
            var lasts = Lasts(s.Nodes[0], s.Has("seconds") || s.Has("second"), "until");
            begins = new Store(Whole(deadline), new Operate(Ty.U64, Arith.Add, Mode.Wrap, Clock(script), new Cast(Ty.U64, ConvertOp.Convert, lasts)));
            ended = new Comparison(Cmp.Ge, Clock(script), new Read(Whole(deadline)));
        } else {
            alone = s.Nodes[0].Span;
            ended = Fit(s.Nodes[0], Ty.Bool);
            Doubt(s.Nodes[0]);
        }
        // What each place in the body keeps of the locals from before it: the condition and the `else` read them.
        var (taken, held) = (new List<Statement>(), new List<Variable>());
        if (Numbered(body) is var (first, last)) {
            for (var k = first; k <= last && k - ScriptSymbol.First < script.Stands.Count; k++) {
                var from = script.Stands[k - ScriptSymbol.First].Locals.Where(l => l.Declared.Start < body.Span.Start)
                    .Select(l => (Local: l.Loop < 0 ? locals.GetValueOrDefault(l.Name) : turned.GetValueOrDefault(l.Loop).Stop, l.Member)).Where(x => x.Local is { Type.IsUnknown: false }).Select(x => (x.Local!, x.Member)).ToList();
                held.AddRange(from.Select(x => x.Item1));
                taken.Add(new Branch(Stands(k, k), Taking(script, script.Places.Values[k], from).ToArray(), Seq<Statement>.Empty));
            }
        }
        var outside = flow;
        flow = outside.Clone();
        if (!timed) Narrow(ended, false);
        var then = Statements(body, result);
        var afterThen = flow;
        untils--;
        // The `else` begins where the script entered and the end had come already, or where it went on inside and was asked.
        flow = outside.Clone();
        if (!timed) Narrow(ended, true);
        if (taken.Count > 0) {
            var entered = flow;
            flow = Resumed(held.Distinct().Where(outside.Assigned));
            if (!timed) Narrow(ended, true);
            flow = Flow.Join(entered, flow);
        }
        var otherwise = s.Nodes.Count > 2 ? Statements(s.Nodes[2], result) : Seq<Statement>.Empty;
        flow = Flow.Join(afterThen, flow);
        mine.ForEach(Retire);
        if (ended.Type.IsUnknown) {
            return null;
        }
        var goes = Whole(new Variable("goes", Ty.Bool, VariableKind.Local, s.Span));
        // It is in the body if it stood there, or enters it now. Then the end is asked, once: a script that stood inside and is ended runs from here on.
        var enters = new List<Statement>();
        if (begins is not null) enters.Add(begins);
        enters.Add(new Store(goes, Constant(Ty.Bool, 1)));
        Statement[] runs = [.. Marks(script), Going];
        Statement[] over = [new Branch(Running, Seq<Statement>.Empty, runs), new Store(goes, Constant(Ty.Bool, 0))];
        before = [
            new Store(goes, StandsIn(body)),
            new Branch(Running, enters.ToArray(), new Statement[] { new Branch(new Read(goes), taken.ToArray(), Seq<Statement>.Empty) }),
            new Branch(new Read(goes), new Statement[] { new Branch(ended, over, Seq<Statement>.Empty) }, Seq<Statement>.Empty),
        ];
        return new Branch(new Read(goes), then, otherwise);
    }

    /// <summary>Checks a <c>while</c> that holds a <c>wait</c>. If each turn waits it needs no bound; else its bound counts the turns of one tick.</summary>
    Statement? WaitingWhile(Syntax s, Syntax body, Ty result) {
        var nth = ++current.Loops;
        var free = Passes(body);
        var bound = 2L;
        if (s.Nodes[1].Text == "unbounded" || s.Nodes[^2].Kind == SyntaxKind.Block) {
            Error("R009", s.Nodes[^2].Span, new(s.Nodes[1].Text == "unbounded" ? "A loop with a `wait` cannot be `unbounded`" : "The bound of a loop with a `wait` cannot have an `else`") {
                Note = "Its bound counts the turns of one tick, and a loop that waits in each turn needs none.",
                Help = "Remove it.",
            }, Stand(new Span(s.Nodes[0].Span.End, body.Span.Start), " bound 64 "));
        } else if (s.Nodes[1].Kind != SyntaxKind.Missing) {
            bound = Whole(s.Nodes[1], "a loop's bound") ?? 1;
        } else if (free) {
            Error("R009", s.Nodes[0].Span, new("A turn of this loop can pass without waiting") {
                Note = "Then nothing limits how often it turns in one tick.",
                Help = "Give each path through the loop a `wait`, or add `bound N` for the turns of one tick.",
            }, StandAt(s.Nodes[0].Span.End, " bound 64"));
        }
        flow = flow.Afresh();
        derived.Clear();
        var condition = Fit(s.Nodes[0], Ty.Bool);
        Doubt(s.Nodes[0]);
        var head = flow;
        flow = head.Clone();
        Narrow(condition, true);
        var statements = Loop(body, result, [], 0);
        flow = head;
        if (condition.Type.IsUnknown) {
            return null;
        }
        var goes = new Logic(false, new Apply(Ty.Bool, UnaryOp.Not, Running), condition);
        return free ? Limited(s, nth, result, goes, bound, statements) : new Repeat(goes, 2, statements) { Waits = true };
    }

    /// <summary>A loop that faults when it would turn more than <paramref name="bound"/> times in one tick.</summary>
    Repeat Limited(Syntax s, int nth, Ty result, Expr condition, long bound, Seq<Statement> body) {
        var turns = new Read(Whole(new Variable("turns", Ty.U32, VariableKind.Local, s.Span)));
        before = [.. before ?? [], new Store(turns.Place, Constant(Ty.U32, 0))];
        return new Repeat(condition, bound + 1, body.Prepend(new Store(turns.Place, new Operate(Ty.U32, Arith.Add, Mode.Wrap, turns, Constant(Ty.U32, 1))))
            .Prepend(new Branch(new Comparison(Cmp.Eq, turns, Constant(Ty.U32, bound)), Past(s, nth, result), Seq<Statement>.Empty)).ToArray());
    }

    /// <summary>Checks a <c>for</c> that holds a <c>wait</c>. Its counter and its end are kept, so that it goes on in the same turn.</summary>
    Statement? WaitingFor(Syntax s, Token n, Syntax body, Ty result) {
        var nth = ++current.Loops;
        var parts = s.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Block).ToList();
        if (parts.Count < 2) {
            return null;
        }
        if (s.Nodes[^2].Kind == SyntaxKind.Block) {
            Error("R009", s.Nodes[^2].Span, new("The bound of a loop with a `wait` cannot have an `else`") { Help = "Remove it, or test the number of turns with `if` before the loop." }, Stand(new Span(parts[^1].Span.End, body.Span.Start), " "));
        }
        var kept = scripting!.Stands.SelectMany(w => w.Locals).FirstOrDefault(l => l.Loop < 0 && l.Declared == n.Span)?.Type ?? Ty.Unknown;
        Ty? type = ResultNode(s) is { } typed ? Type(typed) : Flexible(parts[0]) && Flexible(parts[1]) ? EitherNegative(parts[0], parts[1]) ? Ty.I32 : Ty.U32 : null;
        var (first, end) = type is null ? Pair(parts[0], parts[1], null) : (Fit(parts[0], type), Fit(parts[1], type));
        var usable = !first.Type.IsUnknown && !end.Type.IsUnknown;
        if (usable && (first.Type != end.Type || first.Type.Scalar is not { IsInt: true })) {
            Error("T001", parts[1].Span, new($"Loop bounds require matching integers, but found `{first.Type}` and `{end.Type}`") { Help = "Convert one of the ends." }, Stand(parts[0].Span, "0"), Stand(parts[1].Span, "1"));
            usable = false;
        } else if (usable && !kept.IsUnknown && kept.Bare != first.Type) {
            Error("A013", n.Span, new($"The counter `{s.TextOf(n)}` is kept over a `wait` and must declare its type") {
                Note = "While a script waits, the counters of the loops around it are part of the saved state.",
                Help = $"Write `for {s.TextOf(n)}: {first.Type} in {Text(new Span(parts[0].Span.Start, parts[1].Span.End))}`.",
            }, StandAt(n.End, $": {first.Type}"));
            usable = false;
        }
        var extra = s.Token(TokenKind.Inclusive) is null ? 0 : 1;
        var counter = new Variable(s.TextOf(n), usable && kept is Ty.Plain && kept.Bare == first.Type ? kept : first.Type, VariableKind.Local, n.Span);
        var stop = end is Literal ? null : new Variable("stop", end.Type, VariableKind.Local, n.Span);
        var free = Passes(body);
        var trips = !usable || first.Range.IsEmpty || end.Range.IsEmpty ? 0 : end.Range.High - first.Range.Low + extra;
        long? bound = parts.Count > 2 ? Whole(parts[2], "a loop's bound") ?? 1 : null;
        if (free && bound is null && trips > uint.MaxValue) {
            Error("R009", parts[1].Span, new("This loop may take more than `4294967295` turns in one tick") {
                Note = $"Its range allows `{trips}`, and a turn of this loop can pass without waiting.",
                Help = "Give each path through the loop a `wait`, or add `bound N` for the turns of one tick.",
            }, StandAt(parts[1].Span.End, " bound 1024"));
        }
        var walked = flow.Afresh();
        derived.Clear();
        flow = walked.Clone();
        Introduce(counter);
        flow.Assign(counter);
        turned[s.Span.Start] = (counter, stop, extra);
        if (usable) {
            if (stop is not null) {
                flow.Assign(stop);
                flow.Know(Whole(stop), end.Range);
                flow.Learn(new Term(counter, 0), 1 - extra, new Term(stop, 0));
            }
            flow.Know(Whole(counter), new Range(first.Range.Low, end.Range.High - 1 + extra).Meet(counter.Type.Domain));
        }
        var statements = Loop(body, result, [], 0);
        turned.Remove(s.Span.Start);
        Retire(counter);
        flow = walked;
        if (!usable) {
            return null;
        }
        hoisted.Add(counter);
        if (stop is not null) hoisted.Add(stop);
        // The step stands before the turn, so that `continue` reaches it.
        var (i, more, begun) = (new Read(Whole(counter)), Whole(new Variable("more", Ty.Bool, VariableKind.Local, n.Span)), Whole(new Variable("begun", Ty.Bool, VariableKind.Local, n.Span)));
        Expr last = stop is null ? end : new Read(Whole(stop)) { Range = end.Range };
        var next = new Store(Whole(counter), new Operate(first.Type, Arith.Add, Mode.Wrap, i, Constant(first.Type, 1)));
        var ends = new Statement[] { new Break() };
        var step = extra == 1 ? new Statement[] { new Branch(new Comparison(Cmp.Lt, i, last), new Statement[] { next }, ends) }
            : [next, new Branch(new Comparison(Cmp.Lt, i, last), Seq<Statement>.Empty, ends)];
        var turn = statements.Prepend(new Store(begun, Constant(Ty.Bool, 1))).Prepend(new Branch(new Read(begun), step, Seq<Statement>.Empty)).ToArray();
        List<Statement> enter = [new Store(Whole(counter), first), new Store(more, new Comparison(extra == 1 ? Cmp.Le : Cmp.Lt, i, last))];
        if (stop is not null) enter.Insert(0, new Store(Whole(stop), end));
        before = [new Store(more, Constant(Ty.Bool, 1)), new Store(begun, Constant(Ty.Bool, 0)), new Branch(Running, enter.ToArray(), Seq<Statement>.Empty)];
        return !free ? new Repeat(new Read(more), 2, turn) { Waits = true }
            : bound is { } given && trips > given ? Limited(s, nth, result, new Read(more), given, turn) : new Repeat(new Read(more), (long)BigInteger.Max(1, trips) + 1, turn);
    }

    /// <summary>Makes a <c>match</c> that holds a <c>wait</c>: which arm to take, or the one in which the script stood, and then the arms.</summary>
    Seq<Statement> WaitingMatch(Syntax s, Seq<Statement> chooses, Place arm, List<(Syntax Arm, Seq<Statement> Body)> arms) {
        var list = new List<Statement> { new Store(arm, Constant(Ty.U32, 0)), new Branch(Running, chooses, Seq<Statement>.Empty) };
        Seq<Statement> takes = Seq<Statement>.Empty;
        for (var i = arms.Count - 1; i >= 0; i--) {
            if (arms[i].Arm.Holds(SyntaxKind.Wait)) {
                list.Add(new Branch(StandsIn(arms[i].Arm), new Statement[] { new Store(arm, Constant(Ty.U32, i)) }, Seq<Statement>.Empty));
            }
            takes = new Statement[] { new Branch(new Comparison(Cmp.Eq, new Read(arm), Constant(Ty.U32, i)), arms[i].Body, takes) };
        }
        return list.Concat(takes).ToArray();
    }

    // ---- when a member's script is due

    // Of 4,000 members that wait, none is looked at. For each 64 places the state holds a tick (`Scripts.Rows`) before which none of their scripts goes on: whatever
    // makes one due sooner lowers it, and the pass after the tick looks only where it has come, and raises it again. It may be too early, after a removal or a stop,
    // and must never be too late. Behind these words lies a bit for each place that says whether it was given since the scripts of the last pass were looked for.
    // A script begins through its member's name, a reference that a loop or an `if let` gives, or in a function that is given one. The
    // function does not know the population, so whoever hands the reference on looks after the call.

    /// <summary>The members that addresses lead into, and the addresses that locals refer to.</summary>
    readonly Dictionary<Expr, (MemoryRead Crowd, Ty.Population Of, Expr Place)> members = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Variable, Expr> refers = [];
    /// <summary>
    /// Of a reference that is one of several, which an <c>if</c>, an <c>else</c> or a <c>match</c> gives, nobody knows the member while compiling. The variable that takes it has
    /// another one beside it: the address of the tick of the member's row, or of a word that nobody reads where it leads into no member.
    /// </summary>
    readonly Dictionary<Variable, Variable> several = [];
    /// <summary>The calls whose answers are kept while it is seen to when members are due.</summary>
    readonly Dictionary<Expr, Expr> answers = new(ReferenceEqualityComparer.Instance);

    static Ty.Array? RowsOf(IEnumerable<Ty> fields) => fields.OfType<Ty.Population>().Where(p => Waiting(p.Element)).Sum(p => 2 * p.Rows) is > 0 and var all ? new Ty.Array(Ty.U64, all) : null;

    /// <summary>How far behind the start of a population of this module its rows lie in what holds it, the state or a struct, or null if no member has a script.</summary>
    long? ToRows(Ty.Population p) {
        if (p.Home.Length > 0 || !Waiting(p.Element)) return null;
        // The rows lie in what holds the population: the state, or the struct that a population within one names before its last dot.
        var holder = p.IsWithin ? types.GetValueOrDefault(p.Field[..p.Field.LastIndexOf('.')]) as Ty.Record : OwnState();
        var field = Ty.Population.Key(p.Field);
        if (holder is not { IsBroken: false } || holder.Find(Scripts.Rows) is not (>= 0 and var rows)) {
            return null;
        }
        var offsets = Measure.Struct((StructType)holder.InMemory(), LayoutRule.State).Offsets;
        var before = holder.Members.TakeWhile(m => m.Name != field).Sum(m => m.Type is Ty.Population other && Waiting(other.Element) ? 2 * other.Rows : 0);
        return offsets[rows] + (8L * before) - offsets[holder.Find(field)];
    }
    static Expr RowAt(MemoryRead crowd, long rows, Expr place) => new Advance(Past(crowd.At, rows), new Operate(Ty.U32, Arith.Shr, Mode.Proved, new Retyped(Ty.U32, place) { Range = place.Range }, Constant(Ty.U32, 6)) { Range = new(place.Range.Low >> 6, place.Range.High >> 6) }, 8);

    /// <summary>The member of a population that an address leads into, or null for any other, also for a reference that a function was given and for one of several.</summary>
    (MemoryRead Crowd, Ty.Population Of, Expr Place)? Into(Expr at) => Origin(at) is { } from && members.TryGetValue(from, out var member) ? member : null;

    /// <summary>The address of the tick of the row of the member that an address leads into, or null if it leads into none.</summary>
    Expr? RowOf(Expr at) => Origin(at) is not { } from ? null : members.TryGetValue(from, out var member) ? ToRows(member.Of) is { } rows ? RowAt(member.Crowd, rows, member.Place) : null
        : new Read(Whole(several[((Read)from).Place.Root]));

    /// <summary>What an address was made from: an entry of <see cref="members"/>, or the name of one that <see cref="several"/> knows, or null.</summary>
    Expr? Origin(Expr at) {
        for (var next = at; ;) {
            if (members.ContainsKey(next) || next is Read { Place.Root: var one } && several.ContainsKey(one)) return next;
            switch (next) {
                case Advance a: next = a.From; break;
                case HeldPlace h: next = h.Address; break;
                case Retyped r: next = r.A; break;
                case Sequence q: next = q.Then; break;
                case Build { Type: Ty.View, Parts: [var start, ..] }: next = start; break;
                case Read { Place.Root: var v } when refers.TryGetValue(v, out var to) && !ReferenceEquals(to, next): next = to; break;
                default: return null;
            }
        }
    }

    /// <summary>A variable for the row beside one of several references. What begins it says that there is no member.</summary>
    (Statement Begin, Variable Row) NoRow() {
        var row = new Variable("row", Ty.Ptr, VariableKind.Local, current.Syntax.Span) { Mutable = true };
        return (new Store(Whole(row), new Buffer(8)), row);
    }

    /// <summary>The choice between two references. If one of them leads into a member, a variable takes the one that it gives, with the row beside it.</summary>
    Expr Either(Choose choice) {
        if (choice.Type is not (Ty.Ref or Ty.View { One: true })) return choice;
        var (a, b) = (RowOf(choice.A), RowOf(choice.B));
        if (a is null && b is null) return choice;
        var into = new Variable("chosen", choice.Type, VariableKind.Local, current.Syntax.Span) { Mutable = true };
        (var begin, several[into]) = NoRow();
        // The names in a way are there only in that.
        Statement[] Way(Expr e, Expr? row) => row is null ? [new Store(Whole(into), e)] : [new Store(Whole(into), e), new Store(Whole(several[into]), row)];
        flow.Assign(into);
        return new Sequence(new[] { new Declare(into), begin, new Branch(choice.Condition, Way(choice.A, a), Way(choice.B, b)) { Guessed = Branch.ByData(choice.Condition) } }, ReadPlace(Whole(into)));
    }

    /// <summary>Where the scripts of a value without arrays lie in it.</summary>
    static IEnumerable<int> Scripted(Ty type) => type is not Ty.Record r || !Waiting(r) ? [] : ScriptSymbol.Is(r) ? [0] : r.Members.SelectMany((m, i) => Waiting(m.Type) ? Scripted(m.Type).Select(at => Offset(r, i) + at) : []);
    static Ty.Record? ScriptIn(Ty type) => type is not Ty.Record r ? null : ScriptSymbol.Is(r) ? r : r.Members.Select(m => ScriptIn(m.Type)).FirstOrDefault(x => x is not null);
    /// <summary>When a script at an address goes on, and the variant at which it stands, which is 0 for none.</summary>
    static (Expr Due, Expr Tag) Told(Ty.Population p, Expr member, int script) => (new MemoryRead(Ty.U64, Past(member, script)) { Viewed = true }, new MemoryRead(PlaceType, Past(member, script + Offset(ScriptIn(p.Element)!, 1))) { Viewed = true });

    /// <summary>Lowers the row of a member to the tick at which its scripts go on, if one of them is due sooner than the row says.</summary>
    IEnumerable<Statement> Stirs((MemoryRead Crowd, Ty.Population Of, Expr Place) member) {
        var (crowd, p, place) = member;
        if (ToRows(p) is not { } rows) {
            yield break;
        }
        foreach (var script in Scripted(p.Element)) {
            var ((due, tag), row) = (Told(p, MemberAt(crowd, p, place), script), RowAt(crowd, rows, place));
            yield return new Branch(new Logic(true, new Comparison(Cmp.Ne, tag, Constant(PlaceType, 0)), new Comparison(Cmp.Lt, due, new MemoryRead(Ty.U64, row) { Viewed = true })),
                new Statement[] { new MemoryWrite(Ty.U64, row, Told(p, MemberAt(crowd, p, place), script).Due) }, Seq<Statement>.Empty);
        }
    }

    /// <summary>The same for the member that an address leads into. Of one of several only the row is known, and a tick that is too early does no harm.</summary>
    IEnumerable<Statement> Stirs(Expr at) => Into(at) is { } member ? Stirs(member) : RowOf(at) is { } row ? [new MemoryWrite(Ty.U64, row, Constant(Ty.U64, 0))] : [];

    /// <summary>Sees after a value is written into a member, or over it, to when the scripts are due that came with it.</summary>
    Statement? Stirring(Statement? write, MemoryRead place) => write is not null && Waiting(place.Type) && Stirs(place.At).ToArray() is { Length: > 0 } stirs
        ? new Branch(Constant(Ty.Bool, 1), stirs.Prepend(write).ToArray(), Seq<Statement>.Empty) : write;

    /// <summary>Marks a place as given just now, so that a pass that is under way does not take the member for the one that was due there.</summary>
    IEnumerable<Statement> Comes((MemoryRead Crowd, Ty.Population Of, Expr Place) member) {
        var (crowd, p, place) = member;
        if (ToRows(p) is not { } rows) yield break;
        var bit = new Operate(Ty.U64, Arith.Shl, Mode.Proved, Constant(Ty.U64, 1), new Cast(Ty.U64, ConvertOp.Convert, new Operate(Ty.U32, Arith.And, Mode.Proved, new Retyped(Ty.U32, place) { Range = place.Range }, Constant(Ty.U32, 63)) { Range = new(0, 63) }) { Range = new(0, 63) }) { Range = Range.Of(PType.Of(Kind.U64)) };
        yield return new MemoryWrite(Ty.U64, RowAt(crowd, rows + (8L * p.Rows), place), new Operate(Ty.U64, Arith.Or, Mode.Proved, new MemoryRead(Ty.U64, RowAt(crowd, rows + (8L * p.Rows), place)) { Viewed = true, Range = Range.Of(PType.Of(Kind.U64)) }, bit) { Range = Range.Of(PType.Of(Kind.U64)) });
    }

    /// <summary>Sees after a call to when the scripts of each member are due that it was given to change.</summary>
    Expr Stirred(Expr call, Seq<Expr> args) {
        var stirs = call.Type.IsUnknown ? [] : args.Where(a => a.Type is Ty.Ref { Target: var of } && Waiting(of) || a.Type is Ty.View { Writes: true, Element: Ty.Record one } && Waiting(one)).SelectMany(Stirs).ToList();
        if (stirs.Count == 0) {
            return call;
        }
        if (call.Type == Ty.None) {
            return new Sequence(stirs.Prepend(new Do(call)).ToArray(), new Build(Ty.None, Seq<Expr>.Empty));
        }
        var (store, answer) = Keep(call);
        var made = new Sequence(stirs.Prepend(store).ToArray(), answer) { Range = call.Range };
        if (ending.TryGetValue(call, out var facts)) ending[made] = facts;
        answers[made] = call;
        return made;
    }

    // ---- starting, stopping and asking

    /// <summary>The clock by which a script waits. It counts the ticks of the world, and is named here alone so that a script can have a clock of its own.</summary>
    Expr Clock(ScriptSymbol script) {
        if (where == Where.Tick) {
            current.Clock ??= new Variable("clock", Ty.U64, VariableKind.Local, script.Syntax.Span);
            return new Read(Whole(current.Clock));
        }
        // In an example it is the number of the last tick that was played.
        ticks ??= new Variable($"tick{Pir.Function.Made}", Ty.U64, VariableKind.Local, current.Syntax.Span) { Mutable = true };
        return new Operate(Ty.U64, Arith.Sub, Mode.Wrap, new Read(Whole(ticks)), Constant(Ty.U64, 1));
    }

    /// <summary>Reads <c>running</c> or <c>left</c> of a script.</summary>
    Expr ScriptMember(Expr from, Ty.Record type, string name, Span span, Span all) {
        var called = ScriptSymbol.NameOf(type);
        Expr Of(int member) {
            var (kind, place) = (type.Members[member].Type, from as MemoryRead);
            return place is null ? Part(from, kind, type.Members.Take(member).Sum(m => m.Type.Leaves.Count()), kind.Leaves.Count(), -1)
                : new MemoryRead(kind is Ty.Enum e ? e.Bared : kind, Past(place.At, Measure.Struct((StructType)type.ToLayout(), LayoutRule.State).Offsets[member])) { Viewed = true, Only = place.Only };
        }
        switch (name) {
            case "running":
                var at = Of(1);
                return new Comparison(Cmp.Ne, new Retyped(PlaceType, from is not MemoryRead && at.Type is Ty.Enum { Holds: true } e ? new Taken(e.Bared, at, null) : at), Constant(PlaceType, 0));
            case "ticks_left" when scripts.GetValueOrDefault(called) is { } script && (where == Where.Tick || showing):
                return Once(Of(0), due => new Choose(Ty.U32, new Comparison(Cmp.Gt, due, Clock(script)),
                    new Cast(Ty.U32, ConvertOp.Wrap, new Operate(Ty.U64, Arith.Min, Mode.Proved, new Operate(Ty.U64, Arith.Sub, Mode.Wrap, due, Clock(script)), Constant(Ty.U64, uint.MaxValue)) { Range = new(0, uint.MaxValue) }), Constant(Ty.U32, 0)));
            case "ticks_left":
                return Bad("N009", span, new($"Only `begin`, `tick` and scripts of its module know how long `{called}` still waits") {
                    Note = "It is worked out from the world's tick, which a function is not given.",
                    Help = $"Pass `{called}.left` as an argument.",
                }, Stand(all, "0"));
            default:
                return Bad("N010", span, new($"Script `{called}` has no member `{name}`") {
                    Owner = called, Name = name,
                    Note = $"It has `running`, `left`{(type.Members.Count > 2 ? ", `answer`" : "")} and `stop()`.",
                    Help = Nearest.To(name, ["running", "ticks_left", "answer", "stop"]) is { } near ? $"Did you mean `{near}`?" : null,
                }, Stand(all, "false"));
        }
    }

    /// <summary>Returns the script that a call starts or stops, with the place that says it, or null for any other call.</summary>
    (ScriptSymbol Script, Syntax Place, bool Stops)? Started(Syntax call) {
        if (scripts.Count == 0 || call is not { Kind: SyntaxKind.Invoke, Nodes: [var callee, ..] }) {
            return null;
        }
        if (callee.Kind == SyntaxKind.Name) {
            return scripts.TryGetValue(callee.Text, out var own) && !functions.ContainsKey(callee.Text) ? (own, callee, false) : null;
        }
        if (callee is not { Kind: SyntaxKind.Select, Nodes: [var left] } || callee.Token(TokenKind.Name) is not { } member || ModuleNamed(left)) {
            return null;
        }
        var stops = callee.TextOf(member) == "stop";
        if (!stops && !scripts.ContainsKey(callee.TextOf(member))) {
            return null;
        }
        if (stops && left.Kind == SyntaxKind.Name && scripts.TryGetValue(left.Text, out var named) && !locals.ContainsKey(left.Text)) {
            return (named, left, true);
        }
        var at = stops ? left : callee;
        var quiet = Quiet();
        return quiet.OfNobody(() => quiet.Lying(at)).Script.Type is Ty.Record r && ScriptSymbol.Is(r) && scripts.TryGetValue(ScriptSymbol.NameOf(r), out var script) ? (script, at, stops) : null;
    }

    void NotWritten(string name, Syntax at, Edit? instead = null) => Error("N011", at.Span, new($"Cannot assign to script `{name}`") {
        Help = $"Start it with `{name}(...)`, or stop it with `{name}.stop()`.",
    }, instead ?? Stand(at.Span, ""));

    Expr NoValue(Syntax call, Syntax callee) => Bad("T022", call.Span, new($"`{callee.Text}(...)` starts or stops a script and gives no value") {
        Help = "Write it as a statement of its own, and ask `running` for the state of the script.",
    }, Stand(call.Span, "false"));

    /// <summary>
    /// Finds the script of a member that a name names, which can be gone: nobody has no script that runs. Returns it with the names to ask for first and whether
    /// each lives.
    /// </summary>
    (Expr Script, List<(Statement Named, Expr Lives)> There) OfNobody(Func<Expr> find) {
        var outer = nobody;
        var there = nobody = [];
        var script = find();
        nobody = outer;
        return (script, there);
    }

    /// <summary>Whether <c>running</c> or <c>left</c> is asked of a script in a member of a population, where no <c>else</c> says what follows if the member is gone.</summary>
    bool AsksNobody(Syntax s, string name) => name is "running" or "ticks_left" && scripts.Count > 0 && where != Where.Shader && (failing is null || ahead is null)
        && s.Nodes[0] is { Kind: SyntaxKind.Select } script && script.Token(TokenKind.Name) is { } called && scripts.ContainsKey(script.TextOf(called)) && script.Holds(SyntaxKind.Element);

    Expr OfNobody(Syntax s, string name, Token member) {
        var (script, there) = OfNobody(() => BindPlace(s.Nodes[0], null));
        var value = Member(script, name, member.Span, s.Span);
        for (var i = value.Type.IsUnknown ? -1 : there.Count - 1; i >= 0; i--) {
            value = After(there[i].Named, value.Type == Ty.Bool ? new Logic(true, there[i].Lives, value) : new Choose(value.Type, there[i].Lives, value, Constant(value.Type, 0)) { Range = value.Range });
        }
        return value;
    }

    /// <summary>The place of a script that is to be written, also in an element of the new state of a <c>migrate</c>.</summary>
    Expr Lying(Syntax at) {
        var saved = writing;
        if (where == Where.Migrate) writing = RootOf(at).Span;
        var place = Unwrapped(() => BindPlace(at, null, writable: true));
        writing = saved;
        return place;
    }

    /// <summary>Checks a call that starts a script or stops it. Both only write where it stands: a script begins after the <c>tick</c> block.</summary>
    Statement? Starting(Syntax call, ScriptSymbol script, Syntax at, bool stops) {
        if (at.Kind == SyntaxKind.Name && script.Of is { } each) {
            Error("N009", at.Span, new($"Each `{each}` has its own script `{script.Name}`") {
                Help = $"Name the one that is meant, as in `cars[i].{script.Name}{(stops ? ".stop()" : "(...)")}`.",
            }, Stand(call.Span, ""));
            return null;
        }
        if (at.Kind == SyntaxKind.Name && where == Where.Migrate && stops) {
            // The one thing that an authored migration can do with a script, whose place in the code before means nothing here.
            if (!Counted(call, call.Nodes[0].Text, 0)) return null;
            flow.Assign(Field(script).Root);
            return Rests(script);
        }
        if (at.Kind == SyntaxKind.Name && where != Where.Tick) {
            Error("N009", at.Span, new($"Script `{script.Name}` belongs to the state, which only `begin`, `tick` and scripts reach by name") {
                Help = $"Write `own.{script.Name}{(stops ? ".stop()" : script.Parameters.Count == 0 ? "()" : "(...)")}`, where `own` is a parameter of type `&State`.",
            }, Stand(call.Span, ""));
            return null;
        }
        if (script.Exported && !showing) {
            Error("N009", at.Span, new($"This module cannot {(stops ? "stop" : "start")} `{script.Name}`, which it exports") {
                Note = "It runs for the world that asked, and what it returns is the answer.",
                Help = stops ? "Set a state field, and let the script look at it and return." : "Ask for it from another world, or start a script without `export` here.",
            }, Stand(call.Span, ""));
            return null;
        }
        var types = stops ? [] : script.Parameters.Select(p => p.Type).ToArray();
        var names = new Seq<string>(stops ? [] : script.Parameters.Select(p => p.Name));
        if (!Counted(call, call.Nodes[0].Text, types.Length, types, names: names) || !ByName(call, call.Nodes[0].Text, names) || types.Any(t => !Keeps(t)) || Arguments(call, types) is not { } args || !stops && !Satisfies(call, script.Name, script.Facts, args)) {
            return null;
        }
        current.Starts.Add((script.Name, call.Span));
        if (!stops || at.Kind == SyntaxKind.Name) {
            Noted(at.Kind == SyntaxKind.Name ? at.Span : NamedIn(call).Span, "", script.Name, null, Uses.Calls);
        }
        if (script == scripting && script.Comes && RootOf(at) is { Kind: SyntaxKind.Name } root && root.Text == script.Each) {
            Itself(script.Name, call.Span, null);
            return null;
        }
        var start = script.Places.Values[1];
        var value = stops ? Rested(script) : Held(script, Constant(Ty.U64, 0),
            start.Of is Ty.Record of ? new Filled(script.Places, start, new Build(of, args)) : Worded(script.Places, script.Places.Worded(start, [])));
        var (to, there) = OfNobody(() => Storing(call.Span, () => Lying(at)));
        if (to is MemoryRead { Only: true }) {
            Error("N011", at.Span, new($"Cannot {(stops ? "stop" : "start")} `{script.Name}` through a read-only view") { Help = "Take the state as `&State`." }, Stand(call.Span, ""));
            return null;
        }
        if (to is MemoryRead m) {
            flow.Wrote(SpotOf(m.At), script.Type);
            current.Effect |= Effect.Sim;
            // One that is started is due at once.
            Statement[] starts = !stops && RowOf(m.At) is { } row ? [new MemoryWrite(Ty.U64, row, Constant(Ty.U64, 0))] : [];
            if (there.Count == 0) return starts.Length == 0 ? new MemoryWrite(script.Type!, m.At, value) : new Branch(Constant(Ty.Bool, 1), starts.Prepend(new MemoryWrite(script.Type!, m.At, value)).ToArray(), Seq<Statement>.Empty);
            // What it is given is worked out first, since that may remove the member.
            var (first, given) = Keep(value);
            Seq<Statement> then = starts.Prepend(new MemoryWrite(script.Type!, m.At, given)).ToArray();
            for (var i = there.Count - 1; i >= 0; i--) then = new[] { there[i].Named, new Branch(there[i].Lives, then, Seq<Statement>.Empty) };
            return new Branch(Constant(Ty.Bool, 1), then.Prepend(first).ToArray(), Seq<Statement>.Empty);
        }
        if (to is not Read { Place: var p }) {
            return null;
        }
        if (p.Root.Kind != VariableKind.State && !p.Root.Mutable) {
            Error("N011", at.Span, new($"Cannot {(stops ? "stop" : "start")} `{script.Name}` of `{p.Root.Name}`, which is a copy") {
                Note = $"A script goes on where its `{script.Of}` lies in the state, and nothing writes this one back.",
                Help = $"Take a reference with `&`, as in `for (id, one) in &flock` or `if let one = &flock[id]`, or name the place itself, as in `cars[i].{script.Name}{(stops ? ".stop()" : "(...)")}`.",
            }, Stand(call.Span, ""));
            return null;
        }
        flow.Forget(p.Root);
        return new Store(p, value);
    }

    /// <summary>
    /// Goes on with each script that is due, in the order of their declaration, after the block of a tick. It reads and calls in memory, where the block has
    /// stored its fields: a tick in which nothing is due writes nothing for its scripts.
    /// </summary>
    Seq<Statement> Pass(FunctionSymbol tick) {
        if (scripts.Count == 0 && !ShowsLeft || module.State is not { } state) {
            return Seq<Statement>.Empty;
        }
        var (self, env) = (new Variable("self", Ty.Ptr, VariableKind.Local, default), new Variable("env", Ty.Ptr, VariableKind.Local, default));
        tick.Given = (self, env);
        var (outer, around) = (current, where);
        (current, where) = (tick, Where.Tick);
        var list = new List<Statement>();
        var fields = Measure.Struct(state.Root, state.Rule).Offsets;
        foreach (var s in scripts.Values) {
            var before = list.Count;
            if (s.Of is null) {
                list.Add(Going(s, Past(new Read(Whole(self)), fields[Field(s).Root.Index])));
            } else {
                BigInteger number = 0;
                foreach (var f in module.Fields.Where(f => Lies(f.Variable.Type, s.Of))) {
                    list.AddRange(Each(s, f.Variable.Type, Past(new Read(Whole(self)), fields[f.Variable.Index]), Constant(Ty.U32, number)));
                    number += Counted(f.Variable.Type, s.Of);
                }
            }
            // Marked at the tick itself: a kept body moves all its places along with its own text.
            list.Skip(before).ToList().ForEach(x => x.Start = tick.Syntax.Span.Start);
            // A script that was refused before its body was read has no step, and so nothing that the tick calls.
            if (s.Step is not null) tick.Calls.Add((s.Step, Span.At(tick.Syntax.Span.Start)));
        }
        foreach (var f in module.Fields.Where(f => Unsettled(f.Variable.Type))) {
            foreach (var settle in Settle(f.Variable.Type, Past(new Read(Whole(self)), fields[f.Variable.Index]))) {
                settle.Start = tick.Syntax.Span.Start;
                list.Add(settle);
            }
        }
        // Settles the rows of each population whose members have scripts, also of those in the structs of a field, in each element of its arrays.
        static bool Unsettled(Ty type) => type switch {
            Ty.Population p => Waiting(p.Element),
            Ty.Record r => r.Members.Any(m => Unsettled(m.Type)),
            Ty.Array a => Unsettled(a.Flat.Element),
            _ => false,
        };
        IEnumerable<Statement> Settle(Ty type, Expr at) {
            if (type is Ty.Population p) {
                return [Settled(p, at)];
            }
            if (type is Ty.Record r) {
                return r.Members.Select((m, i) => (m, i)).Where(x => Unsettled(x.m.Type)).SelectMany(x => Settle(x.m.Type, Past(at, Offset(r, x.i)))).ToList();
            }
            var (element, count) = ((Ty.Array)type).Flat;
            var i0 = new Variable("i", Ty.U32, VariableKind.Local, default);
            var turn = new Read(Whole(i0)) { Range = new(0, count - 1) };
            return [new Count(i0, Constant(Ty.U32, 0), Constant(Ty.U32, count), count, Settle(element, new Advance(at, turn, new Ty.View(element, false).Stride)).ToArray())];
        }

        // Whether the script that lies at an address is due, and goes on with it if it is.
        Expr Due(ScriptSymbol s, Expr at) => new Logic(true, new Comparison(Cmp.Le, new MemoryRead(Ty.U64, Past(at, Offset(s.Type!, 0))), Clock(s)),
            new Comparison(Cmp.Ne, new MemoryRead(PlaceType, Past(at, Offset(s.Type!, 1))), Constant(PlaceType, 0)));
        Branch Going(ScriptSymbol s, Expr at, params Expr[] more) {
            return new(Due(s, at), new Statement[] { new Do(new Invoke(new Callee.Local(s.Step), new Expr[] { new Read(Whole(self)), new Read(Whole(env)) }.Concat(more).ToArray())) }, Seq<Statement>.Empty);
        }
        // Goes on with the scripts of a population's members in the order of their places. Who is due is settled before the first of them goes on, a bit for each place, and
        // `add` marks a place that it gives meanwhile. So no free place that a member takes says in which tick its script begins. One that is gone when its turn comes
        // left nothing in its place that could run.
        IEnumerable<Statement> Crowd(ScriptSymbol s, Ty.Population p, Expr from, Expr number) {
            const int bits = 64;
            Read Local(string called, Ty type, Range? of = null) => new(Whole(new Variable(called, type, VariableKind.Local, default))) { Range = of ?? Range.Of(type.Pir!) };
            static Expr Op(Ty type, Arith op, Expr a, Expr b, Range of) => new Operate(type, op, Mode.Proved, a, b) { Range = of };
            static MemoryRead Word(Expr at) => new(Ty.U64, at) { Viewed = true, Range = Range.Of(PType.Of(Kind.U64)) };
            var (spots, u64) = (Spots(p.Element, s.Of!).ToList(), Range.Of(PType.Of(Kind.U64)));
            var (at, zero, rows) = (new MemoryRead(p, from) { Viewed = true }, Constant(Ty.U64, 0), ToRows(p)!.Value);
            var (turns, any, word, left, place) = (Local("turns", Ty.Ptr), Local("any", Ty.U64), Local("word", Ty.U32, new(0, p.Rows - 1)), Local("left", Ty.U64), Local("place", Ty.U32, new(0, p.Count - 1)));
            var due = spots.Select(_ => Local("due", Ty.U64)).ToArray();
            var inside = ((Ty.Ref)s.Step.Parameters[0].Type).Target is var r ? Offset(r, r.Find(s.Name)) : 0;
            Expr Row(long start) => new Advance(Past(from, start), word, 8);
            Expr Turn(int i) => new Advance(Past(turns, 8 * i), word, 8 * spots.Count);
            Expr Bit() => Op(Ty.U64, Arith.Shl, Constant(Ty.U64, 1), new Cast(Ty.U64, ConvertOp.Convert, Op(Ty.U32, Arith.And, place, Constant(Ty.U32, bits - 1), new(0, bits - 1))) { Range = new(0, bits - 1) }, u64);
            Expr Has(Expr of) => new Comparison(Cmp.Ne, Op(Ty.U64, Arith.And, of, Bit(), u64), zero);
            Expr Spot(int i) => Past(MemberAt(at, p, place), spots[i]);
            // Takes the lowest bit that is left, and says which place it is.
            Statement[] Next() {
                var bit = new Cast(Ty.U32, ConvertOp.Wrap, new Apply(Ty.U64, UnaryOp.Tzcnt, left) { Range = new(0, bits - 1) }) { Range = new(0, bits - 1) };
                return [
                    new Store(place.Place, Op(Ty.U32, Arith.Add, Op(Ty.U32, Arith.Mul, word, Constant(Ty.U32, bits), new(0, bits * (p.Rows - 1))), bit, new(0, (bits * p.Rows) - 1))),
                    new Store(left.Place, Op(Ty.U64, Arith.And, left, new Operate(Ty.U64, Arith.Sub, Mode.Wrap, left, Constant(Ty.U64, 1)) { Range = u64 }, u64)),
                ];
            }
            Repeat Bits(IEnumerable<Statement> turn) => new(new Comparison(Cmp.Ne, left, zero), bits + 1, Next().Concat(turn).ToArray());
            yield return new Store(turns.Place, new Buffer(8 * p.Rows * spots.Count));
            yield return new Store(any.Place, zero);
            yield return new Count(word.Place.Root, Constant(Ty.U32, 0), Constant(Ty.U32, p.Rows), p.Rows, [
                new Branch(new Comparison(Cmp.Ne, Word(Row(rows + (8L * p.Rows))), zero), new Statement[] { new MemoryWrite(Ty.U64, Row(rows + (8L * p.Rows)), zero) }, Seq<Statement>.Empty),
                new Branch(new Comparison(Cmp.Le, Word(Row(rows)), Clock(s)), [
                    .. due.Select(d => new Store(d.Place, zero)),
                    new Store(left.Place, Word(Row(0))),
                    Bits(due.Select((d, i) => new Branch(Due(s, Past(Spot(i), inside)), new Statement[] { new Store(d.Place, Op(Ty.U64, Arith.Or, d, Bit(), u64)) }, Seq<Statement>.Empty))),
                    .. due.SelectMany((d, i) => new Statement[] { new MemoryWrite(Ty.U64, Turn(i), d), new Store(any.Place, Op(Ty.U64, Arith.Or, any, d, u64)) }),
                ], Seq<Statement>.Empty),
            ]);
            var goes = spots.Select((_, i) => {
                var nth = Op(Ty.U32, Arith.Add, Op(Ty.U32, Arith.Mul, place, Constant(Ty.U32, spots.Count), new(0, ((long)p.Count - 1) * spots.Count)), Constant(Ty.U32, i), new(0, ((long)p.Count * spots.Count) - 1));
                // A script that takes the name of a member of a population in a struct is given where that population is, and the place.
                var whole = new Operate(Ty.U32, Arith.Add, Mode.Wrap, number, nth);
                Statement goes = Going(s, Past(Spot(i), inside), s.Within is not null && s.Id is not null ? [Spot(i), whole, new Build(Ty.View.Of(p, true), new Expr[] { from.Type == Ty.Ptr ? from : new Retyped(Ty.Ptr, from) }), place] : [Spot(i), whole]);
                return spots.Count == 1 ? goes : new Branch(Has(Word(Turn(i))), new[] { goes }, Seq<Statement>.Empty);
            }).ToArray();
            yield return new Branch(new Comparison(Cmp.Ne, any, zero), new Statement[] {
                new Count(word.Place.Root, Constant(Ty.U32, 0), Constant(Ty.U32, p.Rows), p.Rows, new Statement[] {
                    new Store(left.Place, Enumerable.Range(1, spots.Count - 1).Aggregate((Expr)Word(Turn(0)), (all, i) => Op(Ty.U64, Arith.Or, all, Word(Turn(i)), u64))),
                    Bits([new Branch(Has(Word(Row(rows + (8L * p.Rows)))), Seq<Statement>.Empty, goes)]),
                }),
            }, Seq<Statement>.Empty);
        }
        // Says anew for each row that has come when the first of its scripts goes on. A script that asks in every tick keeps its row, and nothing is written.
        Count Settled(Ty.Population p, Expr from) {
            const int bits = 64;
            Read Local(string called, Ty type, Range? of = null) => new(Whole(new Variable(called, type, VariableKind.Local, default))) { Range = of ?? Range.Of(type.Pir!) };
            var (word, left, place, first) = (Local("word", Ty.U32, new(0, p.Rows - 1)), Local("left", Ty.U64), Local("place", Ty.U32, new(0, p.Count - 1)), Local("first", Ty.U64));
            var at = new MemoryRead(p, from) { Viewed = true };
            var row = new Advance(Past(from, ToRows(p)!.Value), word, 8);
            var bit = new Cast(Ty.U32, ConvertOp.Wrap, new Apply(Ty.U64, UnaryOp.Tzcnt, left) { Range = new(0, bits - 1) }) { Range = new(0, bits - 1) };
            var look = new List<Statement> {
                new Store(place.Place, new Operate(Ty.U32, Arith.Add, Mode.Proved, new Operate(Ty.U32, Arith.Mul, Mode.Proved, word, Constant(Ty.U32, bits)) { Range = new(0, bits * (p.Rows - 1)) }, bit) { Range = new(0, (bits * p.Rows) - 1) }),
                new Store(left.Place, new Operate(Ty.U64, Arith.And, Mode.Proved, left, new Operate(Ty.U64, Arith.Sub, Mode.Wrap, left, Constant(Ty.U64, 1)) { Range = left.Range }) { Range = left.Range }),
            };
            foreach (var script in Scripted(p.Element)) {
                var (due, tag) = Told(p, MemberAt(at, p, place), script);
                look.Add(new Branch(new Comparison(Cmp.Ne, tag, Constant(PlaceType, 0)), new Statement[] { new Store(first.Place, new Operate(Ty.U64, Arith.Min, Mode.Proved, first, due) { Range = first.Range }) }, Seq<Statement>.Empty));
            }
            return new Count(word.Place.Root, Constant(Ty.U32, 0), Constant(Ty.U32, p.Rows), p.Rows, new Statement[] {
                new Branch(new Comparison(Cmp.Le, new MemoryRead(Ty.U64, row) { Viewed = true }, new Read(Whole(tick.Clock!))), new Statement[] {
                    new Store(first.Place, Constant(Ty.U64, ulong.MaxValue)),
                    new Store(left.Place, new MemoryRead(Ty.U64, new Advance(from, word, 8)) { Viewed = true, Range = left.Range }),
                    new Repeat(new Comparison(Cmp.Ne, left, Constant(Ty.U64, 0)), bits + 1, look.ToArray()),
                    new Branch(new Comparison(Cmp.Ne, first, new MemoryRead(Ty.U64, row) { Viewed = true }), new Statement[] { new MemoryWrite(Ty.U64, row, first) }, Seq<Statement>.Empty),
                }, Seq<Statement>.Empty),
            });
        }
        // Visits each struct that has the script, in the order in which they lie in the state, with its number among them.
        IEnumerable<Statement> Each(ScriptSymbol s, Ty type, Expr at, Expr number) {
            if (type is Ty.Population crowd) {
                return Crowd(s, crowd, at, number);
            }
            if (type is Ty.Record r && r.Name == s.Of && r.Home == "") {
                return [Going(s, Past(at, Offset(r, r.Find(s.Name))), at, number)];
            }
            if (type is Ty.Record holds) {
                var (all, nth) = (new List<Statement>(), number);
                foreach (var (m, i) in holds.Members.Select((m, i) => (m, i)).Where(x => Lies(x.m.Type, s.Of!))) {
                    all.AddRange(Each(s, m.Type, Past(at, Offset(holds, i)), nth));
                    nth = new Operate(Ty.U32, Arith.Add, Mode.Wrap, nth, Constant(Ty.U32, Counted(m.Type, s.Of!)));
                }
                return all;
            }
            var (element, count) = ((Ty.Array)type).Flat;
            var i0 = new Variable("i", Ty.U32, VariableKind.Local, default);
            var turn = new Read(Whole(i0)) { Range = new(0, count - 1) };
            var next = new Operate(Ty.U32, Arith.Add, Mode.Wrap, number, new Operate(Ty.U32, Arith.Mul, Mode.Wrap, turn, Constant(Ty.U32, Counted(element, s.Of!))));
            return [new Count(i0, Constant(Ty.U32, 0), Constant(Ty.U32, count), count, Each(s, element, new Advance(at, turn, new Ty.View(element, false).Stride), next).ToArray())];
        }
        if (ShowsLeft) {
            var at = fields[module.Fields.First(f => f.Variable.Name == Scripts.Clock).Variable.Index];
            var now = tick.Clock ??= new Variable("clock", Ty.U64, VariableKind.Local, default);
            list.Insert(0, new MemoryWrite(Ty.U32, Past(new Read(Whole(self)), at), new Cast(Ty.U32, ConvertOp.Wrap, new Read(Whole(now)))));
        }
        (current, where) = (outer, around);
        return list.ToArray();
    }

    /// <summary>
    /// Whether a pass of this module shows how long a script still waits. A shader does not know the tick, so the module then keeps its low half in state:
    /// one word in each tick, however many scripts wait.
    /// </summary>
    bool ShowsLeft => showsLeft ??= module.Syntax.All(SyntaxKind.Pass).Any(Shows);
    bool? showsLeft;
    bool Shows(Syntax s) => s is { Kind: SyntaxKind.Select, Nodes: [var of] } && s.Token(TokenKind.Name) is { } member && s.TextOf(member) == "ticks_left" && NamesScript(of) || s.Nodes.Any(Shows);

    /// <summary>Whether <paramref name="s"/> ends in the name of a script of this module, or of one in the exported state of an owner input.</summary>
    bool NamesScript(Syntax s) {
        if (s.Kind == SyntaxKind.Name) {
            return scripts.ContainsKey(s.Text) && !locals.ContainsKey(s.Text);
        }
        if (s is not { Kind: SyntaxKind.Select, Nodes: [var of] } || s.Token(TokenKind.Name) is not { } member) {
            return false;
        }
        var name = s.TextOf(member);
        return scripts.ContainsKey(name) || of.Kind == SyntaxKind.Name && module.Syntax.All(SyntaxKind.Input).Where(i => i.Name(1) == of.Text).Select(i => OwnerOf(module.Syntax, i)?.Name).FirstOrDefault() is { } owner
            && doors.To(owner)?.Type("State") is Ty.Record state && state.Find(name) is >= 0 and var i && ScriptSymbol.Is(state.Members[i].Type);
    }

    /// <summary>Reads <c>running</c> or <c>left</c> of a script in a pass, where <paramref name="at"/> is the script.</summary>
    Expr ScriptShown(Syntax s, Syntax inner, ShownPlace at, string name) {
        Expr Of(ShownPlace place) => ShownAt(s.Span, inner.Span, place);
        var tag = Of(at with { Offset = at.Offset + Measure.Struct((StructType)at.Type.ToLayout(), LayoutRule.State).Offsets[1], Type = PlaceType });
        var runs = new Comparison(Cmp.Ne, tag, Constant(Ty.U32, 0));
        if (name == "running") {
            return runs;
        }
        // The low halves are enough while no `wait` lasts 2^31 ticks from now.
        var clock = module.Fields.First(f => f.Variable.Name == Scripts.Clock).Variable;
        var ahead = new Cast(Ty.I32, ConvertOp.Wrap, new Operate(Ty.U32, Arith.Sub, Mode.Wrap, Of(at with { Type = Ty.U32 }), Of(new ShownPlace(clock, 0, Seq<(Expr, int)>.Empty, Ty.U32, at.At))));
        return Once(ahead, left => new Choose(Ty.U32, new Logic(true, runs, new Comparison(Cmp.Gt, left, Constant(Ty.I32, 0))), new Cast(Ty.U32, ConvertOp.Wrap, left), Constant(Ty.U32, 0)));
    }

    /// <summary>Whether a value of <paramref name="type"/> holds a struct of this module of the given name, by itself or in arrays and other structs.</summary>
    static bool Lies(Ty type, string of) => type is Ty.Record r ? r.Name == of && r.Home == "" || r.Members.Any(m => Lies(m.Type, of)) : type is Ty.Array a ? Lies(a.Element, of) : type is Ty.Population p ? Lies(p.Element, of) : type is Ty.Enum e && e.Values.Any(v => v.Of is not null && Lies(v.Of, of));
    static BigInteger Counted(Ty type, string of) => type switch {
        Ty.Record r => r.Name == of && r.Home == "" ? 1 : r.Members.Aggregate(BigInteger.Zero, (n, m) => n + Counted(m.Type, of)),
        Ty.Array a => a.Count * Counted(a.Element, of),
        Ty.Population p => p.Count * Counted(p.Element, of),
        _ => 0,
    };
    /// <summary>Where in a value without arrays each struct of the given name lies.</summary>
    static IEnumerable<int> Spots(Ty type, string of) => type is not Ty.Record r ? [] : r.Name == of && r.Home == "" ? [0] : r.Members.SelectMany((m, i) => Lies(m.Type, of) ? Spots(m.Type, of).Select(at => Offset(r, i) + at) : []);
    /// <summary>
    /// Takes the mark of a run from a member that is added. It can be a copy of the one whose script runs just now, and take its place: then that run would
    /// take the new member for its own.
    /// </summary>
    static IEnumerable<Statement> Unmarked(Ty type, Expr at) => type is not Ty.Record r || !Waiting(r) ? []
        : ScriptSymbol.Is(r) ? [new Branch(new Comparison(Cmp.Eq, new MemoryRead(Ty.U64, at) { Viewed = true }, Constant(Ty.U64, ScriptSymbol.Runs)), new Statement[] { new MemoryWrite(Ty.U64, at, Constant(Ty.U64, 0)) }, Seq<Statement>.Empty)]
        : r.Members.SelectMany((m, i) => Unmarked(m.Type, Waiting(m.Type) ? Past(at, Offset(r, i)) : at));

    /// <summary>The name of a script that a value holds and that this module does not run, since a struct's scripts go on in the state of its own module.</summary>
    static string? Foreign(Ty type) => type switch {
        Ty.Record { Home: not (null or "") } r when r.Members.FirstOrDefault(m => ScriptSymbol.Is(m.Type)) is { } script => $"{r}.{script.Name}",
        Ty.Record r => r.Members.Select(m => Foreign(m.Type)).FirstOrDefault(x => x is not null),
        Ty.Array a => Foreign(a.Element),
        Ty.Population p => Foreign(p.Element),
        Ty.Enum e => e.Values.Select(v => v.Of is null ? null : Foreign(v.Of)).FirstOrDefault(x => x is not null),
        _ => null,
    };
    /// <summary>Whether a value holds a script, whose deadline is a tick of this world.</summary>
    static bool Waiting(Ty type) => ScriptSymbol.Is(type) || type switch {
        Ty.Record r => r.Members.Any(m => Waiting(m.Type)), Ty.Array a => Waiting(a.Element), Ty.Population p => Waiting(p.Element), Ty.Maybe m => Waiting(m.Of), Ty.Enum e => e.Values.Any(v => v.Of is not null && Waiting(v.Of)), _ => false,
    };

    /// <summary>Declares the function of a script that each struct has, and looks where in the state those structs lie.</summary>
    void Shared(ScriptSymbol script, string of) {
        var p = script.Syntax.Child(SyntaxKind.Parameters)!.Value.Nodes[script.Skips - 1];
        var type = Reference(p.Nodes[^1]);
        if (type is not Ty.Ref { Target: { Home: "" } target } || !module.Declarations.TryGetValue(of, out var declared0) || target.Find(script.Name) < 0) {
            if (!type.IsUnknown) {
                Error("T026", p.Nodes[^1].Span, new($"Script `{script.Name}` needs a struct of this module, not `{type}`") {
                    Note = "Each value of the struct then has a script of its own, which is held in it.",
                    Help = "Declare the struct here, without lanes.",
                }, Stand(p.Span, ""));
            }
            return;
        }
        foreach (var f in module.Fields.Where(f => Lies(f.Variable.Type, of))) {
            // A struct held as a value lies in registers while the tick runs, and one in an enum can go while its script runs.
            if (f.Variable.Type is Ty.Population { Element: var held } && Rowed(held)) {
                Error("T026", f.Type, new($"`{of}` has script `{script.Name}`, and lies in an array within a member of `{f.Variable.Name}`") {
                    Note = "A script goes on in a member itself, and in no array that the member holds yet.",
                    Help = $"Hold each `{of}` as a member of its own name, or in a population beside this one.",
                }, Stand(f.Type, $"[{of}; 1]"));
                return;
            }
            if (!f.Variable.Type.InPlace || Hidden(f.Variable.Type)) {
                Error("T026", f.Type, new($"`{of}` has script `{script.Name}` and must lie in an array") {
                    Note = f.Variable.Type.InPlace ? "In an enum or an optional value it could go while its script runs." : "A script goes on in the place where its struct lies.",
                    Help = f.Variable.Type.InPlace ? "Hold the structs themselves, and say in a member which of them are there." : $"Declare `{f.Variable.Name}: [{of}; 1]`.",
                }, Stand(f.Type, $"[{of}; 1]"));
                return;
            }
        }
        var homes = module.Fields.Where(f => Lies(f.Variable.Type, of)).ToList();
        script.Crowds.AddRange(homes.Where(f => f.Variable.Type is Ty.Population));
        // Or every struct with the script is a member of one population that lies in structs, as `Herd.flock` in `herds: [Herd; 4]`.
        if (script.Crowds.Count == 0 && homes.Count > 0 && !homes.Any(f => Outside(f.Variable.Type, of)) && homes.SelectMany(f => Nested(f.Variable.Type, of)).DistinctBy(x => x.Field).ToList() is [var within]) {
            script.Within = within;
        }
        script.Comes = homes.Count > 0 && (homes.Count == script.Crowds.Count || script.Within is not null);
        if (script.Id is { } id && Type(id.Nodes[^1]) is { IsUnknown: false } named && !(homes is [{ Variable.Type: Ty.Population only }] && only.Name == named && only.Element == target || script.Within is { } w && w.Name == named && w.Element == target)) {
            Error("T026", id.Span, new(named is Ty.Record { Names: var (field, _) } ? $"Script `{script.Name}` takes the name of a member of `{field}`, and each `{of}` that has it must be one" : $"Script `{script.Name}` cannot begin with a `{named}`, which no start gives it") {
                Note = $"What stands before `{script.Each}: &{of}` is the name of that member, as in `for (id, one) in &flock`.",
                Help = $"Leave it out, or hold each `{of}` in that population alone.",
            }, Stand(new Span(id.Span.Start, p.Span.Start), ""));
            return;
        }
        script.Many = (long)BigInteger.Min(long.MaxValue, module.Fields.Aggregate(BigInteger.Zero, (n, f) => n + Counted(f.Variable.Type, of)));
        if (script.Many == 0) {
            Error("T026", p.Nodes[^1].Span, new($"No array or population of the state holds a `{of}`, so script `{script.Name}` never runs") { Help = $"Declare a state field such as `all: [{of}; 4]`." }, Stand(p.Span, ""));
            return;
        }
        script.Step = new FunctionSymbol(script.Name, script.Syntax) { Effect = Effect.Sim, Script = script };
        // Where a member can be removed while its script runs, the source names a reference that ends then (`Whose`).
        script.Step.Parameters.Add(new Variable(script.Crowds.Count == 0 && script.Within is null ? script.Each! : script.Each + Pir.Function.Made, type, VariableKind.Parameter, p.Token(TokenKind.Name)!.Value.Span, 0));
        script.Step.Parameters.Add(new Variable(Nth, Ty.U32, VariableKind.Parameter, default, 1));
        if (script.Within is { } crowd && script.Id is not null) {
            script.Step.Parameters.Add(new Variable(Crowd, Ty.View.Of(crowd, true), VariableKind.Parameter, default, 2));
            script.Step.Parameters.Add(new Variable(PlaceGiven, Ty.U32, VariableKind.Parameter, default, 3));
        }
        module.Functions.Add(script.Step);

        bool Hidden(Ty t) => t switch { Ty.Array a => Hidden(a.Element), Ty.Population p => Hidden(p.Element), Ty.Record r => r.Members.Any(m => Hidden(m.Type)), Ty.Enum => Lies(t, of), _ => false };
        bool Rowed(Ty t) => t is Ty.Array a ? Lies(a.Element, of) : t is Ty.Record r && r.Members.Any(m => Rowed(m.Type));
    }
    /// <summary>The parameter that tells a script of a struct which of them it runs for. No source can name it.</summary>
    const string Nth = "number" + Pir.Function.Made;
    /// <summary>The parameters that tell a script that takes the name of a member of a population in a struct where that population lies, and the place.</summary>
    const string Crowd = "crowd" + Pir.Function.Made, PlaceGiven = "place" + Pir.Function.Made;

    /// <summary>Whether a type holds a struct <paramref name="of"/> other than as the member of a population that lies in a struct or array.</summary>
    static bool Outside(Ty t, string of) => t switch {
        Ty.Record r => r.Name == of && r.Home == "" || r.Members.Any(m => Outside(m.Type, of)),
        Ty.Array a => Outside(a.Element, of),
        Ty.Population p => p.Element is not Ty.Record { Home: "" } e || e.Name != of ? Outside(p.Element, of) : false,
        _ => false,
    };

    /// <summary>The populations within a type whose members are the struct <paramref name="of"/>.</summary>
    static IEnumerable<Ty.Population> Nested(Ty t, string of) => t switch {
        Ty.Population p when p.Element is Ty.Record { Home: "" } e && e.Name == of => [p],
        Ty.Population p => Nested(p.Element, of),
        Ty.Record r => r.Members.SelectMany(m => Nested(m.Type, of)),
        Ty.Array a => Nested(a.Element, of),
        _ => [],
    };

    void Itself(string script, Span at, string? through) => Error("E016", at, new($"Script `{script}` starts or stops itself{(through is { } name ? $" through {FunctionSymbol.Said(name)}" : "")}") {
        Note = "Its next `wait` would write another place over that.",
        Help = "Write `return` to end it, or a `while` to begin again.",
    }, Stand(at, ""));

    /// <summary>
    /// Refuses a script that starts or stops itself, also through functions: its next <c>wait</c> would write over that. A script of a population's members can
    /// start it on another one. If that is itself after all, the mark of the run is gone, and so its next <c>wait</c> writes nothing.
    /// </summary>
    void Selves() {
        foreach (var s in scripts.Values.Where(s => s.Step is not null && !s.Comes)) {
            var seen = new HashSet<FunctionSymbol> { s.Step };
            bool Reaches(FunctionSymbol f) => seen.Add(f) && (f.Starts.Any(x => x.Script == s.Name) || f.Calls.Any(c => Reaches(c.Callee)));
            var at = s.Step.Starts.Where(x => x.Script == s.Name).Select(x => (x.At, Through: (string?)null))
                .Concat(s.Step.Calls.Where(c => Reaches(c.Callee)).Select(c => (At: c.Span, Through: (string?)c.Callee.Name))).ToList();
            if (at.Count > 0) {
                Itself(s.Name, at[0].At, at[0].Through);
            }
        }
    }
}

sealed partial class Flow {
    /// <summary>Keeps which locals are assigned and nothing else, as at the head of a loop to which a script can come back from a <c>wait</c>.</summary>
    public Flow Afresh() {
        var f = new Flow { Dead = Dead };
        f.InDoubt.UnionWith(InDoubt);
        f.assigned.UnionWith(assigned);
        return f;
    }
}
