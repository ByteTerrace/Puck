using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Lowering {
    sealed partial class Body {
        // Integer held in 64, 128, 192 or 256 bits. The 192-bit form combines a u64 low word with a signed i128 high pair; the 256-bit
        // form puts a second u64 word, Mid, between them.
        readonly record struct Number(Value Low, Value? High = null, Value? Mid = null) {
            public int Bits => High is null ? Low.Type.Width : Mid is null ? 192 : 256;
            public Value[] Words => High is null ? [Low] : Mid is null ? [Low, High] : [Low, Mid, High];
            /// <summary>A number from the values of <see cref="Words"/>.</summary>
            public static Number Of(Value[] w) => w.Length switch { 1 => new(w[0]), 2 => new(w[0], w[1]), _ => new(w[0], w[2], w[1]) };
            /// <summary>The four words of a 256-bit number, low first, each a u64.</summary>
            public bool Wider => Mid is not null;
        }
        static readonly PType I64 = PType.Of(Kind.I64), U64 = PType.Of(Kind.U64),
            I128 = PType.Of(Kind.I128), U128 = PType.Of(Kind.U128);

        Value Integer(PType t, BigInteger n) => Constant(t, Literals.Bits(t, n));
        Value As(Value a, PType t, ConvertOp op = ConvertOp.Wrap) => a.Type == t ? a :
            Emit(v => new Conversion(v, op, a), "convert", t);
        Value Op(Arith op, Value a, Value b, Mode mode = Mode.Wrap) =>
            Emit(v => new Binary(v, op, op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Shl ? mode : Mode.Proved, a, b), "term", a.Type);
        Value Op(Arith op, Value a, BigInteger b) => Op(op, a, Integer(a.Type, b));
        Value Test(Cmp op, Value a, Value b) => Emit(v => new Compare(v, op, a, b), "test", PType.Bool);
        Value Take(Value condition, Value a, Value b) => Emit(v => new Pir.Select(v, condition, a, b), "choice", a.Type);
        Value Bit(Value b, PType type) => Take(b, Integer(type, 1), Integer(type, 0));
        Value Wide(Value a, Value b) => Emit(v => new MultiplyWide(v, a, b, false), "product", a.Type == U64 ? U128 : I128);

        /// <summary>The widest a formula may need.</summary>
        const int MostBits = Formula.MostBits;
        static int Size(int bits) => bits <= 64 ? 64 : bits <= 128 ? 128 : bits <= 192 ? 192 : bits <= MostBits ? MostBits
            : throw new UnreachableException($"a formula of {bits} bits passed the checker's limit");
        Number Num(BigInteger n, int bits) => bits > 192 ? new(Integer(U64, n), Integer(I128, n >> 128), Integer(U64, n >> 64))
            : bits > 128 ? new(Integer(U64, n), Integer(I128, n >> 64))
            : new(Integer(bits > 64 ? I128 : I64, n));
        Value Top(Value pair) => As(Op(Arith.Shr, pair, 64), U64);
        Value Joined(Value low, Value high, PType pair) => Op(Arith.Or, As(low, pair), Op(Arith.Shl, As(high, pair), 64));
        /// <summary>The four u64 words of a 256-bit number, low first.</summary>
        Value[] Words4(Number x) => [x.Low, x.Mid!, As(x.High!, U64), Top(x.High!)];
        Number Of4(Value[] w) => new(w[0], Joined(w[2], w[3], I128), w[1]);
        Number Resize(Number x, int bits) {
            if (Size(bits) == x.Bits) return x;
            if (bits <= 64) return new(As(x.Low, I64));
            if (bits <= 128) return new(x.High is null ? As(x.Low, I128)
                : x.Wider ? Joined(x.Low, x.Mid!, I128) : Op(Arith.Or, As(x.Low, I128), Op(Arith.Shl, x.High, 64)));
            if (Size(bits) == 192) {
                if (x.Wider) return new(x.Low, Op(Arith.Or, As(x.Mid!, I128), Op(Arith.Shl, x.High!, 64)));
                return new(As(x.Low, U64), x.Bits == 64 ? As(Op(Arith.Shr, x.Low, 63), I128) : Op(Arith.Shr, x.Low, 64));
            }
            // To 256 bits: the words below keep their bits, and the high pair takes the sign, or zero for an unsigned value.
            if (x.High is not null) return new(x.Low, Op(Arith.Shr, x.High, 64), As(x.High, U64));
            if (x.Bits == 64) {
                var sign = Op(Arith.Shr, As(x.Low, I64), 63);
                return new(As(x.Low, U64), x.Low.Type.Kind == Kind.U64 ? Integer(I128, 0) : As(sign, I128), x.Low.Type.Kind == Kind.U64 ? Integer(U64, 0) : As(sign, U64));
            }
            return new(As(x.Low, U64), x.Low.Type.Kind == Kind.U128 ? Integer(I128, 0) : Op(Arith.Shr, As(x.Low, I128), 127), Top(x.Low));
        }

        Number Sum(Number a, Number b, bool sub = false, Mode mode = Mode.Wrap) {
            var op = sub ? Arith.Sub : Arith.Add;
            if (a.High is null) return new(Op(op, a.Low, b.Low, mode));
            if (a.Wider || b.Wider) return Of4(Chain(Words4(Resize(a, 256)), Words4(Resize(b, 256)), sub));
            // Emit a three-word carry chain so Flags can pass both carries in CF.
            var (x, y) = (a.High, b.High!);
            var (xm, ym, xh, yh) = (As(x, U64), As(y, U64), Top(x), Top(y));
            var carry = Constant(PType.Bool, 0);
            Value Word(Value left, Value right) {
                var word = new Value(Fresh("word"), U64);
                var next = new Value(Fresh(sub ? "borrow" : "carry"), PType.Bool);
                Add(new Carry(word, next, sub, left, right, carry));
                carry = next;
                return word;
            }
            var (lo, mid, hi) = (Word(a.Low, b.Low), Word(xm, ym), Word(xh, yh));
            return new(lo, Op(Arith.Or, As(mid, I128), Op(Arith.Shl, As(hi, I128), 64)));
        }

        /// <summary>Adds or subtracts word lists of one length, carrying from the lowest word up. A null word of either is zero:
        /// below the first word that moves, nothing is emitted.</summary>
        Value[] Chain(Value?[] x, Value?[] y, bool sub) {
            var carry = Constant(PType.Bool, 0);
            var words = new Value[x.Length];
            var still = true;
            for (var i = 0; i < x.Length; i++) {
                if (still && y[i] is null || still && x[i] is null && !sub) {
                    words[i] = x[i] ?? y[i] ?? Integer(U64, 0);
                    continue;
                }
                still = false;
                var word = new Value(Fresh("word"), U64);
                var next = new Value(Fresh(sub ? "borrow" : "carry"), PType.Bool);
                Add(new Carry(word, next, sub, x[i] ?? Integer(U64, 0), y[i] ?? Integer(U64, 0), carry));
                (carry, words[i]) = (next, word);
            }
            return words;
        }

        /// <summary>The unsigned words of a number below 256 bits and whether its top word is signed.</summary>
        (Value[] Words, bool Signed) Unsigned(Number x) => x.High is not null ? (x.Wider ? Words4(x) : [x.Low, As(x.High, U64), Top(x.High)], true)
            : x.Low.Type.Width == 64 ? ([As(x.Low, U64)], x.Low.Type.Kind != Kind.U64)
            : ([As(x.Low, U64), Top(x.Low)], x.Low.Type.Kind != Kind.U128);

        // Schoolbook modulo 2^256 over each operand's own words. A signed operand's top word is signed and the words below unsigned.
        // Two signed top words make one signed product. A signed top word s beside an unsigned word u gives U(s)u less 2^64 u when
        // s < 0, so u is taken off one word up under s's sign. Products whose high half falls past the top keep their low half.
        Number Product256(Number a, Number b) {
            var (x, xs) = Unsigned(a);
            var (y, ys) = Unsigned(b);
            const int k = 4;
            var (xTop, yTop) = (xs ? x.Length - 1 : -1, ys ? y.Length - 1 : -1);
            Value Sign(Value[] words) => As(Op(Arith.Shr, As(words[^1], I64), 63), U64);
            var acc = new Value?[k];
            void Place(Value?[] row, int at) {
                if (acc[at..].All(w => w is null)) {
                    for (var i = 0; i < row.Length; i++) acc[at + i] = row[i];
                    return;
                }
                var sum = Chain([.. acc[at..]], [.. row, .. new Value?[k - at - row.Length]], false);
                for (var i = 0; i < sum.Length; i++) acc[at + i] = sum[i];
            }
            var less = new List<(Value Word, int At)>();
            for (var i = 0; i < x.Length; i++) {
                var lows = new List<Value>();
                var highs = new List<Value>();
                for (var j = 0; j < y.Length && i + j < k; j++) {
                    if (i + j == k - 1) {
                        lows.Add(Op(Arith.Mul, x[i], y[j]));
                        continue;
                    }
                    var both = i == xTop && j == yTop;
                    var p = both ? Wide(As(x[i], I64), As(y[j], I64)) : Wide(x[i], y[j]);
                    lows.Add(As(p, U64));
                    highs.Add(Top(p));
                    if (!both && j == yTop) less.Add((Op(Arith.And, x[i], Sign(y)), i + j + 1));
                    if (!both && i == xTop) less.Add((Op(Arith.And, y[j], Sign(x)), i + j + 1));
                }
                var width = Math.Min(lows.Count + (highs.Count > 0 ? 1 : 0), k - i);
                Value?[] row = [.. lows, .. new Value?[width - lows.Count]];
                if (highs.Count > 0) row = Chain(row, [null, .. highs.Take(width - 1), .. new Value?[Math.Max(0, width - 1 - highs.Count)]], false);
                Place(row, i);
            }
            Value[] whole = [.. acc.Select(w => w ?? Integer(U64, 0))];
            foreach (var (word, at) in less.Where(l => l.At < k)) {
                whole = [.. whole[..at], .. Chain(whole[at..], [word, .. new Value?[k - at - 1]], true)];
            }
            if (x.Length + y.Length < k) return Resize(Number.Of(x.Length + y.Length == 2 ? [Joined(whole[0], whole[1], I128)] : [whole[0], Joined(whole[1], whole[2], I128)]), 256);
            return Of4(whole);
        }

        Number Product(Number a, Number b, int bits) {
            if (bits <= 128) {
                if (bits > 64 && a.Bits == 64 && b.Bits == 64) return new(Wide(a.Low, b.Low));
                return new(Op(Arith.Mul, Resize(a, bits).Low, Resize(b, bits).Low));
            }
            if (bits > 192) return Product256(a, b);
            if (a.Bits < b.Bits) (a, b) = (b, a);
            if (a.Bits <= 128 && b.Bits == 64) {
                // (h B + l) s, B = 2^64. Unsigned low product adds an extra l B when s < 0; subtract l from the upper pair.
                var pair = Resize(a, 128).Low;
                var low = As(pair, U64);
                var high = As(Op(Arith.Shr, pair, 64), I64);
                var p = Wide(low, As(b.Low, U64));
                var correction = Op(Arith.And, low, As(Op(Arith.Shr, b.Low, 63), U64));
                var upper = Op(Arith.Sub, As(Op(Arith.Shr, p, 64), I128), As(correction, I128));
                return new(As(p, U64), Op(Arith.Add, Wide(high, b.Low), upper));
            }
            var (x, y) = (Resize(a, 192), Resize(b, 192));
            var both = Wide(x.Low, y.Low);
            var cross = Op(Arith.Add, Op(Arith.Mul, x.High!, As(y.Low, I128)), Op(Arith.Mul, y.High!, As(x.Low, I128)));
            var top = Op(Arith.Shl, Op(Arith.Mul, x.High!, y.High!), 64);
            return new(As(both, U64), Op(Arith.Add, As(Op(Arith.Shr, both, 64), I128), Op(Arith.Add, cross, top)));
        }

        Number Scale(Number a, BigInteger n, int bits) {
            if (n.IsOne) return Resize(a, bits);
            if (n.IsPowerOfTwo && bits <= 128 && n.GetBitLength() <= bits) return new(Op(Arith.Shl, Resize(a, bits).Low, (int)n.GetBitLength() - 1));
            // Shifting a 128-bit value left by 64..191 bits leaves zero in the low u64 word.
            if (n.IsPowerOfTwo && Size(bits) == 192 && n.GetBitLength() is > 64 and <= 192) {
                return new(Integer(U64, 0), Op(Arith.Shl, Resize(a, 128).Low, (int)n.GetBitLength() - 65));
            }
            if (n.IsPowerOfTwo && Size(bits) == 256) return Left(Resize(a, 256), (int)n.GetBitLength() - 1);
            return Product(a, Num(n, (int)n.GetBitLength() + 1), bits);
        }

        Value CompareNumbers(Cmp op, Number a, Number b) {
            if (a.High is null) return Test(op, a.Low, b.Low);
            if (a.Wider || b.Wider) (a, b) = (Resize(a, 256), Resize(b, 256));
            var equal = Test(Cmp.Eq, a.High!, b.High!);
            // Below a 256-bit number's high pair, its two low words compare as one unsigned pair.
            var low = a.Wider ? Test(op, Joined(a.Low, a.Mid!, U128), Joined(b.Low, b.Mid!, U128)) : Test(op, a.Low, b.Low);
            return Take(equal, low, Test(op, a.High!, b.High!));
        }
        Number SelectNumber(Value p, Number a, Number b) {
            if (a.Wider || b.Wider) (a, b) = (Resize(a, 256), Resize(b, 256));
            return new(Take(p, a.Low, b.Low), a.High is null ? null : Take(p, a.High, b.High!), a.Mid is null ? null : Take(p, a.Mid, b.Mid!));
        }

        /// <summary>A 256-bit number shifted left by <paramref name="by"/> bits, the low ones zero.</summary>
        Number Left(Number a, int by) {
            var w = Words4(a);
            var (words, bits) = (by / 64, by % 64);
            var moved = new Value[4];
            for (var i = 3; i >= 0; i--) {
                var from = i - words;
                if (from < 0) moved[i] = Integer(U64, 0);
                else if (bits == 0) moved[i] = w[from];
                else moved[i] = from == 0 ? Op(Arith.Shl, w[from], bits) : Op(Arith.Or, Op(Arith.Shl, w[from], bits), Op(Arith.Shr, w[from - 1], 64 - bits));
            }
            return Of4(moved);
        }
        Number Negative(Number a) => Sum(Num(0, a.Bits), a, true);
        Number Magnitude(Number a, Value negative) => SelectNumber(negative, Negative(a), a);
        Value BelowZero(Number a) => Test(Cmp.Lt, a.High ?? a.Low, Integer((a.High ?? a.Low).Type, 0));

        // Evaluate a whole vector at once so broadcasts, calls, and guarded branches run once.
        Number[] Numerators(Formula f, bool finalAdd = false, bool unsignedPair = false, int modulo = 0) {
            // A nonnegative final sum may use all 128 bits when read unsigned by its consumer.
            var bits = unsignedPair && f.Op is Form.Add or Form.Sub ? 128 : Size(f.Bits);
            // When only the low `modulo` bits are needed, sums and products truncate inputs to that width.
            var truncate = modulo > 0 && bits > modulo && f.Op is Form.Add or Form.Sub or Form.Product;
            if (truncate) bits = modulo;
            if (finalAdd && bits > 128 && f is { Op: Form.Add or Form.Sub, Lanes: 1,
                    A: { Op: Form.Add or Form.Sub, A.Op: Form.Add or Form.Sub } }
                && Balanced(f) is { } sum) return [sum];
            switch (f.Op) {
                case Form.Number: return [Num(f.Bounds.Low, bits)];
                case Form.Read: {
                    var x = One(f.Leaf!);
                    Number Raw(Value v) {
                        if (v.Type.IsInt) return new(As(v, I64, v.Type.Width < 64 ? ConvertOp.Convert : ConvertOp.Wrap));
                        if (v.Type.Kind == Kind.Fixed32) v = As(v, PType.Fixed64, ConvertOp.Convert);
                        return new(As(v, I64, ConvertOp.Raw));
                    }
                    return x.Type.IsVector ? [.. Enumerable.Range(0, x.Type.Lanes).Select(i => Raw(Lane(x, i)))] : [Raw(x)];
                }
                case Form.Product: {
                    var (left, right) = (Numerators(f.A, modulo: truncate ? modulo : 0), Numerators(f.B, modulo: truncate ? modulo : 0));
                    // A nonnegative word has a zero high half, so its high half times the other low half vanishes.
                    Number Widened(Number n, Formula of) => bits == 128 && n.Bits == 64 && left[0].Bits + right[0].Bits > 128 && of.Bounds.Low >= 0 ? new(As(As(n.Low, U64), I128)) : n;
                    return Pairs(left, right, (a, b) =>
                        f.A.Zero || f.B.Zero ? Num(0, bits) : f.A.Op == Form.Number ? Resize(f.A.Bounds.Low < 0 ? Negative(Resize(b, bits)) : b, bits)
                        : f.B.Op == Form.Number ? Resize(f.B.Bounds.Low < 0 ? Negative(Resize(a, bits)) : a, bits)
                        : Product(Widened(a, f.A), Widened(b, f.B), bits));
                }
                case Form.Neg or Form.Abs:
                    return [.. Numerators(f.A).Select(n => {
                        var a = Resize(n, bits);
                        return f.Op == Form.Neg ? Negative(a) : Magnitude(a, BelowZero(a));
                    })];
                case Form.Vector: return [.. f.Parts.SelectMany(Aligned)];
                case Form.If: {
                    var condition = One(f.Leaf!);
                    var lanes = f.Lanes;
                    var result = new Variable("choice", Ty.I64, VariableKind.Local, default);
                    now[result] = [.. Enumerable.Range(0, lanes).SelectMany(_ => Num(0, bits).Words)];
                    void Arm(Formula part) => now[result] = [.. Aligned(part).SelectMany(n => n.Words)];
                    Either(condition, [result], () => Arm(f.A), () => Arm(f.B));
                    var words = now[result];
                    now.Remove(result);
                    var each = Num(0, bits).Words.Length;
                    return [.. Enumerable.Range(0, lanes).Select(i => Number.Of(words[(each * i)..(each * i + each)]))];
                }
            }
            // Only the final add or subtract may saturate to i128. Overflow still selects the same endpoint after the shift.
            var overflow = finalAdd && bits > 128 && f.Op is Form.Add or Form.Sub
                && Formula.Width(f.A.At(f.Unit)) <= 128 && Formula.Width(f.B.At(f.Unit)) <= 128;
            if (overflow) bits = 128;
            return Pairs(Aligned(f.A), Aligned(f.B), (a, b) => f.Op is Form.Add or Form.Sub
                ? Sum(a, b, f.Op == Form.Sub, overflow ? Mode.Sat : Mode.Wrap)
                : SelectNumber(CompareNumbers(f.Op == Form.Min ? Cmp.Lt : Cmp.Gt, a, b), a, b));

            Number[] Aligned(Formula part) => [.. Numerators(part, modulo: truncate ? modulo : 0).Select(n => Scale(n, part.Count(f.Unit), bits))];
        }

        // Split a four-term sum into two signed i128 pairs. Two full-width unit products can exceed i128 by 1 (MIN * MIN twice);
        // shift a bias between pairs if needed. Only the final addition or subtraction saturates.
        Number? Balanced(Formula f) {
            var (left, c, d) = (f.A.A, f.A.B, f.B);
            var subtract = f.A.Op == Form.Sub;
            var difference = f.Op != f.A.Op;
            var x = left.At(f.Unit);
            var y = Range.Arith(difference ? Arith.Sub : Arith.Add, c.At(f.Unit), d.At(f.Unit));
            var limits = Range.Of(I128);
            var from = limits.Low - x.Low;
            var to = limits.High - x.High;
            from = BigInteger.Max(from, subtract ? limits.Low - y.Low : y.High - limits.High);
            to = BigInteger.Min(to, subtract ? limits.High - y.High : y.Low - limits.Low);
            if (from > to) return null;
            var move = BigInteger.Clamp(0, from, to);
            Number Part(Formula p) => Scale(Numerators(p)[0], p.Count(f.Unit), 128);
            var a = Sum(Part(left.A), Part(left.B), left.Op == Form.Sub);
            var b = Sum(Part(c), Part(d), difference);
            if (!move.IsZero) {
                a = Sum(a, Num(move, 128));
                b = Sum(b, Num(subtract ? move : -move, 128));
            }
            return Sum(a, b, subtract, Mode.Sat);
        }

        static Number[] Pairs(Number[] x, Number[] y, Func<Number, Number, Number> both) =>
            [.. Enumerable.Range(0, Math.Max(x.Length, y.Length)).Select(i => both(x[i % x.Length], y[i % y.Length]))];

        Value ExactComparison(Comparison c) {
            var (x, y) = (FormulaOf(c.A), FormulaOf(c.B));
            var unit = x.With(y);
            // Difference of two signed i64 values can overflow i64 by 1 bit.
            // Computing max(a, b) - min(a, b) modulo 2^64 preserves the full unsigned magnitude.
            if (x is { Op: Form.Abs, A.Op: Form.Sub } && x.Unit == unit && y.Unit == unit
                && x.A.Bits == 65 && y.Bits <= 64 && c.Op is Cmp.Gt or Cmp.Le
                && Formula.Width(x.A.A.At(unit)) <= 64 && Formula.Width(x.A.B.At(unit)) <= 64) {
                Value Word(Formula f) => Scale(Numerators(f)[0], f.Count(unit), 64).Low;
                var (a, b, r) = (Word(x.A.A), Word(x.A.B), Word(y));
                var gap = Op(Arith.Sub, Op(Arith.Max, a, b), Op(Arith.Min, a, b));
                var outside = Test(Cmp.Gt, As(gap, U64), As(r, U64));
                if (y.Bounds.Low < 0) outside = Op(Arith.Or, Test(Cmp.Lt, r, Integer(I64, 0)), outside);
                return c.Op == Cmp.Gt ? outside : Test(Cmp.Eq, outside, Integer(PType.Bool, 0));
            }
            var bits = Size(Math.Max(Formula.Width(x.At(unit)), Formula.Width(y.At(unit))));
            if (bits > 128 && Unsigned(x.At(unit)) && Unsigned(y.At(unit))) {
                Value Pair(Formula f) => As(Scale(Numerators(f, unsignedPair: true)[0], f.Count(unit), 128).Low, U128);
                return Test(c.Op, Pair(x), Pair(y));
            }
            // Rewrite `a` vs `b * 2^s` as an arithmetic shift of `a` to keep the comparison within 64 bits.
            var (one, many, op) = x.Count(unit).IsOne ? (x, y, c.Op) : (y, x, c.Op switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, var same => same });
            if (bits > 64 && op is not (Cmp.Eq or Cmp.Ne) && one.Count(unit).IsOne && many.Count(unit) is { IsPowerOfTwo: true } count && count.GetBitLength() is > 1 and < 64
                && one.Bits <= 64 && many.Bits <= 64 && one.Bounds.Within(Range.Of(I64)) && many.Bounds.Within(Range.Of(I64)) && (op is Cmp.Lt or Cmp.Ge || one.Bounds.Low > long.MinValue)) {
                var (first, second) = (Resize(Numerators(x)[0], 64).Low, Resize(Numerators(y)[0], 64).Low);  // Evaluate in source order.
                var (a, b) = ReferenceEquals(one, x) ? (first, second) : (second, first);
                // `a > b * 2^s` is equivalent to `a - 1 >= b * 2^s`, and likewise for `<=`.
                return Test(op switch { Cmp.Gt => Cmp.Ge, Cmp.Le => Cmp.Lt, _ => op }, Op(Arith.Shr, op is Cmp.Gt or Cmp.Le ? Op(Arith.Sub, a, 1) : a, (int)count.GetBitLength() - 1), b);
            }
            Number Of(Formula f) => Scale(Numerators(f)[0], f.Count(unit), bits);
            return CompareNumbers(c.Op, Of(x), Of(y));
        }

        // Round-to-nearest-even right shift of a 64-bit value: add bias directly if it fits in i64, otherwise add carry after shifting.
        Value WordShifted(Value n, int shift, bool biasFits) {
            var half = 1L << (shift - 1);
            var q = Op(Arith.Shr, n, shift);
            var odd = Op(Arith.And, q, 1);
            return biasFits ? Op(Arith.Shr, Op(Arith.Add, Op(Arith.Add, n, half - 1), odd), shift)
                : Op(Arith.Add, q, Op(Arith.Shr, Op(Arith.Add, Op(Arith.Add, Op(Arith.And, n, 2 * half - 1), half - 1), odd), shift), Mode.Wrap);
        }

        // Unsigned quotient and remainder for divisor <= `most`. Three words by one use two divisions, carrying the upper remainder
        // into the lower (Knuth, TAOCP vol. 2, §4.3.1, exercise 16). Three words by a multi-word divisor fall back to a bit-by-bit loop.
        (Number Q, Number R) Divide(Number n, Number d, BigInteger? divisor, BigInteger most) {
            (Value Q, Value R) Of(Value a, Value b) {
                var q = Op(Arith.Div, a, b);
                return (q, Op(Arith.Sub, a, Op(Arith.Mul, q, b)));
            }
            Value By(PType type, BigInteger top) {
                if (divisor is { } k) return Integer(type, k);
                var unsigned = As(d.Low, type);
                return Emit(v => new Prove(v, unsigned, 1, top, false), "den", type);
            }
            if (n.High is null) {
                var type = n.Bits == 64 ? U64 : U128;
                var (q, r) = Of(As(n.Low, type), By(type, (BigInteger.One << type.Width) - 1));
                return (new(As(q, n.Low.Type)), new(As(r, n.Low.Type)));
            }
            if (most <= ulong.MaxValue && n.Wider) {
                // The high pair first, then each word below with the remainder carried into it.
                var b = By(U128, ulong.MaxValue);
                var (high, over) = Of(As(n.High, U128), b);
                var (mid, more) = Of(Op(Arith.Or, Op(Arith.Shl, over, 64), As(n.Mid!, U128)), b);
                var (low, rest) = Of(Op(Arith.Or, Op(Arith.Shl, more, 64), As(n.Low, U128)), b);
                return (new(As(low, U64), As(high, I128), As(mid, U64)), new(As(rest, U64), Integer(I128, 0), Integer(U64, 0)));
            }
            if (most <= ulong.MaxValue) {
                var b = By(U128, ulong.MaxValue);
                var (high, over) = Of(As(n.High, U128), b);
                var (low, rest) = Of(Op(Arith.Or, Op(Arith.Shl, over, 64), As(n.Low, U128)), b);
                return (new(As(low, U64), As(high, I128)), new(As(rest, U64), Integer(I128, 0)));
            }
            var work = new Variable("division", Ty.I64, VariableKind.Local, default);
            var (bits, each) = (n.Bits, n.Words.Length);
            d = Resize(d, bits);
            now[work] = [.. n.Words, .. Num(0, bits).Words];
            (Number, Number) Read() {
                var w = now[work];
                return (Number.Of(w[..each]), Number.Of(w[each..]));
            }
            Number One(Value bit) => n.Wider ? new(bit, Integer(I128, 0), Integer(U64, 0)) : new(bit, Integer(I128, 0));
            Loop([work], bits, _ => { }, () => {
                var (q, r) = Read();
                var moved = Sum(Sum(r, r), One(Bit(BelowZero(q), U64)));
                var enough = Op(Arith.Or, BelowZero(moved), CompareNumbers(Cmp.Ge, moved, d));
                var next = Sum(Sum(q, q), One(Bit(enough, U64)));
                now[work] = [.. next.Words, .. SelectNumber(enough, Sum(moved, d, true), moved).Words];
            }, false, null);
            var answer = Read();
            now.Remove(work);
            return answer;
        }

        Number Shift(Number n, int shift, bool floor) {
            if (shift == 0) return n;
            if (n.Wider) return Right(n, shift, floor);
            if (!floor) {
                var word = shift < 64 || n.High is null ? n.Low : n.High;
                var odd = Op(Arith.And, Op(Arith.Shr, word, shift - (word == n.Low ? 0 : 64)), 1);
                n = Sum(Sum(n, Num((BigInteger.One << (shift - 1)) - 1, n.Bits)), Resize(new(As(odd, I64)), n.Bits));
            }
            if (n.High is null) return new(Op(Arith.Shr, n.Low, shift));
            if (shift >= 64) return new(Op(Arith.Shr, n.High, shift - 64));
            var low = Op(Arith.Or, Op(Arith.Shr, n.Low, shift), Op(Arith.Shl, As(n.High, U64), 64 - shift));
            return new(low, Op(Arith.Shr, n.High, shift));
        }

        /// <summary>A 256-bit number shifted right by <paramref name="shift"/> bits, to the nearest with ties to even unless <paramref name="floor"/>,
        /// held in the fewest words that the shifted value needs.</summary>
        Number Right(Number n, int shift, bool floor) {
            if (!floor) {
                var odd = Op(Arith.And, Op(Arith.Shr, Words4(n)[shift / 64], shift % 64), 1);
                n = Sum(Sum(n, Num((BigInteger.One << (shift - 1)) - 1, 256)), Resize(new(As(odd, I64)), 256));
            }
            var w = Words4(n);
            var (words, bits) = (shift / 64, shift % 64);
            var high = Op(Arith.Shr, n.High!, shift >= 128 ? shift - 128 : shift >= 64 ? shift - 64 : shift);
            if (shift >= 128) return new(high);
            Value Funnel(Value low, Value above) => bits == 0 ? low : Op(Arith.Or, Op(Arith.Shr, low, bits), Op(Arith.Shl, above, 64 - bits));
            if (words == 1) return new(Funnel(w[1], w[2]), high);
            return new(Funnel(w[0], w[1]), high, Funnel(w[1], w[2]));
        }

        // Compute floor or nearest-even n*N/D for N < D, or return null. For 0 <= n - least < 2^64 use N/D rounded up to 64 or 128 fractional bits
        // (Granlund and Montgomery, "Division by Invariant Integers using Multiplication", 1994). In units of 2^-64 the upward error
        // is below span + 2, or below 3 with 128 bits (one extra unit offsets truncation). The chosen threshold is below 2^64/(2D),
        // a lower bound on the distance of a nonintegral result from an integer in these units. With even D and half added, a smaller low word means a tie.
        Number? ByFraction(Number n, Range of, Step step, bool floor) {
            var (one, least) = (BigInteger.One << 64, of.Low < 0 ? of.Low : 0);
            var span = of.High - least;
            if (step.N >= step.D || span >= one) return null;
            // Fall back if the quotient could round past signed i64 bounds and need saturation.
            if (of.High * step.N / step.D >= long.MaxValue || of.Low * step.N / step.D <= long.MinValue) return null;
            static BigInteger Up(BigInteger a, BigInteger b) => (a + (a.Sign > 0 ? b - 1 : 0)) / b;
            var gap = one / (2 * step.D);
            var single = span + 2 < gap;
            if (!single && gap <= 3) return null;
            // Round up least*N/D plus half (zero for floor) in units of 2^-64. Compensate for truncation in the two-product path.
            var rest = Up(((floor ? 0 : step.D) + 2 * least * step.N) * one, 2 * step.D) + (single ? 0 : 1);
            var u = Op(Arith.Sub, As(Resize(n, 64).Low, U64), least & ulong.MaxValue);
            Value product;
            if (single) {
                product = Wide(u, Integer(U64, Up(step.N * one, step.D)));
            } else {
                var by = Up(step.N * one * one, step.D);
                product = Op(Arith.Add, Wide(u, Integer(U64, by >> 64)), Op(Arith.Shr, Wide(u, Integer(U64, by & ulong.MaxValue)), 64));
            }
            if (!rest.IsZero) product = Op(Arith.Add, product, rest & UInt128.MaxValue);
            var q = As(As(Op(Arith.Shr, product, 64), U64), I64);
            if (floor || !step.D.IsEven) return new(q);
            var tie = Test(Cmp.Lt, As(product, U64), Integer(U64, single ? span + 2 : 3));
            return new(Op(Arith.Sub, q, Op(Arith.And, q, Bit(tie, I64))));
        }

        // Compute floor or nearest-even n/D for a pair, or return null if D exceeds u64 or the biased sum exceeds u128.
        // An even multiple of D removes the sign without changing parity. For rounding, add floor(D/2) too. With even D, ties then leave zero remainder.
        Number? ByPair(Number n, Range of, BigInteger d, bool floor) {
            var twice = of.Low < 0 ? (-of.Low + 2 * d - 1) / (2 * d) : 0;
            var add = 2 * twice * d + (floor ? 0 : d / 2);
            if (d > ulong.MaxValue || of.High + add > UInt128.MaxValue) return null;
            var sum = Op(Arith.Add, As(n.Low, U128), add);
            var u = Emit(v => new Prove(v, sum, 0, of.High + add, false), "above", U128);
            var q = Op(Arith.Div, u, d);
            if (!floor && d.IsEven) {
                var tie = Test(Cmp.Eq, As(u, U64), Op(Arith.Mul, As(q, U64), d));  // Remainder < d <= u64::MAX, so low 64 bits suffice.
                q = Op(Arith.Xor, q, As(Op(Arith.And, As(q, U64), Bit(tie, U64)), U128));
            }
            return new(As(Op(Arith.Sub, q, 2 * twice), I128));
        }

        Number Quotient(Number n, Number d, BigInteger? divisor, BigInteger most, bool floor) {
            var neg = BelowZero(n);
            if (divisor is null) {
                var other = BelowZero(d);
                d = Magnitude(d, other);
                var (quot, rem) = Divide(Magnitude(n, neg), d, null, most);
                return Rounded(quot, rem, Test(Cmp.Ne, neg, other));
            }
            if (divisor == 1) return n;
            var (q, r) = Divide(Magnitude(n, neg), d, divisor, most);
            return Rounded(q, r, neg);

            Number Rounded(Number whole, Number rest, Value sign) {
                // Divisor may be 2^63 or 2^127, which appears negative in a signed type.
                Number Above0(Number n) => n.High is null ? new(As(n.Low, n.Bits == 64 ? U64 : U128)) : n;
                var (more, over) = (Above0(Sum(d, rest, true)), Above0(rest));
                var odd = Test(Cmp.Ne, Op(Arith.And, whole.Low, 1), Integer(whole.Low.Type, 0));
                var up = floor ? Op(Arith.And, sign, CompareNumbers(Cmp.Ne, rest, Num(0, rest.Bits)))
                    : Op(Arith.Or, CompareNumbers(Cmp.Gt, over, more), Op(Arith.And, odd, CompareNumbers(Cmp.Eq, over, more)));
                var rounded = SelectNumber(up, Sum(whole, Num(1, whole.Bits)), whole);
                return SelectNumber(sign, Negative(rounded), rounded);
            }
        }

        /// <summary>Lowers unsigned bit counts outside the native 32- and 64-bit widths and integer square roots outside 64 bits.</summary>
        Value OfAnyWidth(UnaryOp op, Value x) {
            var t = x.Type;
            Value Of(Value a) => Emit(v => new Pir.Unary(v, op, a), "t", a.Type);
            if (op == UnaryOp.Isqrt) {
                return t.Width == 128 ? As(FloorRoot(x), t) : As(Of(As(x, U64)), t, ConvertOp.Wrap);
            }
            if (t.Width < 32) {
                var word = As(x, PType.Of(Kind.U32));
                return As(op switch {
                    UnaryOp.Lzcnt => Op(Arith.Sub, Of(word), 32 - t.Width),
                    UnaryOp.Tzcnt => Of(Op(Arith.Or, word, BigInteger.One << t.Width)),  // Sentinel bit at width stops the count on zero.
                    UnaryOp.Popcount => Of(word),
                    UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Sqrt or UnaryOp.Isqrt or UnaryOp.Not or UnaryOp.Bswap or UnaryOp.Direction
                        => throw new UnreachableException($"`{op}` is not a bit count"),
                }, t, ConvertOp.Wrap);
            }
            var (low, high) = (As(x, U64, ConvertOp.Wrap), As(Op(Arith.Shr, x, 64), U64, ConvertOp.Wrap));
            if (op == UnaryOp.Popcount) {
                return As(Op(Arith.Add, Of(low), Of(high)), t);
            }
            var (first, then) = op == UnaryOp.Lzcnt ? (high, low) : (low, high);
            return As(Take(Test(Cmp.Eq, first, Integer(U64, 0)), Op(Arith.Add, Of(then), 64), Of(first)), t);
        }

        static bool Unsigned(Range bounds) => bounds.Low >= 0 && bounds.High <= UInt128.MaxValue;

        // Floor sqrt of a u128. Dropping 2k bits leaves 63 or 64; the upper estimate overshoots by at most 2^k, so one Newton
        // step leaves at most 1 to subtract and at most 2^64 (requiring u128 before narrowing).
        Value FloorRoot(Value square) {
            Value Unary(UnaryOp op, Value a) => Emit(v => new Pir.Unary(v, op, a), "root", U64);
            var high = As(Op(Arith.Shr, square, 64), U64);
            Value Large() {
                var count = Op(Arith.Shr, Op(Arith.Sub, Integer(U64, 65), Unary(UnaryOp.Lzcnt, high)), 1);
                var widened = As(count, U128);
                var k = Emit(v => new Prove(v, widened, 1, 32, false), "shift", U128);
                var twice = Op(Arith.Add, k, k);
                var cut = Emit(v => new Prove(v, twice, 2, 64, false), "cut", U128);
                var top = As(Op(Arith.Shr, square, cut), U64);
                var estimate = Op(Arith.Shl, As(Op(Arith.Add, Unary(UnaryOp.Isqrt, top), 1), U128), k);
                var upper = Emit(v => new Prove(v, estimate, 1, BigInteger.One << 64, false), "upper", U128);
                var mean = Op(Arith.Shr, Op(Arith.Add, upper, Op(Arith.Div, square, upper)), 1);
                var q = As(mean, U64, ConvertOp.Narrow);
                return Take(Test(Cmp.Gt, Wide(q, q), square), Op(Arith.Sub, q, 1), q);
            }
            return Chosen(Test(Cmp.Eq, high, Integer(U64, 0)), Ty.U64,
                () => [Unary(UnaryOp.Isqrt, As(square, U64))], () => [Large()], Answers.Mostly)[0];
        }

        // For q = rounded sqrt(floor(N/D)), only floor(N/D) = q(q+1) can reach the midpoint squared. At exactly 1/4 more, round to even.
        Number Root(Number n, BigInteger divisor, BigInteger most) {
            var (whole, rest) = divisor.IsOne ? (n, default) : Divide(n, Num(divisor, n.Bits), divisor, divisor);
            var square = As(Resize(whole, 128).Low, U128);
            if (most <= long.MaxValue) {
                var pair = square;
                square = Emit(v => new Prove(v, pair, 0, most, false), "square", U128);
            } else if (whole.High is not null && most > UInt128.MaxValue) {
                // Nonnegative: at least 2^128 when the high pair holds more than its low word (192 bits) or anything at all (256).
                var past = whole.Wider ? Test(Cmp.Ne, whole.High, Integer(I128, 0)) : Test(Cmp.Gt, whole.High, Integer(I128, ulong.MaxValue));
                square = Take(past, Integer(U128, UInt128.MaxValue), square);
            }
            var q = Emit(v => new Pir.Unary(v, UnaryOp.Sqrt, square), "root", I64);
            if (divisor.IsOne) return new(q);

            var fourth = Num(divisor / 4, rest.Bits);
            var more = CompareNumbers(Cmp.Gt, rest, fourth);
            if (divisor % 4 == 0) {
                var odd = Test(Cmp.Ne, Op(Arith.And, q, 1), Integer(I64, 0));
                more = Op(Arith.Or, more, Op(Arith.And, CompareNumbers(Cmp.Eq, rest, fourth), odd));
            }
            var word = As(q, U64);
            var edge = Wide(word, Op(Arith.Add, word, 1));
            var up = Op(Arith.And, Test(Cmp.Eq, square, edge), more);
            return new(Op(Arith.Add, q, Bit(up, I64), Mode.Sat));
        }

        Value End(Formula f, PType type, ConvertOp? conversion = null, Expr? divisor = null, bool root = false, Mode mode = Mode.Proved) {
            var t = type.Element;
            if (divisor is null && f.Op == Form.Vector && f.Parts.All(p => p.Lanes == 1)) {
                var elements = f.Parts.Select(p => End(p, t, conversion, root: root, mode: mode)).ToArray();
                return Emit(v => new Construct(v, elements), "vector", type);
            }
            BigInteger scale = t.IsFixed ? Fixed.Scale(t.Kind) : 1;
            var by = divisor is null ? null : divisor.Exact is { WholeLeaf: not null } whole ? whole : Formula.Stored(divisor);
            var step = f.To(root || by is { WholeLeaf: null } ? scale * scale : scale);
            var wrap = conversion == ConvertOp.Wrap;
            // In a multiply-add with an integer offset, only the offset's low bit affects tie breaking of the product.
            // Defer the add until after rounding to one word when both tie choices fit.
            if (!root && divisor is null && type == Ty.Unit64.Pir &&
                f is { Op: Form.Add or Form.Sub, A.Op: Form.Product, B.Op: Form.Read }
                && f.A.To(scale) == new Step(1, scale) && f.B.To(scale) == new Step(1, 1)
                && f.A.Bounds.Within(Formula.Times(Range.Of(I64), scale))) {
                var p = Resize(Numerators(f.A)[0], 128).Low;
                var add = One(f.B.Leaf!);
                var parity = Op(Arith.And, As(As(add, I64, ConvertOp.Raw), U64), 1);
                var word = RoundedPair(p, 62, false, false, parity);
                return Op(f.Op == Form.Add ? Arith.Add : Arith.Sub, As(word, type, ConvertOp.Raw), add, wrap ? Mode.Wrap : Mode.Proved);
            }
            // Adding a multiple of whole steps commutes with rounding except at exact half-way ties (D == 2), avoiding runtime division.
            // An integer is such a multiple too, unless it saturates before the sum does.
            if (t.IsFixed && !root && divisor is null && f.Op is Form.Add or Form.Sub
                && f.A is { Op: Form.Read, Leaf.Type.Pir: { } from } && f.B.Op == Form.Number
                && (from == type || f.A.WholeLeaf is not null && from.Lanes == type.Lanes && Formula.Times(f.A.Bounds, scale).Within(Range.Of(t)))) {
                var offset = f.B.To(scale);
                var rounded = offset.Round(f.B.Bounds.Low);
                if (offset.D != 2 && rounded >= Fixed.Least(t.Kind) && rounded <= Fixed.Max(t.Kind)) {
                    var op = f.Op == Form.Add ? Arith.Add : Arith.Sub;
                    return Op(op, As(One(f.A.Leaf), type, ConvertOp.Convert), Integer(t, rounded), wrap ? Mode.Wrap : Mode.Proved);
                }
            }
            var floor = conversion == ConvertOp.Floor;
            var shift = step.N.IsOne && step.D.IsPowerOfTwo ? (int)step.D.GetBitLength() - 1 : -1;
            var fast = !root && !wrap && divisor is null && t.IsFixed && (shift is > 0 and < 63 || shift == 63 && f.Bits > 64);
            var unsignedPair = root && step.D <= UInt128.MaxValue && f.Bits > 128 && Unsigned(Formula.Times(f.Bounds, step.N));
            var moduloPair = wrap && t.IsFixed && !root && divisor is null && shift is > 0 and < 63;
            // A nonnegative sum can use all 64 unsigned bits (including the sign bit) before shifting.
            var unsignedWord = !root && !wrap && !floor && divisor is null && t.Kind == Kind.Fixed64 && step.D.IsPowerOfTwo && step.D.GetBitLength() is > 1 and <= 64
                && f.EndBits(step) > 64 && f.Bounds.Low >= 0 && f.Bounds.High * step.N + step.D / 2 <= ulong.MaxValue;
            var terms = Numerators(f, fast && !unsignedWord, unsignedPair, unsignedWord ? 64 : moduloPair ? 128 : 0);
            var divisors = by is null ? null : Numerators(by);
            var bits = Size(f.EndBits(step));
            var most = BigInteger.Zero;
            if (by is not null) {
                var ends = Formula.Times(by.Bounds, step.D);
                bits = Math.Max(bits, Size(Formula.Width(ends)));
                most = BigInteger.Max(BigInteger.Abs(ends.Low), BigInteger.Abs(ends.High));
            }
            Value LaneEnd(int i) {
                var n = terms[i % terms.Length];
                Value FixedWord(Value word) {
                    if (!root && divisor is null && f.Rounded(scale, floor) is { IsEmpty: false } range && range.Within(Range.Of(t)) && word.Type == I64) {
                        var free = word;
                        word = Emit(v => new Prove(v, free, range.Low, range.High, false), "rounded", I64);
                    }
                    return t.Kind == Kind.Fixed32 ? As(As(word, PType.Fixed64, ConvertOp.Raw), t, ConvertOp.Narrow) : As(word, t, ConvertOp.Raw);
                }
                if (unsignedWord) {
                    var places = (int)step.D.GetBitLength() - 1;
                    var word = As(Scale(Resize(n, 64), step.N, 64).Low, U64);
                    var odd = Op(Arith.And, Op(Arith.Shr, word, places), 1);
                    return FixedWord(As(Op(Arith.Shr, Op(Arith.Add, Op(Arith.Add, word, step.D / 2 - 1), odd), places), I64));
                }
                if (moduloPair) return FixedWord(RoundedPair(Resize(n, 128).Low, shift, false, false));
                if (!root && divisor is null && !floor && t.IsFixed && shift is > 64 and < 127 && n.High is not null && !n.Wider) {
                    // Any nonzero discarded low word acts purely as a sticky bit for tie breaking.
                    return FixedWord(RoundedPair(n.High, shift - 64, !wrap && !f.Rounded(scale).Within(Range.Of(t)), false, sticky: n.Low));
                }
                if (fast && (bits <= 128 || n.Bits == 128 && f.Bits > 128)) {
                    var held = !f.Rounded(scale).Within(Range.Of(t));
                    if (n.Bits == 128 && (shift >= 32 || !held)) {
                        return FixedWord(RoundedPair(n.Low, shift, held, bits > 128));
                    }
                    return FixedWord(n.Bits == 128 ? MostlyWord(n.Low, shift, bits > 128, t) : WordShifted(n.Low, shift, bits == 64));
                }
                var constant = !root && divisors is null && !step.D.IsPowerOfTwo;
                var quick = constant ? ByFraction(n, f.Bounds, step, floor) : null;
                if (quick is null) n = Scale(n, step.N, unsignedPair ? 128 : bits);
                // An integer over 3 counts 65536/3 steps. Scaled first, it needs no division either.
                if (constant && !step.N.IsOne) quick ??= ByFraction(n, Formula.Times(f.Bounds, step.N), new(1, step.D), floor);
                if (constant && bits == 128) quick ??= ByPair(n, Formula.Times(f.Bounds, step.N), step.D, floor);
                Number result;
                if (quick is { } whole) result = whole;
                else if (root) result = Root(n, step.D, f.Bounds.High * step.N / step.D);
                else if (divisors is not null) result = Quotient(n, Scale(divisors[i % divisors.Length], step.D, bits), null, most, false);
                else if (step.D.IsPowerOfTwo) result = Shift(n, (int)step.D.GetBitLength() - 1, floor);
                else result = Quotient(n, Num(step.D, bits), step.D, step.D, floor);
                if (t.IsInt) {
                    if (mode == Mode.Sat) {
                        var limits = Range.Of(t);
                        if (result.High is not null || limits.High < Range.Of(result.Low.Type).High) {
                            var top = Num(limits.High, result.Bits);
                            result = SelectNumber(CompareNumbers(Cmp.Gt, result, top), top, result);
                        }
                        if (result.High is not null || limits.Low > Range.Of(result.Low.Type).Low) {
                            var bottom = Num(limits.Low, result.Bits);
                            result = SelectNumber(CompareNumbers(Cmp.Lt, result, bottom), bottom, result);
                        }
                    }
                    return As(Resize(result, t.Width).Low, t);
                }
                if (wrap) return FixedWord(Resize(result, 64).Low);
                if (result.High is not null) {
                    var small = Resize(result, 64).Low;
                    var held = Take(BelowZero(result), Integer(I64, Fixed.Least(t.Kind)), Integer(I64, Fixed.Max(t.Kind)));
                    var fits = Test(Cmp.Eq, result.High, As(Op(Arith.Shr, small, 63), I128));
                    if (result.Wider) fits = Op(Arith.And, fits, Test(Cmp.Eq, result.Mid!, As(Op(Arith.Shr, small, 63), U64)));
                    return FixedWord(Take(fits, small, held));
                }
                var known = !root && divisor is null && f.Rounded(scale).Within(Range.Of(t));
                return FixedWord(As(result.Low, I64, known ? ConvertOp.Wrap : ConvertOp.Narrow));
            }
            if (!type.IsVector) return LaneEnd(0);
            var lanes = Enumerable.Range(0, type.Lanes).Select(LaneEnd).ToArray();
            return Emit(v => new Construct(v, lanes), "vector", type);
        }

        // Fast path for 128-bit sums whose biased value usually fits in signed i64, falling back to the full shift on overflow.
        Value MostlyWord(Value pair, int shift, bool saturated, PType type) {
            var biased = Biased(pair, shift, Mode.Wrap);
            var word = As(biased, I64);
            // unit64 permits all 64-bit patterns; fixed64 excludes long.MinValue.
            var unit = type.Kind == Kind.Unit64;
            Value Held(Value raw) => unit ? raw : As(raw, PType.Fixed64, ConvertOp.Raw);
            return Chosen(Test(Cmp.Eq, As(Op(Arith.Shr, biased, 64), I64), Op(Arith.Shr, word, 63)), unit ? Ty.I64 : Ty.Fixed64, () => [Held(Op(Arith.Shr, word, shift))], () => {
                var cut = As(Op(Arith.Shr, biased, shift), I64, ConvertOp.Narrow);
                // Bias addition can wrap a saturated pair past i128::MAX; clamp back to long.MaxValue.
                return [Held(saturated ? Take(Test(Cmp.Lt, biased, pair), Integer(I64, long.MaxValue), cut) : cut)];
            }, Answers.Mostly)[0];
        }

        Value RoundedPair(Value pair, int shift, bool held, bool saturate, Value? parity = null, Value? sticky = null) =>
            // Signed overflow when biasing i128 already puts the shifted result above the positive limit.
            As(Op(Arith.Shr, Biased(pair, shift, saturate ? Mode.Sat : Mode.Wrap, parity, sticky), shift), I64, held ? ConvertOp.Narrow : ConvertOp.Wrap);

        Value Biased(Value pair, int shift, Mode mode, Value? parity = null, Value? sticky = null) {
            var bottom = As(pair, U64);
            var odd = sticky is null ? Op(Arith.And, Op(Arith.Shr, bottom, shift), 1)
                : Bit(Test(Cmp.Ne, Op(Arith.Or, sticky, Op(Arith.And, bottom, 1L << shift)), Integer(U64, 0)), U64);
            if (parity is not null) odd = Op(Arith.Xor, odd, parity);
            return Op(Arith.Add, pair, As(Op(Arith.Add, odd, (1L << (shift - 1)) - 1), I128), mode);
        }
    }
}
