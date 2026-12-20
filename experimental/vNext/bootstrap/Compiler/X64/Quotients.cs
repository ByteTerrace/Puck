using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Division: a quotient and its rest are one operation, at every width. By a constant it is a multiplication, and where the ranges prove that
/// the divisor fits a word it is the processor's own, 128 bits by 64. Only a divisor that may need more calls <see cref="Routines"/>.
/// </summary>
public sealed partial class Selector {
    static readonly BigInteger WordMost = ulong.MaxValue;
    static readonly Range SignedWord = new(long.MinValue, long.MaxValue);
    static readonly Operand None = Operand.Const(0);

    /// <summary>The divisions made on the way to here, by their operands: the other half of one is there already.</summary>
    readonly List<(Kind Kind, Operand[] X, Operand[] Y, Operand[] Quotient, Operand[] Over)> divided = [];
    /// <summary>What makes each value. It is gathered once a division asks for a range.</summary>
    Dictionary<string, Instr>? makers;

    /// <summary>At the end of a region: what was made in it is not there after it.</summary>
    void Forget((int Divided, int Spread) known) {
        divided.RemoveRange(known.Divided, divided.Count - known.Divided);
        spread.RemoveRange(known.Spread, spread.Count - known.Spread);
    }

    /// <summary>A quotient or a rest, lane by lane; the lanes of four words together are taken out of their register first.</summary>
    Operand[] Divide(Binary b) {
        var (kind, parts) = (b.Result.Type.Kind, Parts(b.Result.Type.Kind));
        var (p, q) = (Of(b.A), Of(b.B));
        var at = divided.FindLastIndex(d => d.Kind == kind && d.X.SequenceEqual(p) && d.Y.SequenceEqual(q));
        if (at < 0) {
            var (x, y) = (Scalars(b.A).ToArray(), Scalars(b.B).ToArray());
            Operand[] Part(Operand[] v, int k) => v.Length == parts ? v : v[(k * parts)..((k + 1) * parts)];
            var lanes = Enumerable.Range(0, b.Result.Type.Lanes).Select(k => parts == 2 ? WideQuotient(kind, Part(x, k), Part(y, k), Bound(b.A), Bound(b.B)) : Quotient(kind, Part(x, k)[0], Part(y, k)[0], Bound(b.B))).ToList();
            at = divided.Count;
            divided.Add((kind, p, q, [.. lanes.SelectMany(l => l.Quotient)], [.. lanes.SelectMany(l => l.Over)]));
        }
        return b.Op == Arith.Div ? divided[at].Quotient : divided[at].Over;
    }

    /// <summary>A range that holds a value, from what makes it as far as a few steps tell.</summary>
    Range Bound(Value v, int steps = 8) {
        var all = Range.Of(v.Type);
        if (constants.ContainsKey(v.Name) || steps == 0 || v.Type.IsVector) {
            return RangeOf(v);
        }
        if (makers is null) {
            makers = new(StringComparer.Ordinal);
            foreach (var i in Rewrite.All(function.Body)) {
                foreach (var d in i is Binary or Pir.Conversion or Prove or Pir.Select or Clamp or MultiplyWide or Pir.Unary ? i.Defines : []) {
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
            Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap or ConvertOp.Narrow, A.Type.IsInt: true, Result.Type.IsInt: true } c => Of(c.A) is var r && c.Op == ConvertOp.Narrow ? r.Saturate(all) : Exact(r),
            Conversion { Op: ConvertOp.Raw } c => Exact(Of(c.A)),
            _ => all,
        };
    }

    static BigInteger Most(Range r) => BigInteger.Max(BigInteger.Abs(r.Low), BigInteger.Abs(r.High));

    Operand[] New(int count) => [.. Enumerable.Range(0, count).Select(_ => Operand.Reg(made.New(Kind.U64)))];

    (Operand[] Quotient, Operand[] Over) Quotient(Kind kind, Operand x, Operand y, Range by) {
        if (!y.IsConstant && by.Low == by.High) {
            y = Operand.Const((ulong)(long)(by.Low > long.MaxValue ? by.Low - (BigInteger.One << 64) : by.Low));
        }
        // A constant zero stands only where nothing comes, and the processor says so if that is wrong.
        if (y is { IsConstant: true, Constant: not 0 }) {
            var q = Operand.Reg(made.New(kind));
            Add(new Operation(Code.Arith, [q.Register], [x, y]) { Arith = Arith.Div, Kind = kind });
            return ([q], [wide.Word(Arith.Sub, kind, x, wide.Word(Arith.Mul, kind, q, y))]);
        }
        var (quotient, rest) = (made.New(kind), made.New(kind));
        Add(new Operation(Code.Divide, [quotient, rest], [x, y]) { Kind = kind });
        return ([Operand.Reg(quotient)], [Operand.Reg(rest)]);
    }

    (Operand[] Quotient, Operand[] Over) WideQuotient(Kind kind, Operand[] x, Operand[] y, Range of, Range by) {
        var signed = Signed(kind);
        if (signed && of.Within(SignedWord) && by.Within(SignedWord) && (of.Low > long.MinValue || by.Low > -1 || by.High < -1)) {
            var (q, r) = Quotient(Kind.I64, x[0], y[0], by);
            return ([q[0], Sign(q[0], of, by)], [r[0], of.Low >= 0 ? None : wide.Word(Arith.Shr, Kind.I64, r[0], Operand.Const(63))]);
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
                // The rest fits a word, so the low words alone give it.
                var low = wide.Word(Arith.Sub, Kind.U64, x[0], wide.Word(Arith.Mul, Kind.U64, quotient[0], Operand.Const((ulong)(long)(by.Low > long.MaxValue ? by.Low - (BigInteger.One << 64) : by.Low))));
                rest = [low, of.Low >= 0 ? None : wide.Word(Arith.Shr, Kind.I64, low, Operand.Const(63))];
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
            (quotient, rest) = Quotient(Kind.U64, a[0], d[0], Range.Of(PType.Of(Kind.U64)));
            (quotient, rest) = ([quotient[0], None], [rest[0], None]);
        } else {
            var fits = most / least <= WordMost;
            var all = New(3);
            Add(new Operation(Code.Divide, [.. all.Select(o => o.Register)], [a[0], a[1], d[0]]) { Kind = Kind.U64, Mode = fits ? Mode.Proved : Mode.Wrap });
            (quotient, rest) = ([all[0], fits ? None : all[2]], [all[1], None]);
        }
        return (Turned(quotient, wide.Word(Arith.Xor, Kind.U64, turned, other), most / least), Turned(rest, turned, BigInteger.Min(most, Most(by) - 1)));
    }

    Operand Sign(Operand quotient, Range of, Range by) => Range.Arith(Arith.Div, of, by).Low >= 0 ? None : wide.Word(Arith.Shr, Kind.I64, quotient, Operand.Const(63));

    /// <summary>A number without its sign, and the sign spread over a word: zero where there is none.</summary>
    (Operand[] Magnitude, Operand Sign) Magnitude(Operand[] x, Range of) {
        if (of.Low >= 0) {
            return (of.High <= WordMost ? [x[0], None] : x, None);
        }
        var sign = wide.Word(Arith.Shr, Kind.I64, x[1], Operand.Const(63));
        return (Turned(x, sign, Most(of), true), sign);
    }

    /// <summary>A magnitude of at most <paramref name="most"/> with a sign, or the other way round: (x ^ sign) - sign.</summary>
    Operand[] Turned(Operand[] x, Operand sign, BigInteger most, bool magnitude = false) {
        if (sign == None) {
            return x;
        }
        var low = wide.Word(Arith.Xor, Kind.U64, x[0], sign);
        if (most <= (magnitude ? WordMost : long.MaxValue)) {
            low = wide.Word(Arith.Sub, Kind.U64, low, sign);
            return [low, magnitude ? None : wide.Word(Arith.Shr, Kind.I64, low, Operand.Const(63))];
        }
        return wide.Arithmetic(Arith.Sub, Mode.Wrap, Kind.I128, [low, wide.Word(Arith.Xor, Kind.U64, x[1], sign)], [sign, sign]);
    }

    /// <summary>
    /// x / c for an x of at most <paramref name="most"/>, by the reciprocal in 128 bits (Granlund and Montgomery, "Division by Invariant Integers
    /// using Multiplication", 1994): m = ⌈2^(128 + s) / c⌉ serves while its excess, times x, stays below 2^(128 + s).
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
        // m has one bit more, which counts x itself: the mean of x and the rest's product cannot overflow.
        var shift = (int)c.GetBitLength();
        var product = High(x, (UInt128)(((BigInteger.One << (128 + shift)) + c - 1) / c - (BigInteger.One << 128)));
        var mean = wide.Arithmetic(Arith.Add, Mode.Wrap, Kind.U128, Right(wide.Arithmetic(Arith.Sub, Mode.Wrap, Kind.U128, x, product), 1), product);
        return Right(mean, shift - 1);
    }

    Operand[] Right(Operand[] x, int n) => x[1] == None ? [n < 64 ? wide.Word(Arith.Shr, Kind.U64, x[0], Operand.Const((ulong)n)) : None, None] : wide.Arithmetic(Arith.Shr, Mode.Proved, Kind.U128, x, [Operand.Const((ulong)n), None]);

    /// <summary>The upper 128 bits of x × m, whose four parts are added so that no sum overflows.</summary>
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
    /// A quotient and its rest, those that something reads: a word by a word, or 128 bits by a word. The processor faults where the quotient of
    /// the latter needs more than a word, so then the upper word is divided first. The proofs rule out a zero divisor and MIN / -1 (PIR13).
    /// </summary>
    void Quotient(Operation o) {
        var by = Read(o.Uses[^1], R10);
        Into(Rax, o.Uses[0]);
        if (o.Uses.Length == 2) {
            var (signed, whole) = (Selector.Signed(o.Kind), o.Kind.Size == 8);
            if (signed) {
                a.SignIntoRdx(whole);
            } else {
                a.Zero(Rdx);
            }
            a.Divide(by, signed, whole ? Zen2.WholeQuotient : Zen2.HalfQuotient, whole);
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
                    a.Divide(by, false, Zen2.WholeQuotient);
                    a.Arith(Alu.Xor, Rax, R11);  // the upper word is done and goes to r11, and the lower comes back
                    a.Arith(Alu.Xor, R11, Rax);
                    a.Arith(Alu.Xor, Rax, R11);
                    a.Divide(by, false, Zen2.LongQuotient);
                    a.Jump(done);
                });
            }
            a.Divide(by, false, Zen2.LongQuotient);
            a.Bind(done);
        }
        ParallelMove.Emit(a, Results().Select(p => (SpotOf(p.Into), Spot.Of(p.From))));

        IEnumerable<(int Into, Gpr From)> Results() => new[] { Rax, Rdx, R11 }.Where((_, k) => (o.Number >> k & 1) == 0).Zip(o.Defines, (r, d) => (d, r));
    }
}
