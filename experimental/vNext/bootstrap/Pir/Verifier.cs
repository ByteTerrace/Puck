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
        foreach (var f in m.Functions) {
            new FunctionCheck(f, functions, pushes).Run();
        }
        Acyclic(m, functions);
        // Pure helpers still have to be legal at each inlining site. Check once per target
        // effect even when many paths through the call graph reach the same helper.
        var seen = new HashSet<(string, Effect)>();
        void CheckHelpers(Function caller, Effect effect) {
            foreach (var name in Calls(caller.Body)) {
                var helper = functions[name];
                if (helper.Effect != Effect.Pure || !seen.Add((name, effect))) continue;
                new FunctionCheck(helper with { Effect = effect }, functions, pushes).Run();
                CheckHelpers(helper, effect);
            }
        }
        foreach (var f in m.Functions.Where(f => f.Effect is Effect.Sim or Effect.Gpu))
            CheckHelpers(f, f.Effect);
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
        var s = t.Kind switch {
            Kind.Bool => Scalar.Bool, Kind.I8 => Scalar.I8, Kind.I16 => Scalar.I16, Kind.I32 => Scalar.I32, Kind.I64 => Scalar.I64,
            Kind.U8 => Scalar.U8, Kind.U16 => Scalar.U16, Kind.U32 => Scalar.U32, Kind.U64 => Scalar.U64, Kind.Fixed => Scalar.Fixed,
            Kind.Fixed32 => Scalar.Fixed32, Kind.Snorm16 => Scalar.Snorm16, Kind.F16 => Scalar.F16, Kind.F32 => Scalar.F32,
            _ => throw new Refusal("PIR10", "a push block holds no pointers; push values, not addresses"),
        };
        return t.IsVector ? new VecType(s, t.Lanes) : LType.Of(s);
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

    sealed class FunctionCheck(Function f, Dictionary<string, Function> functions, Dictionary<string, PushBlock> pushes) {
        readonly Dictionary<string, PType> names = new(StringComparer.Ordinal);
        readonly List<HashSet<string>> scopes = [];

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
                    (Stage.Fragment, "frag_coord") => t == PType.Vec(Kind.F32, 4),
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
                    (Stage.Vertex, "position") => t == PType.Vec(Kind.F32, 4) && ++positions == 1,
                    (Stage.Vertex or Stage.Fragment, "location") => b.Location >= 0 && locations.Add(b.Location),
                    _ => false,
                };
                Require.That(ok, "PIR10", $"{Where}: result {i} is bound {b} with type {t}, which a {f.Stage.ToString().ToLowerInvariant()} entry does not offer; see spec/pir.md §5's table");
            }
            if (f.Stage == Stage.Vertex) {
                Require.That(positions == 1, "PIR10", $"{Where}: a vertex entry returns exactly one vec4<f32> @position; add it");
            }
            Require.That(f.Stage != Stage.Compute || f.Results.Count == 0, "PIR10", $"{Where}: a compute entry returns nothing; write its outputs to storage (later) or remove the results");
        }

        void TypeAllowed(PType t, string what) {
            switch (f.Effect) {
                case Effect.Sim:
                    Require.That(!t.IsFloat, "PIR08", $"{Where}: {what} is {t}, and sim code may not use floats: simulation must give the same bits on every machine; use fixed, or move this into present code");
                    break;
                case Effect.Gpu:
                    Require.That(t.Kind is Kind.Bool or Kind.I32 or Kind.U32 or Kind.F32 or Kind.F16, "PIR11", $"{Where}: {what} is {t}, outside the GPU subset (bool, i32, u32, f32, f16 and their vectors); convert it on the CPU before pushing it");
                    break;
            }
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

        static string Name(Instr i) => i.GetType().Name.ToLowerInvariant();

        void Instruction(Instr instr) {
            foreach (var u in instr.Uses) {
                Use(u);
            }
            Effects(instr);
            Typecheck(instr);
            switch (instr) {
                case If i: {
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
                    Require.That(l.Bound >= 1 && l.Bound <= uint.MaxValue, "PIR07", $"{Where}: loop bound {l.Bound} is not between 1 and 2^32 - 1; every loop has a static bound, which gives its cost; write the bound the loop never exceeds");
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

        void Matches(IEnumerable<Value> values, IEnumerable<PType> types, string what) {
            var vs = values.ToList();
            var ts = types.ToList();
            Require.That(vs.Count == ts.Count, "PIR06", $"{Where}: {what} are {ts.Count} values but {vs.Count} are given; give one per result");
            for (var i = 0; i < vs.Count; i++) {
                Require.That(vs[i].Type == ts[i], "PIR06", $"{Where}: {what}: value {i} ({vs[i]}) is {vs[i].Type} where {ts[i]} is expected; convert it first");
            }
        }

        void Effects(Instr instr) {
            var memory = instr is Load or Store or Offset;
            switch (f.Effect) {
                case Effect.Gpu:
                    Require.That(!memory, "PIR08", $"{Where}: {Name(instr)} is CPU memory access, which gpu code has none of; pass values through parameters or the push block");
                    if (instr is Binary { Op: Arith.Rem } b) {
                        Require.That(!b.A.Type.IsSigned, "PIR11", $"{Where}: a signed rem is outside the GPU subset (NVIDIA answers it wrongly for negative operands); prove the operands non-negative and use u32");
                    }
                    break;
                case Effect.Pure:
                    Require.That(!memory && instr is not PushLoad, "PIR08", $"{Where}: {Name(instr)} reads or writes memory, and a pure function touches none; pass the values as parameters, or give the function an effect");
                    break;
                default:
                    Require.That(instr is not PushLoad, "PIR08", $"{Where}: only gpu stage entries read push blocks");
                    break;
            }
            if (instr is PushLoad p) {
                Require.That(f.Push == p.Block, "PIR10", $"{Where}: reads push block '{p.Block}' but the entry declares {(f.Push is null ? "none" : $"'{f.Push}'")}; declare 'push {p.Block}' on the entry");
                var member = pushes[p.Block].Members.FirstOrDefault(x => x.Name == p.Member);
                Require.That(member is not null && member.Type == p.Result.Type, "PIR10", $"{Where}: push block '{p.Block}' has no member '{p.Member}' of type {p.Result.Type}; read a declared member with its type");
            }
            if (instr is Call c) {
                Require.That(functions.TryGetValue(c.Callee, out var g), "PIR09", $"{Where}: calls @{c.Callee}, which this module does not define; define it or call another");
                Require.That(g!.Stage == Stage.None, "PIR09", $"{Where}: calls @{g.Name}, a stage entry; entries are called by the pipeline, not by code");
                var allowed = f.Effect switch {
                    Effect.Pure => g.Effect == Effect.Pure,
                    Effect.Sim => g.Effect is Effect.Sim or Effect.Pure,
                    Effect.Present => g.Effect is Effect.Present or Effect.Pure,
                    Effect.Gpu => g.Effect is Effect.Gpu or Effect.Pure,
                    _ => g.Effect != Effect.Gpu,
                };
                Require.That(allowed, "PIR09", $"{Where} ({f.Effect.ToString().ToLowerInvariant()}) calls @{g.Name} ({g.Effect.ToString().ToLowerInvariant()}), which its effect does not allow; spec/pir.md §4 lists what each effect may call");
                Matches(c.Args, g.Params.Select(p => p.Type), $"@{g.Name}'s arguments");
                Matches(c.Results, g.Results, $"@{g.Name}'s results");
            }
        }

        void Typecheck(Instr instr) {
            void Is(bool ok, string why) => Require.That(ok, "PIR04", $"{Where}: {Name(instr)} {why}");
            switch (instr) {
                case Const c:
                    Is(c.Lanes.Count == c.Result.Type.Lanes && c.Result.Type.Kind != Kind.Ptr, $"gives {c.Lanes.Count} lanes for {c.Result.Type}; give one literal per lane, and no pointer literals");
                    break;
                case Binary b: {
                    var a = b.A.Type;
                    var t = b.B.Type;
                    var shapes = a == t || (a.IsVector && t == a.Element) || (t.IsVector && a == t.Element);
                    Is(shapes, $"takes {a} and {t}; both operands have one type, or one is a vector and the other its scalar");
                    Is(b.Result.Type == Types.Broadcast(a, t), $"gives {b.Result.Type} but its operands give {Types.Broadcast(a, t)}");
                    var e = a.Element;
                    var bits = b.Op is Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr;
                    Is(bits ? e.IsInt || (e.Kind == Kind.Bool && b.Op is not (Arith.Shl or Arith.Shr)) : e.IsNumeric && e.Kind != Kind.Snorm16, $"is not defined on {e}");
                    Is(b.Mode == Mode.Proved || (e.IsInt && b.Op is Arith.Add or Arith.Sub or Arith.Mul), $"has mode .{b.Mode.ToString().ToLowerInvariant()}, which only integer add, sub and mul take (fixed always saturates, spec/arithmetic.md)");
                    Is(b.Op != Arith.Rem || e.IsInt, "takes integers only (spec/arithmetic.md §3)");
                    break;
                }
                case Unary u:
                    Is(u.Result.Type == u.A.Type, $"must return the operand type {u.A.Type}");
                    Is(u.Op == UnaryOp.Not ? u.A.Type.Element.IsInt || u.A.Type.Element.Kind == Kind.Bool : u.A.Type.IsNumeric && (u.A.Type.IsSigned || u.A.Type.IsFixed || u.A.Type.IsFloat), $"is not defined on {u.A.Type}");
                    break;
                case Compare c:
                    Is(c.Result.Type == PType.Bool, "must return bool");
                    Is(c.A.Type == c.B.Type && !c.A.Type.IsVector && c.A.Type.Kind != Kind.Ptr, $"compares {c.A.Type} with {c.B.Type}; compare two scalars of one type");
                    break;
                case Select s:
                    Is(s.Cond.Type == PType.Bool && s.A.Type == s.B.Type && s.Result.Type == s.A.Type, $"needs a bool and two values of one type, not {s.Cond.Type}, {s.A.Type}, {s.B.Type}");
                    break;
                case Clamp c:
                    Is(c.Result.Type == c.X.Type, $"must return the clamped type {c.X.Type}");
                    Is(c.X.Type == c.Lo.Type && c.X.Type == c.Hi.Type && c.X.Type.IsNumeric, $"needs three values of one numeric type, not {c.X.Type}, {c.Lo.Type}, {c.Hi.Type}");
                    break;
                case Conversion c:
                    Is(Converts(c.Op, c.A.Type, c.Result.Type), $"cannot take {c.A.Type} to {c.Result.Type}; spec/pir.md §3 lists each conversion's pairs");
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
                case Store s:
                    Is(s.Address.Type == PType.Ptr && s.Offset >= 0, "needs a ptr and a non-negative offset");
                    break;
                case Offset o:
                    Is(o.Result.Type == PType.Ptr, "must return ptr");
                    Is(o.Address.Type == PType.Ptr, "needs a ptr");
                    break;
                case Yield or Next or Return or Call or If or Loop or PushLoad:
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
                    (a.IsInt && b.IsInt && Width(a) <= Width(b) && (a.IsSigned == b.IsSigned || (!a.IsSigned && Width(a) < Width(b))))
                    || (a.Kind == Kind.Fixed32 && b.Kind == Kind.Fixed)
                    || (a.Kind == Kind.Snorm16 && b.IsFixed)
                    || (a.IsInt && b.IsFixed)
                    || ((a.IsInt || a.IsFixed || a.IsFloat || a.Kind == Kind.Snorm16) && b.IsFloat)),
                ConvertOp.Round or ConvertOp.Floor => a.IsFixed && b.IsInt,
                ConvertOp.Narrow => (a.Kind == Kind.Fixed && b.Kind == Kind.Fixed32) || (a.IsInt && b.IsInt && Width(a) > Width(b)) || (a.IsInt && b.IsInt && a.IsSigned != b.IsSigned),
                ConvertOp.Wrap => a.IsInt && b.IsInt && a.Kind != b.Kind,
                _ => false,
            };
        }

        static int Width(PType t) => t.Kind switch { Kind.I8 or Kind.U8 => 8, Kind.I16 or Kind.U16 => 16, Kind.I32 or Kind.U32 => 32, _ => 64 };
    }
}
