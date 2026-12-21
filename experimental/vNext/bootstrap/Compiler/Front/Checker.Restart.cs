using System.Buffers.Binary;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// A whole state started over (spec/lang.md §6): `own = State()` in a function, and `state = State()` where the fields go by their own names. One
// function of the module does it, called as any other that is given `&state`, so all that is known of such calls holds here too.
public sealed partial class Checker {
    /// <summary>The most words that a start value writes one by one. More are copied from a table.</summary>
    const int MostSingly = 16;

    FunctionSymbol? again;
    bool? restarts;

    /// <summary>Whether <paramref name="s"/> assigns the start value of this module's state.</summary>
    bool StartsOver(Syntax s) => s is { Kind: SyntaxKind.Assign, Nodes: [_, { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name, Text: "State" }, ..] }] } && !module.Declarations.ContainsKey("State");

    /// <summary>Whether <paramref name="s"/> does so by the name <c>state</c>, which stands for the fields where they go by their own names.</summary>
    bool StartsFields(Syntax s) => StartsOver(s) && IsFields(s.Nodes[0]);
    bool IsFields(Syntax s) => s is { Kind: SyntaxKind.Name, Text: "state" } && where == Where.Tick && Find("state") is null;

    /// <summary>Whether some code of this module starts its state over, so that a script can find its own field written when it comes to a <c>wait</c>.</summary>
    bool Restarts => restarts ??= Holds(module.Syntax);
    bool Holds(Syntax s) => StartsOver(s) || s.Nodes.Any(Holds);

    /// <summary>Checks <c>own = State()</c>, where members can be given, as in <c>state = State(round = round + 1)</c>. They are worked out before anything is written.</summary>
    Statement? Restarted(Syntax s) {
        var (left, right) = (s.Nodes[0], s.Nodes[1]);
        if (OwnState() is not { } state) {
            Error("T026", right.Span, new("This module has no `state` block") { Help = "Add a `state { ... }` block, or name the struct that is meant." }, Stand(s.Span, ""));
            return null;
        }
        var fields = IsFields(left);
        Expr own = new OwnState(new Ty.Ref(state)), at = own;
        var first = new List<Statement>();
        if (!fields) {
            if (left.Kind == SyntaxKind.Name && Find(left.Text) is null) {
                Error("N001", left.Span, new($"Cannot find `{left.Text}` in this scope") { Name = left.Text, Help = Instead() }, Stand(s.Span, ""));
                return null;
            }
            if (Storing(s.Span, () => Unwrapped(() => BindPlace(left, null))) is not { Type.IsUnknown: false } place) {
                return null;
            }
            if (place is not MemoryRead { Only: false } there || place.Type != state) {
                Error("T001", left.Span, new($"`State()` is the whole state of `{module.Name}`, and {Quoted(left.Text, "this")} is not") {
                    Help = Instead(),
                }, Stand(s.Span, ""));
                return null;
            }
            (var store, at) = Keep(new Retyped(Ty.Ptr, there.At));
            first.Add(store);
            own = new Retyped(new Ty.Ref(state), at);
        }
        if (module.Raw) {
            Error("T026", right.Span, new("The state of a `raw` module cannot be started over") { Help = "Assign its fields." }, Stand(s.Span, ""));
            return null;
        }
        if (module.State is not { } layout) {
            wrongs++;  // Something else in the module is wrong, and that is said there. This body lacks a line, so it must not be kept.
            return null;
        }
        var after = new List<Func<IEnumerable<Statement>>>();
        var offsets = Measure.Struct(layout.Root, layout.Rule).Offsets;
        var given = new HashSet<int>();
        var wrong = wrongs;
        if (!Members(right, state, (a, i) => !given.Contains(i), (a, i) => {
            given.Add(i);
            Give(a, module.Fields.First(f => f.Variable.Name == state.Members[i].Name).Variable);
        }) || wrongs != wrong) {
            return null;
        }
        var over = Again(layout, state);
        current.Calls.Add((over, right.Span));
        if (fields) {
            FieldsEnd(flow);
        }
        first.Add(new Do(Told(new Invoke(new Callee.Local(over), new[] { own }), right)));
        first.AddRange(after.SelectMany(write => write()));
        return new Do(new Sequence(first.ToArray(), Constant(Ty.U32, 0)));

        void Give(Argument a, Variable field) {
            if (ScriptSymbol.Is(field.Type)) {
                NotWritten(field.Name, a.Value, Stand(right.Span, "State()"));
            } else if (field.Type is Ty.Population) {
                Error("T048", a.Value.Span, new($"`{field.Name}` starts without members") { Help = $"Add them after this line, with `{field.Name}.add(...)`." }, Stand(right.Span, "State()"));
            } else if (fields && !field.Type.InPlace) {
                var value = Unwrapped(() => Fit(a.Value, field.Type));
                if (value.Type.IsUnknown) return;
                var (keep, kept) = Keep(value);
                first.Add(keep);
                after.Add(() => [Written(Whole(field), kept)]);
            } else if (Started(a.Value, field.Type, first) is { } writes) {
                after.Add(() => writes(fields ? new StateAddress(field) : Past(at, offsets[field.Index])));
            }
        }
    }

    /// <summary>How the state is started over from here.</summary>
    string Instead() => where == Where.Tick ? "Write `state = State()`." : "Take a parameter `own: &State`, and write `own = State()`.";

    /// <summary>
    /// Returns the function that puts a state back to what the module declares. Scripts stop, since they begin as zeros. A population loses its members and
    /// keeps its number and its generations, so that a name from before leads to nobody and one of another instance stays apart.
    /// </summary>
    FunctionSymbol Again(LayoutDescriptor layout, Ty.Record state) {
        Did(new KeptBody.Deed.Restarted());
        if (again is not null) {
            return again;
        }
        var own = new Variable("own", new Ty.Ref(state), VariableKind.Parameter, default);
        var f = again = new FunctionSymbol($"state{FunctionSymbol.Made}again", module.Syntax) { Effect = Effect.Sim };
        f.Parameters.Add(own);
        var outer = current;
        current = f;
        Expr self = new Retyped(Ty.Ptr, new Read(Whole(own)));
        var (body, offsets, from) = (new List<Statement>(), Measure.Struct(layout.Root, layout.Rule).Offsets, 0);
        for (var i = 0; i < offsets.Length; i++) {
            var type = module.Fields[i].Variable.Type;
            // The clock tells a pass the tick, and is none of what the author declares.
            if (type is Ty.Population || module.Fields[i].Variable.Name == Scripts.Clock) {
                Fill(from, offsets[i]);
                from = offsets[i] + (int)Bytes(type);
            }
            if (type is Ty.Population p) {
                body.Add(new Do(Emptied(module.Syntax, new MemoryRead(p, Past(self, offsets[i])) { Viewed = true }, p)) { Overwrites = p });
            }
        }
        Fill(from, layout.Size);
        f.Body = body.ToArray();
        current = outer;
        module.Functions.Add(f);
        return f;

        // Writes the bytes from `low` up to `high` as they begin.
        void Fill(int low, int high) {
            if (low >= high) return;
            var (at, image) = (Past(self, low), layout.Defaults.AsSpan(low, high - low).ToArray());
            body.AddRange(Zeroed(at, image.Length));
            var words = Words(0, image.Length, sizeof(ulong)).Where(w => image.AsSpan((int)w.At, (int)Bytes(w.Type)).ContainsAnyExcept((byte)0)).ToList();
            if (words.Count > MostSingly) {
                var (start, end) = ((int)words[0].At, image.Length & ~(sizeof(ulong) - 1));
                var values = Enumerable.Range(0, (end - start) / sizeof(ulong)).Select(k => (UInt128)BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(start + (k * sizeof(ulong))))).ToArray();
                var table = new Table($"{f.Name}{FunctionSymbol.Made}{low}", PType.Of(Kind.U64), values);
                module.Tables.Add(table);
                var turn = new Variable("i", Ty.U32, VariableKind.Local, default);
                var nth = new Read(Whole(turn)) { Range = new(0, values.Length - 1) };
                body.Add(new Count(turn, Constant(Ty.U32, 0), Constant(Ty.U32, values.Length), values.Length, new Statement[] {
                    new MemoryWrite(Ty.U64, new Advance(Past(at, start), nth, sizeof(ulong)), new TableRead(Ty.U64, table.Name, nth)),
                }));
                words.RemoveAll(w => w.At < end);
            }
            body.AddRange(words.Select(w => {
                Span<byte> bits = stackalloc byte[16];
                image.AsSpan((int)w.At, (int)Bytes(w.Type)).CopyTo(bits);
                return new MemoryWrite(w.Type, Past(at, w.At), new Literal(w.Type, new[] { BinaryPrimitives.ReadUInt128LittleEndian(bits) }) { Range = Range.Exactly(BinaryPrimitives.ReadUInt128LittleEndian(bits)) });
            }));
        }
    }
}
