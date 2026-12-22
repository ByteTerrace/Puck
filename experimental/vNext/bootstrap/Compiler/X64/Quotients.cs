using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Computes integer quotient and remainder together at every width.
/// </summary>
/// <remarks>
/// Handles nonzero constants with shifts or reciprocal multiplication. Variable divisors up to one word use hardware division,
/// and wider variable divisors call <see cref="Routines"/>.
/// </remarks>
public sealed partial class Selector {
    static readonly BigInteger WordMost = ulong.MaxValue;
    static readonly Range SignedWord = new(long.MinValue, long.MaxValue);
    static readonly Operand None = Operand.Const(0);

    /// <summary>Cached divisions in scope so paired <c>div</c> and <c>rem</c> share one computation.</summary>
    readonly List<(Kind Kind, Operand[] X, Operand[] Y, Operand[] Quotient, Operand[] Over)> divided = [];
    /// <summary>Defining instructions indexed lazily on the first range query for division.</summary>
    Dictionary<string, Instr>? makers;

    /// <summary>Discards division and broadcast caches created inside the exited region.</summary>
    void Forget((int Divided, int Spread) known) {
        divided.RemoveRange(known.Divided, divided.Count - known.Divided);
        spread.RemoveRange(known.Spread, spread.Count - known.Spread);
    }

    /// <summary>Returns quotient or remainder operands for <paramref name="b"/>, scalarizing packed vectors lane by lane.</summary>
    Operand[] Divide(Binary b) {
        var (kind, parts) = (b.Result.Type.Kind, Parts(b.Result.Type.Kind));
        var (p, q) = (Of(b.A), Of(b.B));
        var at = divided.FindLastIndex(d => d.Kind == kind && d.X.SequenceEqual(p) && d.Y.SequenceEqual(q));
        if (at < 0) {
            var (x, y) = (Scalars(b.A).ToArray(), Scalars(b.B).ToArray());
            Operand[] Part(Operand[] v, int k) => v.Length == parts ? v : v[(k * parts)..((k + 1) * parts)];
            var lanes = Enumerable.Range(0, b.Result.Type.Lanes).Select(k => parts == 2 ? WideQuotient(kind, Part(x, k), Part(y, k), Bound(b.A), Bound(b.B), b.Bits) : Quotient(kind, Part(x, k)[0], Part(y, k)[0], Bound(b.A), Bound(b.B), b.Bits)).ToList();
            at = divided.Count;
            divided.Add((kind, p, q, [.. lanes.SelectMany(l => l.Quotient)], [.. lanes.SelectMany(l => l.Over)]));
        }
        return b.Op == Arith.Div ? divided[at].Quotient : divided[at].Over;
    }

    /// <summary>What the callers of the function give it, by the names of its parameters.</summary>
    IReadOnlyDictionary<string, Range>? given;

    /// <summary>What <see cref="Bound"/> says of the values of <paramref name="f"/>, for a pass that has no code to make.</summary>
    internal static Func<Value, Range> Bounds(Module module, Function f, IReadOnlyDictionary<string, Range>? given = null) {
        var s = new Selector(module, f, true, Convention.Puck) { given = given };
        return v => s.Bound(v);
    }

    /// <summary>Infers a range for <paramref name="v"/>, for all lanes of a vector together, by following definitions up to <paramref name="steps"/> levels deep.</summary>
    Range Bound(Value v, int steps = 8) {
        var all = Range.Of(v.Type);
        if (constants.ContainsKey(v.Name) || steps == 0) {
            return RangeOf(v);
        }
        if (makers is null) {
            makers = new(StringComparer.Ordinal);
            foreach (var i in Rewrite.All(function.Body)) {
                foreach (var d in i is Binary or Pir.Conversion or Prove or Pir.Select or Clamp or MultiplyWide or Pir.Unary or Construct or Extract or Insert ? i.Defines : []) {
                    makers[d.Name] = i;
                }
            }
        }
        Range Of(Value u) => Bound(u, steps - 1);
        Range Exact(Range r) => r.Within(all) ? r : all;
        return makers.GetValueOrDefault(v.Name) switch {
            Prove p => Of(p.A).Meet(new(p.Low, p.High, p.NotZero)),
            MultiplyWide { Carryless: false } m => Exact(Range.Arith(Arith.Mul, Of(m.A), Of(m.B))),
            Binary b when b.Result.Type.IsInt => b.Mode == Mode.Sat ? Range.Arith(b.Op, Of(b.A), Of(b.B)).Saturate(all) : Exact(Range.Arith(b.Op, Of(b.A), Of(b.B))),
            Select s => Of(s.A).Join(Of(s.B)),
            Clamp c when c.Result.Type.IsInt || c.Result.Type.IsFixed => Range.Arith(Arith.Min, Range.Arith(Arith.Max, Of(c.X), Of(c.Lo)), Of(c.Hi)),
            Pir.Unary { Op: UnaryOp.Lzcnt or UnaryOp.Tzcnt or UnaryOp.Popcount } u => new(0, u.A.Type.Width),
            Pir.Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } => new(0, long.MaxValue),
            Pir.Unary { Op: UnaryOp.Abs, A.Type.IsFloat: false } u => Of(u.A) is var r && r.Low >= 0 ? r : new Range(0, Most(r)).Meet(all),
            Construct c => c.Parts.Select(Of).Aggregate((a, b) => a.Join(b)),
            Extract e => makers.GetValueOrDefault(e.Vector.Name) is Construct c && c.Parts.Count == e.Vector.Type.Lanes ? Of(c.Parts[e.Lane]) : Of(e.Vector),
            Insert i => Of(i.Vector).Join(Of(i.Part)),
            Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap or ConvertOp.Narrow, A.Type.IsInt: true, Result.Type.IsInt: true } c => Of(c.A) is var r && c.Op == ConvertOp.Narrow ? r.Saturate(all) : Exact(r),
            Conversion { Op: ConvertOp.Raw, A.Type.IsFloat: false } c => Exact(Of(c.A)),
            null when given is not null && given.TryGetValue(v.Name, out var r) => r.Meet(all),
            _ => all,
        };
    }

    static BigInteger Most(Range r) => BigInteger.Max(BigInteger.Abs(r.Low), BigInteger.Abs(r.High));

    Operand[] New(int count) => [.. Enumerable.Range(0, count).Select(_ => Operand.Reg(made.New(Kind.U64)))];

    /// <param name="bits">Average quotient width from a `workload` block when supplied (<see cref="Binary.Bits"/>).</param>
    (Operand[] Quotient, Operand[] Over) Quotient(Kind kind, Operand x, Operand y, Range of, Range by, int? bits = null) {
        // Of two numbers that are never negative the unsigned division is the same, and shorter.
        if (of.Low >= 0 && by.Low > 0) kind = kind switch { Kind.I8 => Kind.U8, Kind.I16 => Kind.U16, Kind.I32 => Kind.U32, Kind.I64 => Kind.U64, _ => kind };
        if (!y.IsConstant && by.Low == by.High) {
            y = Operand.Const((ulong)(long)(by.Low > long.MaxValue ? by.Low - (BigInteger.One << 64) : by.Low));
        }
        // Constant zero occurs only on dead paths; hardware div traps if ever reached.
        if (y is { IsConstant: true, Constant: not 0 }) {
            var q = Operand.Reg(made.New(kind));
            Add(new Operation(Code.Arith, [q.Register], [x, y]) { Arith = Arith.Div, Kind = kind });
            return ([q], [wide.Word(Arith.Sub, kind, x, wide.Word(Arith.Mul, kind, q, y))]);
        }
        var (quotient, rest) = (made.New(kind), made.New(kind));
        // For 1 / y with y positive the quotient is the bit y == 1 and the
        // remainder its complement. Unused results drop out independently.
        if (x is { IsConstant: true, Constant: 1 } && by.Low > 0) {
            Add(new Operation(Code.Compare, [quotient], [y, x]) { Kind = kind, Cmp = Cmp.Eq });
            Add(new Operation(Code.Compare, [rest], [y, x]) { Kind = kind, Cmp = Cmp.Ne });
            return ([Operand.Reg(quotient)], [Operand.Reg(rest)]);
        }
        Add(new Operation(Code.Divide, [quotient, rest], [x, y]) { Kind = kind, Bits = bits });
        return ([Operand.Reg(quotient)], [Operand.Reg(rest)]);
    }

    /// <param name="bits">Average quotient width from a `workload` block when supplied (<see cref="Binary.Bits"/>).</param>
    (Operand[] Quotient, Operand[] Over) WideQuotient(Kind kind, Operand[] x, Operand[] y, Range of, Range by, int? bits = null) {
        var signed = Signed(kind);
        if (signed && of.Within(SignedWord) && by.Within(SignedWord) && (of.Low > long.MinValue || by.Low > -1 || by.High < -1)) {
            var (q, r) = Quotient(Kind.I64, x[0], y[0], of, by, bits);
            return (Range.Arith(Arith.Div, of, by).Low >= 0 ? [q[0], None] : wide.Extended(q[0]), of.Low >= 0 ? [r[0], None] : wide.Extended(r[0]));
        }
        var (most, least) = (Most(of), by.Low > 0 ? by.Low : by.High < 0 ? -by.High : 1);
        var (a, turned) = Magnitude(x, of);
        Operand[] quotient, rest;
        if (by.Low == by.High && !by.Low.IsZero) {
            var c = BigInteger.Abs(by.Low);
            quotient = ByConstant(a, most, c);
            if (by.Low.Sign < 0) {
                turned = wide.Word(Arith.Xor, Kind.U64, Operand.Const(ulong.MaxValue), turned);
            }
            quotient = Turned(quotient, turned, most / c);
            if (c <= (signed ? long.MaxValue : WordMost)) {
                // Remainder fits in 64 bits, so only the low words are needed.
                var low = wide.Word(Arith.Sub, Kind.U64, x[0], wide.Word(Arith.Mul, Kind.U64, quotient[0], Operand.Const((ulong)(long)(by.Low > long.MaxValue ? by.Low - (BigInteger.One << 64) : by.Low))));
                rest = of.Low >= 0 ? [low, None] : wide.Extended(low);
            } else {
                rest = wide.Arithmetic(Arith.Sub, Mode.Wrap, kind, x, wide.Arithmetic(Arith.Mul, Mode.Wrap, kind, quotient, WideSelector.Constant((UInt128)(by.Low.Sign < 0 ? by.Low + (BigInteger.One << 128) : by.Low))));
            }
            return (quotient, rest);
        }
        var (d, other) = Magnitude(y, by);
        if (Most(by) > WordMost) {
            var made = wide.Divide([.. a, .. d]);
            (quotient, rest) = (made[..2], made[2..]);
        } else if (most <= WordMost) {
            (quotient, rest) = Quotient(Kind.U64, a[0], d[0], Range.Of(PType.Of(Kind.U64)), Range.Of(PType.Of(Kind.U64)), bits);
            (quotient, rest) = ([quotient[0], None], [rest[0], None]);
        } else {
            var fits = most / least <= WordMost;
            var all = New(3);
            Add(new Operation(Code.Divide, [.. all.Select(o => o.Register)], [a[0], a[1], d[0]]) { Kind = Kind.U64, Mode = fits ? Mode.Proved : Mode.Wrap, Bits = bits });
            (quotient, rest) = ([all[0], fits ? None : all[2]], [all[1], None]);
        }
        return (Turned(quotient, wide.Word(Arith.Xor, Kind.U64, turned, other), most / least), Turned(rest, turned, BigInteger.Min(most, Most(by) - 1)));
    }

    /// <summary>Returns the unsigned magnitude of <paramref name="x"/> and a word-wide sign mask (0 if nonnegative).</summary>
    (Operand[] Magnitude, Operand Sign) Magnitude(Operand[] x, Range of) {
        if (of.Low >= 0) {
            return (of.High <= WordMost ? [x[0], None] : x, None);
        }
        var sign = wide.Word(Arith.Shr, Kind.I64, x[1], Operand.Const(63));
        return (Turned(x, sign, Most(of), true), sign);
    }

    /// <summary>Applies or strips two's-complement sign mask <paramref name="sign"/> via <c>(x ^ sign) - sign</c> for values up to <paramref name="most"/>.</summary>
    Operand[] Turned(Operand[] x, Operand sign, BigInteger most, bool magnitude = false) {
        if (sign == None) {
            return x;
        }
        var low = wide.Word(Arith.Xor, Kind.U64, x[0], sign);
        if (most <= (magnitude ? WordMost : long.MaxValue)) {
            low = wide.Word(Arith.Sub, Kind.U64, low, sign);
            return magnitude ? [low, None] : wide.Turned(wide.Extended(low), x);
        }
        var made = wide.Arithmetic(Arith.Sub, Mode.Wrap, Kind.I128, [low, wide.Word(Arith.Xor, Kind.U64, x[1], sign)], [sign, sign]);
        return magnitude ? made : wide.Turned(made, x);
    }

    /// <summary>
    /// Computes floor(x/c) for unsigned x ≤ most. For scale = 2^(128+s), m = ⌈scale/c⌉ yields floor(x*m/scale) = floor(x/c)
    /// if (m*c − scale)*most &lt; scale (Granlund and Montgomery, <i>Division by Invariant Integers using Multiplication</i>, 1994).
    /// </summary>
    Operand[] ByConstant(Operand[] x, BigInteger most, BigInteger c) {
        if (c > most) {
            return [None, None];
        }
        if (c.IsPowerOfTwo) {
            return Right(x, (int)(c.GetBitLength() - 1));
        }
        if (most <= WordMost) {
            return [wide.Word(Arith.Div, Kind.U64, x[0], Operand.Const((ulong)c)), None];
        }
        for (var s = 0; s < 128; s++) {
            var scale = BigInteger.One << (128 + s);
            var m = (scale + c - 1) / c;
            if (m >> 128 != 0) {
                break;
            }
            if ((m * c - scale) * most < scale) {
                return Right(High(x, (UInt128)m), s);
            }
        }
        if (c.IsEven) {
            return ByConstant(Right(x, 1), most >> 1, c >> 1);
        }
        // 129-bit multiplier: the implicit top bit contributes `x`, and the overflow-free mean `(x - p)/2 + p` avoids carry out.
        var shift = (int)c.GetBitLength();
        var product = High(x, (UInt128)(((BigInteger.One << (128 + shift)) + c - 1) / c - (BigInteger.One << 128)));
        var mean = wide.Arithmetic(Arith.Add, Mode.Wrap, Kind.U128, Right(wide.Arithmetic(Arith.Sub, Mode.Wrap, Kind.U128, x, product), 1), product);
        return Right(mean, shift - 1);
    }

    Operand[] Right(Operand[] x, int n) => x[1] == None ? [n < 64 ? wide.Word(Arith.Shr, Kind.U64, x[0], Operand.Const((ulong)n)) : None, None] : wide.Arithmetic(Arith.Shr, Mode.Proved, Kind.U128, x, [Operand.Const((ulong)n), None]);

    /// <summary>Returns the upper 128 bits of <c>x × m</c>, accumulating partial products without overflow.</summary>
    Operand[] High(Operand[] x, UInt128 m) {
        var by = WideSelector.Constant(m);
        Operand[] Product(Operand a, Operand b) => wide.Arithmetic(Arith.Mul, Mode.Proved, Kind.U128, [a, None], [b, None]);
        Operand[] Plus(Operand[] a, Operand b) => wide.Arithmetic(Arith.Add, Mode.Wrap, Kind.U128, a, [b, None]);
        var one = Plus(Product(x[0], by[1]), Product(x[0], by[0])[1]);
        var two = Plus(Product(x[1], by[0]), one[0]);
        return Plus(Plus(Product(x[1], by[1]), one[1]), two[1]);
    }
}

public sealed partial class Emitter {
    /// <summary>
    /// Emits 32- or 64-bit hardware division, including 128-by-64, and writes back only the requested results.
    /// </summary>
    /// <remarks>
    /// Splits 128-by-64 division into two steps when the high word is &gt;= the divisor so <c>div</c> cannot fault.
    /// Prior proofs exclude zero divisors and <c>MIN / -1</c> (PIR13).
    /// </remarks>
    void Quotient(Operation o) {
        var by = Read(o.Uses[^1], R10);
        Into(Rax, o.Uses[0]);
        if (o.Uses.Length == 2) {
            var (signed, whole) = (Selector.Signed(o.Kind), o.Kind.Size == 8);
            if (signed) {
                a.Op(whole ? "cqo" : "cdq", 4);
            } else {
                a.Zero(Rdx);
            }
            // Quotient width sets the estimated time: the `workload` block average when supplied, otherwise the default assumption.
            a.Divide(by, signed, o.Bits ?? (whole ? Assembler.WholeQuotient : Assembler.HalfQuotient), whole);
            if (signed && !whole) {
                foreach (var (d, r) in Results()) {
                    a.Extend(r, r, 4, true);
                }
            }
        } else {
            Into(Rdx, o.Uses[1]);
            var done = a.NewLabel();
            if (o.Mode != Mode.Proved) {
                var two = a.NewLabel();
                a.Zero(R11);
                a.Arith(Alu.Cmp, Rdx, by);
                a.Jump(Cc.AboveEqual, two);
                Later(() => {
                    a.Bind(two);
                    a.Move(R11, Rax);
                    a.Move(Rax, Rdx);
                    a.Zero(Rdx);
                    a.Divide(by, false, Assembler.WholeQuotient);
                    a.Arith(Alu.Xor, Rax, R11);  // Swap high quotient into r11 and restore low dividend into rax.
                    a.Arith(Alu.Xor, R11, Rax);
                    a.Arith(Alu.Xor, Rax, R11);
                    a.Divide(by, false, Assembler.LongQuotient);
                    a.Jump(done);
                });
            }
            a.Divide(by, false, o.Bits ?? Assembler.LongQuotient);
            a.Bind(done);
        }
        ParallelMove.Emit(a, Results().Select(p => (SpotOf(p.Into), Spot.Of(p.From))));

        IEnumerable<(int Into, Gpr From)> Results() => new[] { Rax, Rdx, R11 }.Where((_, k) => (o.Number >> k & 1) == 0).Zip(o.Defines, (r, d) => (d, r));
    }
}
