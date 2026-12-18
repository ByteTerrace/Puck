using System.Buffers.Binary;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// A reference interpreter for PIR's CPU subset (sim, pure and node code without floats): the oracle P1's x86-64
/// back end is checked against, alongside the arithmetic vectors. Memory is one byte array; a ptr is an index into it, and
/// past <see cref="Frames"/> into the functions' own buffers.
/// Values travel as one Int128 per lane: an integer's value, a fixed's raw value, a bool's 0 or 1.
/// </summary>
public sealed class Interpreter(Module module, byte[] memory) {
    readonly Dictionary<string, Function> functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
    public byte[] Memory { get; } = memory;

    /// <summary>The address the first buffer takes.</summary>
    const int Frames = 1 << 30;
    byte[] frames = [];
    int top;
    /// <summary>Where each <c>stack</c> of the function that runs has its bytes: one place, however often it runs.</summary>
    Dictionary<string, int> buffers = new(StringComparer.Ordinal);

    public Int128[][] Call(string name, params Int128[][] args) {
        var caller = (buffers, top);
        buffers = new(StringComparer.Ordinal);
        var results = Enter(functions[name], args);
        (buffers, top) = caller;
        return results;
    }

    Int128[][] Enter(Function f, Int128[][] args) {
        var env = new Dictionary<string, Int128[]>(StringComparer.Ordinal);
        for (var i = 0; i < f.Params.Count; i++) {
            env[f.Params[i].Name] = args[i];
        }
        return ((Return)Run(f.Body.Body, env, out var values)).Values.Count == 0 ? [] : values;
    }

    Instr Run(Seq<Instr> body, Dictionary<string, Int128[]> env, out Int128[][] values) {
        foreach (var i in body) {
            switch (i) {
                case Yield y: values = [.. y.Values.Select(v => env[v.Name])]; return y;
                case Next n: values = [.. n.Values.Select(v => env[v.Name]), .. (n.While is { } w ? [env[w.Name]] : Array.Empty<Int128[]>())]; return n;
                case Return r: values = [.. r.Values.Select(v => env[v.Name])]; return r;
                default: Step(i, env); break;
            }
        }
        throw new InvalidOperationException("a region ended without its terminator; verify the module first");
    }

    void Step(Instr instr, Dictionary<string, Int128[]> env) {
        Int128[] V(Value v) => env[v.Name];
        void Set(Value v, Int128[] x) => env[v.Name] = x;
        switch (instr) {
            case Const c:
                Set(c.Result, [.. c.Lanes.Select(bits => FromBits(c.Result.Type.Element, bits))]);
                break;
            case Binary b: {
                var (a, x) = (V(b.A), V(b.B));
                var n = Math.Max(a.Length, x.Length);
                var t = Types.Broadcast(b.A.Type, b.B.Type).Element;
                Set(b.Result, [.. Enumerable.Range(0, n).Select(k => Arith(t, b.Op, b.Mode, a[a.Length == 1 ? 0 : k], x[x.Length == 1 ? 0 : k]))]);
                break;
            }
            case Unary u: {
                var t = u.A.Type.Element;
                Set(u.Result, [.. V(u.A).Select(a => u.Op switch {
                    UnaryOp.Neg => t.IsFixed ? Fixed.Neg(FT(t), (long)a) : Int.Arith(IT(t), "sub", 0, a),
                    UnaryOp.Abs => t.IsFixed ? Fixed.Abs(FT(t), (long)a) : Int.Proved(IT(t), "abs", Int128.Abs(a)),
                    _ => t.Kind == Kind.Bool ? (a == 0 ? 1 : 0) : Int.Wrap(IT(t), ~a),
                })]);
                break;
            }
            case Compare c: {
                var (a, b) = (V(c.A)[0], V(c.B)[0]);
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
                Set(c.Result, [.. x.Select((v, k) => t.IsFixed ? Fixed.Clamp(FT(t), (long)v, (long)lo[k], (long)hi[k]) : Int128.Min(Int128.Max(v, lo[k]), hi[k]))]);
                break;
            }
            case Conversion c:
                Set(c.Result, [.. V(c.A).Select(a => Convert(c.Op, c.A.Type.Element, c.Result.Type.Element, a))]);
                break;
            case Prove p: {
                var v = V(p.A);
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
                var v = (Int128[])V(x.Vector).Clone();
                v[x.Lane] = V(x.Part)[0];
                Set(x.Result, v);
                break;
            }
            case Load l: {
                var at = (int)V(l.Address)[0] + l.Offset;
                var t = l.Result.Type;
                var size = Size(t.Element);
                Set(l.Result, [.. Enumerable.Range(0, t.Lanes).Select(k => Read(t.Element, at + k * size))]);
                break;
            }
            case Store s: {
                var at = (int)V(s.Address)[0] + s.Offset;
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
                var at = (int)V(a.Address)[0] + a.Offset;
                var (t, x) = (a.Result.Type, V(a.Operand)[0]);
                var was = Read(t, at);
                if (a.Op != AtomicOp.SwapIf || was == V(a.Expected!)[0]) {
                    Write(t, at, a.Op == AtomicOp.Add ? Int.Wrap(IT(t), was + x) : x);
                }
                Set(a.Result, [was]);
                break;
            }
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
                Set(o.Result, [V(o.Address)[0] + o.Bytes]);
                break;
            case Lookup l: {
                var table = module.Tables.First(t => t.Name == l.Table);
                Set(l.Result, [FromBits(table.Element, table.Values[(int)V(l.Index)[0]])]);
                break;
            }
            case Indexed x:
                Set(x.Result, [V(x.Address)[0] + V(x.Count)[0] * x.Stride]);
                break;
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
                Run(region.Body, new Dictionary<string, Int128[]>(env, StringComparer.Ordinal), out var ys);
                for (var k = 0; k < i.Results.Count; k++) {
                    Set(i.Results[k], ys[k]);
                }
                break;
            }
            case Loop l: {
                var carried = l.Inits.Select(V).ToArray();
                for (long iteration = 0; iteration < l.Bound; iteration++) {
                    var inner = new Dictionary<string, Int128[]>(env, StringComparer.Ordinal);
                    var ps = l.Body.Params;
                    var at = 0;
                    if (l.Index) {
                        inner[ps[0].Name] = [iteration];
                        at = 1;
                    }
                    for (var k = 0; k < carried.Length; k++) {
                        inner[ps[at + k].Name] = carried[k];
                    }
                    var next = (Next)Run(l.Body.Body, inner, out var vs);
                    carried = vs[..carried.Length];
                    if (next.While is not null && vs[^1][0] == 0) {
                        break;
                    }
                }
                for (var k = 0; k < l.Results.Count; k++) {
                    Set(l.Results[k], carried[k]);
                }
                break;
            }
            default:
                throw new NotSupportedException($"the reference interpreter runs CPU code without floats; {instr.GetType().Name} is outside it");
        }
    }

    static FixedType FT(PType t) => t.Kind == Kind.Fixed ? FixedType.Fixed : FixedType.Fixed32;
    static IntType IT(PType t) => Enum.Parse<IntType>(PType.Name(t.Kind), ignoreCase: true);

    static Int128 Arith(PType t, Arith op, Mode mode, Int128 a, Int128 b) {
        if (t.IsFloat) {
            throw new NotSupportedException("the reference interpreter has no floats");
        }
        if (t.IsFixed) {
            var f = FT(t);
            return op switch {
                Pir.Arith.Add => Fixed.Add(f, (long)a, (long)b),
                Pir.Arith.Sub => Fixed.Sub(f, (long)a, (long)b),
                Pir.Arith.Mul => Fixed.Mul(f, (long)a, (long)b),
                Pir.Arith.Div => Fixed.Div(f, (long)a, (long)b),
                Pir.Arith.Min => Fixed.Min(f, (long)a, (long)b),
                Pir.Arith.Max => Fixed.MaxOf(f, (long)a, (long)b),
                _ => throw new NotSupportedException($"{op} on fixed"),
            };
        }
        if (t.Kind == Kind.Bool) {
            return op switch { Pir.Arith.And => a & b, Pir.Arith.Or => a | b, _ => a ^ b };
        }
        var it = IT(t);
        var form = mode switch { Mode.Wrap => ".wrap", Mode.Sat => ".sat", _ => "" };
        return op switch {
            Pir.Arith.Add => Int.Arith(it, "add" + form, a, b),
            Pir.Arith.Sub => Int.Arith(it, "sub" + form, a, b),
            Pir.Arith.Mul => Int.Arith(it, "mul" + form, a, b),
            Pir.Arith.Div => Int.Div(it, a, b),
            Pir.Arith.Rem => Int.Rem(it, a, b),
            Pir.Arith.Min => Int128.Min(a, b),
            Pir.Arith.Max => Int128.Max(a, b),
            Pir.Arith.And => Int.Wrap(it, a & b),
            Pir.Arith.Or => Int.Wrap(it, a | b),
            Pir.Arith.Xor => Int.Wrap(it, a ^ b),
            Pir.Arith.Shl => Int.Shl(it, a, (int)b),
            _ => Int.Shr(it, a, (int)b),
        };
    }

    static Int128 Convert(ConvertOp op, PType from, PType to, Int128 a) => (op, from.Kind, to.Kind) switch {
        (ConvertOp.Convert, Kind.Snorm16, _) when to.IsFixed => Fixed.FromSnorm16((int)a),
        (ConvertOp.Convert, Kind.Fixed32, Kind.Fixed) => Fixed.ToFixed((long)a),
        (ConvertOp.Convert, _, _) when from.IsInt && to.IsFixed => Fixed.FromInt(FT(to), a),
        (ConvertOp.Convert, _, _) when from.IsInt && to.IsInt => a,
        (ConvertOp.Convert, Kind.Ptr, _) or (ConvertOp.Convert, _, Kind.Ptr) => a,
        (ConvertOp.Round, _, _) => Int.Proved(IT(to), "round", Fixed.RoundToInt(FT(from), (long)a)),
        (ConvertOp.Floor, _, _) => Int.Proved(IT(to), "floor", Fixed.FloorToInt(FT(from), (long)a)),
        (ConvertOp.Narrow, Kind.Fixed, Kind.Fixed32) => Fixed.ToFixed32((long)a),
        (ConvertOp.Narrow, _, _) => Int.Sat(IT(to), a),
        (ConvertOp.Wrap, _, _) => Int.Wrap(IT(to), a),
        _ => throw new NotSupportedException($"{op} {from} → {to} is outside the reference interpreter"),
    };

    static Int128 FromBits(PType t, ulong bits) => t.Kind switch {
        Kind.I8 => (sbyte)bits, Kind.I16 or Kind.Snorm16 => (short)bits, Kind.I32 or Kind.Fixed32 => (int)bits,
        Kind.I64 or Kind.Fixed => (long)bits, Kind.U8 => (byte)bits, Kind.U16 => (ushort)bits, Kind.U32 => (uint)bits,
        Kind.U64 or Kind.Ptr => bits, Kind.Bool => bits & 1,
        _ => throw new NotSupportedException("the reference interpreter has no floats"),
    };

    static int Size(PType t) => t.Kind switch {
        Kind.Bool or Kind.I8 or Kind.U8 => 1, Kind.I16 or Kind.U16 or Kind.Snorm16 or Kind.F16 => 2,
        Kind.I32 or Kind.U32 or Kind.Fixed32 or Kind.F32 => 4, _ => 8,
    };

    Span<byte> Bytes(int at) => at < Frames ? Memory.AsSpan(at) : frames.AsSpan(at - Frames, top - (at - Frames));

    Int128 Read(PType t, int at) {
        var b = Bytes(at);
        return t.Kind switch {
            Kind.Bool or Kind.U8 => b[0], Kind.I8 => (sbyte)b[0],
            Kind.I16 or Kind.Snorm16 => BinaryPrimitives.ReadInt16LittleEndian(b), Kind.U16 => BinaryPrimitives.ReadUInt16LittleEndian(b),
            Kind.I32 or Kind.Fixed32 => BinaryPrimitives.ReadInt32LittleEndian(b), Kind.U32 => BinaryPrimitives.ReadUInt32LittleEndian(b),
            Kind.I64 or Kind.Fixed => BinaryPrimitives.ReadInt64LittleEndian(b), Kind.U64 or Kind.Ptr => BinaryPrimitives.ReadUInt64LittleEndian(b),
            _ => throw new NotSupportedException("the reference interpreter has no floats"),
        };
    }

    void Write(PType t, int at, Int128 v) {
        var b = Bytes(at);
        switch (Size(t)) {
            case 1: b[0] = (byte)(v & 0xFF); break;
            case 2: BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)(v & 0xFFFF)); break;
            case 4: BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)(v & 0xFFFFFFFF)); break;
            default: BinaryPrimitives.WriteUInt64LittleEndian(b, (ulong)(v & ulong.MaxValue)); break;
        }
    }
}
