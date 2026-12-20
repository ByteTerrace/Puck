using System.Numerics;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// The PIR verifier (spec/pir.md §4): SSA, dominance, structured control flow, types, loop bounds present, effects,
/// calls, shader stages and the GPU subset. A module that passes is what both back ends may assume.
/// </summary>
public static class Verifier {
    public static void Verify(Module m) {
        var pushes = new Dictionary<string, PushBlock>(StringComparer.Ordinal);
        foreach (var p in m.PushBlocks) {
            Require.That(pushes.TryAdd(p.Name, p), "PIR12", $"push block '{p.Name}' is declared twice; name each push block once");
            CheckPushLayout(p);
        }
        var functions = new Dictionary<string, Function>(StringComparer.Ordinal);
        foreach (var f in m.Functions) {
            Require.That(functions.TryAdd(f.Name, f), "PIR12", $"function @{f.Name} is declared twice; name each function once");
        }
        var externals = new Dictionary<string, External>(StringComparer.Ordinal);
        var symbols = new Dictionary<string, PType?>(StringComparer.Ordinal);
        foreach (var e in m.Externals) {
            Require.That(!functions.ContainsKey(e.Name) && externals.TryAdd(e.Name, e), "PIR12", $"external @{e.Name} is declared twice, or names a function this module defines; name each function once");
            Require.That(e.Convention != Convention.Puck || !e.Variadic, "PIR04", $"external @{e.Name} is variadic, which the Puck ABI has not (spec/abi.md §4); declare its arguments");
            Require.That(e.Convention == Convention.Puck || e.Effect == Effect.Node, "PIR08", $"external @{e.Name} is foreign with effect {e.Effect.ToString().ToLowerInvariant()}; only node code reaches the OS (spec/abi.md §2), so its effect is node");
        }
        foreach (var t in m.Tables) {
            Require.That(symbols.TryAdd(t.Name, t.Element), "PIR12", $"table @{t.Name} is declared twice; name each table once");
            Require.That(!t.Element.IsVector && t.Element.Kind != Kind.Ptr && t.Values.Count > 0, "PIR04", $"table @{t.Name} holds {t.Values.Count} of {t.Element}; a table holds at least one scalar, and no pointers");
        }
        var tables = m.Tables.ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var c in m.Cells) {
            Require.That(symbols.TryAdd(c, null), "PIR12", $"cell @{c} is declared twice; name each cell once");
        }
        foreach (var f in m.Functions) {
            Require.That(f.Inbound == Convention.Puck || (f.Effect == Effect.Node && f.Stage == Stage.None), "PIR08", $"@{f.Name} is entered from foreign code with effect {f.Effect.ToString().ToLowerInvariant()}; only node code faces the OS, so its effect is node");
            if (f.Stage == Stage.None && f.Effect != Effect.Gpu) {
                Require.That(symbols.TryAdd(f.Name, null), "PIR12", $"CPU function @{f.Name} shares its name with a table or cell; name each once");
            }
        }
        foreach (var f in m.Functions) {
            new FunctionCheck(f, functions, pushes, externals, symbols, tables).Run();
        }
        Acyclic(m, functions);
        // What a GPU function calls keeps within the GPU's types and instructions too. Each is checked once, however many paths reach it.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AsGpu(Function caller) {
            foreach (var helper in Calls(caller.Body).Where(functions.ContainsKey).Select(name => functions[name]).Where(h => h.Effect != Effect.Gpu && seen.Add(h.Name))) {
                new FunctionCheck(helper with { Effect = Effect.Gpu }, functions, pushes, externals, symbols, tables).Run();
                AsGpu(helper);
            }
        }
        foreach (var f in m.Functions.Where(f => f.Effect == Effect.Gpu)) {
            AsGpu(f);
        }
    }

    static void CheckPushLayout(PushBlock p) {
        var fields = p.Members.Select(x => new Field(x.Name, ToLayout(x.Type))).ToArray();
        LayoutDescriptor d;
        try {
            d = new LayoutDescriptor(LayoutRule.Gpu, new StructType(fields));
        } catch (Refusal r) {
            throw new Refusal("PIR10", $"push block '{p.Name}': {r.Text}");
        }
        var (_, _, offsets) = Measure.Struct(d.Root, LayoutRule.Gpu);
        for (var i = 0; i < offsets.Length; i++) {
            Require.That(p.Members[i].Offset == offsets[i], "PIR10", $"push block '{p.Name}' puts '{p.Members[i].Name}' at {p.Members[i].Offset} but the gpu layout rule (std430) gives {offsets[i]}; use the rule's offset");
        }
        Require.That(p.Size == d.Size, "PIR10", $"push block '{p.Name}' has size {p.Size} but its members give {d.Size} by the gpu rule; use {d.Size}");
    }

    /// <summary>A PIR type as a layout type (spec/layout.md §2), for push blocks.</summary>
    public static LType ToLayout(PType t) {
        Require.That(t.Kind != Kind.Ptr, "PIR10", "a push block holds no pointers; push values, not addresses");
        return t.IsVector ? new VecType(t.Kind, t.Lanes) : LType.Of(t.Kind);
    }

    static IEnumerable<string> Calls(Region r) {
        foreach (var i in r.Body) {
            if (i is Call c) {
                yield return c.Callee;
            }
            foreach (var sub in i.Regions) {
                foreach (var x in Calls(sub)) {
                    yield return x;
                }
            }
        }
    }

    static void Acyclic(Module m, Dictionary<string, Function> functions) {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Visit(string name, List<string> path) {
            if (state.GetValueOrDefault(name) == 2) {
                return;
            }
            if (state.GetValueOrDefault(name) == 1) {
                throw new Refusal("PIR09", $"@{name} calls itself through {string.Join(" -> ", path.Append(name).Select(n => "@" + n))}; recursion has no static stack bound, so write it as a bounded loop");
            }
            state[name] = 1;
            path.Add(name);
            foreach (var c in Calls(functions[name].Body).Distinct()) {
                if (functions.ContainsKey(c)) {
                    Visit(c, path);
                }
            }
            path.RemoveAt(path.Count - 1);
            state[name] = 2;
        }
        foreach (var f in m.Functions) {
            Visit(f.Name, []);
        }
    }

    sealed class FunctionCheck(Function f, Dictionary<string, Function> functions, Dictionary<string, PushBlock> pushes, Dictionary<string, External> externals, Dictionary<string, PType?> symbols, Dictionary<string, Table> tables) {
        readonly Dictionary<string, PType> names = new(StringComparer.Ordinal);
        readonly List<HashSet<string>> scopes = [];
        /// <summary>What is proved of a value (spec/pir.md §3.3): a constant's own lanes, or a prove's range.</summary>
        readonly Dictionary<string, (BigInteger Low, BigInteger High, bool NotZero)> facts = new(StringComparer.Ordinal);

        /// <summary>What a value nothing was proved of may be: past every type on both sides.</summary>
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
            Require.That(f.ParamBindings.Count == f.Params.Count && f.ResultBindings.Count == f.Results.Count, "PIR10", $"{Where}: every parameter and result has a binding slot (possibly empty)");
            foreach (var t in f.Params.Select(p => p.Type).Concat(f.Results)) {
                TypeAllowed(t, "a parameter or result");
            }
            if (f.Stage == Stage.None) {
                Require.That(f.ParamBindings.All(b => b is null) && f.ResultBindings.All(b => b is null), "PIR10", $"{Where}: only a shader stage's entry has bound parameters and results; remove the bindings or declare a stage");
                Require.That(f.Push is null, "PIR10", $"{Where}: only a shader stage's entry reads a push block; declare a stage or remove 'push'");
                return;
            }
            Require.That(f.Effect == Effect.Gpu, "PIR10", $"{Where}: a stage entry has effect gpu, not {f.Effect.ToString().ToLowerInvariant()}");
            Require.That(f.ParamBindings.All(b => b is not null) && f.ResultBindings.All(b => b is not null), "PIR10", $"{Where}: every parameter and result of a stage entry is bound (@vertex_index, @location(0), ...); add the binding");
            if (f.Push is { } push) {
                Require.That(pushes.ContainsKey(push), "PIR10", $"{Where}: push block '{push}' is not declared in this module; declare it with 'push {push} size N {{ ... }}'");
            }
            Require.That(f.Stage == Stage.Compute ? f.LocalSize.Count == 3 && f.LocalSize.All(n => n >= 1) : f.LocalSize.Count == 0, "PIR10", $"{Where}: a compute entry declares local(x, y, z), each at least 1, and only a compute entry does");
            var locations = new HashSet<int>();
            var builtins = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < f.Params.Count; i++) {
                var b = f.ParamBindings[i]!;
                Require.That(b.Builtin == "location" || builtins.Add(b.Builtin), "PIR10",
                    $"{Where}: @{b.Builtin} is bound twice; bind it once and reuse the parameter");
                var t = f.Params[i].Type;
                var ok = (f.Stage, b.Builtin) switch {
                    (Stage.Vertex, "vertex_index" or "instance_index") => t == PType.I32,
                    (Stage.Fragment, "frag_coord") => t == PType.Vec(Kind.Float32, 4),
                    (Stage.Compute, "global_id" or "local_id" or "group_id") => t == PType.Vec(Kind.U32, 3),
                    (Stage.Vertex or Stage.Fragment, "location") => b.Location >= 0 && locations.Add(b.Location),
                    _ => false,
                };
                Require.That(ok, "PIR10", $"{Where}: parameter {f.Params[i]} is bound {b} with type {t}, which a {f.Stage.ToString().ToLowerInvariant()} entry does not offer; see spec/pir.md §5's table");
            }
            locations.Clear();
            var positions = 0;
            for (var i = 0; i < f.Results.Count; i++) {
                var b = f.ResultBindings[i]!;
                var t = f.Results[i];
                var ok = (f.Stage, b.Builtin) switch {
                    (Stage.Vertex, "position") => t == PType.Vec(Kind.Float32, 4) && ++positions == 1,
                    (Stage.Fragment, "frag_depth") => t == PType.Float32 && ++positions == 1,
                    (Stage.Vertex or Stage.Fragment, "location") => b.Location >= 0 && locations.Add(b.Location),
                    _ => false,
                };
                Require.That(ok, "PIR10", $"{Where}: result {i} is bound {b} with type {t}, which a {f.Stage.ToString().ToLowerInvariant()} entry does not offer; see spec/pir.md §5's table");
            }
            if (f.Stage == Stage.Vertex) {
                Require.That(positions == 1, "PIR10", $"{Where}: a vertex entry returns exactly one float32x4 @position; add it");
            }
            Require.That(f.Stage != Stage.Compute || f.Results.Count == 0, "PIR10", $"{Where}: a compute entry returns nothing; write its outputs to storage (later) or remove the results");
        }

        void TypeAllowed(PType t, string what) {
            Require.That(!t.IsFloat || f.Effect.HasFlag(Effect.Floats), "PIR08", $"{Where}: {what} is {t}, and a {Named(f.Effect)} function uses no floats, whose bits differ between machines; use fixed64, or give the function an effect with floats");
            Require.That(f.Effect != Effect.Gpu || t.Kind is Kind.Bool or Kind.I32 or Kind.U32 or Kind.Float32 or Kind.Float16, "PIR11", $"{Where}: {what} is {t}, outside the GPU subset (bool, i32, u32, float32, float16 and their vectors); convert it on the CPU before pushing it");
        }

        void Define(Value v) {
            Require.That(names.TryAdd(v.Name, v.Type), "PIR02", $"{Where}: {v} is defined twice; SSA values are defined once per function, so rename one");
            scopes[^1].Add(v.Name);
            TypeAllowed(v.Type, v.ToString());
        }

        void Use(Value v) {
            Require.That(scopes.Any(s => s.Contains(v.Name)), "PIR03", $"{Where}: {v} is used where no definition reaches it (undefined, defined later, or inside another region); define it before this use in this region or an enclosing one");
            Require.That(names[v.Name] == v.Type, "PIR04", $"{Where}: {v} is defined as {names[v.Name]} but used as {v.Type}; use its declared type or insert a conversion");
        }

        /// <summary>Checks a region whose terminator must be of <paramref name="kind"/>; returns the terminator.</summary>
        Instr Region(Seq<Instr> body, string kind) {
            Require.That(body.Count > 0 && body[^1].IsTerminator, "PIR05", $"{Where}: a {kind} region must end with {(kind == "loop" ? "next" : kind == "if" ? "yield" : "return")}; add it as the region's last instruction");
            for (var i = 0; i < body.Count; i++) {
                var instr = body[i];
                Require.That(i == body.Count - 1 || !instr.IsTerminator, "PIR05", $"{Where}: {Name(instr)} ends its region but instructions follow it; remove them or move the terminator last");
                Instruction(instr);
            }
            var end = body[^1];
            var ok = kind switch { "function" => end is Return, "if" => end is Yield, "loop" => end is Next, _ => false };
            Require.That(ok, "PIR05", $"{Where}: a {kind} region must end with {(kind == "loop" ? "next" : kind == "if" ? "yield" : "return")}, not {Name(end)}");
            return end;
        }

        bool discards;

        static string Name(Instr i) => i.GetType().Name.ToLowerInvariant();

        void Instruction(Instr instr) {
            foreach (var u in instr.Uses) {
                Use(u);
            }
            Effects(instr);
            Typecheck(instr);
            Facts(instr);
            switch (instr) {
                case Discard:
                    Require.That(discards, "PIR05", $"{Where}: discard ends a fragment, so it stands alone in the arm of an if that gives nothing");
                    break;
                case If i: {
                    discards = f.Stage == Stage.Fragment && i.Results.Count == 0 && i.Else is null && i.Then.Body is [Discard, Yield];
                    Require.That(i.Cond.Type == PType.Bool, "PIR04", $"{Where}: if needs a bool condition; compare {i.Cond} with a value first");
                    Require.That(i.Else is not null || i.Results.Count == 0, "PIR05", $"{Where}: an if with results needs an else region that yields them; add 'else {{ yield ... }}'");
                    foreach (var r in i.Regions) {
                        scopes.Add([]);
                        var y = (Yield)Region(r.Body, "if");
                        Matches(y.Values, i.Results.Select(v => v.Type), "the if's results");
                        scopes.RemoveAt(scopes.Count - 1);
                    }
                    break;
                }
                case Loop l: {
                    Require.That(l.Bound >= 1 && l.Bound <= uint.MaxValue + (l.Ends ? 1L : 0) || l.Bound == 0 && l.Ends && f.Effect == Effect.Node, "PIR07", $"{Where}: loop bound {l.Bound} is not between 1 and 2^32 - 1, or 2^32 with 'ends'; every loop but node code's has a static bound, which gives its cost; write the bound the loop never exceeds");
                    var carried = l.Body.Params.Skip(l.Index ? 1 : 0).ToList();
                    Require.That(!l.Index || l.Body.Params[0].Type == PType.U32, "PIR04", $"{Where}: a loop's index is u32");
                    Matches(l.Inits, carried.Select(c => c.Type), "the loop's initial values");
                    Require.That(l.Results.Count == carried.Count, "PIR06", $"{Where}: the loop carries {carried.Count} values but has {l.Results.Count} results; a loop's results are its carried values at exit");
                    Matches(l.Results, carried.Select(c => c.Type), "the loop's results");
                    scopes.Add([]);
                    foreach (var p in l.Body.Params) {
                        Define(p);
                    }
                    var n = (Next)Region(l.Body.Body, "loop");
                    Require.That(!l.Ends || n.While is not null, "PIR07", $"{Where}: 'ends' requires a 'while' condition on next");
                    Matches(n.Values, carried.Select(c => c.Type), "next's values");
                    Require.That(n.While is null || n.While.Type == PType.Bool, "PIR04", $"{Where}: next's 'while' is {n.While?.Type}, not bool");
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

        /// <summary>Division, shifts and table reads rest on a proof, which is here or the module is refused (PIR13).</summary>
        void Facts(Instr instr) {
            (BigInteger Low, BigInteger High, bool NotZero) Known(Value v) => facts.TryGetValue(v.Name, out var f) ? f : (Unproved.Low, Unproved.High, false);
            switch (instr) {
                case Const c when c.Result.Type is { IsInt: true } or { IsFixed: true }: {
                    var lanes = c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l)).ToList();
                    facts[c.Result.Name] = (lanes.Min(), lanes.Max(), lanes.All(l => l != 0));
                    break;
                }
                case Prove p:
                    Require.That(p.Low <= p.High, "PIR04", $"{Where}: prove gives {p.A} a range from {p.Low} to {p.High}, which is empty; give the lower bound first");
                    var (low0, high0, _) = Known(p.A);
                    var (least0, most0) = p.A.Type.IsFixed ? (-(BigInteger)Fixed.Max(p.A.Type.Kind) - 1, (BigInteger)Fixed.Max(p.A.Type.Kind)) : (Int.MinOf(p.A.Type.Kind), Int.MaxOf(p.A.Type.Kind));
                    Require.That(p.Low >= least0 && p.High <= most0, "PIR04", $"{Where}: prove gives {p.A} a range from {p.Low} to {p.High}, and {p.A.Type.Element} holds {least0} to {most0}");
                    Require.That(p.High >= low0 && p.Low <= high0 && !(p.NotZero && low0 == 0 && high0 == 0), "PIR13", $"{Where}: prove says {p.A} lies from {p.Low} to {p.High}{(p.NotZero ? " and is not zero" : "")}, and it is known to lie from {low0} to {high0}");
                    facts[p.Result.Name] = (p.Low, p.High, p.NotZero || p.Low > 0 || p.High < 0);
                    break;
                case Unary { Op: UnaryOp.Sqrt } u when u.A.Type.IsFixed:
                    Require.That(Known(u.A).Low >= 0, "PIR13", $"{Where}: prove {u.A} nonnegative before sqrt");
                    break;
                case Binary { Op: Arith.Div or Arith.Rem } b when !b.A.Type.IsFloat: {
                    var (low, high, notZero) = Known(b.B);
                    Require.That(f.Effect != Effect.Gpu || b.Op != Arith.Rem || !b.A.Type.IsSigned || low > 0 && Known(b.A).Low >= 0, "PIR11",
                        $"{Where}: a rem below zero is outside the GPU subset (NVIDIA answers it wrongly); prove {b.A} at least 0 and {b.B} above it");
                    Require.That(notZero, "PIR13", $"{Where}: {Name(instr)} {b.Result} divides by {b.B}, which nothing here proves non-zero; divide by a constant, or by a 'prove {b.B}, low, high, nonzero' of it");
                    if (b.A.Type.IsSigned) {
                        var least = Int.MinOf(b.A.Type.Kind);
                        Require.That(low > -1 || high < -1 || Known(b.A).Low is var l && l > least, "PIR13", $"{Where}: {Name(instr)} {b.Result} may divide {b.A.Type.Element}'s least value by -1, which has no answer; prove the divisor above -1, or the dividend above {least}");
                    }
                    break;
                }
                case Binary { Op: Arith.Shl or Arith.Shr } b: {
                    var (low, high, _) = Known(b.B);
                    var width = b.Result.Type.Width;
                    Require.That(low >= 0 && high < width, "PIR13", $"{Where}: {Name(instr)} {b.Result} shifts by {b.B}, which nothing here proves from 0 to {width - 1}; shift by a constant, or by a 'prove {b.B}, 0, {width - 1}' of it");
                    break;
                }
                case Lookup l: {
                    var (low, high, _) = Known(l.Index);
                    var count = tables[l.Table].Values.Count;
                    Require.That(low >= 0 && high < count, "PIR13", $"{Where}: lookup {l.Result} reads @{l.Table} at {l.Index}, which nothing here proves from 0 to {count - 1}; use a constant, or a 'prove {l.Index}, 0, {count - 1}' of it");
                    break;
                }
            }
        }

        void Matches(IEnumerable<Value> values, IEnumerable<PType> types, string what) {
            var vs = values.ToList();
            var ts = types.ToList();
            Require.That(vs.Count == ts.Count, "PIR06", $"{Where}: {what} are {ts.Count} values but {vs.Count} are given; give one per result");
            for (var i = 0; i < vs.Count; i++) {
                Require.That(vs[i].Type == ts[i], "PIR06", $"{Where}: {what}: value {i} ({vs[i]}) is {vs[i].Type} where {ts[i]} is expected; convert it first");
            }
        }

        void Effects(Instr instr) {
            var memory = instr is Load or Store or Offset or Indexed or Atomic or Fault or Stack;
            Require.That(f.Effect == Effect.Node || instr is AddressOf table && f.Effect.HasFlag(Effect.Sim) && tables.ContainsKey(table.Symbol) || instr is not (AddressOf or CallPointer or Atomic or Sha256Step or CpuId or Xcr0 or Conversion { A.Type.Kind: Kind.Ptr } or Conversion { Result.Type.Kind: Kind.Ptr }), "PIR08", $"{Where}: {Name(instr)} is node code (spec/pir.md §3.2); only the node reaches raw memory, other threads and foreign code, so give the function effect node");
            Require.That(f.Effect != Effect.Gpu || instr is not Lookup, "PIR08", $"{Where}: lookup reads CPU memory, which gpu code has none of; pass values through parameters or the push block");
            switch (f.Effect) {
                case Effect.Gpu:
                    Require.That(!memory, "PIR08", $"{Where}: {Name(instr)} is CPU memory access, which gpu code has none of; pass values through parameters or the push block");
                    break;
                case Effect.Pure or Effect.Floats:
                    Require.That(!memory && instr is not (PushLoad or ShownLoad), "PIR08", $"{Where}: {Name(instr)} reads or writes memory, and a pure function touches none; pass the values as parameters, or give the function an effect");
                    break;
                default:
                    Require.That(instr is not (PushLoad or ShownLoad), "PIR08", $"{Where}: only gpu stage entries read push blocks and what the frame shows");
                    break;
            }
            if (instr is ShownLoad shown) {
                Require.That(f.Stage != Stage.None && shown.Index.Type == PType.U32 && shown.Result.Type == PType.U32, "PIR08", $"{Where}: shown reads a u32 by a u32, in a stage entry");
            }
            if (instr is PushLoad p) {
                Require.That(f.Push == p.Block, "PIR10", $"{Where}: reads push block '{p.Block}' but the entry declares {(f.Push is null ? "none" : $"'{f.Push}'")}; declare 'push {p.Block}' on the entry");
                var member = pushes[p.Block].Members.FirstOrDefault(x => x.Name == p.Member);
                Require.That(member is not null && member.Type == p.Result.Type, "PIR10", $"{Where}: push block '{p.Block}' has no member '{p.Member}' of type {p.Result.Type}; read a declared member with its type");
            }
            if (instr is Call { } x && externals.TryGetValue(x.Callee, out var e)) {
                Require.That(f.Effect.HasFlag(e.Effect) && (f.Effect != Effect.Gpu || e.Convention == Convention.Puck), "PIR09", $"{Where} ({Named(f.Effect)}) calls external @{e.Name} ({Named(e.Effect)}), which its effect does not allow; spec/pir.md §4 lists what each effect may call");
                Matches(x.Args.Take(e.Params.Count), e.Params, $"@{e.Name}'s arguments");
                Require.That(x.Args.Count == e.Params.Count || e.Variadic, "PIR06", $"{Where}: @{e.Name}'s arguments are {e.Params.Count} values but {x.Args.Count} are given; give one per parameter");
                Matches(x.Results, e.Results, $"@{e.Name}'s results");
            } else if (instr is Call c) {
                Require.That(functions.TryGetValue(c.Callee, out var g), "PIR09", $"{Where}: calls @{c.Callee}, which this module does not define; define it or call another");
                Require.That(g!.Stage == Stage.None, "PIR09", $"{Where}: calls @{g.Name}, a stage entry; entries are called by the pipeline, not by code");
                Require.That(g.Inbound == Convention.Puck, "PIR09", $"{Where}: calls @{g.Name}, which foreign code enters; take its address for the OS, or call a Puck function");
                Require.That(f.Effect.HasFlag(g.Effect), "PIR09", $"{Where} ({Named(f.Effect)}) calls @{g.Name} ({Named(g.Effect)}), which its effect does not allow; spec/pir.md §4 lists what each effect may call");
                Matches(c.Args, g.Params.Select(p => p.Type), $"@{g.Name}'s arguments");
                Matches(c.Results, g.Results, $"@{g.Name}'s results");
            }
        }

        static string Named(Effect effect) => effect.ToString().ToLowerInvariant();

        void Typecheck(Instr instr) {
            void Is(bool ok, string why) => Require.That(ok, "PIR04", $"{Where}: {Name(instr)} {why}");
            switch (instr) {
                case Const c:
                    Is(c.Lanes.Count == c.Result.Type.Lanes && (c.Result.Type.Kind != Kind.Ptr || c.Result.Type.Lanes == 1 && c.Lanes[0] == 0), $"gives {c.Lanes.Count} lanes for {c.Result.Type}; give one literal per lane, and no address but null");
                    break;
                case Binary b: {
                    var a = b.A.Type;
                    var t = b.B.Type;
                    var shapes = (a.Kind == t.Kind || b.Op == Arith.Mul && Types.Mixed(a, t)) && (a.Lanes == t.Lanes || !a.IsVector || !t.IsVector);
                    Is(shapes, $"takes {a} and {t}; both operands have one type, or one is a vector and the other its scalar");
                    Is(b.Result.Type == Types.Broadcast(a, t), $"gives {b.Result.Type} but its operands give {Types.Broadcast(a, t)}");
                    var e = a.Element;
                    var bits = b.Op is Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr;
                    Is(bits ? e.IsInt || (e.Kind == Kind.Bool && b.Op is not (Arith.Shl or Arith.Shr)) : e.IsNumeric && e.Kind != Kind.Snorm16, $"is not defined on {e}");
                    Is(b.Op is not (Arith.Rotl or Arith.Rotr) || (a == t && a is { Kind: Kind.U32 or Kind.U64, IsVector: false }), $"turns a u32 or a u64 by a count of its own type, not {a} by {t}");
                    Is(b.Mode == Mode.Proved || (e.IsInt && b.Op is Arith.Add or Arith.Sub or Arith.Mul) || (e.Kind == Kind.Unit64 && b.Mode == Mode.Wrap && b.Op is Arith.Add or Arith.Sub), $"has mode .{b.Mode.ToString().ToLowerInvariant()}, which takes integer add, sub and mul or wrapping unit64 add and sub");
                    Is(b.Op != Arith.Rem || e.IsInt, "takes integers only (spec/arithmetic.md §3)");
                    break;
                }
                case MultiplyWide m:
                    Is(!m.Carryless || m.A.Type == PType.Of(Kind.U64), "takes two u64 to a u128");
                    Is(m.A.Type == m.B.Type && (m.A.Type.Kind, m.Result.Type.Kind) is (Kind.U64, Kind.U128) or (Kind.I64, Kind.I128) && !m.A.Type.IsVector && !m.Result.Type.IsVector, $"takes two u64 to a u128, or two i64 to an i128, not {m.A.Type} and {m.B.Type} to {m.Result.Type}");
                    break;
                case Checksum c:
                    Is(c.State.Type == PType.Of(Kind.U32) && c.Word.Type == PType.Of(Kind.U64) && c.Result.Type == c.State.Type, $"takes a u32 and a u64 and gives a u32, not {c.State.Type} and {c.Word.Type} to {c.Result.Type}");
                    break;
                case Carry c:
                    Is(c.A.Type == PType.Of(Kind.U64) && c.B.Type == c.A.Type && c.In.Type == PType.Bool && c.Result.Type == c.A.Type && c.Out.Type == PType.Bool, $"takes two u64 and a bool and gives a u64 and a bool, not {c.A.Type}, {c.B.Type} and {c.In.Type}");
                    break;
                case Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } u:
                    Is(!u.A.Type.IsVector && u.Result.Type == PType.Of(Kind.I64), $"sqrt of a u128 gives an i64, not {u.A.Type} to {u.Result.Type}");
                    break;
                case Unary u:
                    Is(u.Result.Type == u.A.Type, $"must return the operand type {u.A.Type}");
                    if (u.Op == UnaryOp.Direction) {
                        Is(u.A.Type is { Kind: Kind.Unit64, IsVector: true }, $"direction takes a unit64 vector, not {u.A.Type}");
                        break;
                    }
                    if (u.Op is UnaryOp.Sqrt or UnaryOp.Isqrt) {
                        Is(u.Op == UnaryOp.Sqrt ? u.A.Type.IsFixed || u.A.Type.Kind == Kind.Float32 : u.A.Type == PType.Of(Kind.U64), $"is not defined on {u.A.Type}");
                        break;
                    }
                    if (u.Op is UnaryOp.Bswap or UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt) {
                        Is((u.Op == UnaryOp.Bswap && f.Effect != Effect.Gpu && u.A.Type == PType.Vec(Kind.U32, 4)) || !u.A.Type.IsVector && (u.A.Type.Kind is Kind.U32 or Kind.U64 || (u.A.Type.Kind == Kind.U16 && u.Op == UnaryOp.Bswap)), $"reads the bits of a u32 or a u64{(u.Op == UnaryOp.Bswap ? ", or a u16, or a CPU u32x4" : "")}, not {u.A.Type}");
                        break;
                    }
                    Is(u.Op == UnaryOp.Not ? u.A.Type.Element.IsInt || u.A.Type.Element.Kind == Kind.Bool : u.A.Type.IsNumeric && (u.A.Type.IsSigned || u.A.Type.IsFixed || u.A.Type.IsFloat), $"is not defined on {u.A.Type}");
                    break;
                case Sha256Step h:
                    Is(h.Words.Count == Sha256Step.Takes(h.Op) && h.Words.Append(h.Result).All(w => w.Type == PType.Vec(Kind.U32, 4)), $"takes {Sha256Step.Takes(h.Op)} u32x4 and gives one");
                    break;
                case Xcr0 x:
                    Is(x.Result.Type == PType.Of(Kind.U64), "gives a u64");
                    break;
                case CpuId c:
                    Is(c.Leaf.Type == PType.U32 && c.Subleaf.Type == PType.U32 && c.Result.Type == PType.Vec(Kind.U32, 4), "takes a leaf and a subleaf, each a u32, and gives a u32x4");
                    break;
                case Compare c:
                    Is(c.Result.Type == PType.Bool, "must return bool");
                    Is(c.A.Type == c.B.Type && !c.A.Type.IsVector && c.A.Type.Kind != Kind.Ptr, $"compares {c.A.Type} with {c.B.Type}; compare two scalars of one type");
                    break;
                case Select s:
                    Is(s.Cond.Type == PType.Bool && s.A.Type == s.B.Type && s.Result.Type == s.A.Type, $"needs a bool and two values of one type, not {s.Cond.Type}, {s.A.Type}, {s.B.Type}");
                    break;
                case Shade s: {
                    Require.That(f.Effect == Effect.Gpu, "PIR08", $"{Where}: shade {s.Op.ToString().ToLowerInvariant()} is a shader's, and each device rounds it its own way; give the function effect gpu");
                    var (t, whole) = (s.Args[0].Type, s.Op is ShadeOp.Floor or ShadeOp.Nearest);
                    var many = s.Op switch { ShadeOp.SmoothStep => 3, ShadeOp.Atan2 or ShadeOp.Pow => 2, _ => 1 };
                    Is(t.Kind == Kind.Float32 && s.Args.Count == many && s.Args.All(a => a.Type == t) && (whole ? s.Result.Type.Lanes == t.Lanes && s.Result.Type.Kind is Kind.I32 or Kind.U32 : s.Result.Type == t),
                        $"takes {many} of one float32 type and gives {(whole ? "as many i32 or u32" : "the same")}");
                    break;
                }
                case Clamp c:
                    Is(c.Result.Type == c.X.Type, $"must return the clamped type {c.X.Type}");
                    Is(c.X.Type == c.Lo.Type && c.X.Type == c.Hi.Type && c.X.Type.IsNumeric, $"needs three values of one numeric type, not {c.X.Type}, {c.Lo.Type}, {c.Hi.Type}");
                    break;
                case Conversion c:
                    Is(Converts(c.Op, c.A.Type, c.Result.Type), $"cannot take {c.A.Type} to {c.Result.Type}; spec/pir.md §3 lists each conversion's pairs");
                    break;
                case Prove p:
                    Is(p.Result.Type == p.A.Type && (p.A.Type.IsInt || p.A.Type.IsFixed), $"proves a range of an integer or fixed value and gives it back, not {p.A.Type} to {p.Result.Type}");
                    break;
                case Construct c:
                    Is(c.Result.Type.IsVector && c.Parts.Count == c.Result.Type.Lanes && c.Parts.All(p => p.Type == c.Result.Type.Element), $"builds {c.Result.Type} from {c.Parts.Count} parts of types {string.Join(", ", c.Parts.Select(p => p.Type))}; give one {c.Result.Type.Element} per lane");
                    break;
                case Extract e:
                    Is(e.Result.Type == e.Vector.Type.Element, $"must return one {e.Vector.Type.Element} lane");
                    Is(e.Vector.Type.IsVector && e.Lane >= 0 && e.Lane < e.Vector.Type.Lanes, $"lane {e.Lane} of {e.Vector.Type}");
                    break;
                case Insert x:
                    Is(x.Result.Type == x.Vector.Type, $"must return the vector type {x.Vector.Type}");
                    Is(x.Vector.Type.IsVector && x.Lane >= 0 && x.Lane < x.Vector.Type.Lanes && x.Part.Type == x.Vector.Type.Element, $"lane {x.Lane} of {x.Vector.Type} with a {x.Part.Type}");
                    break;
                case Load l:
                    Is(l.Address.Type == PType.Ptr && l.Offset >= 0, "needs a ptr and a non-negative offset");
                    break;
                case Fault x:
                    Is(x.At.Type == PType.Ptr, "needs the address of a text");
                    break;
                case Store s:
                    Is(s.Address.Type == PType.Ptr && s.Offset >= 0, "needs a ptr and a non-negative offset");
                    break;
                case Atomic a:
                    Is(a.Result.Type is { Kind: Kind.U32 or Kind.U64, IsVector: false }, $"works on a u32 or u64 word, not {a.Result.Type}");
                    Is(a.Address.Type == PType.Ptr && a.Offset >= 0, "needs a ptr and a non-negative offset");
                    Is(a.Operand.Type == a.Result.Type && (a.Expected is null || a.Expected.Type == a.Result.Type), $"takes words of the one type it gives, {a.Result.Type}");
                    Is((a.Expected is not null) == (a.Op == AtomicOp.SwapIf), "names an expected word for swap_if, and only for it");
                    break;
                case Offset o:
                    Is(o.Result.Type == PType.Ptr, "must return ptr");
                    Is(o.Address.Type == PType.Ptr, "needs a ptr");
                    break;
                case Lookup l:
                    Is(symbols.TryGetValue(l.Table, out var element) && element == l.Result.Type && l.Index.Type is { IsInt: true, IsVector: false }, $"reads @{l.Table} as {l.Result.Type} by a {l.Index.Type}; name a table of this module, its element type and an integer index");
                    break;
                case AddressOf a:
                    Is(symbols.ContainsKey(a.Symbol), $"names @{a.Symbol}, which is not a table, a cell or a CPU function of this module");
                    break;
                case Stack s:
                    Is(s.Bytes >= 1, "needs at least one byte");
                    break;
                case Indexed x:
                    Is(x.Address.Type == PType.Ptr && x.Count.Type is { IsInt: true, IsVector: false } && x.Stride >= 1, "needs a ptr, an integer and a stride of at least 1");
                    break;
                case CallPointer c:
                    Is(c.Target.Type == PType.Ptr && c.Args.Concat(c.Results).All(v => !v.Type.IsVector) && c.Results.Count <= 1, "needs a ptr, scalar arguments and at most one scalar result");
                    Is(c.Convention != Convention.Puck || !c.Variadic, "is variadic, which the Puck ABI has not; name a foreign convention");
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
                // exact or defined: widening integers, fixed32 → fixed, snorm16 → fixed, int → fixed, any numeric → float, float → float
                ConvertOp.Convert => a.Kind != b.Kind && (
                    (a.IsInt && b.IsInt && a.Width <= b.Width && (a.IsSigned == b.IsSigned || (!a.IsSigned && a.Width < b.Width)))
                    || (a.Kind == Kind.Fixed32 && b.Kind == Kind.Fixed64)
                    || Types.Mixed(a, b) || (a.Kind == Kind.Snorm16 && b.IsFixed && b.Kind != Kind.Unit64)
                    || (a.IsInt && b.IsFixed)
                    || (a.Kind, b.Kind) is (Kind.Ptr, Kind.U64) or (Kind.U64, Kind.Ptr)
                    || ((a.IsInt || a.IsFixed || a.IsFloat || a.Kind == Kind.Snorm16) && b.IsFloat)),
                ConvertOp.Raw => (a.Kind, b.Kind) is (Kind.Fixed64 or Kind.Unit64, Kind.I64) or (Kind.I64, Kind.Fixed64 or Kind.Unit64) or (Kind.Snorm16, Kind.I16) or (Kind.I16, Kind.Snorm16),
                ConvertOp.Round or ConvertOp.Floor => a.IsFixed && b.IsInt,
                ConvertOp.Narrow => (a.Kind == Kind.Fixed64 && b.Kind == Kind.Fixed32) || (a.IsInt && b.IsInt && a.Width > b.Width) || (a.IsInt && b.IsInt && a.IsSigned != b.IsSigned),
                ConvertOp.Wrap => a.IsInt && b.IsInt && a.Kind != b.Kind,
                _ => false,
            };
        }
    }
}
