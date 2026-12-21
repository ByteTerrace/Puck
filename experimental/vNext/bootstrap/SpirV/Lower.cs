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
sealed partial class Lowering {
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
        foreach (var t in iface.Inputs.Select(x => x.Type).Concat(iface.Outputs.Where(x => entry.Stage != Stage.Compute).Select(x => x.Type)).Concat(l.push?.Members.Select(m => m.Type) ?? [])) {
            l.Subset(t, "an interface or push value");
            Require.That(t.Kind is Kind.I32 or Kind.U32 or Kind.Float32, "PIR11", $"Function `@{entry.Name}`: only 32-bit numbers can cross this shader interface or push block. Pass a `u32` instead.");
        }
        var env = new Dictionary<string, Val>(StringComparer.Ordinal);
        for (var i = 0; i < entry.Params.Count; i++) {
            var v = l.cfg.NewVal(entry.Params[i].Type);
            l.current.Body.Add(new LoadInput(v, i));
            env[entry.Params[i].Name] = v;
        }
        if (entry.Stage == Stage.Compute && entry.Results.Count == 1) {
            l.Kernel(env);
            return (l.cfg, iface);
        }
        var results = l.Body(entry.Body.Body, env, entry);
        for (var i = 0; i < results.Count; i++) {
            l.current.Body.Add(new StoreOutput(i, results[i]));
        }
        l.current.Exit = new Ret();
        return (l.cfg, iface);
    }

    // Keep even the first read inside the guard. The last group may be partly empty.
    void Kernel(Dictionary<string, Val> env) {
        var global = entry.Params.Where((_, i) => entry.ParamBindings[i]!.Builtin == "global_id").Single();
        var index = Part(env[global.Name], 0, PType.U32);
        var count = U32((uint)entry.ResultBindings[0]!.Location);
        var body = cfg.NewBlock();
        var end = cfg.NewBlock();
        current.Merge = new SelectionMerge(end);
        current.Exit = new Branch(Test(Ops.ULessThan, index, count), body, end);
        current = body;
        var result = Body(entry.Body.Body, env, entry).Single();
        var start = cfg.NewVal(PType.U32);
        current.Body.Add(new LoadPush(start, push!.Members.Select((m, i) => (m, i)).Single(x => x.m.Name == "work").i));
        var stride = result.Type.Width / 32;
        var first = Add(start, Emit(PType.U32, Ops.IMul, index, U32((uint)(result.Type.Lanes * stride))));
        for (var lane = 0; lane < result.Type.Lanes; lane++) {
            var value = Lane(result, lane);
            var at = Add(first, U32((uint)(lane * stride)));
            if (stride == 1) {
                current.Body.Add(new StoreWord(at, Bit(value, PType.U32)));
            } else {
                var bits = Bit(value, U64);
                current.Body.Add(new StoreWord(at, Resize(bits, PType.U32)));
                current.Body.Add(new StoreWord(Add(at, U32(1)), Resize(Right(bits, 32), PType.U32)));
            }
        }
        current.Exit = new Jump(end);
        current = end;
        current.Exit = new Ret();
    }

    Val Element(Val index, PType t) {
        Val Read(int offset) {
            var word = cfg.NewVal(PType.U32);
            current.Body.Add(new LoadShown(word, Add(index, U32((uint)offset)), true));
            return word;
        }
        return ByLane(t, i => Bit(t.Width == 32 ? Read(i) :
            Or(Resize(Read(i * 2), U64), Left(Resize(Read(i * 2 + 1), U64), 32)), t.Element));
    }

    void Subset(PType t, string what) =>
        Require.That(t.OnGpu, "PIR11", $"Function `@{entry.Name}`: {what} has type `{t}`; unsupported GPU arithmetic type");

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

    Val Min(Val x, Val y) => Ext(x.Type, x.Type.IsFloat ? Glsl450.FMin : x.Type.IsSigned || x.Type.IsFixed ? Glsl450.SMin : Glsl450.UMin, x, y);
    Val Max(Val x, Val y) => Ext(x.Type, x.Type.IsFloat ? Glsl450.FMax : x.Type.IsSigned || x.Type.IsFixed ? Glsl450.SMax : Glsl450.UMax, x, y);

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

    Val U32(uint v) => cfg.Constant(PType.U32, [v]);

    /// <summary>Emits a 32-bit rotate using shifts masked to <c>0..=31</c> because SPIR-V has no rotate op and shift counts &gt;= 32 are undefined.</summary>
    Val Rotate(Val x, Val n, bool right) {
        if (x.Type.Width == 64) {
            Val Shift(Val by, bool down) => Emit(U64, down ? Ops.ShiftRightLogical : Ops.ShiftLeftLogical, x, And(by, U(63)));
            return Or(Shift(n, right), Shift(Sub(U(0), n), !right));
        }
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
                env[c.Result.Name] = c.Result.Type.Width == 128
                    ? Pack(c.Result.Type, U((ulong)c.Lanes[0]), U((ulong)(c.Lanes[0] >> 64)))
                    : cfg.Constant(c.Result.Type, [.. c.Lanes.Select(b => c.Result.Type.Kind == Kind.Bool ? (b != 0 ? 1UL : 0UL) : (ulong)b)]);
                break;
            case MultiplyWide { Carryless: false } p:
                env[p.Result.Name] = Product(Get(p.A), Get(p.B), p.A.Type.IsSigned);
                break;
            case Carry c: {
                var a = Get(c.A);
                var b = Get(c.B);
                var first = c.Borrow ? Sub(a, b) : Add(a, b);
                var one = Pick(Get(c.In), U(1), U(0));
                var next = c.Borrow ? Sub(first, one) : Add(first, one);
                env[c.Out.Name] = Test(Ops.LogicalOr, Test(Ops.ULessThan, c.Borrow ? a : first, c.Borrow ? b : a),
                    Test(Ops.ULessThan, c.Borrow ? first : next, c.Borrow ? one : first));
                env[c.Result.Name] = next;
                break;
            }
            case Binary b: {
                var t = b.Result.Type;
                var e = t.Element;
                var by = Get(b.B);
                if (t == U64 && b.Op is Arith.Shl or Arith.Shr && by.Lanes is [32]) {
                    env[b.Result.Name] = b.Op == Arith.Shl ? Left(Get(b.A), 32) : Right(Get(b.A), 32);
                    break;
                }
                if (t.Width == 128) {
                    Require.That(b.Mode != Mode.Sat, "PIR11", "128-bit saturating operations are not available in shaders.");
                    env[b.Result.Name] = PairOp(b.Op, Get(b.A), by);
                    break;
                }
                if (b.Mode == Mode.Sat || t.IsFixed && b.Mode != Mode.Wrap && b.Op is Arith.Add or Arith.Sub or Arith.Mul) {
                    env[b.Result.Name] = ByLane(t, k => Bounded(b.Op, t.Kind, Lane(Get(b.A), k), Lane(by, k)));
                    break;
                }
                if (t.IsFixed && b.Op == Arith.Div) {
                    env[b.Result.Name] = ByLane(t, k => DivideFixed(t.Kind, Lane(Get(b.A), k), Lane(by, k)));
                    break;
                }
                if (!by.IsConstant && b.Op is Arith.Shl or Arith.Shr) {
                    by = Emit(by.Type, Ops.BitwiseAnd, by, Every(by.Type, t.Width - 1));
                } else if (!by.IsConstant && e.IsInt && b.Op is Arith.Div or Arith.Rem) {
                    by = Divisor(by, proved[(f, b.B.Name)], $"{where}: {b.Result}");
                }
                var (x, y) = Broadcast(Get(b.A), by);
                env[b.Result.Name] = b.Op switch {
                    Arith.Add => Emit(t, e.IsFloat ? Ops.FAdd : Ops.IAdd, x, y),
                    Arith.Sub => Emit(t, e.IsFloat ? Ops.FSub : Ops.ISub, x, y),
                    Arith.Mul => Emit(t, e.IsFloat ? Ops.FMul : Ops.IMul, x, y),
                    Arith.Div => Emit(t, e.IsFloat ? Ops.FDiv : e.IsSigned ? Ops.SDiv : Ops.UDiv, x, y),
                    Arith.Rem when !e.IsSigned => Emit(t, Ops.UMod, x, y),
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
                if (e.Width == 128 || e.IsFixed || e.Width == 64 && u.Op is not (UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Not)) {
                    env[u.Result.Name] = ByLane(u.Result.Type, k => LongUnary(u, Lane(a, k)));
                    break;
                }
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
                if (t.Width == 128) {
                    env[c.Result.Name] = PairTest(c.Op, Get(c.A), Get(c.B));
                    break;
                }
                var op = t.Kind == Kind.Bool
                    ? c.Op switch { Cmp.Eq => Ops.LogicalEqual, Cmp.Ne => Ops.LogicalNotEqual, Cmp.Lt or Cmp.Le or Cmp.Gt or Cmp.Ge => (ushort)0 }
                    : t.IsFloat
                    ? c.Op switch { Cmp.Eq => Ops.FOrdEqual, Cmp.Ne => Ops.FUnordNotEqual, Cmp.Lt => Ops.FOrdLessThan, Cmp.Le => Ops.FOrdLessThanEqual, Cmp.Gt => Ops.FOrdGreaterThan, Cmp.Ge => Ops.FOrdGreaterThanEqual }
                    : t.IsSigned || t.IsFixed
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
                env[c.Result.Name] = c.Result.Type.Width >= 64 || c.A.Type.Width >= 64
                    ? ByLane(c.Result.Type, k => Change(Lane(Get(c.A), k), c.A.Type.Element, c.Result.Type.Element, c.Op))
                    : Convert(c, Get(c.A), where);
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
            case ShownLoad { Computed: true } s:
                env[s.Result.Name] = Element(Get(s.Index), s.Result.Type);
                break;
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

    Val Every(PType type, int lane) => cfg.Constant(type, [.. Enumerable.Repeat(type.Width == 64 ? (ulong)lane : (uint)lane, type.Lanes)]);
    Val Unsigned(Val v) => v.Type with { Kind = v.Type.Width == 64 ? Kind.U64 : Kind.U32 } is var t && v.IsConstant ? cfg.Constant(t, v.Lanes!) : Emit(t, Ops.Bitcast, v);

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
