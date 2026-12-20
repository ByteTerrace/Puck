using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// A reference interpreter for PIR's CPU subset (sim, pure and node code): the oracle P1's x86-64
/// back end is checked against, alongside the arithmetic vectors. Memory is one byte array; a ptr is an index into it, and
/// past <see cref="Frames"/> into the functions' own buffers, past <see cref="Statics"/> into the module's tables and cells, and from
/// <see cref="Entries"/> one of its functions. Values travel as one exact integer per lane: an integer's value, a fixed's raw value, a
/// bool's 0 or 1, a float32's bits. A float32 operation is IEEE 754's, to the nearest, as .NET's is; min and max give the second operand where
/// the two do not order, as minss and maxss do.
/// </summary>
public sealed class Interpreter(Module module, byte[] memory) {
    readonly Dictionary<string, Function> functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
    public byte[] Memory { get; } = memory;
    /// <summary>The first address backed by Memory. A caller may leave null unmapped.</summary>
    public int MemoryBase { get; init; }
    /// <summary>Told of each fact that a run puts to a value, with the value: how a law learns which were tried, and how near their ends.</summary>
    public Action<Prove, BigInteger[]>? Tried { get; init; }

    /// <summary>How many instructions a run may still take.</summary>
    public long Steps { get; set; } = long.MaxValue;

    /// <summary>The address the first buffer takes.</summary>
    const int Frames = 1 << 30;
    /// <summary>The address of the first table or cell.</summary>
    const int Statics = 3 << 29;
    /// <summary>The address of the module's first function; each is one past the last.</summary>
    const int Entries = 7 << 28;
    readonly Dictionary<string, int> held = new(StringComparer.Ordinal);
    byte[] statics = [];
    readonly Dictionary<string, int> symbols = new(StringComparer.Ordinal);
    byte[] frames = [];
    int top;
    /// <summary>Where each <c>stack</c> of the function that runs has its bytes: one place, however often it runs.</summary>
    Dictionary<string, int> buffers = new(StringComparer.Ordinal);

    public BigInteger[][] Call(string name, params BigInteger[][] args) {
        var caller = (buffers, top);
        buffers = new(StringComparer.Ordinal);
        // One of a declared interface has no code until a plan chooses the module behind it.
        var results = Enter(functions.GetValueOrDefault(name) ?? throw new InvalidOperationException($"it calls '{string.Join('.', name.Split('.').TakeLast(2))}', and no plan says here which module that is"), args);
        (buffers, top) = caller;
        return results;
    }

    /// <summary>
    /// What one instruction gives from known operands, by this interpreter's own arithmetic: how the compiler folds constants.
    /// The instruction reads no memory, calls nothing and holds no region.
    /// </summary>
    public static BigInteger[][] Evaluate(Instr i, Func<Value, BigInteger[]> operand) {
        var env = new Dictionary<string, BigInteger[]>(StringComparer.Ordinal);
        foreach (var u in i.Uses) {
            env[u.Name] = operand(u);
        }
        new Interpreter(new Module("", Seq<PushBlock>.Empty, Seq<Function>.Empty), []).Step(i, env);
        return [.. i.Defines.Select(d => env[d.Name])];
    }

    BigInteger[][] Enter(Function f, BigInteger[][] args) {
        // As many values as the function had when it last ran, so that the table does not grow anew each time.
        var env = new Dictionary<string, BigInteger[]>(held.GetValueOrDefault(f.Name), StringComparer.Ordinal);
        for (var i = 0; i < f.Params.Count; i++) {
            env[f.Params[i].Name] = args[i];
        }
        var left = (Return)Run(f.Body.Body, env, out var values);
        held[f.Name] = env.Count;
        return left.Values.Count == 0 ? [] : values;
    }

    /// <summary>Runs a region. A value is defined once in its function (PIR02), so all of a function's regions share one table of them.</summary>
    Instr Run(Seq<Instr> body, Dictionary<string, BigInteger[]> env, out BigInteger[][] values) {
        foreach (var i in body) {
            // Count terminators as well, so even a loop containing only next consumes its budget.
            if (--Steps < 0) {
                throw new InvalidOperationException("it takes more steps than it was given");
            }
            switch (i) {
                case Yield y: values = [.. y.Values.Select(v => env[v.Name])]; return y;
                case Next n: values = [.. n.Values.Select(v => env[v.Name]), .. (n.While is { } w ? [env[w.Name]] : Array.Empty<BigInteger[]>())]; return n;
                case Return r: values = [.. r.Values.Select(v => env[v.Name])]; return r;
                default:
                    if (Single(i, env) is { } one) {
                        env[one.To.Name] = one.Lane;
                    } else {
                        Step(i, env);
                    }
                    break;
            }
        }
        throw new InvalidOperationException("a region ended without its terminator; verify the module first");
    }

    /// <summary>What the most common instructions give, when they have one lane: the same as <see cref="Step"/>, without what it takes to go over several.</summary>
    (Value To, BigInteger[] Lane)? Single(Instr instr, Dictionary<string, BigInteger[]> env) {
        switch (instr) {
            case Const c:
                if (!constants.TryGetValue(c, out var known)) {
                    constants.Add(c, known = [.. c.Lanes.Select(bits => FromBits(c.Result.Type.Element, bits))]);
                }
                return (c.Result, known);
            case Binary { Result.Type: { Lanes: 1 } t } b when !Types.Mixed(b.A.Type, b.B.Type):
                return (b.Result, [Arith(t, b.Op, b.Mode, env[b.A.Name][0], env[b.B.Name][0])]);
            case Compare { A.Type.IsFloat: false } c: {
                var order = env[c.A.Name][0].CompareTo(env[c.B.Name][0]);
                return (c.Result, [c.Op switch { Cmp.Eq => order == 0, Cmp.Ne => order != 0, Cmp.Lt => order < 0, Cmp.Le => order <= 0, Cmp.Gt => order > 0, _ => order >= 0 } ? 1 : 0]);
            }
            case Conversion { Result.Type.Lanes: 1 } c:
                return (c.Result, [Convert(c.Op, c.A.Type.Element, c.Result.Type.Element, env[c.A.Name][0])]);
            case MultiplyWide { Carryless: false } m:
                return (m.Result, [env[m.A.Name][0] * env[m.B.Name][0]]);
            case Select s:
                return (s.Result, env[(env[s.Cond.Name][0].IsZero ? s.B : s.A).Name]);
            case Extract e:
                return (e.Result, [env[e.Vector.Name][e.Lane]]);
            default:
                return null;
        }
    }

    readonly Dictionary<Const, BigInteger[]> constants = new(ReferenceEqualityComparer.Instance);

    void Step(Instr instr, Dictionary<string, BigInteger[]> env) {
        BigInteger[] V(Value v) => env[v.Name];
        void Set(Value v, BigInteger[] x) => env[v.Name] = x;
        // An address is 64 bits and wraps as the processor's do (spec/pir.md §3.2).
        int At(Value address, int offset) => (int)((V(address)[0] + offset) & ulong.MaxValue);
        switch (instr) {
            case Const c:
                Set(c.Result, [.. c.Lanes.Select(bits => FromBits(c.Result.Type.Element, bits))]);
                break;
            case Binary b: {
                var (a, x) = (V(b.A), V(b.B));
                var n = Math.Max(a.Length, x.Length);
                var t = b.Result.Type.Element;
                Set(b.Result, [.. Enumerable.Range(0, n).Select(k => Types.Mixed(b.A.Type, b.B.Type) ? Fixed.Mixed((long)a[a.Length == 1 ? 0 : k], (long)x[x.Length == 1 ? 0 : k]) : Arith(t, b.Op, b.Mode, a[a.Length == 1 ? 0 : k], x[x.Length == 1 ? 0 : k]))]);
                break;
            }
            case MultiplyWide m:
                Set(m.Result, [m.Carryless ? Int.Carryless(V(m.A)[0], V(m.B)[0]) : V(m.A)[0] * V(m.B)[0]]);
                break;
            case Checksum c:
                Set(c.Result, [Int.Crc32(V(c.State)[0], V(c.Word)[0])]);
                break;
            case Carry c: {
                var exact = c.Borrow ? V(c.A)[0] - V(c.B)[0] - V(c.In)[0] : V(c.A)[0] + V(c.B)[0] + V(c.In)[0];
                Set(c.Result, [Int.Wrap(Kind.U64, exact)]);
                Set(c.Out, [exact < 0 || exact > ulong.MaxValue ? 1 : 0]);
                break;
            }
            case Unary { Op: UnaryOp.Direction } u: {
                var lanes = V(u.A);
                var n = lanes.Aggregate(BigInteger.Zero, (sum, x) => sum + x * x);
                BigInteger Component(BigInteger x) {
                    if (x.IsZero) return 0;
                    var square = x * x << 124;
                    BigInteger q = Int.Isqrt((UInt128)(square / n));
                    var odd = 2 * q + 1;
                    return x.Sign * (4 * square > odd * odd * n ? q + 1 : q);
                }
                Set(u.Result, [.. lanes.Select(Component)]);
                break;
            }
            case Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } u: {
                var n = V(u.A)[0];
                BigInteger q = Int.Isqrt((UInt128)n);
                Set(u.Result, [BigInteger.Min(long.MaxValue, n > q * (q + 1) ? q + 1 : q)]);
                break;
            }
            case Unary u: {
                var t = u.A.Type.Element;
                Set(u.Result, [.. V(u.A).Select(a => u.Op switch {
                    UnaryOp.Sqrt when t.IsFloat => Bits(MathF.Sqrt(Real(a))),
                    UnaryOp.Sqrt => Fixed.Sqrt(FT(t), (long)a),
                    UnaryOp.Isqrt => Int.Isqrt((ulong)a),
                    UnaryOp.Neg when t.IsFloat => a ^ 0x80000000,
                    UnaryOp.Abs when t.IsFloat => a & 0x7FFFFFFF,
                    UnaryOp.Neg => t.IsFixed ? Fixed.Neg(FT(t), (long)a) : Int.Arith(IT(t), "sub", 0, a),
                    UnaryOp.Abs => t.IsFixed ? Fixed.Abs(FT(t), (long)a) : Int.Proved(IT(t), "abs", BigInteger.Abs(a)),
                    UnaryOp.Bswap => Int.SwapBytes(IT(t), a),
                    UnaryOp.Popcount => Int.Ones(IT(t), a),
                    UnaryOp.Lzcnt => Int.LeadingZeros(IT(t), a),
                    UnaryOp.Tzcnt => Int.TrailingZeros(IT(t), a),
                    _ => t.Kind == Kind.Bool ? (a == 0 ? 1 : 0) : Int.Wrap(IT(t), ~a),
                })]);
                break;
            }
            case Compare c: {
                var (a, b) = (V(c.A)[0], V(c.B)[0]);
                if (c.A.Type.IsFloat) {
                    var (x, y) = (Real(a), Real(b));
                    Set(c.Result, [c.Op switch { Cmp.Eq => x == y, Cmp.Ne => x != y, Cmp.Lt => x < y, Cmp.Le => x <= y, Cmp.Gt => x > y, _ => x >= y } ? 1 : 0]);
                    break;
                }
                Set(c.Result, [c.Op switch {
                    Cmp.Eq => a == b, Cmp.Ne => a != b, Cmp.Lt => a < b, Cmp.Le => a <= b, Cmp.Gt => a > b, _ => a >= b,
                } ? 1 : 0]);
                break;
            }
            case Select s:
                Set(s.Result, V(s.Cond)[0] != 0 ? V(s.A) : V(s.B));
                break;
            case Clamp c: {
                var t = c.X.Type.Element;
                var (x, lo, hi) = (V(c.X), V(c.Lo), V(c.Hi));
                Set(c.Result, [.. x.Select((v, k) => t.IsFloat ? Arith(t, Pir.Arith.Min, Mode.Proved, Arith(t, Pir.Arith.Max, Mode.Proved, v, lo[k]), hi[k]) : t.IsFixed ? Fixed.Clamp(FT(t), (long)v, (long)lo[k], (long)hi[k]) : BigInteger.Min(BigInteger.Max(v, lo[k]), hi[k]))]);
                break;
            }
            case Conversion c:
                Set(c.Result, [.. V(c.A).Select(a => Convert(c.Op, c.A.Type.Element, c.Result.Type.Element, a))]);
                break;
            case Prove p: {
                var v = V(p.A);
                Tried?.Invoke(p, v);
                if (v.Any(x => x < p.Low || x > p.High || (p.NotZero && x == 0))) {
                    throw new Refusal("PIR13", $"{p.Result} is proved from {p.Low} to {p.High}{(p.NotZero ? " and not zero" : "")} and holds {string.Join(", ", v)}; the front end's proof is wrong");
                }
                Set(p.Result, v);
                break;
            }
            case Construct c:
                Set(c.Result, [.. c.Parts.Select(p => V(p)[0])]);
                break;
            case Extract e:
                Set(e.Result, [V(e.Vector)[e.Lane]]);
                break;
            case Insert x: {
                var v = (BigInteger[])V(x.Vector).Clone();
                v[x.Lane] = V(x.Part)[0];
                Set(x.Result, v);
                break;
            }
            case Load l: {
                var at = At(l.Address, l.Offset);
                var t = l.Result.Type;
                var size = Size(t.Element);
                Set(l.Result, [.. Enumerable.Range(0, t.Lanes).Select(k => Read(t.Element, at + k * size))]);
                break;
            }
            case Store s: {
                var at = At(s.Address, s.Offset);
                var t = s.Stored.Type;
                var size = Size(t.Element);
                var v = V(s.Stored);
                for (var k = 0; k < t.Lanes; k++) {
                    Write(t.Element, at + k * size, v[k]);
                }
                break;
            }
            case Atomic a: {
                // One thread runs here, so each step is whole by itself.
                var at = At(a.Address, a.Offset);
                var (t, x) = (a.Result.Type, V(a.Operand)[0]);
                var was = Read(t, at);
                if (a.Op != AtomicOp.SwapIf || was == V(a.Expected!)[0]) {
                    Write(t, at, a.Op == AtomicOp.Add ? Int.Wrap(IT(t), was + x) : x);
                }
                Set(a.Result, [was]);
                break;
            }
            case AddressOf a:
                Set(a.Result, [functions.ContainsKey(a.Symbol) ? Entries + module.Functions.TakeWhile(f => f.Name != a.Symbol).Count() : Statics + Placed(a.Symbol)]);
                break;
            case Sha256Step h: {
                var w = h.Words.Select(x => V(x).Select(lane => (uint)lane).ToArray()).ToArray();
                Set(h.Result, [.. (h.Op switch { Sha256Op.Rnds2 => Sha256Words.Rounds(w[0], w[1], w[2]), Sha256Op.Msg1 => Sha256Words.Message1(w[0], w[1]), _ => Sha256Words.Message2(w[0], w[1]) }).Select(x => (BigInteger)x)]);
                break;
            }
            case CpuId c:
                // This machine claims nothing past the ISA's floor, so code that asks takes its portable path.
                Set(c.Result, [0, 0, 0, 0]);
                break;
            case Xcr0 c:
                Set(c.Result, [0]);
                break;
            case Stack s: {
                if (!buffers.TryGetValue(s.Result.Name, out var at)) {
                    buffers.Add(s.Result.Name, at = top);
                    top += (s.Bytes + 15) / 16 * 16;
                    Array.Resize(ref frames, Math.Max(frames.Length, top));
                }
                Array.Clear(frames, at, s.Bytes);
                Set(s.Result, [Frames + at]);
                break;
            }
            case Offset o:
                Set(o.Result, [(V(o.Address)[0] + o.Bytes) & ulong.MaxValue]);
                break;
            case Lookup l: {
                var table = module.Tables.First(t => t.Name == l.Table);
                Set(l.Result, [FromBits(table.Element, table.Values[(int)V(l.Index)[0]])]);
                break;
            }
            case Indexed x:
                Set(x.Result, [(V(x.Address)[0] + V(x.Count)[0] * x.Stride) & ulong.MaxValue]);
                break;
            case CallPointer { Convention: Convention.Puck } c: {
                var results = Call(module.Functions[(int)V(c.Target)[0] - Entries].Name, [.. c.Args.Select(V)]);
                for (var k = 0; k < c.Results.Count; k++) {
                    Set(c.Results[k], results[k]);
                }
                break;
            }
            case Puck.Pir.Call c: {
                var results = Call(c.Callee, [.. c.Args.Select(V)]);
                for (var k = 0; k < c.Results.Count; k++) {
                    Set(c.Results[k], results[k]);
                }
                break;
            }
            case If i: {
                var region = V(i.Cond)[0] != 0 ? i.Then : i.Else;
                if (region is null) {
                    break;
                }
                Run(region.Body, env, out var ys);
                for (var k = 0; k < i.Results.Count; k++) {
                    Set(i.Results[k], ys[k]);
                }
                break;
            }
            case Fault x: {
                var (at, text) = (At(x.At, 0), new StringBuilder());
                for (; Read(PType.Of(Kind.U8), at) is { IsZero: false } c; at++) {
                    text.Append((char)(byte)c);
                }
                throw new Refusal("fault", text.ToString());
            }
            case Loop l: {
                var carried = l.Inits.Select(V).ToArray();
                for (long iteration = 0; l.Bound == 0 || iteration < l.Bound; iteration++) {
                    var ps = l.Body.Params;
                    var at = 0;
                    if (l.Index) {
                        env[ps[0].Name] = [iteration];
                        at = 1;
                    }
                    for (var k = 0; k < carried.Length; k++) {
                        env[ps[at + k].Name] = carried[k];
                    }
                    var next = (Next)Run(l.Body.Body, env, out var vs);
                    carried = vs[..carried.Length];
                    if (next.While is not null && vs[^1][0] == 0) {
                        break;
                    }
                    if (l.Ends && iteration + 1 == l.Bound) {
                        throw new Refusal("PIR07", $"loop continues after {l.Bound} turns despite 'ends'");
                    }
                }
                for (var k = 0; k < l.Results.Count; k++) {
                    Set(l.Results[k], carried[k]);
                }
                break;
            }
            default:
                throw new NotSupportedException($"the reference interpreter runs CPU code; {instr.GetType().Name} is outside it");
        }
    }

    static Kind FT(PType t) => t.Kind;
    static Kind IT(PType t) => t.Kind;

    static float Real(BigInteger bits) => BitConverter.UInt32BitsToSingle((uint)bits);
    static BigInteger Bits(float x) => BitConverter.SingleToUInt32Bits(x);

    /// <summary>The float32 nearest a whole number, the even one of two as near.</summary>
    static float Nearest(BigInteger n) {
        var m = BigInteger.Abs(n);
        var shift = (int)Math.Max(0, (long)m.GetBitLength() - 24);
        var (q, r, half) = (m >> shift, m & ((BigInteger.One << shift) - 1), shift == 0 ? BigInteger.One : BigInteger.One << (shift - 1));
        q += r > half || (r == half && !q.IsEven) ? 1 : 0;
        return n.Sign * (float)(int)q * MathF.ScaleB(1, shift);
    }

    static BigInteger Arith(PType t, Arith op, Mode mode, BigInteger a, BigInteger b) {
        if (t.IsFloat) {
            var (x, y) = (Real(a), Real(b));
            return Bits(op switch { Pir.Arith.Add => x + y, Pir.Arith.Sub => x - y, Pir.Arith.Mul => x * y, Pir.Arith.Div => x / y, Pir.Arith.Min => x < y ? x : y, Pir.Arith.Max => x > y ? x : y, _ => throw new NotSupportedException($"{op} on float32") });
        }
        if (t.IsFixed) {
            if (mode == Mode.Wrap) return Int.Wrap(Kind.I64, op == Pir.Arith.Add ? a + b : a - b);
            var f = FT(t);
            return op switch {
                Pir.Arith.Add => Fixed.Add(f, (long)a, (long)b),
                Pir.Arith.Sub => Fixed.Sub(f, (long)a, (long)b),
                Pir.Arith.Mul => Fixed.Mul(f, (long)a, (long)b),
                Pir.Arith.Div => Fixed.Div(f, (long)a, (long)b),
                Pir.Arith.Min => Fixed.Min(f, (long)a, (long)b),
                Pir.Arith.Max => Fixed.MaxOf(f, (long)a, (long)b),
                _ => throw new NotSupportedException($"{op} on fixed64"),
            };
        }
        if (t.Kind == Kind.Bool) {
            return op switch { Pir.Arith.And => a & b, Pir.Arith.Or => a | b, _ => a ^ b };
        }
        var it = IT(t);
        BigInteger Formed(string what, BigInteger exact) => mode switch { Mode.Wrap => Int.Wrap(it, exact), Mode.Sat => Int.Sat(it, exact), _ => Int.Proved(it, what, exact) };
        return op switch {
            Pir.Arith.Add => Formed("add", a + b),
            Pir.Arith.Sub => Formed("sub", a - b),
            Pir.Arith.Mul => Formed("mul", a * b),
            Pir.Arith.Div => Int.Div(it, a, b),
            Pir.Arith.Rem => Int.Rem(it, a, b),
            Pir.Arith.Min => BigInteger.Min(a, b),
            Pir.Arith.Max => BigInteger.Max(a, b),
            Pir.Arith.And => Int.Wrap(it, a & b),
            Pir.Arith.Or => Int.Wrap(it, a | b),
            Pir.Arith.Xor => Int.Wrap(it, a ^ b),
            Pir.Arith.Shl => Int.Shl(it, a, (int)b),
            Pir.Arith.Rotl or Pir.Arith.Rotr => Int.Rotate(it, a, b, op == Pir.Arith.Rotr),
            _ => Int.Shr(it, a, (int)b),
        };
    }

    static BigInteger Convert(ConvertOp op, PType from, PType to, BigInteger a) => (op, from.Kind, to.Kind) switch {
        (ConvertOp.Convert, Kind.Snorm16, Kind.Float32) => Bits(MathF.Max((int)a / 32767f, -1f)),
        (ConvertOp.Convert, _, Kind.Float32) when from.IsInt => Bits(Nearest(a)),
        (ConvertOp.Convert, _, Kind.Float32) when from.IsFixed => Bits(Nearest(a) / Fixed.Scale(from.Kind)),
        (ConvertOp.Convert, Kind.Snorm16, _) when to.IsFixed => Fixed.FromSnorm16((int)a),
        (ConvertOp.Convert, _, _) when from.IsFixed && to.IsFixed => Fixed.Rescale(from.Kind, to.Kind, (long)a),
        (ConvertOp.Convert, _, _) when from.IsInt && to.IsFixed => Fixed.FromInt(FT(to), a),
        (ConvertOp.Convert, _, _) when from.IsInt && to.IsInt => a,
        (ConvertOp.Convert, Kind.Ptr, _) or (ConvertOp.Convert, _, Kind.Ptr) => a,
        (ConvertOp.Round, _, _) => Int.Proved(IT(to), "round", Fixed.RoundToInt(FT(from), (long)a)),
        (ConvertOp.Raw, _, _) => to.Kind == Kind.Fixed64 ? BigInteger.Max(-long.MaxValue, a) : a,
        (ConvertOp.Floor, _, _) => Int.Proved(IT(to), "floor", Fixed.FloorToInt(FT(from), (long)a)),
        (ConvertOp.Narrow, Kind.Fixed64, Kind.Fixed32) => Fixed.ToFixed32((long)a),
        (ConvertOp.Narrow, _, _) => Int.Sat(IT(to), a),
        (ConvertOp.Wrap, _, _) => Int.Wrap(IT(to), a),
        _ => throw new NotSupportedException($"{op} {from} → {to} is outside the reference interpreter"),
    };

    static BigInteger FromBits(PType t, UInt128 bits) => t.Kind == Kind.Float16 ? throw new NotSupportedException("the reference interpreter has no float16") : Literals.Value(t, bits);

    static int Size(PType t) => t.Width / 8;

    Span<byte> Bytes(int at) => at < Frames ? Memory.AsSpan(at - MemoryBase) : at < Statics ? frames.AsSpan(at - Frames, top - (at - Frames)) : statics.AsSpan(at - Statics);

    /// <summary>Where a table's bytes or a cell's 64 zeros lie among the statics, placed when first asked for.</summary>
    int Placed(string symbol) {
        if (symbols.TryGetValue(symbol, out var at)) {
            return at;
        }
        var table = module.Tables.FirstOrDefault(t => t.Name == symbol);
        if (table is null && !module.Cells.Contains(symbol)) {
            throw new NotSupportedException($"the reference interpreter gives addresses to tables and cells; @{symbol} is neither");
        }
        symbols.Add(symbol, at = (statics.Length + 63) / 64 * 64);
        var size = table is null ? 64 : table.Values.Count * Size(table.Element);
        Array.Resize(ref statics, at + size);
        for (var i = 0; i < table?.Values.Count; i++) {
            Write(table.Element, Statics + at + (i * Size(table.Element)), Literals.Value(table.Element, table.Values[i]));
        }
        return at;
    }

    BigInteger Read(PType t, int at) {
        UInt128 bits = 0;
        for (var k = Size(t) - 1; k >= 0; k--) {
            bits = bits << 8 | Bytes(at)[k];
        }
        return FromBits(t, bits);
    }

    void Write(PType t, int at, BigInteger v) {
        var bits = Literals.Bits(t, v);
        var to = Bytes(at)[..Size(t)];
        for (var k = 0; k < to.Length; k++) {
            to[k] = (byte)(bits >> (8 * k));
        }
    }
}
