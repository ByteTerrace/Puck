using Puck.Formats;
using Puck.Pir;
using Binding = Puck.Pir.Binding;

namespace Puck.SpirV;

/// <summary>Captures the lowered shader entry interface: stage, inputs, outputs, optional push block, and compute workgroup size.</summary>
public sealed record EntryInterface(Stage Stage, IReadOnlyList<(Binding Binding, PType Type)> Inputs, IReadOnlyList<(Binding Binding, PType Type)> Outputs, PushBlock? Push, IReadOnlyList<int> LocalSize);

/// <summary>
/// Lowers a verified PIR shader stage entry into a structured <see cref="Cfg"/>, inlining all helper calls.
/// </summary>
/// <remarks>
/// Regions become basic blocks, parameters become phi nodes, <c>if</c> becomes a selection construct, and <c>loop</c>
/// checks the iteration limit capped at 2^32 - 1 and any <c>while</c> condition in its continue block. Rejects saturating integer arithmetic
/// and <c>float16</c> with <c>PIR11</c>.
/// </remarks>
sealed class Lowering {
    readonly Cfg cfg = new();
    readonly Dictionary<string, Function> functions;
    readonly Function entry;
    readonly PushBlock? push;
    Block current;

    Lowering(Module module, Function entry) {
        functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        this.entry = entry;
        push = entry.Push is null ? null : module.PushBlocks.Single(p => p.Name == entry.Push);
        current = cfg.Entry;
    }

    public static (Cfg Graph, EntryInterface Interface) Lower(Module module, Function entry) {
        var l = new Lowering(module, entry);
        var iface = new EntryInterface(entry.Stage,
            [.. entry.Params.Select((p, i) => (entry.ParamBindings[i]!, p.Type))],
            [.. entry.Results.Select((t, i) => (entry.ResultBindings[i]!, t))],
            l.push, [.. entry.LocalSize]);
        foreach (var t in iface.Inputs.Select(x => x.Type).Concat(iface.Outputs.Select(x => x.Type)).Concat(l.push?.Members.Select(m => m.Type) ?? [])) {
            l.Subset(t, "an interface or push value");
            Require.That(t.Kind != Kind.Bool, "PIR11", $"Function `@{entry.Name}`: `bool` cannot cross a shader interface or push block (SPIR-V assigns no layout size to `bool`). Pass a `u32` instead.");
        }
        var env = new Dictionary<string, Val>(StringComparer.Ordinal);
        for (var i = 0; i < entry.Params.Count; i++) {
            var v = l.cfg.NewVal(entry.Params[i].Type);
            l.current.Body.Add(new LoadInput(v, i));
            env[entry.Params[i].Name] = v;
        }
        var results = l.Body(entry.Body.Body, env, entry);
        for (var i = 0; i < results.Count; i++) {
            l.current.Body.Add(new StoreOutput(i, results[i]));
        }
        l.current.Exit = new Ret();
        return (l.cfg, iface);
    }

    void Subset(PType t, string what) =>
        Require.That(t.Kind is Kind.Bool or Kind.I32 or Kind.U32 or Kind.Float32, "PIR11", $"Function `@{entry.Name}`: {what} has type `{t}`; GPU lowering supports only `bool`, `i32`, `u32`, `float32`, and their vectors (`float16` is not supported)");

    /// <summary>Lowers a region's instructions into <see cref="current"/> and returns the values supplied to its terminator.</summary>
    List<Val> Body(Seq<Instr> body, Dictionary<string, Val> env, Function f) {
        foreach (var instr in body) {
            foreach (var d in instr.Defines) {
                Subset(d.Type, d.ToString());
            }
            switch (instr) {
                case Pir.Return r:
                    return [.. r.Values.Select(v => env[v.Name])];
                case Yield y:
                    return [.. y.Values.Select(v => env[v.Name])];
                case Next n:
                    return [.. n.Values.Select(v => env[v.Name]), .. n.While is null ? [] : new[] { env[n.While.Name] }];
                default:
                    Instruction(instr, env, f);
                    break;
            }
        }
        throw new BackEndDefect($"Internal error in `@{f.Name}`. A verified region has no terminator");
    }

    Val Emit(PType type, ushort op, params Val[] args) {
        var v = cfg.NewVal(type);
        current.Body.Add(new Compute(v, op, args, []));
        return v;
    }

    Val Ext(PType type, uint instruction, params Val[] args) {
        var v = cfg.NewVal(type);
        current.Body.Add(new Glsl(v, instruction, args));
        return v;
    }

    Val Min(Val x, Val y) => Ext(x.Type, x.Type.IsFloat ? Glsl450.FMin : x.Type.IsSigned ? Glsl450.SMin : Glsl450.UMin, x, y);
    Val Max(Val x, Val y) => Ext(x.Type, x.Type.IsFloat ? Glsl450.FMax : x.Type.IsSigned ? Glsl450.SMax : Glsl450.UMax, x, y);

    /// <summary>Broadcasts scalar <paramref name="s"/> into a vector of <paramref name="lanes"/> elements (constant composite when <paramref name="s"/> is constant).</summary>
    Val Splat(Val s, int lanes) {
        var t = PType.Vec(s.Type.Kind, lanes);
        if (s.IsConstant) {
            return cfg.Constant(t, [.. Enumerable.Repeat(s.Lanes![0], lanes)]);
        }
        var v = cfg.NewVal(t);
        current.Body.Add(new Compute(v, Ops.CompositeConstruct, [.. Enumerable.Repeat(s, lanes)], []));
        return v;
    }

    (Val, Val) Broadcast(Val a, Val b) =>
        a.Type.IsVector && !b.Type.IsVector ? (a, Splat(b, a.Type.Lanes))
        : b.Type.IsVector && !a.Type.IsVector ? (Splat(a, b.Type.Lanes), b)
        : (a, b);

    static uint Lane32(ulong bits) => (uint)bits;

    Val U32(uint v) => cfg.Constant(PType.U32, [v]);

    /// <summary>Emits a 32-bit rotate using shifts masked to <c>0..=31</c> because SPIR-V has no rotate op and shift counts &gt;= 32 are undefined.</summary>
    Val Rotate(Val x, Val n, bool right) {
        var (by, back) = n.IsConstant ? (U32((uint)n.Lanes![0] & 31), U32((32 - ((uint)n.Lanes[0] & 31)) & 31))
            : (Emit(PType.U32, Ops.BitwiseAnd, n, U32(31)), Emit(PType.U32, Ops.BitwiseAnd, Emit(PType.U32, Ops.ISub, U32(0), n), U32(31)));
        return Emit(PType.U32, Ops.BitwiseOr, Emit(PType.U32, right ? Ops.ShiftRightLogical : Ops.ShiftLeftLogical, x, by), Emit(PType.U32, right ? Ops.ShiftLeftLogical : Ops.ShiftRightLogical, x, back));
    }

    /// <summary>Reverses the bytes of a <c>u32</c>: rotating left by 8 aligns bytes 3 and 1, and rotating left by 24 aligns bytes 2 and 0.</summary>
    Val SwapBytes(Val x) => Emit(PType.U32, Ops.BitwiseOr,
        Emit(PType.U32, Ops.BitwiseAnd, Rotate(x, U32(8), false), U32(0x00FF00FF)), Emit(PType.U32, Ops.BitwiseAnd, Rotate(x, U32(24), false), U32(0xFF00FF00)));

    void Instruction(Instr instr, Dictionary<string, Val> env, Function f) {
        Val Get(Value v) => env[v.Name];
        string where = $"@{f.Name}";
        switch (instr) {
            case Const c:
                env[c.Result.Name] = cfg.Constant(c.Result.Type, [.. c.Lanes.Select(b => c.Result.Type.Kind == Kind.Bool ? (b != 0 ? 1UL : 0UL) : Lane32((ulong)b))]);
                break;
            case Binary b: {
                var t = b.Result.Type;
                var e = t.Element;
                var by = Get(b.B);
                if (!by.IsConstant && b.Op is Arith.Shl or Arith.Shr) {
                    by = Emit(by.Type, Ops.BitwiseAnd, by, Every(by.Type, 31));
                } else if (!by.IsConstant && e.IsInt && b.Op is Arith.Div or Arith.Rem) {
                    by = Divisor(by, proved[(f, b.B.Name)], $"{where}: {b.Result}");
                }
                var (x, y) = Broadcast(Get(b.A), by);
                Require.That(b.Mode != Mode.Sat, "PIR11", $"Function `@{f.Name}`: saturating `{b.Op.ToString().ToLowerInvariant()}.sat` (`{b.Result}`) has no GPU lowering. Prove the range or use `.wrap`.");
                env[b.Result.Name] = b.Op switch {
                    Arith.Add => Emit(t, e.IsFloat ? Ops.FAdd : Ops.IAdd, x, y),
                    Arith.Sub => Emit(t, e.IsFloat ? Ops.FSub : Ops.ISub, x, y),
                    Arith.Mul => Emit(t, e.IsFloat ? Ops.FMul : Ops.IMul, x, y),
                    Arith.Div => Emit(t, e.IsFloat ? Ops.FDiv : e.IsSigned ? Ops.SDiv : Ops.UDiv, x, y),
                    Arith.Rem when e.Kind == Kind.U32 => Emit(t, Ops.UMod, x, y),
                    Arith.Rem => Emit(t, Ops.Bitcast, Emit(Unsigned(x).Type, Ops.UMod, Unsigned(x), Unsigned(y))),  // Operands are proved nonnegative (PIR11).
                    Arith.Min => Min(x, y),
                    Arith.Max => Max(x, y),
                    Arith.And => Emit(t, e.Kind == Kind.Bool ? Ops.LogicalAnd : Ops.BitwiseAnd, x, y),
                    Arith.Or => Emit(t, e.Kind == Kind.Bool ? Ops.LogicalOr : Ops.BitwiseOr, x, y),
                    Arith.Xor => Emit(t, e.Kind == Kind.Bool ? Ops.LogicalNotEqual : Ops.BitwiseXor, x, y),
                    Arith.Shl => Emit(t, Ops.ShiftLeftLogical, x, y),
                    Arith.Rotl or Arith.Rotr => Rotate(x, y, b.Op == Arith.Rotr),
                    Arith.Shr => Emit(t, e.IsSigned ? Ops.ShiftRightArithmetic : Ops.ShiftRightLogical, x, y),
                };
                break;
            }
            case Unary u: {
                var a = Get(u.A);
                var e = u.A.Type.Element;
                env[u.Result.Name] = u.Op switch {
                    UnaryOp.Neg => Emit(u.Result.Type, e.IsFloat ? Ops.FNegate : Ops.SNegate, a),
                    UnaryOp.Sqrt => Ext(u.Result.Type, Glsl450.Sqrt, a),
                    UnaryOp.Abs => Ext(u.Result.Type, e.IsFloat ? Glsl450.FAbs : Glsl450.SAbs, a),
                    UnaryOp.Not => Emit(u.Result.Type, e.Kind == Kind.Bool ? Ops.LogicalNot : Ops.Not, a),
                    UnaryOp.Bswap => SwapBytes(a),
                    UnaryOp.Popcount => Emit(u.Result.Type, Ops.BitCount, a),
                    // The zero sentinel -1 is UINT_MAX. Both 31 - UINT_MAX (wrapping) and unsigned min(UINT_MAX, 32) return 32.
                    UnaryOp.Lzcnt => Emit(u.Result.Type, Ops.ISub, U32(31), Ext(u.Result.Type, Glsl450.FindUMsb, a)),
                    UnaryOp.Tzcnt => Min(Ext(u.Result.Type, Glsl450.FindILsb, a), U32(32)),
                    UnaryOp.Isqrt or UnaryOp.Direction => throw new BackEndDefect($"At `{where}`, no GPU lowering exists for `{u.Op}`"),
                };
                break;
            }
            case Compare c: {
                var t = c.A.Type;
                var op = t.Kind == Kind.Bool
                    ? c.Op switch { Cmp.Eq => Ops.LogicalEqual, Cmp.Ne => Ops.LogicalNotEqual, Cmp.Lt or Cmp.Le or Cmp.Gt or Cmp.Ge => (ushort)0 }
                    : t.IsFloat
                    ? c.Op switch { Cmp.Eq => Ops.FOrdEqual, Cmp.Ne => Ops.FUnordNotEqual, Cmp.Lt => Ops.FOrdLessThan, Cmp.Le => Ops.FOrdLessThanEqual, Cmp.Gt => Ops.FOrdGreaterThan, Cmp.Ge => Ops.FOrdGreaterThanEqual }
                    : t.IsSigned
                    ? c.Op switch { Cmp.Eq => Ops.IEqual, Cmp.Ne => Ops.INotEqual, Cmp.Lt => Ops.SLessThan, Cmp.Le => Ops.SLessThanEqual, Cmp.Gt => Ops.SGreaterThan, Cmp.Ge => Ops.SGreaterThanEqual }
                    : c.Op switch { Cmp.Eq => Ops.IEqual, Cmp.Ne => Ops.INotEqual, Cmp.Lt => Ops.ULessThan, Cmp.Le => Ops.ULessThanEqual, Cmp.Gt => Ops.UGreaterThan, Cmp.Ge => Ops.UGreaterThanEqual };
                Require.That(op != 0, "PIR11", $"Function `@{f.Name}`: ordering comparison on `bool` (`{c.Result}`) is unsupported; use `eq` or `ne`");
                env[c.Result.Name] = Emit(PType.Bool, op, Get(c.A), Get(c.B));
                break;
            }
            case Pir.Select s:
                env[s.Result.Name] = Emit(s.Result.Type, Ops.Select, Get(s.Cond), Get(s.A), Get(s.B));
                break;
            case Shade { Op: ShadeOp.Floor or ShadeOp.Nearest } s: {
                // OpConvertFTo* needs an in-range operand. NClamp maps NaN to the lower bound and caps at the last float32 that fits.
                var (type, to) = (s.Args[0].Type, s.Result.Type);
                Val Every(float v) => cfg.Constant(type, [.. Enumerable.Repeat((ulong)BitConverter.SingleToUInt32Bits(v), type.Lanes)]);
                var whole = Ext(type, s.Op == ShadeOp.Floor ? Glsl450.Floor : Glsl450.RoundEven, Get(s.Args[0]));
                var held = Ext(type, Glsl450.NClamp, whole, Every(to.IsSigned ? int.MinValue : 0), Every(to.IsSigned ? 2147483520f : 4294967040f));
                env[s.Result.Name] = Emit(to, to.IsSigned ? Ops.ConvertFToS : Ops.ConvertFToU, held);
                break;
            }
            case Shade s:
                env[s.Result.Name] = Ext(s.Result.Type, s.Op switch {
                    ShadeOp.Sqrt => Glsl450.Sqrt, ShadeOp.Sin => Glsl450.Sin, ShadeOp.Cos => Glsl450.Cos, ShadeOp.Atan2 => Glsl450.Atan2, ShadeOp.Pow => Glsl450.Pow, ShadeOp.Exp => Glsl450.Exp,
                    ShadeOp.Fract => Glsl450.Fract, ShadeOp.SmoothStep => Glsl450.SmoothStep,
                    ShadeOp.Floor or ShadeOp.Nearest => throw new BackEndDefect($"`{s.Op}` is lowered above, to a whole number"),
                }, [.. s.Args.Select(Get)]);
                break;
            case Clamp c:
                // GLSL.std.450 instructions 43–45 produce undefined results when lo > hi. PIR returns hi in that lane.
                env[c.Result.Name] = Min(Max(Get(c.X), Get(c.Lo)), Get(c.Hi));
                break;
            case Conversion c:
                env[c.Result.Name] = Convert(c, Get(c.A), where);
                break;
            case Construct c:
                env[c.Result.Name] = Emit(c.Result.Type, Ops.CompositeConstruct, [.. c.Parts.Select(Get)]);
                break;
            case Extract x: {
                var v = cfg.NewVal(x.Result.Type);
                current.Body.Add(new Compute(v, Ops.CompositeExtract, [Get(x.Vector)], [(uint)x.Lane]));
                env[x.Result.Name] = v;
                break;
            }
            case Insert x: {
                var v = cfg.NewVal(x.Result.Type);
                current.Body.Add(new Compute(v, Ops.CompositeInsert, [Get(x.Part), Get(x.Vector)], [(uint)x.Lane]));
                env[x.Result.Name] = v;
                break;
            }
            case PushLoad p: {
                var member = push!.Members.Select((m, i) => (m, i)).Single(x => x.m.Name == p.Member).i;
                var v = cfg.NewVal(p.Result.Type);
                current.Body.Add(new LoadPush(v, member));
                env[p.Result.Name] = v;
                break;
            }
            case ShownLoad s: {
                var v = cfg.NewVal(PType.U32);
                current.Body.Add(new LoadShown(v, Get(s.Index)));
                env[s.Result.Name] = v;
                break;
            }
            case Call c: {
                // Inline callee body directly with parameters bound to argument values.
                var g = functions[c.Callee];
                var inner = new Dictionary<string, Val>(StringComparer.Ordinal);
                for (var i = 0; i < g.Params.Count; i++) {
                    inner[g.Params[i].Name] = Get(c.Args[i]);
                }
                var results = Body(g.Body.Body, inner, g);
                for (var i = 0; i < c.Results.Count; i++) {
                    env[c.Results[i].Name] = results[i];
                }
                break;
            }
            case Prove p:
                env[p.Result.Name] = Get(p.A);
                proved[(f, p.Result.Name)] = p;
                break;
            case If i:
                LowerIf(i, env, f);
                break;
            case Loop l:
                LowerLoop(l, env, f);
                break;
            default:
                throw new Refusal("PIR11", $"Function `@{f.Name}`: `{instr.GetType().Name.ToLowerInvariant()}` has no GPU lowering");
        }
    }

    /// <summary>Records the <see cref="Prove"/> instruction for each value name per function, preserved across inlining.</summary>
    readonly Dictionary<(Function, string), Prove> proved = [];

    Val Every(PType type, int lane) => cfg.Constant(type, [.. Enumerable.Repeat((ulong)(uint)lane, type.Lanes)]);
    Val Unsigned(Val v) => v.Type with { Kind = Kind.U32 } is var t && v.IsConstant ? cfg.Constant(t, v.Lanes!) : Emit(t, Ops.Bitcast, v);

    /// <summary>Clamps <paramref name="y"/> explicitly to its proven non-zero side so <see cref="GpuRules"/> can verify division safety.</summary>
    Val Divisor(Val y, Prove p, string where) => p.Low > 0 ? Max(y, Every(y.Type, 1)) : p.High < -1 ? Min(y, Every(y.Type, -2))
        : throw new Refusal("PIR11", $"Divisor `{p.A}` at `{where}` is not proved strictly positive or strictly below `-1`, as required by GPU division rules. Prove it `> 0` or `< -1`.");

    Val Convert(Conversion c, Val a, string where) {
        var from = c.A.Type.Element;
        var to = c.Result.Type.Element;
        var t = c.Result.Type;
        switch (c.Op) {
            case ConvertOp.Convert when from.IsInt && to.IsFloat:
                return Emit(t, from.IsSigned ? Ops.ConvertSToF : Ops.ConvertUToF, a);
            case ConvertOp.Wrap when from.IsInt && to.IsInt:
                return Emit(t, Ops.Bitcast, a);
            case ConvertOp.Narrow when from.Kind == Kind.I32 && to.Kind == Kind.U32: {
                var zero = cfg.Constant(c.A.Type, [.. Enumerable.Repeat(0UL, t.Lanes)]);
                return Emit(t, Ops.Bitcast, Ext(c.A.Type, Glsl450.SMax, a, zero));
            }
            case ConvertOp.Narrow when from.Kind == Kind.U32 && to.Kind == Kind.I32: {
                var max = cfg.Constant(c.A.Type, [.. Enumerable.Repeat((ulong)int.MaxValue, t.Lanes)]);
                return Emit(t, Ops.Bitcast, Ext(c.A.Type, Glsl450.UMin, a, max));
            }
            // Fixed-point rounding and raw bits are CPU-only, and other pairs of kinds have no GPU form.
            case ConvertOp.Round or ConvertOp.Floor or ConvertOp.Raw or ConvertOp.Convert or ConvertOp.Wrap or ConvertOp.Narrow:
            default:
                throw new Refusal("PIR11", $"Function `{where}`: conversion `{c.Op.ToString().ToLowerInvariant()}` from `{c.A.Type}` to `{c.Result.Type}` has no GPU lowering");
        }
    }

    void LowerIf(If i, Dictionary<string, Val> env, Function f) {
        var header = current;
        var then = cfg.NewBlock();
        var otherwise = i.Else is null ? null : cfg.NewBlock();
        var merge = cfg.NewBlock();
        header.Merge = new SelectionMerge(merge);
        header.Exit = new Branch(env[i.Cond.Name], then, otherwise ?? merge);
        if (i.Then.Body[0] is Discard) {
            then.Exit = new Dropped();
            current = merge;
            return;
        }
        current = then;
        var a = Body(i.Then.Body, env, f);
        var thenEnd = current;
        thenEnd.Exit = new Jump(merge);
        List<Val> b = [];
        var elseEnd = header;
        if (i.Else is not null) {
            current = otherwise!;
            b = Body(i.Else.Body, env, f);
            elseEnd = current;
            elseEnd.Exit = new Jump(merge);
        }
        current = merge;
        for (var k = 0; k < i.Results.Count; k++) {
            var phi = new Phi(cfg.NewVal(i.Results[k].Type));
            phi.Incoming.Add((a[k], thenEnd));
            phi.Incoming.Add((b[k], elseEnd));
            merge.Phis.Add(phi);
            env[i.Results[k].Name] = phi.Result;
        }
    }

    void LowerLoop(Loop l, Dictionary<string, Val> env, Function f) {
        var pre = current;
        var header = cfg.NewBlock();
        var body = cfg.NewBlock();
        var cont = cfg.NewBlock();
        var merge = cfg.NewBlock();
        pre.Exit = new Jump(header);
        header.Merge = new LoopMerge(merge, cont);
        header.Exit = new Jump(body);
        // Even loops without a named index use the counter in the continue block.
        var index = new Phi(cfg.NewVal(PType.U32));
        header.Phis.Add(index);
        var carried = l.Body.Params.Skip(l.Index ? 1 : 0).ToList();
        var phis = carried.Select(p => new Phi(cfg.NewVal(p.Type))).ToList();
        header.Phis.AddRange(phis);
        if (l.Index) {
            env[l.Body.Params[0].Name] = index.Result;
        }
        for (var k = 0; k < carried.Count; k++) {
            env[carried[k].Name] = phis[k].Result;
        }
        current = body;
        var next = Body(l.Body.Body, env, f);
        var bodyEnd = current;
        bodyEnd.Exit = new Jump(cont);
        var values = next.Take(carried.Count).ToList();
        var more = next.Count > carried.Count ? next[^1] : null;
        // Continue target: i + 1 < bound, and the loop's own condition. After 2^32 iterations i + 1 wraps to 0, and no
        // 32-bit bound can express that count, so that loop tests i + 1 != 0.
        current = cont;
        var one = cfg.Constant(PType.U32, [1]);
        var all = l.Bound > uint.MaxValue;
        var bound = cfg.Constant(PType.U32, [all ? 0 : (ulong)l.Bound]);
        var i1 = Emit(PType.U32, Ops.IAdd, index.Result, one);
        var inBound = Emit(PType.Bool, all ? Ops.INotEqual : Ops.ULessThan, i1, bound);
        var go = more is null ? inBound : Emit(PType.Bool, Ops.LogicalAnd, inBound, more);
        cont.Exit = new Branch(go, header, merge);
        index.Incoming.Add((cfg.Constant(PType.U32, [0]), pre));
        index.Incoming.Add((i1, cont));
        for (var k = 0; k < carried.Count; k++) {
            phis[k].Incoming.Add((env[l.Inits[k].Name], pre));
            phis[k].Incoming.Add((values[k], cont));
        }
        current = merge;
        for (var k = 0; k < l.Results.Count; k++) {
            env[l.Results[k].Name] = values[k];
        }
    }
}

/// <summary>Instruction numbers from Khronos <c>GLSL.std.450</c> rev. 9, Table 1.</summary>
public static class Glsl450 {
    public const uint RoundEven = 2, Floor = 8, Fract = 10, Sin = 13, Cos = 14, Atan2 = 25, Pow = 26, Exp = 27, Sqrt = 31, SmoothStep = 49, NClamp = 81;
    public const uint FAbs = 4, SAbs = 5, FMin = 37, UMin = 38, SMin = 39, FMax = 40, UMax = 41, SMax = 42, FindILsb = 73, FindUMsb = 75;
}
