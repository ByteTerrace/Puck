using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Checker {
    int loops;

    // ---- the blocks that hold code

    /// <summary>The functions whose bodies are read: a constant that calls one has it read before the others.</summary>
    readonly HashSet<FunctionSymbol> read = [];
    /// <summary>Those whose bodies are being read now: one that looks aside from there does not begin with them again.</summary>
    readonly HashSet<FunctionSymbol> reading = [];

    void Function(FunctionSymbol f) {
        if (f.Syntax.Child(SyntaxKind.Block) is { } b && read.Add(f)) {
            // One that looked aside for a type may have read it before, and made versions of its own for what it calls.
            f.Calls.Clear();
            f.OutsideCalls.Clear();
            reading.Add(f);
            Aside(() => {
                chosen = f.Chosen;
                Code(f, b, Where.Function);
            });
            reading.Remove(f);
        }
    }

    /// <summary>
    /// Reads a function's body while nothing of what is being read is in its sight: a constant in one body may call another function, and a version
    /// is read after the tick, whose fields have names that any function may have for its own.
    /// </summary>
    void Aside(Action read) {
        var own = (chosen, open, showing, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, last, wrapping);
        var seen = locals.Values.Concat(module.Fields.Select(f => f.Variable)).Concat(module.Inputs).Where(v => declared.TryGetValue(v.Name, out var d) && d.Span == v.Span).Select(v => (v.Name, Was: declared[v.Name])).ToList();
        var (inside, told, shown) = (locals.ToList(), said.ToList(), proved.ToList());
        foreach (var (name, _) in seen) {
            declared.Remove(name);
        }
        locals.Clear();
        said.Clear();
        proved.Clear();
        (chosen, open, showing, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, wrapping) = (null, false, false, 0, 0, null, null, null, null, Span.At(-1), null, null, null, false);
        read();
        (chosen, open, showing, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, last, wrapping) = own;
        foreach (var (name, was) in seen) {
            declared[name] = was;
        }
        foreach (var (name, v) in inside) {
            locals[name] = v;
        }
        foreach (var (at, span) in told) {
            said[at] = span;
        }
        proved.AddRange(shown);
    }

    /// <summary>A module's tick, or its begin, which runs once before the first one and sees what a tick sees.</summary>
    FunctionSymbol Simulated(Syntax s, string name) {
        var f = new FunctionSymbol(name, s) { Effect = Effect.Sim };
        if (s.Child(SyntaxKind.Block) is { } b) {
            Code(f, b, Where.Tick);
        }
        return f;
    }

    void Entry(Syntax s) {
        var f = new FunctionSymbol("entry", s) { Node = "it is the program's entry" };
        Header(f);
        functions.Remove("entry");
        module.Functions.Remove(f);
        module.Entry = f;
        if (f.Parameters.Count != 1 || f.Parameters[0].Type != Ty.Ptr && !f.Parameters[0].Type.IsUnknown || f.Result != Ty.U32 && !f.Result.IsUnknown) {
            var end = s.Child(SyntaxKind.Block)?.Span.Start ?? s.Span.End;
            Error("T017", s.Operator!.Value.Span, "a program's entry takes the platform's start value and gives its exit code: entry(start: ptr) -> u32", Replace(new Span(s.Span.Start, end), "entry(start: ptr) -> u32 "));
            return;
        }
        if (s.Child(SyntaxKind.Block) is { } b) {
            Code(f, b, Where.Function);
        }
    }

    bool settled;

    /// <summary>A migrate assigns value fields once and may write elements in place (spec/lang.md §2).</summary>
    void Migrate(Syntax s) {
        if (settled || module.Previous is { } running && module.State is { } same && running.Root == same.Root) {
            return;
        }
        var f = new FunctionSymbol("migrate", s) { Effect = Effect.Sim };
        module.Migrate = f;
        if (s.Child(SyntaxKind.Block) is not { } b) {
            return;
        }
        Code(f, b, Where.Migrate);
        if (module.Previous is not { } previous || module.State is not { } state || last.Dead) {
            return;
        }
        static bool Says(Syntax s, string name) => s.Kind == SyntaxKind.Name && s.Text == name || s.Nodes.Any(n => Says(n, name));
        // What type an unknown one has was refused elsewhere, and its assignment with it.
        var open = Derive.Open(previous, state);
        var missing = module.Fields.Where(x => open.Contains(x.Variable.Name) && !x.Variable.Type.IsUnknown && !(x.Variable.Type.InPlace ? Says(b, x.Variable.Name) : last.Assigned(x.Variable))).ToList();
        if (missing.Count > 0) {
            var text = string.Concat(missing.SelectMany(m => Carries(m, previous)).Select(line => $" {line}"));
            Error("A002", s.Operator!.Value.Span, $"nothing derives {string.Join(", ", missing.Select(m => $"'{m.Variable.Name}'"))} from the state that runs, and this migrate gives {(missing.Count == 1 ? "it" : "them")} no value", Insert(b.Span.End - (b.Text.EndsWith('}') ? 1 : 0), text + " "));
        }
    }

    /// <summary>How a value most plainly comes from its predecessor: what a fix writes in a migrate.</summary>
    static string Carry(Ty type, Ty to, string read) {
        if (type is Ty.Enum { Optional: true } && !Same(type, to)) {
            return $"{read} else {Zero(to)}";
        }
        if (to is Ty.Enum { Optional: true } kept && !Same(type, to)) {
            return Carry(type, kept.Some.Of!, read);
        }
        if (to is Ty.Plain p) {
            if (type.Pir == p.Type) return type.Domain.Within(p.Domain) ? read : $"clamp({read})";
            if (p.Limits is not null) return $"clamp({Carry(type, p.Bare, read)})";
        }
        if (Same(type, to)) {
            return read;
        }
        if (type is Ty.Record before && to is Ty.Record after) {
            var parts = after.Members.Select(m => {
                var old = before.Members.FirstOrDefault(o => m.Name == o.Name || m.Was.Contains(o.Name));
                var value = old is null ? Zero(m.Type) : Carry(old.Type, m.Type, $"{read}.{old.Name}");
                return $"{m.Name} = {value}";
            });
            return $"{after}({string.Join(", ", parts)})";
        }
        if (to is Ty.Enum now) {
            var (number, whole) = (type is Ty.Enum ? $"{type.Held}({read})" : read, type.Held);
            if (whole is not { IsInt: true, IsVector: false }) {
                return Zero(now);
            }
            var fits = whole == now.Whole ? number : Range.Of(whole).Within(Range.Of(now.Whole)) ? $"{now.Whole}({number})" : $"sat({now.Whole}({number}))";
            if (now.Set) {
                return $"{now}({fits})";
            }
            // Each number by the name it has had; one that has none here is for the author to say.
            var told = type is Ty.Enum old2 ? old2.Values.Select(v => (v.Number, Name: now.Successor(v.Name)?.Name ?? now.Values[0].Name)).ToList() : now.Values.Select(v => (v.Number, v.Name)).ToList();
            return string.Concat(told.SkipLast(1).Select(v => $"if {number} == {v.Number} then .{v.Name} else ")) + $".{told[^1].Name}";
        }
        if (type is Ty.Enum numbers && to.Scalar is { IsInt: true } plain) {
            return Range.Of(numbers.Whole).Within(Range.Of(plain)) ? $"{plain}({read})" : $"sat({plain}({read}))";
        }
        if (type.Pir is { } a && to.Pir is { } b && a.Lanes == b.Lanes) {
            if (a.IsFixed && b.IsInt) {
                return b.Kind == Kind.I64 ? $"round({read})" : $"sat(round({read}))";
            }
            if (a.IsInt && b.IsInt) {
                var cast = $"{b.Element}({read})";
                return Range.Of(a).Within(Range.Of(b)) ? cast : $"sat({cast})";
            }
        }
        return ConvertText(type, to, read);
    }

    /// <summary>Whether one enum becomes another and a name of either holds something, which a match says and no expression.</summary>
    static bool Told(Ty from, Ty to) => (from, to) is (Ty.Enum a, Ty.Enum b) && a.Optional == b.Optional && (a.Holds || b.Holds) && !Same(a, b);

    /// <summary>Keep the new types and their uses together. The author must approve any conversion of live state.</summary>
    internal static Edit SuggestMigration(ModuleSymbol symbol, LayoutDescriptor previous) {
        var open = Derive.Open(previous, symbol.State!);
        var text = $"migrate {{\n{string.Join('\n', symbol.Fields.Where(f => open.Contains(f.Variable.Name)).SelectMany(f => Carries(f, previous)).Select(line => "  " + line))}\n}}";
        // One that is done makes room.
        return symbol.Syntax.Child(SyntaxKind.Migrate) is { } done ? new Edit(done.Span, text, StandIn: true)
            : new Edit(Span.At((symbol.Tick?.Syntax ?? symbol.Syntax.Child(SyntaxKind.State)!.Value).Span.End), $"\n{text}\n", StandIn: true);
    }

    /// <summary>What a migrate says for a field that nothing derives, as plainly as it can.</summary>
    static IEnumerable<string> Carries(FieldSymbol f, LayoutDescriptor previous) {
        // Of what nothing derives. An array that is shorter now has nothing derived, whatever it holds.
        IEnumerable<string> InPlace(Ty to, Ty from, string target, string read, int depth, bool all = false) {
            if (Same(from, to) && (!all || !to.InPlace)) {
                if (all) yield return $"{target} = {read}";
                yield break;
            }
            if ((from, to) is (Ty.Enum { Optional: true } there, Ty.Enum { Optional: true } here)) {
                var held = Told(there.Some.Of!, here.Some.Of!) ? $"if let held = {read} {{ {InPlace(here.Some.Of!, there.Some.Of!, target, "held", depth).Single()} }}"
                    : $"if let was = {read} {{ {target} = {Carry(there.Some.Of!, here.Some.Of!, "was")} }}";
                yield return $"{held} else {{ {target} = none }}";
                yield break;
            }
            if (Told(from, to)) {
                // What a name holds is taken out in its arm.
                var (now, arms) = ((Ty.Enum)to, new List<string>());
                foreach (var v in ((Ty.Enum)from).Values) {
                    var heir = now.Successor(v.Name) ?? now.Values[0];
                    var carried = heir.Of is null ? "" : $"({(v.Of is null || heir.Bare.Contains(v.Name) ? Zero(heir.Of) : Carry(v.Of, heir.Of, "was"))})";
                    arms.Add($"{v.Name}{(carried.Contains("was", StringComparison.Ordinal) ? "(was)" : "")} {{ {target} = .{heir.Name}{carried} }}");
                }
                yield return $"match {read} {{ {string.Join(' ', arms)} }}";
                yield break;
            }
            if (to is Ty.Array a && from is Ty.Array b) {
                var i = depth == 0 ? "i" : $"i{depth}";
                foreach (var line in InPlace(a.Element, b.Element, $"{target}[{i}]", $"{read}[{i}]", depth + 1, all || a.Count < b.Count))
                    yield return $"for {i} in 0..{Math.Min(a.Count, b.Count)} {{ {line} }}";
            } else if (to is Ty.Record r && from is Ty.Record old && (r.InPlace || depth > 0 && old.Members.Any(o => r.Members.Any(m => (m.Name == o.Name || m.Was.Contains(o.Name)) && Told(o.Type, m.Type))))) {
                foreach (var m in r.Members) {
                    if (old.Members.FirstOrDefault(o => o.Name == m.Name || m.Was.Contains(o.Name)) is { } o)
                        foreach (var line in Same(o.Type, m.Type) && !r.InPlace ? [$"{target}.{m.Name} = {read}.{o.Name}"] : InPlace(m.Type, o.Type, $"{target}.{m.Name}", $"{read}.{o.Name}", depth, all)) yield return line;
                }
            } else if (!to.InPlace) {
                yield return $"{target} = {Carry(from, to, read)}";
            }
        }
        var name = f.Variable.Name;
        var old = previous.Root.Fields.First(x => x.Key == name || f.Was.Contains(x.Key));
        var (type, read) = (Ty.FromLayout(old.Type), $"old.{old.Key}");
        return f.Variable.Type.InPlace || Told(type, f.Variable.Type) ? InPlace(f.Variable.Type, type, name, read, 0) : [$"{name} = {Carry(type, f.Variable.Type, read)}"];
    }

    /// <summary>The flow at the end of the last block of code.</summary>
    Flow last = new();

    void Code(FunctionSymbol f, Syntax block, Where place) {
        var (savedWhere, savedCurrent, savedFlow) = (where, current, flow);
        (where, current, flow) = (place, f, new Flow());
        foreach (var p in f.Parameters) {
            Introduce(p);
        }
        f.Body = Statements(block, f.Result);
        if (f.Effect.HasFlag(Effect.Sim) || f.Body.Count > 0 && said.Count > 0) {
            Escapes.Check(f, (at, problem) => Error("E011", said.TryGetValue(at, out var span) ? span : block.Span, problem, Stand(said.TryGetValue(at, out var where) ? where : block.Span, "")));
        }
        if (ends) {
            HeldPlaces.Check(f, (span, place, name) => Error("E014", span, name.Length == 0 ? $"this names what '{place.Text}' holds, and the call is given that place to write as well; give it one of the two"
                : $"{name} names what '{place.Text}' held, and that may be another now; take it again, or use it before", place.Text.Length == 0 ? [] : [Stand(place.Span, place.Text)]));
            ends = false;
        }
        said.Clear();
        if (!flow.Dead && f.Result != Ty.None) {
            // A last call that gives what the function does is most plainly its result.
            var fix = block.Nodes is [.., { Kind: SyntaxKind.Call or SyntaxKind.Value } lastCall]
                && f.Body.LastOrDefault() is Do { Call.Type: var given } && given == f.Result
                ? Insert(lastCall.Span.Start, "return ")
                : Stand(Span.At(block.Span.End - (block.Text.EndsWith('}') ? 1 : 0)), $" return {Zero(f.Result)} ");
            Error("A007", Span.At(Math.Max(block.Span.Start, block.Span.End - 1)), $"{FunctionSymbol.Said(f.Name)} must return {f.Result} on every path", fix);
        }
        foreach (var p in f.Parameters) {
            Retire(p);
        }
        last = flow;
        (where, current, flow) = (savedWhere, savedCurrent, savedFlow);
    }

    /// <summary>A local or a parameter where it is named, and once where it is declared.</summary>
    void Local(Variable v, Span at) {
        if (v.Kind is VariableKind.Local or VariableKind.Parameter) {
            Noted(at, "local", $"{v.Span.Start}", v.Name, Uses.Reads);
        }
    }

    void Introduce(Variable v) {
        Local(v, v.Span);
        Declare(v.Name, v.Kind == VariableKind.Parameter ? "a parameter" : "a local value", v.Span);
        locals[v.Name] = v;  // where the name was taken too: that is told once, and what follows means this one
        Held(v.Type, v.Span, declaredTypes.TryGetValue(v, out var end) ? new Span(v.Span.End, end) : Span.At(v.Span.End),
            leaf => where != Where.Shader ? $": {FixedFor(v.Type)}" : leaf.IsVector ? $": float32x{leaf.Lanes}" : ": float32");
    }

    void Retire(Variable v) {
        if (locals.GetValueOrDefault(v.Name) == v) {
            locals.Remove(v.Name);
        }
        if (declared.TryGetValue(v.Name, out var d) && d.Span == v.Span) {
            declared.Remove(v.Name);
        }
    }

    // ---- statements

    Seq<Statement> Statements(Syntax block, Ty result) {
        var list = new List<Statement>();
        var mine = new List<Variable>();
        var told = false;
        var previous = 0;
        foreach (var s in block.Nodes) {
            var first = list.Count;
            if (showing) {
                if (source.Position(s.Span.Start).Line == previous) {
                    Error("X001", s.Span, "each statement of an example starts on its own line", new Edit(Span.At(s.Span.Start), "\n  ", StandIn: false));
                }
                previous = source.Position(s.Span.End).Line;
                list.Add(Report(ExampleReport.Line, Line(s)));
            }
            if (flow.Dead && !told && s.Kind != SyntaxKind.Error) {
                told = true;
                Error("A006", s.Span, "this never runs: the statement before it always leaves", Replace(new Span(s.Span.Start, block.Nodes[^1].Span.End), ""));
            }
            if (!showing && s.Kind == SyntaxKind.Match) {
                list.AddRange(Match(s, result));
            } else {
                var priorStart = statementStart;
                statementStart = s.Span.Start;
                var kept = mine.Count;
                var made = Statement(s, result, mine);
                if (s.Kind is not (SyntaxKind.If or SyntaxKind.For or SyntaxKind.While)) {
                    Doubt(s, asks: false);
                }
                statementStart = priorStart;
                if (before is { } checks) {
                    list.AddRange(checks);
                    before = null;
                }
                if (made is not null) {
                    list.Add(made);
                }
                foreach (var v in mine.Skip(showing && otherwises == 0 && current.Name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal) ? kept : mine.Count).Where(v => v.Type.Held is { Kind: not (Kind.Ptr or Kind.Bool) }).Take(ExampleReport.MostLets - current.Lets.Count)) {
                    list.Add(Report(ExampleReport.Lets + ExampleReport.Let * current.Lets.Count, new Read(Whole(v))));
                    current.Lets.Add(v);
                }
            }
            list.Skip(first).ToList().ForEach(x => x.Start = s.Span.Start);
        }
        foreach (var v in mine) {
            Retire(v);
        }
        return list.ToArray();
    }

    /// <summary>Where each call, return and write of the code being checked stands, for what is only known once all of it is.</summary>
    readonly Dictionary<object, Span> said = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the statement just checked runs before itself.</summary>
    List<Statement>? before;

    /// <summary>Binds what a let or an assignment keeps. With an else after it, what it reaches is checked there and then, and the else leaves where it is not (spec/lang.md §11).</summary>
    Statement? Asking(Syntax s, Ty result, List<Variable> mine) {
        if (s.Child(SyntaxKind.Block) is { } block) {
            failing = Otherwise(block, result, Right(s) is { } call && GivesState(call));
            ahead = [];
            asked = false;
        } else {
            fallback = (s.Span.End, result);
        }
        var said = diagnostics.All.Count;
        var made = s.Kind == SyntaxKind.Assign ? Assign(s) : Local(s, mine);
        if (s.Child(SyntaxKind.Block) is { } idle && !asked && said == diagnostics.All.Count && made is Store { Value: var value } && Gives(value) && ahead!.All(x => x is Store kept && Gives(kept.Value))) {
            var fixedSum = value is Operate { Type.Pir.IsFixed: true } && ahead!.Count == 0 ? value.Type : null;
            Error("T032", idle.Span, fixedSum is null ? "this always has a value, so its else is never taken; take the else away"
                : $"a {fixedSum} stops at the end of its type and always has a value, so this else is never taken; ask with an if before it, as in 'if abs(b - a) > far', or take the else away",
                Stand(new Span(Right(s)!.Value.Span.End, idle.Span.End), ""));
        }
        before ??= ahead;
        (ahead, failing, fallback) = (null, null, null);
        return made;
    }

    (int End, Ty Result)? fallback;

    string Exit(Ty result) => loops > 0 ? "break" : showing || result == Ty.None ? "return" : $"return {Zero(result)}";

    /// <summary>What a let or an assignment takes.</summary>
    static Syntax? Right(Syntax s) => s.Nodes.Where(x => !IsType(x.Kind) && x.Kind is not (SyntaxKind.Block or SyntaxKind.Bindings)).Skip(s.Kind == SyntaxKind.Assign ? 1 : 0).Select(x => (Syntax?)x).LastOrDefault();

    /// <summary>What an else does, which leaves. Where a call that was given <c>&amp;state</c> has no answer, it has run all the same.</summary>
    Seq<Statement> Otherwise(Syntax block, Ty result, bool written = false) {
        var saved = flow;
        flow = flow.Clone();
        if (written) {
            FieldsEnd(flow);
        }
        otherwises++;
        var otherwise = Statements(block, result);
        otherwises--;
        if (!flow.Dead) {
            Error("A011", block.Span, "this else must leave before the missing value is used; return, break or continue", Stand(Span.At(block.Span.End - 1), $" {Exit(result)} "));
        }
        flow = saved;
        return otherwise;
    }

    /// <summary>The examples being checked: each is a function that gives 0, or the line of what is not true, counted from 1 where it begins.</summary>
    bool showing;
    /// <summary>How many else blocks of a let or an assignment are around what is checked.</summary>
    int otherwises;

    /// <summary>
    /// Each example line is a bool that has to be true, a let, an assignment, or a call without a result. An <c>every</c> has the same lines, and parameters.
    /// Walk local calls for operations that need a host or special hardware. Imports must be pure.
    /// </summary>
    void Examples(List<Syntax> items) {
        static bool Asks(Syntax s) => s.Kind == SyntaxKind.Example && s.Child(SyntaxKind.Parameters) is not null;
        foreach (var (s, i) in items.Select((s, i) => (s, i)).Where(x => x.s.Kind == SyntaxKind.Example)) {
            var every = Asks(s);
            // An example may put a question to the every before it.
            var of = !every && i > 1 && Asks(items[i - 1]) ? i - 2 : i - 1;
            if (of < 0 || items[of].Kind != SyntaxKind.Function || items[of].Declared is not { } n || s.Child(SyntaxKind.Block) is not { } block) {
                if (of >= 0 && Lost(new Span(items[of].Span.Start, s.Span.Start))) {
                    continue;  // what stands before it was not read
                }
                Error("X001", s.Operator!.Value.Span, every ? "an every stands directly after the function it is of, before an example" : "an example stands directly after the function it is of", Stand(s.Span, ""));
                continue;
            }
            if (every && generics.TryGetValue(s.TextOf(n), out var several)) {
                Everies(s, several, block);
            } else if (!every || items[of].Child(SyntaxKind.Where) is null) {
                // Of two functions with one name each has its own, and so has what stands behind it.
                Sentences(s, module.Functions.FirstOrDefault(x => x.Syntax == items[of])?.Name ?? s.TextOf(n), every, block);
            }
        }
    }

    /// <summary>An every for each type of its function's group, with T as that: a float's is not tried, since each driver rounds it its own way.</summary>
    void Everies(Syntax s, GenericSymbol g, Syntax block) {
        var kinds = g.Kinds.Where(k => g.Fit.Contains(k) && k != Kind.Float32).ToList();
        var all = kinds.Select(k => (Kind: k, By: Apart(new Diagnostics { Rewritten = diagnostics.Rewritten }), Version: (FunctionSymbol)null!)).ToList();
        diagnostics.AddRange(Together(s, g.Group, all, f => f.By.Sentences(s, g.NameOf(f.Kind), true, block, new Chosen(g.Type, f.Kind)), out var fit));
        everies[g.Name] = fit.ToDictionary(k => k, k => Sentences(s, g.NameOf(k), true, block, new Chosen(g.Type, k)));
    }

    /// <summary>By the name of a function for several types, its every for each.</summary>
    readonly Dictionary<string, Dictionary<Kind, FunctionSymbol>> everies = new(StringComparer.Ordinal);

    FunctionSymbol Sentences(Syntax s, string name, bool every, Syntax block, Chosen? type = null) {
        var saved = chosen;
        chosen = type;
        var f = new FunctionSymbol(name + (every ? FunctionSymbol.Every : FunctionSymbol.Example), s) { Node = "it writes an example report", Chosen = type };
        if (every) {
            Header(f);
            foreach (var (p, at) in f.Parameters.Select((p, at) => (p, at)).Where(x => !x.p.Type.IsUnknown && !Edges.Makes(x.p.Type)).ToList()) {
                Error("X003", p.Span, $"an every takes what can be made from nothing: numbers, vectors, bools, enums, structs and T? of these, or a view of numbers that it only reads; {p.Type} is none", Stand(s.Span, ""));
                f.Parameters[at] = new Variable(p.Name, Ty.Unknown, VariableKind.Parameter, p.Span, at);
            }
            functions[f.Name] = f;
        } else {
            module.Functions.Add(f);
        }
        f.Parameters.Add(new Variable("example.report", Ty.Ptr, VariableKind.Parameter, s.Span, f.Parameters.Count));
        showing = true;
        Code(f, block, Where.Function);
        showing = false;
        f.Result = Ty.U32;
        f.Body = f.Body.Append(new Leave(Constant(Ty.U32, 0))).ToArray();
        if (Beyond(f, []) is { } far) {
            Error("X002", far.At, $"an example runs alone, and {(far.In == f ? "" : $"'{far.In.Name}' does not: ")}{far.In.Beyond!.Value.Why}", Stand(block.Nodes.First(l => l.Span.Start <= far.At.Start && far.At.End <= l.Span.End).Span, ""));
        }
        chosen = saved;
        return f;
    }

    /// <summary>
    /// <c>stack(State)</c> in an example: the module's own state in a buffer, as it begins in a world. Its defaults are there, its streams are seeded, and
    /// its begin has run with inputs at rest, where that asks no other instance.
    /// </summary>
    Expr Beginning(Syntax s, Syntax first) {
        if (OwnState() is not { } own) {
            return Bad("T026", first.Span, "this module has no state", Stand(s.Span, "0"));
        }
        if (!showing) {
            return Bad("T026", first.Span, "only an example makes a state of its own; a function takes one, as own: &State", Stand(s.Span, "0"));
        }
        if (module.State is not { } layout) {
            return UnknownValue;
        }
        if (layout.Size > 1 << 20) {
            return Bad("R008", first.Span, $"this state has {layout.Size} bytes, and a buffer holds at most 1048576", Stand(s.Span, "0"));
        }
        begun ??= Begun(layout);
        current.Calls.Add((begun, s.Span));
        var (store, at) = Keep(new Buffer(Math.Max(8, layout.Size)));
        return new Sequence(new[] { store, new Do(new Invoke(new Callee.Local(begun), new Expr[] { at })) }, new Retyped(new Ty.Ref(own), at));
    }

    FunctionSymbol? begun;

    /// <summary>The function that makes of a buffer of zeros what state begins as.</summary>
    FunctionSymbol Begun(LayoutDescriptor layout) {
        var f = new FunctionSymbol($"state{FunctionSymbol.Made}begun", module.Syntax.Child(SyntaxKind.State)!.Value) { Effect = Effect.Sim };
        var at = new Variable("at", Ty.Ptr, VariableKind.Parameter, default);
        f.Parameters.Add(at);
        var body = new List<Statement>();
        var image = new byte[(layout.Size + 7) / 8 * 8];
        layout.Defaults.CopyTo(image, 0);
        foreach (var (path, to) in Arena.Streams(layout)) {
            var stream = Pcg32.SeedField(Digest.Of("example"u8), module.Name, path);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(to), stream.State);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(to + 8), stream.Inc);
        }
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(image).ToArray();
        if (Array.FindLastIndex(words, w => w != 0) + 1 is > 0 and var count) {
            var table = new Table($"state{FunctionSymbol.Made}defaults", PType.Of(Kind.U64), words.Take(count).Select(w => (UInt128)w).ToArray());
            module.Tables.Add(table);
            var i = new Variable("i", Ty.U32, VariableKind.Local, default);
            var nth = new Read(Whole(i)) { Range = new(0, count - 1) };
            body.Add(new Count(i, Constant(Ty.U32, 0), Constant(Ty.U32, count), count, new Statement[] {
                new MemoryWrite(Ty.U64, new Advance(new Read(Whole(at)), nth, 8), new TableRead(Ty.U64, table.Name, nth)),
            }));
        }
        static bool Reads(Syntax of, string name) => of.Kind == SyntaxKind.Name && of.Text == name || of.Nodes.Any(n => Reads(n, name));
        if (module.Begin is { } begin && !module.Inputs.Any(i => i.Type is Ty.Owner && Reads(begin.Syntax, i.Name))) {
            Expr env = Constant(Ty.Ptr, 0);
            if (module.Inputs.Count > 0) {
                var (rest, zeros) = Keep(new Buffer(module.Inputs.Max(i => i.Type is Ty.Owner ? 8 : Math.Max(8, Measure.Of(i.Type.InMemory(), LayoutRule.State).Size))));
                (var made, env) = Keep(new Buffer(24 + 8 * module.Inputs.Count));
                body.AddRange([rest, made, .. module.Inputs.Select(i => new MemoryWrite(Ty.Ptr, new Advance(env, Constant(Ty.U64, 24 + 8 * i.Index)), zeros))]);
            }
            f.Calls.Add((begin, begin.Syntax.Span));
            body.Add(new Do(new Invoke(new Callee.Local(begin), new[] { new Read(Whole(at)), env })));
        }
        f.Body = body.ToArray();
        module.Functions.Add(f);
        return f;
    }

    /// <summary>The first function an example reaches that goes beyond its module, and where the example calls on the way to it.</summary>
    static (FunctionSymbol In, Span At)? Beyond(FunctionSymbol f, HashSet<FunctionSymbol> seen) =>
        f.Beyond is { } reason ? (f, reason.At)
            : f.Calls.Where(c => seen.Add(c.Callee)).Select(c => Beyond(c.Callee, seen) is { } far ? (far.In, c.Span) : ((FunctionSymbol, Span)?)null).FirstOrDefault(x => x is not null);

    /// <summary>A line of an example that is no let.</summary>
    Statement? Claim(Syntax s) {
        var said = s.Nodes[^1];
        if (said.Kind == SyntaxKind.Invoke && said.Nodes[0].Text == "every" && current.Name.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal)) {
            return Asked(s, said);
        }
        if (said.Kind == SyntaxKind.Invoke && (said.Nodes[0].Text == "store" || Quietly(said, null).Type == Ty.None)) {
            return CallStatement(s);
        }
        var holds = Coerce(Bind(said, Ty.Bool), Ty.Bool, said.Span);
        Narrow(holds, true);
        // What a name holds is shown by no number, so only its line tells of it.
        if (holds is Comparison { Op: Cmp.Eq, A: { Exact: null, Type: not Ty.Enum { Holds: true } }, B.Exact: null } eq) {
            // An operand may call or read memory. Save its value once, in evaluation order, before testing it.
            var (left, a) = Keep(eq.A);
            var (right, b) = Keep(eq.B);
            return new Branch(new Sequence(new[] { left, right }, new Comparison(Cmp.Eq, a, b)), Seq<Statement>.Empty,
                new Statement[] { Report(ExampleReport.Type, Constant(Ty.U32, (int)a.Type.Held!.Kind)),
                    Report(ExampleReport.Left, a), Report(ExampleReport.Right, b), new Leave(Line(s)) });
        }
        return holds.Type.IsUnknown ? null : new Branch(holds, Seq<Statement>.Empty, new Statement[] { new Leave(Line(s)) });
    }

    /// <summary><c>every(x = 1)</c> in an example: the sentence before it has to hold for this input.</summary>
    Statement? Asked(Syntax s, Syntax call) {
        var name = current.Name[..^FunctionSymbol.Example.Length];
        FunctionSymbol? f;
        if (everies.TryGetValue(name, out var several)) {
            static (Ty[], Ty) Head(FunctionSymbol f) => ([.. f.Parameters.SkipLast(1).Select(p => p.Type)], f.Result);
            if (several.Count == 0 || !Counted(call, "every", several.First().Value.Parameters.Count - 1)
                || Found(call, "every", generics[name].Type, several.ToDictionary(e => e.Key, e => Head(e.Value)), null) is not { } kind) {
                return null;
            }
            f = several[kind];
        } else if (!functions.TryGetValue(name + FunctionSymbol.Every, out f)) {
            Error("X001", call.Span, "no every stands before this example", Stand(s.Span, ""));
            return null;
        }
        var types = f.Parameters.SkipLast(1).Select(p => p.Type).ToList();
        if (!Counted(call, "every", types.Count, types, names: f.Parameters.SkipLast(1).Select(p => p.Name).ToArray()) || !ByName(call, "every", f.Parameters.SkipLast(1).Select(p => p.Name).ToArray())
            || Arguments(call, types) is not { } args) {
            return null;
        }
        current.Calls.Add((f, call.Span));
        var gives = Told(new Invoke(new Callee.Local(f), args.Append(new Read(Whole(current.Parameters[^1]))).ToArray()), call);
        return new Branch(new Comparison(Cmp.Eq, gives, Constant(Ty.U32, 0)), Seq<Statement>.Empty, new Statement[] { new Leave(Line(s)) });
    }

    MemoryWrite Report(int offset, Expr value) => new(value.Type, Past(new Read(Whole(current.Parameters[^1])), offset), value);

    /// <summary>The line of a statement in its example, counted from 1, so that an example moved as it is stays the same code.</summary>
    Expr Line(Syntax s) => Constant(Ty.U32, source.Position(s.Span.Start).Line - source.Position(current.Syntax.Span.Start).Line + 1);

    Statement? Statement(Syntax s, Ty result, List<Variable> mine) {
        if (showing && s.Kind is not (SyntaxKind.Let or SyntaxKind.Assign)) {
            if (otherwises > 0 && s.Kind == SyntaxKind.Return) {
                // A let without its value: the example does not hold, unless what is said here does.
                var so = s.Nodes.Count == 0 ? null : Coerce(Bind(s.Nodes[0], Ty.Bool), Ty.Bool, s.Nodes[0].Span);
                flow.Dead = true;
                return new Leave(so is null || so.Type.IsUnknown ? Line(s) : new Choose(Ty.U32, so, Constant(Ty.U32, 0), Line(s)));
            }
            if (s.Kind is SyntaxKind.Call or SyntaxKind.Value) {
                return Claim(s);
            }
            Error("X001", s.Span, "a line of an example is a bool that has to be true, a let, an assignment, or a call without a result", Stand(s.Span, ""));
            return null;
        }
        switch (s.Kind) {
            case SyntaxKind.Let or SyntaxKind.Var or SyntaxKind.Assign: return Asking(s, result, mine);
            case SyntaxKind.If: return If(s, result);
            case SyntaxKind.For: return For(s, result);
            case SyntaxKind.While: return While(s, result);
            case SyntaxKind.Return: return Give(s, result);
            case SyntaxKind.Value: return where == Where.Shader ? Give(s, result) : Last(s, result);
            case SyntaxKind.Discard:
                if (current != drawn?.Fragment) {
                    Error("E013", s.Span, "discard leaves a fragment without a colour, so only a fragment's own block has it", Stand(s.Span, ""));
                    return null;
                }
                flow.Dead = true;
                return new Leave(null) { Discards = true };
            case SyntaxKind.Break or SyntaxKind.Continue:
                if (loops == 0) {
                    Error("A005", s.Span, $"'{s.Text}' leaves a loop, and no loop is here", Stand(s.Span, ""));
                    return null;
                }
                flow.Dead = true;
                return s.Kind == SyntaxKind.Break ? new Break() : new Continue();
            case SyntaxKind.Call: return CallStatement(s);
            default: return null;
        }
    }

    void Unpack(Syntax s, Syntax group, Expr value, List<Variable> mine) {
        var names = group.Nodes;
        var vector = value.Type.Pir;
        var record = value.Type as Ty.Record;
        var count = vector is { IsVector: true } ? vector.Lanes : record is { InPlace: false } ? record.Members.Count : 0;
        if (count < 2 || names.Count != count) {
            if (!value.Type.IsUnknown) {
                Error("T004", group.Span, count < 2 ? $"a list of names needs several values, and this is {value.Type}"
                    : $"{value.Type} gives {count} values and there are {names.Count} names; use _ to skip a value",
                    count > names.Count ? Insert(group.Span.End - 1, string.Concat(Enumerable.Repeat(", _", count - names.Count))) : Stand(group.Span, names[0].Text));
            }
            foreach (var n in names.Where(n => n.Text is not ("_" or ""))) {
                var refused = new Variable(n.Text, Ty.Unknown, VariableKind.Local, n.Span) { Mutable = s.Kind == SyntaxKind.Var };
                Introduce(refused);
                mine.Add(refused);
            }
            return;
        }
        // Save even an entirely discarded result: the call may write through a view.
        var (store, saved) = Keep(value);
        var stores = ahead ?? (before ??= []);
        stores.Add(store);
        // Positional reads name no member in the source. Only the local owns this span for rename.
        var leaf = 0;
        for (var i = 0; i < count; i++) {
            var name = names[i];
            var type = record is null ? new Ty.Plain(vector!.Element) : record.Members[i].Type;
            var width = record is null ? 1 : type.Leaves.Count();
            var part = Part(saved, type, leaf, width, record is null ? i : -1);
            if (record is not null) {
                leaf += width;
            }
            if (name.Text is "_" or "") {
                continue;
            }
            var local = new Variable(name.Text, part.Type.Bare, VariableKind.Local, name.Span) { Mutable = s.Kind == SyntaxKind.Var };
            Introduce(local);
            mine.Add(local);
            flow.Assign(local);
            stores.Add(Written(Whole(local), part));
        }
    }

    Statement? Local(Syntax s, List<Variable> mine) {
        var typed = ResultNode(s);
        var type = typed is { } t ? Type(t) : null;
        if (type is Ty.Table) {
            Error("T011", typed!.Value.Span, "a table is a constant; declare it with const", Stand(typed!.Value.Span, "u32"));
            type = Ty.Unknown;
        } else if (type is { InPlace: true }) {
            Error("T011", typed!.Value.Span, $"{type} lives in state or memory; use next on a stream or index an array in place", Stand(typed!.Value.Span, "u32"));
            type = Ty.Unknown;
        }
        Syntax? valueNode = s.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Block).Select(x => (Syntax?)x).LastOrDefault();
        Expr? value = null;
        if (valueNode is { } v && s.Token(TokenKind.Assign) is not null) {
            alone = v.Span;
            var around = nameless;
            nameless = type is null && s.Token(TokenKind.Name, 1) is { } called && s.Child(SyntaxKind.Bindings) is null && IsBare(v) ? (called.Span, v) : null;
            value = Bind(v, type);
            nameless = around;
            if (type is not null) {
                value = Coerce(value, type, v.Span);
            }
        }
        if (value is ShownStruct { Place: var struct_ }) {
            return NameShown(s, valueNode!.Value, null, struct_, mine);
        }
        if (value is { Type: { InPlace: true } whole }) {
            Error("T011", valueNode!.Value.Span, $"{whole} lives in state or memory; use next on a stream or index an array in place", Stand(valueNode!.Value.Span, "0"));
            value = UnknownValue;
        } else if (value is { Type: { IsPlace: true } place } && s.Kind == SyntaxKind.Var && !(type is Ty.View { IsPlace: false })) {
            Error("T026", valueNode!.Value.Span, $"a {place} must keep referring to the same place; use let", Replace(new Span(s.Span.Start, s.Span.Start + 3), "let"));
            value = UnknownValue;
        }
        if (value is Sampled { Place: { } shownPlace } named) {
            return NameShown(s, valueNode!.Value, named, shownPlace, mine);
        }
        if (value is { Type: var none } && none == Ty.None) {
            Error("T022", valueNode!.Value.Span, "this call gives no value", Stand(valueNode!.Value.Span, "0"));
            value = UnknownValue;
        }
        if (s.Child(SyntaxKind.Bindings) is { } group) {
            if (value is not null) {
                Unpack(s, group, value, mine);
            }
            return null;
        }
        if (s.Token(TokenKind.Name, 1) is not { } n) {
            return null;
        }
        if (type is null && value is null) {
            Error("A008", n.Span, $"'{s.TextOf(n)}' needs a type or a first value", StandAt(n.End, " = 0"));
            LoseLine(Span.At(n.End + 1));
        }
        var variable = new Variable(s.TextOf(n), type ?? value?.Type ?? Ty.Unknown, VariableKind.Local, n.Span) { Mutable = s.Kind == SyntaxKind.Var };
        if (typed is { } spelled) {
            declaredTypes[variable] = spelled.Span.End;
        }
        // `let _ = f()` runs f and keeps nothing, however often.
        if (variable.Name != "_") {
            Introduce(variable);
            mine.Add(variable);
        }
        if (value is null) {
            return variable.Type.IsUnknown ? null : new Declare(variable);
        }
        flow.Assign(variable);
        return value.Type.IsUnknown || variable.Type.IsUnknown ? null : Written(Whole(variable), value);
    }

    /// <summary><c>let at = shown(key.at)</c>, and <c>if let b = shown(brick[i])</c>: a name for a place, of what is there where that may be none.</summary>
    Statement? NameShown(Syntax s, Syntax value, Sampled? name, ShownPlace place, List<Variable> mine) {
        var n = s.Token(TokenKind.Name, 1);
        if (s.Kind == SyntaxKind.Var || n is null) {
            Error("E007", value.Span, name is null ? "a struct that is shown has one name, by let, and its members are read by it" : "an enum that is shown has one name, by let, and is asked by match", s.Kind == SyntaxKind.Var ? Replace(new Span(s.Span.Start, s.Span.Start + 3), "let") : Stand(value.Span, "0"));
        }
        if (n is not { } known) {
            return null;
        }
        var steps = new List<Statement>();
        place = Steady(place, ahead ?? steps);
        if (place.Type is Ty.Enum { Optional: true } perhaps) {
            asked = true;
            if (failing is null) {
                Error("T032", value.Span, "this may be none; ask with 'if let', or put an else that leaves behind the let", StandAt(value.Span.End, $" else {{ return {Zero(current.Result)} }}"));
                return null;
            }
            Fail(Present(name! with { Indices = place.Indices }));
            place = Inside(place, perhaps.Some);
        }
        mine.Add(NameFor(s.TextOf(known), known.Span, place));
        // What is kept first goes before what is kept last, in one statement.
        return steps.Count == 0 ? null : steps is [.. var before, Store last] && before.Count > 0 ? last with { Value = new Sequence(before.ToArray(), last.Value) } : steps[0];
    }

    /// <summary>A number has this value now: it is at most what that is, and at least.</summary>
    void Become(Place p, Expr value) {
        flow.Become(p, value.Range);
        Learn(new Read(p), 0, value);
        Learn(value, 0, new Read(p));
    }

    Store Written(Place p, Expr value) {
        if (p.Type.Pir is { IsFloat: false }) {
            Become(p, value);
        } else if (p.Type is Ty.View { Count: null } && p.Count == 2) {
            var (length, whole) = (new Place(p.Root, p.Leaf + 1, 1, -1, Ty.U64), value);
            while (whole is Sequence q) {
                whole = q.Then;
            }
            // A call or a read of memory says nothing of its length but what any view's may be.
            var given = whole is Build { Parts: { Count: 2 } parts } ? parts[1] : whole is Read r ? ReadPlace(r.Place with { Leaf = r.Place.Leaf + 1, Count = 1, Type = Ty.U64 }) : null;
            if (given is null) {
                flow.Become(length, ((Ty.View)p.Type).Lengths);
            } else {
                Become(length, given);
            }
        } else {
            flow.Forget(p.Root);
        }
        return new Store(p, value);
    }

    // The state name being assigned or borrowed for writing.
    Span? writing;

    Statement? Assign(Syntax s) {
        if (s.Nodes.Count < 2) {
            return null;
        }
        var (left, right) = (s.Nodes[0], s.Nodes[1]);
        alone = right.Span;
        if (where is Where.Tick or Where.Migrate && RootOf(left) is { Kind: SyntaxKind.Name } root
            && Find(root.Text) is { Kind: VariableKind.State, Type.InPlace: true }) {
            writing = root.Span;
            var targetState = Storing(s.Span, () => Unwrapped(() => BindPlace(left, null)));
            writing = null;
            Turned(left, Uses.Writes);
            return targetState is MemoryRead field ? Remember(field, left, right) : null;
        }
        if (left.Kind != SyntaxKind.Name && Storing(s.Span, () => PlaceOf(left)) is { } memory) {
            Turned(left, Uses.Writes);
            return Remember(memory, left, right);
        }
        if (left.Kind != SyntaxKind.Name && InMemory(left) && Unsaid(left)) {
            Bind(right, Ty.Unknown);
            return null;  // what is wrong with the place is told, and it is not that it cannot be assigned
        }
        if (left.Kind == SyntaxKind.Name && locals.TryGetValue(left.Text, out var buffer) && buffer.Type is Ty.View { Count: not null } or Ty.Ref) {
            var destination = BindPlace(left, null);
            return destination is MemoryRead place ? Remember(place, left, right) : Copied(destination, left, right);
        }
        var target = Target(left, s);
        var value = Bind(right, target?.Type ?? Ty.Unknown);
        if (target is not { } p) {
            return null;
        }
        if (value.Type == Ty.None) {
            Error("T022", right.Span, "this call gives no value", Stand(right.Span, Zero(p.Type)));
            return null;
        }
        value = Coerce(value, p.Type, right.Span);
        if (where == Where.Migrate && p.Root.Kind == VariableKind.State) {
            if (flow.Assigned(p.Root) || loops > 0 || p.Type != p.Root.Type) {
                Error("A002", s.Nodes[0].Span, $"a migrate assigns each field without arrays once, whole, and '{p.Root.Name}' {(flow.Assigned(p.Root) ? "already has its value" : loops > 0 ? "is assigned in a loop" : "is assigned in part")}", Stand(s.Span, ""));
                return null;
            }
        }
        if (p.Type == p.Root.Type) {
            flow.Assign(p.Root);
        } else if (p.Root.Kind == VariableKind.Local && !flow.Assigned(p.Root)) {
            Error("A001", left.Span, $"'{p.Root.Name}' has no value yet, so a part of it cannot be set", StandAt(p.Root.Span.End + DeclaredTypeLength(p.Root), $" = {Zero(p.Root.Type)}"));
            return null;
        }
        return value.Type.IsUnknown ? null : Written(p, value);
    }

    /// <summary>An assignment to a place in memory, through a reference or a struct over an address.</summary>
    Statement? Remember(MemoryRead place, Syntax left, Syntax right) {
        if (place.Only) {
            Error("N011", left.Span, $"'{left.Text}' comes from a read-only view; pass a writable view with &[T] to change it", Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (place.Type == Ty.Stream) {
            Error("T011", left.Span, "a stream advances only through next; give each stream its own field", Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (!place.Viewed) Node(left.Span, "it writes memory");
        if (Lies(place)) {
            return Copied(place, left, right);
        }
        var value = Coerce(Bind(right, place.Type), place.Type, right.Span);
        if (value.Type.IsUnknown) {
            return null;
        }
        var write = new MemoryWrite(place.Type, place.At, value);
        said[write] = right.Span;
        return write;
    }

    /// <summary>What an assignment writes: a state field in a tick or migrate, or a var, or a part of one.</summary>
    Place? Target(Syntax s, Syntax statement) {
        var chain = new List<Token>();
        var root = s;
        while (root.Kind == SyntaxKind.Select && root.Nodes.Count > 0 && root.Token(TokenKind.Name) is { } member) {
            chain.Insert(0, member);
            root = root.Nodes[0];
        }
        if (root.Kind != SyntaxKind.Name) {
            if (!Unsaid(s)) {  // a place of a type whose module did not check is refused there
                Error("N011", s.Span, "only a state field or a var is assigned", Stand(statement.Span, ""));
            }
            return null;
        }
        var name = root.Text;
        if (Find(name) is not { } v) {
            if (declared.TryGetValue(name, out var other) || name == "old") {
                Error("N011", root.Span, $"'{name}' is {other.What ?? "the previous state"}, which code does not assign", Stand(statement.Span, ""));
                return null;
            }
            var near = Nearest.To(name, locals.Values.Where(x => x.Mutable).Select(x => x.Name).Concat(where is Where.Tick or Where.Migrate ? module.Fields.Select(f => f.Variable.Name) : []));
            Error("N001", root.Span, $"nothing is named '{name}' here" + (near is null ? "; 'var' makes a new value" : $"; did you mean '{near}'?"), near is null ? Insert(statement.Span.Start, "var ") : Replace(root.Span, near));
            return null;
        }
        Local(v, root.Span);
        if (v.Type.IsUnknown) {
            return null;  // what it is was refused where it is declared
        }
        if (v.Kind == VariableKind.State ? where is not (Where.Tick or Where.Migrate) : !v.Mutable) {
            Edit fix;
            if (v.Kind == VariableKind.Local && Text(new Span(Math.Max(0, v.Span.Start - 4), v.Span.Start)) == "let ") {
                fix = Replace(new Span(v.Span.Start - 4, v.Span.Start - 1), "var");
            } else {
                fix = Stand(statement.Span, "");
            }
            Error("N011", root.Span, v.Kind switch {
                VariableKind.State => $"'{name}' is state, which only the tick and migrate assign",
                VariableKind.Local when taken.Contains(v) => $"'{name}' is what its arm took out, by its value; assign the whole that was asked, with another value in it",
                VariableKind.Local => $"'{name}' is a let, which keeps its value; declare it with var",
                VariableKind.Input when v.Type is Ty.Owner o => $"only '{o.Module}' writes its state; ask one of its functions",
                VariableKind.Input => $"'{name}' is an input, which the tick reads and never assigns",
                VariableKind.Number => $"'{name}' is what the world gives this instance, and stays what it is; keep in state what changes",
                _ => $"'{name}' is {declared[name].What}, which keeps its value",
            }, fix);
            return null;
        }
        if (v.Kind == VariableKind.State) {
            Noted(root.Span, "", "state", name, Uses.Reads);
        }
        var place = Whole(v);
        foreach (var m in chain) {
            var part = s.TextOf(m);
            if (place.Type is Ty.Record r && r.Find(part) is >= 0 and var i) {
                Noted(m.Span, r, part, Uses.Reads);
                place = new Place(v, place.Leaf + r.Members.Take(i).Sum(x => x.Type.Leaves.Count()), r.Members[i].Type.Leaves.Count(), -1, r.Members[i].Type);
            } else if (place.Type.Pir is { IsVector: true } vec && part.Length == 1 && "xyzw".IndexOf(part[0]) is >= 0 and var lane && lane < vec.Lanes) {
                place = new Place(v, place.Leaf, 1, lane, ((Ty.Plain)place.Type).Lane);
            } else {
                if (place.Type is Ty.Enum { Optional: true } kept) {
                    Error("T032", m.Span, $"this is {kept}, and may be none; take it out first with 'if let', and assign the whole", Stand(new Span(m.Start - 1, m.End), ""));
                    return null;
                }
                var names = place.Type is Ty.Record q ? q.Members.Select(x => x.Name).ToList() : place.Type.Pir is { IsVector: true } w ? [.. "xyzw"[..w.Lanes].Select(c => c.ToString())] : [];
                Error("N010", m.Span, $"{place.Type} has no member '{part}'" + (names.Count == 0 ? "" : $"; it has {string.Join(", ", names)}"), names.Count == 0 ? Stand(new Span(m.Start - 1, m.End), "") : Replace(m.Span, Nearest.To(part, names) ?? names[0]));
                return null;
            }
        }
        Turned(s, Uses.Writes);
        return place;
    }

    Statement? If(Syntax s, Ty result) {
        if (s.Nodes.Count < 2) {
            return null;
        }
        if (s.Nodes[0].Kind == SyntaxKind.Let) {
            return IfThere(s, result);
        }
        alone = s.Nodes[0].Span;
        var condition = Coerce(Bind(s.Nodes[0], Ty.Bool), Ty.Bool, s.Nodes[0].Span);
        Doubt(s.Nodes[0]);
        var before = flow;
        flow = before.Clone();
        Narrow(condition, true);
        var then = Statements(s.Nodes[1], result);
        var afterThen = flow;
        flow = before.Clone();
        Narrow(condition, false);
        var otherwise = Seq<Statement>.Empty;
        if (s.Nodes.Count > 2) {
            otherwise = Else(s.Nodes[2], result);
        }
        flow = Flow.Join(afterThen, flow);
        return condition.Type.IsUnknown ? null : new Branch(condition, then, otherwise);
    }

    /// <summary>An else: a block, or one more if, with what that runs before itself.</summary>
    Seq<Statement> Else(Syntax s, Ty result) {
        if (s.Kind != SyntaxKind.If) {
            return Statements(s, result);
        }
        var made = If(s, result);
        var all = made is null ? before ?? [] : [.. before ?? [], made];
        before = null;
        return all.ToArray();
    }

    /// <summary><c>if let k = f() { ... } else { ... }</c>: the block has the value where it is there, or where every access it needs lies inside.</summary>
    Statement? IfThere(Syntax s, Ty result) {
        var (whole, mine) = (flow, new List<Variable>());
        flow = whole.Clone();
        // Every check goes to this mark, and the checks nest: past the last one the block runs.
        var missing = new Break();
        bool Misses(Branch b) => b.Else is [var only] && ReferenceEquals(only, missing);
        (ahead, failing) = ([], new Statement[] { missing });
        var kept = Local(s.Nodes[0], mine);
        if (Right(s.Nodes[0]) is { } call && GivesState(call)) {
            FieldsEnd(whole);
        }
        var steps = ahead;
        (ahead, failing) = (null, null);
        if (steps.OfType<Branch>().All(b => !Misses(b)) && kept is not null) {
            Error("T032", s.Nodes[0].Span, "this always has a value, so there is nothing to ask; write the let before the block", Stand(s.Nodes[0].Span, "true"));
        }
        var then = Statements(s.Nodes[1], result);
        foreach (var v in mine) {
            Retire(v);
        }
        var afterThen = flow;
        flow = whole.Clone();
        var otherwise = s.Nodes.Count < 3 ? Seq<Statement>.Empty : Else(s.Nodes[2], result);
        flow = Flow.Join(afterThen, flow);
        var all = kept is null ? steps : [.. steps, kept];
        // With one check the else stands at it. With more, a flag says whether all held, so that neither block is written twice.
        var checks = all.Count(x => x is Branch b && Misses(b));
        var there = new Read(Whole(new Variable("there", Ty.Bool, VariableKind.Local, s.Span)));
        var inside = checks > 1 ? new Statement[] { new Store(there.Place, Constant(Ty.Bool, 1)) } : then;
        for (var i = all.Count - 1; i >= 0; i--) {
            inside = all[i] is Branch b && Misses(b) ? new Statement[] { b with { Then = inside, Else = checks > 1 ? Seq<Statement>.Empty : otherwise } } : inside.Prepend(all[i]).ToArray();
        }
        before = checks > 1 ? [.. all.OfType<Store>().Select(x => new Declare(x.Place.Root)), new Store(there.Place, Constant(Ty.Bool, 0)), .. inside] : [.. inside];
        return checks > 1 ? new Branch(there, then, otherwise) : null;
    }

    /// <summary>
    /// <c>match x { a, b { ... } else { ... } }</c>: each name of x's enum has one arm, and else is what a number without a
    /// name does. It never stands for a name, so a name added later is missed here, and said. The value is read once.
    /// </summary>
    Seq<Statement> Match(Syntax s, Ty result) {
        if (s.Nodes.Count == 0) {
            return Seq<Statement>.Empty;
        }
        // match &key[k].at { ... }: an arm names the struct that is there, where it stands.
        var (asked, lies) = (s.Nodes[0], (MemoryRead?)null);
        if (asked is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes: [var inner] }
            && Unwrapped(() => BindPlace(inner, null, writable: true)) is MemoryRead { Only: false, Type: Ty.Enum { Holds: true, Optional: false } } there) {
            (asked, lies) = (inner, there);
            Turned(inner, Uses.Addresses);
        }
        var subject = lies ?? Bind(asked, null);
        Doubt(asked);
        // In a pass it stands where it is shown, and what a name holds is read there.
        var place = (subject as Sampled)?.Place;
        var of = (place?.Type ?? subject.Type) as Ty.Enum;
        if (of is { Optional: true }) {
            Error("T032", s.Nodes[0].Span, $"this is {of}, and may be none; ask with 'if let'", Stand(s.Span, ""));
            return Seq<Statement>.Empty;
        }
        if (!subject.Type.IsUnknown && of is not { Set: false }) {
            Error("T030", s.Nodes[0].Span, of is null ? $"match takes an enum, and this is {subject.Type}; tell its values apart with if" : $"match takes an enum, and {of} is a set, whose values join several names; test each with &", Stand(s.Span, ""));
            of = null;
        }
        var made = new List<Statement>();
        if (lies is not null) {
            // Where it lies is kept, and the number that stands there first.
            var (store, at) = Keep(lies.At);
            made.Add(store);
            lies = lies with { At = at };
            subject = lies with { Type = of!.Bared };
        }
        if (subject is not Read && of is not null) {
            place = place is null ? null : Steady(place, made);
            subject = place is null ? subject : ((Sampled)subject) with { Indices = place.Indices };
            var held = new Variable("match", subject.Type, VariableKind.Local, s.Nodes[0].Span);
            made.Add(new Store(Whole(held), subject));
            subject = new Read(Whole(held));
        }
        var (before, after) = (flow, (Flow?)null);
        Seq<Statement> Arm(Syntax arm, Ty.Value? value = null) {
            flow = before.Clone();
            Variable? holds = null;
            Statement? first = null;
            if (arm.Child(SyntaxKind.Bindings)?.Token(TokenKind.Name) is { } named && Text(named.Span) is { Length: > 0 } text && text != "_") {
                // Where what is asked is already refused, its name stands all the same, and nothing more is said of it.
                var struct_ = lies is not null ? value?.Of as Ty.Record : null;
                holds = place is not null && value?.Of is not null ? NameFor(text, named.Span, Inside(place, value))
                    : new Variable(text, struct_ is not null ? new Ty.Ref(struct_) : value?.Of ?? Ty.Unknown, VariableKind.Local, named.Span);
                if (!shownAs.ContainsKey(holds)) {
                    Introduce(holds);
                    flow.Assign(holds);
                    taken.Add(holds);
                }
                first = place is null && value?.Of is { } of_ ? Written(Whole(holds), lies is null ? new Taken(of_, subject, value)
                    : struct_ is not null ? Held(lies.At, of!, value, s.Nodes[0].Span, asked.Text) : lies with { Type = of_, At = Past(lies.At, of!.Placed.Room) }) : null;
            }
            var body = arm.Child(SyntaxKind.Block) is { } block ? Statements(block, result) : Seq<Statement>.Empty;
            if (holds is not null) {
                Retire(holds);
                body = first is null ? body : body.Prepend(first).ToArray();
            }
            after = after is null ? flow : Flow.Join(after, flow);
            return body;
        }
        var (arms, seen) = (new List<(List<BigInteger> Numbers, Seq<Statement> Body)>(), new HashSet<string>(StringComparer.Ordinal));
        foreach (var arm in s.All(SyntaxKind.Arm)) {
            var numbers = new List<BigInteger>();
            foreach (var n in arm.All(SyntaxKind.Name).Where(n => n.Text.Length > 0 && of is not null)) {
                if (of!.Find(n.Text) is not { } value) {
                    var near = Nearest.To(n.Text, of.Values.Select(v => v.Name).Where(v => !seen.Contains(v)));
                    Error("N010", n.Span, $"{of} has no '{n.Text}'" + (near is null ? "" : $"; did you mean '{near}'?"), near is null ? Stand(arm.Span, "") : Replace(n.Span, near));
                    if (near is not null) {
                        seen.Add(near);  // meant here, so not missed
                    }
                } else if (!seen.Add(n.Text)) {
                    Error("N002", n.Span, $"'{n.Text}' has an arm already; each name has one", Stand(arm.Span, ""));
                } else {
                    Noted(n.Span, of, n.Text, Uses.Reads);
                    numbers.Add(value.Number);
                }
            }
            var only = numbers.Count == 1 ? of!.Values.First(v => v.Number == numbers[0]) : null;
            if (arm.Child(SyntaxKind.Bindings) is { } taken && numbers.Count > 0 && only?.Of is null) {
                Error("T039", taken.Span, only is null ? "an arm that takes what a name holds has that one name" : $"'{only.Name}' holds nothing", Stand(taken.Span, ""));
            }
            var body = Arm(arm, only);
            if (numbers.Count > 0) {
                arms.Add((numbers, body));
            }
        }
        var others = s.All(SyntaxKind.Otherwise).ToList();
        if (of is not null && of.Values.Where(v => !seen.Contains(v.Name)).Select(v => v.Name).ToList() is { Count: > 0 } missed) {
            var at = others.Count > 0 ? others[0].Span.Start : s.Token(TokenKind.CloseBrace)?.Start ?? s.Span.End;
            Error("A010", s.Operator!.Value.Span, $"this match says nothing for {string.Join(", ", missed.Take(4).Select(m => $"'{m}'"))}{(missed.Count > 4 ? $" and {missed.Count - 4} more" : "")}; every name of {of} has an arm", StandAt(at, $" {string.Join(", ", missed)} {{ }} "));
        }
        if (others.Count > 0) {
            Error("A012", others[0].Span, "a match has an arm for every name, and there is nothing else; ask a number from outside where it becomes a name", Stand(others[0].Span, ""));
            Arm(others[0]);
        }
        flow = after ?? before;
        return made.Concat(of is null || arms.Count == 0 ? Seq<Statement>.Empty : Arms(subject, (Ty.Enum)subject.Type, arms)).ToArray();
    }

    /// <summary>The names that arms have given to what they took out.</summary>
    readonly HashSet<Variable> taken = [];

    /// <summary>The names a match tries one after another. Past them it searches, which takes a step for each doubling and nests no deeper.</summary>
    const int Tried = 16;

    /// <summary>A match's arms as ifs: in their order where they are few, or else the arm's place found among the numbers, sorted, and then the arm by its place.</summary>
    static Seq<Statement> Arms(Expr subject, Ty.Enum of, List<(List<BigInteger> Numbers, Seq<Statement> Body)> arms) {
        if (of.Holds) {
            // The number stands in the first byte, and is asked for as an enum's that holds nothing.
            var bare = of.Bared;
            var name = Whole(new Variable("name", bare, VariableKind.Local, default));
            return Arms(new Read(name), bare, arms).Prepend(new Store(name, new Taken(bare, subject, null))).ToArray();
        }
        Comparison Is(BigInteger n) => new(Cmp.Eq, subject, new Literal(of, new[] { Literals.Bits(of.Whole, n) }));
        var all = arms.SelectMany((a, i) => a.Numbers.Select(n => (Number: n, Arm: i))).OrderBy(x => x.Number).ToList();
        if (all.Count <= Tried) {
            // The last needs no question: one of them it is.
            var rest = arms[^1].Body;
            for (var i = arms.Count - 2; i >= 0; i--) {
                rest = new Statement[] { new Branch(arms[i].Numbers.Select(n => (Expr)Is(n)).Aggregate((a, b) => new Logic(false, a, b)), arms[i].Body, rest) };
            }
            return rest;
        }
        var place = Whole(new Variable("arm", Ty.U32, VariableKind.Local, default));
        var number = new Retyped(of.Number, subject);
        Store At(int arm) => new(place, Constant(Ty.U32, arm));
        // Halves a range until one is left; below says whether x lies under a place in it.
        static Seq<Statement> Halved(int from, int to, Func<int, Expr> below, Func<int, Seq<Statement>> one) {
            if (from + 1 == to) {
                return one(from);
            }
            var half = (from + to) / 2;
            return new Statement[] { new Branch(below(half), Halved(from, half, below, one), Halved(half, to, below, one)) };
        }
        var find = Halved(0, all.Count, i => new Comparison(Cmp.Lt, number, Constant(of.Number, all[i].Number)),
            i => new Statement[] { new Branch(Is(all[i].Number), new Statement[] { At(all[i].Arm) }, Seq<Statement>.Empty) });
        var take = Halved(0, arms.Count, i => new Comparison(Cmp.Lt, new Read(place), Constant(Ty.U32, i)), i => arms[i].Body);
        return find.Prepend(At(arms.Count - 1)).Concat(take).ToArray();
    }

    /// <summary>The variables a loop's body assigns: what was proved of them before it no longer holds inside or after.</summary>
    void Havoc(Syntax body) {
        foreach (var n in body.Nodes) {
            if (n.Kind == SyntaxKind.Assign && n.Nodes.Count > 0) {
                var root = n.Nodes[0];
                while (root.Kind == SyntaxKind.Select && root.Nodes.Count > 0) {
                    root = root.Nodes[0];
                }
                if (Find(root.Text) is { } v) {
                    flow.Forget(v);
                }
            }
            if (IsOwnState(n)) {
                module.Fields.ForEach(f => flow.Forget(f.Variable));
            }
            Havoc(n);
        }
    }

    Seq<Statement> Loop(Syntax body, Ty result) {
        var before = flow;
        flow = before.Clone();
        loops++;
        var statements = Statements(body, result);
        loops--;
        before.InDoubt.UnionWith(flow.InDoubt);
        flow = before;
        return statements;
    }

    /// <summary>Set where two compilations are compared whose functions have other names: no name is in the machine code then.</summary>
    internal static readonly AsyncLocal<bool> Nameless = new();

    /// <summary>
    /// What a loop does that has had its bound of turns and more to do: its else, or a fault that names it. A name and not a line, for
    /// a line moves with the comments above it, which change no product.
    /// </summary>
    Seq<Statement> Past(Syntax s, int nth, Ty result) {
        if (s.Nodes[^2].Kind == SyntaxKind.Block) {
            return Otherwise(s.Nodes[^2], result);
        }
        if (where == Where.Shader) {
            Error("E003", s.Nodes[^2].Span, "this loop is not proved to end within its bound, and a shader cannot stop there; say what it gives then", StandAt(s.Nodes[^2].Span.End, $" else {{ return {Zero(result)} }}"));
        }
        current.Effect |= Effect.Sim;
        current.OutsideGpu ??= (s.Span, "a loop that its bound may end");
        return new Statement[] { new Fault(Text(Nameless.Value ? "a loop\0" : $"{module.Name}.{current.Name} loop {nth}\0")) };
    }

    Statement? For(Syntax s, Ty result) {
        if (s.Token(TokenKind.Name, 1) is not { } n || s.Nodes.Count == 0 || s.Nodes[^1] is not { Kind: SyntaxKind.Block } body) {
            return null;
        }
        var nth = ++current.Loops;
        var typed = ResultNode(s);
        var parts = s.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Block).ToList();
        if (parts.Count < 2) {
            return null;
        }
        Ty? type = typed is { } t ? Type(t) : null;
        if (typed is { } annotation && type is { IsUnknown: false } && type.Scalar?.IsInt != true) {
            Error("T001", annotation.Span, $"a loop counter needs a whole number, but this declares {type}; omit the type to infer it from the bounds",
                Replace(new Span(n.End, annotation.Span.End), ""));
            return null;
        }
        Expr first, end;
        var bare = type is null && Flexible(parts[0]) && Flexible(parts[1]);
        if (bare) {
            type = EitherNegative(parts[0], parts[1]) ? Ty.I32 : Ty.U32;
        }
        if (type is null) {
            (first, end) = Pair(parts[0], parts[1], null);
        } else {
            (first, end) = (Coerce(Bind(parts[0], type), type, parts[0].Span), Coerce(Bind(parts[1], type), type, parts[1].Span));
        }
        // With ends that were refused its body is checked all the same, and of its counter nothing is said.
        Statement? Refused(Ty of) {
            Havoc(body);
            var made = new Variable(s.TextOf(n), of, VariableKind.Local, n.Span);
            Introduce(made);
            var before = flow;
            flow = before.Clone();
            flow.Assign(made);
            flow.InDoubt.Add(made);
            Loop(body, result);
            flow = before;
            Retire(made);
            return null;
        }
        if (first.Type.IsUnknown || end.Type.IsUnknown) {
            return Refused(type ?? (first.Type.IsUnknown ? end.Type : first.Type));
        }
        if (first.Type != end.Type || first.Type.Scalar is not { IsInt: true }) {
            if (first.Type != end.Type) {
                Mismatch(first.Type, end.Type, parts[0], parts[1]);
            } else {
                Error("T001", parts[1].Span, $"a loop counts whole numbers, and this is {end.Type}", Stand(parts[0].Span, "0"), Stand(parts[1].Span, "1"));
            }
            return Refused(Ty.Unknown);
        }
        var extra = s.Token(TokenKind.Inclusive) is null ? 0 : 1;
        var trips = first.Range.IsEmpty || end.Range.IsEmpty ? 0 : end.Range.High - first.Range.Low + extra;
        long bound;
        if (parts.Count > 2) {
            bound = Whole(parts[2], "a loop's bound") ?? 1;
            if (s.Nodes[^2].Kind != SyntaxKind.Block && first is Literal && end is Literal && trips > bound) {
                Error("R009", parts[2].Span, $"this loop runs {trips} times, which is past its bound", Replace(parts[2].Span, $"{trips}"));
                return Refused(first.Type);
            }
        } else if (trips > 1 << 20 && !(IsLength(parts[1]) && trips <= uint.MaxValue)) {  // a view's length is known where it is made
            Error("R009", parts[1].Span, $"this loop is proved only to run at most {trips} times; state the most it runs, with 'bound'", StandAt(parts[1].Span.End, " bound 1024"));
            return Refused(first.Type);
        } else {
            bound = (long)BigInteger.Max(1, trips);
        }
        List<Statement>? asked = null;
        var blocks = end;
        if (trips > bound) {
            // One question before the first turn. Their distance may fit no signed type, so it asks whether the end lies past the last it may have.
            (var one, first) = Keep(first);
            (var other, end) = Keep(end);
            var wide = first.Type.Scalar is { IsSigned: true, Width: < 64 };
            Expr As(Expr e) => wide ? new Cast(Ty.I64, ConvertOp.Convert, e) : e;
            asked = [one, other];
            asked.Add(new Branch(new Comparison(Cmp.Gt, As(end), new Operate(As(first).Type, Arith.Add, Mode.Sat, As(first), Constant(As(first).Type, bound - extra))), Past(s, nth, result), Seq<Statement>.Empty));
        } else if (s.Nodes[^2].Kind == SyntaxKind.Block) {
            Otherwise(s.Nodes[^2], result);
        }
        // It counts between two numbers that were made once, before it, whatever its body does to the names they were made of.
        var stop = new Variable("stop", end.Type, VariableKind.Local, n.Span);
        Become(Whole(stop), end);
        // Up to x / 64 there are blocks of 64 in x, and the last one ends in it too. Below zero a quotient lies above its number.
        var block = blocks is Operate { Op: Arith.Div, A.Range.Low.Sign: >= 0, B: Literal { Range.Low: var per } } && per > 1 && per <= int.MaxValue ? (int)per : 0;
        if (block > 0 && Linear(((Operate)blocks).A) is var (whole, past)) {
            flow.Learn(new Term(stop, -block), -past, whole);
        }
        Havoc(body);
        var counter = new Variable(s.TextOf(n), first.Type, VariableKind.Local, n.Span);
        Introduce(counter);
        if (bare) {
            counters[counter] = n.End;
        }
        var before = flow;
        flow = before.Clone();
        flow.Assign(counter);
        flow.Know(Whole(counter), trips <= 0 ? Range.Nothing : new Range(first.Range.Low, BigInteger.Min(end.Range.High + extra, first.Range.High + bound) - 1));
        Learn(new Read(Whole(counter)), 1 - extra, new Read(Whole(stop)));
        if (block > 0) {
            flow.Learn(new Term(counter, -block), block * (1 - extra), new Term(stop, -block));
        }
        var statements = Loop(body, result);
        flow = before;
        Retire(counter);
        this.before = asked;
        return new Count(counter, first, end, bound, statements, extra != 0);
    }

    Statement? While(Syntax s, Ty result) {
        if (s.Nodes.Count < 3 || s.Nodes[^1] is not { Kind: SyntaxKind.Block } body) {
            return null;
        }
        var nth = ++current.Loops;
        Havoc(body);
        var condition = Coerce(Bind(s.Nodes[0], Ty.Bool), Ty.Bool, s.Nodes[0].Span);
        Doubt(s.Nodes[0]);
        var bound = 0L;
        if (s.Nodes[1].Text == "unbounded") {
            const string why = "it can wait indefinitely in an unbounded loop";
            if (where != Where.Function) {
                Error(where == Where.Shader ? "E003" : "E002", s.Nodes[1].Span, "a tick and a shader always end, so each loop of theirs has a bound", Stand(s.Nodes[1].Span, "bound 64"));
            }
            current.Node ??= why;
            current.Beyond ??= (s.Nodes[1].Span, why);
        } else {
            bound = s.Nodes[1].Kind == SyntaxKind.Missing ? 1 : Whole(s.Nodes[1], "a loop's bound") ?? 1;
        }
        var before = flow;
        flow = before.Clone();
        Narrow(condition, true);
        var statements = Loop(body, result);
        flow = before;
        if (condition.Type.IsUnknown || bound == 0) {
            return condition.Type.IsUnknown ? null : new Repeat(condition, 0, statements);
        }
        // It counts its turns, and one more than its bound is past it.
        var turns = new Read(Whole(new Variable("turns", Ty.U32, VariableKind.Local, s.Span)));
        var over = new Read(Whole(new Variable("over", Ty.Bool, VariableKind.Local, s.Span)));
        var (past, leaves) = (Past(s, nth, result), s.Nodes[^2].Kind == SyntaxKind.Block);
        this.before = [new Store(turns.Place, Constant(Ty.U32, 0))];
        var loop = new Repeat(condition, bound + 1, statements.Prepend(new Store(turns.Place, new Operate(Ty.U32, Arith.Add, Mode.Wrap, turns, Constant(Ty.U32, 1))))
            .Prepend(new Branch(new Comparison(Cmp.Eq, turns, Constant(Ty.U32, bound)), leaves ? new Statement[] { new Store(over.Place, Constant(Ty.Bool, 1)), new Break() } : past, Seq<Statement>.Empty)).ToArray());
        if (!leaves) {
            return loop;
        }
        this.before.Add(new Store(over.Place, Constant(Ty.Bool, 0)));
        this.before.Add(loop);
        return new Branch(over, past, Seq<Statement>.Empty);
    }

    /// <summary>The parameter, or its length, that this function's result ends at.</summary>
    Expr EndOf(ResultEnd end) => ReadPlace(current.Parameters[end.Parameter] is var p && end.Length ? new Place(p, 1, 1, -1, Ty.U64) : Whole(p));

    /// <summary>Whether what another function promises of its answer is what this one does: the same end, or one before it.</summary>
    bool Passes((int More, Expr End) known) => Proves(known.End, current.End!.Value.More - known.More, EndOf(current.End.Value));

    /// <summary>The constant end has already been checked. A parameter can
    /// supply the other end only where there is at least one value to give.</summary>
    Expr AtEnd(Expr value, Ty result, Syntax node) {
        if (value.Type.IsUnknown || current.End is not { } end) return value;
        var stop = EndOf(end);
        if (Proves(value, end.More, stop)) return value;
        var low = result.Domain.Low;
        var room = Proves(Constant(new Ty.Plain(result.Pir!), low), end.More, stop);
        if (room && ShortClamp(Ungroup(node))) {
            var type = new Ty.Plain(result.Pir!);
            var high = end.More == 0 ? stop : new Operate(type, Arith.Sub, Mode.Proved, stop, Constant(type, 1)) {
                Range = new(low, stop.Range.High - 1),
            };
            return new Operate(type, Arith.Min, Mode.Proved, value, high) { Range = Range.Arith(Arith.Min, value.Range, high.Range) };
        }
        var name = current.Parameters[end.Parameter].Name;
        var last = (end.Length ? $"length({name})" : name) + (end.More == 0 ? "" : " - 1");
        var advice = room ? "use clamp(...) or guard the return with if and else" : "the range may be empty, guard the return with if and else first";
        return Bad("R015", node.Span, $"this result is not proved to fit (proved: {value.Range.Low} to {value.Range.High}, promised: {low} to {last}) — {advice}",
            room ? Stand(node.Span, $"clamp({node.Text})") : current.Result is Ty.Maybe ? Stand(node.Span, "none") : Stand(ResultNode(current.Syntax)!.Value.Span, $"{new Ty.Plain(result.Pir!)}"));
    }

    Statement? Give(Syntax s, Ty result) {
        Expr? value = null;
        if (s.Nodes.Count > 0) {
            var node = s.Nodes[^1];
            if (result is Ty.Maybe maybe) {
                flow.Dead = true;
                if (node is { Kind: SyntaxKind.Name, Text: "none" } && Find("none") is null) {
                    return new Leave(maybe.Of is Ty.View ? new Build(maybe, new Expr[] { Constant(Ty.Ptr, 0), Number(ulong.MaxValue) })
                        : new Build(maybe, maybe.Leaves.Select(l => (Expr)new Literal(new Ty.Plain(l), Enumerable.Repeat(UInt128.Zero, l.Lanes).ToArray())).ToArray()));
                }
                var answer = node.Kind is SyntaxKind.Invoke or SyntaxKind.Instead || KeptIn(node) is not null ? Opened(BindPlace(node, maybe.Of)) : null;
                if (answer is { Type: Ty.Maybe } && Same(answer.Type, maybe) && (current.End is null || ending.TryGetValue(answer, out var known) && Passes(known))) {
                    var passes = new Leave(answer);  // what it calls may give none, and then so does this
                    said[passes] = node.Span;
                    return passes;
                }
                if (answer is { Type: Ty.Maybe } && Same(answer.Type, maybe)) {
                    Error("R015", node.Span, $"this call does not say of its answer what '{current.Name}' says of its own; take it out by a let, and ask with an if", Stand(node.Span, "none"));
                    return null;
                }
                var given = Coerce(answer is null or { Type: Ty.Maybe } ? Bind(node, maybe.Of) : answer, maybe.Of, node.Span);
                given = AtEnd(given, maybe.Of, node);
                if (given.Type.IsUnknown) {
                    return null;
                }
                var gives = new Leave(new Build(maybe, maybe.Of is Ty.View ? new[] { given } : [given, Constant(Ty.Bool, 1)]));
                said[gives] = node.Span;
                return gives;
            }
            if (result == Ty.None) {
                Error("T022", node.Span, "this code gives no value, so nothing takes this one", Stand(node.Span, ""));
                return null;
            }
            value = Bind(node, result);
            value = value.Type == Ty.None ? Bad("T022", node.Span, "this call gives no value", Stand(node.Span, Zero(result))) : Coerce(value, result, node.Span);
            value = AtEnd(value, result, node);
        } else if (result != Ty.None && !result.IsUnknown) {
            Error("A007", s.Span, $"'{current.Name}' gives {result}, and this return gives nothing", StandAt(s.Span.End, " " + Zero(result)));
        }
        flow.Dead = true;
        if (value is { Type.IsUnknown: true }) {
            return null;
        }
        var leave = new Leave(value);
        said[leave] = s.Nodes.Count > 0 ? s.Nodes[^1].Span : s.Span;
        return leave;
    }

    /// <summary>An expression that ends a block of statements: a call, or a value that only <c>return</c> gives (spec/lang.md §4).</summary>
    Statement? Last(Syntax s, Ty result) {
        if (result == Ty.None || loops > 0 || s.Nodes.Count == 0 || s.Nodes[^1].Kind is SyntaxKind.Invoke or SyntaxKind.Missing or SyntaxKind.Error) {
            return CallStatement(s);
        }
        Error("T022", s.Span, $"'{current.Name}' gives its value with 'return'", Insert(s.Span.Start, "return "));
        return Give(s, result);
    }

    Statement? CallStatement(Syntax s) {
        if (s.Nodes.Count == 0) {
            return null;
        }
        var call = s.Nodes[^1];
        if (call.Kind is SyntaxKind.Missing or SyntaxKind.Error) {
            return null;
        }
        if (call.Kind != SyntaxKind.Invoke) {
            Error("T022", call.Span, "nothing takes this value; a statement assigns, calls or controls", Stand(call.Span, ""));
            LoseLine(Span.At(call.Span.End + 1));
            return null;
        }
        if (call.Nodes[0] is { Kind: SyntaxKind.Name, Text: "store" }) {
            if (!Counted(call, "store", 3) || !ByName(call, "store", null)) {
                return null;
            }
            var args = ArgumentsOf(call);
            var type = MemoryType(args[0].Value);
            var at = Storing(call.Span, () => Bind(args[1].Value, where == Where.Tick ? new Ty.View(Byte, true) : Ty.Ptr));
            if (type is null) {
                Bind(args[2].Value, null);
                return null;
            }
            if (See(at) is { } bytes) {
                if (!bytes.Type.Writes) {
                    Error("N011", args[1].Value.Span, $"{bytes.Type} only reads; take &[u8] to write", Stand(call.Span, ""));
                    return null;
                }
                var stored = Coerce(Bind(args[2].Value, type), type, args[2].Value.Span);
                current.Effect |= Effect.Sim;
                return Start(type, bytes, args[1].Value, args[0].Value, Stand(call.Span, "")) && !stored.Type.IsUnknown ? new MemoryWrite(type, After(bytes.First, Vouch(bytes.At)), stored) : null;
            }
            at = Coerce(at, Ty.Ptr, args[1].Value.Span);
            var value = type is null ? UnknownValue : Coerce(Bind(args[2].Value, type), type, args[2].Value.Span);
            if (where is Where.Tick or Where.Migrate or Where.Shader) {
                Outermost(where == Where.Shader ? "E003" : "E002", call.Span);
                Error(where == Where.Shader ? "E003" : "E002", call.Span, $"store writes memory, which {(where == Where.Shader ? "shaders" : "simulation")} cannot reach; assign a state field", Stand(call.Span, ""));
                return null;
            }
            current.Node ??= "it writes memory";
            return at.Type.IsUnknown || value.Type.IsUnknown ? null : new MemoryWrite(type!, at, value);
        }
        alone = call.Span;
        var bound = Bind(call, null);
        if (bound is Invoke { Type: var answer } && answer != Ty.None) {
            if (answer == current.Result && current.Syntax.Child(SyntaxKind.Block)?.Nodes is [.., var end] && end == s) {
                Error("T022", s.Span, $"{FunctionSymbol.Said(current.Name)} gives its value with 'return'", Insert(s.Span.Start, "return "));
                flow.Dead = true;
                return new Do(bound);
            }
            Error("T022", call.Span, $"'{call.Nodes[0].Text}' gives {answer}, and nothing takes it; use it, or write let _ = to pass over it", new Edit(Span.At(call.Span.Start), "let _ = ", StandIn: false));
        }
        if (bound is Invoke or AtomicUpdate) {
            return new Do(bound);
        }
        if (!bound.Type.IsUnknown) {
            Error("T022", call.Span, "nothing takes this value; a statement assigns, calls or controls", Stand(call.Span, ""));
        }
        return null;
    }

    // ---- the pass

    static readonly Ty Position = new Ty.Plain(PType.Vec(Kind.Float32, 4));

    /// <summary>The pass being checked.</summary>
    PassSymbol? drawn;

    void Pass(Syntax s) {
        if (s.Token(TokenKind.Name, 1) is not { } n) {
            return;
        }
        Declare(s.TextOf(n), "a pass", n.Span);
        var pass = new PassSymbol(s.TextOf(n));
        module.Passes.Add(pass);
        drawn = pass;
        if (s.Token(TokenKind.Name, 2) is { } kind && s.TextOf(kind) != "graphics") {
            Error("N005", kind.Span, $"a pass is graphics, not '{s.TextOf(kind)}'", Replace(kind.Span, "graphics"));
        }
        passBodyAt = s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End;
        Settings(s, pass);
        (where, current) = (Where.Shader, new FunctionSymbol(pass.Name, s));
        foreach (var d in s.All(SyntaxKind.Draw)) {
            int Count(int nth, string what) => d.Nodes.Count > nth && Whole(d.Nodes[nth], what) is { } n ? (int)Math.Min(n, int.MaxValue) : 1;
            (pass.Draw, pass.Instances) = (Count(0, "what draw takes"), Count(1, "how many instances"));
            if (d.Token(TokenKind.Name, 1) is { } name && d.TextOf(name) != "instances") {
                Error("N005", name.Span, $"draw takes instances, not '{d.TextOf(name)}'", Replace(name.Span, "instances"));
            }
        }
        Required(s, SyntaxKind.Draw, "draw", " draw 3 ");
        Stage(s, SyntaxKind.Vertex, "position", "(0, 0, 0, 1)", f => pass.Vertex = f, pass);
        Stage(s, SyntaxKind.Fragment, "color0", "(1, 1, 1, 1)", f => pass.Fragment = f, pass);
        where = Where.Constant;
    }

    void Required(Syntax pass, SyntaxKind kind, string what, string text) {
        var all = pass.All(kind).ToList();
        if (all.Count == 0) {
            Error("N012", pass.Token(TokenKind.Name, 1)!.Value.Span, $"the pass has no {what}", Insert(pass.Span.End - (pass.Text.EndsWith('}') ? 1 : 0), text));
        }
        foreach (var extra in all.Skip(1)) {
            Error("N003", extra.Span, $"a pass has one {what}, and this one already has it", Stand(extra.Span, ""));
        }
    }

    void Settings(Syntax s, PassSymbol pass) {
        var args = ArgumentsOf(s);
        var list = s.Child(SyntaxKind.Arguments)?.Span ?? Span.At(passBodyAt);
        if (args.Count == 0 || args[0].Name is not null || args[0].Value.Text != "screen") {
            Error("T018", list, "a graphics pass states its target first, which is screen: graphics(screen, clear = (0, 0, 0, 1))", Replace(list, "(screen, clear = (0, 0, 0, 1))"));
            return;
        }
        foreach (var (name, value) in args.Skip(1).Select(a => (a.Name, a.Value))) {
            switch (name) {
                case null when value.Text == "depth":
                    pass.Depth = true;
                    break;
                case "blend" when value.Text is "over" or "add":
                    pass.Blend = value.Text == "over" ? Puck.Formats.Blend.Over : Puck.Formats.Blend.Add;
                    break;
                case "clear":
                    if (pass != module.Passes[0]) {
                        Error("T018", value.Span, $"a clear here would take away what '{module.Passes[0].Name}' drew; a module's later passes draw over it", Replace(list, "(screen)"));
                    }
                    if (ConstantExpression(value, Position, "the clear colour") is Literal { Type.IsUnknown: false } c) {
                        pass.Clear = [.. c.Lanes.Select(l => BitConverter.Int32BitsToSingle((int)l))];
                    }
                    break;
                default:
                    Error("T018", value.Span, "after its target a graphics pass states only clear = a colour, depth, and blend = over or add", Replace(list, "(screen)"));
                    break;
            }
        }
    }

    void Stage(Syntax pass, SyntaxKind kind, string output, string fallback, Action<FunctionSymbol> set, PassSymbol symbol) {
        var word = kind == SyntaxKind.Vertex ? "vertex" : "fragment";
        Required(pass, kind, word, kind == SyntaxKind.Vertex ? " vertex(i: vertex_index) -> position { (corner(i), 0, 1) } " : $" fragment -> color0 {{ {fallback} }} ");
        if (pass.Child(kind) is not { } s || s.Child(SyntaxKind.Block) is not { } body) {
            return;
        }
        if (s.Token(TokenKind.Name, 1) is { } o && s.TextOf(o) != output) {
            Error("N005", o.Span, $"a {word} gives {output}, not '{s.TextOf(o)}'", Replace(o.Span, output));
        }
        foreach (var p in kind == SyntaxKind.Vertex ? s.All(SyntaxKind.Parameter) : []) {
            if (p.Token(TokenKind.Name) is { } n && p.Nodes.Count > 0) {
                symbol.Between.Add(new Variable(p.TextOf(n), Passed(p.Nodes[0]), VariableKind.Parameter, n.Span, symbol.Between.Count));
            }
        }
        if (kind == SyntaxKind.Fragment && s.Token(TokenKind.Name, 2) is { } place) {
            symbol.Placed = true;
            if (s.TextOf(place) != "position") {
                Error("N005", place.Span, $"a fragment gives its colour and, where it lies elsewhere than its triangle, its position, not '{s.TextOf(place)}'", Replace(place.Span, "position"));
            } else if (!symbol.Depth) {
                Error("T018", place.Span, "a fragment's position says only how near it is, and nothing asks that in a pass without depth: graphics(screen, depth)", Stand(place.Span, "position"));
            }
        }
        var f = new FunctionSymbol($"{symbol.Name}{FunctionSymbol.Made}{word}", s) {
            Effect = Effect.Gpu, Result = kind == SyntaxKind.Fragment ? symbol.Placed ? new Ty.Record(Given, [("color0", Position), ("position", Position)]) : Position : symbol.Between.Count == 0 ? Position : new Ty.Record(Given, [("position", Position), .. symbol.Between.Select(v => (v.Name, v.Type))]),
        };
        set(f);
        var taken = 0;
        foreach (var p in s.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) {
            if (p.Token(TokenKind.Name) is not { } n || p.Nodes.Count == 0) {
                continue;
            }
            if (kind == SyntaxKind.Fragment) {
                var type = Passed(p.Nodes[0]);
                var given = taken < symbol.Between.Count ? symbol.Between[taken] : null;
                if (!type.IsUnknown && (given is null || given.Name != p.TextOf(n) || given.Type != type && !given.Type.IsUnknown)) {
                    Error("T033", p.Span, given is null ? $"the vertex gives {(symbol.Between.Count == 0 ? "nothing beside its position" : $"{symbol.Between.Count} beside its position")}, and a fragment takes what it gives"
                        : $"the vertex gives '{given.Name}: {given.Type}' here; a fragment takes the same, in the same order", given is null ? Stand(p.Span, "") : Replace(p.Span, $"{given.Name}: {given.Type}"));
                    type = given?.Type ?? Ty.Unknown;
                }
                f.Parameters.Add(new Variable(p.TextOf(n), type, VariableKind.Parameter, n.Span, taken++));
                continue;
            }
            if (p.Nodes[0].Text is not ("vertex_index" or "instance_index")) {
                Error("N005", p.Nodes[0].Span, $"a vertex takes vertex_index or instance_index, not '{p.Nodes[0].Text}'", Replace(p.Nodes[0].Span, "vertex_index"));
                f.Parameters.Add(new Variable(p.TextOf(n), Ty.Unknown, VariableKind.Parameter, n.Span, 0));
                continue;
            }
            f.Parameters.Add(new Variable(p.TextOf(n), Ty.I32, VariableKind.Parameter, n.Span, p.Nodes[0].Text == "vertex_index" ? 0 : 1));
        }
        var saved = flow;
        StageCode(f, body, symbol);
        flow = saved;
    }

    /// <summary>The type of what goes from the vertex to the fragment.</summary>
    Ty Passed(Syntax s) {
        var type = Type(s);
        if (type.IsUnknown || type.Pir is { Kind: Kind.Float32 or Kind.I32 or Kind.U32 }) {
            return type;
        }
        Error("E003", s.Span, $"a fragment takes float32, i32, u32 and their vectors, and this is {type}", Stand(s.Span, "float32"));
        return Ty.Unknown;
    }

    /// <summary>The name of what a vertex gives, which no source can write.</summary>
    const string Given = "a vertex's values";

    /// <summary>A stage's code: its vertex and instance index lie below what the draw counts.</summary>
    void StageCode(FunctionSymbol f, Syntax block, PassSymbol pass) {
        var (savedCurrent, savedFlow) = (current, flow);
        current = f;
        flow = savedFlow.Clone();
        foreach (var p in f.Parameters) {
            Introduce(p);
            if (f == pass.Vertex) {
                flow.Know(Whole(p), new Range(0, (p.Index == 0 ? pass.Draw : pass.Instances) - 1));
            }
        }
        f.Body = Statements(block, f.Result);
        if (!flow.Dead) {
            Error("A007", block.Span, "a stage's block ends in the value it gives", StandAt(block.Span.End - (block.Text.EndsWith('}') ? 1 : 0), " (0, 0, 0, 1) "));
        }
        foreach (var p in f.Parameters) {
            Retire(p);
        }
        (current, flow) = (savedCurrent, savedFlow);
    }
}
