using Puck.Formats;
using Puck.Pir;

namespace Puck.SpirV;

// A PIR 128-bit scalar is a SPIR-V struct of low and high words. Keep the same
// representation for extended products, constants, phis and function results.
sealed partial class Lowering {
    static readonly PType U64 = PType.Of(Kind.U64), I64 = PType.Of(Kind.I64);
    static readonly PType U128 = PType.Of(Kind.U128), I128 = PType.Of(Kind.I128);
    Val Word(PType t, ulong bits) => cfg.Constant(t, [t.Width == 32 ? (uint)bits : bits]);
    Val U(ulong bits) => Word(U64, bits);
    Val I(long bits) => Word(I64, (ulong)bits);
    Val Part(Val a, int n, PType t) {
        var v = cfg.NewVal(t);
        current.Body.Add(new Compute(v, Ops.CompositeExtract, [a], [(uint)n]));
        return v;
    }
    Val Lane(Val a, int n) => a.Type.IsVector ? Part(a, n, a.Type.Element) : a;
    Val ByLane(PType t, Func<int, Val> at) => t.IsVector ? Emit(t, Ops.CompositeConstruct, [.. Enumerable.Range(0, t.Lanes).Select(at)]) : Bit(at(0), t);
    Val Bit(Val a, PType t) => a.Type == t ? a : Emit(t, Ops.Bitcast, a);
    Val Test(ushort op, Val a, Val b) => Emit(PType.Bool, op, a, b);
    Val Pick(Val cond, Val a, Val b) => Emit(a.Type, Ops.Select, cond, a, b);
    Val Add(Val a, Val b) => Emit(a.Type, Ops.IAdd, a, b);
    Val Sub(Val a, Val b) => Emit(a.Type, Ops.ISub, a, b);
    Val And(Val a, Val b) => Emit(a.Type, Ops.BitwiseAnd, a, b);
    Val Or(Val a, Val b) => Emit(a.Type, Ops.BitwiseOr, a, b);
    Val Halves(Val low, Val high) => Bit(Emit(PType.Vec(Kind.U32, 2), Ops.CompositeConstruct, low, high), U64);
    Val Half(Val a, int n) => Part(Bit(a, PType.Vec(Kind.U32, 2)), n, PType.U32);
    Val Right(Val a, int by) => Emit(a.Type, a.Type.IsSigned ? Ops.ShiftRightArithmetic : Ops.ShiftRightLogical, a, U32((uint)by));
    Val Left(Val a, int by) => Emit(a.Type, Ops.ShiftLeftLogical, a, U32((uint)by));
    Val Pack(PType t, Val lo, Val hi) {
        var word = t.IsSigned ? I64 : U64;
        return Emit(t, Ops.CompositeConstruct, Bit(lo, word), Bit(hi, word));
    }
    Val Lo(Val x) => Bit(Part(x, 0, x.Type.IsSigned ? I64 : U64), U64);
    Val Hi(Val x) => Part(x, 1, x.Type.IsSigned ? I64 : U64);

    Val Product(Val a, Val b, bool signed) => signed
        ? Emit(I128, Ops.SMulExtended, Bit(a, I64), Bit(b, I64))
        : Emit(U128, Ops.UMulExtended, Bit(a, U64), Bit(b, U64));

    // Adding 2^(s-1)-1 and bit s rounds both signs to nearest, breaking ties to even.
    // Keep the carry into the high half until the range test, including at -2^63.
    Val Rounded(Val product, int s, Kind kind) {
        var lo = Lo(product);
        var high = Hi(product);
        var parity = And(Right(lo, s), U(1));
        var biased = Add(lo, Add(U((1UL << (s - 1)) - 1), parity));
        var up = Add(high, Pick(Test(Ops.ULessThan, biased, lo), I(1), I(0)));
        return Saturated(Or(Right(biased, s), Left(Bit(up, U64), 64 - s)), Right(up, s), kind);
    }

    Val Saturated(Val low, Val high, Kind kind) {
        if (kind == Kind.U64) return Pick(Test(Ops.IEqual, high, U(0)), low, U(ulong.MaxValue));
        var x = Bit(low, I64);
        var min = I(kind == Kind.Fixed64 ? -long.MaxValue : long.MinValue);
        var valid = kind == Kind.Fixed64 ? Max(x, min) : x;
        return Pick(Test(Ops.IEqual, high, Right(x, 63)), valid, Pick(Test(Ops.SLessThan, high, I(0)), min, I(long.MaxValue)));
    }

    Val Bounded(Arith op, Kind kind, Val a, Val b) {
        if (kind is Kind.I32 or Kind.U32) {
            var signed = kind == Kind.I32;
            var t = signed ? I64 : U64;
            var x = Resize(a, t);
            var y = Resize(b, t);
            var z = op == Arith.Mul ? Emit(t, Ops.IMul, x, y) : op == Arith.Add ? Add(x, y)
                : signed ? Sub(x, y) : Sub(Max(x, y), y);
            return Narrow(z, a.Type);
        }
        var unsigned = kind == Kind.U64;
        if (op == Arith.Mul) {
            var p = Product(a, b, !unsigned);
            return kind.IsFixed ? Rounded(p, a.Type.Kind == Kind.Unit64 || b.Type.Kind == Kind.Unit64 ? 62 : 16, kind)
                : Saturated(Lo(p), Hi(p), kind);
        }
        if (unsigned) {
            // On the 4070, selecting UINT64_MAX on carry can lose the high word even
            // without overflow. Keep carry detection and both selections in 32 bits.
            var x = Half(a, 0);
            var y = Half(a, 1);
            var add = op == Arith.Add;
            Val Join(Val first, Val second) => add ? Add(first, second) : Sub(first, second);
            Val Carry(Val first, Val last) => add ? Test(Ops.ULessThan, last, first) : Test(Ops.ULessThan, first, last);
            var low = Join(x, Half(b, 0));
            var high = Join(y, Half(b, 1));
            var top = Join(high, Pick(Carry(x, low), U32(1), U32(0)));
            var overflow = Emit(PType.Bool, Ops.LogicalOr, Carry(y, high), Carry(high, top));
            var bound = U32(add ? uint.MaxValue : 0);
            return Halves(Pick(overflow, bound, low), Pick(overflow, bound, top));
        }
        a = Bit(a, I64);
        b = Bit(b, I64);
        var result = op == Arith.Add ? Add(a, b) : Sub(a, b);
        var mask = And(Emit(I64, Ops.BitwiseXor, a, result), Emit(I64, Ops.BitwiseXor, b, op == Arith.Add ? result : a));
        var least = I(kind == Kind.Fixed64 ? -long.MaxValue : long.MinValue);
        return Pick(Test(Ops.SLessThan, mask, I(0)), Pick(Test(Ops.SLessThan, a, I(0)), least, I(long.MaxValue)),
            kind == Kind.Fixed64 ? Max(result, least) : result);
    }

    Val Resize(Val a, PType to) {
        if (a.Type.Width == to.Width) return Bit(a, to);
        var same = to with { Kind = to.Width == 64 ? a.Type.IsSigned ? Kind.I64 : Kind.U64 : a.Type.IsSigned ? Kind.I32 : Kind.U32 };
        return Bit(Emit(same, a.Type.IsSigned ? Ops.SConvert : Ops.UConvert, a), to);
    }
    Val Narrow(Val a, PType t) {
        var from = a.Type;
        if (from.IsSigned && !t.IsSigned) a = Max(a, Word(from, 0));
        if (from.Width > t.Width || from.Width == t.Width && t.IsSigned && !from.IsSigned) {
            if (from.IsSigned && t.IsSigned) a = Max(a, I(int.MinValue));
            a = Min(a, Word(from, t.Width == 64 ? (ulong)long.MaxValue : t.IsSigned ? (ulong)int.MaxValue : uint.MaxValue));
        }
        return Resize(a, t);
    }
    Val FixedConvert(ConvertOp op, PType from, PType to, Val a) {
        if (op == ConvertOp.Raw) return to.Kind == Kind.Fixed64 ? Max(a, I(-long.MaxValue)) : a;
        if (from.IsFixed && to.IsFloat) {
            var value = Emit(PType.Float32, Ops.ConvertSToF, a);
            return Emit(PType.Float32, Ops.FMul, value, Word(PType.Float32, BitConverter.SingleToUInt32Bits(1f / Fixed.Scale(from.Kind))));
        }
        if (from == to) return a;
        if (from.IsFixed && (to.IsInt || to.Kind == Kind.Fixed64)) {
            int shift = Fixed.Bits(from.Kind) - (to.IsFixed ? Fixed.Bits(to.Kind) : 0);
            var bits = Bit(a, I64);
            var word = Right(bits, shift);
            if (op != ConvertOp.Floor) {
                var rem = And(bits, I((1L << shift) - 1));
                var bonus = Add(rem, Add(I((1L << (shift - 1)) - 1), And(word, I(1))));
                word = Add(word, Right(bonus, shift));
            }
            return to.IsFixed ? word : Resize(word, to);
        }
        int by = Fixed.Bits(to.Kind) - (from.IsFixed ? Fixed.Bits(from.Kind) : 0);
        var x = from.IsFixed ? Bit(a, I64) : Resize(a, from.IsSigned ? I64 : U64);
        var high = long.MaxValue >> by;
        var low = long.MinValue >> by;
        var y = Left(Bit(x, I64), by);
        y = Pick(Test(x.Type.IsSigned ? Ops.SGreaterThan : Ops.UGreaterThan, x, Word(x.Type, (ulong)high)), I(long.MaxValue), y);
        return x.Type.IsSigned ? Pick(Test(Ops.SLessThanEqual, x, I(low)), I(Fixed.Least(to.Kind)), y) : y;
    }

    Val Wider(PType t, Val x) {
        if (x.Type.Width == 128) return Pack(t, Lo(x), Hi(x));
        var word = Resize(x, x.Type.IsSigned ? I64 : U64);
        return Pack(t, word, x.Type.IsSigned ? Right(word, 63) : U(0));
    }

    Val PairTest(Cmp cmp, Val a, Val b) {
        var hi = Hi(a);
        var high = Hi(b);
        var lo = Lo(a);
        var low = Lo(b);
        var equal = Test(Ops.IEqual, hi, high);
        if (cmp is Cmp.Eq or Cmp.Ne) {
            var same = Test(Ops.LogicalAnd, equal, Test(Ops.IEqual, lo, low));
            return cmp == Cmp.Eq ? same : Emit(PType.Bool, Ops.LogicalNot, same);
        }
        if (cmp is Cmp.Gt or Cmp.Ge) ((lo, low), (hi, high)) = ((low, lo), (high, hi));
        return Pick(equal, Test(cmp is Cmp.Ge or Cmp.Le ? Ops.ULessThanEqual : Ops.ULessThan, lo, low),
            Test(a.Type.IsSigned ? Ops.SLessThan : Ops.ULessThan, hi, high));
    }

    Val PairOp(Arith op, Val a, Val b) {
        var t = a.Type;
        var (lo, hi, l, h) = (Lo(a), Bit(Hi(a), U64), Lo(b), Bit(Hi(b), U64));
        switch (op) {
            case Arith.Add:
            case Arith.Sub: {
                var add = op == Arith.Add;
                var bottom = add ? Add(lo, l) : Sub(lo, l);
                var carry = Pick(add ? Test(Ops.ULessThan, bottom, lo) : Test(Ops.ULessThan, lo, l), U(1), U(0));
                return Pack(t, bottom, add ? Add(Add(hi, h), carry) : Sub(Sub(hi, h), carry));
            }
            case Arith.Mul: {
                var p = Product(lo, l, false);
                return Pack(t, Lo(p), Add(Hi(p), Add(Emit(U64, Ops.IMul, lo, h), Emit(U64, Ops.IMul, hi, l))));
            }
            case Arith.And or Arith.Or or Arith.Xor: {
                var code = op == Arith.And ? Ops.BitwiseAnd : op == Arith.Or ? Ops.BitwiseOr : Ops.BitwiseXor;
                return Pack(t, Emit(U64, code, lo, l), Emit(U64, code, hi, h));
            }
            case Arith.Min or Arith.Max: return Pick(PairTest(op == Arith.Min ? Cmp.Lt : Cmp.Gt, a, b), a, b);
            case Arith.Shl or Arith.Shr: {
                var n = And(l, U(63));
                var back = And(Sub(U(64), n), U(63));
                var full = Test(Ops.UGreaterThanEqual, l, U(64));
                var zero = Test(Ops.IEqual, n, U(0));
                if (op == Arith.Shl) {
                    var low = Emit(U64, Ops.ShiftLeftLogical, lo, n);
                    var high = Or(Emit(U64, Ops.ShiftLeftLogical, hi, n), Pick(zero, U(0), Emit(U64, Ops.ShiftRightLogical, lo, back)));
                    return Pack(t, Pick(full, U(0), low), Pick(full, low, high));
                }
                var top = Bit(Emit(Hi(a).Type, t.IsSigned ? Ops.ShiftRightArithmetic : Ops.ShiftRightLogical, Hi(a), n), U64);
                var bottom = Or(Emit(U64, Ops.ShiftRightLogical, lo, n), Pick(zero, U(0), Emit(U64, Ops.ShiftLeftLogical, hi, back)));
                return Pack(t, Pick(full, top, bottom), Pick(full, t.IsSigned ? Bit(Right(Hi(a), 63), U64) : U(0), top));
            }
            default: throw new Refusal("PIR11", $"No GPU lowering for 128-bit `{op}`.");
        }
    }
    // Keep at least 33 significant bits when dropping words, including a sticky low bit
    // to distinguish a midpoint from a value just above it. Scale only after conversion.
    Val PairFloat(Val a) {
        var lo = Lo(a);
        var hi = Bit(Hi(a), U64);
        Val? negative = null;
        if (a.Type.IsSigned) {
            negative = Test(Ops.SLessThan, Hi(a), I(0));
            var magnitude = PairOp(Arith.Sub, Pack(I128, U(0), U(0)), a);
            lo = Pick(negative, Lo(magnitude), lo);
            hi = Pick(negative, Bit(Hi(magnitude), U64), hi);
        }
        Val Sticky(Val rest) => Pick(Test(Ops.IEqual, rest, U(0)), U(0), U(1));
        Val Scale(int shift) => Word(PType.Float32, BitConverter.SingleToUInt32Bits(MathF.ScaleB(1, shift)));
        var large = Test(Ops.UGreaterThan, hi, U(uint.MaxValue));
        var small = Test(Ops.IEqual, hi, U(0));
        var middle = Or(Left(hi, 32), Or(Right(lo, 32), Sticky(And(lo, U(uint.MaxValue)))));
        var digits = Pick(small, lo, Pick(large, Or(hi, Sticky(lo)), middle));
        var scale = Pick(small, Scale(0), Pick(large, Scale(64), Scale(32)));
        var value = Emit(PType.Float32, Ops.FMul, Emit(PType.Float32, Ops.ConvertUToF, digits), scale);
        return negative is null ? value : Pick(negative, Emit(PType.Float32, Ops.FNegate, value), value);
    }

    Val Change(Val a, PType from, PType to, ConvertOp op) {
        if (to.Width == 128) {
            if (from.IsFixed) a = FixedConvert(op, from, I64, a);
            if (op == ConvertOp.Narrow) {
                // Saturate in the input domain before the words change signedness.
                if (from.IsSigned) a = from.Width == 128 ? PairOp(Arith.Max, a, Pack(from, U(0), U(0))) : Max(a, Word(from, 0));
                else if (from.Width == 128) a = PairOp(Arith.Min, a, Pack(from, U(ulong.MaxValue), U(long.MaxValue)));
            }
            return Wider(to, a);
        }
        if (from.Width == 128) {
            if (to.IsFloat) return PairFloat(a);
            if (op == ConvertOp.Narrow || to.IsFixed) {
                var min = from.IsSigned && (to.IsSigned || to.IsFixed) ? to.Width == 32 ? I(int.MinValue) : I(long.MinValue) : I(0);
                var max = to.IsFixed || to.IsSigned ? I(to.Width == 32 ? int.MaxValue : long.MaxValue) : U(to.Width == 32 ? uint.MaxValue : ulong.MaxValue);
                a = PairOp(Arith.Max, Wider(from, min), PairOp(Arith.Min, Wider(from, max), a));
                // The low word already fits. Reading it as signed would clamp the upper half of u64 to zero.
                if (op == ConvertOp.Narrow) return Resize(Lo(a), to);
            }
            a = Bit(Lo(a), from.IsSigned ? I64 : U64);
            from = a.Type;
        }
        if (from.IsFixed || to.IsFixed) return FixedConvert(op, from, to, a);
        if (to.IsFloat) return Emit(to, from.IsSigned ? Ops.ConvertSToF : Ops.ConvertUToF, a);
        return op == ConvertOp.Narrow ? Narrow(a, to) : Resize(a, to);
    }

    // A rolled bit-at-a-time recurrence keeps division and square root bounded without
    // duplicating their bodies 64 times in every shader.
    Val[] Bits(Val[] seeds, Func<Val[], Val[]> step) {
        var pre = current;
        var head = cfg.NewBlock();
        var body = cfg.NewBlock();
        var cont = cfg.NewBlock();
        var end = cfg.NewBlock();
        pre.Exit = new Jump(head);
        head.Merge = new LoopMerge(end, cont);
        head.Exit = new Jump(body);
        Val[] start = [U32(0), .. seeds];
        var state = start.Select(v => new Phi(cfg.NewVal(v.Type))).ToArray();
        head.Phis.AddRange(state);
        current = body;
        var next = step([.. state.Skip(1).Select(p => p.Result)]);
        current.Exit = new Jump(cont);
        current = cont;
        var i = Add(state[0].Result, U32(1));
        cont.Exit = new Branch(Test(Ops.ULessThan, i, U32(64)), head, end);
        for (int k = 0; k < start.Length; k++) {
            state[k].Incoming.Add((start[k], pre));
            state[k].Incoming.Add((k == 0 ? i : next[k - 1], cont));
        }
        current = end;
        return next;
    }

    Val DivideFixed(Kind kind, Val a, Val b) {
        Val Magnitude(Val x) => Bit(Pick(Test(Ops.SLessThan, x, I(0)), Sub(I(0), x), x), U64);
        var negative = Test(Ops.SLessThan, Emit(I64, Ops.BitwiseXor, a, b), I(0));
        var n = Magnitude(a);
        var d = Magnitude(b);
        int s = Fixed.Bits(kind);
        var high = Right(n, 64 - s);
        var overflow = Test(Ops.UGreaterThanEqual, high, d);
        var result = Bits([Left(n, s), high], words => {
            var r = Or(Left(words[1], 1), Right(words[0], 63));
            var take = Test(Ops.UGreaterThanEqual, r, d);
            return [Or(Left(words[0], 1), Pick(take, U(1), U(0))), Pick(take, Sub(r, d), r)];
        });
        var (q, rem) = (result[0], result[1]);
        var other = Sub(d, rem);
        var inc = Pick(Test(Ops.IEqual, rem, other), And(q, U(1)), Pick(Test(Ops.UGreaterThan, rem, other), U(1), U(0)));
        var bound = Pick(negative, U((ulong)-((Int128)Fixed.Least(kind))), U(long.MaxValue));
        var bits = Pick(overflow, bound, Min(Add(Min(q, bound), inc), bound));
        return Bit(Pick(negative, Sub(U(0), bits), bits), I64);
    }

    Val LongUnary(Unary u, Val x) {
        var t = u.A.Type.Element;
        if (u.Op is UnaryOp.Isqrt or UnaryOp.Sqrt) {
            var n = t.Width == 128 ? x : t.IsFixed ? Pack(U128, Left(Bit(x, U64), Fixed.Bits(t.Kind)), Right(Bit(x, U64), 64 - Fixed.Bits(t.Kind))) : Pack(U128, x, U(0));
            var root = Bits([U(0), U(1UL << 63)], words => {
                var trial = Or(words[0], words[1]);
                return [Pick(PairTest(Cmp.Le, Product(trial, trial, false), n), trial, words[0]), Right(words[1], 1)];
            })[0];
            if (u.Op == UnaryOp.Isqrt) return root;
            var rem = PairOp(Arith.Sub, n, Product(root, root, false));
            var nearest = Add(Min(root, U(long.MaxValue)), Pick(PairTest(Cmp.Gt, rem, Wider(U128, root)), U(1), U(0)));
            return Bit(Min(nearest, U(long.MaxValue)), I64);
        }
        if (t.Width == 128) {
            var minus = PairOp(Arith.Sub, Pack(t, U(0), U(0)), x);
            return u.Op switch {
                UnaryOp.Neg => minus,
                UnaryOp.Abs => Pick(Test(Ops.SLessThan, Hi(x), I(0)), minus, x),
                UnaryOp.Not => Pack(t, Emit(U64, Ops.Not, Lo(x)), Emit(U64, Ops.Not, Bit(Hi(x), U64))),
                _ => throw new Refusal("PIR11", $"Unsupported 128-bit operation `{u.Op}`."),
            };
        }
        if (t.IsFixed && u.Op is UnaryOp.Neg or UnaryOp.Abs) {
            var turned = Bounded(Arith.Sub, t.Kind, I(0), x);
            return u.Op == UnaryOp.Neg ? turned : Max(turned, Bit(x, I64));
        }
        var lo = Resize(x, PType.U32);
        var hi = Resize(Right(x, 32), PType.U32);
        Val Count(Val v) => u.Op switch {
            UnaryOp.Popcount => Emit(PType.U32, Ops.BitCount, v),
            UnaryOp.Lzcnt => Sub(U32(31), Ext(PType.U32, Glsl450.FindUMsb, v)),
            UnaryOp.Tzcnt => Min(Ext(PType.U32, Glsl450.FindILsb, v), U32(32)),
            _ => throw new Refusal("PIR11", $"Unsupported shader operation `{u.Op}`."),
        };
        if (u.Op == UnaryOp.Bswap) return Or(Left(Resize(SwapBytes(lo), U64), 32), Resize(SwapBytes(hi), U64));
        if (u.Op == UnaryOp.Lzcnt) (lo, hi) = (hi, lo);
        var low = Count(lo);
        var count = u.Op == UnaryOp.Popcount ? Add(low, Count(hi)) : Pick(Test(Ops.IEqual, lo, U32(0)), Add(U32(32), Count(hi)), low);
        return Resize(count, u.Result.Type);
    }
}
