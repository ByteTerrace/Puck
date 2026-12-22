using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Lowers 128-bit integer operations to pairs of 64-bit registers (low word first).
/// </summary>
/// <remarks>
/// Lowers constant shifts to word operations. Pairs handle variable shifts, comparisons and carry chains.
/// Wide saturating products, conversion to <c>float32</c> and division by wide variable divisors can call <see cref="Routines"/>.
/// </remarks>
sealed class WideSelector(MachineFunction made) {
    static readonly Operand Zero = Operand.Const(0);

    Operand New(Kind k = Kind.U64) => Operand.Reg(made.New(k));

    /// <summary>Emits one 64-bit operation, folding trivial identities and constant shifts.</summary>
    public Operand Word(Arith op, Kind kind, Operand x, Operand y) {
        if (x == Zero && op is Arith.Or or Arith.Xor) return y;
        if (y is { IsConstant: true, Constant: 0 } && op is Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr || y is { IsConstant: true, Constant: ulong.MaxValue } && op == Arith.And) {
            return x;
        }
        if (y is { IsConstant: true, Constant: 0 } && op == Arith.And) {
            return Zero;
        }
        if (x.IsConstant && y.IsConstant && op is Arith.Shl or Arith.Shr) {
            var n = (int)y.Constant;
            return Operand.Const(op == Arith.Shl ? x.Constant << n : kind == Kind.I64 ? (ulong)((long)x.Constant >> n) : x.Constant >> n);
        }
        var d = New(kind);
        made.Operations.Add(new Operation(Code.Arith, [d.Register], [x, y]) { Arith = op, Mode = Mode.Proved, Kind = kind });
        return d;
    }

    Operand Not(Operand x) {
        var d = New();
        made.Operations.Add(new Operation(Code.Unary, [d.Register], [x]) { UnaryOp = UnaryOp.Not, Kind = Kind.U64 });
        return d;
    }

    /// <summary>Returns an all-zeros or all-ones mask matching the sign bit of <paramref name="high"/>.</summary>
    Operand Sign(Operand high) => Word(Arith.Shr, Kind.I64, high, Operand.Const(63));

    /// <summary>Pairs whose high word is pure sign extension of the low word.</summary>
    readonly HashSet<(Operand Low, Operand High)> signs = [];

    public Operand[] Extended(Operand word) => Alike(word, Sign(word));

    Operand[] Alike(Operand word, Operand sign) {
        signs.Add((word, sign));
        return [word, sign];
    }

    /// <summary>The magnitude of each pair that was made from one and a sign.</summary>
    readonly Dictionary<(Operand Low, Operand High), Operand[]> magnitudes = [];

    /// <summary>Keeps that <paramref name="x"/> is <paramref name="magnitude"/> or its negative.</summary>
    public Operand[] Turned(Operand[] x, Operand[] magnitude) {
        magnitudes[(x[0], x[1])] = magnitude;
        return x;
    }

    /// <summary>Tests whether the pair is a signed word with its sign: one that was extended, or a constant.</summary>
    bool Signed(Operand[] x) => signs.Contains((x[0], x[1])) || x[0].IsConstant && x[1].IsConstant && x[1].Constant == (ulong)((long)x[0].Constant >> 63);

    Operand[] Both(Arith op, Mode mode, Kind kind, params Operand[] uses) {
        var (low, high) = (New(), New());
        made.Operations.Add(new Operation(Code.Arith, [low.Register, high.Register], uses) { Arith = op, Mode = mode, Kind = kind });
        return [low, high];
    }

    Operand[] Call(string routine, Operand[] args, params Place[] results) {
        made.MakesCalls = true;
        var d = results.Select(p => New(p.Kind == PlaceKind.Xmm ? Kind.Float32 : Kind.U64)).ToArray();
        var shape = new CallShape(Routines.Symbol(routine), false, null, Places.Arguments(Convention.Puck, [.. args.Select(_ => Kind.U64)]), results);
        made.Operations.Add(new Operation(Code.Call, [.. d.Select(o => o.Register)], args) { Call = shape });
        return d;
    }

    /// <summary>Calls the unsigned 128-bit division helper, returning quotient words followed by remainder words.</summary>
    public Operand[] Divide(Operand[] args) => Call(Routines.Divide, args, In(Gpr.Rax), In(Gpr.Rdx), In(Gpr.R8), In(Gpr.R9));

    static Place In(Gpr r) => new(PlaceKind.Gpr, (int)r);

    public Operand[] Arithmetic(Arith op, Mode mode, Kind kind, Operand[] x, Operand[] y) {
        var signed = Selector.Signed(kind);
        var words = x[1] == Zero && y[1] == Zero;
        switch (op) {
            case Arith.And or Arith.Or or Arith.Xor:
                return [Word(op, Kind.U64, x[0], y[0]), Word(op, Kind.U64, x[1], y[1])];
            case Arith.Mul when words && !(signed && mode == Mode.Sat): {
                var (low, high) = (New(), New());
                made.Operations.Add(new Operation(Code.MultiplyWide, [low.Register, high.Register], [x[0], y[0]]) { Kind = Kind.U64 });
                return [low, high];
            }
            // Two signed words have the product of one signed multiplication, which always fits.
            case Arith.Mul when Signed(x) && Signed(y) && !(mode == Mode.Sat && !signed): {
                var (low, high) = (New(), New());
                made.Operations.Add(new Operation(Code.MultiplyWide, [low.Register, high.Register], [x[0], y[0]]) { Kind = Kind.I64 });
                return [low, high];
            }
            case Arith.Max when signed && y[0] == Zero && y[1] == Zero:
                // For signed max(x, 0), the high word’s sign selects zero or both words of x.
                return [.. x.Select(word => {
                    var d = New();
                    made.Operations.Add(new Operation(Code.Select, [d.Register], [x[1], Zero, Zero, word]) { Cmp = Cmp.Lt, From = Kind.I64, Kind = Kind.U64 });
                    return d;
                })];
            case Arith.Mul when mode == Mode.Sat:
                return Call(signed ? "mul_sat_i128" : "mul_sat_u128", [.. x, .. y], In(Gpr.Rax), In(Gpr.Rdx));
            case Arith.Mul when x[1] == Zero || y[1] == Zero: {
                // One factor has a single word: x * y = x0 * y0 + (x1 * y0 << 64).
                if (x[1] == Zero) (x, y) = (y, x);
                var (low, high) = (New(), New());
                made.Operations.Add(new Operation(Code.MultiplyWide, [low.Register, high.Register], [x[0], y[0]]) { Kind = Kind.U64 });
                return [low, Word(Arith.Add, Kind.U64, high, Word(Arith.Mul, Kind.U64, x[1], y[0]))];
            }
            case Arith.Shl or Arith.Shr when y[0].IsConstant:
                return Shifted(op, kind, x, (int)y[0].Constant);
            case Arith.Shl or Arith.Shr:
                return Both(op, Mode.Proved, kind, x[0], x[1], y[0]);
            case Arith.Add or Arith.Sub or Arith.Mul or Arith.Min or Arith.Max:
                return Both(op, mode, kind, x[0], x[1], y[0], y[1]);
            case Arith.Div or Arith.Rem or Arith.Rotl or Arith.Rotr:
            default:
                throw new UnreachableException($"`{op}` has no two-word form");
        }
    }

    /// <summary>Lowers constant 128-bit shifts. At 64 or more only one source word contributes, with sign fill for signed right shifts.</summary>
    Operand[] Shifted(Arith op, Kind kind, Operand[] x, int n) {
        if (n == 0) {
            return x;
        }
        if (n < 64) {
            // Combine crossing bits with shifts and OR. On Zen 2 shld/shrd block the shift unit for 3 cycles.
            var (signed, sign) = (Selector.Signed(kind), signs.Contains((x[0], x[1])));
            Operand By(Arith way, Operand word, int by, bool keeps = false) => Word(way, keeps ? Kind.I64 : Kind.U64, word, Operand.Const((ulong)by));
            if (op == Arith.Shl) {
                var crossed = By(Arith.Shr, x[0], 64 - n, sign);
                return [By(Arith.Shl, x[0], n), sign ? crossed : Word(Arith.Or, Kind.U64, By(Arith.Shl, x[1], n), crossed)];
            }
            return sign && signed ? Alike(By(Arith.Shr, x[0], n, true), x[1])
                : [Word(Arith.Or, Kind.U64, By(Arith.Shr, x[0], n), By(Arith.Shl, x[1], 64 - n)), By(Arith.Shr, x[1], n, signed)];
        }
        if (op == Arith.Shl) {
            return [Zero, Word(Arith.Shl, Kind.U64, x[0], Operand.Const((ulong)(n - 64)))];
        }
        var negative = Selector.Signed(kind);
        var word = Word(Arith.Shr, negative ? Kind.I64 : Kind.U64, x[1], Operand.Const((ulong)(n - 64)));
        return negative ? Alike(word, Sign(x[1])) : [word, Zero];
    }

    public Operand[] Unary(UnaryOp op, Operand[] x) {
        if (op == UnaryOp.Not) {
            return [Not(x[0]), Not(x[1])];
        }
        if (op == UnaryOp.Neg) {
            return Both(Arith.Sub, Mode.Wrap, Kind.I128, Zero, Zero, x[0], x[1]);
        }
        // Two’s-complement magnitude modulo 2^128, with sign mask s = x >> 127 and |x| = (x ^ s) - s.
        if (magnitudes.TryGetValue((x[0], x[1]), out var known)) {
            return known;
        }
        if (signs.Contains((x[0], x[1]))) {
            // The magnitude of one signed word is one word without a sign.
            return [Word(Arith.Sub, Kind.U64, Word(Arith.Xor, Kind.U64, x[0], x[1]), x[1]), Zero];
        }
        var s = Sign(x[1]);
        return Both(Arith.Sub, Mode.Wrap, Kind.I128, Word(Arith.Xor, Kind.U64, x[0], s), Word(Arith.Xor, Kind.U64, x[1], s), s, s);
    }

    Operand Converted(ConvertOp op, Kind from, Kind to, Operand x) {
        var d = New(to);
        made.Operations.Add(new Operation(Code.Convert, [d.Register], [x]) { ConvertOp = op, From = from, Kind = to });
        return d;
    }

    public static Operand[] Constant(UInt128 bits) => [Operand.Const((ulong)bits), Operand.Const((ulong)(bits >> 64))];
    static Operand[] Literal(BigInteger v) => Constant(Literals.Bits(PType.Of(Kind.I128), v));

    /// <summary>Clamps <paramref name="x"/> to <paramref name="to"/>'s bounds, omitting checks proved unreachable by <paramref name="of"/>.</summary>
    Operand[] Held(Kind from, Kind to, Operand[] x, Range of) {
        if ((from, to) == (Kind.I128, Kind.I64) && !of.Within(Range.Of(PType.Of(to)))) {
            var d = New(to);
            made.Operations.Add(new Operation(Code.Convert, [d.Register], x) { ConvertOp = ConvertOp.Narrow, From = from, Kind = to });
            return [d];
        }
        if (of.Low < Int.MinOf(to)) {
            x = Arithmetic(Arith.Max, Mode.Proved, from, x, Literal(Int.MinOf(to)));
        }
        return of.High > Int.MaxOf(to) ? Arithmetic(Arith.Min, Mode.Proved, from, x, Literal(Int.MaxOf(to))) : x;
    }

    public Operand[] Convert(ConvertOp op, Kind from, Kind to, Operand[] x, Range? known = null) {
        var of = known ?? Range.Any;
        if (!Selector.Wide(from)) {
            if (from.IsFixed) {
                var whole = Converted(op, from, Kind.I64, x[0]);
                return Extended(whole);
            }
            if (!Selector.Signed(from)) {
                return [x[0], Zero];
            }
            return op == ConvertOp.Narrow && to == Kind.U128 ? [Word(Arith.Max, Kind.I64, x[0], Zero), Zero] : Extended(x[0]);
        }
        if (Selector.Wide(to)) {
            return op == ConvertOp.Wrap ? x : to == Kind.U128 ? Arithmetic(Arith.Max, Mode.Proved, Kind.I128, x, [Zero, Zero])
                : Arithmetic(Arith.Min, Mode.Proved, Kind.U128, x, Literal(Int.MaxOf(Kind.I128)));
        }
        switch (to) {
            case Kind.Fixed64 or Kind.Fixed32 or Kind.Unit64:
                return [Converted(op, Kind.I64, to, Held(from, Kind.I64, x, of)[0])];
            case Kind.Float32:
                return Call(from == Kind.I128 ? "float32_i128" : "float32_u128", x, new Place(PlaceKind.Xmm, 0));
            case Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.Snorm16 or Kind.Float16 or Kind.Ptr:
                return op == ConvertOp.Narrow ? [Held(from, to, x, of)[0]] : to.Size == 8 ? [x[0]] : [Converted(ConvertOp.Wrap, Kind.U64, to, x[0])];
            case Kind.U128 or Kind.I128:
                throw new UnreachableException($"`{to}` is two words, taken above");
            default:
                throw new UnreachableException($"`{to}` names no kind");
        }
    }
}

/// <summary>
/// Passes carries and borrows between <see cref="Code.Carry"/> operations through the carry flag (CF).
/// </summary>
/// <remarks>
/// Only flag-preserving operations (moves, loads, stores, addresses, <c>mulx</c>, <c>pclmulqdq</c>, <c>crc32</c>) may intervene,
/// so later steps can use <c>adc</c> or <c>sbb</c> without materializing a boolean solely for the next step.
/// </remarks>
static class Flags {
    public static void Thread(MachineFunction f) {
        var ops = f.Operations;
        if (!ops.Any(o => o.Code == Code.Carry)) {
            return;
        }
        var uses = new int[f.IsFloat.Count];
        foreach (var u in ops.SelectMany(o => o.Uses).Where(u => u.IsRegister)) {
            uses[u.Register]++;
        }
        for (var i = 0; i < ops.Count; i++) {
            if (ops[i].Code != Code.Carry) {
                continue;
            }
            var (step, carried) = (ops[i], ops[i].Defines[1]);
            var j = i + 1;
            while (j < ops.Count && Keeps(ops[j])) {
                j++;
            }
            if (j < ops.Count && ops[j] is { Code: Code.Carry } next && next.Uses[2] == Operand.Reg(carried)) {
                ops[j] = new Operation(Code.Carry, next.Defines, [.. next.Uses[..2], Operand.Const(0), .. next.Uses[3..]]) { Arith = next.Arith, ByFlag = true, Kind = Kind.U64 };
                for (var k = i + 1; k < j; k++) {
                    ops[k].KeepCarry = true;
                }
                uses[carried]--;
            }
            if (uses[carried] == 0) {
                ops[i] = new Operation(Code.Carry, step.Defines[..1], step.Uses) { Arith = step.Arith, ByFlag = step.ByFlag, Kind = Kind.U64 };
            }
        }
    }

    /// <summary>Tests whether the emitter can preserve CF across <paramref name="o"/> during carry threading.</summary>
    static bool Keeps(Operation o) => o.Code switch {
        Code.Load or Code.Store or Code.Moves or Code.AddressOf or Code.Address or Code.MultiplyCarryless or Code.Checksum or Code.Deposit or Code.Extract => true,
        Code.MultiplyWide => o.Kind == Kind.U64,
        Code.Label or Code.Jump or Code.JumpUnless or Code.Turn or Code.Parameters or Code.Return or Code.Call or Code.Arith or Code.Unary or Code.Compare
            or Code.Select or Code.Convert or Code.Update or Code.Atomic or Code.Buffer or Code.Divide or Code.Carry or Code.Packed or Code.Xcr0 or Code.Fault
            or Code.Accumulate => false,
    };
}
