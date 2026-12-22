using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// Verifies SSA form, dominance, structured control flow, types, iteration limits, effects, calls, shader stages, and GPU subset rules.
/// </summary>
public static class Verifier {
    public static void Verify(Module m) {
        var pushes = new Dictionary<string, PushBlock>(StringComparer.Ordinal);
        foreach (var p in m.PushBlocks) {
            Require.That(pushes.TryAdd(p.Name, p), "PIR12", $"Push block `{p.Name}` is declared more than once. Give each push block a unique name.");
            CheckPushLayout(p);
        }
        var functions = new Dictionary<string, Function>(StringComparer.Ordinal);
        foreach (var f in m.Functions) {
            Require.That(functions.TryAdd(f.Name, f), "PIR12", $"Function `@{f.Name}` is declared more than once. Give each function a unique name.");
        }
        var behaviours = m.Functions.SelectMany(f => f.Takes).OfType<Behaviour>().ToDictionary(t => t.Name, StringComparer.Ordinal);
        var externals = new Dictionary<string, External>(StringComparer.Ordinal);
        var symbols = new Dictionary<string, PType?>(StringComparer.Ordinal);
        foreach (var e in m.Externals) {
            Require.That(!functions.ContainsKey(e.Name) && externals.TryAdd(e.Name, e), "PIR12", $"External `@{e.Name}` is declared more than once or collides with a defined function. Give each symbol a unique name.");
            Require.That(e.Convention != Convention.Puck || !e.Variadic, "PIR04", $"External `@{e.Name}` is variadic, which the Puck calling convention does not support. Declare explicit parameters.");
            Require.That(e.Convention == Convention.Puck || e.Effect == Effect.Node, "PIR08", $"Foreign external `@{e.Name}` has effect `{e.Effect.ToString().ToLowerInvariant()}`; expected `node`");
        }
        foreach (var t in m.Tables) {
            Require.That(symbols.TryAdd(t.Name, t.Element), "PIR12", $"Table `@{t.Name}` is declared more than once. Give each table a unique name.");
            Require.That(!t.Element.IsVector && t.Element.Kind != Kind.Ptr && t.Values.Count > 0, "PIR04", $"Table `@{t.Name}` has {t.Values.Count} {(t.Values.Count == 1 ? "element" : "elements")} of `{t.Element}`; tables must be nonempty arrays of non-pointer scalars");
        }
        var tables = m.Tables.ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var c in m.Cells) {
            Require.That(symbols.TryAdd(c, null), "PIR12", $"Cell `@{c}` shares its name with a table or another cell");
        }
        foreach (var f in m.Functions) {
            Require.That(f.Inbound == Convention.Puck || (f.Effect == Effect.Node && f.Stage == Stage.None), "PIR08", $"Callback `@{f.Name}` uses foreign inbound convention with effect `{f.Effect.ToString().ToLowerInvariant()}`; expected non-stage function with effect `node`");
            if (f.Stage == Stage.None && f.Effect != Effect.Gpu) {
                Require.That(symbols.TryAdd(f.Name, null), "PIR12", $"CPU function `@{f.Name}` collides with a table or cell name. Give each symbol a unique name.");
            }
        }
        foreach (var f in m.Functions) {
            // A stage's push block and bindings are few, and a stage is verified each time.
            var needs = f.Stage == Stage.None ? Needs(f) : null;
            if (needs is null || !right.TryGetValue(f, out var had) || had != needs) {
                new FunctionCheck(f, functions, pushes, externals, symbols, tables, behaviours).Run();
                if (needs is not null) right.AddOrUpdate(f, needs);
            }
        }
        Recursive(m, functions);
        // Re-check every helper reachable from GPU code under GPU effect rules (once per helper).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AsGpu(Function caller) {
            foreach (var helper in Calls(caller.Body).Where(functions.ContainsKey).Select(name => functions[name]).Where(h => h.Effect != Effect.Gpu && seen.Add(h.Name))) {
                new FunctionCheck(helper with { Effect = Effect.Gpu }, functions, pushes, externals, symbols, tables, behaviours).Run();
                AsGpu(helper);
            }
        }
        foreach (var f in m.Functions.Where(f => f.Effect == Effect.Gpu)) {
            AsGpu(f);
        }

        // All that a function's check reads of the module besides the function itself, found by the names in it.
        string Needs(Function f) {
            var text = new StringBuilder();
            foreach (var name in NamesIn(f)) {
                text.Append(name).Append(' ');
                if (externals.TryGetValue(name, out var e)) text.Append("external ").Append(e.Convention).Append(' ').Append(e.Effect).Append(e.Variadic ? " variadic " : " ").AppendJoin(',', e.Params).Append(" -> ").AppendJoin(',', e.Results);
                if (functions.TryGetValue(name, out var g)) text.Append("function ").Append(g.Stage).Append(' ').Append(g.Inbound).Append(' ').Append(g.Effect).Append(' ').AppendJoin(',', g.Params.Select(p => p.Type)).Append(" -> ").AppendJoin(',', g.Results);
                if (functions.GetValueOrDefault(name) is { Takes.Count: > 0 } h) foreach (var taken in h.Takes) text.Append(' ').Append(taken.Name);
                if (behaviours.TryGetValue(name, out var b)) text.Append("behaviour ").AppendJoin(',', b.Params).Append(" -> ").AppendJoin(',', b.Results);
                if (symbols.TryGetValue(name, out var element)) text.Append(" symbol ").Append(element);
                if (tables.TryGetValue(name, out var t)) text.Append(" table ").Append(t.Values.Count);
                text.Append('\n');
            }
            return text.ToString();
        }
    }

    /// <summary>The functions that were found right, each with what its check then read of its module. A <see cref="Function"/> never changes.</summary>
    static readonly ConditionalWeakTable<Function, string> right = [];
    /// <summary>The symbols that each function names.</summary>
    static readonly ConditionalWeakTable<Function, string[]> Named = [];
    internal static string[] NamesIn(Function f) => Named.GetValue(f, Names);
    static string[] Names(Function f) => [.. Rewrite.All(f.Body).SelectMany(i => i switch { Call c => [c.Callee, .. c.With.SelectMany(w => w.Symbols)], Lookup l => [l.Table], AddressOf a => [a.Symbol], Split s => [s.Body], _ => Array.Empty<string>() }).Distinct()];
    /// <summary>The functions that each function may run: those it calls, those it hands to a call, and the steps of its <c>split</c>.</summary>
    static readonly ConditionalWeakTable<Function, string[]> Run = [];
    /// <summary>
    /// The functions that <paramref name="f"/> may run. A name whose address it takes is not among them: taking an address runs nothing,
    /// so a function that gives its own address to somebody does not call itself.
    /// </summary>
    internal static string[] Callees(Function f) => Run.GetValue(f, static f =>
        [.. Rewrite.All(f.Body).SelectMany(i => i switch { Call c => [c.Callee, .. c.With.SelectMany(w => w.Symbols)], Split s => [s.Body], _ => Array.Empty<string>() }).Distinct()]);

    static void CheckPushLayout(PushBlock p) {
        var fields = p.Members.Select(x => new Field(x.Name, ToLayout(x.Type))).ToArray();
        LayoutDescriptor d;
        try {
            d = new LayoutDescriptor(LayoutRule.Gpu, new StructType(fields));
        } catch (Refusal r) {
            throw new Refusal("PIR10", $"Push block `{p.Name}`: {r.Text}");
        }
        var (_, _, offsets) = Measure.Struct(d.Root, LayoutRule.Gpu);
        for (var i = 0; i < offsets.Length; i++) {
            Require.That(p.Members[i].Offset == offsets[i], "PIR10", $"Push block `{p.Name}` member `{p.Members[i].Name}` offset is `{p.Members[i].Offset}`; expected `{offsets[i]}` under GPU layout rules (`std430`)");
        }
        Require.That(p.Size == d.Size, "PIR10", $"Push block `{p.Name}` size is {p.Size} {(p.Size == 1 ? "byte" : "bytes")}; expected {d.Size} {(d.Size == 1 ? "byte" : "bytes")} under GPU layout rules");
    }

    /// <summary>Converts a scalar or vector PIR type to a layout type for push block validation.</summary>
    public static LType ToLayout(PType t) {
        Require.That(t.Kind != Kind.Ptr, "PIR10", "Push blocks cannot contain pointer types. Pass values instead of addresses.");
        return t.IsVector ? new VecType(t.Kind, t.Lanes) : LType.Of(t.Kind);
    }

    static IEnumerable<string> Calls(Region r) {
        foreach (var i in r.Body) {
            if (i is Call c) {
                yield return c.Callee;
            }
            if (i is Split s) {
                yield return s.Body;
            }
            foreach (var sub in i.Regions) {
                foreach (var x in Calls(sub)) {
                    yield return x;
                }
            }
        }
    }

    /// <summary>Requires every cycle of calls to have a known depth (<c>PIR09</c>), and shaders to have none.</summary>
    static void Recursive(Module m, Dictionary<string, Function> functions) {
        var recursion = Recursion.Of(m);
        if (recursion.IsEmpty) return;
        foreach (var f in m.Functions.Where(f => recursion.Cycle(f.Name) != 0)) {
            var proved = recursion.Proved(f.Name);
            Require.That(proved == 0 || f.Depth > 0, "PIR09", $"Call cycle through `@{f.Name}` has no known depth: `{Path(f, g => recursion.Proved(g.Name) == proved && !g.Counted)}`. State `depth N calls M` on each function of the cycle, or `depth N counted calls M` on one of them.");
            Require.That(f.Effect != Effect.Gpu, "PIR11", $"Call cycle through `@{f.Name}`, which is `gpu` code: `{Path(f, g => recursion.Cycle(g.Name) == recursion.Cycle(f.Name))}`. SPIR-V allows no cycle of calls. Use a bounded loop.");
        }
        foreach (var f in m.Functions.Where(f => recursion.Cycle(f.Name) != 0)) {
            var split = Rewrite.All(f.Body).OfType<Split>().FirstOrDefault(s => recursion.Cycle(s.Body) == recursion.Cycle(f.Name));
            Require.That(split is null, "PIR09", $"The steps `@{split?.Body}` of a `split` in `@{f.Name}` call that function again. Its open calls would lie on several threads. Keep the loop as it is.");
        }
        var together = m.Functions.Where(f => f.Counted && recursion.Cycle(f.Name) != 0).GroupBy(f => recursion.Cycle(f.Name)).Concat(m.Functions.Where(f => recursion.Proved(f.Name) != 0).GroupBy(f => recursion.Proved(f.Name)));
        if (together.FirstOrDefault(c => c.Any(f => (f.Depth, f.Calls) != (c.First().Depth, c.First().Calls))) is { } cycle) {
            throw new Refusal("PIR09", $"Functions of one call cycle state different limits: {string.Join(", ", cycle.Select(f => $"`@{f.Name}` depth {f.Depth} calls {f.Calls}"))}. Their calls add up, so state the same on each.");
        }

        // The shortest way from a function back to itself.
        string Path(Function from, Func<Function, bool> within) {
            var (before, waiting) = (new Dictionary<string, string>(StringComparer.Ordinal), new Queue<string>([from.Name]));
            while (waiting.TryDequeue(out var name)) {
                foreach (var next in Callees(functions[name]).Where(n => functions.TryGetValue(n, out var g) && within(g) && before.TryAdd(n, name))) {
                    if (next != from.Name) {
                        waiting.Enqueue(next);
                        continue;
                    }
                    List<string> path = [next];
                    do path.Add(before[path[^1]]); while (path[^1] != from.Name);
                    return string.Join(" -> ", Enumerable.Reverse(path).Select(n => "@" + n));
                }
            }
            return "@" + from.Name;
        }
    }

    sealed class FunctionCheck(Function f, Dictionary<string, Function> functions, Dictionary<string, PushBlock> pushes, Dictionary<string, External> externals, Dictionary<string, PType?> symbols, Dictionary<string, Table> tables, Dictionary<string, Behaviour> behaviours) {
        readonly Dictionary<string, PType> names = new(StringComparer.Ordinal);
        readonly List<HashSet<string>> scopes = [];
        /// <summary>Maps SSA value names to proven inclusive bounds (constants or <c>prove</c> instructions).</summary>
        readonly Dictionary<string, (BigInteger Low, BigInteger High, bool NotZero)> facts = new(StringComparer.Ordinal);

        /// <summary>Sentinel range spanning beyond every numeric type for values with no proof.</summary>
        static readonly (BigInteger Low, BigInteger High) Unproved = (-(BigInteger.One << 256), BigInteger.One << 256);

        string Where => $"in @{f.Name}";

        public void Run() {
            Header();
            scopes.Add([]);
            foreach (var p in f.Params) {
                Define(p);
            }
            Region(f.Body.Body, "function");
            scopes.RemoveAt(scopes.Count - 1);
        }

        void Header() {
            Require.That(f.Holds.Count == 0 || f.Holds.Count == f.Params.Count && f.Holds.Zip(f.Params).All(h => h.First == default || h.First.Bytes >= 0 && h.Second.Type == PType.Ptr && (h.First.Times is not { } n || n.Type == PType.Of(Kind.U64) && f.Params.Contains(n))), "PIR10", $"Function `@{f.Name}`: the bytes behind its parameters do not match them. Give a number of bytes only to a `ptr`, and count them by a `u64` parameter.");
            Require.That(f.ParamBindings.Count == f.Params.Count && f.ResultBindings.Count == f.Results.Count, "PIR10", $"Function `@{f.Name}`: binding count must match parameter and result counts");
            foreach (var t in f.Params.Select(p => p.Type).Concat(f.Results)) {
                TypeAllowed(t, "a parameter or result");
            }
            if (f.Stage == Stage.None) {
                Require.That(f.ParamBindings.All(b => b is null) && f.ResultBindings.All(b => b is null), "PIR10", $"Function `@{f.Name}`: only shader stage entries may bind parameters or results. Remove the bindings or declare a stage.");
                Require.That(f.Push is null || f.Effect == Effect.Gpu && pushes.ContainsKey(f.Push), "PIR10", $"Function `@{f.Name}`: only shader stage entries and their blocks may declare a push block. Declare a stage or remove `push`.");
                return;
            }
            Require.That(f.Effect == Effect.Gpu, "PIR10", $"Function `@{f.Name}`: shader stage entry must have effect `gpu`, found `{f.Effect.ToString().ToLowerInvariant()}`");
            Require.That(f.ParamBindings.All(b => b is not null) && f.ResultBindings.All(b => b is not null), "PIR10", $"Function `@{f.Name}`: every parameter and result of a shader stage entry must have a binding");
            if (f.Push is { } push) {
                Require.That(pushes.ContainsKey(push), "PIR10", $"Function `@{f.Name}`: push block `{push}` is not declared in this module");
            }
            Require.That(f.Stage == Stage.Compute ? f.LocalSize.Count == 3 && f.LocalSize.All(n => n >= 1) : f.LocalSize.Count == 0, "PIR10", $"Function `@{f.Name}` has invalid local size. Compute entries require `local(x, y, z)` with three positive dimensions. Other stages omit it.");
            var locations = new HashSet<int>();
            var builtins = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < f.Params.Count; i++) {
                var b = f.ParamBindings[i]!;
                Require.That(b.Builtin == "location" || builtins.Add(b.Builtin), "PIR10",
                    $"Function `@{f.Name}`: built-in binding `@{b.Builtin}` is used more than once. Reuse the existing parameter.");
                var t = f.Params[i].Type;
                // Each stage names its built-ins, an open set of words: a word that a stage does not have is refused.
                var ok = f.Stage switch {
                    Stage.Vertex => b.Builtin switch { "vertex_index" or "instance_index" => t == PType.I32, "location" => b.Location >= 0 && locations.Add(b.Location), _ => false },
                    Stage.Fragment => b.Builtin switch { "frag_coord" => t == PType.Vec(Kind.Float32, 4), "location" => b.Location >= 0 && locations.Add(b.Location), _ => false },
                    Stage.Compute => b.Builtin is "global_id" or "local_id" or "group_id" && t == PType.Vec(Kind.U32, 3),
                    Stage.None => false,
                };
                Require.That(ok, "PIR10", $"Function `@{f.Name}`: parameter `{f.Params[i]}` binding `{b}` with type `{t}` is invalid or already used for stage `{f.Stage.ToString().ToLowerInvariant()}`");
            }
            locations.Clear();
            var positions = 0;
            for (var i = 0; i < f.Results.Count; i++) {
                var b = f.ResultBindings[i]!;
                var t = f.Results[i];
                var ok = f.Stage switch {
                    Stage.Vertex => b.Builtin switch { "position" => t == PType.Vec(Kind.Float32, 4) && ++positions == 1, "location" => b.Location >= 0 && locations.Add(b.Location), _ => false },
                    Stage.Fragment => b.Builtin switch { "frag_depth" => t == PType.Float32 && ++positions == 1, "location" => b.Location >= 0 && locations.Add(b.Location), _ => false },
                    Stage.Compute => b.Builtin == "element" && b.Location is > 0 and <= 65535 * FramePass.Group &&
                        t is { IsNumeric: true, OnGpu: true, Width: 32 or 64 } && builtins.Contains("global_id") &&
                        f.LocalSize.SequenceEqual(new[] { FramePass.Group, 1, 1 }) && f.Push is { } frame && pushes[frame].Members.Any(m => m.Name == "work" && m.Type == PType.U32),
                    Stage.None => false,
                };
                Require.That(ok, "PIR10", $"Function `@{f.Name}`: result {i} binding `{b}` with type `{t}` is invalid or already used for stage `{f.Stage.ToString().ToLowerInvariant()}`");
            }
            if (f.Stage == Stage.Vertex) {
                Require.That(positions == 1, "PIR10", $"Function `@{f.Name}`: vertex entry must return exactly one `float32x4` `@position` result");
            }
            Require.That(f.Stage != Stage.Compute || f.Results.Count <= 1, "PIR10", $"Function `@{f.Name}`: return at most one element per invocation.");
        }

        void TypeAllowed(PType t, string what) {
            Require.That(!t.IsFloat || f.Effect.HasFlag(Effect.Floats), "PIR08", $"Function `@{f.Name}`: {what} has floating-point type `{t}`, disallowed under effect `{Named(f.Effect)}`. Use a type allowed by the effect.");
            Require.That(f.Effect != Effect.Gpu || t.IsOpen || t.OnGpu || t.Kind == Kind.Float16, "PIR11", $"Function `@{f.Name}`: {what} has type `{t}`, outside the GPU subset. Convert on the CPU first.");
        }

        void Define(Value v) {
            Require.That(!v.Type.IsOpen || v.Type.At < f.Types && !v.Type.IsVector, "PIR04", $"Function `@{f.Name}`: `{v}` has the type `{v.Type}`, but the function leaves {f.Types} {(f.Types == 1 ? "type" : "types")} open.");
            Require.That(names.TryAdd(v.Name, v.Type), "PIR02", $"Function `@{f.Name}`: SSA value `{v}` is defined more than once. Rename one definition.");
            scopes[^1].Add(v.Name);
            if (v.Type.IsFloat || f.Effect == Effect.Gpu) TypeAllowed(v.Type, v.ToString());
        }

        void Use(Value v) {
            Require.That(scopes.Any(s => s.Contains(v.Name)), "PIR03", $"Function `@{f.Name}`: SSA value `{v}` is not defined on any enclosing path. Define it before use in this or an enclosing region.");
            Require.That(names[v.Name] == v.Type, "PIR04", $"Function `@{f.Name}`: `{v}` was defined as `{names[v.Name]}`, used as `{v.Type}`. Use the defined type or insert a conversion.");
        }

        /// <summary>Validates a region and checks that its terminator matches <paramref name="kind"/>.</summary>
        Instr Region(Seq<Instr> body, string kind) {
            Require.That(body.Count > 0 && body[^1].IsTerminator, "PIR05", $"Function `@{f.Name}`: `{kind}` region must end with `{(kind == "loop" ? "next" : kind == "if" ? "yield" : "return")}`");
            for (var i = 0; i < body.Count; i++) {
                var instr = body[i];
                Require.That(i == body.Count - 1 || !instr.IsTerminator, "PIR05", $"Function `@{f.Name}`: terminator `{Name(instr)}` is followed by unreachable instructions. Move it last or remove trailing instructions.");
                Instruction(instr);
            }
            var end = body[^1];
            var ok = kind switch { "function" => end is Return, "if" => end is Yield, "loop" => end is Next, _ => false };
            Require.That(ok, "PIR05", $"Function `@{f.Name}`: `{kind}` region must end with `{(kind == "loop" ? "next" : kind == "if" ? "yield" : "return")}`, found `{Name(end)}`");
            return end;
        }

        /// <summary>Checks that a shape holds only types that this function leaves open.</summary>
        void Known(Shape s) {
            switch (s) {
                case Shape.Leaf l: Require.That(!l.Type.IsOpen || l.Type.At < f.Types, "PIR04", $"Function `@{f.Name}`: the shape `{l}` is not open here."); break;
                case Shape.Many m: Known(m.Each); break;
                case Shape.Parts p: foreach (var e in p.Each) Known(e); break;
            }
        }

        bool discards;

        static string Name(Instr i) => i.GetType().Name.ToLowerInvariant();

        void Instruction(Instr instr) {
            foreach (var u in instr.Uses) {
                Use(u);
            }
            Effects(instr);
            // A value of an open type can only move, be compared and be hashed.
            Require.That(instr is Load or Store or Select or Compare or HashValues or Call or If or Loop or Yield or Next or Return || instr is Const { Lanes: [var zero] } && zero == 0 || !instr.Uses.Concat(instr.Defines).Any(v => v.Type.IsOpen),
                "PIR04", $"Function `@{f.Name}`: `{Name(instr)}` cannot take or give a value of an open type.");
            foreach (var step in instr switch { Load l => l.Past, Store s => s.Past, Offset o => o.Past, _ => [] }) {
                Known(step.Of);
                Require.That(step.Nth >= 0 && (!step.Part || step.Of is Shape.Parts p && step.Nth < p.Each.Count), "PIR04", $"Function `@{f.Name}`: `{Name(instr)}` goes past `{step}`, which is no place.");
            }
            if (instr is Indexed { Of: { } of }) Known(of);
            Typecheck(instr);
            Facts(instr);
            switch (instr) {
                case Discard:
                    Require.That(discards, "PIR05", $"Function `@{f.Name}`: `discard` must appear alone before `yield` in the `then` branch of a result-free `if` without `else` in a fragment entry");
                    break;
                case If i: {
                    discards = f.Stage == Stage.Fragment && i.Results.Count == 0 && i.Else is null && i.Then.Body is [Discard, Yield];
                    Require.That(i.Cond.Type == PType.Bool, "PIR04", $"Function `@{f.Name}`: `if` condition `{i.Cond}` must have type `bool`, found `{i.Cond.Type}`");
                    Require.That(i.Else is not null || i.Results.Count == 0, "PIR05", $"Function `@{f.Name}`: `if` returning values requires an `else` region yielding matching values");
                    foreach (var r in i.Regions) {
                        scopes.Add([]);
                        var y = (Yield)Region(r.Body, "if");
                        Matches(y.Values, i.Results.Select(v => v.Type), "the if's results");
                        scopes.RemoveAt(scopes.Count - 1);
                    }
                    break;
                }
                case Loop l: {
                    Require.That(l.Bound >= 1 && l.Bound <= uint.MaxValue + (l.Ends ? 1L : 0) || l.Bound == 0 && l.Ends && f.Effect == Effect.Node, "PIR07", $"Function `@{f.Name}`: loop iteration limit `{l.Bound}` is invalid; expected `1..=(2^32 - 1)`, `2^32` with `ends`, or `0` with `ends` in `node` code");
                    var carried = l.Body.Params.Skip(l.Index ? 1 : 0).ToList();
                    Require.That(!l.Index || l.Body.Params[0].Type == PType.U32, "PIR04", $"Function `@{f.Name}`: loop index parameter must have type `u32`");
                    Matches(l.Inits, carried.Select(c => c.Type), "the loop's initial values");
                    Require.That(l.Results.Count == carried.Count, "PIR06", $"Function `@{f.Name}`: loop carries {carried.Count} {(carried.Count == 1 ? "value" : "values")} but declares {l.Results.Count} {(l.Results.Count == 1 ? "result" : "results")}. Match result count to carried values.");
                    Matches(l.Results, carried.Select(c => c.Type), "the loop's results");
                    scopes.Add([]);
                    foreach (var p in l.Body.Params) {
                        Define(p);
                    }
                    var n = (Next)Region(l.Body.Body, "loop");
                    Require.That(!l.Ends || n.While is not null, "PIR07", $"Function `@{f.Name}`: loop marked `ends` requires a `while` condition on `next`");
                    Matches(n.Values, carried.Select(c => c.Type), "next's values");
                    Require.That(n.While is null || n.While.Type == PType.Bool, "PIR04", $"Function `@{f.Name}`: `next while` condition must be `bool`, found `{n.While?.Type}`");
                    scopes.RemoveAt(scopes.Count - 1);
                    break;
                }
                case Return r:
                    Matches(r.Values, f.Results, "the function's results");
                    break;
            }
            foreach (var d in instr.Defines) {
                Define(d);
            }
        }

        /// <summary>Verifies range proofs required for division, remainder, shifts, <c>sqrt</c>, and table lookups (<c>PIR13</c>).</summary>
        void Facts(Instr instr) {
            (BigInteger Low, BigInteger High, bool NotZero) Known(Value v) => facts.TryGetValue(v.Name, out var f) ? f : (Unproved.Low, Unproved.High, false);
            switch (instr) {
                case Const c when c.Result.Type is { IsInt: true } or { IsFixed: true }: {
                    var lanes = c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l)).ToList();
                    facts[c.Result.Name] = (lanes.Min(), lanes.Max(), lanes.All(l => l != 0));
                    break;
                }
                case Prove p:
                    Require.That(p.Low <= p.High, "PIR04", $"Function `@{f.Name}`: `prove` range `{p.Low}..={p.High}` for `{p.A}` is empty. Put the lower bound first.");
                    var (low0, high0, _) = Known(p.A);
                    var (least0, most0) = p.A.Type.IsFixed ? (-(BigInteger)Fixed.Max(p.A.Type.Kind) - 1, (BigInteger)Fixed.Max(p.A.Type.Kind)) : (Int.MinOf(p.A.Type.Kind), Int.MaxOf(p.A.Type.Kind));
                    Require.That(p.Low >= least0 && p.High <= most0, "PIR04", $"Function `@{f.Name}`: `prove` range `{p.Low}..={p.High}` for `{p.A}` exceeds the raw storage range for `{p.A.Type.Element}` (`{least0}..={most0}`)");
                    Require.That(p.High >= low0 && p.Low <= high0 && !(p.NotZero && low0 == 0 && high0 == 0), "PIR13", $"Function `@{f.Name}`: `prove` asserts `{p.A}` in `{p.Low}..={p.High}`{(p.NotZero ? " (nonzero)" : "")}, contradicting known range `{low0}..={high0}`");
                    facts[p.Result.Name] = (p.Low, p.High, p.NotZero || p.Low > 0 || p.High < 0);
                    break;
                case Unary { Op: UnaryOp.Sqrt } u when u.A.Type.IsFixed:
                    Require.That(Known(u.A).Low >= 0, "PIR13", $"Function `@{f.Name}`: `sqrt` operand `{u.A}` is not proved nonnegative");
                    break;
                case Binary { Op: Arith.Div or Arith.Rem } b when !b.A.Type.IsFloat: {
                    var (low, high, notZero) = Known(b.B);
                    Require.That(f.Effect != Effect.Gpu || b.Op != Arith.Rem || !b.A.Type.IsSigned || low > 0 && Known(b.A).Low >= 0, "PIR11",
                        $"Function `@{f.Name}`: signed `rem` on GPU requires proved nonnegative dividend `{b.A}` and positive divisor `{b.B}` (negative remainder operands have produced wrong results on NVIDIA Vulkan drivers)");
                    Require.That(notZero, "PIR13", $"Function `@{f.Name}`: `{Name(instr)}` `{b.Result}` divides by `{b.B}`, which is not proved nonzero. Prove `{b.B}` nonzero on this path.");
                    if (b.A.Type.IsSigned) {
                        var least = Int.MinOf(b.A.Type.Kind);
                        Require.That(low > -1 || high < -1 || Known(b.A).Low is var l && l > least, "PIR13", $"Function `@{f.Name}`: `{Name(instr)}` `{b.Result}` may overflow via `{b.A.Type.Element}` `MIN / -1`. Prove divisor `!= -1` or dividend `> {least}`.");
                    }
                    break;
                }
                case Binary { Op: Arith.Shl or Arith.Shr } b: {
                    var (low, high, _) = Known(b.B);
                    var width = b.Result.Type.Width;
                    Require.That(low >= 0 && high < width, "PIR13", $"Function `@{f.Name}`: `{Name(instr)}` `{b.Result}` shift count `{b.B}` is not proved within `0..={width - 1}`. Establish that `{b.B}` lies between `0` and `{width - 1}` inclusive.");
                    break;
                }
                case Lookup l: {
                    var (low, high, _) = Known(l.Index);
                    var count = tables[l.Table].Values.Count;
                    Require.That(low >= 0 && high < count, "PIR13", $"Function `@{f.Name}`: `lookup` `{l.Result}` index `{l.Index}` into `@{l.Table}` is not proved within `0..={count - 1}`. Check that `{l.Index}` lies between `0` and `{count - 1}` inclusive.");
                    break;
                }
            }
        }

        void Matches(IEnumerable<Value> values, IEnumerable<PType> types, string what) {
            var vs = values.ToList();
            var ts = types.ToList();
            Require.That(vs.Count == ts.Count, "PIR06", $"Function `@{f.Name}`: {what} expect {ts.Count} {(ts.Count == 1 ? "value" : "values")}, found {vs.Count}");
            for (var i = 0; i < vs.Count; i++) {
                Require.That(vs[i].Type == ts[i], "PIR06", $"Function `@{f.Name}`: {what} value {i} (`{vs[i]}`) has type `{vs[i].Type}`, expected `{ts[i]}`. Convert it first.");
            }
        }

        void Effects(Instr instr) {
            var memory = instr is Load or Store or Offset or Indexed or Atomic or Fault or Stack or Conversion { A.Type.Kind: Kind.Ptr };
            Require.That(f.Effect == Effect.Node || instr is AddressOf table && f.Effect.HasFlag(Effect.Sim) && tables.ContainsKey(table.Symbol) || instr is not (AddressOf or CallPointer or Atomic or Sha256Step or CpuId or Xcr0 or Conversion { Result.Type.Kind: Kind.Ptr }), "PIR08", $"Function @{f.Name}: `{Name(instr)}` requires effect `node` (table `address` also allows `sim` or `present`).");
            Require.That(f.Effect != Effect.Gpu || instr is not Lookup, "PIR08", $"Function @{f.Name}: `lookup` reads CPU memory and is disallowed in `gpu` code. Pass values via parameters or push block.");
            switch (f.Effect) {
                case Effect.Gpu:
                    Require.That(!memory, "PIR08", $"Function @{f.Name}: `{Name(instr)}` is a CPU memory operation disallowed in `gpu` code. Pass values via parameters or push block.");
                    break;
                case Effect.Pure or Effect.Floats:
                    Require.That(!memory && instr is not (PushLoad or ShownLoad), "PIR08", $"Function @{f.Name}: `{Name(instr)}` is a memory operation disallowed under effect `{Named(f.Effect)}`.");
                    break;
                case Effect.Sim or Effect.Present or Effect.Node:
                    Require.That(instr is not (PushLoad or ShownLoad), "PIR08", $"Function @{f.Name}: `push` and `shown` loads are allowed only in GPU stage entries.");
                    break;
                default:
                    throw new Refusal("PIR08", $"Function @{f.Name}: effect {(int)f.Effect} names no effect");
            }
            if (instr is ShownLoad shown) {
                Require.That((f.Stage != Stage.None || f.Push is not null) && shown.Index.Type == PType.U32 && (shown.Computed ? shown.Result.Type is { IsNumeric: true, OnGpu: true, Width: 32 or 64 } : shown.Result.Type == PType.U32), "PIR08", $"Function @{f.Name}: `shown` requires a shader stage entry, `u32` index, and `u32` result.");
            }
            if (instr is PushLoad p) {
                Require.That(f.Push == p.Block, "PIR10", $"Function `@{f.Name}`: reads push block `{p.Block}`, but entry declares {(f.Push is null ? "none" : $"`{f.Push}`")}");
                var member = pushes[p.Block].Members.FirstOrDefault(x => x.Name == p.Member);
                Require.That(member is not null && member.Type == p.Result.Type, "PIR10", $"Function `@{f.Name}`: push block `{p.Block}` has no member `{p.Member}` of type `{p.Result.Type}`");
            }
            if (instr is Split s) {
                Require.That(f.Effect is Effect.Sim or Effect.Present, "PIR08", $"Function @{f.Name}: `split` is allowed only under effect `sim` or `present`, found `{Named(f.Effect)}`. Keep the loop as it is.");
                Require.That(functions.TryGetValue(s.Body, out var steps), "PIR09", $"Function @{f.Name}: `split` body @{s.Body} is not defined in this module.");
                Require.That(steps!.Stage == Stage.None && steps.Inbound == Convention.Puck && f.Effect.HasFlag(steps.Effect), "PIR09", $"Function @{f.Name} (`{Named(f.Effect)}`) cannot split its steps into @{steps.Name} (`{Named(steps.Effect)}`).");
                Require.That(steps.Params.Select(p => p.Type).SequenceEqual(Split.Params) && steps.Results.SequenceEqual(Split.Results), "PIR06", $"Function @{f.Name}: `split` body @{s.Body} must be `({string.Join(", ", Split.Params)}) -> ({string.Join(", ", Split.Results)})`.");
            }
            if (instr is Call { } x && externals.TryGetValue(x.Callee, out var e)) {
                Require.That(f.Effect.HasFlag(e.Effect) && (f.Effect != Effect.Gpu || e.Convention == Convention.Puck), "PIR09", $"Function @{f.Name} (`{Named(f.Effect)}`) cannot call external @{e.Name} (`{Named(e.Effect)}`, convention `{e.Convention}`).");
                var takes = Given(x, e.Params);
                Matches(x.Args.Take(takes.Count), takes, $"@{e.Name}'s arguments");
                Require.That(x.Args.Count == takes.Count || e.Variadic, "PIR06", $"Function @{f.Name}: call to @{e.Name} expects {takes.Count} {(takes.Count == 1 ? "argument" : "arguments")}, found {x.Args.Count}.");
                // Which behaviour another module's function takes is known when both are linked.
                Matches(x.Results, [.. Given(x, e.Results), .. x.Carried.Select(v => v.Type)], $"@{e.Name}'s results");
            } else if (instr is Call h && behaviours.TryGetValue(h.Callee, out var asked)) {
                Matches(h.Args, asked.Params, $"@{asked.Name}'s arguments");
                Matches(h.Results, asked.Results, $"@{asked.Name}'s results");
            } else if (instr is Call c) {
                Require.That(functions.TryGetValue(c.Callee, out var g), "PIR09", $"Function @{f.Name}: callee @{c.Callee} is not defined in this module.");
                Require.That(g!.Stage == Stage.None, "PIR09", $"Function @{f.Name}: cannot call shader stage entry @{g.Name} directly.");
                Require.That(g.Inbound == Convention.Puck, "PIR09", $"Function @{f.Name}: cannot call foreign-inbound function @{g.Name} directly. Call a Puck function or use an indirect call in `node` code.");
                Require.That(f.Effect.HasFlag(g.Effect), "PIR09", $"Function @{f.Name} (`{Named(f.Effect)}`) cannot call @{g.Name} (`{Named(g.Effect)}`).");
                Matches(c.Args, Given(c, g.Params.Select(p => p.Type).ToArray()), $"@{g.Name}'s arguments");
                Matches(c.Results, [.. Given(c, g.Results), .. c.Carried.Select(v => v.Type)], $"@{g.Name}'s results");
                Require.That(c.With.Count == g.Takes.Count, "PIR09", $"Function @{f.Name}: call gives @{g.Name} {c.With.Count} of the {g.Takes.Count} things that it leaves open.");
                foreach (var (filler, opening) in c.With.Zip(g.Takes)) {
                    if (filler is Filler.Type t && opening is AnyType) {
                        Known(t.Shape);
                        continue;
                    }
                    Require.That(filler is Filler.Function && opening is Behaviour, "PIR04", $"Function @{f.Name}: what fills @{opening.Name} of @{g.Name} is of another kind.");
                    var (given, asks) = (((Filler.Function)filler).Name, (Behaviour)opening);
                    var takes = asks with { Params = Given(c, asks.Params), Results = Given(c, asks.Results) };
                    if (behaviours.TryGetValue(given, out var on)) {
                        Require.That(on.Params.Equals(takes.Params) && on.Results.Equals(takes.Results), "PIR04", $"Function @{f.Name}: @{given} does not have the types of @{takes.Name}.");
                        continue;
                    }
                    Require.That(functions.TryGetValue(given, out var block), "PIR09", $"Function @{f.Name}: @{given}, given to @{g.Name}, is not defined in this module.");
                    Require.That(block!.Types == 0 || block.Types == f.Types, "PIR09", $"Function @{f.Name}: @{given} leaves {block.Types} types open, and @{f.Name} {f.Types}.");
                    Require.That(f.Effect.HasFlag(block!.Effect), "PIR09", $"Function @{f.Name} (`{Named(f.Effect)}`) cannot give @{given} (`{Named(block.Effect)}`).");
                    Seq<PType> changed = c.Carried.Select(v => v.Type).ToArray();
                    Require.That(block.Params.Select(p => p.Type).SequenceEqual([.. takes.Params, .. changed, .. c.Shared.Select(v => v.Type)]) && block.Results.SequenceEqual([.. takes.Results, .. changed]), "PIR04",
                        $"Function @{f.Name}: the types of @{given} are not those of @{takes.Name} with the values that it carries and shares.");
                }
            }
        }

        /// <summary>The types of a callee's parameters or results in a call that hands over types for those that it leaves open.</summary>
        Seq<PType> Given(Call c, Seq<PType> of) {
            if (of.All(t => !t.IsOpen)) return of;
            var given = c.With.OfType<Filler.Type>().Select(t => t.Shape.Leaves.Select(l => l.Type).ToArray()).ToArray();
            return of.SelectMany(t => !t.IsOpen ? [t] : t.At < given.Length ? given[t.At] : throw new Refusal("PIR04", $"Function @{f.Name}: the call of @{c.Callee} hands over no type for `{t}`.")).ToArray();
        }

        static string Named(Effect effect) => effect.ToString().ToLowerInvariant();

        void Typecheck(Instr instr) {
            void Must(bool ok, string why) {
                if (!ok) throw new Refusal("PIR04", $"Function `@{f.Name}`: `{Name(instr)}` {why}");
            }
            // As `Must`, for a text with values in it.
            void Is(bool ok, [InterpolatedStringHandlerArgument(nameof(ok))] Unless why) {
                if (!ok) Must(false, why.Text());
            }
            switch (instr) {
                case Const c:
                    Is(c.Lanes.Count == c.Result.Type.Lanes && (c.Result.Type.Kind != Kind.Ptr || c.Result.Type.Lanes == 1 && c.Lanes[0] == 0), $"has invalid literal data (lane count `{c.Lanes.Count}`, type `{c.Result.Type}`). Supply one literal per lane. Only scalar `null` is valid for `ptr`.");
                    break;
                case Binary b: {
                    var a = b.A.Type;
                    var t = b.B.Type;
                    var shapes = (a.Kind == t.Kind || b.Op == Arith.Mul && Types.Mixed(a, t)) && (a.Lanes == t.Lanes || !a.IsVector || !t.IsVector);
                    Is(shapes, $"has incompatible operands `{a}` and `{t}`. Match vector lengths or broadcast a scalar. Only multiplication can mix `unit64` with `fixed64`.");
                    Is(b.Result.Type == Types.Broadcast(a, t), $"returns `{b.Result.Type}`, expected `{Types.Broadcast(a, t)}`");
                    var e = a.Element;
                    var bits = b.Op switch {
                        Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr => true,
                        Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.Rotl or Arith.Rotr => false,
                    };
                    Is(bits ? e.IsInt || (e.Kind == Kind.Bool && b.Op is not (Arith.Shl or Arith.Shr)) : e.IsNumeric && e.Kind != Kind.Snorm16, $"does not support `{e}`");
                    Is(b.Op is not (Arith.Rotl or Arith.Rotr) || (a == t && a is { Kind: Kind.U32 or Kind.U64, IsVector: false }), $"cannot rotate `{a}` by `{t}`. Use two `u32` or two `u64` scalars.");
                    Is(b.Mode switch {
                        Mode.Proved => true,
                        Mode.Wrap => e.IsInt && b.Op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Shl || e.Kind == Kind.Unit64 && b.Op is Arith.Add or Arith.Sub,
                        Mode.Sat => e.IsInt && b.Op is Arith.Add or Arith.Sub or Arith.Mul,
                    }, $"cannot use `.{b.Mode.ToString().ToLowerInvariant()}` here. Only integer `add`, `sub`, `mul`, wrapping integer `shl` and wrapping `unit64` addition or subtraction take a mode.");
                    Must(b.Op != Arith.Rem || e.IsInt, "requires integer operands for `rem`");
                    break;
                }
                case MultiplyWide m:
                    Must(!m.Carryless || m.A.Type == PType.Of(Kind.U64), "requires two `u64` operands for carry-less multiplication");
                    Is(m.A.Type == m.B.Type && (m.A.Type.Kind, m.Result.Type.Kind) is (Kind.U64, Kind.U128) or (Kind.I64, Kind.I128) && !m.A.Type.IsVector && !m.Result.Type.IsVector, $"has invalid product types `{m.A.Type}`, `{m.B.Type}` to `{m.Result.Type}`. Multiply two `u64` into `u128` or two `i64` into `i128`.");
                    break;
                case Deposit d:
                    Is(d.Bits.Type == d.Mask.Type && d.Result.Type == d.Bits.Type && d.Bits.Type is { Kind: Kind.U32 or Kind.U64, IsVector: false }, $"expects one `u32` or `u64` type for bits, mask and result, found `({d.Bits.Type}, {d.Mask.Type}) -> {d.Result.Type}`");
                    Must(f.Effect != Effect.Gpu, "cannot deposit or extract bits in `gpu` code");
                    break;
                case MatchLanes m:
                    Is(m.A.Type.IsFull && m.B.Type == m.A.Type && m.Result.Type == m.A.Type, $"expects two vectors of 32 bytes and gives one, found `({m.A.Type}, {m.B.Type}) -> {m.Result.Type}`");
                    break;
                case BlendLanes b:
                    Is(b.Result.Type.IsFull && b.Uses.All(v => v.Type == b.Result.Type), $"expects three vectors of 32 bytes and gives one, found `({b.Mask.Type}, {b.A.Type}, {b.B.Type}) -> {b.Result.Type}`");
                    break;
                case GatherLanes g:
                    Is(g.A.Type.IsFull && g.Result.Type == GatherLanes.Of(g.How, g.A.Type), $"expects a vector of 32 bytes and gives `{GatherLanes.Of(g.How, g.A.Type)}`, found `({g.A.Type}) -> {g.Result.Type}`");
                    break;
                case Disjoint d:
                    Is(d.A.Type == PType.Ptr && d.B.Type == PType.Ptr && d.SizeA.Type == PType.Of(Kind.U64) && d.SizeB.Type == d.SizeA.Type && d.Result.Type == PType.Bool, $"expects `(ptr, u64, ptr, u64) -> bool`, found `({d.A.Type}, {d.SizeA.Type}, {d.B.Type}, {d.SizeB.Type}) -> {d.Result.Type}`");
                    break;
                case Checksum c:
                    Is(c.State.Type == PType.Of(Kind.U32) && c.Word.Type == PType.Of(Kind.U64) && c.Result.Type == c.State.Type, $"expects `(u32, u64) -> u32`, found `({c.State.Type}, {c.Word.Type}) -> {c.Result.Type}`");
                    break;
                case Carry c:
                    Is(c.A.Type == PType.Of(Kind.U64) && c.B.Type == c.A.Type && c.In.Type == PType.Bool && c.Result.Type == c.A.Type && c.Out.Type == PType.Bool, $"expects `(u64, u64, bool) -> (u64, bool)`. Input types are `{c.A.Type}`, `{c.B.Type}` and `{c.In.Type}`.");
                    break;
                case Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } u:
                    Is(!u.A.Type.IsVector && u.Result.Type == PType.Of(Kind.I64), $"requires scalar `u128` to `i64` for this square root, found `{u.A.Type}` to `{u.Result.Type}`");
                    break;
                case Unary u:
                    Is(u.Result.Type == u.A.Type, $"must return its operand type `{u.A.Type}`");
                    var (fits, needs) = u.Op switch {
                        UnaryOp.Direction => (u.A.Type is { Kind: Kind.Unit64, IsVector: true }, $"requires a `unit64` vector for `direction`, found `{u.A.Type}`"),
                        UnaryOp.Sqrt => (u.A.Type.IsFixed || u.A.Type.Kind == Kind.Float32, $"does not support `{u.A.Type}`"),
                        UnaryOp.Isqrt => (u.A.Type == PType.Of(Kind.U64), $"does not support `{u.A.Type}`"),
                        UnaryOp.Bswap or UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt => (
                            (u.Op == UnaryOp.Bswap && f.Effect != Effect.Gpu && u.A.Type == PType.Vec(Kind.U32, 4)) || !u.A.Type.IsVector && (u.A.Type.Kind is Kind.U32 or Kind.U64 || (u.A.Type.Kind == Kind.U16 && u.Op == UnaryOp.Bswap)),
                            $"requires `u32` or `u64`{(u.Op == UnaryOp.Bswap ? ", or `u16` or CPU `u32x4`" : "")}, found `{u.A.Type}`"),
                        UnaryOp.Not => (u.A.Type.Element.IsInt || u.A.Type.Element.Kind == Kind.Bool, $"does not support `{u.A.Type}`"),
                        UnaryOp.Neg or UnaryOp.Abs => (u.A.Type.IsNumeric && (u.A.Type.IsSigned || u.A.Type.IsFixed || u.A.Type.IsFloat), $"does not support `{u.A.Type}`"),
                    };
                    Must(fits, needs);
                    break;
                case Sha256Step h:
                    Is(h.Words.Count == Sha256Step.Takes(h.Op) && h.Words.Append(h.Result).All(w => w.Type == PType.Vec(Kind.U32, 4)), $"requires `{Sha256Step.Takes(h.Op)}` operands and one result, all `u32x4`");
                    break;
                case Xcr0 x:
                    Must(x.Result.Type == PType.Of(Kind.U64), "must return `u64`");
                    break;
                case CpuId c:
                    Must(c.Leaf.Type == PType.U32 && c.Subleaf.Type == PType.U32 && c.Result.Type == PType.Vec(Kind.U32, 4), "requires a `u32` leaf, a `u32` subleaf and a `u32x4` result");
                    break;
                case Compare c:
                    // Each comparison applies to every type compared; a value that names none is refused.
                    Is(Enum.IsDefined(c.Op), $"names no comparison ({(int)c.Op})");
                    Must(c.Result.Type == PType.Bool, "must return `bool`");
                    Is(c.A.Type == c.B.Type && !c.A.Type.IsVector && c.A.Type.Kind != Kind.Ptr, $"cannot compare `{c.A.Type}` with `{c.B.Type}`. Use matching non-pointer scalars.");
                    break;
                case HashValues h:
                    Must(h.Result.Type == PType.Of(Kind.U64) && h.Of.All(v => v.Type.Kind != Kind.Ptr) && h.Of.Any(v => v.Type.IsOpen) && (h.Seed is null || h.Seed.Type == PType.Of(Kind.U64)), "takes values that are no addresses, one of them of an open type, and a `u64` seed, and returns `u64`");
                    break;
                case Select s:
                    Is(s.Cond.Type == PType.Bool && s.A.Type == s.B.Type && s.Result.Type == s.A.Type, $"requires a `bool` condition and matching branch and result types. Inputs are `{s.Cond.Type}`, `{s.A.Type}`, `{s.B.Type}`.");
                    break;
                case Shade s: {
                    Require.That(f.Effect == Effect.Gpu, "PIR08", $"Instruction {Where} using `shade {s.Op.ToString().ToLowerInvariant()}` requires the `gpu` effect");
                    var (t, whole) = (s.Args[0].Type, s.Op is ShadeOp.Floor or ShadeOp.Nearest);
                    var many = s.Op switch {
                        ShadeOp.SmoothStep => 3, ShadeOp.Atan2 or ShadeOp.Pow => 2,
                        ShadeOp.Sqrt or ShadeOp.Sin or ShadeOp.Cos or ShadeOp.Exp or ShadeOp.Fract or ShadeOp.Floor or ShadeOp.Nearest => 1,
                    };
                    Is(t.Kind == Kind.Float32 && s.Args.Count == many && s.Args.All(a => a.Type == t) && (whole ? s.Result.Type.Lanes == t.Lanes && s.Result.Type.Kind is Kind.I32 or Kind.U32 : s.Result.Type == t),
                        $"requires argument count `{many}`, one common `float32` scalar or vector type and {(whole ? "an `i32` or `u32` result with the same lane count" : "a result of that type")}");
                    break;
                }
                case Clamp c:
                    Is(c.Result.Type == c.X.Type, $"must return the clamped type `{c.X.Type}`");
                    Is(c.X.Type == c.Lo.Type && c.X.Type == c.Hi.Type && c.X.Type.IsNumeric, $"requires matching numeric types, found `{c.X.Type}`, `{c.Lo.Type}`, `{c.Hi.Type}`");
                    break;
                case Conversion c:
                    Is(Converts(c.Op, c.A.Type, c.Result.Type), $"cannot convert `{c.A.Type}` to `{c.Result.Type}`. See `spec/pir.md` §3 for supported conversions.");
                    break;
                case Prove p:
                    Is(p.Result.Type == p.A.Type && (p.A.Type.IsInt || p.A.Type.IsFixed), $"needs matching integer or fixed-point input and result types, found `{p.A.Type}` and `{p.Result.Type}`");
                    break;
                case Construct c:
                    Is(c.Result.Type.IsVector && c.Parts.Count == c.Result.Type.Lanes && c.Parts.All(p => p.Type == c.Result.Type.Element), $"has invalid vector result or operands. Found `{c.Result.Type}` and `{c.Parts.Count}` operands ({string.Join(", ", c.Parts.Select(p => p.Type))}). Supply one `{c.Result.Type.Element}` per lane.");
                    break;
                case Extract e:
                    Is(e.Result.Type == e.Vector.Type.Element, $"must return one `{e.Vector.Type.Element}` lane");
                    Is(e.Vector.Type.IsVector && e.Lane >= 0 && e.Lane < e.Vector.Type.Lanes, $"cannot extract lane `{e.Lane}` from `{e.Vector.Type}`");
                    break;
                case Insert x:
                    Is(x.Result.Type == x.Vector.Type, $"must return the vector type `{x.Vector.Type}`");
                    Is(x.Vector.Type.IsVector && x.Lane >= 0 && x.Lane < x.Vector.Type.Lanes && x.Part.Type == x.Vector.Type.Element, $"cannot fill lane `{x.Lane}` of `{x.Vector.Type}` with `{x.Part.Type}`");
                    break;
                case Load l:
                    Must(l.Address.Type == PType.Ptr && l.Offset >= 0, "requires a `ptr` and a nonnegative byte offset");
                    break;
                case Fault x:
                    Must(x.At.Type == PType.Ptr, "requires a `ptr` to a zero-terminated message");
                    break;
                case Store s:
                    Must(s.Address.Type == PType.Ptr && s.Offset >= 0, "requires a `ptr` and a nonnegative byte offset");
                    break;
                case Atomic a:
                    Is(a.Result.Type is { Kind: Kind.U32 or Kind.U64, IsVector: false }, $"requires a scalar `u32` or `u64` result, found `{a.Result.Type}`");
                    Must(a.Address.Type == PType.Ptr && a.Offset >= 0, "requires a `ptr` and a nonnegative byte offset");
                    Is(a.Operand.Type == a.Result.Type && (a.Expected is null || a.Expected.Type == a.Result.Type), $"requires operands matching its result type `{a.Result.Type}`");
                    Must((a.Expected is not null) == (a.Op == AtomicOp.SwapIf), "requires an expected word exactly when the operation is `swap_if`");
                    break;
                case Offset o:
                    Must(o.Result.Type == PType.Ptr, "must return `ptr`");
                    Must(o.Address.Type == PType.Ptr, "requires a `ptr` address");
                    Must(o.Holds.Bytes >= 0 && (o.Holds.Times is null || o.Holds.Times.Type == PType.Of(Kind.U64)), "counts the bytes behind its result by a `u64`");
                    break;
                case Lookup l:
                    Is(symbols.TryGetValue(l.Table, out var element) && element == l.Result.Type && l.Index.Type is { IsInt: true, IsVector: false }, $"cannot read `@{l.Table}` as `{l.Result.Type}` with index type `{l.Index.Type}`. Check the table name, element type and scalar integer index.");
                    break;
                case AddressOf a:
                    Is(symbols.ContainsKey(a.Symbol), $"cannot find `@{a.Symbol}` among this module's tables, cells or CPU functions");
                    break;
                case Stack s:
                    Must(s.Bytes >= 1, "requires a buffer of at least one byte");
                    Must(s.Used is null || s.Used.Type == PType.Of(Kind.U64), "requires the number of bytes in use as a `u64`");
                    break;
                case Indexed x:
                    Must(x.Address.Type == PType.Ptr && x.Count.Type is { IsInt: true, IsVector: false } && x.Stride >= 1, "requires a `ptr`, a scalar integer index and a positive byte stride");
                    break;
                case CallPointer c:
                    Must(c.Target.Type == PType.Ptr && c.Args.Concat(c.Results).All(v => !v.Type.IsVector) && c.Results.Count <= 1, "requires a `ptr` target, scalar arguments and at most one scalar result");
                    Must(c.Convention != Convention.Puck || !c.Variadic, "cannot use variadic arguments with the Puck calling convention");
                    break;
                case Split s:
                    Is(s.Context.Type == PType.Ptr && s.Count.Type == PType.U32 && s.Result.Type == PType.U32 && s.Grain >= 1, $"requires a `ptr` context, a `u32` number of steps, a `u32` result and at least one step in a range, found `{s.Context.Type}`, `{s.Count.Type}`, `{s.Result.Type}` and `{s.Grain}`");
                    break;
                case Yield or Next or Return or Call or If or Loop or PushLoad or ShownLoad:
                    break;
            }
        }

        static bool Converts(ConvertOp op, PType from, PType to) {
            if (from.Lanes != to.Lanes) {
                return false;
            }
            var (a, b) = (from.Element, to.Element);
            return op switch {
                // Widening integers, fixed32 -> fixed64, mixed unit64/fixed64, snorm16 -> fixed32/fixed64, int -> fixed, ptr <-> u64, numeric -> float, float -> float.
                ConvertOp.Convert => a.Kind != b.Kind && (
                    (a.IsInt && b.IsInt && a.Width <= b.Width && (a.IsSigned == b.IsSigned || (!a.IsSigned && a.Width < b.Width)))
                    || (a.Kind == Kind.Fixed32 && b.Kind == Kind.Fixed64)
                    || Types.Mixed(a, b) || (a.Kind == Kind.Snorm16 && b.IsFixed && b.Kind != Kind.Unit64)
                    || (a.IsInt && b.IsFixed)
                    || (a.Kind, b.Kind) is (Kind.Ptr, Kind.U64) or (Kind.U64, Kind.Ptr)
                    || ((a.IsInt || a.IsFixed || a.IsFloat || a.Kind == Kind.Snorm16) && b.IsFloat)),
                ConvertOp.Raw => (a.Kind, b.Kind) is (Kind.Fixed64 or Kind.Unit64, Kind.I64) or (Kind.I64, Kind.Fixed64 or Kind.Unit64)
                    || (from.Kind, to.Kind) is (Kind.Float32, Kind.U32) && !from.IsVector,
                ConvertOp.Round or ConvertOp.Floor => a.IsFixed && b.IsInt,
                ConvertOp.Narrow => (a.Kind == Kind.Fixed64 && b.Kind == Kind.Fixed32) || (a.IsInt && b.IsInt && a.Width > b.Width) || (a.IsInt && b.IsInt && a.IsSigned != b.IsSigned),
                ConvertOp.Wrap => a.IsInt && b.IsInt && a.Kind != b.Kind,
            };
        }
    }
}
