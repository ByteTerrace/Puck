using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Checker {
    int loops;

    // ---- Code blocks

    /// <summary>Functions whose bodies have already been checked (a constant call can force checking out of order).</summary>
    readonly HashSet<FunctionSymbol> read = [];
    /// <summary>Functions currently on the checking stack to avoid re-entering them during lookahead.</summary>
    readonly HashSet<FunctionSymbol> reading = [];

    void Function(FunctionSymbol f) {
        if (!f.Steps && f.Syntax.Child(SyntaxKind.Block) is { } b && read.Add(f)) {
            // A generic lookahead pass may have already checked this body with different instantiations.
            f.Calls.Clear();
            f.OutsideCalls.Clear();
            reading.Add(f);
            Aside(() => Body(f, "function", () => {
                chosen = f.Chosen;
                leftOpen = Named(f.Any);
                Code(f, b, Where.Function);
            }));
            reading.Remove(f);
        }
    }

    /// <summary>Hides local, input and state field names while checking another body. A constant call or a late specialization must see only its own scope.</summary>
    void Aside(Action read) {
        var own = (chosen, leftOpen, open, showing, tried, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, last, wrapping, nobody);
        var seen = locals.Values.Concat(module.Fields.Select(f => f.Variable)).Concat(module.Inputs).Where(v => declared.TryGetValue(v.Name, out var d) && d.Span == v.Span).Select(v => (v.Name, Was: declared[v.Name])).ToList();
        var (inside, told, shown, script) = (locals.ToList(), said.ToList(), proved.ToList(), scripting);
        scripting = null;
        foreach (var (name, _) in seen) {
            Undeclare(name);
        }
        locals.Clear();
        said.Clear();
        proved.Clear();
        (chosen, leftOpen, open, showing, tried, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, wrapping, nobody) = (null, [], false, false, false, 0, 0, null, null, null, null, Span.At(-1), null, null, null, false, null);
        read();
        scripting = script;
        (chosen, leftOpen, open, showing, tried, otherwises, behind, ahead, failing, fallback, before, refused, writing, unstored, counting, last, wrapping, nobody) = own;
        foreach (var (name, was) in seen) {
            if (declared.TryGetValue(name, out var function)) beside[name] = function;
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

    /// <summary>Checks a module's <c>tick</c> or <c>begin</c> block under simulation rules.</summary>
    FunctionSymbol Simulated(Syntax s, string name) {
        var f = new FunctionSymbol(name, s) { Effect = Effect.Sim };
        if (s.Child(SyntaxKind.Block) is { } b) {
            Body(f, name, () => {
                Code(f, b, Where.Tick);
                Drawn(f);
                if (name == "tick") f.After = Pass(f);
            });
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
            Error("T017", s.Operator!.Value.Span, new("`entry` requires one `ptr` parameter and a `u32` result") {
                Note = "`entry` receives the platform start value and returns the exit code.",
                Help = "Declare `entry(start: ptr) -> u32 { ... }`.",
            }, Stand(new Span(s.Span.Start, end), "entry(start: ptr) -> u32 "));
            return;
        }
        if (s.Child(SyntaxKind.Block) is { } b) {
            Body(f, "entry", () => Code(f, b, Where.Function));
        }
    }

    bool settled;

    /// <summary>Checks migration between layouts. On fallthrough, underived value fields need definite assignment and in-place fields must be mentioned.</summary>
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
        // Fields with broken types were already reported at their declarations.
        var open = Front.Open(previous, state);
        var missing = module.Fields.Where(x => open.Contains(x.Variable.Name) && !x.Variable.Type.IsUnknown && !(x.Variable.Type.InPlace ? Says(b, x.Variable.Name) : last.Assigned(x.Variable))).ToList();
        if (missing.Count > 0) {
            var text = string.Concat(missing.SelectMany(m => Carries(new Ty.Member(m.Variable.Name, m.Variable.Type, m.Was), previous)).Select(line => $" {line}"));
            Error("A002", s.Operator!.Value.Span, new($"`migrate` does not cover {string.Join(", ", missing.Select(m => $"`{m.Variable.Name}`"))}") {
                Note = $"No automatic migration derives {(missing.Count == 1 ? "this field" : "these fields")} from the running state.",
                Help = $"Assign {(missing.Count == 1 ? "it" : "each field")} in this `migrate` block.",
            }, StandAt(b.Span.End - (b.Text.EndsWith('}') ? 1 : 0), text + " "));
        }
    }

    /// <summary>Generates a default conversion expression from a previous field value for a <c>migrate</c> placeholder edit.</summary>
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
            // Map each old variant by name; unmatched variants fall back to the first variant for author review.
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

    /// <summary>Returns whether migrating between <paramref name="from"/> and <paramref name="to"/> requires a <c>match</c> over enum payloads.</summary>
    static bool Told(Ty from, Ty to) => (from, to) is (Ty.Enum a, Ty.Enum b) && a.Optional == b.Optional && (a.Holds || b.Holds) && !Same(a, b);

    /// <summary>Builds or replaces a migration as a placeholder. The author must choose how to convert live state.</summary>
    internal static Edit SuggestMigration(Syntax module, LayoutDescriptor state, Ty.Record stateType, LayoutDescriptor previous) {
        var open = Front.Open(previous, state);
        var text = $"migrate {{\n{string.Join('\n', stateType.Members.Where(m => open.Contains(m.Name)).SelectMany(m => Carries(m, previous)).Select(line => "  " + line))}\n}}";
        return module.Child(SyntaxKind.Migrate) is { } done ? new Edit(done.Span, text, Trust: Trust.Placeholder)
            : new Edit(Span.At((module.Child(SyntaxKind.Tick) ?? module.Child(SyntaxKind.State)!.Value).Span.End), $"\n{text}\n", Trust: Trust.Placeholder);
    }

    /// <summary>Generates placeholder migration statements for a state field that cannot be migrated automatically.</summary>
    internal static IEnumerable<string> Carries(Ty.Member f, LayoutDescriptor previous) {
        // Arrays that shrink are not derived automatically, regardless of element type.
        IEnumerable<string> InPlace(Ty to, Ty from, string target, string read, int depth, bool all = false) {
            if (ScriptSymbol.Is(to)) {
                yield return $"{target}.stop()";
                yield break;
            }
            // Two layouts of a script are alike to `Same`, which passes over a variant that is gone.
            static bool Scripted(Ty t) => t is Ty.Record r && (ScriptSymbol.Is(r) || r.Members.Any(m => Scripted(m.Type))) || t is Ty.Array a && Scripted(a.Element) || t is Ty.Population p && Scripted(p.Element);
            var stops = Scripted(to) && to.ToLayout() != from.ToLayout();
            if (Same(from, to) && !stops && (!all || !to.InPlace)) {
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
                // Extract any variant payload inside its arm.
                var (now, arms) = ((Ty.Enum)to, new List<string>());
                foreach (var v in ((Ty.Enum)from).Values) {
                    var heir = now.Successor(v.Name) ?? now.Values[0];
                    var carried = heir.Of is null ? "" : $"({(v.Of is null || heir.Bare.Contains(v.Name) ? Zero(heir.Of) : Carry(v.Of, heir.Of, "was"))})";
                    arms.Add($"{v.Name}{(carried.Contains("was", StringComparison.Ordinal) ? "(was)" : "")} {{ {target} = .{heir.Name}{carried} }}");
                }
                yield return $"match {read} {{ {string.Join(' ', arms)} }}";
                yield break;
            }
            if (to is Ty.Population of && from is Ty.Population was0 && stops) {
                // Each member that lived is there already, and only what the script holds is gone.
                var lines = InPlace(of.Element, was0.Element, "one", "was", depth + 1).ToList();
                yield return lines.Exists(l => l.Contains("was", StringComparison.Ordinal)) ? $"for (id, was) in {read} {{ if let one = &{target}[id] {{ {string.Join(' ', lines)} }} }}" : $"for (id, one) in &{target} {{ {string.Join(' ', lines)} }}";
                yield break;
            }
            if (to is Ty.Population crowd) {
                var i = depth == 0 ? "i" : $"i{depth}";
                yield return from switch {
                    Ty.Array { Element: Ty.Enum { Optional: true, Some.Of: { } some } } many => $"for {i} in 0..{many.Count} {{ if let was = {read}[{i}] {{ {target}.add({Carry(some, crowd.Element, "was")}) }} }}",
                    Ty.Array many => $"for {i} in 0..{many.Count} {{ {target}.add({Carry(many.Element, crowd.Element, $"{read}[{i}]")}) }}",
                    Ty.Population before => $"for (id, was) in {read} {{ {target}[id] = {Carry(before.Element, crowd.Element, "was")} else {{ continue }} }}",
                    _ => $"{target}.clear()",
                };
            } else if (to is Ty.Array a && from is Ty.Array b) {
                var i = depth == 0 ? "i" : $"i{depth}";
                foreach (var line in InPlace(a.Element, b.Element, $"{target}[{i}]", $"{read}[{i}]", depth + 1, all || a.Count < b.Count))
                    yield return $"for {i} in 0..{Math.Min(a.Count, b.Count)} {{ {line} }}";
            } else if (to is Ty.Record r && from is Ty.Record old && (r.InPlace || stops || depth > 0 && old.Members.Any(o => r.Members.Any(m => (m.Name == o.Name || m.Was.Contains(o.Name)) && Told(o.Type, m.Type))))) {
                foreach (var m in r.Members) {
                    if (old.Members.FirstOrDefault(o => o.Name == m.Name || m.Was.Contains(o.Name)) is { } o && !(stops && !Scripted(m.Type) && Same(o.Type, m.Type)))
                        foreach (var line in !Scripted(m.Type) && Same(o.Type, m.Type) && !r.InPlace ? [$"{target}.{m.Name} = {read}.{o.Name}"] : InPlace(m.Type, o.Type, $"{target}.{m.Name}", $"{read}.{o.Name}", depth, all)) yield return line;
                }
            } else if (!to.InPlace) {
                yield return $"{target} = {Carry(from, to, read)}";
            }
        }
        var name = f.Name;
        if (ScriptSymbol.Is(f.Type)) {
            return [$"{name}.stop()"];
        }
        var old = previous.Root.Fields.First(x => x.Key == name || f.Was.Contains(x.Key));
        var (type, read) = (Ty.FromLayout(old.Type, old.Key), $"old.{old.Key}");
        return f.Type.InPlace || Told(type, f.Type) ? InPlace(f.Type, type, name, read, 0) : [$"{name} = {Carry(type, f.Type, read)}"];
    }

    /// <summary>Flow state at the end of the most recently checked code block.</summary>
    Flow last = new();

    void Code(FunctionSymbol f, Syntax block, Where place) {
        var (savedWhere, savedCurrent, savedFlow, savedWidest) = (where, current, flow, widest);
        (where, current, flow, widest) = (place, f, new Flow(), []);
        foreach (var p in f.Parameters) {
            Introduce(p);
        }
        foreach (var fact in f.Facts.Where(x => !x.OfResult)) Learned(fact, OfParameters(f));
        // What the module says of its state holds where its code begins, and has to hold again where it ends. A script and `migrate` are not told it:
        // a script writes none of the fields that it names, and `migrate` makes the state of which it is to hold.
        var own = place == Where.Function ? StateOf(f) : null;
        if (scripting is null && (own is not null || place == Where.Tick)) StateKnown(own);
        f.Body = scripting is { } script ? Scripted(script, block) : Statements(block, f.Result);
        if (!flow.Dead && scripting is null && (own is not null || place is Where.Tick or Where.Migrate)) {
            StateKept(Span.At(Math.Max(block.Span.Start, block.Span.End - 1)), $"where {(own is null ? $"`{f.Name}`" : FunctionSymbol.Said(f.Name))} ends", own);
        }
        // Also of an empty body: what is not walked counts as keeping all that it is given.
        f.Walked = new(f.Body, new Dictionary<object, Span>(said, ReferenceEqualityComparer.Instance), block.Span);
        if (ends) {
            HeldPlaces.Check(f, (span, place, name) => Error("E014", span, name.Length == 0 && place.Of is Ty.Population ? new($"`{place.Text.TrimStart('&')}` may be gone when the call runs: what else it is given may remove members") {
                    Note = "The check does not know which member goes.",
                    Help = "Work the other argument out first, with a `let`, and take the reference then.",
                }
                : name.Length == 0 ? new($"Call may alias payload reference from `{place.Text}` with a writable argument") {
                    Note = "The checker treats writes to the same enum or optional type as possible changes of variant.",
                    Places = place.Span.Length > 0 ? [(place.Span, "bound here")] : [],
                    Help = "Separate the operations so the call does not receive both references.",
                }
                : place.Of is Ty.Population ? new($"{name} may be gone: a member of `{place.Text.TrimStart('&')}` may have been removed") {
                    Note = "The check does not know which member goes.",
                    Places = place.Span.Length > 0 ? [(place.Span, "bound here")] : [],
                    Help = $"Use {name} before the member is removed, or `continue` or `return` after it.",
                }
                : new($"Reference {name} into `{place.Text}` may be invalid after a write") {
                    Note = "A write to the same enum or optional type can change the variant. The check ignores indices.",
                    Places = place.Span.Length > 0 ? [(place.Span, "bound here")] : [],
                    Help = $"Use {name} before the write, or bind it again with `if let` or `match`.",
                }, place.Text.Length == 0 ? [] : [Stand(place.Span, place.Text)]));
            ends = false;
        }
        said.Clear();
        var gives = Returns;
        if (!flow.Dead && gives != Ty.None) {
            // A trailing expression call matching the return type is likely missing `return`.
            var fix = block.Nodes is [.., { Kind: SyntaxKind.Call or SyntaxKind.Value } lastCall]
                && f.Body.LastOrDefault() is Do { Call.Type: var given } && given == gives
                ? Insert(lastCall.Span.Start, "return ")
                : Stand(Span.At(block.Span.End - (block.Text.EndsWith('}') ? 1 : 0)), $" return {Zero(gives)} ");
            Error("A007", Span.At(Math.Max(block.Span.Start, block.Span.End - 1)), new($"A path through {FunctionSymbol.Said(f.Name)} ends without returning `{gives}`") {
                Help = $"Return a `{gives}` value on every path.",
            }, fix);
        }
        foreach (var p in f.Parameters) {
            Retire(p);
        }
        last = flow;
        (where, current, flow, widest) = (savedWhere, savedCurrent, savedFlow, savedWidest);
    }

    /// <summary>Records a reference to a local variable or parameter if applicable.</summary>
    void Local(Variable v, Span at) {
        // One that the source does not name is the checker's own.
        if (v.Kind is VariableKind.Local or VariableKind.Parameter && v.Name != "_" && module.Syntax.Tree.Source.Slice(v.Span).SequenceEqual(v.Name)) {
            Noted(at, "local", $"{v.Span.Start}", v.Name, Uses.Reads);
        }
    }

    void Introduce(Variable v) {
        Local(v, v.Span);
        if (!Declare(v.Name, v.Kind == VariableKind.Parameter ? What.Parameter : What.Local, v.Span)) {
            misnamed.Add(v.Span);
        }
        locals[v.Name] = filled.GetValueOrDefault(v) ?? v;  // Bind the shadowing variable even if N002 was reported once.
        if (locals[v.Name] != v) flow.Assign(locals[v.Name]);
        Held(v.Type, v.Span, declaredTypes.TryGetValue(v, out var end) ? new Span(v.Span.End, end) : Span.At(v.Span.End),
            leaf => where != Where.Shader ? $": {FixedFor(v.Type)}" : leaf.IsVector ? $": float32x{leaf.Lanes}" : ": float32");
    }

    void Retire(Variable v) {
        if (locals.GetValueOrDefault(v.Name) is { } named && (named == v || named == filled.GetValueOrDefault(v))) {
            locals.Remove(v.Name);
        }
        if (declared.TryGetValue(v.Name, out var d) && d.Span == v.Span) {
            Undeclare(v.Name);
        }
    }

    /// <summary>Removes a name's declaration, restoring any shadowed function declaration.</summary>
    void Undeclare(string name) {
        if (beside.Remove(name, out var function)) declared[name] = function;
        else declared.Remove(name);
    }

    // ---- Statements

    Seq<Statement> Statements(Syntax block, Ty result) {
        var list = new List<Statement>();
        var mine = new List<Variable>();
        var told = false;
        var previous = 0;
        // Statements of a script run only when it does not look for the place where it stood (`Checker.Scripts.cs`).
        var (waits, guarded) = (Waits(block), 0);
        foreach (var original in block.Nodes) {
            var s = Reduced(original);
            var within = waits && s.Kind != SyntaxKind.Wait && s.Holds(SyntaxKind.Wait);
            if (within) Guard(list, ref guarded);
            var first = list.Count;
            if (showing) {
                if (source.Position(s.Span.Start).Line == previous) {
                    Error("X001", s.Span, new("Multiple statements on one line in `example` or `property`") { Help = "Put each statement on its own line." }, new Edit(Span.At(s.Span.Start), "\n  ", Trust: Trust.Fix));
                }
                previous = source.Position(s.Span.End).Line;
                list.Add(Report(ExampleReport.Line, Line(s)));
            }
            if (flow.Dead && !told && s.Kind != SyntaxKind.Error) {
                told = true;
                Error("A006", s.Span, new("Unreachable statement") {
                    Note = "Control cannot reach this statement through the preceding code.",
                    Help = "Remove the unreachable code or fix the preceding control flow.",
                }, Stand(new Span(s.Span.Start, block.Nodes[^1].Span.End), ""));
            }
            if (s.Kind == SyntaxKind.Wait) {
                Wait(s, list, ref guarded);
                continue;
            }
            if (s.Kind == SyntaxKind.Match) {
                list.AddRange(Match(s, result));
            } else {
                var priorStart = statementStart;
                statementStart = s.Span.Start;
                var kept = mine.Count;
                var problems = diagnostics.All.Count;
                var made = Statement(s, result, mine);
                if (!within) Waited(s, problems);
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
                foreach (var v in mine.Skip(showing && otherwises == 0 && current.Name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal) ? kept : mine.Count).Where(v => !v.Mutable && v.Type.Held is { Kind: not (Kind.Ptr or Kind.Bool) }).Take(ExampleReport.MostLets - current.Lets.Count)) {
                    list.Add(Report(ExampleReport.Lets + ExampleReport.Let * current.Lets.Count, new Read(Whole(v))));
                    current.Lets.Add(v);
                }
            }
            list.Skip(first).ToList().ForEach(x => x.Start = s.Span.Start);
            if (within && list.Count > first) {
                var entered = new Branch(new Logic(false, Running, StandsIn(s)), list.Skip(first).ToArray(), Seq<Statement>.Empty) { Start = s.Span.Start, Guards = true };
                list.RemoveRange(first, list.Count - first);
                list.Add(entered);
                guarded = list.Count;
            }
        }
        if (waits) Guard(list, ref guarded);
        foreach (var v in mine) {
            Retire(v);
        }
        return list.ToArray();
    }

    /// <summary>Maps lowered calls, returns, and writes back to their source spans for deferred analyses.</summary>
    readonly Dictionary<object, Span> said = new(ReferenceEqualityComparer.Instance);

    /// <summary>Guard statements generated before the statement most recently checked.</summary>
    List<Statement>? before;

    /// <summary>Checks a <c>let</c>, <c>var</c>, or assignment statement, attaching any trailing <c>else</c> branch to its checks.</summary>
    Statement? Asking(Syntax s, Ty result, List<Variable> mine) {
        if (s.Child(SyntaxKind.Block) is { } block) {
            failing = Otherwise(block, result, Right(s) is { } call && GivesState(call));
            ahead = [];
            asked = false;
        } else {
            fallback = (s.Span.End, result);
            if (s.Kind == SyntaxKind.Let && ResultNode(s) is null && s.Token(TokenKind.Name, 1) is { } name && s.TextOf(name) == "_" && Right(s) is { } dropped) return Dropped(s, dropped, mine);
        }
        var said = diagnostics.All.Count;
        var made = s.Kind == SyntaxKind.Assign ? Assign(s) : Local(s, mine);
        if (s.Child(SyntaxKind.Block) is { } idle && !asked && said == diagnostics.All.Count && made is Store { Value: var value } && Gives(value) && ahead!.All(Gives)) {
            var fixedSum = value is Operate { Type.Pir.IsFixed: true } && ahead!.Count == 0 ? value.Type : null;
            Error("T032", idle.Span, fixedSum is null ? new("This expression has no check that can branch to `else`") {
                    Help = "Remove the `else` branch.",
                }
                : new($"`{fixedSum}` arithmetic here cannot branch to `else` on overflow") {
                    Help = "Test the inputs with `if` if you need a separate case, or remove the `else` branch.",
                },
                Stand(new Span(Right(s)!.Value.Span.End, idle.Span.End), ""));
        }
        before ??= ahead;
        (ahead, failing, fallback) = (null, null, null);
        return made;
    }

    /// <summary>
    /// Checks <c>let _ = e</c>, which drops what <c>e</c> gives, and as well that it gives nothing: an optional value and the room of a source need no <c>else</c> here.
    /// What <c>e</c> reads on the way needs its proof as anywhere.
    /// </summary>
    Statement? Dropped(Syntax s, Syntax value, List<Variable> mine) {
        var (outside, missing) = (flow, new Break());
        bool Misses(Statement x) => x is Branch { Else: [var only] } && ReferenceEquals(only, missing);
        flow = outside.Clone();
        dropping = (value.Span, Ungroup(value).Span, missing);
        var made = Local(s, mine);
        var steps = ahead;
        (dropping, ahead, failing, fallback) = (null, null, null, null);
        if (steps is null) return made;
        flow = Flow.Join(flow, outside);
        (before, var last) = Nested(made is null ? steps : [.. steps, made], Misses, Seq<Statement>.Empty, Seq<Statement>.Empty, s.Span);
        return last;
    }

    /// <summary>The value that a <c>let _ =</c> drops, with its brackets and without, and what its missing room leads to.</summary>
    (Span Whole, Span Value, Break Missing)? dropping;
    bool Drops(Span at) => dropping is var (whole, value, _) && whole.Start <= at.Start && at.Start <= value.Start && value.End <= at.End && at.End <= whole.End;

    (int End, Ty Result)? fallback;

    string Exit(Ty result) => loops > 0 ? "break" : showing || result == Ty.None ? "return" : $"return {Zero(result)}";

    /// <summary>Returns the value expression of a <c>let</c>, <c>var</c>, or assignment statement.</summary>
    static Syntax? Right(Syntax s) => s.Nodes.Where(x => !IsType(x.Kind) && x.Kind is not (SyntaxKind.Block or SyntaxKind.Bindings)).Skip(s.Kind == SyntaxKind.Assign ? 1 : 0).Select(x => (Syntax?)x).LastOrDefault();

    /// <summary>Requires the failure branch to exit. A call given <c>&amp;state</c> can change fields even when its result is absent.</summary>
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
            Error("A011", block.Span, new("This `else` branch must exit on every path") {
                Help = showing ? "Return a boolean to report success or failure." : loops > 0 ? "End the branch with `return`, `break` or `continue`." : "End the branch with `return`, including a value if required.",
            }, Stand(Span.At(block.Span.End - 1), $" {Exit(result)} "));
        }
        flow = saved;
        return otherwise;
    }

    /// <summary>True while checking an <c>example</c> or <c>property</c> block (which returns 0 on success or the 1-based failing line number).</summary>
    bool showing;
    /// <summary>True in a speculative checker for code of an <c>example</c> or <c>property</c> block. It folds constants as elsewhere, but <c>float32</c> cannot occur.</summary>
    bool tried;
    /// <summary>Nesting depth of active <c>else</c> blocks attached to <c>let</c> or assignment statements.</summary>
    int otherwises;

    /// <summary>
    /// Checks examples and properties for operations that need a host, special hardware or other unavailable code, following local calls.
    /// </summary>
    void Examples(List<Syntax> items) {
        Usuals(items);
        Syntax? owner = null;
        var (properties, examples, last) = (0, 0, false);
        foreach (var s in items) {
            if (s.Kind != SyntaxKind.Example) {
                owner = s;
                (properties, examples, last) = (0, 0, false);
                (preceding, versions) = (null, null);
                continue;
            }
            if (IsUsual(s)) {
                last = true;
                continue;
            }
            var every = s.Child(SyntaxKind.Parameters) is not null;
            var kind = every ? "property" : "example";
            if (last) {
                Error("X001", s.Operator!.Value.Span, new($"`{kind}` cannot follow `workload`") {
                    Help = $"Move this `{kind}` block before the first `workload` block of the function.",
                }, Stand(s.Span, ""));
                continue;
            }
            var number = every ? ++properties : ++examples;
            var block = s.Child(SyntaxKind.Block);
            if (owner is { Kind: SyntaxKind.Tick or SyntaxKind.Begin } played && block is { } body) {
                Sentences(s, played.Kind == SyntaxKind.Tick ? "tick" : "begin", every, number, body);
                continue;
            }
            if (owner is { Kind: SyntaxKind.Script, Declared: { } called } stepped && block is { } story) {
                Sentences(s, stepped.TextOf(called), every, number, story);
                continue;
            }
            if (owner is { Kind: SyntaxKind.Constant, Declared: { } constant } declared && block is { } about) {
                Sentences(s, declared.TextOf(constant), every, number, about);
                continue;
            }
            if (owner is not { Kind: SyntaxKind.Function, Declared: { } n } fn || block is null) {
                if (owner is { } before && Lost(new Span(before.Span.Start, s.Span.Start))) continue;
                Error("X001", s.Operator!.Value.Span, new($"`{kind}` needs a preceding function, constant, `script`, `tick` or `begin`") {
                    Help = $"Move this `{kind}` block after the declaration or its other tests.",
                }, Stand(s.Span, ""));
                continue;
            }
            if (every && generics.TryGetValue(fn.TextOf(n), out var several)) {
                Everies(s, several, number, block.Value);
            } else if (!every || fn.Child(SyntaxKind.Where) is null || AnyOf(fn).Count > 0) {
                // A body that only moves and compares values of a type cannot tell one type from another, so that one type speaks for all of
                // them (Bernardy, Jansson and Claessen, "Testing Polymorphic Properties", ESOP 2010).
                leftOpen = [.. AnyOf(fn).Select(o => (o.Name, Ty.U32))];
                // Match overloaded declarations by syntax node rather than by name alone.
                Sentences(s, module.Functions.FirstOrDefault(x => x.Syntax == fn && x.Of is null)?.Name ?? fn.TextOf(n), every, number, block.Value);
                leftOpen = [];
            }
        }
    }

    // An `property(...)` call in an example selects the nearest preceding property of this declaration.
    FunctionSymbol? preceding;
    Dictionary<Choice, FunctionSymbol>? versions;

    /// <summary>Checks an <c>property</c> block for each valid non-<c>float32</c> version of a generic function (floats differ across drivers).</summary>
    void Everies(Syntax s, GenericSymbol g, int number, Syntax block) {
        var form = g.Forms[0];
        var choices = form.Choices.Where(k => g.Fit.Contains(k) && k.Kind != Kind.Float32).ToList();
        var fit = Fitting(s, g, choices, () => {
            var all = choices.Select(k => (Choice: k, By: Apart(new Diagnostics()), Version: (FunctionSymbol)null!)).ToList();
            diagnostics.AddRange(Together(s, form, all, f => f.By.Sentences(s, g.NameOf(f.Choice), true, number, block, form.Of(f.Choice)), out var held));
            return held;
        });
        versions = fit.ToDictionary(k => k, k => Sentences(s, g.NameOf(k), true, number, block, form.Of(k)));
    }

    FunctionSymbol Sentences(Syntax s, string name, bool every, int number, Syntax block, Chosen? type = null) {
        var saved = chosen;
        chosen = type;
        var suffix = (number == 1 ? "" : Pir.Function.Made + number) + (every ? FunctionSymbol.Every : FunctionSymbol.Example);
        var f = new FunctionSymbol(name + suffix, s) { Node = "it writes an example report", Chosen = type, Test = (name, number) };
        if (every) {
            Header(f);
            DrawnFor(f);
            foreach (var (p, at) in f.Parameters.Select((p, at) => (p, at)).Where(x => !x.p.Type.IsUnknown && !Edges.Makes(x.p.Type)).ToList()) {
                Error("X003", p.Span, new($"`property` cannot generate `{p.Type}` values for parameter `{p.Name}`") {
                    Note = "It draws numbers, `bool`, enums, vectors, structs, optional values of these and read-only views of them.",
                    // A reference to a struct is drawn as its members are: as parameters, set on a value made where the block is.
                    Help = p.Type.ToString() is ['&', .. var of] && !of.StartsWith('[')
                        ? $"Draw the members that the block needs as parameters, and set them on `let {p.Name} = stack({of})` in the block; or write an `example`."
                        : "Use an explicit `example` block for this case.",
                }, Stand(s.Span, ""));
                f.Parameters[at] = new Variable(p.Name, Ty.Unknown, VariableKind.Parameter, p.Span, at);
            }
            if (type is null) preceding = f;
        } else {
            module.Functions.Add(f);
        }
        f.Parameters.Add(new Variable("example.report", Ty.Ptr, VariableKind.Parameter, s.Span, f.Parameters.Count));
        Body(f, every ? "property" : "example", () => {
            showing = true;
            ticks = null;
            Code(f, block, Where.Function);
            f.Body = FilledFrom(f).Concat(f.Body).ToArray();
            if (ticks is { } count) {
                f.Body = f.Body.Prepend(new Store(Whole(count), Constant(Ty.U64, 1))).ToArray();
                ticks = null;
            }
            showing = false;
            if (!last.Dead) f.Body = f.Body.Append(new Leave(Constant(Ty.U32, 0))).ToArray();
        });
        f.Result = Ty.U32;
        if (Beyond(f, []) is { } far) {
            Error("X002", far.At, new(far.In == f ? $"This operation cannot run in an example because {far.In.Beyond!.Value.Why}"
                    : $"Example cannot run {FunctionSymbol.Said(far.In.Name)} because {far.In.Beyond!.Value.Why}") {
                Note = "Examples run in isolation.",
                Help = "Test pure simulation logic separately from host, foreign, or hardware-specific code.",
            }, Stand(block.Nodes.First(l => l.Span.Start <= far.At.Start && far.At.End <= l.Span.End).Span, ""));
        }
        chosen = saved;
        return f;
    }

    /// <summary>Finds an operation unavailable to examples and the first call on the path from <paramref name="f"/>, or the operation itself for a direct use.</summary>
    static (FunctionSymbol In, Span At)? Beyond(FunctionSymbol f, HashSet<FunctionSymbol> seen) =>
        f.Beyond is { } reason ? (f, reason.At)
            : f.Calls.Where(c => seen.Add(c.Callee)).Select(c => Beyond(c.Callee, seen) is { } far ? (far.In, c.Span) : ((FunctionSymbol, Span)?)null).FirstOrDefault(x => x is not null);

    /// <summary>Checks a non-<c>let</c> assertion or call line inside an <c>example</c> or <c>property</c> block.</summary>
    Statement? Claim(Syntax s) {
        var said = s.Nodes[^1];
        if (said.Kind == SyntaxKind.Invoke && said.Nodes[0].Text == "property" && current.Name.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal)) {
            return Asked(s, said);
        }
        if (said.Kind == SyntaxKind.Invoke && (said.Nodes[0].Text is "store" or "tick" or "begin" || Started(said) is not null || Quietly(said, null).Type == Ty.None)) {
            return CallAlone(s);
        }
        return Tested(s, said);
    }

    /// <summary>Lets a test go on where the condition <paramref name="said"/> holds, and end at the line of <paramref name="s"/> where it does not.</summary>
    Statement? Tested(Syntax s, Syntax said) {
        var holds = Adds(said) ? Arrived(said) ?? UnknownValue : Fit(said, Ty.Bool);
        Narrow(holds, true);
        // Payload enums have no single scalar representation to print in the failure report.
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

    /// <summary>
    /// Checks a <c>return</c> of a test: the condition that it gives holds, or the test fails at this line. The <c>else</c> of a check that failed may
    /// give none and fails so. A <c>workload</c> block that returns draws another case, since only its last line makes the call.
    /// </summary>
    Statement? Ended(Syntax s) {
        var holds = s.Nodes.Count == 0 ? null : Tested(s, s.Nodes[0]);
        flow.Dead = true;
        if (s.Nodes.Count == 0) {
            if (otherwises == 0 && usual is null) {
                Error("A007", s.Span, new("`return` is missing a condition") {
                    Note = "A test holds where the condition that it returns holds.",
                    Help = "Return `true` where there is nothing more to test.",
                }, StandAt(s.Span.End, " true"));
            }
            return new Leave(Line(s));
        }
        if (holds is null) return null;
        (before ??= []).Add(holds);
        return new Leave(Constant(Ty.U32, usual is null ? 0 : 1));
    }

    /// <summary>Checks an <c>property(...)</c> call inside an <c>example</c> block against the preceding <c>property</c> declaration.</summary>
    Statement? Asked(Syntax s, Syntax call) {
        var name = current.Test!.Value.Function;
        FunctionSymbol? f;
        if (versions is { } several) {
            static (Ty[], Ty) Head(FunctionSymbol f) => ([.. f.Parameters.SkipLast(1).Select(p => p.Type)], f.Result);
            if (several.Count == 0 || !Counted(call, "property", several.First().Value.Parameters.Count - 1)
                || Found(call, "property", (generics[name].Type, generics[name].Span), several.ToDictionary(e => e.Key, e => Head(e.Value)), null) is not { } kind) {
                return null;
            }
            f = several[kind];
        } else if ((f = preceding) is null) {
            Error("X001", call.Span, new("No `property` block precedes this `example`") {
                Help = "Add a `property` block before this `example`, or remove the `property(...)` call.",
            }, Stand(s.Span, ""));
            return null;
        }
        var types = f.Parameters.SkipLast(1).Select(p => p.Type).ToList();
        if (!Counted(call, "property", types.Count, types, names: f.Parameters.SkipLast(1).Select(p => p.Name).ToArray()) || !ByName(call, "property", f.Parameters.SkipLast(1).Select(p => p.Name).ToArray())
            || Arguments(call, types) is not { } args) {
            return null;
        }
        current.Calls.Add((f, call.Span));
        var gives = Told(new Invoke(new Callee.Local(f), args.Append(new Read(Whole(current.Parameters[^1]))).ToArray()), call);
        return new Branch(new Comparison(Cmp.Eq, gives, Constant(Ty.U32, 0)), Seq<Statement>.Empty, new Statement[] { new Leave(Line(s)) });
    }

    MemoryWrite Report(int offset, Expr value) => new(value.Type, Past(new Read(Whole(current.Parameters[^1])), offset), value);

    /// <summary>Returns the 1-based line number of <paramref name="s"/> relative to its example block so moving it leaves the generated code unchanged.</summary>
    Expr Line(Syntax s) => Constant(Ty.U32, source.Position(s.Span.Start).Line - source.Position(current.Syntax.Span.Start).Line + 1);

    Statement? Statement(Syntax s, Ty result, List<Variable> mine) {
        if (showing && usual is { } last && s.Span == last.Call && s.Kind is SyntaxKind.Call or SyntaxKind.Value or SyntaxKind.Let) {
            return UsualCall(s);
        }
        if (showing && s.Kind == SyntaxKind.Return) return Ended(s);
        if (showing && s.Kind is SyntaxKind.Call or SyntaxKind.Value && s.Child(SyntaxKind.Block) is null) return Claim(s);
        entire = (s.Kind is SyntaxKind.Let or SyntaxKind.Var or SyntaxKind.Assign ? Right(s) : s.Kind is SyntaxKind.Return or SyntaxKind.Value ? s.Nodes.Select(n => (Syntax?)n).LastOrDefault() : null) is { } written
            ? Ungroup(written).Span : null;
        if (Hands(s, result)) return Give(s, result);
        switch (s.Kind) {
            case SyntaxKind.Let or SyntaxKind.Var or SyntaxKind.Assign: {
                var asked = Asking(s, result, mine);
                // A state that a test makes begins as the module says: its start values hold it, and `begin` ends with it proved.
                if (module.StateFacts.Count > 0 && s.Kind == SyntaxKind.Let && Right(s) is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name, Text: "stack" }, ..] } && s.Token(TokenKind.Name, 1) is { } made
                    && Find(s.TextOf(made)) is { } own && module.IsState(own.Type)) {
                    StateKnown(own);
                }
                return asked;
            }
            case SyntaxKind.If: return If(s, result);
            case SyntaxKind.For: return For(s, result);
            case SyntaxKind.While: return While(s, result);
            case SyntaxKind.Until: return Until(s, result);
            case SyntaxKind.Return when scripting is { } script && (s.Nodes.Count == 0) == (script.Result == Ty.None):
                var answer = s.Nodes.Count == 0 ? null : (Give(s, result) as Leave)?.Value;
                flow.Dead = true;
                if (s.Nodes.Count > 0 && (answer is null || script.Type!.Find(ScriptSymbol.Answer) < 0)) return null;
                (before ??= []).Add(Set(script, Rested(script, answer)));
                return new Leave(null);
            case SyntaxKind.Return: {
                var given = Give(s, result);
                if (scripting is null && where is Where.Tick or Where.Migrate or Where.Function && (where != Where.Function || StateOf(current) is not null)) StateKept(s.Span, "at this `return`", where == Where.Function ? StateOf(current) : null);
                return given;
            }
            case SyntaxKind.Value when valuing is { } v && v.Ends.Contains(s.Span): return ArmValue(v, s);
            case SyntaxKind.Value: return where == Where.Shader && result != Ty.None ? Give(s, result) : Last(s, result);
            case SyntaxKind.Discard:
                if (current != drawn?.Fragment) {
                    Error("E013", s.Span, new("Cannot use `discard` outside a `fragment` block") {
                        Help = "Remove `discard`, or move it into a pass's `fragment` stage.",
                    }, Stand(s.Span, ""));
                    return null;
                }
                flow.Dead = true;
                return new Leave(null) { Discards = true };
            case SyntaxKind.Break or SyntaxKind.Continue:
                if (loops == 0) {
                    Error("A005", s.Span, new($"`{s.Text}` requires an enclosing loop") {
                        Help = $"Remove `{s.Text}`, or place it inside a `for` or `while` loop.",
                    }, Stand(s.Span, ""));
                    return null;
                }
                turn = Flow.Either(turn, flow.Gains);
                Stands();
                flow.Dead = true;
                return s.Kind == SyntaxKind.Break ? new Break() : new Continue();
            case SyntaxKind.Call: return CallStatement(s, result);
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
                Error("T004", group.Span, count < 2 ? new($"Cannot destructure `{value.Type}`") {
                        Note = "Use a vector or a struct with at least two members and no arrays.",
                        Help = "Use a single binding for this value.",
                    }
                    : new($"`{value.Type}` has {count} values, but {names.Count} names were given") {
                        Help = "Match the count, or use `_` to ignore a value.",
                    },
                    count > names.Count ? StandAt(group.Span.End - 1, string.Concat(Enumerable.Repeat(", _", count - names.Count))) : Stand(group.Span, names[0].Text));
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
        if (typed is { } crowd && IsPopulation(crowd) && s.Token(TokenKind.Name, 1) is { } dwells) {
            return LocalPopulation(s, crowd, dwells, mine);
        }
        var type = typed is { } t ? Type(t) : null;
        Syntax? valueNode = s.Nodes.Where(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Block).Select(x => (Syntax?)x).LastOrDefault();
        if (type is Ty.Table) {
            var table = typed!.Value;
            var message = new Message("Cannot bind a table as a local variable") {
                Note = "A table is a module constant.",
                Help = "Use `const` at module level for a table or `let` with `stack` for a local buffer.",
            };
            if (valueNode is { Kind: SyntaxKind.Invoke } call && call.Nodes[0].Text == "stack" && ArgumentsOf(call) is [{ Value.Kind: SyntaxKind.ArrayType } arg]
                && s.Token(TokenKind.Name, 1) is { } local && s.Child(SyntaxKind.Bindings) is null) {
                var head = new Span(s.Span.Start, table.Span.End);
                var trust = table.Text == arg.Value.Text && !source.Slice(head).Contains("//") ? Trust.Fix : Trust.Suggestion;
                message = message with {
                    Untried = ("`stack` returns a writable view.", "Use `let` and omit the type before `=`. See `puckc explain T011.stack`.",
                        [new Edit(head, $"let {s.TextOf(local)}", trust)]),
                };
            }
            Error("T011", table.Span, message, Stand(table.Span, "u32"));
            type = Ty.Unknown;
        } else if (type is { InPlace: true }) {
            Error("T011", typed!.Value.Span, new($"`{type}` cannot be bound by value") {
                Note = "An array must stay in place.",
                Help = "Access the members or elements directly.",
            }, Stand(typed!.Value.Span, "u32"));
            type = Ty.Unknown;
        }
        Expr? value = null;
        // An untyped `let` with `else` whose arithmetic expression may overflow its type must declare the guarded type;
        // without `else` it would become a deferred binding, so adding `else` must not silently change its semantics.
        if (type is null && s.Kind == SyntaxKind.Let && failing is not null && valueNode is { } guarded && s.Token(TokenKind.Name, 1) is { } guard
            && s.Child(SyntaxKind.Bindings) is null && Ring(guarded) is { } held && !held.Bounds.Within(Range.Of(held.Type.Pir!))) {
            Error("R001", guarded.Span, new($"An untyped `let` with `else` whose value may overflow `{held.Type}` must declare its type") {
                Note = $"Without `else`, this `let` is a deferred binding; with `else`, the `else` branch runs if the value overflows `{held.Type}`.",
                Help = $"Declare the guarded type: `let {s.TextOf(guard)}: {held.Type} = {Text(guarded.Span)} else {{ ... }}`.",
            }, StandAt(guard.End, $": {held.Type}"));
            var refused = new Variable(s.TextOf(guard), Ty.Unknown, VariableKind.Local, guard.Span);
            Introduce(refused);
            mine.Add(refused);
            return null;
        }
        if (type is null && s.Kind == SyntaxKind.Let && failing is null && valueNode is { } ring && s.Token(TokenKind.Assign) is not null && s.Child(SyntaxKind.Bindings) is null
            && s.Token(TokenKind.Name, 1) is { } called0 && Stands(ring) is { } stood) {
            // An untyped `let` whose arithmetic expression may overflow its type becomes a deferred binding.
            var standing = new Variable(s.TextOf(called0), stood.Type, VariableKind.Local, called0.Span);
            if (standing.Name != "_") {
                Introduce(standing);
                mine.Add(standing);
                stands[standing] = Worked(stood);
            }
            return null;
        }
        if (valueNode is { } v && s.Token(TokenKind.Assign) is not null) {
            alone = v.Span;
            var around = nameless;
            nameless = type is null && s.Token(TokenKind.Name, 1) is { } called && s.Child(SyntaxKind.Bindings) is null && IsBare(v) ? (called.Span, v) : null;
            unpacked = s.Child(SyntaxKind.Bindings) is null ? null : s;
            value = type is null ? Settling(v) : Fit(v, type);
            (nameless, unpacked) = (around, null);
        }
        if (value is ShownStruct { Place: var struct_ }) {
            return NameShown(s, valueNode!.Value, null, struct_, mine);
        }
        // As in a loop, a member with arrays is read where it lies, and one without is a value.
        if (value is MemoryRead { Of: not null, Type: Ty.Record { InPlace: true } } member) {
            value = OneOf(member, false, valueNode!.Value.Span);
        }
        if (value is { Type: { InPlace: true } whole }) {
            Error("T011", valueNode!.Value.Span, new($"`{whole}` cannot be copied by value") {
                Note = "An array must stay in place.",
                Help = whole is Ty.Record && s.Kind == SyntaxKind.Let ? $"Write `&{valueNode!.Value.Text}` for a name to reach it by where it lies." : "Access the members or elements directly.",
            }, Stand(valueNode!.Value.Span, "0"));
            value = UnknownValue;
        } else if (value is { Type: { IsPlace: true } place } && s.Kind == SyntaxKind.Var && !(type is Ty.View { IsPlace: false })) {
            Error("T026", valueNode!.Value.Span, new($"Reference binding of type `{place}` cannot be declared with `var`") {
                Help = "Use `let` so it keeps referring to the same storage location.",
            }, Replace(new Span(s.Span.Start, s.Span.Start + 3), "let"));
            value = UnknownValue;
        }
        if (value is Sampled { Place: { } shownPlace } named) {
            return NameShown(s, valueNode!.Value, named, shownPlace, mine);
        }
        if (value is { Type: var none } && none == Ty.None) {
            Error("T022", valueNode!.Value.Span, new("Expression does not return a value") {
                Help = "Call it as a standalone statement instead of binding its result.",
            }, Stand(valueNode!.Value.Span, "0"));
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
            Error("A008", n.Span, new($"Binding `{s.TextOf(n)}` requires a type or initial value") {
                Help = "Add `: <type>` or `= <value>`.",
            }, StandAt(n.End, " = 0"));
            LoseLine(Span.At(n.End + 1));
        }
        var variable = new Variable(s.TextOf(n), type ?? value?.Type ?? Ty.Unknown, VariableKind.Local, n.Span) { Mutable = s.Kind == SyntaxKind.Var };
        if (typed is { } spelled) {
            declaredTypes[variable] = spelled.Span.End;
        }
        // `let _ = f()` evaluates f for effects and discards its result.
        if (variable.Name != "_") {
            Introduce(variable);
            mine.Add(variable);
        }
        if (value is null) {
            return variable.Type.IsUnknown ? null : new Declare(variable);
        }
        flow.Assign(variable);
        if (type is null && !quietly && value.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && WidthOf(valueNode!.Value) is { } own) ownWidths[variable] = own;
        return value.Type.IsUnknown || variable.Type.IsUnknown ? null : Written(Whole(variable), value);
    }

    /// <summary>Binds a shown struct or enum to its sampled location for a shader <c>let</c> or <c>if let</c>.</summary>
    Statement? NameShown(Syntax s, Syntax value, Sampled? name, ShownPlace place, List<Variable> mine) {
        var n = s.Token(TokenKind.Name, 1);
        if (s.Kind == SyntaxKind.Var || n is null) {
            Error("E007", value.Span, name is null ? new("A `shown` struct must be bound with `let`") {
                    Help = "Bind it with `let` and read its members from that binding.",
                }
                : new("A `shown` enum must be bound with `let`") {
                    Help = "Bind it with `let` and inspect it with `match`.",
                }, s.Kind == SyntaxKind.Var ? Replace(new Span(s.Span.Start, s.Span.Start + 3), "let") : Stand(value.Span, "0"));
        }
        if (n is not { } known) {
            return null;
        }
        var steps = new List<Statement>();
        place = Steady(place, ahead ?? steps);
        if (place.Home is not null) {
            asked = true;
            if (failing is null || ahead is null) {
                Error("T048", value.Span, new($"`{value.Text}` may be gone") {
                    Help = "Use `if let`, or add an `else` branch that exits.",
                }, StandAt(value.Span.End, $" else {{ return {Zero(Returns)} }}"));
                return null;
            }
            place = Met(place, value.Span);
        }
        if (place.Type is Ty.Enum { Optional: true } perhaps) {
            asked = true;
            if (failing is null) {
                Error("T032", value.Span, new("Optional `shown` value can be `none`") {
                    Help = "Use `if let`, or add an `else` branch that exits.",
                }, StandAt(value.Span.End, $" else {{ return {Zero(Returns)} }}"));
                return null;
            }
            Fail(Present(name! with { Indices = place.Indices }));
            place = Inside(place, perhaps.Some);
        }
        mine.Add(NameFor(s.TextOf(known), known.Span, place));
        // Prepend prerequisite stores into a single sequence.
        return steps.Count == 0 ? null : steps is [.. var before, Store last] && before.Count > 0 ? last with { Value = new Sequence(before.ToArray(), last.Value) } : steps[0];
    }

    /// <summary>Updates the flow range and difference constraints of <paramref name="p"/> to equal <paramref name="value"/>.</summary>
    /// <param name="was">The name of the value that the place held, where that is another name than the place's own: a place in memory gets a new one at each write.</param>
    void Become(Place p, Expr value, Term? was = null) {
        // What is known of sums with the old value goes on with the new one, where that is the old one plus other names: `vault = vault - pay`.
        var moved = p.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && TermOf(new Read(p)) is { } now && (was ?? now) is var old && Stepped(value, old, was is null) is var (rest, plus)
            ? flow.Shifted(old, now, rest, plus) : null;
        Settle(p, value);
        if (IsWhole(p) && p.Root is { Mutable: false, Kind: VariableKind.Local }) {
            if (value.Type == Ty.Bool) flow.Tells(p.Root, value, Range.Exactly(1), Range.Exactly(0));
            else if (value.Type.Scalar is { IsInt: true, IsVector: false } && Unled(value) is Choose { Condition: var asked, A: var yes, B: var no }) flow.Tells(p.Root, asked, yes.Range, no.Range);
        }
        foreach (var (sum, most) in moved ?? []) {
            flow.Know(sum, most);
            if (sum.Names.Count == 2 && sum.Names.FirstOrDefault(n => n.Value == 1).Key is { Root: not null } more && sum.Names.FirstOrDefault(n => n.Value == -1).Key is { Root: not null } less) flow.Learn(more, -most, less);
        }
    }

    /// <summary>A value that is exactly <paramref name="old"/> plus other names and a number, as those names and the number; null for any other value.</summary>
    /// <param name="alone">Whether the old value and the new go by one name, where a number alone is added by <see cref="Flow.Move"/> already.</param>
    static ((Term Of, BigInteger Times)[] Others, BigInteger Plus)? Stepped(Expr value, Term old, bool alone) {
        if (Terms(value) is not var (names, plus)) return null;
        var sum = Sum.Of(names);
        if (!sum.Names.TryGetValue(old, out var once) || !once.IsOne) return null;
        var rest = sum.Names.Where(n => n.Key != old).Select(n => (n.Key, n.Value)).ToArray();
        return rest.Length > 2 || alone && rest.Length == 0 || rest.Any(r => r.Key.Root is null || r.Key.Root == old.Root) ? null : (rest, plus);
    }

    void Settle(Place p, Expr value) {
        if (IsWhole(p) && p.Root is { Mutable: false, Kind: VariableKind.Local } && value.Type.Scalar is { IsInt: true, IsVector: false }) {
            derived[p.Root] = value;
        }
        if (Linear(value) is var (itself, by) && itself.Root == p.Root && TermOf(new Read(p)) == itself) {
            flow.Move(p, itself, by, value.Range);
            return;
        }
        if (Escapes.Within(value, e => e is Read { Place: var old } && old.Root == p.Root && old.Leaf < p.Leaf + p.Count && p.Leaf < old.Leaf + old.Count)) {
            Rewritten(p, value);
            return;
        }
        flow.Become(p, value.Range);
        Learn(new Read(p), 0, value);
        Learn(value, 0, new Read(p));
        // Beside the names in a `min`, `max` or `clamp` it can stand surely, though no side of it says so alone.
        if (p.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && Unled(value) is Limit or Operate { Op: Arith.Min or Arith.Max }) {
            foreach (var beside in NamesIn(value).DistinctBy(e => Linear(e)).ToList()) {
                if (Proves(beside, 0, value)) Learn(beside, 0, new Read(p));
                if (Proves(value, 0, beside)) Learn(new Read(p), 0, beside);
            }
        }
        // A fixed-point number that is exactly what it was made from stands beside it in steps, lane by lane.
        if (p.Type is Ty.Plain { Type: { IsFixed: true } own }) {
            for (var lane = own.IsVector ? 0 : -1; lane < (own.IsVector ? own.Lanes : 0); lane++) {
                if (LaneOf(value, lane) is { } from && LaneOf(new Read(p), lane) is { } to && InSteps(to, from, true) is var (x, y)) Compare(Cmp.Eq, x, y);
            }
        }
    }

    static IEnumerable<Expr> NamesIn(Expr e) => Linear(e) is var (name, _) ? name.Root is null ? [] : [e] : Escapes.Children(e).SelectMany(NamesIn);

    /// <summary>
    /// A name takes a value that is made from the name itself, as in <c>n = sat(n + m)</c>. In the value it means what it was before: only what the value says of
    /// other names is learned, and what was known of the name stays where the value cannot have crossed it.
    /// </summary>
    void Rewritten(Place p, Expr value) {
        var name = new Read(p);
        bool Same(Expr e) => Escapes.Within(e, x => x is Read { Place: var old } && old.Root == p.Root && old.Leaf < p.Leaf + p.Count && p.Leaf < old.Leaf + old.Count);
        var (over, under) = (Over(value).ToList(), Under(value).ToList());
        if (Middle(value) is var (low, high, less)) {
            over.Add((high, less));
            under.Add((low, 0));
        }
        var self = TermOf(name);
        var grows = self is not null && under.Any(u => Linear(u.At) is var (x, by) && x == self && by + u.More >= 0);
        var shrinks = self is not null && over.Any(o => Linear(o.At) is var (x, by) && x == self && by - o.Less <= 0);
        flow.Become(p, value.Range, self, grows, shrinks);
        foreach (var (at, by) in over.Where(o => !Same(o.At))) Learn(name, by, at);
        foreach (var (at, by) in under.Where(u => !Same(u.At))) Learn(at, by, name);
    }

    Store Written(Place p, Expr value) {
        if (value.Type is Ty.Ref or Ty.View { One: true }) refers[p.Root] = value;
        if (p.Type.Pir is { IsFloat: false }) {
            Become(p, value);
        } else if (p.Type is Ty.View { Count: null } && p.Count == 2) {
            var (length, whole) = (new Place(p.Root, p.Leaf + 1, 1, -1, Ty.U64), value);
            while (whole is Sequence q) {
                whole = q.Then;
            }
            // Calls and memory reads give no length guarantee beyond the view type limit.
            var given = whole is Build { Parts: { Count: 2 } parts } ? parts[1] : whole is Read r ? ReadPlace(r.Place with { Leaf = r.Place.Leaf + 1, Count = 1, Type = Ty.U64 }) : LengthOf(whole);
            if (given is null) {
                flow.Become(length, ((Ty.View)p.Type).Lengths);
            } else {
                Become(length, given);
            }
        } else {
            for (var leaf = p.Leaf; leaf < p.Leaf + p.Count; leaf++) {
                flow.Forget(p with { Leaf = leaf, Count = 1 });
            }
            Filled(p, Unled(value));
        }
        return new Store(p, value);

        // A struct written whole tells the range of each member, and no more: what a member is made from may be overwritten by the same assignment.
        void Filled(Place to, Expr made) {
            if (to.Type is not Ty.Record r || made is not Build { Parts: var parts } || parts.Count != r.Members.Count) {
                return;
            }
            for (var i = 0; i < parts.Count; i++) {
                var member = Member(to, r, i);
                if (member.Type.Pir is { IsFloat: false }) {
                    flow.Become(member, parts[i].Range);
                } else {
                    Filled(member, Unled(parts[i]));
                }
            }
        }
    }

    // The state name being assigned or borrowed for writing.
    Span? writing;

    /// <summary>Gets the compound assignment whose value is currently checked; edits to that value expand to the full form (see <see cref="Lengthened"/>).</summary>
    Syntax? compound;
    /// <summary>True while checking the right-hand side of a compound assignment rather than its target.</summary>
    bool summing;
    /// <summary>Stores the evaluated target of a compound assignment so its value reads it without repeating calls.</summary>
    (Syntax Of, MemoryRead As)? reached;

    Statement? Assign(Syntax s) {
        var outer = (compound, reached, summing);
        (compound, summing) = (s.Compound is null ? null : s, false);
        if (s.Nodes is [{ Kind: SyntaxKind.Select } part, ..] && part.Token(TokenKind.Name) is { } written && part.TextOf(written) is "slot" or "generation" && Quiet().BindPlace(part.Nodes[0], null).Type is Ty.Record { Names: var (field, _) }) {
            Error("N011", part.Span, new($"`{part.Nodes[0].Text}` is the name of a member of `{field}`, and only `add` gives one") { Help = "Assign a name that `add` or a loop gave, or `none`." }, Stand(s.Span, ""));
            return null;
        }
        if (s.Nodes is [{ Kind: SyntaxKind.Select, Nodes: [var script] } given, ..] && given.Token(TokenKind.Name) is { } member && given.TextOf(member) == ScriptSymbol.Answer && Quiet().BindPlace(script, null).Type is var its && ScriptSymbol.Is(its)) {
            NotWritten(script.Text, given);
            return null;
        }
        var made = Assigned(s);
        if (s.Nodes.Count > 0) Turned(s.Nodes[0], Uses.Writes);
        if (standing is not null && made is not null) carried.Add(s.Span.Start);
        (compound, reached, summing) = outer;
        return made;
    }

    /// <summary>Evaluates the target of a compound assignment once when it contains a call, before reading its old value.</summary>
    MemoryRead Reached(MemoryRead place, Syntax left) {
        if (compound is null || !left.Holds(SyntaxKind.Invoke)) {
            return place;
        }
        var (store, at) = Keep(place.At);
        (ahead ?? (before ??= [])).Add(store);
        place = place with { At = at };
        reached = (left, place);
        return place;
    }

    /// <summary>
    /// Rewrites edits targeting synthetic <c>x + e</c> expressions into full assignment form.
    /// </summary>
    /// <remarks>Downgrades trust from <see cref="Trust.Fix"/> to <see cref="Trust.Suggestion"/> when the target contains a call, since duplicating it would repeat side effects.</remarks>
    Edit[] Lengthened(Syntax s, Edit[] fix) {
        var (place, value, sum) = (s.Nodes[0], s.Nodes[1], s.Sum!.Value);
        var right = sum.Nodes[^1];
        if (fix.All(e => e.Span.Start >= right.Span.Start || e.Span.Start == s.Span.Start && e.Text.Length == 0)) {
            return fix;
        }
        if (fix is not [var only]) {
            return [];
        }
        var tail = $" {sum.TextOf(sum.Operator!.Value)} {(right.Kind is SyntaxKind.Binary or SyntaxKind.Conditional ? $"({right.Text})" : right.Text)}";
        // The call around the sum stays, unless the edit is of the call.
        string Cut(string text) => value.Text.Replace(sum.Text, text, StringComparison.Ordinal);
        var now = only.Span == value.Span ? only.Text.Replace(sum.Text, place.Text + tail, StringComparison.Ordinal)
            : only.Span == sum.Span ? Cut(only.Text.Replace(sum.Text, place.Text + tail, StringComparison.Ordinal))
            : only.Span.Start >= place.Span.Start && only.Span.End <= place.Span.End ? Cut(place.Text[..(only.Span.Start - place.Span.Start)] + only.Text + place.Text[(only.Span.End - place.Span.Start)..] + tail) : null;
        return now is null ? [] : [new(value.Span, $"{place.Text} = {now}", place.Holds(SyntaxKind.Invoke) && only.Trust == Trust.Fix ? Trust.Suggestion : only.Trust)];
    }

    /// <summary>What <paramref name="wrap"/> makes of the text at <paramref name="all"/>. Of the <c>a += 3</c> that is checked it makes a statement, such as <c>a = wrap(a + 3)</c>.</summary>
    string InFull(Span all, Func<string, string> wrap) => summing && compound is { Compound: { } value } sum && value.Span == all && Lengthened(sum, [Stand(all, wrap(Text(all)))]) is [var whole]
        ? whole.Text : wrap(Text(all));

    Statement? Assigned(Syntax s) {
        if (s.Nodes.Count < 2) {
            return null;
        }
        var (left, right) = (s.Nodes[0], s.Nodes[1]);
        alone = right.Span;
        if (StartsOver(s)) {
            return Restarted(s);
        }
        if (Follows(s)) {
            return null;
        }
        if (where is Where.Tick or Where.Migrate && RootOf(left) is { Kind: SyntaxKind.Name } root
            && Find(root.Text) is { Kind: VariableKind.State, Type.InPlace: true }) {
            writing = root.Span;
            var targetState = Storing(s.Span, () => Unwrapped(() => BindPlace(left, null)));
            writing = null;
            Turned(left, Uses.Writes);
            return targetState is MemoryRead field ? Remember(Reached(field, left), left, right) : null;
        }
        if (left.Kind != SyntaxKind.Name && Storing(s.Span, () => PlaceOf(left)) is { } memory) {
            Turned(left, Uses.Writes);
            return Remember(Reached(memory, left), left, right);
        }
        if (left.Kind != SyntaxKind.Name && InMemory(left) && Unsaid(left)) {
            Bind(right, Ty.Unknown);
            return null;  // Error already reported on the target place.
        }
        if (left.Kind == SyntaxKind.Name && locals.TryGetValue(left.Text, out var buffer) && buffer.Type is Ty.View { Count: not null } or Ty.Ref) {
            var destination = BindPlace(left, null);
            return destination is MemoryRead place ? Remember(Reached(place, left), left, right) : Copied(destination, left, right);
        }
        var target = Target(left, s);
        if (scripting is not null && target is { Root: { Kind: VariableKind.State } named } && StateNames(named)) {
            Error("R021", left.Span, new($"A script cannot write `{named.Name}`, of which the state says `{module.StateFacts.First(f => f.Names.Any(n => module.Fields[n.Of].Variable == named)).Said}`") {
                Note = "A script goes on over many ticks, and what the state says has to hold in each.",
                Help = "Write it in a function that takes `&State`, and call that from the script.",
            }, Stand(s.Span, ""));
            return null;
        }
        var said = diagnostics.All.Count;
        var value = target is null ? Bind(right, Ty.Unknown) : Fit(right, target.Value.Type);
        if (target is not { } p) {
            return null;
        }
        Paced(p, left.Text, said);
        if (where == Where.Migrate && p.Root.Kind == VariableKind.State) {
            if (flow.Assigned(p.Root) || loops > 0 || p.Type != p.Root.Type) {
                Error("A002", s.Nodes[0].Span, new(flow.Assigned(p.Root) ? $"`migrate` assigns state field `{p.Root.Name}` more than once"
                        : loops > 0 ? $"`migrate` cannot assign state field `{p.Root.Name}` inside a loop"
                        : $"`migrate` must assign state field `{p.Root.Name}` whole, not in part") {
                    Note = "In `migrate`, each non-array state field must be assigned whole, outside loops, and at most once.",
                    Help = "Compute the final value in a local variable and assign the state field once.",
                }, Stand(s.Span, ""));
                return null;
            }
        }
        if (p.Type == p.Root.Type) {
            flow.Assign(p.Root);
        } else if (p.Root.Kind == VariableKind.Local && !flow.Assigned(p.Root)) {
            Error("A001", left.Span, new($"Cannot assign member of uninitialized variable `{p.Root.Name}`") {
                Places = p.Root.Span.Length > 0 ? [(p.Root.Span, "declared here")] : [],
                Help = $"Initialize `{p.Root.Name}` before assigning a member.",
            }, StandAt(p.Root.Span.End + DeclaredTypeLength(p.Root), $" = {Zero(p.Root.Type)}"));
            return null;
        }
        return value.Type.IsUnknown || !Keeps(left, right, value) ? null : Written(p, value);
    }

    /// <summary>Checks an assignment to memory through a view, reference, or pointer-backed struct.</summary>
    Statement? Remember(MemoryRead place, Syntax left, Syntax right) {
        if (place.Only) {
            var one = ReadBy(left);
            Error("N011", left.Span, new(one is null ? $"Cannot assign to `{left.Text}` through a read-only view" : $"Cannot assign to `{left.Text}`, which is only read here") {
                Help = one is null ? "Use a writable view (`&[T]`) if you intend to modify this value." : Find(RootOf(left).Text) is { } reader && CopyOf(reader, "") is var (_, there, _, _) ? $"{there}."
                    : $"Give the parameter `{RootOf(left).Text}` the type `{one}`.",
            }, Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (ScriptSymbol.Is(place.Type)) {
            NotWritten(left.Text, left);
            return null;
        }
        if (!place.Viewed) Node(left.Span, "it writes memory");
        if (Lies(place)) {
            if (Afresh(place, left, right) is (true, var made)) return Stirring(made, place);
            var (within, moved) = (place.Of is null ? null : sought, Moves);
            var copied = Copied(place, left, right);
            if (within is not var (_, _, crowd, _) || copied is null || !Changed(crowd, moved)) return Stirring(copied, place);
            Error("E014", right.Span, new($"`{left.Text}` may be gone when this is copied into it: finding what to copy may remove members") {
                Help = "Find it first, with a `let`, and copy it then.",
            }, Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        var (member, since) = (place.Of is null ? null : sought, Moves);
        // The address of `v[i]` is taken before the right side is worked out. If that changes `i`, the same words mean another place afterwards.
        var (spot, outer) = (SpotOf(place.At), flow.Changed);
        HashSet<(Variable Root, int? Leaf)> changed = [];
        flow.Changed = changed;
        var value = Fit(right, place.Type);
        flow.Changed = outer;
        outer?.UnionWith(changed);
        if (spot is { } old && changed.Any(c => c.Root == old.Root || old.By.Any(b => b.Of.Root == c.Root))) spot = null;
        if (value.Type.IsUnknown || !Keeps(left, right, value)) {
            return null;
        }
        if (member is var (asked, population, of, id) && Changed(of, since)) {
            // Working out the value may have removed the member, or given its place to another.
            var (store, kept) = Keep(value);
            ahead!.Add(store);
            value = kept;
            Fail(Lives(asked, population, of, id));
        }
        var was = spot is { } before && Counts(place.Type) ? flow.Held(before, place.Type) : null;
        flow.Wrote(spot, place.Type);
        var held = spot is { } at && Counts(place.Type) && !GivesState(right) ? flow.In(at, place.Type) : null;
        if (held is not null) {
            Become(Whole(held), value, was is null ? null : new Term(was, 0));
        } else if (spot is { } view && place.Type is Ty.View { Count: null } && !GivesState(right) && LengthOf(value) is { } length) {
            Become(Whole(flow.In(view with { Past = view.Past + 8 }, Ty.U64)), length);
        }
        var write = new MemoryWrite(place.Type, place.At, value) { Holds = held };
        said[write] = right.Span;
        return Stirring(write, place);
    }

    /// <summary>Resolves the writable variable or member target of an assignment (state field in begin, tick or migrate, or <c>var</c>).</summary>
    Place? Target(Syntax s, Syntax statement) {
        var chain = new List<Token>();
        var root = s;
        while (root.Kind == SyntaxKind.Select && root.Nodes.Count > 0 && root.Token(TokenKind.Name) is { } member) {
            chain.Insert(0, member);
            root = root.Nodes[0];
        }
        if (root.Kind != SyntaxKind.Name) {
            if (!Unsaid(s)) {  // Skip if the base type came from a module that failed to check.
                Error("N011", s.Span, new("Assignment target must be a state field, `var`, or memory location") {
                    Help = root is { Kind: SyntaxKind.Element, Nodes: [var of, var lane] } && Quietly(of, null).Type.Pir is { IsVector: true }
                        ? $"Assign a lane by its name, such as `{of.Text}.{(int.TryParse(lane.Text, out var nth) && nth is >= 0 and < 4 ? "xyzw"[nth] : 'x')}`." : "Assign to a `var`, a state field in `begin`, `tick`, or `migrate`, or writable memory.",
                }, Stand(statement.Span, ""));
            }
            return null;
        }
        var name = root.Text;
        if (Find(name) is not { } v) {
            if (declared.TryGetValue(name, out var other) || name == "old") {
                Error("N011", root.Span, new($"Cannot assign to `{name}`") {
                    Note = $"`{name}` is {other.What ?? "the previous state"}, which is read-only.",
                    Places = other.Span.Length > 0 ? [(other.Span, "declared here")] : [],
                }, Stand(statement.Span, ""));
                return null;
            }
            var near = Nearest.To(name, locals.Values.Where(x => x.Mutable).Select(x => x.Name).Concat(where is Where.Tick or Where.Migrate ? module.Fields.Select(f => f.Variable.Name) : []));
            Error("N001", root.Span, new($"Cannot find `{name}` in this scope") {
                Name = name,
                Help = StateNamed(name) ? "The fields of the state go by their own names here. Leave out `state.`." : near is null ? "Check the target name and declare it before assigning." : $"Did you mean `{near}`?",
            }, StateNamed(name) && chain.Count > 0 && module.Fields.Any(f => f.Variable.Name == s.TextOf(chain[0])) ? Replace(new Span(root.Span.Start, chain[0].Start), "") : near is null ? StandAt(statement.Span.Start, "var ") : Stand(root.Span, near));
            return null;
        }
        Local(v, root.Span);
        if (v.Type.IsUnknown) {
            return null;  // Error already reported at the declaration.
        }
        if (ScriptSymbol.Is(v.Type)) {
            NotWritten(root.Text, statement);
            return null;
        }
        if (v.Kind == VariableKind.State ? where is not (Where.Tick or Where.Migrate) : !v.Mutable) {
            Edit fix;
            // The state of another module, whatever its name is here: no `var` makes it writable.
            var owned = v.Type as Ty.Owner;
            if (owned is null && !taken.Contains(v) && NotTheCopy(v, Text(new Span(root.Span.End, s.Span.End))) is var (copy, edits)) {
                Error("N011", root.Span, copy, edits.Length > 0 ? edits : [Stand(statement.Span, "")]);
                return null;
            }
            if (owned is null && v.Kind == VariableKind.Local && Text(new Span(Math.Max(0, v.Span.Start - 4), v.Span.Start)) == "let ") {
                fix = Stand(new Span(v.Span.Start - 4, v.Span.Start - 1), "var");
            } else if (v.Kind == VariableKind.State && OwnParameter() is { } own) {
                fix = Replace(root.Span, $"{own}.{name}");
            } else {
                fix = Stand(statement.Span, "");
            }
            Error("N011", root.Span, new(v.Kind switch {
                VariableKind.State => $"Cannot assign to state field `{name}` here",
                VariableKind.Local or VariableKind.Parameter when owned is not null => $"Cannot assign to the state of `{owned.Module}` here",
                VariableKind.Local when taken.Contains(v) => $"Cannot assign to `match` payload binding `{name}`",
                VariableKind.Local => $"Cannot reassign immutable `let` binding `{name}`",
                VariableKind.Input when owned is not null => $"Cannot assign to owner input `{name}`",
                VariableKind.Input => $"Cannot assign to input `{name}`",
                VariableKind.Number => $"Cannot assign to module number input `{name}`",
                VariableKind.Parameter or VariableKind.Old or VariableKind.Place => $"Cannot assign to `{name}`",
            }) {
                Note = owned is not null ? $"Only `{owned.Module}` can modify its own state." : v.Kind switch {
                    VariableKind.State => "State fields can only be assigned in `begin`, `tick` or `migrate`.",
                    VariableKind.Local when taken.Contains(v) => "A payload binding cannot be reassigned, even when it refers to a struct in storage.",
                    VariableKind.Number => "Module number inputs are fixed by the world.",
                    VariableKind.Input => "Inputs are read-only.",
                    VariableKind.Local or VariableKind.Parameter or VariableKind.Old or VariableKind.Place => null,
                },
                Places = v.Span.Length > 0 ? [(v.Span, "declared here")] : [],
                Help = owned is not null ? $"Call a function that `{owned.Module}` exports to update it, such as `{name}.<function>(...)`." : v.Kind switch {
                    VariableKind.Local when !taken.Contains(v) => "Use a separate `var` for a mutable copy of a value.",
                    VariableKind.Local => "Update the enclosing enum if it is writable.",
                    VariableKind.Number => "Store mutable values in `state`.",
                    VariableKind.State when OwnParameter() is { } own => $"Write `{own}.{name}`.",
                    VariableKind.State when where == Where.Function => $"Return the new value, or take the parameter `own: &State` and assign `own.{name}`.",
                    VariableKind.Parameter when where == Where.Function && v.Type is Ty.Record { InPlace: false } && chain.Count > 0 => $"Give `{name}` the type `&{v.Type}` to change what the caller has, or copy it into a `var` and return that.",
                    VariableKind.Input or VariableKind.Parameter or VariableKind.State or VariableKind.Old or VariableKind.Place => null,
                },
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
                place = Member(place, r, i);
            } else if (place.Type.Pir is { IsVector: true } vec && part.Length == 1 && "xyzw".IndexOf(part[0]) is >= 0 and var lane && lane < vec.Lanes) {
                place = new Place(v, place.Leaf, 1, lane, ((Ty.Plain)place.Type).Lane);
            } else {
                if (place.Type is Ty.Enum { Optional: true } kept) {
                    Error("T032", m.Span, new($"Cannot access member `{part}` on optional value of type `{kept}`") {
                        Help = "Unwrap it with `if let`, then assign a new value to the whole variable.",
                    }, Stand(new Span(m.Start - 1, m.End), ""));
                    return null;
                }
                var names = place.Type is Ty.Record q ? q.Members.Select(x => x.Name).ToList() : place.Type.Pir is { IsVector: true } w ? [.. "xyzw"[..w.Lanes].Select(c => c.ToString())] : [];
                Error("N010", m.Span, new(place.Type is Ty.Record ? $"`{place.Type}` has no member `{part}`" : place.Type.Pir is { IsVector: true } ? $"Vector `{place.Type}` has no lane `{part}`" : $"`{place.Type}` has no member `{part}`") {
                    Owner = $"{place.Type}",
                    Name = part,
                    Note = names.Count == 0 ? null : $"Available {(place.Type is Ty.Record ? "members" : "lanes")} are {string.Join(", ", names.Select(x => $"`{x}`"))}.",
                }, names.Count == 0 ? Stand(new Span(m.Start - 1, m.End), "") : Stand(m.Span, Nearest.To(part, names) ?? names[0]));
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
        if (Waits(s)) {
            return WaitingIf(s, result);
        }
        alone = s.Nodes[0].Span;
        var condition = Fit(s.Nodes[0], Ty.Bool);
        Doubt(s.Nodes[0]);
        var before = flow;
        flow = before.Clone();
        Narrow(condition, true);
        var then = Statements(s.Nodes[1], result);
        var afterThen = flow;
        var stands = StateStands();
        flow = before.Clone();
        Narrow(condition, false);
        var otherwise = Seq<Statement>.Empty;
        if (s.Nodes.Count > 2) {
            otherwise = Else(s.Nodes[2], result);
        }
        stands &= StateStands();
        flow = Flow.Join(afterThen, flow);
        // Memory that either side wrote goes by new names after the two meet. What the state says held at the end of both, so it holds of those.
        if (stands) StateKnown(StateOf(current));
        return condition.Type.IsUnknown ? null : new Branch(condition, then, otherwise) { Guessed = Branch.ByData(condition, turning.Contains) };
    }

    /// <summary>Checks an <c>else</c> branch (either a block or a chained <c>if</c> with its prerequisite statements).</summary>
    Seq<Statement> Else(Syntax s, Ty result) {
        if (s.Kind != SyntaxKind.If) {
            return Statements(s, result);
        }
        var made = If(s, result);
        var all = made is null ? before ?? [] : [.. before ?? [], made];
        before = null;
        return all.ToArray();
    }

    /// <summary>Checks <c>if let k = expr { ... } else { ... }</c>, running the body only when all checks succeed.</summary>
    Statement? IfThere(Syntax s, Ty result) {
        var (outside, mine) = (flow, new List<Variable>());
        flow = outside.Clone();
        // Sentinel target so every nested guard exits to the same failure point.
        var missing = new Break();
        bool Misses(Statement x) => x is Branch { Else: [var only] } && ReferenceEquals(only, missing);
        (ahead, failing) = ([], new Statement[] { missing });
        var kept = Local(s.Nodes[0], mine);
        if (Right(s.Nodes[0]) is { } call && GivesState(call)) {
            FieldsEnd(outside);
        }
        var steps = ahead;
        (ahead, failing) = (null, null);
        if (!steps.Any(Misses) && kept is not null) {
            Error("T032", s.Nodes[0].Span, new("This `if let` binding has no check that can fail") {
                Help = "Bind it with `let` before this block.",
            }, Stand(s.Nodes[0].Span, "true"));
        }
        var then = Statements(s.Nodes[1], result);
        foreach (var v in mine) {
            Retire(v);
        }
        var afterThen = flow;
        flow = outside.Clone();
        var otherwise = s.Nodes.Count < 3 ? Seq<Statement>.Empty : Else(s.Nodes[2], result);
        flow = Flow.Join(afterThen, flow);
        var all = kept is null ? steps : [.. steps, kept];
        var waits = Waits(s);
        if (waits) {
            var there = There(s.Span);
            var inside = Inside(all, Misses, new Statement[] { new Store(there.Place, Constant(Ty.Bool, 1)) }, Seq<Statement>.Empty);
            // A script that stood in the block enters it again without asking.
            hoisted.UnionWith(all.OfType<Store>().Select(x => x.Place.Root).Where(v => v.Kind == VariableKind.Local));
            before = [new Store(there.Place, StandsIn(s.Nodes[1])), new Branch(Running, inside, Seq<Statement>.Empty)];
            return new Branch(there, then, otherwise);
        }
        (before, var last) = Nested(all, Misses, then, otherwise, s.Span);
        return last;
    }

    static Read There(Span at) => new(Whole(new Variable("there", Ty.Bool, VariableKind.Local, at)));

    /// <summary>Puts <paramref name="then"/> after all statements, and each statement behind the checks before it. A check that fails goes to <paramref name="otherwise"/>.</summary>
    static Seq<Statement> Inside(List<Statement> all, Func<Statement, bool> misses, Seq<Statement> then, Seq<Statement> otherwise) {
        for (var i = all.Count - 1; i >= 0; i--) {
            then = all[i] is Branch b && misses(b) ? new Statement[] { b with { Then = then, Else = otherwise } } : then.Prepend(all[i]).ToArray();
        }
        return then;
    }

    /// <summary>Runs all statements and then <paramref name="then"/> if every check among them holds, and else <paramref name="otherwise"/>. Returns the statement that comes last, and those before it.</summary>
    (List<Statement> Before, Statement? Last) Nested(List<Statement> all, Func<Statement, bool> misses, Seq<Statement> then, Seq<Statement> otherwise, Span at) {
        if (all.Count(misses) <= 1) {
            return ([.. Inside(all, misses, then, otherwise)], null);
        }
        // With multiple checks, record success in a boolean so neither branch is duplicated.
        var there = There(at);
        return ([.. all.OfType<Store>().Select(x => new Declare(x.Place.Root)), new Store(there.Place, Constant(Ty.Bool, 0)), .. Inside(all, misses, new Statement[] { new Store(there.Place, Constant(Ty.Bool, 1)) }, Seq<Statement>.Empty)],
            new Branch(there, then, otherwise));
    }

    /// <summary>
    /// Checks that every variant of the matched enum appears in exactly one arm.
    /// </summary>
    /// <remarks>
    /// Evaluates the subject once. An <c>else</c> arm is invalid (A012); converting an integer with no matching variant to a
    /// numbered enum returns <c>none</c>, which the caller handles before matching.
    /// </remarks>
    Seq<Statement> Match(Syntax s, Ty result) {
        if (s.Nodes.Count == 0) {
            return Seq<Statement>.Empty;
        }
        // For `match &enum[i]`, bind struct payloads as references into the enum storage.
        var (asked, lies) = (s.Nodes[0], (MemoryRead?)null);
        if (asked is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes: [var inner] }
            && Unwrapped(() => BindPlace(inner, null, writable: true)) is MemoryRead { Only: false, Type: Ty.Enum { Holds: true, Optional: false } } there) {
            (asked, lies) = (inner, there);
            Turned(inner, Uses.Addresses);
        }
        var subject = lies ?? Bind(asked, null);
        Doubt(asked);
        // In shaders, `shown` enums stay at their snapshot location so payloads are read from it.
        var place = (subject as Sampled)?.Place;
        var of = (place?.Type ?? subject.Type) as Ty.Enum;
        if (of is { Optional: true }) {
            Error("T032", s.Nodes[0].Span, new($"Cannot `match` on optional value of type `{of}`") {
                Help = "Use `if let` to handle the value and `none`.",
            }, Stand(s.Span, ""));
            return Seq<Statement>.Empty;
        }
        if (!subject.Type.IsUnknown && of is not { Set: false }) {
            Error("T030", s.Nodes[0].Span, of is null ? new($"Cannot `match` on type `{subject.Type}`") {
                    Note = "`match` requires an enum.",
                    Help = "Use `if` to compare values instead.",
                }
                : new($"Cannot `match` on flag set `{of}`") {
                    Note = "A flag set can hold multiple flags at once.",
                    Help = "Test individual flags with `&`.",
                }, Stand(s.Span, ""));
            of = null;
        }
        var made = new List<Statement>();
        if (lies is not null) {
            // Keep the base address in a temporary so the tag is read from the same location.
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
        List<(Syntax Arm, Seq<Statement> Body)>? later = Waits(s) ? [] : null;
        var taking = Whole(new Variable("arm", Ty.U32, VariableKind.Local, s.Span));
        Seq<Statement> Arm(Syntax arm, Ty.Value? value = null) {
            flow = before.Clone();
            Variable? holds = null;
            Statement? first = null;
            if (arm.Child(SyntaxKind.Bindings)?.Token(TokenKind.Name) is { } named && Text(named.Span) is { Length: > 0 } text && text != "_") {
                // Still introduce the payload variable when the subject failed so downstream uses do not cascade.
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
            if (later is not null) {
                if (holds is not null) hoisted.Add(holds);
                later.Add((arm, body));
                body = new Statement[] { new Store(taking, Constant(Ty.U32, later.Count - 1)) };
            }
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
                    Error("N010", n.Span, new($"Enum `{of}` has no variant `{n.Text}`") {
                        Name = n.Text,
                        Help = near is null ? null : $"Did you mean `{near}`?",
                    }, near is null ? Stand(arm.Span, "") : Replace(n.Span, near));
                    if (near is not null) {
                        seen.Add(near);  // Treat the typo fix as covering this variant.
                    }
                } else if (!seen.Add(n.Text)) {
                    Error("N002", n.Span, new($"Variant `{n.Text}` already has a `match` arm") {
                        Help = "Combine the cases or remove the duplicate arm.",
                    }, Stand(arm.Span, ""));
                } else {
                    Noted(n.Span, of, n.Text, Uses.Reads);
                    numbers.Add(value.Number);
                }
            }
            var only = numbers.Count == 1 ? of!.Values.First(v => v.Number == numbers[0]) : null;
            if (arm.Child(SyntaxKind.Bindings) is { } taken && numbers.Count > 0 && only?.Of is null) {
                Error("T039", taken.Span, only is null ? new("Payload binding requires a match arm with a single variant") {
                        Help = "Split the variants into separate arms to bind a payload.",
                    }
                    : new($"Variant `{only.Name}` carries no payload") {
                        Help = "Remove the payload binding from this arm.",
                    }, Stand(taken.Span, ""));
            }
            var body = Arm(arm, only);
            if (numbers.Count > 0) {
                arms.Add((numbers, body));
            }
        }
        var others = s.All(SyntaxKind.Otherwise).ToList();
        if (of is not null && of.Values.Where(v => !seen.Contains(v.Name)).Select(v => v.Name).ToList() is { Count: > 0 } missed) {
            var at = others.Count > 0 ? others[0].Span.Start : s.Token(TokenKind.CloseBrace)?.Start ?? s.Span.End;
            Error("A010", s.Operator!.Value.Span, new($"`match` on `{of}` is missing {string.Join(", ", missed.Take(4).Select(m => $"`{m}`"))}{(missed.Count > 4 ? $" and {missed.Count - 4} more" : "")}") {
                Help = "Add the missing variants to the match arms.",
            }, StandAt(at, $" {string.Join(", ", missed)} {{ }} "));
        }
        if (others.Count > 0) {
            Error("A012", others[0].Span, new("`match` does not allow an `else` arm") {
                Note = "Every enum variant must have an explicit arm. Converting an invalid number to a numbered enum returns `none`.",
                Help = "Remove `else` and list each variant explicitly.",
            }, Stand(others[0].Span, ""));
            Arm(others[0]);
        }
        flow = after ?? before;
        var chosen = made.Concat(of is null || arms.Count == 0 ? Seq<Statement>.Empty : Arms(subject, (Ty.Enum)subject.Type, arms)).ToArray();
        return later is null ? chosen : WaitingMatch(s, chosen, taking, later);
    }

    /// <summary>Local variables introduced by <c>match</c> payload bindings (immutable bindings, including struct references).</summary>
    readonly HashSet<Variable> taken = [];

    /// <summary>Maximum number of enum variants lowered as linear branches before switching to binary search.</summary>
    const int Tried = 16;

    /// <summary>Tests up to <see cref="Tried"/> variants in arm order. For larger matches, binary searches map sorted tags to arm indices and indices to bodies.</summary>
    static Seq<Statement> Arms(Expr subject, Ty.Enum of, List<(List<BigInteger> Numbers, Seq<Statement> Body)> arms) {
        if (of.Holds) {
            // Extract the first byte so payload enums dispatch like plain enums.
            var bare = of.Bared;
            var name = Whole(new Variable("name", bare, VariableKind.Local, default));
            return Arms(new Read(name), bare, arms).Prepend(new Store(name, new Taken(bare, subject, null))).ToArray();
        }
        Comparison Is(BigInteger n) => new(Cmp.Eq, subject, new Literal(of, new[] { Literals.Bits(of.Whole, n) }));
        var all = arms.SelectMany((a, i) => a.Numbers.Select(n => (Number: n, Arm: i))).OrderBy(x => x.Number).ToList();
        if (all.Count <= Tried) {
            // The final arm is guaranteed to match one of the remaining exhaustive variants.
            var rest = arms[^1].Body;
            for (var i = arms.Count - 2; i >= 0; i--) {
                rest = new Statement[] { new Branch(arms[i].Numbers.Select(n => (Expr)Is(n)).Aggregate((a, b) => new Logic(false, a, b)), arms[i].Body, rest) { Guessed = true } };
            }
            return rest;
        }
        var place = Whole(new Variable("arm", Ty.U32, VariableKind.Local, default));
        var number = new Retyped(of.Number, subject);
        Store At(int arm) => new(place, Constant(Ty.U32, arm));
        // Binary-splits [from, to) around the midpoint discriminant.
        static Seq<Statement> Halved(int from, int to, Func<int, Expr> below, Func<int, Seq<Statement>> one) {
            if (from + 1 == to) {
                return one(from);
            }
            var half = (from + to) / 2;
            return new Statement[] { new Branch(below(half), Halved(from, half, below, one), Halved(half, to, below, one)) { Guessed = true } };
        }
        var find = Halved(0, all.Count, i => new Comparison(Cmp.Lt, number, Constant(of.Number, all[i].Number)),
            i => new Statement[] { new Branch(Is(all[i].Number), new Statement[] { At(all[i].Arm) }, Seq<Statement>.Empty) });
        var take = Halved(0, arms.Count, i => new Comparison(Cmp.Lt, new Read(place), Constant(Ty.U32, i)), i => arms[i].Body);
        return find.Prepend(At(arms.Count - 1)).Concat(take).ToArray();
    }

    /// <summary>Forgets flow facts for variables, memory, and state that may be modified by a loop body.</summary>
    void Havoc(Syntax body) {
        foreach (var n in body.Nodes) {
            if (n.Kind == SyntaxKind.Assign && n.Nodes.Count > 0) {
                var root = n.Nodes[0];
                while (root.Kind == SyntaxKind.Select && root.Nodes.Count > 0) {
                    root = root.Nodes[0];
                }
                if (Spot(n.Nodes[0]) is { Count: 1 } p) {
                    flow.Forget(p, step: Steps(n) is not null);
                } else if (Find(root.Text) is { } v) {
                    flow.Forget(v);
                }
                if (Find(root.Text) is not { Type: Ty.Plain }) {
                    flow.Wrote();
                }
            }
            if (n.Kind == SyntaxKind.Invoke && !(n.Nodes[0].Kind == SyntaxKind.Name && (TypeCalled(n.Nodes[0]) is Ty.Plain || n.Nodes[0].Text is "min" or "max" or "clamp" or "abs" or "wrap" or "sat" or "length"))) {
                flow.Wrote();
            }
            if (scripts.Count > 0 && n.Kind == SyntaxKind.Invoke && Started(n) is var (_, at, _) && Find(RootOf(at).Text) is { Kind: VariableKind.State } own) {
                flow.Forget(own);
            }
            if (IsOwnState(n) || StartsFields(n)) {
                module.Fields.ForEach(f => flow.Forget(f.Variable));
            }
            Havoc(n);
        }
    }

    Seq<Statement> Loop(Syntax body, Ty result, IEnumerable<(Place Of, Range Start)> all, BigInteger turns, Action? ended = null) {
        var (before, outer) = (flow, (turn, following, around));
        around = (body.Span.Start, all, turns);
        flow = before.Clone();
        turn = flow.Gains = Flow.None;
        HashSet<(Variable Root, int? Leaf)>? changed = following is null ? null : [];
        flow.Changed = changed;
        following = following is null ? null : [.. following, .. all.Select(a => a.Of)];
        loops++;
        var statements = folding is { } f && f.Body.Span == body.Span && f.Body.Kind == body.Kind ? Fold(f) : Statements(body, result);
        Stands();
        ended?.Invoke();
        loops--;
        if (changed is not null) {
            before.Changed?.UnionWith(changed);
            gains[(chosen, body.Span.Start)] = (flow.Dead ? turn : Flow.Either(turn, flow.Gains)).Where(g => !Flow.Holds(changed, g.Key)).ToDictionary(g => KeyOf(g.Key), g => g.Value, StringComparer.Ordinal);
        }
        (turn, following, around) = outer;
        before.InDoubt.UnionWith(flow.InDoubt);
        flow = before;
        return statements;
    }

    /// <summary>
    /// Returns the handler executed when a loop exceeds its iteration limit (its <c>else</c> branch, or a fault
    /// identified by module, function, and loop index rather than line number so comments do not alter output).
    /// </summary>
    Seq<Statement> Past(Syntax s, int nth, Ty result) {
        if (s.Nodes[^2].Kind == SyntaxKind.Block) {
            return Otherwise(s.Nodes[^2], result);
        }
        if (where == Where.Shader) {
            Error("E003", s.Nodes[^2].Span, new("Shader loop is not proved to finish within its iteration limit") {
                Note = "Shaders cannot fault when a loop exceeds its limit.",
                Help = "Add an `else` branch that exits if another iteration would exceed the limit.",
            }, StandAt(s.Nodes[^2].Span.End, $" else {{ return {Zero(result)} }}"));
        }
        current.Effect |= Effect.Sim;
        current.OutsideGpu ??= (s.Span, "a loop that may fault at its iteration limit");
        return new Statement[] { new Fault(Text($"{module.Name}.{current.Name} loop {nth}\0")) };
    }

    /// <summary>Counters of the enclosing <c>for</c> loops for the statement currently being checked.</summary>
    readonly HashSet<Variable> turning = [];

    Statement? For(Syntax s, Ty result) {
        if (s.Token(TokenKind.Name, 1) is not { } n || s.Nodes.Count == 0 || s.Nodes[^1] is not { Kind: SyntaxKind.Block } body) {
            return null;
        }
        if (s.Nodes.Where(x => x.Kind != SyntaxKind.Where).ToList() is [var over, _] && over.Kind != SyntaxKind.Block) {
            if (Waits(body)) {
                Error("E015", First(body), new($"A loop over the members of `{s.Nodes[0].Text.TrimStart('&')}` cannot wait") {
                    Note = "Members come and go while a script waits, and the loop visits those that lived when it began.",
                    Help = "Wait before or after the loop, or keep the names that matter in typed locals of type `" + s.Nodes[0].Text.TrimStart('&') + ".Id`.",
                }, Stand(First(body), ""));
                return null;
                static Span First(Syntax b) => b.Kind == SyntaxKind.Wait ? b.Span : First(b.Nodes.First(n => n.Holds(SyntaxKind.Wait)));
            }
            return Each(s, over, body, result);
        }
        if (Waits(body)) {
            return WaitingFor(s, n, body, result);
        }
        var nth = ++current.Loops;
        var typed = ResultNode(s);
        var parts = s.Nodes.Where(x => !IsType(x.Kind) && x.Kind is not (SyntaxKind.Block or SyntaxKind.Where)).ToList();
        if (parts.Count < 2) {
            return null;
        }
        Ty? type = typed is { } t ? Type(t) : null;
        if (typed is { } annotation && type is { IsUnknown: false } && type.Scalar?.IsInt != true) {
            Error("T001", annotation.Span, new($"Loop counter expects an integer type, but `{type}` was declared") {
                Help = "Use an integer type, or omit the annotation to infer it from the bounds.",
            }, Stand(new Span(n.End, annotation.Span.End), ""));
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
            (first, end) = (Fit(parts[0], type), Fit(parts[1], type));
        }
        // Still check the body with an uncertain counter so independent errors are reported.
        Statement? Refused(Ty of) {
            var left = Accumulators(body);
            Havoc(body);
            var made = new Variable(s.TextOf(n), of, VariableKind.Local, n.Span);
            Introduce(made);
            var before = flow;
            flow = before.Clone();
            flow.Assign(made);
            flow.InDoubt.Add(made);
            Loop(body, result, [], 0);
            flow = before;
            Unfollowed(body, left);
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
                Error("T001", parts[1].Span, new($"Loop bounds require integers, but found `{end.Type}`") {
                    Help = "Use matching integer expressions for both loop endpoints.",
                }, Stand(parts[0].Span, "0"), Stand(parts[1].Span, "1"));
            }
            return Refused(Ty.Unknown);
        }
        if (first.Type.Pir!.IsWide) {
            var said = typed is { } wide ? wide.Span : new Span(parts[0].Span.Start, parts[1].Span.End);
            Error("T001", said, new($"A loop cannot count in `{first.Type.Bare}`") {
                Note = "A loop counter has at most 128 bits.",
                Help = $"Count in `u64`, and make the number from it, as in `{first.Type.Bare}({s.TextOf(n)})`.",
            }, Stand(said, typed is null ? "0..1" : "u64"));
            return Refused(first.Type);
        }
        var extra = s.Token(TokenKind.Inclusive) is null ? 0 : 1;
        var trips = first.Range.IsEmpty || end.Range.IsEmpty ? 0 : end.Range.High - first.Range.Low + extra;
        long bound;
        if (parts.Count > 2) {
            bound = Whole(parts[2], "a loop's bound") ?? 1;
            if (s.Nodes[^2].Kind != SyntaxKind.Block && first is Literal && end is Literal && trips > bound) {
                Error("R009", parts[2].Span, new($"Loop range spans {trips} iterations, exceeding `bound {bound}`") {
                    Help = "Increase `bound`, shorten the range, or add an `else` branch that exits before the loop runs.",
                }, Stand(parts[2].Span, $"{trips}"));
                return Refused(first.Type);
            }
        } else if (trips > uint.MaxValue) {
            Error("R009", parts[1].Span, new("This loop may take more than `4294967295` iterations") {
                Note = $"Its range allows `{trips}`.",
                Help = "Give the end of the range a smaller type or a range of its own, or add `bound` with a limit and an `else` branch.",
            }, StandAt(parts[1].Span.End, " bound 1024"));
            return Refused(first.Type);
        } else {
            bound = (long)BigInteger.Max(1, trips);
        }
        List<Statement>? asked = null;
        var until = end;
        if (trips > bound) {
            // Test end > sat_add(start, bound - extra) once before entering so subtraction cannot overflow signed types.
            (var one, first) = Keep(first);
            (var other, end) = Keep(end);
            var wide = first.Type.Scalar is { IsSigned: true, Width: < 64 };
            Expr As(Expr e) => wide ? new Cast(Ty.I64, ConvertOp.Convert, e) : e;
            asked = [one, other];
            asked.Add(new Branch(new Comparison(Cmp.Gt, As(end), new Operate(As(first).Type, Arith.Add, Mode.Sat, As(first), Constant(As(first).Type, bound - extra))), Past(s, nth, result), Seq<Statement>.Empty));
        } else if (s.Nodes[^2].Kind == SyntaxKind.Block) {
            Otherwise(s.Nodes[^2], result);
        }
        return Counted(s.TextOf(n), n.Span, bare ? n.End : null, body, result, first, end, until, extra, trips, bound, asked);
    }

    /// <summary>
    /// The loop that counts from <paramref name="first"/> up to <paramref name="end"/> with its body: what `for i in a..b` is once its
    /// ends are known, and what a walk over the elements of a view counts with. <paramref name="walks"/> names the element of a walk
    /// for the body and gives the statement that reads it at the start of each turn.
    /// </summary>
    Statement? Counted(string name, Span named, int? bareEnd, Syntax body, Ty result, Expr first, Expr end, Expr until, int extra, BigInteger trips, long bound, List<Statement>? asked,
        Func<Variable, (Variable Each, Statement Reads)>? walks = null) {
        // Capture the range endpoint once before entry so mutations inside the body cannot affect it.
        var stop = new Variable("stop", end.Type, VariableKind.Local, named);
        Become(Whole(stop), end);
        var all = Accumulators(body);
        var relations = Relations(body);
        Havoc(body);
        var counter = new Variable(name, first.Type, VariableKind.Local, named);
        Introduce(counter);
        turning.Add(counter);
        if (bareEnd is { } written) {
            counters[counter] = written;
        }
        var before = flow;
        flow = before.Clone();
        flow.Assign(counter);
        flow.Know(Whole(counter), trips <= 0 ? Range.Nothing : new Range(first.Range.Low, BigInteger.Min(end.Range.High + extra, first.Range.High + bound) - 1));
        Learn(new Read(Whole(counter)), 1 - extra, new Read(Whole(stop)));
        // Inside the loop body, a non-mutable endpoint must exceed the start (for example, `for i in 0..n` implies `n >= 1`).
        if (trips > 0 && Named(until) is { Root.Mutable: false }) {
            Refine(until, new(first.Range.Low + 1 - extra, Range.Any.High));
        }
        // A walk reads its element first in each turn; the name of the element is known to the body from here on.
        var walked = walks?.Invoke(counter);
        var turns = BigInteger.Clamp(trips, 0, bound);
        var gained = Gains(body, result, all);
        Reach(flow, all, gained, BigInteger.Max(0, turns - 1));
        Still(body, result, relations);
        relations.ForEach(r => before.Learn(r.A, r.More, r.B));
        // An integer accumulator gaining at most 1 per iteration keeps its offset relative to the loop counter.
        var paced = all.Where(a => a.Of.Type.Pir is { IsInt: true, IsVector: false } && gained.TryGetValue(KeyOf(a.Of), out var gain) && gain.All.High <= 1 && !a.Start.IsEmpty).ToList();
        paced.ForEach(a => flow.Learn(new Term(a.Of.Root, a.Of.Leaf), first.Range.Low - a.Start.High, new Term(counter, 0)));
        var statements = Loop(body, result, all, turns);
        if (walked is { } reads) {
            statements = new Seq<Statement>(statements.Prepend(reads.Reads));
        } else if (showing && current.Lets.Count < ExampleReport.MostLets) {
            statements = new Seq<Statement>(statements.Prepend(Report(ExampleReport.Lets + ExampleReport.Let * current.Lets.Count, new Read(Whole(counter)))));
            current.Lets.Add(counter);
        }
        flow = before;
        Reached(body, all, turns);
        if (first.Range.High <= end.Range.Low + extra) {
            paced.ForEach(a => flow.Learn(new Term(a.Of.Root, a.Of.Leaf), first.Range.Low - extra - a.Start.High, new Term(stop, 0)));
        }
        if (walked is { } done) Retire(done.Each);
        Retire(counter);
        turning.Remove(counter);
        this.before = asked;
        return Looked(new Count(counter, first, end, bound, statements, extra != 0));
    }

    Statement? While(Syntax s, Ty result) {
        if (s.Nodes.Count < 3 || s.Nodes[^1] is not { Kind: SyntaxKind.Block } body) {
            return null;
        }
        if (Waits(body)) {
            return WaitingWhile(s, body, result);
        }
        var nth = ++current.Loops;
        var all = Accumulators(body, s.Nodes[0]);
        var relations = Relations(body, s.Nodes[0]);
        Havoc(s);  // The condition runs again in each iteration, and can write too.
        var bound = 0L;
        if (s.Nodes[1].Text == "unbounded") {
            const string why = "it can wait indefinitely in an unbounded loop";
            if (where != Where.Function) {
                Error(where == Where.Shader ? "E003" : "E002", s.Nodes[1].Span, new($"`unbounded` loops are not allowed in {(where == Where.Shader ? "shaders" : "simulation")}") {
                    Note = $"{(where == Where.Shader ? "Shaders" : "`begin`, `tick` and `migrate`")} must terminate.",
                    Help = "Specify a `bound` iteration limit and an `else` branch to handle excess work.",
                }, Stand(s.Nodes[1].Span, "bound 64"));
            }
            current.Node ??= why;
            current.Beyond ??= (s.Nodes[1].Span, why);
        } else {
            bound = s.Nodes[1].Kind == SyntaxKind.Missing ? 1 : Whole(s.Nodes[1], "a loop's bound") ?? 1;
        }
        var gained = bound == 0 ? [] : Gains(body, result, all, s.Nodes[0]);
        Reach(flow, all, gained, bound);
        Still(body, result, relations, s.Nodes[0]);
        var condition = Fit(s.Nodes[0], Ty.Bool);
        Doubt(s.Nodes[0]);
        var before = flow;
        flow = before.Clone();
        Reach(flow, all, gained, bound - 1);
        Narrow(condition, true);
        var statements = Loop(body, result, all, bound);
        flow = before;
        Havoc(s);  // Forget facts the loop could have invalidated on a previous iteration.
        relations.ForEach(r => flow.Learn(r.A, r.More, r.B));
        if (bound == 0) {
            Unfollowed(body, all);
        } else {
            Reached(body, all, bound);
        }
        if (condition.Type.IsUnknown || bound == 0) {
            return condition.Type.IsUnknown ? null : new Repeat(condition, 0, statements);
        }
        // The limit is exceeded only if the condition still holds after the last permitted iteration.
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

    Statement? Give(Syntax s, Ty result) {
        Expr? value = null;
        if (s.Nodes.Count > 0) {
            var node = s.Nodes[^1];
            if (result is Ty.Maybe maybe) {
                flow.Dead = true;
                if (node is { Kind: SyntaxKind.Name, Text: "none" } && Find("none") is null) {
                    return new Leave(maybe.Of is Ty.View ? new Build(maybe, new Expr[] { Constant(Ty.Ptr, 0), Number(ulong.MaxValue) })
                        : None(maybe));
                }
                // `return if x > 0 then x else none`: a choice with `none` on one side is a value that may be missing. It is bound
                // as a local of the result's type would take it, so that the type reaches both sides, and given as that local would be.
                bool Misses(Syntax arm) => Ungroup(arm) is var inner && (inner is { Kind: SyntaxKind.Name, Text: "none" } && Find("none") is null
                    || inner is { Kind: SyntaxKind.Conditional, Nodes.Count: 3 } && inner.Nodes.Skip(1).Any(Misses));
                var answer = node.Kind is SyntaxKind.Invoke or SyntaxKind.Instead || KeptIn(node) is not null ? Opened(BindPlace(node, maybe.Of))
                    : Ungroup(node) is { Kind: SyntaxKind.Conditional } choice && Misses(node) && maybe.Of.IsKept && !maybe.Of.IsBroken ? Opened(Perhaps(choice, Ty.Enum.Perhaps(maybe.Of))) : null;
                if (answer is { Type: Ty.Maybe } && Same(answer.Type, maybe) && Passes(answer, maybe.Of)) {
                    var passes = new Leave(answer);  // Propagates `none` directly from the callee.
                    said[passes] = node.Span;
                    return passes;
                }
                if (answer is { Type: Ty.Maybe } && Same(answer.Type, maybe)) {
                    Error("R015", node.Span, new($"Callee does not guarantee the return range bound required by {FunctionSymbol.Said(current.Name)}") {
                        Help = "Use `if let` to unwrap the result and check its range before returning it.",
                    }, Stand(node.Span, "none"));
                    return null;
                }
                var given = answer is null or { Type: Ty.Maybe } ? Fit(node, maybe.Of) : Coerce(answer, maybe.Of, node.Span);
                given = AtEnd(given, maybe.Of, node);
                if (given.Type.IsUnknown) {
                    return null;
                }
                var gives = new Leave(new Build(maybe, maybe.Of is Ty.View ? new[] { given } : [given, Constant(Ty.Bool, 1)]));
                said[gives] = node.Span;
                return gives;
            }
            if (result == Ty.None) {
                Error("T022", node.Span, new($"{FunctionSymbol.Said(current.Name)} does not return a value") {
                    Help = "Remove the return expression, or declare a return type on the function.",
                }, Stand(node.Span, ""));
                return null;
            }
            // A call just before a shader's closing brace may finish a branch or loop
            // without giving the stage output. Bind once, with the output type for inference.
            if (where == Where.Shader && s.Kind == SyntaxKind.Value && node.Kind == SyntaxKind.Invoke) {
                alone = node.Span;
                var call = Bind(node, result);
                if (call.Type == Ty.None) return new Do(call);
                value = Coerce(call, result, node.Span);
            } else {
                value = Fit(node, result);
            }
            value = AtEnd(value, result, node);
        } else if (result != Ty.None && !result.IsUnknown) {
            Error("A007", s.Span, new($"`return` is missing a value of type `{result}`") {
                Note = $"{FunctionSymbol.Said(current.Name)} returns `{result}`.",
                Help = $"Return a `{result}` value.",
            }, StandAt(s.Span.End, " " + Zero(result)));
        }
        flow.Dead = true;
        if (value is { Type.IsUnknown: true }) {
            return null;
        }
        var leave = new Leave(value);
        said[leave] = s.Nodes.Count > 0 ? s.Nodes[^1].Span : s.Span;
        return leave;
    }

    /// <summary>Checks a trailing expression statement (requires explicit <c>return</c> outside shaders).</summary>
    Statement? Last(Syntax s, Ty result) {
        if (result == Ty.None || loops > 0 || s.Nodes.Count == 0 || s.Nodes[^1].Kind is SyntaxKind.Invoke or SyntaxKind.Missing or SyntaxKind.Error || IsNothing(s.Nodes[^1])) {
            return CallStatement(s, result);
        }
        Error("T022", s.Span, new($"Missing `return` for {FunctionSymbol.Said(current.Name)} result") {
            Help = "Add `return` before this expression.",
        }, Insert(s.Span.Start, "return "));
        return Give(s, result);
    }

    bool IsNothing(Syntax s) => s.Kind == SyntaxKind.Name && Find(s.Text) is null && !declared.ContainsKey(s.Text) && !Tokens.Language.Contains(s.Text);

    /// <summary>Checks a call as a statement. An <c>else</c> runs instead of the call where one of its checks fails, and need not leave the block: no name waits for a value.</summary>
    Statement? CallStatement(Syntax s, Ty result) {
        if (s.Child(SyntaxKind.Block) is not { } block) {
            return CallAlone(s);
        }
        var outside = flow;
        flow = outside.Clone();
        // A sentinel, so that every check of the call leads to the same place.
        var missing = new Break();
        bool Misses(Statement x) => x is Branch { Else: [var only] } && ReferenceEquals(only, missing);
        (ahead, failing) = ([], new Statement[] { missing });
        var said = diagnostics.All.Count;
        var made = CallAlone(s);
        var steps = ahead;
        (ahead, failing, fallback) = (null, null, null);
        if (said == diagnostics.All.Count && !steps.Any(Misses)) {
            Error("T032", block.Span, new("This call has no check that can branch to `else`") { Help = "Remove the `else` branch." }, Stand(new Span(s.Nodes[0].Span.End, block.Span.End), ""));
        }
        var called = flow;
        flow = outside.Clone();
        if (GivesState(s.Nodes[0])) {
            FieldsEnd(flow);
        }
        otherwises++;
        var otherwise = Statements(block, result);
        otherwises--;
        flow = Flow.Join(called, flow);
        (before, var last) = Nested(made is null ? steps : [.. steps, made], Misses, Seq<Statement>.Empty, otherwise, s.Span);
        return last;
    }

    /// <summary>Whether a call can do nothing but give its value: nothing that it is given can be written, and it is no node code.</summary>
    bool Idle(Invoke call) {
        static bool Acts(Ty t) => t is Ty.Ref or Ty.Behaviour || t == Ty.Ptr || t == Ty.Host || Writable(t);
        return !module.Raw && call.Callee switch {
            Callee.Local { Function: var f } => !f.Parameters.Any(p => Acts(p.Type)),
            Callee.Outside { External: var x } => x.Effect != Effect.Node && !x.Parameters.Any(Acts),
            _ => false,
        };
    }

    /// <summary>The last call that stood alone as a statement, where nothing asks for its value.</summary>
    Span dropped;

    Statement? CallAlone(Syntax s) {
        if (s.Nodes.Count == 0) {
            return null;
        }
        var call = s.Nodes[0];
        if (call.Kind is SyntaxKind.Missing or SyntaxKind.Error) {
            return null;
        }
        if (IsNothing(call)) {
            Bind(call, null);
            return null;
        }
        if (call.Kind != SyntaxKind.Invoke) {
            Error("T022", call.Span, new("Standalone expression cannot be a statement") {
                Help = "Assign its value, call a function, or remove the expression.",
            }, Stand(call.Span, ""));
            LoseLine(Span.At(call.Span.End + 1));
            return null;
        }
        if (Started(call) is var (script, place, stops)) {
            alone = call.Span;
            return Starting(call, script, place, stops);
        }
        if (call.Nodes[0] is { Kind: SyntaxKind.Name, Text: "store" }) {
            if (!Counted(call, "store", 3) || !ByName(call, "store", null)) {
                return null;
            }
            var args = ArgumentsOf(call);
            var type = MemoryType(args[0].Value);
            var at = Storing(call.Span, () => Bind(args[1].Value, where == Where.Tick ? new Ty.View(Byte, true) : Ty.Ptr));
            if (type is null) {
                Bind(args[2].Value, Ty.Unknown);
                return null;
            }
            if (See(at) is { } bytes) {
                if (!bytes.Type.Writes) {
                    Error("N011", args[1].Value.Span, new($"`store` requires a writable view, but found `{bytes.Type}`") {
                        Help = "Pass a writable view of unrestricted integers as the destination.",
                    }, Stand(call.Span, ""));
                    return null;
                }
                var stored = Fit(args[2].Value, type);
                flow.Wrote();
                current.Effect |= Effect.Sim;
                return Start(type, bytes, args[1].Value, args[0].Value, Stand(call.Span, "")) && !stored.Type.IsUnknown ? new MemoryWrite(type, After(bytes.First, Vouch(bytes.At)), stored) : null;
            }
            at = Coerce(at, Ty.Ptr, args[1].Value.Span);
            var value = type is null ? Bind(args[2].Value, Ty.Unknown) : Fit(args[2].Value, type);
            if (where is Where.Tick or Where.Migrate or Where.Shader) {
                Outermost(where == Where.Shader ? "E003" : "E002", call.Span);
                Error(where == Where.Shader ? "E003" : "E002", call.Span, new($"Cannot call `store` on a raw pointer in {(where == Where.Shader ? "a shader" : "simulation")}") {
                    Help = where == Where.Shader ? "Write a shader output or move the store out of the pass." : "Use a writable integer view or update state directly.",
                }, Stand(call.Span, ""));
                return null;
            }
            current.Node ??= "it writes memory";
            return at.Type.IsUnknown || value.Type.IsUnknown ? null : new MemoryWrite(type!, at, value);
        }
        alone = call.Span;
        dropped = call.Span;
        if (call.Nodes[0] is { Kind: SyntaxKind.Select, Nodes.Count: > 0 } to && to.Token(TokenKind.Name) is { } named && Peopled(call, to, to.TextOf(named)) is { } done) {
            return done is Sequence { First: var steps } ? new Do(new Sequence(steps, Constant(Ty.U32, 0))) : null;
        }
        var bound = Bind(call, null);
        if (bound is Sequence { First: var called0, Then: Build } && bound.Type == Ty.None) {
            return new Do(new Sequence(called0, Constant(Ty.U32, 0)));
        }
        bound = answers.GetValueOrDefault(bound) ?? bound;
        if (bound is Invoke { Type: var answer } && answer != Ty.None) {
            if (answer == current.Result && current.Syntax.Child(SyntaxKind.Block)?.Nodes is [.., var end] && end == s) {
                Error("T022", s.Span, new($"Missing `return` for {FunctionSymbol.Said(current.Name)} result") {
                    Help = "Add `return` before this call.",
                }, Insert(s.Span.Start, "return "));
                flow.Dead = true;
                return new Do(bound);
            }
            var asks = bound is Invoke { Callee: Callee.Local { Function.Name: var called } } && called.EndsWith(FunctionSymbol.Ask, StringComparison.Ordinal);
            var idle = !asks && Idle((Invoke)bound);
            Error("T022", call.Span, new($"Unused return value of type `{answer}` from `{call.Nodes[0].Text}`") {
                Note = asks ? "It is `false` if the last question has no answer yet. Then nothing was asked." : idle ? "The call gives a value and changes nothing, not what it is given either." : null,
                Help = asks ? "Test the value, or write `let _ = ...` if the question may be left out."
                    : idle ? $"Use the value, as in `{(ArgumentsOf(call).Select(a => a.Value).FirstOrDefault(a => a.Kind is SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element && CanWrite(a) && TypeThere(a) == answer) is { Tree: not null } same ? same.Text : "let value")} = {(Quoted(call.Text, "") is { Length: > 0 } ? call.Text : $"{call.Nodes[0].Text}(...)")}`."
                    : "Use the value, or discard it explicitly with `let _ = ...`.",
            }, new Edit(Span.At(call.Span.Start), "let _ = ", idle ? Trust.Placeholder : Trust.Suggestion));
        }
        if (bound is Invoke or AtomicUpdate or Sequence { Then: Invoke }) {
            return new Do(bound);
        }
        if (!bound.Type.IsUnknown) {
            Error("T022", call.Span, new("Standalone expression cannot be a statement") {
                Help = "Assign its value, call a function, or remove the expression.",
            }, Stand(call.Span, ""));
        }
        return null;
    }

    // ---- Graphics passes

    static readonly Ty Position = new Ty.Plain(PType.Vec(Kind.Float32, 4));

    /// <summary>The graphics pass currently being checked.</summary>
    PassSymbol? drawn;

    void Pass(Syntax s) {
        if (s.Token(TokenKind.Name, 1) is not { } n) {
            return;
        }
        Declare(s.TextOf(n), "a pass", n.Span);
        var pass = new PassSymbol(s.TextOf(n));
        pass.FirstWord = module.Passes.LastOrDefault() is { } previous ? previous.FirstWord + previous.Elements * previous.Words : 0;
        module.Passes.Add(pass);
        drawn = pass;
        bool computes = s.Token(TokenKind.Name, 2) is { } k && s.TextOf(k) == "compute";
        foreach (var item in s.Nodes.Where(x => computes ? x.Kind is SyntaxKind.Vertex or SyntaxKind.Fragment or SyntaxKind.Draw : x.Kind == SyntaxKind.Kernel)) {
            Error("T018", item.Span, new(computes ? "A compute pass takes only a kernel" : "A kernel requires a compute pass"), Stand(item.Span, ""));
        }
        if (computes) {
            Kernel(s, pass);
            where = Where.Constant;
            return;
        }
        if (s.Token(TokenKind.Name, 2) is { } kind && s.TextOf(kind) != "graphics") {
            Error("N005", kind.Span, new($"Unknown pass kind `{s.TextOf(kind)}`") {
                Help = "Use `graphics` or `compute`.",
            }, Replace(kind.Span, "graphics"));
        }
        passBodyAt = s.Token(TokenKind.OpenBrace)?.End ?? s.Span.End;
        Settings(s, pass);
        (where, current) = (Where.Shader, new FunctionSymbol(pass.Name, s));
        foreach (var d in s.All(SyntaxKind.Draw)) {
            int Count(int nth, string what) => d.Nodes.Count > nth && Whole(d.Nodes[nth], what) is { } n ? (int)Math.Min(n, int.MaxValue) : 1;
            (pass.Draw, pass.Instances) = (Count(0, "the `draw` vertex count"), Count(1, "the `draw` instance count"));
            if (d.Token(TokenKind.Name, 1) is { } name && d.TextOf(name) != "instances") {
                Error("N005", name.Span, new($"Unknown `draw` keyword `{d.TextOf(name)}`") {
                    Help = "Use `instances`.",
                }, Replace(name.Span, "instances"));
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
            Error("N012", pass.Token(TokenKind.Name, 1)!.Value.Span, new($"Graphics pass is missing `{what}`") {
                Help = $"Add a `{what}` item to this graphics pass.",
            }, StandAt(pass.Span.End - (pass.Text.EndsWith('}') ? 1 : 0), text));
        }
        foreach (var extra in all.Skip(1)) {
            Error("N003", extra.Span, new($"Duplicate `{what}` in graphics pass") {
                Places = all[0].Span.Length > 0 ? [(all[0].Span, "first declared here")] : [],
                Help = $"Remove the duplicate `{what}` item.",
            }, Stand(extra.Span, ""));
        }
    }

    void Kernel(Syntax s, PassSymbol pass) {
        var args = ArgumentsOf(s);
        var list = s.Child(SyntaxKind.Arguments)?.Span ?? s.Span;
        if (args.Count != 1 || args[0].Name is not null) {
            Error("T018", list, new("A compute pass requires one constant element count"), Stand(list, "(1)"));
            return;
        }
        // Vulkan guarantees 65,535 workgroups along X. An element belongs to exactly one invocation.
        const int most = 65535 * FramePass.Group;
        var count = Whole(args[0].Value, "the element count");
        if (count is null) return;
        if (count < 1 || count > most) {
            Error("T018", list, new($"A compute pass needs between 1 and {most} elements"), Stand(list, "(1)"));
            return;
        }
        pass.Elements = (int)count;
        var kernels = s.All(SyntaxKind.Kernel).ToArray();
        if (kernels.Length != 1) {
            Error("N012", s.Span, new("A compute pass requires exactly one kernel") {
                Help = "Write `kernel(i: element_index) -> u32 { 0 }` inside the pass.",
            }, Stand(s.Span, $"pass {pass.Name}: compute(1) {{ kernel(i: element_index) -> u32 {{ 0 }} }}"));
            return;
        }
        var k = kernels[0];
        if (k.Child(SyntaxKind.Block) is not { } body || ResultNode(k) is not { } result) return;
        if (k.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).ToArray() is not [var p] ||
            p.Nodes.Count == 0 || p.Nodes[0].Text != "element_index" || p.Token(TokenKind.Name) is not { } n) {
            Error("T018", k.Span, new("A kernel takes one element index") { Help = "Write `kernel(i: element_index)`." },
                Stand(k.Span, "kernel(i: element_index) -> u32 { 0 }"));
            return;
        }
        var type = Type(result);
        if (type.IsUnknown) return;
        if (type is not Ty.Plain { Type: { OnGpu: true, Width: 32 or 64, IsNumeric: true } }) {
            Error("T018", result.Span, new("Return a 32-bit or 64-bit number or vector from a kernel"), Stand(result.Span, "u32"));
            return;
        }
        where = Where.Shader;
        var f = pass.Kernel = new FunctionSymbol($"{pass.Name}{Pir.Function.Made}kernel", k) { Effect = Effect.Gpu, Result = type };
        f.Parameters.Add(new Variable(p.TextOf(n), Ty.I32, VariableKind.Parameter, n.Span, 0));
        var saved = flow;
        StageCode(f, body, pass);
        flow = saved;
    }

    void Settings(Syntax s, PassSymbol pass) {
        var args = ArgumentsOf(s);
        var list = s.Child(SyntaxKind.Arguments)?.Span ?? Span.At(passBodyAt);
        if (args.Count == 0 || args[0].Name is not null || args[0].Value.Text != "screen") {
            Error("T018", list, new("Graphics pass requires `screen` as its first argument") {
                Help = "Put `screen` first, as in `graphics(screen)`.",
            }, Stand(list, "(screen, clear = (0, 0, 0, 1))"));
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
                    if (module.Passes.First(p => p.Elements == 0) is var first && pass != first) {
                        Error("T018", value.Span, new($"Only the first graphics pass can use `clear`") {
                            Note = $"Only `{first.Name}` can set the clear color, even if it omits `clear`.",
                            Help = $"Move `clear` to `{first.Name}`, or remove it from this pass.",
                        }, Stand(list, "(screen)"));
                    }
                    if (ConstantExpression(value, Position, "the clear colour") is Literal { Type.IsUnknown: false } c) {
                        pass.Clear = [.. c.Lanes.Select(l => BitConverter.Int32BitsToSingle((int)l))];
                    } else {
                        return;  // Subsequent errors may depend on the invalid clear color.
                    }
                    break;
                default:
                    Error("T018", value.Span, new("Unknown graphics pass option") {
                        Note = "Valid options after `screen` are `clear = (r, g, b, a)`, `depth`, and `blend = over` or `add`.",
                        Help = "Replace or remove the unrecognized option.",
                    }, Stand(list, "(screen)"));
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
            Error("N005", o.Span, new($"Expected `{output}` as `{word}` output, but found `{s.TextOf(o)}`") {
                Help = $"Rename the output to `{output}`.",
            }, Replace(o.Span, output));
        }
        foreach (var p in kind == SyntaxKind.Vertex ? s.All(SyntaxKind.Parameter) : []) {
            if (p.Token(TokenKind.Name) is { } n && p.Nodes.Count > 0) {
                symbol.Between.Add(new Variable(p.TextOf(n), Passed(p.Nodes[0]), VariableKind.Parameter, n.Span, symbol.Between.Count));
                Local(symbol.Between[^1], n.Span);
            }
        }
        if (kind == SyntaxKind.Fragment && s.Token(TokenKind.Name, 2) is { } place) {
            symbol.Placed = true;
            if (s.TextOf(place) != "position") {
                Error("N005", place.Span, new($"Expected `position` as second `fragment` output, but found `{s.TextOf(place)}`") {
                    Help = "Rename the second output to `position`.",
                }, Replace(place.Span, "position"));
            } else if (!symbol.Depth) {
                Error("T018", place.Span, new("Fragment `position` output requires `depth` on the pass") {
                    Help = "Enable depth on the pass with `graphics(screen, depth)`.",
                }, Stand(place.Span, "position"));
            }
        }
        var f = new FunctionSymbol($"{symbol.Name}{Pir.Function.Made}{word}", s) {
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
                    Error("T033", p.Span, given is null ? new($"Fragment stage declares too many inputs") {
                            Note = $"The vertex stage passes {(symbol.Between.Count == 0 ? "no extra outputs" : $"{symbol.Between.Count} extra output{(symbol.Between.Count == 1 ? "" : "s")}")}.",
                            Help = "Remove the extra fragment inputs or declare matching vertex outputs.",
                        }
                        : new($"Expected fragment input `{given.Name}: {given.Type}` to match vertex output") {
                            Places = given.Span.Length > 0 ? [(given.Span, "vertex output declared here")] : [],
                            Help = $"Change this input to `{given.Name}: {given.Type}`.",
                        }, given is null ? Stand(p.Span, "") : Replace(p.Span, $"{given.Name}: {given.Type}"));
                    type = given?.Type ?? Ty.Unknown;
                }
                f.Parameters.Add(new Variable(p.TextOf(n), type, VariableKind.Parameter, n.Span, taken++));
                continue;
            }
            if (p.Nodes[0].Text is not ("vertex_index" or "instance_index")) {
                Error("N005", p.Nodes[0].Span, new($"Invalid vertex input `{p.Nodes[0].Text}`") {
                    Help = "Use `vertex_index` or `instance_index`.",
                }, Stand(p.Nodes[0].Span, "vertex_index"));
                f.Parameters.Add(new Variable(p.TextOf(n), Ty.Unknown, VariableKind.Parameter, n.Span, 0));
                continue;
            }
            f.Parameters.Add(new Variable(p.TextOf(n), Ty.I32, VariableKind.Parameter, n.Span, p.Nodes[0].Text == "vertex_index" ? 0 : 1));
        }
        var saved = flow;
        StageCode(f, body, symbol);
        flow = saved;
    }

    /// <summary>Validates a type passed from the vertex stage to the fragment stage (<c>float32</c>, <c>i32</c>, <c>u32</c>, or their vectors).</summary>
    Ty Passed(Syntax s) {
        var type = Type(s);
        if (type.IsUnknown || type.Pir is { Kind: Kind.Float32 or Kind.I32 or Kind.U32 }) {
            return type;
        }
        Error("E003", s.Span, new($"Type `{type}` cannot be passed from vertex to fragment") {
            Note = "Allowed types are `float32`, `i32`, `u32`, and their vectors.",
            Help = "Convert the value to a supported type before returning it from the vertex stage.",
        }, Stand(s.Span, "float32"));
        return Ty.Unknown;
    }

    /// <summary>Internal synthetic struct name for multi-value shader stage outputs.</summary>
    const string Given = "a vertex's values";

    /// <summary>Checks a shader stage body with vertex and instance indices bounded by the draw counts.</summary>
    void StageCode(FunctionSymbol f, Syntax block, PassSymbol pass) {
        var (savedCurrent, savedFlow) = (current, flow);
        current = f;
        flow = savedFlow.Clone();
        foreach (var p in f.Parameters) {
            Introduce(p);
            if (f == pass.Kernel) flow.Know(Whole(p), new Range(0, pass.Elements - 1));
            if (f == pass.Vertex) {
                flow.Know(Whole(p), new Range(0, (p.Index == 0 ? pass.Draw : pass.Instances) - 1));
            }
        }
        f.Body = Statements(block, f.Result);
        if (!flow.Dead) {
            Error("A007", block.Span, new("Shader stage block must end by producing its output value") {
                Help = "End the block with an expression of the declared output type.",
            }, StandAt(block.Span.End - (block.Text.EndsWith('}') ? 1 : 0), " (0, 0, 0, 1) "));
        }
        foreach (var p in f.Parameters) {
            Retire(p);
        }
        (current, flow) = (savedCurrent, savedFlow);
    }
}
