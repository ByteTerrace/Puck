using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;
using Binding = Puck.Pir.Binding;

namespace Puck.Compiler;

/// <summary>Lowers a checked module to structured SSA PIR (Braun et al., 2013; Brandis &amp; Mössenböck, 1994).</summary>
/// <remarks>
/// Each variable maps to its current PIR values. Branches yield and loops carry outer variables marked written.
/// PIR has no early return, so a flag guards any work left to skip.
/// </remarks>
public sealed partial class Lowering {
    readonly ModuleSymbol module;
    /// <summary>Module numbers from the world, else declared defaults or <see cref="Checker.Least"/> (zero when valid).</summary>
    readonly Seq<Seq<UInt128>> numbers;

    Lowering(ModuleSymbol module, Seq<Seq<UInt128>>? given = null) => (this.module, numbers) = (module, given ?? module.Numbers.Select(n => n.Start ?? Checker.Least(n.Variable.Type)).ToArray());

    /// <summary>Maps the extra <see cref="Prove"/> observations in <see cref="Believed"/> to expressions. Null in ordinary lowering.</summary>
    Dictionary<Prove, Expr>? beliefs;
    bool explaining;

    /// <summary>Keep each source assignment visible to the interpreter, including equal and repeated writes.</summary>
    internal static Module Explained(ModuleSymbol module, Seq<Seq<UInt128>>? given) {
        var made = new Lowering(module, given) { explaining = true }.Module();
        Verifier.Verify(made);
        return made;
    }

    /// <summary>Lowers without optimization so interpreter tests can check inferred integer and fixed-point ranges (<c>spec/pir.md</c> §3.3).</summary>
    /// <remarks>Keeps unused values and disables speculation because a range can depend on its guard. Skips literals and contradictory constants.</remarks>
    public static (Module Module, IReadOnlyDictionary<Prove, Expr> Beliefs) Believed(ModuleSymbol module) {
        var l = new Lowering(module) { beliefs = new(ReferenceEqualityComparer.Instance) };
        var made = l.Module();
        Verifier.Verify(made);
        return (made, l.beliefs);
    }

    /// <summary>Lowers, optimizes, and verifies <paramref name="module"/> to PIR (CPU and shader stages).</summary>
    /// <param name="given">World-supplied module numbers, or <see langword="null"/> for defaults.</param>
    /// <param name="stages">Times lowering as <c>lower</c> and the optimizer as <c>optimize</c>, if given.</param>
    /// <param name="others">The modules that this one reaches, which the checker in Puck is shown where <see cref="Both.Mixes"/> is set.</param>
    public static Module Lower(ModuleSymbol module, Seq<Seq<UInt128>>? given = null, Stages? stages = null, IEnumerable<ModuleProduct>? others = null) {
        stages ??= new Stages();
        var made = stages.Run("lower", () => new Lowering(module, given).Module());
        if (Both.Mixes && others is not null) {
            // What the default module lacks is told by `both` itself. Nobody else sees what one with a world's numbers does.
            Action<string, string>? stays = given is null ? null : (f, why) => Both.Unmixed[$"{made.Name}.{f}"] = why;
            made = Both.Mixed(module.Syntax.Tree, module.Declared, module.Functions.Any(f => f.Test is not null), made, others, stays, stays, stays, given, module.Previous);
        }
        return Passed(made, stages);
    }

    internal static Module Passed(Module made, Stages stages) {
        made = stages.Run("optimize", () => made with { Functions = made.Functions.Select(f => cleaned.GetValue(f, Rows.Cleaned)).ToArray() });
        stages.Run("lower", () => Verifier.Verify(made));
        return made;
    }

    /// <summary>Each function without what nothing reads. A session keeps the function that it lowered from a body.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Function, Function> cleaned = [];

    /// <summary>Lowers selected functions from a module mid-check for compile-time evaluation.</summary>
    internal static Module Only(ModuleSymbol module, IReadOnlyList<FunctionSymbol> functions) {
        var l = new Lowering(module);
        return new Module(module.Name, Seq<PushBlock>.Empty, functions.SelectMany(f => l.Called(f) is var made && f.Cycle is { Counts: true } ? [made, l.Entered(f, made)] : new[] { made }).SelectMany(Beside).ToArray()) { Tables = module.Tables.ToArray(), Externals = l.Externals() };
    }

    External[] Externals() => [.. module.Externals.Select(e => new External(e.Name, e.Convention, e.Library ?? "", e.Symbol, e.Version,
        e.Parameters.SelectMany(p => p.Leaves).ToArray(), e.Result.Leaves.ToArray(), e.Variadic, e.Effect))];

    /// <summary>Lowers a checked body, or takes the PIR that <see cref="FunctionSymbol.Kept"/> holds of it, with the marks moved to where the body stands now.</summary>
    Function Of(FunctionSymbol f, Func<Lowering, FunctionSymbol, Function> lower) {
        if (f.Kept is not { } kept) {
            return lower(this, f);
        }
        // The body names the variables of the module it was checked in.
        Function There() => lower(kept.Module == module ? this : new Lowering(kept.Module, numbers) { beliefs = beliefs, explaining = explaining }, kept.Symbol);
        var made = beliefs is null && !explaining ? kept.Lowered(numbers, f.Cycle is { } cycle ? $"{cycle.Depth > 0} {cycle.Bound > 0} {string.Join(' ', cycle.Faults)} {string.Join(' ', cycle.Functions)}" : null, There) : There();
        var by = f.Syntax.Span.Start - kept.Symbol.Syntax.Span.Start;
        return by == 0 ? made : made with { Body = Moved(made.Body), Blocks = made.Blocks.Select(b => b with { Body = Moved(b.Body) }).ToArray() };
        Region Moved(Region r) => r with { Body = r.Body.Select(i => Rewrite.Map(i, v => v, v => v, Moved) with { Mark = i.Mark.At > 0 ? new(i.Mark.At + by) : i.Mark }).ToArray() };
    }

    /// <summary>A function of this module as its callers call it. Its effect follows from its callees, so a kept body does not hold it.</summary>
    Function Called(FunctionSymbol f) {
        var made = Of(f, (l, g) => g.Steps ? l.Simulation(g) : l.Plain(g, f.Cycle));
        // How deep the calls go follows from the other functions of the cycle.
        if (f.Depth > 0) made = made with { Depth = f.Depth, Counted = f.Limits!.CountsDepth, Calls = f.Cycle!.Calls };
        return made.Effect == f.Effect && made.Inbound == f.Inbound ? made : made with { Effect = f.Effect, Inbound = f.Inbound };
    }

    Module Module() {
        var all = new List<Function>();
        foreach (var simulated in new[] { module.Tick, module.Begin }.OfType<FunctionSymbol>()) {
            all.Add(Of(simulated, (l, g) => l.Simulation(g)));
        }
        foreach (var f in module.Functions) {
            all.Add(Called(f));
            if (f.Cycle is { Counts: true }) all.Add(Entered(f, all[^1]));
        }
        if (module.Migrate is { } migrate) {
            all.Add(Migration(migrate));
        }
        if (module.Entry is { } entry) {
            all.Add(Called(entry));
        }
        var pushes = new List<PushBlock>();
        foreach (var pass in module.Passes) {
            if (Pushes(pass) && pushes.Count == 0) {
                pushes.Add(module.Passes.Any(p => p.Kernel is not null) ? Work : Frame);
            }
            foreach (var (f, stage) in new[] { (pass.Kernel, Stage.Compute), (pass.Vertex, Stage.Vertex), (pass.Fragment, Stage.Fragment) }) {
                if (f is not null) {
                    all.Add(Shader(f, stage, pass));
                }
            }
        }
        return new Module(module.Name, pushes.ToArray(), all.SelectMany(Beside).ToArray()) {
            Tables = module.Tables.ToArray(),
            Cells = module.Cells.ToArray(),
            Externals = Externals(),
        };
    }

    /// <summary>Current and previous snapshot offsets in words, interpolation factor and viewport size in pixels (spec/frame.md §3).</summary>
    static readonly PushBlock Frame = new("frame", 20, new PushMember[] {
        new(0, "now", PType.U32), new(4, "before", PType.U32), new(8, "between", PType.Float32), new(12, "width", PType.Float32), new(16, "height", PType.Float32),
    });
    static readonly PushBlock Work = new("frame", 24, Frame.Members.Append(new PushMember(20, "work", PType.U32)).ToArray());
    bool Pushes(PassSymbol pass) => pass.FirstWord != 0 || pass.Kernel is not null || pass.Sized || pass.Shown(module.State).Size > 0;

    /// <summary>Byte offset of <paramref name="field"/> in the pass snapshot.</summary>
    int ShownAt(Variable field) => drawn!.Shown(module.State).Fields.First(f => (f.Input, f.Field) == (field.Of?.Index ?? -1, field.Index)).Offset;

    static Seq<Binding?> Unbound(int n) => new Binding?[n];

    /// <summary>Lowers <c>tick</c> and <c>begin</c> to update state at <c>self</c> using input pointers in <c>env</c> (spec/abi.md §1).</summary>
    Function Simulation(FunctionSymbol f) {
        var b = new Body(this, f);
        var (self, env) = (b.Parameter("self", PType.Ptr), b.Parameter("env", PType.Ptr));
        var layout = module.State;
        b.State = self;
        if (Draws(f.Body)) {
            // One load of each word at entry, so that draws of one block share it (spec/arithmetic.md §4).
            Value Word(int offset, PType type) => b.Emit(v => new Load(v, env, offset), "drawn", type);
            b.Drawing = (Word(0, PType.Of(Kind.U64)), Word(16, PType.U32), Word(20, PType.U32), Word(24, PType.U32));
        }
        foreach (var field in module.Fields.Where(x => !x.Variable.Type.InPlace)) {
            b.Set(field.Variable, b.LoadAll(layout!, field.Variable.Index, field.Variable.Type, self));
        }
        foreach (var input in module.Inputs) {
            var at = b.Emit(v => new Load(v, env, 40 + 8 * input.Index), input.Name, PType.Ptr);
            b.Set(input, input.Type is Ty.Owner or { InPlace: true } ? [at] : b.LoadAll(input.Type.InputLayout, input.Type is Ty.Record ? -1 : 0, input.Type, at));
        }
        foreach (var p in f.Parameters) {
            b.Set(p, [b.Parameter(p.Name, p.Type.Leaves.Single())]);
        }
        if (f.Clock is { } clock) {
            b.Set(clock, [b.Emit(v => new Load(v, env, 0), "clock", PType.Of(Kind.U64))]);
        }
        b.Run(f.Body);
        foreach (var field in module.Fields.Where(x => b.Writes(f.Body, x.Variable))) {
            b.StoreAll(layout!, field.Variable.Index, b.Get(field.Variable), self);
        }
        if (f.Given is var (state, given)) {
            b.Set(state, [self]);
            b.Set(given, [env]);
            b.Run(f.After);
        }
        return b.Finish(f.Name, Seq<PType>.Empty, Effect.Sim, []) with { Holds = layout is null ? []
            : new[] { Formats.Measure.Of(layout.Root, layout.Rule).Size, 0 }.Concat(f.Parameters.Select(p => p.Type is Ty.Ref of ? Formats.Measure.Of(of.Target.InMemory(), LayoutRule.State).Size : 0)).Select(n => new Extent(n)).ToArray() };
    }

    /// <summary>Lowers <c>migrate(old, new, env) -&gt; u32</c> to update the initialized <c>new</c> block and return 0 to accept.</summary>
    Function Migration(FunctionSymbol f) {
        var b = new Body(this, f);
        var (old, made) = (b.Parameter("old", PType.Ptr), b.Parameter("new", PType.Ptr));
        b.Parameter("env", PType.Ptr);
        b.Old = old;
        b.State = made;
        // Load defaults and derived copies from new where an assignment might be skipped, even by an early return.
        var returns = f.Body.Any(Body.MayReturn);
        foreach (var field in module.Fields.Where(x => !x.Variable.Type.InPlace && (returns || !f.Body.Any(s => s is Store { Place.Root: var root } && root == x.Variable)))) {
            b.Set(field.Variable, b.LoadAll(module.State!, field.Variable.Index, field.Variable.Type, made));
        }
        b.Run(f.Body);
        foreach (var field in module.Fields.Where(x => !x.Variable.Type.InPlace)) {
            b.StoreAll(module.State!, field.Variable.Index, b.Get(field.Variable), made);
        }
        return b.Finish("migrate", new[] { PType.U32 }, Effect.Sim, [b.Constant(PType.U32, 0)]);
    }

    /// <param name="cycle">The cycle of calls on which the function lies, or null.</param>
    Function Plain(FunctionSymbol f, Cycle? cycle) {
        var b = new Body(this, f) { Cycle = cycle };
        foreach (var p in f.Parameters) {
            var leaves = p.Type.Leaves.ToList();
            b.Set(p, [.. leaves.Select((t, i) => b.Parameter(leaves.Count == 1 ? p.Name : $"{p.Name}{Function.Made}{i}", t))]);
        }
        var holds = f.Parameters.SelectMany(p => p.Type.Leaves.Select((t, i) => i > 0 || t != PType.Ptr ? default : p.Type is Ty.View { Count: null } v ? new Extent(v.Element.IsOpen ? 0 : v.Stride, b.Get(p)[1]) : new(Held(p.Type)))).ToArray();
        if (holds.Any(h => h != default) && cycle is { Counts: true }) holds = [.. holds, .. cycle.Depth > 0 ? new Extent[] { default } : [], .. cycle.Bound > 0 ? new Extent[] { new(CallsLeftBytes) } : []];
        if (cycle is { Depth: > 0 }) b.DepthLeft = b.Parameter($"{Function.Made}depth", PType.U32);
        if (cycle is { Bound: > 0 }) b.CallsLeft = b.Parameter($"{Function.Made}calls", PType.Ptr);
        var results = f.Result.Leaves.ToArray();
        b.Run(f.Body);
        return b.Finish(b.Name, results, f.Effect, b.Returned()) with { Inbound = f.Inbound, Takes = Taken(f, b.Name), Holds = holds.Any(h => h != default) ? holds : [], Behind = f.Any.Count == 0 ? [] : Behind(f) };
    }

    /// <summary>Bytes of the number of calls that are left, which the calls of a cycle count down in the frame of the function that entered it.</summary>
    const int CallsLeftBytes = 4;

    /// <summary>Makes the function that is called from outside the cycle of <paramref name="f"/>: it has the signature that is written, and begins the counts.</summary>
    /// <param name="again">The function that the others of the cycle call.</param>
    Function Entered(FunctionSymbol f, Function again) {
        var b = new Body(this, f);
        var cycle = f.Cycle!;
        var given = again.Params.Take(again.Params.Count - (cycle.Depth > 0 ? 1 : 0) - (cycle.Bound > 0 ? 1 : 0)).Select(p => b.Parameter(p.Name, p.Type)).ToList();
        var args = new List<Value>(given);
        if (cycle.Depth > 0) args.Add(b.Constant(PType.U32, cycle.Depth - (f.Limits is { CountsDepth: true } ? 1u : 0)));
        if (cycle.Bound > 0) {
            var left = b.Emit(v => new Pir.Stack(v, CallsLeftBytes), "calls", PType.Ptr);
            b.Keep(left, b.Constant(PType.U32, cycle.Bound - (f.Limits is { Bound: > 0 } ? 1u : 0)));
            args.Add(left);
        }
        Value[] results = [.. again.Results.Select(t => b.Fresh(t))];
        b.CallAgain(new Pir.Call(results, again.Name, args.ToArray()) { With = [.. f.Any.Select(t => new Filler.Type(t.Shape)), .. Taken(f, f.Name).OfType<Behaviour>().Select(t => new Filler.Function(t.Name))] });
        return b.Finish(f.Name, again.Results, f.Effect, results) with {
            Inbound = f.Inbound, Takes = Taken(f, f.Name), Holds = again.Holds.Take(given.Count).ToArray(), Behind = again.Behind.Take(given.Count).ToArray(),
        };
    }

    /// <summary>What lies behind each parameter that is an address of something with a type left open, for <see cref="Function.Holds"/> of a version.</summary>
    static Seq<Shape?> Behind(FunctionSymbol f) {
        var all = f.Parameters.SelectMany(p => p.Type.Leaves.Select((_, i) => i > 0 ? null : p.Type switch {
            Ty.Ref { Target: { IsOpen: true } of } => of.Shape, Ty.View { Element: { IsOpen: true } of, Count: var n } => new Shape.Many(of.Shape, (int)(n ?? 1)), _ => null,
        })).ToArray();
        return all.Any(s => s is not null) ? all : [];
    }

    /// <summary>The bytes behind a pointer of type <paramref name="t"/>, or 0 where the type does not say.</summary>
    static int Held(Ty t) => t switch {
        Ty.Ref { Target.IsOpen: true } or Ty.View { Element.IsOpen: true } => 0,
        Ty.Ref r => Formats.Measure.Of(r.Target.InMemory(), LayoutRule.State).Size,
        Ty.View { Count: { } n } v when n * (long)v.Stride <= int.MaxValue => (int)n * v.Stride,
        _ => 0,
    };

    PassSymbol? drawn;

    Function Shader(FunctionSymbol f, Stage stage, PassSymbol pass) {
        drawn = pass;
        var b = new Body(this, f);
        var bindings = new List<Binding?>();
        foreach (var p in f.Parameters) {
            if (stage == Stage.Compute) {
                b.ElementIndex(p);
                bindings.Add(new Binding("global_id"));
                continue;
            }
            b.Set(p, [b.Parameter(p.Name, p.Type.Held!)]);
            bindings.Add(stage == Stage.Fragment ? Binding.At(p.Index) : new Binding(p.Index == 0 ? "vertex_index" : "instance_index"));
        }
        b.Run(f.Body);
        b.Discard();
        var (gives, types) = (b.Returned(), f.Result.Leaves.ToArray());
        if (stage == Stage.Fragment && pass.Placed) {
            bindings.Add(new Binding("frag_coord"));
            (gives, types) = ([gives[0], b.Behind(gives[1], b.Parameter("own", types[1]))], [types[0], PType.Float32]);
        }
        return b.Finish(f.Name, types, Effect.Gpu, gives) with {
            ParamBindings = bindings.ToArray(),
            LocalSize = stage == Stage.Compute ? new[] { FramePass.Group, 1, 1 } : Seq<int>.Empty,
            ResultBindings = stage == Stage.Compute ? new Binding?[] { new("element", pass.Elements) } : stage == Stage.Vertex ? [new Binding("position"), .. pass.Between.Select((_, i) => Binding.At(i))] : types.Select((_, i) => i == 0 ? Binding.At(0) : new Binding("frag_depth")).ToArray(),
            Stage = stage,
            Push = Pushes(pass) ? Frame.Name : null,
        };
    }

    /// <summary>Whether <paramref name="s"/> may leave the block that it stands in, so that what follows it there may not run.</summary>
    internal static bool MayLeave(Statement s) => Body.MayLeave(s);

    /// <summary>Lowering state for one function.</summary>
    sealed partial class Body {
        const int Continues = 1, Breaks = 2, Returns = 3;

        readonly Lowering owner;
        readonly FunctionSymbol function;
        readonly List<Value> parameters = [];
        readonly Dictionary<string, int> names = new(StringComparer.Ordinal);
        readonly Stack<(List<Instr> Instrs, Dictionary<(PType, Seq<UInt128>), Value> Constants)> regions = [];
        Dictionary<Variable, Value[]> now = [];
        /// <summary>Exit flag: 0 running, else <c>Continues</c>, <c>Breaks</c>, or <c>Returns</c>.</summary>
        readonly Variable left = new("left", Ty.U32, VariableKind.Local, default);
        readonly Variable result;
        /// <summary>Fragment <c>discard</c> flag, checked once at exit.</summary>
        readonly Variable discarded = new("discarded", Ty.Bool, VariableKind.Local, default);
        readonly bool flagged;

        public Value? Old { get; set; }
        public Value? State { get; set; }
        /// <summary>The cycle of calls on which this function lies, or null.</summary>
        public Cycle? Cycle { get; init; }
        /// <summary>The name of the function in PIR.</summary>
        public string Name => Cycle is { Counts: true } ? function.Name + Cycle.Suffix : function.Name;
        /// <summary>How many more calls can be open at once, and the address of how many more there can be in all, for a cycle that counts them.</summary>
        public Value? DepthLeft { get; set; }
        public Value? CallsLeft { get; set; }
        /// <summary>Tick and instance draw words read by random draws, loaded from <c>TickEnv</c> at entry, or <see langword="null"/> when nothing draws.</summary>
        public (Value Tick, Value D0, Value D1, Value D2)? Drawing { get; set; }

        public Body(Lowering owner, FunctionSymbol function, int? at = null) {
            (this.owner, this.function, this.at) = (owner, function, at ?? function.Syntax.Span.Start);
            result = new Variable("result", function.Result, VariableKind.Local, default);
            flagged = NeedsFlag(function.Body, false);
            regions.Push(([], []));
            if (flagged) {
                Set(left, [Constant(PType.U32, 0)]);
            }
            if (function.Result != Ty.None) {
                Set(result, Zeros(function.Result));
            }
            if (Written(function.Body).Contains(discarded)) {
                Set(discarded, [Constant(PType.Bool, 0)]);
            }
        }

        // ---- values and instructions

        /// <summary>Current statement UTF-16 offset for instruction marks.</summary>
        int at;

        string Fresh(string name) {
            var n = names.GetValueOrDefault(name);
            names[name] = n + 1;
            return n == 0 ? name : Fresh($"{name}.{n + 1}");
        }

        public Value Parameter(string name, PType type) {
            var v = new Value(Fresh(name), type);
            parameters.Add(v);
            return v;
        }

        public void Set(Variable v, Value[] values) => now[v] = values;
        public Value[] Get(Variable v) => now[v];
        /// <summary>Invalidates cached <c>Place</c> loads matching <paramref name="which"/>.</summary>
        void Forget(Func<Variable, bool> which) {
            foreach (var v in now.Keys.Where(v => v.Kind == VariableKind.Place && which(v)).ToList()) {
                now.Remove(v);
            }
        }
        void Add(Instr i) => regions.Peek().Instrs.Add(i with { Mark = new(at) });

        public Value Emit(Func<Value, Instr> make, string name, PType type) {
            var v = new Value(Fresh(name), type);
            Add(make(v));
            return v;
        }

        public Value Fresh(PType type) => new(Fresh("r"), type);
        public void Keep(Value at, Value value) => Add(new Pir.Store(value, at, 0));
        public void CallAgain(Pir.Call call) => Add(call);

        public Value Constant(PType type, params UInt128[] lanes) {
            var key = (type, new Seq<UInt128>(lanes.Length == type.Lanes ? lanes : Enumerable.Repeat(lanes[0], type.Lanes)));
            foreach (var r in regions) {
                if (r.Constants.TryGetValue(key, out var known)) {
                    return known;
                }
            }
            var v = Emit(x => new Const(x, key.Item2), "c", type);
            regions.Peek().Constants.Add(key, v);
            return v;
        }

        public Value[] Zeros(Ty type) => [.. type.Leaves.Select(l => Constant(l, 0))];

        /// <summary>Loads the leaves of <paramref name="field"/> from <paramref name="at"/>, or the whole struct for a negative index.</summary>
        public Value[] LoadAll(LayoutDescriptor layout, int field, Ty type, Value at) => [.. type.Leaves.Select((t, i) =>
            Emit(v => new Load(v, at, field < 0 ? ModuleSymbol.LeafOffset(layout.Root, i, layout.Rule, out _) : ModuleSymbol.OffsetOf(layout, field, i)), field < 0 ? "given" : layout.Root.Fields[field].Key, t))];

        sealed record Evaluated(Ty Type, Value[] Values) : Expr(Type);


        public void StoreAll(LayoutDescriptor layout, int field, Value[] values, Value at) {
            if (owner.explaining) return; // Already stored at the source assignment.
            for (var i = 0; i < values.Length; i++) {
                Add(new Pir.Store(values[i], at, ModuleSymbol.OffsetOf(layout, field, i)));
            }
        }

        /// <summary>Emits conditional <see cref="Pir.Discard"/> at fragment exit.</summary>
        public void Discard() {
            if (Written(function.Body).Contains(discarded)) {
                Add(new If(Seq<Value>.Empty, now[discarded][0], new Region(Seq<Value>.Empty, new Instr[] { new Discard(), new Yield(Seq<Value>.Empty) }), null));
            }
        }

        /// <summary>Conservative reverse-Z depth <c>z/max(w,1e-20)</c> clamped to <c>[0, own.z]</c> for early-Z.</summary>
        public Value Behind(Value place, Value own) {
            Value Of(Arith op, Value x, Value y) => Emit(v => new Binary(v, op, Mode.Proved, x, y), "near", PType.Float32);
            var near = Of(Arith.Div, Lane(place, 2), Of(Arith.Max, Lane(place, 3), Constant(PType.Float32, Bits(1e-20f))));
            return Of(Arith.Max, Of(Arith.Min, near, Lane(own, 2)), Constant(PType.Float32, 0));
        }

        public void ElementIndex(Variable p) {
            var id = Parameter(p.Name, PType.Vec(Kind.U32, 3));
            Set(p, [As(Lane(id, 0), PType.I32)]);
        }

        public Value[] Returned() => function.Result == Ty.None ? [] : now[result];

        public Function Finish(string name, Seq<PType> results, Effect effect, Value[] returned) {
            Add(new Return(returned));
            return new Function(name, Unbound(parameters.Count), results, Unbound(results.Count), effect, Stage.None, null,
                new Region(parameters.ToArray(), regions.Pop().Instrs.ToArray()), Seq<int>.Empty) { Blocks = blocks.ToArray() };
        }

        // ---- statements

        /// <summary>Direct child statements of <paramref name="s"/>.</summary>
        static IEnumerable<Statement> Inside(Statement s) => s switch { Branch b => b.Then.Concat(b.Else), Count c => c.Body, Repeat r => r.Body, _ => [] };

        internal static bool MayReturn(Statement s) => s is Leave || Inside(s).Any(MayReturn);

        /// <summary>True if <paramref name="s"/> may exit its block; inner loop break/continue stay inside.</summary>
        internal static bool MayLeave(Statement s) => s is Leave or Break or Continue || Inside(s).Any(s is Branch ? MayLeave : MayReturn);

        /// <summary>True if <paramref name="list"/> needs <c>left</c> (an exit precedes more statements or sits in a loop).</summary>
        static bool NeedsFlag(Seq<Statement> list, bool inLoop) {
            for (var i = 0; i < list.Count; i++) {
                if (MayLeave(list[i]) && (inLoop || i < list.Count - 1)) {
                    return true;
                }
                var nested = list[i] switch {
                    Branch b => NeedsFlag(b.Then, inLoop) || NeedsFlag(b.Else, inLoop),
                    Count c => NeedsFlag(c.Body, true),
                    Repeat r => NeedsFlag(r.Body, true),
                    _ => false,
                };
                // The loop of a query stands in an expression, and one over a population breaks after its last member.
                if (nested || Expressions(list[i]).SelectMany(Firsts).Any(s => NeedsFlag(new[] { s }, false))) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>State fields held in SSA, excluding arrays and structs containing them.</summary>
        IEnumerable<FieldSymbol> Plain => owner.module.Fields.Where(f => !f.Variable.Type.InPlace);

        static IEnumerable<Expr> Expressions(Statement s) => s switch {
            Store x => [x.Value], Branch x => [x.Condition], Count x => [x.First, x.Last], Repeat x => [x.Condition], Leave { Value: { } value } => [value],
            Do x => [x.Call], MemoryWrite x => [x.At, x.Value], _ => [],
        };
        static bool GivesState(Expr e) => e is OwnState || Escapes.Children(e).Any(GivesState) || e is Sequence q && q.First.Any(Gives);
        /// <summary>Returns statements executed before expressions inside <paramref name="e"/>, such as the step of a <c>next</c>.</summary>
        static IEnumerable<Statement> Firsts(Expr e) => (e is Sequence q ? q.First : Enumerable.Empty<Statement>()).Concat(Escapes.Children(e).SelectMany(Firsts));
        static bool Gives(Statement s) => Expressions(s).Any(GivesState) || Inside(s).Any(Gives);

        public bool Writes(Seq<Statement> list, Variable v) => Written(list).Contains(v);

        HashSet<Variable> Written(IEnumerable<Statement> list) {
            var set = new HashSet<Variable>();
            void Visit(Statement s) {
                if (Expressions(s).Any(GivesState)) {
                    set.UnionWith(Plain.Select(f => f.Variable));
                }
                switch (s) {
                    case Store x: set.Add(x.Place.Root); break;
                    case Leave { Discards: true }:
                        set.Add(discarded);
                        set.Add(left);
                        break;
                    case Leave:
                        set.Add(result);
                        set.Add(left);
                        break;
                    case Break or Continue: set.Add(left); break;
                }
                foreach (var x in Inside(s).Concat(Expressions(s).SelectMany(Firsts))) {
                    Visit(x);
                }
                set.UnionWith(Expressions(s).SelectMany(ChangedIn));
            }
            foreach (var s in list) {
                Visit(s);
            }
            return set;
        }

        /// <summary>Returns outer variables marked written, in <c>now</c> order. Passing <c>&amp;state</c> includes every field in <c>Plain</c>.</summary>
        List<Variable> Merged(IEnumerable<Statement> list) {
            var written = Written(list);
            return [.. now.Keys.Where(written.Contains)];
        }

        public void Run(Seq<Statement> list) => Run(list, 0);

        /// <summary>Folds conditional returns followed by a final return into nested <c>Choose</c> expressions, or returns <see langword="null"/>.</summary>
        /// <remarks>
        /// <c>Run</c> selects eagerly for integer or fixed-point PIR results with two <c>Early</c> arms.
        /// Boolean and optional results keep branches for callers that exit early.
        /// </remarks>
        static Expr? Given(Seq<Statement> list, int from) => list[from] switch {
            Leave { Value: { } last } when from == list.Count - 1 => last,
            Branch { Then: [Leave { Value: { } one }], Else: [] } b when from + 1 < list.Count && Given(list, from + 1) is { } other => new Choose(one.Type, b.Condition, one, other),
            _ => null,
        };

        void Run(Seq<Statement> list, int from) {
            for (var i = from; i < list.Count; i++) {
                var outside = at;
                at = list[i].Start > 0 ? list[i].Start : at;
                if (list[i] is Branch && Given(list, i) is Choose { Type.Held: { IsInt: true } or { IsFixed: true } } chosen && Early(chosen.A) && Early(chosen.B)) {
                    Statement(new Leave(chosen));
                    at = outside;
                    return;
                }
                Statement(list[i]);
                at = outside;
                if (i + 1 < list.Count && MayLeave(list[i])) {
                    var rest = list.Skip(i + 1).ToArray();
                    var here = Emit(v => new Compare(v, Cmp.Eq, now[left][0], Constant(PType.U32, 0)), owner.explaining ? "'here" : "here", PType.Bool);
                    Either(here, Merged(rest), () => Run(rest, 0), () => { });
                    return;
                }
            }
        }

        /// <summary>Emits <see cref="If"/> yielding <paramref name="merged"/> and updates <c>now</c>.</summary>
        void Either(Value condition, List<Variable> merged, Action then, Action otherwise, Answers answers = default) {
            var before = now;
            Region Arm(Action body) {
                now = new Dictionary<Variable, Value[]>(before);
                regions.Push(([], []));
                body();
                var yields = merged.SelectMany(v => now[v]).ToArray();
                Add(new Yield(yields));
                return new Region(Seq<Value>.Empty, regions.Pop().Instrs.ToArray());
            }
            var a = Arm(then);
            var b = Arm(otherwise);
            now = before;
            var results = merged.Select(v => now[v].Select(x => new Value(Fresh(v.Name), x.Type)).ToArray()).ToList();
            Add(new If(results.SelectMany(r => r).ToArray(), condition, a, results.Count == 0 && b.Body.Count == 1 ? null : b) { Answers = answers });
            for (var i = 0; i < merged.Count; i++) {
                now[merged[i]] = results[i];
            }
        }

        void Statement(Statement s) {
            switch (s) {
                case Declare d:
                    now[d.Variable] = Zeros(d.Variable.Type);
                    break;
                case Store x:
                    Store(x.Place, Eval(x.Value));
                    break;
                case Branch b: {
                    var condition = One(b.Condition);
                    if (owner.explaining && b.ChecksWait) {
                        var test = condition;
                        condition = Emit(v => new Select(v, test, test, test), "'until", PType.Bool);
                    }
                    Either(condition, Merged(b.Then.Concat(b.Else)), () => Run(b.Then), () => Run(b.Else), b.Guessed ? Answers.Guessed : default);
                    break;
                }
                case Count c:
                    Counted(c);
                    break;
                case Repeat r: {
                    var (merged, outside) = (Merged(r.Body), now.Keys.Where(v => v.Kind == VariableKind.Place).ToHashSet());
                    Either(Again(r.Condition, outside), merged, () => Loop(merged, r.Bound, null, () => Run(r.Body), r.Body.Any(MayLeave), () => Again(r.Condition, outside), ends: true), () => { });
                    AfterLoop(r.Body);
                    break;
                }
                case Leave l:
                    if (l.Discards) {
                        now[discarded] = [Constant(PType.Bool, 1)];
                    }
                    if (l.Value is { } value) {
                        now[result] = Named(Eval(value), "return", value.Type);
                    }
                    Flag(Returns);
                    break;
                case Fault f:
                    Add(new Pir.Fault(One(f.At)));
                    break;
                case Break:
                    Flag(Breaks);
                    break;
                case Continue:
                    Flag(Continues);
                    break;
                case Do d:
                    Eval(d.Call);
                    break;
                case MemoryWrite w: {
                    var (at, offset, past) = Address(w.At);
                    var values = Eval(w.Value);
                    foreach (var (v, p) in values.Zip(Places(w.Type))) {
                        Add(new Pir.Store(v, at, offset + p.Offset) { Past = [.. past, .. p.Past] });
                    }
                    if (w.Holds is { } held) {
                        Set(held, values);
                    }
                    break;
                }
            }
        }

        void Flag(ulong how) {
            if (flagged) {
                now[left] = [Constant(PType.U32, how)];
            }
        }

        // A binding or return can reuse a constant, a load or a parameter without emitting any
        // instruction. Give its value a name and the source mark in the explanation copy alone.
        // An assignment also gives the values that it replaces, as the second choice, so that the
        // explanation can follow the writes of one variable.
        Value[] Named(Value[] values, string name, Ty type, Value[]? replaced = null) {
            if (!owner.explaining) return values;
            var bound = (Value[])values.Clone();
            // A word of a longer number says of which, so that the explanation shows that number.
            var words = type.WordOf.ToArray();
            for (var i = 0; i < values.Length; i++) {
                var value = values[i];
                if (value.Type.Kind == Kind.Ptr) continue;
                var yes = Constant(PType.Bool, 1);
                var label = values.Length == 1 ? name : i < words.Length && words[i] is var (of, word) ? $"{name}'{i - word}'{of.Name}'{word}" : $"{name}'{i}";
                var old = replaced?[i] ?? value;
                bound[i] = Emit(v => new Select(v, yes, value, old), "'why'" + label, value.Type);
            }
            return bound;
        }

        void Store(Place p, Value[] values) {
            var all = now.TryGetValue(p.Root, out var known) ? (Value[])known.Clone() : Zeros(p.Root.Type);
            if (owner.explaining && (values.Length == 1 || p.Root.Type is Ty.Plain { Type.IsWide: true }) && p.Root is { Kind: VariableKind.Local, Span.Length: > 0 }
                && p.Root.Span != function.Syntax.Span && !p.Root.Name.Contains(Function.Made, StringComparison.Ordinal)
                && (!function.Steps || owner.module.Source.Slice(p.Root.Span) == p.Root.Name))
                values = Named(values, p.Root.Name, p.Root.Type, p.Lane >= 0
                    ? [Emit(v => new Extract(v, all[p.Leaf], p.Lane), p.Root.Name, values[0].Type)] : all[p.Leaf..(p.Leaf + values.Length)]);
            if (owner.explaining && p.Root.Kind == VariableKind.State) {
                // A borrowed &state sees the same bytes. Reload so a later read follows this assignment,
                // even when the assigned value was a constant shared by several statements.
                values = (Value[])values.Clone();
                for (var i = 0; i < values.Length; i++) {
                    int offset = ModuleSymbol.OffsetOf(owner.module.State!, p.Root.Index, p.Leaf + i, p.Lane);
                    Add(new Pir.Store(values[i], State!, offset));
                    values[i] = Emit(v => new Load(v, State!, offset), p.Root.Name, values[i].Type);
                }
            }
            if (p.Lane >= 0) {
                all[p.Leaf] = Emit(v => new Insert(v, all[p.Leaf], p.Lane, values[0]), p.Root.Name, all[p.Leaf].Type);
            } else {
                values.CopyTo(all, p.Leaf);
            }
            now[p.Root] = all;
        }

        /// <summary>Skips empty literal ranges and uses an indexed loop for the rest. Tests dynamic ranges on entry and continuation.</summary>
        void Counted(Count c) {
            var type = c.First.Type.Held!;
            var (first, last) = (c.First is Literal a ? a.Range.Low : (BigInteger?)null, c.Last is Literal b ? b.Range.Low : (BigInteger?)null);
            var merged = Merged(c.Body);
            var leaves = c.Body.Any(MayLeave);
            if (first is { } f && last is { } l) {
                if (c.Inclusive) l++;
                if (l <= f) {
                    return;
                }
                var start = One(c.First);
                var trips = (long)(l - f);
                // The counter fits, but a step from a negative start can exceed the signed maximum.
                // In that case the step and its addition both use the low bits (spec/pir.md §3).
                var add = trips - 1 > Range.Of(type).High ? Mode.Wrap : Mode.Proved;
                Loop(merged, trips, index => {
                    var step = type == PType.U32 ? index : Emit(v => new Conversion(v, Widens(type) ? ConvertOp.Convert : ConvertOp.Wrap, index), "step", type);
                    now[c.Counter] = [f == 0 ? step : Emit(v => new Binary(v, Arith.Add, add, start, step), c.Counter.Name, type)];
                }, Turn, leaves, null);
            } else {
                var (start, end) = (One(c.First), One(c.Last));
                var any = Emit(v => new Compare(v, c.Inclusive ? Cmp.Le : Cmp.Lt, start, end), "any", PType.Bool);
                Either(any, merged, () => {
                    now[c.Counter] = [start];
                    Loop([c.Counter, .. merged], c.Bound, null, Turn, leaves, () => {
                        var here = now[c.Counter][0];
                        var next = Emit(v => new Binary(v, Arith.Add, c.Inclusive ? Mode.Wrap : Mode.Proved, here, Constant(type, 1)), c.Counter.Name, type);
                        now[c.Counter] = [next];
                        return Emit(v => new Compare(v, Cmp.Lt, c.Inclusive ? here : next, end), "more", PType.Bool);
                    }, ends: true);
                }, () => { });
            }
            AfterLoop(c.Body);

            // The explanation names a turn by the counter that the source declares.
            void Turn() {
                if (owner.explaining && c.Counter.Span.Length > 0 && owner.module.Source.Slice(c.Counter.Span) == c.Counter.Name) {
                    var here = now[c.Counter][0];
                    var yes = Constant(PType.Bool, 1);
                    now[c.Counter] = [Emit(v => new Select(v, yes, here, here), "'for'" + c.Counter.Name, here.Type)];
                }
                Run(c.Body);
            }
        }

        static bool Widens(PType t) => t.Width > 32;

        /// <summary>Emits a loop carrying <paramref name="merged"/>. Tests <paramref name="again"/> if supplied after normal completion or <c>continue</c>.</summary>
        void Loop(List<Variable> merged, long bound, Action<Value>? index, Action body, bool leaves, Func<Value>? again, bool ends = false) {
            if (leaves && !merged.Contains(left)) {
                // A loop in an expression, as a query is, may be the first that can leave.
                if (!now.ContainsKey(left)) now[left] = [Constant(PType.U32, 0)];
                merged = [.. merged, left];
            }
            var before = now;
            var inits = merged.SelectMany(v => before[v]).ToArray();
            now = new Dictionary<Variable, Value[]>(before);
            var ps = new List<Value>();
            if (index is not null) {
                ps.Add(new Value(Fresh("k"), PType.U32));
            }
            foreach (var v in merged) {
                now[v] = [.. before[v].Select(x => new Value(Fresh(v.Name), x.Type))];
                ps.AddRange(now[v]);
            }
            regions.Push(([], []));
            index?.Invoke(ps[0]);
            if (leaves) {
                now[left] = [Constant(PType.U32, 0)];
            }
            body();
            Value? more = null;
            if (leaves) {
                // Test continuation only after normal finish or continue.
                var stays = Emit(v => new Compare(v, Cmp.Lt, now[left][0], Constant(PType.U32, Breaks)), "stays", PType.Bool);
                if (again is null) {
                    more = stays;
                } else {
                    var ask = new Variable("more", Ty.Bool, VariableKind.Local, default);
                    now[ask] = [Constant(PType.Bool, 0)];
                    Either(stays, [ask, .. merged.Where(v => v != left)], () => now[ask] = [again()], () => { });
                    more = now[ask][0];
                }
            } else if (again is not null) {
                more = again();
            }
            Add(new Next(merged.SelectMany(v => now[v]).ToArray(), more));
            var region = new Region(ps.ToArray(), regions.Pop().Instrs.ToArray());
            now = before;
            var results = merged.Select(v => now[v].Select(x => new Value(Fresh(v.Name), x.Type)).ToArray()).ToList();
            Add(new Pir.Loop(results.SelectMany(r => r).ToArray(), index is not null, bound, inits, region, ends));
            for (var i = 0; i < merged.Count; i++) {
                now[merged[i]] = results[i];
            }
            // Reload on demand to avoid keeping registers live across the loop.
            Forget(v => true);
        }

        /// <summary>Clears break/continue flags on exit; keeps <c>Returns</c>.</summary>
        void AfterLoop(Seq<Statement> body) {
            if (!body.Any(MayLeave)) {
                return;
            }
            if (!body.Any(MayReturn)) {
                now[left] = [Constant(PType.U32, 0)];
                return;
            }
            var returned = Emit(v => new Compare(v, Cmp.Eq, now[left][0], Constant(PType.U32, Returns)), "returned", PType.Bool);
            now[left] = [Emit(v => new Select(v, returned, Constant(PType.U32, Returns), Constant(PType.U32, 0)), "left", PType.U32)];
        }

        // ---- expressions

        public Value One(Expr e) => !IsWide(e) ? Eval(e)[0] : throw new UnreachableException($"an integer of {WideBits} bits is no single value");

        /// <summary>Gets whether <paramref name="e"/> may be evaluated speculatively before its guard (disabled during <c>Believed</c>).</summary>
        bool Early(Expr e) => owner.beliefs is null && !owner.explaining && Ready(e);

        static bool IsNone(Expr e) => e is Build { Type: Ty.Maybe { Of: not Ty.View }, Parts: [.., Literal { Type: Ty.Plain, Lanes: [var flag] }] } && flag == 0;

        /// <summary>Accepts eager expressions. Recurses through proved integer add/sub/min/max, integer convert/wrap, comparisons and choices.</summary>
        static bool Ready(Expr e) => e.Eager || e switch {
            Operate { Op: Arith.Add or Arith.Sub or Arith.Min or Arith.Max, Mode: Mode.Proved, Type.Pir.IsInt: true } o => Ready(o.A) && Ready(o.B),
            Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, Type.Pir.IsInt: true, A.Type.Pir.IsInt: true } c => Ready(c.A),
            Comparison c => Ready(c.A) && Ready(c.B),
            Lanewise l => Ready(l.Each),
            Choose c => Ready(c.Condition) && Ready(c.A) && Ready(c.B),
            _ => false,
        };

        /// <summary>True during speculation without guard facts: widens formula reads, wraps proved integer add/sub, and omits optional proofs.</summary>
        bool sooner;

        /// <summary>Formula for <paramref name="e"/>; widens reads to full domains when <c>sooner</c> is true.</summary>
        Formula FormulaOf(Expr e) => sooner ? Formula.Of(e).Unasked() : Formula.Of(e);

        /// <summary>Evaluates <paramref name="e"/> with <c>sooner</c> true, then restores it.</summary>
        Value[] Sooner(Expr e) {
            var was = sooner;
            sooner = true;
            var values = Eval(e);
            sooner = was;
            return values;
        }

        /// <summary>Evaluates a loop condition, clearing loop-local loads before and after.</summary>
        Value Again(Expr condition, HashSet<Variable> outside) {
            // Place loads inside the loop do not stay valid across iterations.
            Forget(v => !outside.Contains(v));
            var more = One(condition);
            Forget(v => !outside.Contains(v));
            return more;
        }

        Value[] Eval(Expr e) {
            var made = Made(e);
            if (owner.beliefs is { } beliefs && e is not Literal && e.Type.Held is { IsWide: false } t && (t.IsInt || t.IsFixed) && !Unmet(made[0], e)) {
                // Observe the value without replacing it. A later guard can contradict this range on an unreachable arm.
                if (e.Range.IsEmpty) {
                    Unreached(made[0]);
                } else {
                    Proved(made[0], e, true);
                    beliefs.Add((Prove)regions.Peek().Instrs[^1], e);
                }
            }
            return made;
        }

        Value[] Made(Expr e) {
            // A single operation on stored values already has exactly these semantics in PIR.
            // That holds where the operands have the type of the result. Exact arithmetic whose operands meet in no type of 128 bits
            // (`3 - x` with `x` up to 2^127 gives an `i128` from a `u128`) is worked out as its formula.
            if (e.Exact is not null && (e is not (Literal or Build or Operate { Op: not Arith.Div, A.Exact: null, B.Exact: null }
                or Apply { A.Exact: null } or Choose) || e is Operate { Op: Arith.Add or Arith.Sub or Arith.Mul, Type.Held: { IsInt: true, IsVector: false } exactType } exactOp
                    && (exactOp.A.Type.Held != exactType || exactOp.B.Type.Held != exactType))) {
                return [End(FormulaOf(e), e.Type.Held!)];
            }
            if (!(e is Comparison { A.Exact: not null } or Comparison { B.Exact: not null }) && WideValue(e) is { } wideWords) return wideWords;
            switch (e) {
                case Comparison c when c.A.Exact is not null || c.B.Exact is not null:
                    return [ExactComparison(c)];
                case Cast { A.Exact: not null } c when c.Op is not ConvertOp.Raw && c.Type.Held is { IsFloat: false } t0:
                    return [End(FormulaOf(c.A), t0, c.Op, mode: c.ResultMode)];
                case Apply { Op: UnaryOp.Sqrt, A.Exact: not null } a:
                    return [End(FormulaOf(a.A), a.Type.Held!, root: true)];
                case Operate { Op: Arith.Div, Exact: null } o when o.A.Exact is not null || o.B.Exact?.WholeLeaf is not null:
                    return [End(FormulaOf(o.A), o.Type.Held!, divisor: o.B)];
                case Literal { Type.IsUnknown: true }:
                    throw new InvalidOperationException("Checker passed an untyped literal to lowering.");
                case Literal l when l.Type == Ty.Ptr:
                    return [Constant(PType.Ptr, 0)];
                case Literal l:
                    return [Constant(l.Type.Held!, [.. l.Lanes])];
                case Read r: {
                    var values = r.Place.Root.Kind switch {
                        VariableKind.Old => Previous(r.Place.Root), VariableKind.Number => [Given(r.Place.Root)],
                        VariableKind.Local or VariableKind.Parameter or VariableKind.State or VariableKind.Input or VariableKind.Place => now[r.Place.Root],
                    };
                    return r.Place.Lane >= 0 ? [Lane(values[r.Place.Leaf], r.Place.Lane)] : values[r.Place.Leaf..(r.Place.Leaf + r.Place.Count)];
                }
                case Operate o: {
                    var (a, b) = (One(o.A), One(o.B));
                    if (o.Type.Pir is { IsFloat: false } t) {
                        // Operand proofs for backends (spec/pir.md §3.3).
                        if (o.Op is Arith.Div or Arith.Rem or Arith.Shl or Arith.Shr) {
                            b = Proved(b, o.B, true);
                        }
                        if (o.Op is Arith.Div or Arith.Rem && t.IsSigned && (o.B.Range.Low <= -1 && o.B.Range.High >= -1 || o.A.Range.Low >= 0)) {
                            a = Proved(a, o.A, true);
                        }
                        // Only the joint proof bounds this fixed64 difference. Subtract raw bits with wrap and prove the result.
                        if (!sooner && t.Kind == Kind.Fixed64 && o.Op == Arith.Sub && a.Type == b.Type && o.Exact is { } plan && Range.Of(t.Element) is var full
                            && !Range.Arith(o.Op, o.A.Range, o.B.Range).Within(full) && plan.Rounded(Formats.Fixed.Scale(t.Kind)).Within(full)) {
                            var words = PType.Vec(Kind.I64, t.Lanes);
                            return [As(Proved(Emit(v => new Binary(v, o.Op, Mode.Wrap, As(a, words, ConvertOp.Raw), As(b, words, ConvertOp.Raw)), "apart", words), o, true), t, ConvertOp.Raw)];
                        }
                        if (o.Mode == Mode.Sat || t.IsFixed && o.Op is Arith.Add or Arith.Sub or Arith.Mul) {
                            (a, b) = (Proved(a, o.A, false), Proved(b, o.B, false));
                        }
                        if (o.Op == Arith.Mul && t is { Kind: Kind.U64, Lanes: 4 } && o.A.Range.High <= uint.MaxValue && o.B.Range.High <= uint.MaxValue) {
                            // Only proved half-width operands can use vpmuludq. Shader lanes may need all 64 bits.
                            Value Half(Value of) => Emit(v => new Binary(v, Arith.And, Mode.Proved, of, Constant(PType.Of(Kind.U64), uint.MaxValue)), "half", of.Type);
                            (a, b) = (Half(a), Half(b));
                        }
                    }
                    var mode = sooner && o.Mode == Mode.Proved && o.Type.Pir is { IsInt: true } && o.Op is Arith.Add or Arith.Sub ? Mode.Wrap : o.Mode;
                    return [Emit(v => new Binary(v, o.Op, mode, a, b), "t", o.Type.Held!)];
                }
                case Apply a: {
                    var x = One(a.A);
                    // A common scale cancels. Preserve all raw bits, including for world-sized vectors.
                    if (a.Op == UnaryOp.Direction && x.Type.Kind == Kind.Fixed64)
                        x = As(As(x, PType.Vec(Kind.I64, x.Type.Lanes), ConvertOp.Raw), a.Type.Held!, ConvertOp.Raw);
                    if (a.Op == UnaryOp.Sqrt && x.Type.IsFixed) x = Proved(x, a.A, true);
                    if (a.Op is UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt && x.Type.Kind is not (Kind.U32 or Kind.U64) || a.Op == UnaryOp.Isqrt && x.Type.Kind != Kind.U64) {
                        return [OfAnyWidth(a.Op, x)];
                    }
                    if (a.Op == UnaryOp.Abs && x.Type == PType.Of(Kind.I128) && !sooner && a.A.Range.Within(Range.Of(PType.Of(Kind.I64)))) {
                        // Select the magnitude in u64 so even abs(i64.MIN) zero-extends correctly.
                        var word = As(x, PType.Of(Kind.U64), ConvertOp.Wrap);
                        var below = Emit(v => new Compare(v, Cmp.Lt, As(x, PType.Of(Kind.I64), ConvertOp.Wrap), Constant(PType.Of(Kind.I64), 0)), "below", PType.Bool);
                        var turned = Emit(v => new Binary(v, Arith.Sub, Mode.Wrap, Constant(PType.Of(Kind.U64), 0), word), "turned", word.Type);
                        return [As(Emit(v => new Pir.Select(v, below, turned, word), "t", word.Type), x.Type, ConvertOp.Convert)];
                    }
                    return [Emit(v => new Pir.Unary(v, a.Op, x), "t", a.Type.Held!)];
                }
                case Comparison c: {
                    // Compare all leaves to avoid a branch per test.
                    // The script's internal place and entry tag are declared at the script itself.
                    var name = owner.explaining && function.Steps && c.A is Read { Place.Root: { Kind: VariableKind.Local } v } && v.Span == function.Syntax.Span ? "'here" : "t";
                    var all = Eval(c.A).Zip(Eval(c.B)).ToList().Select(x => Emit(v => new Compare(v, c.Op, x.First, x.Second), name, PType.Bool)).ToList();
                    return [all.Aggregate((x, y) => Emit(v => new Binary(v, c.Op == Cmp.Eq ? Arith.And : Arith.Or, Mode.Proved, x, y), "t", PType.Bool))];
                }
                case Lanewise l:
                    return Eval(l.Each);
                // `a and all(b)` tests the lanes one after the other, like the comparisons written out.
                case Logic { B: Lanewise { Each: Logic each } lanes } l when lanes.All == l.And:
                    return Eval(new Logic(l.And, l with { B = lanes with { Each = each.A } }, each.B));
                case Logic { B: Lanewise { Each: Comparison last } lanes } l when lanes.All == l.And:
                    return Eval(l with { B = last });
                case Logic l: {
                    var a = One(l.A);
                    if (Early(l.B)) {
                        var b = Sooner(l.B)[0];
                        return [Emit(v => new Binary(v, l.And ? Arith.And : Arith.Or, Mode.Proved, a, b), "t", PType.Bool)];
                    }
                    return Chosen(a, Ty.Bool, () => l.And ? [One(l.B)] : [Constant(PType.Bool, 1)], () => l.And ? [Constant(PType.Bool, 0)] : [One(l.B)]);
                }
                case Choose c: {
                    var condition = One(c.Condition);
                    if (Early(c.A) && Early(c.B)) {
                        var (a, b) = (Sooner(c.A), Sooner(c.B));
                        // Nobody reads the value beside a flag that says `none`, so only the flag is chosen.
                        var spare = c.Type is not Ty.Maybe ? 0 : IsNone(c.A) ? -1 : IsNone(c.B) ? 1 : 0;
                        return [.. a.Zip(b, (x, y) => (x, y)).Select((p, i) => spare != 0 && i < a.Length - 1 ? spare > 0 ? p.x : p.y : Emit(v => new Pir.Select(v, condition, p.x, p.y), "t", p.x.Type))];
                    }
                    return Chosen(condition, c.Type, () => Eval(c.A), () => Eval(c.B), Branch.ByData(c.Condition) ? Answers.Guessed : default);
                }
                case Limit l: {
                    var (x, lo, hi) = (One(l.X), One(l.Low), One(l.High));
                    return [Emit(v => new Clamp(v, x, lo, hi), "t", l.Type.Held!)];
                }
                case Cast c: {
                    var x = One(c.A);
                    if (c.Op is ConvertOp.Floor or ConvertOp.Round && x.Type.Kind == Kind.Float32) {
                        return [Emit(v => new Shade(v, c.Op == ConvertOp.Floor ? ShadeOp.Floor : ShadeOp.Nearest, new[] { x }), "whole", c.Type.Held!)];
                    }
                    if (x.Type.Kind == Kind.Fixed64 && c.Type.Held?.Kind == Kind.Unit64 || c.Op == ConvertOp.Wrap && c.Type.Held is { IsVector: false } to && c.A.Range.Within(Range.Of(to))) x = Proved(x, c.A, false);
                    return [Emit(v => new Conversion(v, c.Op, x), "t", c.Type.Held!)];
                }
                case Filled f:
                    return Packed(f);
                case Taken t:
                    return Unpacked(t);
                case Build b when b.Type is Ty.Record or Ty.View or Ty.Maybe or Ty.Enum || IsWide(b):
                    return [.. b.Parts.SelectMany(Eval)];
                case Build b: {
                    var lanes = b.Parts.Select(One).ToList().SelectMany(v => v.Type.IsVector ? Enumerable.Range(0, v.Type.Lanes).Select(i => Lane(v, i)) : [v]).ToArray();
                    return [Emit(v => new Construct(v, lanes), "t", b.Type.Held!)];
                }
                case Pick p: {
                    var values = Eval(p.From);
                    return p.Lane >= 0 ? [Lane(values[p.Leaf], p.Lane)] : values[p.Leaf..(p.Leaf + p.Count)];
                }
                case TableRead t: {
                    var at = t.At.Range.IsEmpty ? Constant(t.At.Type.Held!, 0) : Proved(One(t.At), t.At, true);
                    return [Emit(v => new Lookup(v, t.Table, at), "t", t.Type.Held!)];
                }
                case Vouched v:
                    Doubted(v);
                    return Eval(v.At);
                case Sequence q:
                    foreach (var s in q.First) {
                        Statement(s);
                    }
                    return Eval(q.Then);
                case Draw draw:
                    return [Drawn(draw)];
                case StateAddress a: {
                    var old = a.Field.Kind == VariableKind.Old;
                    var layout = old ? owner.module.Previous! : owner.module.State!;
                    var at = old ? Old! : State!;
                    var offset = layout.Locate(a.Field.Name).Offset;
                    return [offset == 0 ? at : Emit(v => new Offset(v, at, offset), "p", PType.Ptr)];
                }
                case MemoryRead { Holds: { } held } when now.TryGetValue(held, out var known):
                    return known;
                case MemoryRead m: {
                    var (at, offset, past) = Address(m.At);
                    Value[] made = [.. m.Type.Leaves.Zip(Places(m.Type), (t, p) => Emit(v => new Load(v, at, offset + p.Offset) { Past = [.. past, .. p.Past] }, "t", t))];
                    if (m.Holds is { } name) {
                        Set(name, made);
                    }
                    return made;
                }
                case Retyped r:
                    return Eval(r.A);
                case Limbs l:
                    return Resize(Numerators(FormulaOf(l.Of))[0], Formula.ComparedBits).Words;
                case HeldPlace h:
                    return Eval(h.Address);
                case AtomicUpdate x: {
                    var at = One(x.At);
                    var expected = x.Expected is { } e2 ? One(e2) : null;
                    var operand = One(x.Operand);
                    return [Emit(v => new Atomic(v, x.Op, at, 0, expected, operand), "was", x.Type.Held!)];
                }
                case Advance a: {
                    var from = One(a.From);
                    if (a.Over is { } over) {
                        return Known(a) is not { } step ? [Emit(v => new Indexed(v, from, One(a.By), 1) { Of = over.Shape }, "p", PType.Ptr)] : step.Nth == 0 ? [from] : [Emit(v => new Offset(v, from, 0) { Past = [step] }, "p", PType.Ptr)];
                    }
                    if (a.By is Literal n && BigInteger.Abs(n.Range.Low * a.Stride) <= int.MaxValue) {
                        return n.Range.Low == 0 ? [from] : [Emit(v => new Offset(v, from, (int)(n.Range.Low * a.Stride)), "p", PType.Ptr)];
                    }
                    var by = One(a.By);
                    return [Emit(v => new Indexed(v, from, by, a.Stride), "p", PType.Ptr)];
                }
                case WideProduct p: {
                    var (a, b) = (One(p.A), One(p.B));
                    return [Emit(v => new MultiplyWide(v, a, b, p.Carryless), "t", p.Type.Held!)];
                }
                case DepositStep d: {
                    var (bits, mask) = (One(d.Bits), One(d.Mask));
                    return [Emit(v => new Deposit(v, bits, mask, d.Extracts), "t", d.Type.Held!)];
                }
                case Hashed h: {
                    var (of, seed) = (Eval(h.A), h.Seed is null ? null : One(h.Seed));
                    return [of.Any(v => v.Type.IsOpen) ? Emit(v => new HashValues(v, of, seed), "h", PType.Of(Kind.U64)) : Hashing.Of(of, seed, Emit, (type, n) => Constant(type, n), owner.module.Name == Hashing.In)];
                }
                case ChecksumStep c: {
                    var (state, word) = (One(c.State), One(c.Word));
                    return [Emit(v => new Checksum(v, state, word), "t", PType.Of(Kind.U32))];
                }
                case ShaStep h: {
                    var words = h.Words.Select(One).ToArray();
                    return [Emit(v => new Sha256Step(v, h.Op, words), "t", h.Type.Held!)];
                }
                case ProcessorQuery q: {
                    var (leaf, subleaf) = (One(q.Leaf), One(q.Subleaf));
                    return [Emit(v => new CpuId(v, leaf, subleaf), "cpu", q.Type.Held!)];
                }
                case ReadXcr0:
                    return [Emit(v => new Xcr0(v), "state", PType.Of(Kind.U64))];
                case CarryStep c: {
                    var (a, b, into) = (One(c.A), One(c.B), One(c.In));
                    var (word, over) = (new Value(Fresh("t"), PType.Of(Kind.U64)), new Value(Fresh(c.Borrow ? "borrow" : "carry"), PType.Bool));
                    Add(new Carry(word, over, c.Borrow, a, b, into));
                    return [word, over];
                }
                case SymbolAddress s:
                    return [Emit(v => new AddressOf(v, s.Symbol), "p", PType.Ptr)];
                case Buffer b:
                    var used = b.Used is null ? null : One(b.Used);
                    return [Emit(v => new Pir.Stack(v, b.Bytes, used), "p", PType.Ptr)];
                case Corner c: {
                    // shape.pir corner at vertex i: ((i - 1) * 0.5, i == 1 ? 0.5 : -0.5).
                    var i = One(c.At);
                    var one = Constant(PType.I32, 1);
                    var half = Constant(PType.Float32, Bits(0.5f));
                    var from = Emit(v => new Binary(v, Arith.Sub, Mode.Wrap, i, one), "t", PType.I32);
                    var x = Emit(v => new Conversion(v, ConvertOp.Convert, from), "t", PType.Float32);
                    var across = Emit(v => new Binary(v, Arith.Mul, Mode.Proved, x, half), "x", PType.Float32);
                    var top = Emit(v => new Compare(v, Cmp.Eq, i, one), "top", PType.Bool);
                    var up = Emit(v => new Pir.Select(v, top, half, Constant(PType.Float32, Bits(-0.5f))), "y", PType.Float32);
                    return [Emit(v => new Construct(v, new[] { across, up }), "corner", PType.Vec(Kind.Float32, 2))];
                }
                case ScreenSize: {
                    var sides = new[] { "width", "height" }.Select(n => Emit(v => new PushLoad(v, Frame.Name, n), n, PType.Float32)).ToArray();
                    return [Emit(v => new Construct(v, sides), "size", PType.Vec(Kind.Float32, 2))];
                }
                case ElementRead read: {
                    // Only the distance between passes is known until the composer orders instances.
                    var start = Emit(v => new PushLoad(v, Frame.Name, "work"), "work", PType.U32);
                    var index = As(One(read.Index), PType.U32);
                    var fromHere = owner.drawn!.FirstWord - read.Source.FirstWord;
                    var word = Op(Arith.Add, Op(Arith.Sub, start, fromHere), Op(Arith.Mul, index, read.Source.Words));
                    return [Emit(v => new ShownLoad(v, word, true), "element", read.Type.Held!)];
                }
                case Sampled s: {
                    var from = Placed(s);
                    return [ShownAs(s.Stored, s.At, from.At, from.Past, s.Less is { } less ? Placed(less) : null)];
                }
                case Shading s: return [Shaded(s)];
                case Invoke i when i.Args.Any(a => a is OwnState): {
                    var args = i.Args.Select(a => (Expr)(a is OwnState ? a : new Evaluated(a.Type, Eval(a)))).ToArray();
                    foreach (var f in Plain) {
                        StoreAll(owner.module.State!, f.Variable.Index, Get(f.Variable), State!);
                    }
                    var answer = Call(i with { Args = args });
                    foreach (var f in Plain) {
                        Set(f.Variable, LoadAll(owner.module.State!, f.Variable.Index, f.Variable.Type, State!));
                    }
                    return answer;
                }
                case OwnState: return [State!];
                case Evaluated v: return v.Values;
                case Allowed a: return [AllowedAgain(a.Of)];
                case Invoke i: return Call(i);
                default: throw new InvalidOperationException($"Unexpected expression node {e.GetType().Name} reached lowering.");
            }
        }

        /// <summary>Static and dynamic byte offsets of <paramref name="s"/> in the snapshot.</summary>
        (int At, Value? Past) Placed(Sampled s) {
            Value? past = null;
            foreach (var (index, stride) in s.Indices) {
                var at = One(index);
                at = at.Type == PType.U32 ? at : Emit(v => new Conversion(v, ConvertOp.Wrap, at), "i", PType.U32);
                var bytes = Emit(v => new Binary(v, Arith.Mul, Mode.Wrap, at, Constant(PType.U32, (uint)stride)), "t", PType.U32);
                past = past is null ? bytes : Emit(v => new Binary(v, Arith.Add, Mode.Wrap, past, bytes), "t", PType.U32);
            }
            return (owner.ShownAt(s.Field) + s.Offset, past);
        }

        /// <summary>Unpacks a snapshot value at byte offset <c>at</c> plus any indexed offset <c>past</c>, converting fixed-point to <c>float32</c>.</summary>
        /// <remarks>
        /// <c>Between</c> interpolates only fixed-point values and takes the rest from the current tick.
        /// For relative positions, subtract the two-word coordinates before conversion to preserve small differences.
        /// On signed overflow, clamp the high word and keep the low word.
        /// </remarks>
        Value ShownAs(PType t, Moment moment, int at, Value? past, (int At, Value? Past)? less) {
            var (kind, size) = (t.Kind, t.Element.Width / 8);
            Value Of(Arith op, Value a, Value b, PType type) => Emit(v => new Binary(v, op, !type.IsFloat && op is Arith.Add or Arith.Mul or Arith.Shl ? Mode.Wrap : Mode.Proved, a, b), "t", type);
            Value Whole(Arith op, Value a, uint b) => b == 0 && op != Arith.And ? a : Of(op, a, Constant(PType.U32, b), PType.U32);
            Value Float(Value a) => Emit(v => new Conversion(v, ConvertOp.Convert, a), "t", PType.Float32);
            Value Signed(Value a) => Emit(v => new Conversion(v, ConvertOp.Wrap, a), "t", PType.I32);
            Value Scaled(Value a, float by) => Of(Arith.Mul, a, Constant(PType.Float32, Bits(by)), PType.Float32);
            Value Pushed(string name, PType type) => Emit(v => new PushLoad(v, Frame.Name, name), name, type);
            Value Apart(string when, int lane) {
                var ((low, high), (l, h)) = (Words(when, lane, at, past), Words(when, lane, less!.Value.At, less.Value.Past));
                var (bottom, top) = Less(low, high, l, h);
                // Overflow: opposite operand signs and result sign differs from minuend.
                var past64 = Emit(v => new Compare(v, Cmp.Lt, Signed(Of(Arith.And, Of(Arith.Xor, high, h, PType.U32), Of(Arith.Xor, high, top, PType.U32), PType.U32)), Constant(PType.I32, 0)), "past", PType.Bool);
                var end = Of(Arith.Xor, Emit(v => new Conversion(v, ConvertOp.Wrap, Of(Arith.Shr, Signed(high), Constant(PType.I32, 31), PType.I32)), "t", PType.U32), Constant(PType.U32, int.MaxValue), PType.U32);
                return Metres(bottom, Emit(v => new Pir.Select(v, past64, end, top), "t", PType.U32));
            }
            // Form the integer part first (exact for magnitudes below 2^24) so small negatives keep precision.
            Value Metres(Value low, Value high) => Of(Arith.Add, Of(Arith.Add, Scaled(Float(Signed(high)), 65536), Float(Whole(Arith.Shr, low, 16)), PType.Float32),
                Scaled(Float(Whole(Arith.And, low, 0xFFFF)), 1f / 65536), PType.Float32);
            // Center the low word around zero so small negative directions survive float conversion.
            Value Turns(Value low, Value high) => Of(Arith.Add, Scaled(Of(Arith.Add, Float(Signed(high)), Float(Whole(Arith.Shr, low, 31)), PType.Float32), 1f / (1 << 30)),
                Scaled(Float(Signed(low)), 1f / Fixed.Scale(Kind.Unit64)), PType.Float32);
            // unit64 wraps every 4 turns (-2..2); wrap-subtract for shortest delta.
            Value Way(int lane, Value before) {
                var ((low, high), (l, h)) = (Words("now", lane, at, past), Words("before", lane, at, past));
                var (bottom, top) = Less(low, high, l, h);
                var way = Turns(bottom, top);
                // For a delta of -2 in float32, choose +2 only from a negative start so -1 to +1 goes up.
                var up = Of(Arith.And, Emit(v => new Compare(v, Cmp.Lt, before, Constant(PType.Float32, 0)), "t", PType.Bool),
                    Emit(v => new Compare(v, Cmp.Le, way, Constant(PType.Float32, Bits(-2))), "t", PType.Bool), PType.Bool);
                return Emit(v => new Pir.Select(v, up, Constant(PType.Float32, Bits(2)), way), "way", PType.Float32);
            }
            (Value Low, Value High) Less(Value low, Value high, Value l, Value h) {
                var borrow = Emit(v => new Compare(v, Cmp.Lt, low, l), "borrow", PType.Bool);
                var rest = Emit(v => new Binary(v, Arith.Sub, Mode.Wrap, high, h), "t", PType.U32);
                var one = Emit(v => new Pir.Select(v, borrow, Constant(PType.U32, 1), Constant(PType.U32, 0)), "t", PType.U32);
                return (Emit(v => new Binary(v, Arith.Sub, Mode.Wrap, low, l), "t", PType.U32), Emit(v => new Binary(v, Arith.Sub, Mode.Wrap, rest, one), "t", PType.U32));
            }
            Value Place(string when, uint bytes, Value? past) => past is null ? Whole(Arith.Add, Pushed(when, PType.U32), bytes / 4)
                : Of(Arith.Add, Pushed(when, PType.U32), Whole(Arith.Shr, Whole(Arith.Add, past, bytes), 2), PType.U32);
            Value Load(Value word, uint next) => Emit(v => new ShownLoad(v, Whole(Arith.Add, word, next)), "word", PType.U32);
            (Value Low, Value High) Words(string when, int lane, int at, Value? past) {
                var word = Place(when, (uint)(at + (lane * size)), past);
                return (Load(word, 0), Load(word, 1));
            }
            Value From(string when, int lane) {
                if (moment == Moment.Latest && size == 8) {
                    var (lo, hi) = Words(when, lane, at, past);
                    var u = PType.Of(Kind.U64);
                    var bits = Of(Arith.Or, As(lo, u, ConvertOp.Convert), Of(Arith.Shl, As(hi, u, ConvertOp.Convert), Constant(u, 32), u), u);
                    if (kind == Kind.U64) return bits;
                    var signed = As(bits, PType.Of(Kind.I64), ConvertOp.Wrap);
                    return t.IsFixed ? As(signed, t.Element, ConvertOp.Raw) : signed;
                }
                if (kind is Kind.Fixed64 or Kind.Unit64) {
                    var (first, second) = Words(when, lane, at, past);
                    return kind == Kind.Fixed64 ? Metres(first, second) : Turns(first, second);
                }
                var bytes = (uint)(at + (lane * size));
                var low = Load(Place(when, bytes, past), 0);
                if (size < 4) {
                    var place = past is null ? null : Whole(Arith.Add, past, bytes);
                    var shift = place is null ? null : Whole(Arith.And, Whole(Arith.Shl, place, 3), 31);
                    low = shift is null ? Whole(Arith.Shr, low, bytes % 4 * 8) : Of(Arith.Shr, low, Emit(v => new Prove(v, shift, 0, 31, false), "t", PType.U32), PType.U32);
                    var left = (uint)(32 - (size * 8));
                    return kind == Kind.Bool ? Emit(v => new Compare(v, Cmp.Ne, Whole(Arith.And, low, 255), Constant(PType.U32, 0)), "t", PType.Bool)
                        : kind is Kind.U8 or Kind.U16 ? Whole(Arith.And, low, uint.MaxValue >> (int)left)
                        : Of(Arith.Shr, Signed(Whole(Arith.Shl, low, left)), Constant(PType.I32, left), PType.I32);
                }
                return kind switch {
                    Kind.Fixed32 => Scaled(Float(Signed(low)), 1f / 65536),
                    Kind.I32 => Signed(low),
                    Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.Snorm16 or Kind.Float16 or Kind.Float32
                        or Kind.U64 or Kind.I64 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Open or Kind.Ptr => low,
                    Kind.Fixed64 or Kind.Unit64 => throw new UnreachableException($"`{kind}` is read as two words above"),
                };
            }
            Value One(int lane) {
                Value At(string when) => less is null ? From(when, lane) : Apart(when, lane);
                if (moment != Moment.Between || !t.IsFixed) {
                    return At(moment == Moment.Before ? "before" : "now");
                }
                var now = kind == Kind.Unit64 ? null : At("now");
                var before = At("before");
                var way = now is null ? Way(lane, before) : Of(Arith.Sub, now, before, PType.Float32);
                return Of(Arith.Add, before, Of(Arith.Mul, way, Pushed("between", PType.Float32), PType.Float32), PType.Float32);
            }
            var lanes = Enumerable.Range(0, t.Lanes).Select(One).ToArray();
            return lanes.Length == 1 ? lanes[0] : Emit(v => new Construct(v, lanes), "shown", PType.Vec(lanes[0].Type.Kind, lanes.Length));
        }

        /// <summary>Lowers shader math with angles in turns and zero angle for the zero vector. Clamps negative sqrt arguments and pow bases to zero.</summary>
        Value Shaded(Shading s) {
            var t = s.Type.Held!;
            var lanes = s.Args.Max(a => a.Type.Held!.Lanes);
            var type = lanes == 1 ? PType.Float32 : PType.Vec(Kind.Float32, lanes);
            Value Of(ShadeOp op, params Value[] args) => Emit(v => new Shade(v, op, args), "t", args[0].Type);
            Value With(Arith op, Value a, float b) => Emit(v => new Binary(v, op, Mode.Proved, a, Constant(a.Type, Bits(b))), "t", a.Type);
            var x = s.Args.Select(One).Select(v => v.Type == type ? v : Emit(w => new Construct(w, Enumerable.Repeat(v, lanes).ToArray()), "t", type)).ToArray();
            switch (s.Name) {
                case "sqrt": return Of(ShadeOp.Sqrt, With(Arith.Max, x[0], 0));
                case "pow": return Of(ShadeOp.Pow, With(Arith.Max, x[0], 0), x[1]);
                // Strip whole turns with fract before scaling by 2*pi for accuracy.
                case "sin_turns" or "cos_turns": return Of(s.Name == "sin_turns" ? ShadeOp.Sin : ShadeOp.Cos, With(Arith.Mul, Of(ShadeOp.Fract, x[0]), MathF.Tau));
                case "angle_turns": {
                    var (across, up, none) = (Lane(x[0], 0), Lane(x[0], 1), Constant(PType.Float32, 0));
                    Value Zero(Value v) => Emit(c => new Compare(c, Cmp.Eq, v, none), "none", PType.Bool);
                    var nowhere = Emit(v => new Binary(v, Arith.And, Mode.Proved, Zero(across), Zero(up)), "nowhere", PType.Bool);
                    return Emit(v => new Pir.Select(v, nowhere, none, With(Arith.Mul, Of(ShadeOp.Atan2, up, across), 1 / MathF.Tau)), "t", t);
                }
                default: return Of(s.Name switch { "fract" => ShadeOp.Fract, "exp" => ShadeOp.Exp, _ => ShadeOp.SmoothStep }, x);
            }
        }

        /// <summary>Splits off a constant byte offset in <c>0..=int.MaxValue / 2</c> for a load or store, using zero otherwise.</summary>
        (Value Base, int Offset, Seq<Distance> Past) Address(Expr at) {
            while (at is Vouched v) {
                Doubted(v);
                at = v.At;
            }
            if (at is Advance { Over: not null } open) {
                return Known(open) is { } step ? (One(open.From), 0, step.Nth == 0 ? [] : [step]) : (One(at), 0, []);
            }
            return at is Advance { By: Literal n } a && n.Range.Low >= 0 && n.Range.Low * a.Stride <= int.MaxValue / 2 ? (One(a.From), (int)(n.Range.Low * a.Stride), []) : (One(at), 0, []);
        }

        /// <summary>The distance of a step over a type left open if it is to a member or by a constant number of elements, else null.</summary>
        static Distance? Known(Advance a) => a.Member >= 0 ? new Distance(a.Over!.Shape, a.Member, true) : a.By is Literal { Range.Low: var n } && n >= 0 && n <= ushort.MaxValue ? new Distance(a.Over!.Shape, (int)n, false) : null;

        /// <summary>Where the values that hold a <paramref name="type"/> lie in it, with what depends on a type left open.</summary>
        static IEnumerable<(int Offset, Seq<Distance> Past)> Places(Ty type) => type switch {
            { IsOpen: false } => type.Leaves.Select((_, i) => (OffsetIn(type, i), (Seq<Distance>)[])),
            Ty.Record r => r.Members.SelectMany((m, i) => Places(m.Type).Select(p => i == 0 ? p : (p.Offset, [new Distance(r.Shape, i, true), .. p.Past]))),
            // A view lies alike whatever its elements are: its address, and its length unless that is fixed.
            Ty.View v => Places(v with { Element = Ty.Bool }),
            _ when type.Leaves.Count() == 1 => [(0, [])],
            _ => throw new InvalidOperationException($"No place for each value that holds `{type}`"),
        };

        /// <summary>During <c>Believed</c>, emits <c>Prove</c> checks for <c>A + Plus &lt;= B</c> facts on <paramref name="v"/>.</summary>
        void Doubted(Vouched v) {
            if (owner.beliefs is null) {
                return;
            }
            var wide = PType.Of(Kind.I128);
            Value Wide(Expr e) => One(e) is var one && one.Type == wide ? one : Emit(x => new Conversion(x, ConvertOp.Convert, one), "wide", wide);
            foreach (var (a, plus, b) in v.Facts) {
                var (from, to) = (Wide(a), Wide(b));
                var room = Emit(x => new Binary(x, Arith.Sub, Mode.Wrap, to, from), "room", wide);
                var left = Emit(x => new Binary(x, Arith.Sub, Mode.Wrap, room, Constant(wide, Literals.Bits(wide, plus))), "left", wide);
                Emit(x => new Prove(x, left, 0, BigInteger.One << 66, false), "left", wide);
            }
        }

        /// <summary>True if constant <paramref name="v"/> violates <paramref name="e"/>'s range (unreachable path, e.g. <c>while x == 0 or 9 / x &gt; 1</c>).</summary>
        bool Unmet(Value v, Expr e) => regions.SelectMany(r => r.Constants).FirstOrDefault(c => c.Value == v).Key.Item2 is { Count: > 0 } lanes
            && lanes.Select(l => Literals.Value(v.Type.Element, l)).Any(l => l < e.Range.Low || l > e.Range.High || e.Range.ExcludesZero && l == 0);

        /// <summary>Emits a failing proof (<c>-1 in 0..=2^66</c>) for empty ranges of scalar integers, <c>fixed64</c> or <c>unit64</c>.</summary>
        void Unreached(Value v) {
            if (v.Type.IsVector || v.Type.Kind is not (Kind.Fixed64 or Kind.Unit64) && !v.Type.IsInt) return;
            var word = v.Type.IsFixed ? Emit(x => new Conversion(x, ConvertOp.Raw, v), "word", I64) : v;
            var none = Emit(x => new Binary(x, Arith.Sub, Mode.Wrap, word, word), "none", word.Type);
            var wide = PType.Of(Kind.I128);
            var all = word.Type == wide ? none : Emit(x => new Conversion(x, word.Type.Kind == Kind.U128 ? ConvertOp.Wrap : ConvertOp.Convert, none), "all", wide);
            var less = Emit(x => new Binary(x, Arith.Sub, Mode.Wrap, all, Constant(wide, 1)), "less", wide);
            Emit(x => new Prove(x, less, 0, BigInteger.One << 66, false), "less", wide);
        }

        /// <summary>Attaches a range proof to nonliteral values. Skips optional proofs for full or empty ranges and during speculation.</summary>
        Value Proved(Value v, Expr e, bool always) {
            if (e is Literal || (!always && (sooner || e.Range.IsEmpty || e.Range.Low <= Range.Of(v.Type.Element).Low && e.Range.High >= Range.Of(v.Type.Element).High))) {
                return v;
            }
            // Any fitting value suffices on an unreachable path. For Range.Nothing, 1 is safe as a divisor or square root argument.
            if (e.Range.IsEmpty || Unmet(v, e)) {
                return Constant(v.Type, Literals.Bits(v.Type.Element, e.Range.High != 0 ? e.Range.High : e.Range.Low));
            }
            return Emit(x => new Prove(x, v, e.Range.Low, e.Range.High, e.Range.ExcludesZero && e.Range.Low <= 0 && e.Range.High >= 0), v.Name.Split('.')[0], v.Type);
        }

        static ulong Bits(float f) => (uint)BitConverter.SingleToInt32Bits(f);
        /// <summary>Byte offset of <paramref name="leaf"/> in <paramref name="type"/> under state layout (spec/layout.md §2).</summary>
        static int OffsetIn(Ty type, int leaf) => leaf == 0 ? 0 : ModuleSymbol.LeafOffset(type.InMemory(), leaf, LayoutRule.State, out _);

        static PType UIntOf(int bytes) => PType.Of(bytes switch { 1 => Kind.U8, 2 => Kind.U16, 4 => Kind.U32, 8 => Kind.U64, _ => Kind.U128 });

        /// <summary>Scalar lanes of payload <paramref name="of"/>: (leaf, lane or -1, byte offset in <paramref name="e"/>, type).</summary>
        static IEnumerable<(int Leaf, int Lane, int At, PType Type)> Scalars(Ty.Enum e, Ty of) => of.Leaves.SelectMany((t, i) => Enumerable.Range(0, t.Lanes).Select(k =>
            (i, t.IsVector ? k : -1, e.Placed.Room + ModuleSymbol.LeafOffset(of.ToLayout(), i, LayoutRule.State, out _) + (k * t.Kind.Size), t.Element)));

        /// <summary>Packs an enum tag and payload into words; unused bytes are zero.</summary>
        Value[] Packed(Filled f) {
            var (e, types) = (f.Enum, f.Enum.WordTypes.ToArray());
            var size = types[0].Width / 8;
            var words = new Value?[types.Length];
            void Join(int at, Value bits) {
                var type = types[at / size];
                var wide = As(bits, type, ConvertOp.Convert);
                var there = at % size == 0 ? wide : Emit(v => new Binary(v, Arith.Shl, Mode.Proved, wide, Constant(type, (uint)(at % size * 8))), "t", type);
                words[at / size] = words[at / size] is { } other ? Emit(v => new Binary(v, Arith.Or, Mode.Proved, other, there), "t", type) : there;
            }
            var holds = f.Holds is null ? [] : Eval(f.Holds);
            if (f.Name.Number != 0) {
                words[0] = Constant(types[0], (UInt128)f.Name.Number);
            }
            foreach (var (leaf, lane, at, type) in f.Holds is null ? [] : Scalars(e, f.Name.Of!)) {
                var x = lane < 0 ? holds[leaf] : Lane(holds[leaf], lane);
                var plain = UIntOf(type.Kind.Size);
                // bool -> 0/1, fixed -> raw bits, signed -> unsigned bits.
                x = type.Kind == Kind.Bool ? Emit(v => new Pir.Select(v, x, Constant(plain, 1), Constant(plain, 0)), "t", plain)
                    : As(type.IsFixed ? As(As(x, type.Kind == Kind.Fixed32 ? PType.Fixed64 : type, ConvertOp.Convert), PType.Of(Kind.I64), ConvertOp.Raw) : x, plain, ConvertOp.Wrap);
                Join(at, type.Width == 128 ? As(x, PType.Of(Kind.U64), ConvertOp.Wrap) : x);
                if (type.Width == 128) {
                    Join(at + 8, As(Emit(v => new Binary(v, Arith.Shr, Mode.Proved, x, Constant(plain, 64)), "t", plain), PType.Of(Kind.U64), ConvertOp.Wrap));
                }
            }
            return [.. words.Select((w, i) => w ?? Constant(types[i], 0))];
        }

        /// <summary>Unpacks an enum tag (when <see cref="Taken.Name"/> is <see langword="null"/>) or payload from words.</summary>
        Value[] Unpacked(Taken t) {
            var (e, words) = ((Ty.Enum)t.From.Type, Eval(t.From));
            if (t.Name?.Of is not { } of) {
                return [As(words[0], PType.Of(Kind.U8), ConvertOp.Wrap)];
            }
            var size = words[0].Type.Width / 8;
            Value Bits(int at, PType type) {
                var word = words[at / size];
                return As(at % size == 0 ? word : Emit(v => new Binary(v, Arith.Shr, Mode.Proved, word, Constant(word.Type, (uint)(at % size * 8))), "t", word.Type), type, ConvertOp.Wrap);
            }
            Value Number(int at, PType type) {
                if (type.Width == 128) {
                    var (low, high) = (As(Bits(at, PType.Of(Kind.U64)), PType.Of(Kind.U128), ConvertOp.Convert), As(Bits(at + 8, PType.Of(Kind.U64)), PType.Of(Kind.U128), ConvertOp.Convert));
                    var up = Emit(v => new Binary(v, Arith.Shl, Mode.Proved, high, Constant(high.Type, 64)), "t", high.Type);
                    return As(Emit(v => new Binary(v, Arith.Or, Mode.Proved, low, up), "t", low.Type), type, ConvertOp.Wrap);
                }
                if (type.Kind == Kind.Bool) {
                    var bit = Bits(at, PType.Of(Kind.U8));
                    return Emit(v => new Compare(v, Cmp.Ne, bit, Constant(bit.Type, 0)), "t", PType.Bool);
                }
                if (!type.IsFixed) {
                    return Bits(at, type);
                }
                var raw = As(Bits(at, type.Kind == Kind.Fixed32 ? PType.I32 : PType.Of(Kind.I64)), PType.Of(Kind.I64), ConvertOp.Convert);
                // fixed32 and fixed64 exclude the signed minimum so negation fits. unit64 admits it.
                var held = Emit(v => new Prove(v, raw, Range.Of(type).Low, Range.Of(type).High, false), "held", raw.Type);
                return type.Kind == Kind.Fixed32 ? As(As(held, PType.Fixed64, ConvertOp.Raw), type, ConvertOp.Narrow) : As(held, type, ConvertOp.Raw);
            }
            return [.. Scalars(e, of).GroupBy(s => s.Leaf).Select(leaf => {
                var lanes = leaf.Select(s => Number(s.At, s.Type)).ToArray();
                return leaf.First().Lane < 0 ? lanes[0] : Emit(v => new Construct(v, lanes), "t", of.Leaves.ElementAt(leaf.Key));
            })];
        }

        Value Lane(Value v, int lane) => Emit(x => new Extract(x, v, lane), "t", v.Type.Element);

        Value[] Chosen(Value condition, Ty type, Func<Value[]> a, Func<Value[]> b, Answers answers = default) {
            var chosen = new Variable("t", type, VariableKind.Local, default);
            now[chosen] = Zeros(type);
            Either(condition, [chosen], () => now[chosen] = a(), () => now[chosen] = b(), answers);
            var values = now[chosen];
            now.Remove(chosen);
            return values;
        }

        readonly Dictionary<int, Value[]> previous = [];

        // Module numbers are constants; convert to shown form in shaders.
        Value Given(Variable v) {
            var lanes = owner.numbers[v.Index];
            return Constant(v.Type.Held!, [.. v.Of is { } number ? lanes.Select(b => Checker.AsShown(number.Type.Held!, v.Type.Held!, b)) : lanes]);
        }

        Value[] Previous(Variable v) {
            // Old block is immutable: cache top-level loads (regions.Count == 1).
            if (regions.Count > 1) {
                return LoadAll(owner.module.Previous!, v.Index, v.Type, Old!);
            }
            if (!previous.TryGetValue(v.Index, out var values)) {
                previous.Add(v.Index, values = LoadAll(owner.module.Previous!, v.Index, v.Type, Old!));
            }
            return values;
        }

        /// <summary>What a call hands over for the types that its callee leaves open.</summary>
        static Filler[] Given(Seq<Ty>? with) => [.. (with ?? []).Select(t => new Filler.Type(t.Shape))];

        Value[] Call(Invoke i) {
            if (i.Callee is Callee.Given || i.Args.Any(a => a is Handed)) return Giving(i);
            // Pass scalar int/fixed range proofs so inlining keeps caller bounds, and one for the length of a slice, by which the callee's loops over it end.
            var args = i.Args.SelectMany(a => a.Type is Ty.Plain { IsWhole: true, Type.IsWide: false } || a.Type.Held is { IsFixed: true, IsVector: false } ? [Proved(One(a), a, false)]
                : a is Build { Type: Ty.View, Parts: [var at, var length] } ? [.. Eval(at), Proved(One(length), length, false)] : Eval(a)).ToList();
            Value[] Results(IEnumerable<PType> types) => [.. types.Select(t => new Value(Fresh("r"), t))];
            var results = Results(i.Type.Leaves);
            switch (i.Callee) {
                case Callee.Local l when Cycle?.Functions.Contains(l.Function.Name) == true && Cycle.Counts:
                    if (!i.Allowed) FaultPast(l.Function);
                    if (DepthLeft is { } depth) args.Add(l.Function.Limits is { CountsDepth: true } ? Less(depth) : depth);
                    if (CallsLeft is { } calls) args.Add(calls);
                    Add(new Pir.Call(results, l.Function.Name + Cycle.Suffix, args.ToArray()) { With = Given(l.With) });
                    break;
                case Callee.Local l:
                    Add(new Pir.Call(results, l.Function.Name, args.ToArray()) { With = Given(l.With) });
                    break;
                case Callee.Outside o:
                    Add(new Pir.Call(results, o.External.Name, args.ToArray()) { With = Given(o.With) });
                    break;
                case Callee.HostEntry h: {
                    var entry = Emit(v => new Load(v, args[0], HostTable.Offset(h.Index)), HostTable.Entries[h.Index].Name, PType.Ptr);
                    Add(new CallPointer(results, Convention.Puck, false, entry, args.Skip(1).ToArray()));
                    break;
                }
                case Callee.Pointer p:
                    Add(new CallPointer(results, p.External.Convention, p.External.Variadic, args[0], args.Skip(1).ToArray()));
                    break;
            }
            return results;
        }

        Value Less(Value left) => Emit(v => new Binary(v, Arith.Sub, Mode.Wrap, left, Constant(PType.U32, 1)), "left", PType.U32);
        Value Any(Value left) => Emit(v => new Compare(v, Cmp.Ne, left, Constant(PType.U32, 0)), "more", PType.Bool);

        /// <summary>Takes one call off those that are left in all if there is one and <paramref name="besides"/> holds, and returns whether it did.</summary>
        Value Counted(Value? besides = null) {
            var left = Emit(v => new Load(v, CallsLeft!, 0), "left", PType.U32);
            var more = Any(left);
            var allowed = besides is null ? more : Emit(v => new Binary(v, Arith.And, Mode.Proved, besides, more), "more", PType.Bool);
            var less = Less(left);
            Keep(CallsLeft!, Emit(v => new Pir.Select(v, allowed, less, left), "left", PType.U32));
            return allowed;
        }

        /// <summary>Returns whether the limits of <paramref name="f"/> allow one more call from here, and counts it if they do.</summary>
        Value AllowedAgain(FunctionSymbol f) {
            if (Cycle?.Functions.Contains(f.Name) != true) {
                return Constant(PType.Bool, 1);
            }
            var deeper = DepthLeft is { } depth && f.Limits!.CountsDepth ? Any(depth) : null;
            return CallsLeft is not null && f.Limits!.Bound > 0 ? Counted(deeper) : deeper ?? Constant(PType.Bool, 1);
        }

        /// <summary>Ends in a fault if the limits of <paramref name="f"/> allow no more calls from here, and counts the call otherwise.</summary>
        void FaultPast(FunctionSymbol f) {
            void Unless(Value more, string text) => Either(more, [], () => { }, () => Add(new Pir.Fault(Emit(v => new AddressOf(v, text), "at", PType.Ptr))));
            if (DepthLeft is { } depth && f.Limits is { CountsDepth: true }) Unless(Any(depth), Cycle!.Faults[f.Name].Depth);
            if (CallsLeft is not null && f.Limits is { Bound: > 0 }) Unless(Counted(), Cycle!.Faults[f.Name].Bound);
        }
    }
}
