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
    /// Allocates and initializes a module state in a local stack buffer with defaults, seeded random streams, and <c>begin</c> (when it needs no owner inputs).
    /// </summary>
    Expr Beginning(Syntax s, Syntax first, string of) {
        var own = of == "";
        if (own && OwnState() is null) {
            return Bad("T026", first.Span, "This module has no `state` block", Stand(s.Span, "0"));
        }
        if (!showing) {
            return Bad("T026", first.Span, own ? new("Cannot construct `State` outside an `example` block") { Help = "Take a state parameter instead, for example `own: &State`." }
                : new($"Cannot construct `{of}.State` outside an `example` block") { Help = $"Declare an owner input instead: `input {of.ToLowerInvariant()}: {of}`." }, Stand(s.Span, "0"));
        }
        if (module.Raw) {
            return Bad("T026", first.Span, "Cannot construct state for a `raw` module in an example", Stand(s.Span, "0"));
        }
        if (!own && doors.To(of) is { IsOwner: false }) {
            return Bad("T036", first.Span, new($"Module `{of}` cannot be used as an owner input") { Note = $"Module `{of}` exports neither its state nor a function taking `&State`." }, Stand(s.Span, "0"));
        }
        Doors.Start? start = own ? module.State is { } mine ? new(mine, [.. module.Inputs.Select(i => (i.Name, i.Type))], [.. module.Numbers.Select(n => (n.Variable.Name, n.Start is not null))], module.Begin) : null : doors.Begins(of);
        if (start is not { } from) {
            return own || doors.Has(of) && interfaces?.ContainsKey(of) != true && !doors.Keeps(of) ? UnknownValue
                : Bad("X002", first.Span, new($"Cannot construct state for `{of}` in an example") { Note = doors.Keeps(of) ? $"`{of}` is a `raw` module or calls one, and examples cannot run raw code." : $"`{of}` is an interface whose implementing module is chosen by the plan." }, Stand(s.Span, "0"));
        }
        if (from.State.Size > 1 << 20) {
            return Bad("R008", first.Span, new($"State size {from.State.Size} bytes exceeds the stack buffer limit of 1,048,576 bytes"), Stand(s.Span, "0"));
        }
        if (from.Begin is { } begins && WithoutDefault(own ? module.Name : of, from.Numbers, begins.Syntax, s.Span) is { } no) {
            return no;
        }
        var asks = from.Begin is { } b ? from.Inputs.Where(i => i.Type is Ty.Owner && Reads(b.Syntax, i.Name)).ToList() : [];
        var later = own && Calls(current.Syntax, "begin");
        if (asks.Count > 0 && !later) {
            var one = asks[0];
            diagnostics.Remark("X005", source, s.Span, own
                ? new($"State initialized with defaults only; `begin` was not run") { Note = $"`begin` reads owner input `{one.Name}`.", Help = $"Initialize {string.Join(", ", asks.Select(a => $"`let {a.Name} = stack({((Ty.Owner)a.Type).Module}.State)`"))}, then call `begin({string.Join(", ", asks.Select(a => $"{a.Name} = &{a.Name}").Prepend("own = &own"))})`." }
                : new($"`{of}.State` initialized with defaults only; `{of}.begin` was not run") { Note = $"`{of}.begin` reads owner input `{one.Name}`, which only a world supplies." });
        }
        var make = Begun(of, from, from.Begin is not null && asks.Count == 0 && !later);
        current.Calls.Add((make, s.Span));
        var (store, at) = Keep(new Buffer(Math.Max(8, from.State.Size)));
        return new Sequence(new[] { store, new Do(new Invoke(new Callee.Local(make), new Expr[] { at })) }, new Retyped(own ? new Ty.Ref(OwnState()!) : new Ty.Owner(of), at));
    }

    /// <summary>Returns an error if code read by an example references a module input number without a default value.</summary>
    Expr? WithoutDefault(string of, IReadOnlyList<(string Name, bool HasDefault)> numbers, Syntax code, Span span) =>
        numbers.FirstOrDefault(n => !n.HasDefault && Reads(code, n.Name)).Name is not { } name ? null
            : Bad("T018", span, new($"Input `{name}` of `{of}` has no default value") { Note = "Examples run without a world to supply input numbers.", Help = $"Declare a default value: `input {name}: <type> = <value>`." }, Stand(span, "0"));

    FunctionSymbol Begun(string of, Doors.Start start, bool begins) {
        if (begun.TryGetValue((of, begins), out var known)) {
            return known;
        }
        var name = $"{(of == "" ? "state" : of)}{FunctionSymbol.Made}{(begins ? "begun" : "kept")}";
        var f = begun[(of, begins)] = new FunctionSymbol(name, module.Syntax) { Effect = Effect.Sim };
        var at = new Variable("at", Ty.Ptr, VariableKind.Parameter, default);
        f.Parameters.Add(at);
        var body = new List<Statement>();
        var image = new byte[(start.State.Size + 7) / 8 * 8];
        start.State.Defaults.CopyTo(image, 0);
        foreach (var (path, to) in Arena.Streams(start.State)) {
            var stream = Pcg32.SeedField(Digest.Of("example"u8), of == "" ? module.Name : of, path);
            BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(to), stream.State);
            BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(to + 8), stream.Inc);
        }
        var words = MemoryMarshal.Cast<byte, ulong>(image).ToArray();
        if (Array.FindLastIndex(words, w => w != 0) + 1 is > 0 and var count) {
            var table = new Table($"{name}{FunctionSymbol.Made}defaults", PType.Of(Kind.U64), words.Take(count).Select(w => (UInt128)w).ToArray());
            module.Tables.Add(table);
            var i = new Variable("i", Ty.U32, VariableKind.Local, default);
            var nth = new Read(Whole(i)) { Range = new(0, count - 1) };
            body.Add(new Count(i, Constant(Ty.U32, 0), Constant(Ty.U32, count), count, new Statement[] {
                new MemoryWrite(Ty.U64, new Advance(new Read(Whole(at)), nth, 8), new TableRead(Ty.U64, table.Name, nth)),
            }));
        }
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
            body.Add(new Do(new Invoke(callee, new[] { new Read(Whole(at)), Env(start.Inputs, new Dictionary<string, Expr>(), body) })));
        }
        f.Body = body.ToArray();
        module.Functions.Add(f);
        return f;
    }

    /// <summary>Builds the input environment block passed to a tick, zero-filling omitted inputs.</summary>
    Expr Env(IReadOnlyList<(string Name, Ty Type)> inputs, IReadOnlyDictionary<string, Expr> given, List<Statement> first) {
        static int Room(Ty t) => t is Ty.Owner ? 8 : Math.Max(8, Measure.Of(t.InMemory(), LayoutRule.State).Size);
        Expr Kept(Expr e) {
            (var store, var name) = Keep(e);
            first.Add(store);
            return name;
        }
        var env = Kept(new Buffer(24 + 8 * inputs.Count));
        var rest = inputs.Where(i => !given.ContainsKey(i.Name)).Select(i => Room(i.Type)).DefaultIfEmpty().Max() is > 0 and var most ? Kept(new Buffer(most)) : null;
        first.Add(new MemoryWrite(Ty.U32, Past(env, 16), Constant(Ty.U32, inputs.Count)));
        foreach (var (input, i) in inputs.Select((x, i) => (x, i))) {
            var at = rest!;
            if (given.TryGetValue(input.Name, out var value)) {
                if (value.Type == Ty.Ptr) {
                    at = value;
                } else {
                    at = Kept(new Buffer(Room(input.Type)));
                    first.Add(new MemoryWrite(input.Type, at, value));
                }
            }
            first.Add(new MemoryWrite(Ty.Ptr, Past(env, 24 + 8 * i), at));
        }
        return env;
    }

    /// <summary>Checks an example call to the module's own <c>tick</c> or <c>begin</c> block with named arguments.</summary>
    Expr Played(Syntax s, string name) {
        if ((name == "tick" ? module.Tick : module.Begin) is not { } f) {
            return Bad("N001", s.Nodes[0].Span, $"This module has no `{name}` block", Stand(s.Span, ""));
        }
        if (module.Raw) {
            return Bad("T026", s.Nodes[0].Span, $"Cannot call `{name}` of a `raw` module in an example", Stand(s.Span, ""));
        }
        var (args, bad) = (ArgumentsOf(s), false);
        string[] all = ["own", .. module.Inputs.Select(i => i.Name)];
        foreach (var a in args) {
            var problem = a.Name is null ? $"name this argument of '{name}': own for the state, or an input"
                : !all.Contains(a.Name) ? $"'{name}' has no '{a.Name}'; it takes {string.Join(", ", all)}"
                : args.First(b => b.Name == a.Name).Node.Span != a.Node.Span ? $"'{a.Name}' is given twice" : null;
            if (problem is not null) {
                Error("T033", a.Node.Span, a.Name is null ? new($"Missing argument name in call to `{name}`") { Help = "Use `own = &own` for state, or name an input." }
                    : !all.Contains(a.Name) ? new($"`{name}` has no parameter `{a.Name}`") { Note = $"Valid parameters are {string.Join(", ", all.Select(n => $"`{n}`"))}." }
                    : new($"Argument `{a.Name}` is given twice in call to `{name}`") { Places = args.First(b => b.Name == a.Name).Node.Span.Length > 0 ? [(args.First(b => b.Name == a.Name).Node.Span, "first given here")] : [], Help = problem.Length < 0 ? problem : null }, Stand(a.Node.Span, "own = &own"));
                bad = true;
            }
        }
        if (bad || !ByName(s, name, all.Where(n => args.Any(a => a.Name == n)).ToArray())) {
            return UnknownValue;
        }
        if (args.All(a => a.Name != "own")) {
            return Bad("T018", s.Span, new($"Call to `{name}` is missing required argument `own`") { Help = $"Declare `let own = stack(State)` and call `{name}(own = &own)`." }, Stand(s.Span, ""));
        }
        if (OwnState() is not { } state) {
            return Bad("T026", s.Span, "This module has no `state` block", Stand(s.Span, ""));
        }
        var given = new Dictionary<string, Expr>(StringComparer.Ordinal);
        var first = new List<Statement>();
        var own = Coerce(Bind(args[0].Value, new Ty.Ref(state)), new Ty.Ref(state), args[0].Value.Span);
        bad = own.Type.IsUnknown;
        foreach (var a in args.Skip(1)) {
            var input = module.Inputs.First(i => i.Name == a.Name);
            var value = Put(a.Value, input.Type);
            bad |= value.Type.IsUnknown;
            given[input.Name] = value;
        }
        foreach (var i in module.Inputs.Where(i => i.Type is Ty.Owner && !given.ContainsKey(i.Name) && Reads(f.Syntax, i.Name))) {
            var owner = ((Ty.Owner)i.Type).Module;
            return Bad("T018", s.Span, new($"Call to `{name}` is missing owner input `{i.Name}`") { Note = $"`{name}` reads `{i.Name}`.", Help = $"Declare `let {i.Name} = stack({owner}.State)` and pass `{i.Name} = &{i.Name}`." }, Stand(s.Span, ""));
        }
        if (WithoutDefault(module.Name, [.. module.Numbers.Select(n => (n.Variable.Name, n.Start is not null))], f.Syntax, s.Span) is { } no) {
            return no;
        }
        if (bad) {
            return UnknownValue;
        }
        current.Calls.Add((f, s.Span));
        var (kept, at) = Keep(new Retyped(Ty.Ptr, own));
        first.Add(kept);
        var env = Env([.. module.Inputs.Select(i => (i.Name, i.Type))], given, first);
        // The state pointer is opaque, so conservatively invalidate tracked memory locations.
        flow.Wrote();
        return new Sequence(first.ToArray(), Told(new Invoke(new Callee.Local(f), new Expr[] { at, env }) { Writes = state }, s));

        // Pass seat structs by value; pass arrays and owner states by address.
        Expr Put(Syntax value, Ty type) {
            if (type is Ty.Owner o) {
                var inner = value is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand } ? value.Nodes[0] : value;
                var bound = Bind(inner, null);
                return bound.Type.IsUnknown ? UnknownValue : bound.Type == o && inner != value ? Held(bound)
                    : Bad("T036", value.Span, bound.Type == o ? new($"Expected `&{o.Module}`, but `{inner.Text}` is `{o.Module}`") { Help = $"Write `&` before `{inner.Text}` to pass it by reference." }
                        : new($"Owner input expects `&{o.Module}`") { Help = $"Declare `let {o.Module.ToLowerInvariant()} = stack({o.Module}.State)` and pass `&{o.Module.ToLowerInvariant()}`." },
                        bound.Type == o ? Insert(value.Span.Start, "&") : Stand(value.Span, "0"));
            }
            if (type is Ty.Array many) {
                var view = new Ty.View(many.Element, false, (uint)many.Count);
                return See(Coerce(Bind(value, view), view, value.Span)) is { } seen ? Held(After(seen.First, seen.At)) : UnknownValue;
            }
            return type.IsUnknown ? UnknownValue : Coerce(Bind(value, type), type, value.Span);
        }
        Expr Held(Expr e) {
            var (store, at) = Keep(new Retyped(Ty.Ptr, e));
            first.Add(store);
            return at;
        }
    }
}
