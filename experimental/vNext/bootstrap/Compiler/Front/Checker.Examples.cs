using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks memory operations inside <c>example</c> blocks, including <c>stack(State)</c> initialization and direct
/// calls to <c>tick</c> and <c>begin</c>.
/// </summary>
public sealed partial class Checker {
    /// <summary>Cached helper functions that initialize a zeroed buffer to a module's initial state, with or without running <c>begin</c>.</summary>
    readonly Dictionary<(string Module, bool Begins), FunctionSymbol> begun = [];

    static bool Reads(Syntax of, string name) => of.Kind == SyntaxKind.Name && of.Text == name || of.Nodes.Any(n => Reads(n, name));
    static bool Calls(Syntax of, string name) => of.Kind == SyntaxKind.Invoke && of.Nodes[0] is { Kind: SyntaxKind.Name } f && f.Text == name || of.Nodes.Any(n => Calls(n, name));

    /// <summary>Returns the module name whose <c>State</c> is passed to <c>stack(...)</c> (empty for the current module), or null otherwise.</summary>
    string? StateOf(Syntax s) => s is { Kind: SyntaxKind.Name, Text: "State" } && !module.Declarations.ContainsKey("State") ? ""
        : !module.Raw && s is { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Name } of] } && s.Token(TokenKind.Name) is { } n && s.TextOf(n) == "State" && IsImport(of.Text) && doors.To(of.Text) is { } door && (door.IsOwner || door.Type("State") is null) ? of.Text : null;

    /// <summary>
    /// Initializes stack storage with defaults. Runs <c>begin</c> with inputs at rest unless it needs an owner or the example calls it explicitly.
    /// </summary>
    Expr Beginning(Syntax s, Syntax first, string of) {
        var own = of == "";
        if (own && OwnState() is null) {
            return Bad("T026", first.Span, new("This module has no `state` block") { Help = "Add a `state { ... }` block before using `stack(State)`." }, Stand(s.Span, "0"));
        }
        if (!showing) {
            return Bad("T026", first.Span, own ? new("Cannot construct `State` outside an `example` block") { Help = "Take a state parameter instead, such as `own: &State`." }
                : new($"Cannot construct `{of}.State` outside an `example` block") { Help = $"Use an owner input to access `{of}` in a tick." }, Stand(s.Span, "0"));
        }
        if (module.Raw) {
            return Bad("T026", first.Span, "Cannot construct state for a `raw` module in an example", Stand(s.Span, "0"));
        }
        if (!own && doors.To(of) is { IsOwner: false }) {
            return Bad("T036", first.Span, new($"Module `{of}` cannot be used as an owner input") { Note = $"Module `{of}` exports neither its state nor a function taking `&State` first.", Help = $"Export `state` or a function taking `&State` as its first parameter in `{of}`." }, Stand(s.Span, "0"));
        }
        if (StartOf(of) is not { } from) {
            return own || doors.Has(of) && interfaces?.ContainsKey(of) != true && !doors.Keeps(of) ? UnknownValue
                : Bad("X002", first.Span, new($"Cannot construct state for `{of}` in an example") { Note = doors.Keeps(of) ? $"`{of}` keeps its implementation behind an interface." : $"`{of}` has no available initialization code." }, Stand(s.Span, "0"));
        }
        if (!own) Noted(first.Token(TokenKind.Name)!.Value.Span, of, "State", null, Uses.Types);
        if (from.State.Size > 1 << 20) {
            return Bad("R008", first.Span, new($"State size ({from.State.Size} bytes) exceeds the 1048576-byte stack buffer limit") { Help = "Reduce the module's state size to initialize it in an example." }, Stand(s.Span, "0"));
        }
        if (from.Begin is { } begins && WithoutDefault(own ? module.Name : of, from.Numbers, begins.Syntax, s.Span) is { } no) {
            return no;
        }
        var asks = from.Begin is { } b ? from.Inputs.Where(i => i.Type is Ty.Owner && Reads(b.Syntax, i.Name)).ToList() : [];
        var later = own && Calls(current.Syntax, "begin");
        if (asks.Count > 0 && !later) {
            var one = asks[0];
            diagnostics.Remark("X005", source, s.Span, own
                ? new($"`stack(State)` skips `begin` because `begin` needs an owner input") { Note = $"`begin` reads owner input `{one.Name}`.", Help = $"Initialize {string.Join(", ", asks.Select(a => $"`let {a.Name} = stack({((Ty.Owner)a.Type).Module}.State)`"))}, then call `begin({string.Join(", ", asks.Select(a => $"{a.Name} = &{a.Name}").Prepend("own = &own"))})`." }
                : new($"`stack({of}.State)` skips `{of}.begin` because `{of}.begin` needs an owner input") { Note = $"`{of}.begin` reads owner input `{one.Name}`, which only a world supplies." });
        }
        var make = Begun(of, from, from.Begin is not null && asks.Count == 0 && !later);
        current.Calls.Add((make, s.Span));
        var (store, at) = Keep(new Buffer(Math.Max(8, from.State.Size)));
        return new Sequence(new[] { store, new Do(new Invoke(new Callee.Local(make), new Expr[] { at })) }, new Retyped(own ? new Ty.Ref(OwnState()!) : new Ty.Owner(of), at));
    }

    /// <summary>Returns what fills a buffer with the first state of this module (an empty name) or of another one, or null if it is not known.</summary>
    Doors.Start? StartOf(string of) => of != "" ? doors.Begins(of)
        : module.State is { } mine ? new(mine, [.. module.Inputs.Select(i => (i.Name, i.Type))], [.. module.Numbers.Select(n => (n.Variable.Name, n.Start is not null))], module.Begin) : null;

    /// <summary>Returns an error if code read by an example references a module input number without a default value.</summary>
    Expr? WithoutDefault(string of, IReadOnlyList<(string Name, bool HasDefault)> numbers, Syntax code, Span span) =>
        numbers.FirstOrDefault(n => !n.HasDefault && Reads(code, n.Name)).Name is not { } name ? null
            : Bad("T018", span, new($"Input `{name}` of `{of}` has no default value") { Note = "Examples run without a world to supply number inputs.", Help = $"Add a default value, such as `input {name}: <type> = <value>`." }, Stand(span, "0"));

    FunctionSymbol Begun(string of, Doors.Start start, bool begins) {
        Did(new KeptBody.Deed.Begun(of, begins));
        if (begun.TryGetValue((of, begins), out var known)) {
            return known;
        }
        var name = $"{(of == "" ? "state" : of)}{Pir.Function.Made}{(begins ? "begun" : "kept")}";
        var f = begun[(of, begins)] = new FunctionSymbol(name, module.Syntax) { Effect = Effect.Sim };
        var at = new Variable("at", Ty.Ptr, VariableKind.Parameter, default);
        f.Parameters.Add(at);
        var body = new List<Statement>();
        var image = new byte[(start.State.Size + 7) / 8 * 8];
        start.State.Defaults.CopyTo(image, 0);
        var words = MemoryMarshal.Cast<byte, ulong>(image).ToArray();
        if (Array.FindLastIndex(words, w => w != 0) + 1 is > 0 and var count) {
            var table = new Table($"{name}{Pir.Function.Made}defaults", PType.Of(Kind.U64), words.Take(count).Select(w => (UInt128)w).ToArray());
            module.Tables.Add(table);
            var i = new Variable("i", Ty.U32, VariableKind.Local, default);
            var nth = new Read(Whole(i)) { Range = new(0, count - 1) };
            body.Add(new Count(i, Constant(Ty.U32, 0), Constant(Ty.U32, count), count, new Statement[] {
                new MemoryWrite(Ty.U64, new Advance(new Read(Whole(at)), nth, 8), new TableRead(Ty.U64, table.Name, nth)),
            }));
        }
        body.AddRange(Numbered(new Read(Whole(at)), start.State.Root, Constant(Ty.U32, 0)));
        if (begins) {
            Callee callee;
            if (of == "") {
                f.Calls.Add((module.Begin!, module.Begin!.Syntax.Span));
                callee = new Callee.Local(module.Begin);
            } else {
                var symbol = new ExternalSymbol($"{of}.begin", Convention.Puck, of, "begin", null, new Ty[] { Ty.Ptr, Ty.Ptr }, Ty.None, false, Effect.Sim, default);
                Use(symbol);
                callee = new Callee.Outside(symbol);
            }
            body.Add(new Do(new Invoke(callee, new[] { new Read(Whole(at)), Env(start.Inputs, new Dictionary<string, Expr>(), body, of == "" ? module.Name : of, Constant(Ty.U64, 1)) })));
        }
        f.Body = body.ToArray();
        module.Functions.Add(f);
        return f;
    }

    /// <summary>Gives the populations in a value of <paramref name="type"/> their numbers, from <paramref name="first"/> on. A world makes them of its instances (<c>spec/layout.md §3</c>).</summary>
    static IEnumerable<Statement> Numbered(Expr at, LType type, Expr first) {
        static Expr More(Expr a, Expr b) => new Operate(Ty.U32, Arith.Add, Mode.Wrap, a, b) { Range = Range.Of(PType.U32) };
        switch (type) {
            case PoolType p:
                // In the upper half of 64 bits, as a world numbers its static pools.
                return [new MemoryWrite(Ty.U64, Past(at, Measure.Number(p, LayoutRule.State)), new Operate(Ty.U64, Arith.Shl, Mode.Wrap, new Cast(Ty.U64, ConvertOp.Convert, first) { Range = new(0, uint.MaxValue) }, Constant(Ty.U64, 32)) { Range = Range.Of(PType.Of(Kind.U64)) })];
            case StructType st: {
                var (code, before) = (new List<Statement>(), 0);
                foreach (var (f, offset) in st.Fields.Zip(Measure.Struct(st, LayoutRule.State).Offsets)) {
                    if (Measure.Pools(f.Type, LayoutRule.State).Count() is > 0 and var many) {
                        code.AddRange(Numbered(Past(at, offset), f.Type, before == 0 ? first : More(first, Constant(Ty.U32, before))));
                        before += many;
                    }
                }
                return code;
            }
            case ArrayType a when Measure.Pools(a.Element, LayoutRule.State).Count() is > 0 and var each: {
                var (size, align) = Measure.Of(a.Element, LayoutRule.State);
                var i = new Variable("i", Ty.U32, VariableKind.Local, default);
                var nth = new Read(Whole(i)) { Range = new(0, a.Count - 1) };
                var number = More(first, new Operate(Ty.U32, Arith.Mul, Mode.Wrap, nth, Constant(Ty.U32, each)) { Range = Range.Of(PType.U32) });
                return [new Count(i, Constant(Ty.U32, 0), Constant(Ty.U32, a.Count), a.Count, Numbered(new Advance(at, nth, Measure.Round(size, align)), a.Element, number).ToArray())];
            }
            default:
                return [];
        }
    }

    /// <summary>Builds the <c>TickEnv</c> for a <c>tick</c> or <c>begin</c> call (spec/abi.md §1) in the example world. Omitted inputs share one zeroed buffer.</summary>
    /// <param name="instance">Instance name whose random-draw identity the <c>TickEnv</c> carries (spec/arithmetic.md §4).</param>
    /// <param name="tick">Tick number used for random draws.</param>
    Expr Env(IReadOnlyList<(string Name, Ty Type)> inputs, IReadOnlyDictionary<string, Expr> given, List<Statement> first, string instance, Expr tick) {
        static int Room(Ty t) => t is Ty.Owner ? 8 : Math.Max(8, Measure.Of(t.InMemory(), LayoutRule.State).Size);
        Expr Kept(Expr e) {
            (var store, var name) = Keep(e);
            first.Add(store);
            return name;
        }
        var env = Kept(new Buffer(40 + 8 * inputs.Count));
        var rest = inputs.Where(i => !given.ContainsKey(i.Name)).Select(i => Room(i.Type)).DefaultIfEmpty().Max() is > 0 and var most ? Kept(new Buffer(most)) : null;
        first.Add(new MemoryWrite(Ty.U64, env, tick));
        var (d0, d1, d2) = Philox.Instance(Philox.ExampleWorld.Bytes, instance);
        first.Add(new MemoryWrite(Ty.U32, Past(env, 16), Constant(Ty.U32, d0)));
        first.Add(new MemoryWrite(Ty.U32, Past(env, 20), Constant(Ty.U32, d1)));
        first.Add(new MemoryWrite(Ty.U32, Past(env, 24), Constant(Ty.U32, d2)));
        first.Add(new MemoryWrite(Ty.U32, Past(env, 32), Constant(Ty.U32, inputs.Count)));
        foreach (var (input, i) in inputs.Select((x, i) => (x, i))) {
            var at = rest!;
            if (given.TryGetValue(input.Name, out var value)) {
                if (value.Type == Ty.Ptr) {
                    at = value;
                } else {
                    at = Kept(new Buffer(Room(input.Type)));
                    first.Add(new MemoryWrite(input.Type, at, value));
                }
            } else if (input.Type.Asking is not null) {
                at = Kept(new Buffer(Room(input.Type)));  // A question is written here, so no other input can share it.
            }
            first.Add(new MemoryWrite(Ty.Ptr, Past(env, 40 + 8 * i), at));
        }
        return env;
    }

    /// <summary>Tick number for the next <c>tick</c> call in this example (starting at 1), or null before the first call.</summary>
    Variable? ticks;

    /// <summary>The blocks that a call of <c>tick</c> or <c>begin</c> runs. A tick goes on with the scripts.</summary>
    IEnumerable<Syntax> Played(string name) => name == "tick" ? module.Syntax.Nodes.Where(n => n.Kind is SyntaxKind.Tick or SyntaxKind.Script) : module.Syntax.All(SyntaxKind.Begin);

    /// <summary>Checks an example call to the module's own <c>tick</c> or <c>begin</c> block with named arguments.</summary>
    Expr Played(Syntax s, string name) {
        if ((name == "tick" ? module.Tick : module.Begin) is not { } f) {
            return Bad("N001", s.Nodes[0].Span, new($"This module has no `{name}` block") { Help = $"Define a `{name}` block before calling `{name}` in an example." }, Stand(s.Span, ""));
        }
        if (module.Raw) {
            return Bad("T026", s.Nodes[0].Span, $"Cannot call `{name}` of a `raw` module in an example", Stand(s.Span, ""));
        }
        var (args, bad) = (ArgumentsOf(s), false);
        string[] all = ["own", .. module.Inputs.Select(i => i.Name)];
        foreach (var a in args) {
            var problem = a.Name is null ? $"Missing argument name in call to `{name}`"
                : !all.Contains(a.Name) ? $"`{name}` has no parameter `{a.Name}`"
                : args.First(b => b.Name == a.Name).Node.Span != a.Node.Span ? $"Argument `{a.Name}` is given twice in call to `{name}`" : null;
            if (problem is not null) {
                Error("T033", a.Node.Span, a.Name is null ? new(problem) { Help = "Use `own = &own` for state, or name an input." }
                    : !all.Contains(a.Name) ? new(problem) { Note = $"Valid parameters are {string.Join(", ", all.Select(n => $"`{n}`"))}." }
                    : new(problem) { Places = args.First(b => b.Name == a.Name).Node.Span.Length > 0 ? [(args.First(b => b.Name == a.Name).Node.Span, "first given here")] : [] }, Stand(a.Node.Span, "own = &own"));
                bad = true;
            }
        }
        if (bad || !ByName(s, name, all.Where(n => args.Any(a => a.Name == n)).ToArray(), turns: false)) {
            return UnknownValue;
        }
        if (args.All(a => a.Name != "own")) {
            return Bad("T018", s.Span, new($"Call to `{name}` is missing required argument `own`") { Help = $"Declare `let own = stack(State)` and pass `own = &own` first." }, Stand(s.Span, ""));
        }
        if (OwnState() is not { } state) {
            return Bad("T026", s.Span, new("This module has no `state` block") { Help = "Add a `state { ... }` block to the module." }, Stand(s.Span, ""));
        }
        var given = new Dictionary<string, Expr>(StringComparer.Ordinal);
        var first = new List<Statement>();
        var own = Fit(args[0].Value, new Ty.Ref(state));
        bad = own.Type.IsUnknown;
        foreach (var a in args.Skip(1)) {
            var input = module.Inputs.First(i => i.Name == a.Name);
            var value = Put(a.Value, input.Type);
            bad |= value.Type.IsUnknown;
            given[input.Name] = value;
        }
        foreach (var i in module.Inputs.Where(i => i.Type is Ty.Owner && !given.ContainsKey(i.Name) && Played(name).Any(b => Reads(b, i.Name)))) {
            var owner = ((Ty.Owner)i.Type).Module;
            return Bad("T018", s.Span, new($"Call to `{name}` is missing owner input `{i.Name}`") { Note = $"`{name}` reads `{i.Name}`.", Help = $"Declare `let {i.Name} = stack({owner}.State)` and pass `{i.Name} = &{i.Name}`." }, Stand(s.Span, ""));
        }
        foreach (var b in Played(name)) {
            if (WithoutDefault(module.Name, [.. module.Numbers.Select(n => (n.Variable.Name, n.Start is not null))], b, s.Span) is { } no) {
                return no;
            }
        }
        if (bad) {
            return UnknownValue;
        }
        current.Calls.Add((f, s.Span));
        var (kept, at) = Keep(new Retyped(Ty.Ptr, own));
        first.Add(kept);
        // `begin` runs at tick 1; successive `tick` calls run at ticks 1, 2, 3, and so on (spec/lang.md §4).
        Expr tick = Constant(Ty.U64, 1);
        if (name == "tick") {
            ticks ??= new Variable($"tick{Pir.Function.Made}", Ty.U64, VariableKind.Local, current.Syntax.Span) { Mutable = true };
            (var now, tick) = Keep(new Read(Whole(ticks)));
            first.Add(now);
            first.Add(new Store(Whole(ticks), new Operate(Ty.U64, Arith.Add, Mode.Wrap, tick, Constant(Ty.U64, 1))));
        }
        var env = Env([.. module.Inputs.Select(i => (i.Name, i.Type))], given, first, module.Name, tick);
        // The state pointer is opaque, so invalidate all tracked memory locations conservatively.
        flow.Wrote();
        return new Sequence(first.ToArray(), Told(new Invoke(new Callee.Local(f), new Expr[] { at, env }) { Writes = state }, s));

        // Pass seat structs by value; pass arrays and owner states by address.
        Expr Put(Syntax value, Ty type) {
            if (type is Ty.Owner o) {
                var inner = value is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand } ? value.Nodes[0] : value;
                var bound = Bind(inner, null);
                if (inner != value) Turned(inner, Uses.Addresses);
                return bound.Type.IsUnknown ? UnknownValue : bound.Type == o && inner != value ? Held(bound)
                    : Bad("T036", value.Span, bound.Type == o ? new($"Expected `&{o.Module}`, found `{o.Module}` for `{inner.Text}`") { Help = $"Prefix `{inner.Text}` with `&` to pass it by reference." }
                        : new($"Owner input requires `&{o.Module}`") { Help = $"Declare `let {o.Module.ToLowerInvariant()} = stack({o.Module}.State)` and pass `&{o.Module.ToLowerInvariant()}`." },
                        bound.Type == o ? StandAt(value.Span.Start, "&") : Stand(value.Span, "0"));
            }
            if (type is Ty.Record { Asks: true } line) {
                var passed = Coerce(Bind(value, new Ty.Ref(line)), new Ty.Ref(line), value.Span);
                return passed.Type.IsUnknown ? UnknownValue : Held(passed);
            }
            if (type is Ty.Enum { Optional: true, Some.Of: Ty.Array shown } maybe) {
                var (buffer, place) = Keep(new Buffer(maybe.Placed.Size));  // Zeroed, which is `none`.
                first.Add(buffer);
                if (IsNone(value) && Find("none") is null) return place;
                first.Add(new MemoryWrite(Byte, place, Constant(Byte, 1)));
                if (Copied(new MemoryRead(shown, Past(place, maybe.Placed.Room)) { Viewed = true }, value, value) is not { } copied) return UnknownValue;
                first.Add(copied);
                return place;
            }
            if (type is Ty.Array many) {
                var view = new Ty.View(many.Element, type.Asking is not null, (uint)many.Count);
                return See(Fit(value, view)) is { } seen ? Held(After(seen.First, seen.At)) : UnknownValue;
            }
            return type.IsUnknown ? UnknownValue : Fit(value, type);
        }
        Expr Held(Expr e) {
            var (store, at) = Keep(new Retyped(Ty.Ptr, e));
            first.Add(store);
            return at;
        }
    }
}
