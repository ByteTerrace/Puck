using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Lowering {
    sealed partial class Body {
        // An integer held in one value of 64 or 128 bits, or past 128 bits in unsigned words, the lowest first. The top word is read as signed,
        // unless the number is known not to be negative: then it may use all bits of that word.
        readonly record struct Number(Value Low, Value[]? Upper = null, bool Nonnegative = false) {
            public bool Multi => Upper is not null;
            public int Bits => Upper is null ? Low.Type.Width : 64 * (Upper.Length + 1);
            public Value[] Words => Upper is null ? [Low] : [Low, .. Upper];
            public Value Top => Upper is null ? Low : Upper[^1];
            public static Number Of(Value[] words, bool nonnegative = false) => words.Length == 1 ? new(words[0]) : new(words[0], words[1..], nonnegative);
        }
        static readonly PType I64 = PType.Of(Kind.I64), U64 = PType.Of(Kind.U64),
            I128 = PType.Of(Kind.I128), U128 = PType.Of(Kind.U128);

        Value Integer(PType t, BigInteger n) => Constant(t, Literals.Bits(t, n));
        /// <summary>Whether <paramref name="v"/> is the constant zero of its type.</summary>
        bool IsZero(Value v) => v.Type is { IsVector: false, IsFloat: false } && v == Integer(v.Type, 0);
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
        // Longer than a sum in a comparison is only the product that `sat` looks at.
        static int Size(int bits) => bits <= 64 ? 64 : bits <= 128 ? 128 : bits <= 192 ? 192 : bits <= MostBits ? MostBits : bits <= MostBits + 64 ? MostBits + 64 : bits <= 2 * MostBits ? 2 * MostBits
            : throw new UnreachableException($"a formula of {bits} bits passed the checker's limit");
        Number Num(BigInteger n, int bits) => bits > 128 ? Number.Of([.. Enumerable.Range(0, Size(bits) / 64).Select(i => Integer(U64, n >> 64 * i & ulong.MaxValue))])
            : new(Integer(bits > 64 ? I128 : I64, n));

        /// <summary>Returns the fill word above a value: all sign bits if signed, zero if unsigned.</summary>
        Value Fill(Value v) => v.Type.Kind is Kind.U64 or Kind.U128 ? Integer(U64, 0) : As(Op(Arith.Shr, v, v.Type.Width - 1), U64);
        /// <summary>Returns the unsigned words of a number and whether its top word is signed.</summary>
        (Value[] Words, bool Signed) Unsigned(Number x) => x.Multi ? (x.Words, !x.Nonnegative)
            : x.Low.Type.Width == 64 ? ([As(x.Low, U64)], x.Low.Type.Kind != Kind.U64)
            : ([As(x.Low, U64), As(Op(Arith.Shr, x.Low, 64), U64)], x.Low.Type.Kind != Kind.U128);
        Number Resize(Number x, int bits) {
            if (Size(bits) == x.Bits) return x;
            if (bits <= 64) return new(As(x.Low, I64));
            if (bits <= 128) return new(x.Multi ? Op(Arith.Or, As(x.Low, I128), Op(Arith.Shl, As(x.Upper![0], I128), 64)) : As(x.Low, I128));
            var k = Size(bits) / 64;
            var (words, signed) = Unsigned(x);
            if (words.Length >= k) return Number.Of(words[..k], x.Nonnegative);
            var fill = !signed ? Integer(U64, 0) : x.Multi ? As(Op(Arith.Shr, As(x.Top, I64), 63), U64) : Fill(x.Low);
            return Number.Of([.. words, .. Enumerable.Repeat(fill, k - words.Length)], x.Nonnegative);
        }

        Number Sum(Number a, Number b, bool sub = false, Mode mode = Mode.Wrap) {
            var op = sub ? Arith.Sub : Arith.Add;
            // Of a u128 and an i128 only the low 128 bits are asked for, which are the same for both.
            if (!a.Multi && !b.Multi) return new(Op(op, a.Low, As(b.Low, a.Low.Type), mode));
            // A carry chain over the words, which Flags passes from one to the next in CF.
            var bits = Math.Max(a.Bits, b.Bits);
            var (x, y) = (Resize(a, bits).Words, Resize(b, bits).Words);
            return Number.Of(Chain(x, y, sub));
        }

        /// <summary>Adds or subtracts equal-length word lists from lowest word up; <see langword="null"/> entries are zero and skipped below the first nonzero word.</summary>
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
                // The fault planted here loses the carry that the second word gives the third.
                Add(new Carry(word, next, sub, x[i] ?? Integer(U64, 0), y[i] ?? Integer(U64, 0), i == 2 && Plants.Has(Plants.CarryLost) ? Constant(PType.Bool, 0) : carry));
                (carry, words[i]) = (next, word);
            }
            return words;
        }

        /// <param name="signs">Whether each factor can be negative.</param>
        Number Product(Number a, Number b, int bits, (bool A, bool B) signs) {
            if (bits <= 128) {
                if (bits > 64 && a.Bits == 64 && b.Bits == 64 && a.Low.Type == b.Low.Type) return new(Wide(a.Low, b.Low));
                return new(Op(Arith.Mul, Resize(a, bits).Low, Resize(b, bits).Low));
            }
            if (a.Bits == 64 && b.Bits == 64 && a.Low.Type == b.Low.Type) return Resize(new(Wide(a.Low, b.Low)), bits);
            // The product modulo 2^(64k), where k words hold it, from the products of single words. A signed operand's top word is signed and the
            // words below it unsigned. Two signed top words make one signed product. A signed top word s beside an unsigned word u produces
            // U(s)u less 2^64 u when s < 0, so u is subtracted one word up under s's sign.
            var (x, xs) = Unsigned(a);
            var (y, ys) = Unsigned(b);
            (xs, ys) = (xs && signs.A, ys && signs.B);
            var k = Math.Min(Size(bits) / 64, x.Length + y.Length);
            var (xTop, yTop) = (xs && x.Length <= k ? x.Length - 1 : -1, ys && y.Length <= k ? y.Length - 1 : -1);
            (x, y) = (x.Length > k ? x[..k] : x, y.Length > k ? y[..k] : y);
            Value Sign(Value[] words) => As(Op(Arith.Shr, As(words[^1], I64), 63), U64);
            var less = new List<(Value Word, int At)>();
            // Of a product for the top word, only the low half counts. These have no carry, and come first, since imul destroys the one of a chain.
            Value? top = null;
            // The other products take two words each. Those of one layer do not overlap, so one chain adds a whole layer.
            var layers = new List<(int I, int J)?[]>();
            for (var at = 0; at < k; at++) {
                for (var i = 0; i < x.Length; i++) {
                    if (at - i is not (>= 0 and var j) || j >= y.Length) continue;
                    // A word that is the number zero, as above a narrower factor, adds nothing.
                    if (IsZero(x[i]) || IsZero(y[j]) || Plants.Has(Plants.WordSkipped) && i == x.Length - 1 && j == 0) continue;
                    if (at == k - 1) {
                        var low = Op(Arith.Mul, x[i], y[j]);
                        top = top is null ? low : Op(Arith.Add, top, low);
                        continue;
                    }
                    if (layers.Find(l => l[at] is null && (at == 0 || l[at - 1] is null)) is not { } layer) layers.Add(layer = new (int, int)?[k]);
                    layer[at] = (i, j);
                }
            }
            var acc = new Value?[k];
            foreach (var layer in layers) {
                Value? high = null;
                var carry = Constant(PType.Bool, 0);
                var carried = false;
                for (var at = 0; at < k; at++) {
                    var word = high;
                    high = null;
                    if (layer[at] is var (i, j)) {
                        var both = i == xTop && j == yTop;
                        var product = both ? Wide(As(x[i], I64), As(y[j], I64)) : Wide(x[i], y[j]);
                        (word, high) = (As(product, U64), As(Op(Arith.Shr, product, 64), U64));
                        if (!both && j == yTop) less.Add((Op(Arith.And, x[i], Sign(y)), at + 1));
                        if (!both && i == xTop) less.Add((Op(Arith.And, y[j], Sign(x)), at + 1));
                    } else if (at == k - 1 && word is null) {
                        (word, top) = (top, null);
                    }
                    if (acc[at] is not { } before) {
                        if (!carried) {
                            acc[at] = word;
                            continue;
                        }
                        before = Integer(U64, 0);
                    } else if (word is null && !carried) {
                        continue;
                    }
                    var (sum, next) = (new Value(Fresh("word"), U64), new Value(Fresh("carry"), PType.Bool));
                    Add(new Carry(sum, next, false, before, word ?? Integer(U64, 0), carry));
                    (acc[at], carry, carried) = (sum, next, true);
                }
            }
            if (top is not null) acc[k - 1] = acc[k - 1] is { } most ? Op(Arith.Add, most, top) : top;
            Value[] whole = [.. acc.Select(w => w ?? Integer(U64, 0))];
            foreach (var (word, at) in less.Where(l => l.At < k)) {
                whole = [.. whole[..at], .. Chain(whole[at..], [word, .. new Value?[k - at - 1]], true)];
            }
            // Without a sign the top word may use all its bits, which a value of 128 bits could not say.
            if (!xs && !ys && k <= 2 && bits > 128) whole = [.. whole, Integer(U64, 0)];
            var made = whole.Length <= 2 ? new(Op(Arith.Or, As(whole[0], I128), Op(Arith.Shl, As(whole[1], I128), 64))) : Number.Of(whole, !xs && !ys);
            return Resize(made, bits);
        }

        Number Scale(Number a, BigInteger n, int bits) {
            if (n.IsOne) return Resize(a, bits);
            if (n.IsPowerOfTwo && bits <= 128 && n.GetBitLength() <= bits) return new(Op(Arith.Shl, Resize(a, bits).Low, (int)n.GetBitLength() - 1));
            // Shifting a 128-bit value left by 64..191 bits leaves zero in the low word, when the whole fits 192 bits.
            if (n.IsPowerOfTwo && Size(bits) == 192 && n.GetBitLength() is > 64 and <= 192) {
                var pair = Op(Arith.Shl, Resize(a, 128).Low, (int)n.GetBitLength() - 65);
                return Number.Of([Integer(U64, 0), As(pair, U64), As(Op(Arith.Shr, pair, 64), U64)]);
            }
            return Product(a, Num(n, (int)n.GetBitLength() + 1), bits, (!a.Nonnegative, n.Sign < 0));
        }

        /// <param name="signs">Whether each number can be negative. One that cannot may use all bits of its top word.</param>
        Value CompareNumbers(Cmp op, Number a, Number b, (bool A, bool B)? signs = null) {
            if (!a.Multi && !b.Multi) return Test(op, a.Low, b.Low);
            var bits = Math.Max(a.Bits, b.Bits);
            var (x, y) = (Resize(a, bits).Words, Resize(b, bits).Words);
            if (op is Cmp.Eq or Cmp.Ne) {
                var differences = x.Zip(y, (p, q) => Op(Arith.Xor, p, q)).Aggregate((p, q) => Op(Arith.Or, p, q));
                // Equal words are different numbers if they are read with a sign on one side alone, and it is set.
                if (signs is (true, false) or (false, true)) differences = Op(Arith.Or, differences, Op(Arith.Shr, signs.Value.A ? x[^1] : y[^1], 63));
                return Test(op, differences, Integer(U64, 0));
            }
            // a > b is b < a, and a >= b is not a < b.
            var (xs, ys) = signs ?? (true, true);
            if (op is Cmp.Gt or Cmp.Le) (x, y, xs, ys) = (y, x, ys, xs);
            if (xs && ys) {
                // With the sign bits flipped, signed numbers are in the order of unsigned ones.
                var sign = Integer(U64, BigInteger.One << 63);
                (x[^1], y[^1]) = (Op(Arith.Xor, x[^1], sign), Op(Arith.Xor, y[^1], sign));
            }
            // The smaller number needs a borrow past the top word when the other one is taken from it.
            var borrow = Constant(PType.Bool, 0);
            for (var i = 0; i < x.Length; i++) {
                var next = new Value(Fresh("borrow"), PType.Bool);
                Add(new Carry(new Value(Fresh("word"), U64), next, true, x[i], y[i], borrow));
                borrow = next;
            }
            // A negative number is less than any without a sign, and its words are those of a very large one.
            if (xs != ys) {
                var below = Test(Cmp.Lt, As(xs ? x[^1] : y[^1], I64), Integer(I64, 0));
                borrow = xs ? Op(Arith.Or, below, borrow) : Op(Arith.And, borrow, Test(Cmp.Eq, below, Constant(PType.Bool, 0)));
            }
            return op is Cmp.Lt or Cmp.Gt ? borrow : Test(Cmp.Eq, borrow, Constant(PType.Bool, 0));
        }
        Number SelectNumber(Value p, Number a, Number b) {
            if (!a.Multi && !b.Multi) return new(Take(p, a.Low, b.Low));
            var bits = Math.Max(a.Bits, b.Bits);
            var (x, y) = (Resize(a, bits).Words, Resize(b, bits).Words);
            return Number.Of([.. x.Zip(y, (u, v) => Take(p, u, v))], a.Nonnegative && b.Nonnegative);
        }
        Number Negative(Number a) => Sum(Num(0, a.Bits), a, true);
        Number Magnitude(Number a, Value negative) => SelectNumber(negative, Negative(a), a);
        Value BelowZero(Number a) => a.Multi ? Test(Cmp.Lt, As(a.Top, I64), Integer(I64, 0)) : Test(Cmp.Lt, a.Low, Integer(a.Low.Type, 0));
        /// <summary>Returns whether a number lies outside the signed range of <paramref name="low"/> (any upper word differs from the sign extension of <paramref name="low"/>).</summary>
        Value Outside(Number a, Value low) => a.Upper!.Select(w => Test(Cmp.Ne, w, Fill(low))).Aggregate((p, q) => Op(Arith.Or, p, q));

        /// <summary>The bits of a range, without one for the sign if it needs <see cref="MostBits"/> or more and no number of it is negative.</summary>
        static int BitsOf(StepRange r) => r.Low >= 0 && r.Width > MostBits ? r.Width - 1 : r.Width;
        static int BitsOf(Formula f) => f.Op == Form.Product || f.Parts.Length == 0 ? BitsOf(f.Bounds) : Math.Max(BitsOf(f.Bounds), f.Parts.Max(p => BitsOf(p.In(f.Unit))));

        // The numbers of a formula. One that is worked out exactly, and not only in its low bits, says whether it can be negative.
        Number[] Numerators(Formula f, bool finalAdd = false, bool unsignedPair = false, int modulo = 0) =>
            [.. Worked(f, finalAdd, unsignedPair, modulo).Select(n => n.Multi && modulo == 0 ? n with { Nonnegative = f.Bounds.Low >= 0 } : n)];

        // Evaluate a whole vector at once so broadcasts, calls, and guarded branches run once.
        Number[] Worked(Formula f, bool finalAdd, bool unsignedPair, int modulo) {
            // A nonnegative final sum may use all 128 bits when read unsigned by its consumer.
            var bits = unsignedPair && f.Op is Form.Add or Form.Sub ? 128 : Size(BitsOf(f));
            // When only the low `modulo` bits are needed, sums and products truncate inputs to that width.
            var truncate = modulo > 0 && bits > modulo && f.Op is Form.Add or Form.Sub or Form.Product;
            if (truncate) bits = modulo;
            if (finalAdd && bits > 128 && f is { Op: Form.Add or Form.Sub, Lanes: 1,
                    A: { Op: Form.Add or Form.Sub, A.Op: Form.Add or Form.Sub } }
                && Balanced(f) is { } sum) return [sum];
            switch (f.Op) {
                case Form.Number: return [Num(f.Bounds.Low, bits)];
                case Form.Read when f.Leaf!.Type == Ty.Limbs:
                    return [Resize(Number.Of(Eval(f.Leaf)), bits)];
                case Form.Read when f.Leaf!.Type.Pir is { IsWide: true }:
                    return [Number.Of(Eval(f.Leaf))];
                case Form.Read: {
                    var x = One(f.Leaf!);
                    Number Raw(Value v) {
                        // An integer that i64 holds reads as one; a wider one, which a comparison past 128 bits may read, keeps its own type.
                        if (v.Type.IsInt) return f.Bounds.Fits(I64) ? new(As(v, I64, v.Type.Width < 64 ? ConvertOp.Convert : ConvertOp.Wrap))
                            : v.Type.Width < 64 ? new(As(v, I64, ConvertOp.Convert))
                            : new(v.Type.Width > 64 && f.Bounds.Fits(U64) ? As(v, U64) : v);
                        if (v.Type.Kind == Kind.Fixed32) v = As(v, PType.Fixed64, ConvertOp.Convert);
                        return new(As(v, I64, ConvertOp.Raw));
                    }
                    return x.Type.IsVector ? [.. Enumerable.Range(0, x.Type.Lanes).Select(i => Raw(Lane(x, i)))] : [Raw(x)];
                }
                case Form.Product: {
                    var (left, right) = Heavier(f, part => Numerators(part, modulo: truncate ? modulo : 0));
                    // A nonnegative word has a zero high half, so its high half times the other low half vanishes.
                    Number Widened(Number n, Formula of) => bits == 128 && n.Bits == 64 && left[0].Bits + right[0].Bits > 128 && of.Bounds.Low >= 0 ? new(As(As(n.Low, U64), I128)) : n;
                    return Pairs(left, right, (a, b) =>
                        f.A.Zero || f.B.Zero ? Num(0, bits) : f.A.Op == Form.Number ? Resize(f.A.Bounds.Low < 0 ? Negative(Resize(b, bits)) : b, bits)
                        : f.B.Op == Form.Number ? Resize(f.B.Bounds.Low < 0 ? Negative(Resize(a, bits)) : a, bits)
                        : Product(Widened(a, f.A), Widened(b, f.B), bits, (f.A.Bounds.Low < 0, f.B.Bounds.Low < 0)));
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
                    var each = bits > 128 ? Size(bits) / 64 : 1;
                    return [.. Enumerable.Range(0, lanes).Select(i => Number.Of(words[(each * i)..(each * i + each)]))];
                }
                case Form.Add or Form.Sub or Form.Min or Form.Max:
                    break;
                default:
                    throw new UnreachableException($"`{f.Op}` names no form");
            }
            // Only the final add or subtract may saturate to i128. Overflow still selects the same endpoint after the shift.
            var overflow = finalAdd && bits > 128 && f.Op is Form.Add or Form.Sub
                && f.A.In(f.Unit).Width <= 128 && f.B.In(f.Unit).Width <= 128;
            if (overflow) bits = 128;
            var (first, second) = Heavier(f, Aligned);
            return Pairs(first, second, (a, b) => f.Op is Form.Add or Form.Sub
                ? Sum(a, b, f.Op == Form.Sub, overflow ? Mode.Sat : Mode.Wrap)
                : SelectNumber(CompareNumbers(f.Op == Form.Min ? Cmp.Lt : Cmp.Gt, a, b, (f.A.Bounds.Low < 0, f.B.Bounds.Low < 0)), a, b));

            Number[] Aligned(Formula part) => [.. Numerators(part, modulo: truncate ? modulo : 0).Select(n => Scale(n, part.Count(f.Unit), bits))];
        }

        /// <summary>
        /// Evaluates both operands of <paramref name="f"/>, computing the one needing more registers first (Sethi and Ullman, 1970)
        /// so the other's words require no register while it runs. Ties keep source order. Applied only when every leaf is eager;
        /// leaves that load or store (kept views, memory reads) keep source order.
        /// </summary>
        static (Number[] A, Number[] B) Heavier(Formula f, Func<Formula, Number[]> made) {
            if (Need(f.B) <= Need(f.A) || !Pure(f.A) || !Pure(f.B)) {
                var a = made(f.A);
                return (a, made(f.B));
            }
            var b = made(f.B);
            return (made(f.A), b);
        }
        static int Need(Formula f) {
            if (f.Op == Form.Number) return 0;
            if (!f.Parts.Any()) return 1;
            var needs = f.Parts.Select(Need).OrderDescending().ToArray();
            return Math.Max(1, needs.Select((n, i) => n + i).Max());
        }
        static bool Pure(Formula f) => (f.Leaf?.Eager ?? true) && f.Parts.All(Pure);

        // Split a four-term sum into two signed i128 pairs. Two full-width unit products can exceed i128 by 1 (MIN * MIN twice);
        // shift a bias between pairs if needed. Only the final addition or subtraction saturates.
        Number? Balanced(Formula f) {
            var (left, c, d) = (f.A.A, f.A.B, f.B);
            var subtract = f.A.Op == Form.Sub;
            var difference = f.Op != f.A.Op;
            var x = left.In(f.Unit);
            var y = StepRange.Arith(difference ? Arith.Sub : Arith.Add, c.In(f.Unit), d.In(f.Unit));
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
                && x.A.A.In(unit).Width <= 64 && x.A.B.In(unit).Width <= 64) {
                Value Word(Formula f) => Scale(Numerators(f)[0], f.Count(unit), 64).Low;
                var (a, b, r) = (Word(x.A.A), Word(x.A.B), Word(y));
                var gap = Op(Arith.Sub, Op(Arith.Max, a, b), Op(Arith.Min, a, b));
                var outside = Test(Cmp.Gt, As(gap, U64), As(r, U64));
                if (y.Bounds.Low < 0) outside = Op(Arith.Or, Test(Cmp.Lt, r, Integer(I64, 0)), outside);
                return c.Op == Cmp.Gt ? outside : Test(Cmp.Eq, outside, Integer(PType.Bool, 0));
            }
            var bits = Size(Math.Max(BitsOf(x.In(unit)), BitsOf(y.In(unit))));
            if (bits > 128 && Unsigned(x.In(unit)) && Unsigned(y.In(unit))) {
                Value Pair(Formula f) => As(Scale(Numerators(f, unsignedPair: true)[0], f.Count(unit), 128).Low, U128);
                return Test(c.Op, Pair(x), Pair(y));
            }
            // Rewrite `a` vs `b * 2^s` as an arithmetic shift of `a` to keep the comparison within 64 bits.
            var (one, many, op) = x.Count(unit).IsOne ? (x, y, c.Op) : (y, x, c.Op.Mirrored);
            if (bits > 64 && op is not (Cmp.Eq or Cmp.Ne) && one.Count(unit).IsOne && many.Count(unit) is { IsPowerOfTwo: true } count && count.GetBitLength() is > 1 and < 64
                && one.Bits <= 64 && many.Bits <= 64 && one.Bounds.Fits(I64) && many.Bounds.Fits(I64) && (op is Cmp.Lt or Cmp.Ge || one.Bounds.Low > long.MinValue)) {
                var (first, second) = (Resize(Numerators(x)[0], 64).Low, Resize(Numerators(y)[0], 64).Low);  // Evaluate in source order.
                var (a, b) = ReferenceEquals(one, x) ? (first, second) : (second, first);
                // `a > b * 2^s` is equivalent to `a - 1 >= b * 2^s`, and likewise for `<=`.
                return Test(op switch { Cmp.Gt => Cmp.Ge, Cmp.Le => Cmp.Lt, Cmp.Lt or Cmp.Ge => op, Cmp.Eq or Cmp.Ne => throw new UnreachableException("an equality is not shifted") }, Op(Arith.Shr, op is Cmp.Gt or Cmp.Le ? Op(Arith.Sub, a, 1) : a, (int)count.GetBitLength() - 1), b);
            }
            Number Of(Formula f) => Scale(Numerators(f)[0], f.Count(unit), bits);
            return CompareNumbers(c.Op, Of(x), Of(y), (x.Bounds.Low < 0, y.Bounds.Low < 0));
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
            if (!n.Multi) {
                var type = n.Bits == 64 ? U64 : U128;
                var (q, r) = Of(As(n.Low, type), By(type, (BigInteger.One << type.Width) - 1));
                return (new(As(q, n.Low.Type)), new(As(r, n.Low.Type)));
            }
            var words = n.Words;
            var k = words.Length;
            if (most <= ulong.MaxValue) {
                // By one word: the top two words first, as a pair whose quotient may take two words, then each word below with the
                // remainder carried into it (Knuth, TAOCP vol. 2, §4.3.1, exercise 16).
                var b = By(U128, ulong.MaxValue);
                var (top, over) = Of(Op(Arith.Or, As(words[k - 2], U128), Op(Arith.Shl, As(words[k - 1], U128), 64)), b);
                var quotient = new Value[k];
                (quotient[k - 2], quotient[k - 1]) = (As(top, U64), As(Op(Arith.Shr, top, 64), U64));
                for (var i = k - 3; i >= 0; i--) {
                    var (part, rest) = Of(Op(Arith.Or, Op(Arith.Shl, over, 64), As(words[i], U128)), b);
                    (quotient[i], over) = (As(part, U64), rest);
                }
                return (Number.Of(quotient), Number.Of([As(over, U64), .. Enumerable.Repeat(Integer(U64, 0), k - 1)]));
            }
            var work = new Variable("division", Ty.I64, VariableKind.Local, default);
            var bits = n.Bits;
            now[work] = [.. words, .. Num(0, bits).Words];
            (Number, Number) Read() {
                var w = now[work];
                return (Number.Of(w[..k]), Number.Of(w[k..]));
            }
            Number One(Value bit) => Number.Of([bit, .. Enumerable.Repeat(Integer(U64, 0), k - 1)]);
            Loop([work], bits, _ => { }, () => {
                var (q, r) = Read();
                var moved = Sum(Sum(r, r), One(Bit(BelowZero(q), U64)));
                // Twice the remainder passes the top word if the remainder has its highest bit.
                var enough = Op(Arith.Or, BelowZero(r), CompareNumbers(Cmp.Ge, moved, d, (false, false)));
                var next = Sum(Sum(q, q), One(Bit(enough, U64)));
                now[work] = [.. next.Words, .. SelectNumber(enough, Sum(moved, d, true), moved).Words];
            }, false, null);
            var answer = Read();
            now.Remove(work);
            return answer;
        }

        Number Shift(Number n, int shift, bool floor) {
            if (shift == 0) return n;
            if (!floor) {
                var word = !n.Multi ? n.Low : n.Words[shift / 64];
                var odd = Op(Arith.And, Op(Arith.Shr, word, !n.Multi ? shift : shift % 64), 1);
                n = Sum(Sum(n, Num((BigInteger.One << (shift - 1)) - 1, n.Bits)), Resize(new(As(odd, I64)), n.Bits));
            }
            if (!n.Multi) return new(Op(Arith.Shr, n.Low, shift));
            // Words move down by whole words, then each takes the bits of the one above; the top shifts in its sign.
            var (words, by) = (n.Words[(shift / 64)..], shift % 64);
            var top = As(words[^1], I64);
            var moved = new Value[words.Length];
            for (var i = 0; i < words.Length; i++) {
                var here = by == 0 ? words[i] : i == words.Length - 1 ? As(Op(Arith.Shr, top, by), U64) : Op(Arith.Shr, words[i], by);
                moved[i] = by == 0 || i == words.Length - 1 ? here : Op(Arith.Or, here, Op(Arith.Shl, i + 1 == words.Length - 1 ? As(top, U64) : words[i + 1], 64 - by));
            }
            return moved.Length switch {
                1 => new(As(moved[0], I64)),
                2 => new(Op(Arith.Or, As(moved[0], I128), Op(Arith.Shl, As(As(moved[1], I64), I128), 64))),
                _ => Number.Of(moved),
            };
        }

        // Compute floor or nearest-even n*N/D for N < D, or return null. For 0 <= n - least < 2^64 use N/D rounded up to 64 or 128 fractional bits
        // (Granlund and Montgomery, "Division by Invariant Integers using Multiplication", 1994). In units of 2^-64 the upward error
        // is below span + 2, or below 3 with 128 bits (one extra unit offsets truncation). The chosen threshold is below 2^64/(2D),
        // a lower bound on the distance of a nonintegral result from an integer in these units. With even D and half added, a smaller low word means a tie.
        Number? ByFraction(Number n, StepRange of, Step step, bool floor) {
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
        Number? ByPair(Number n, StepRange of, BigInteger d, bool floor) {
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
                Number Above0(Number n) => !n.Multi ? new(As(n.Low, n.Bits == 64 ? U64 : U128)) : n;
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

        static bool Unsigned(StepRange bounds) => bounds.Low >= 0 && bounds.High <= UInt128.MaxValue;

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
            } else if (whole.Multi && most > UInt128.MaxValue) {
                // Nonnegative: past 2^128 when any word above the second is nonzero.
                var past = whole.Words[2..].Select(w => Test(Cmp.Ne, w, Integer(U64, 0))).Aggregate((p, q) => Op(Arith.Or, p, q));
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
                && f.A.At(scale).Within(Range.Of(I64))) {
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
                && (from == type || f.A.WholeLeaf is not null && from.Lanes == type.Lanes && f.A.At(scale).Within(Range.Of(t)))) {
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
            var unsignedPair = root && step.D <= UInt128.MaxValue && f.Bits > 128 && Unsigned(f.Bounds.Times(step.N));
            var moduloPair = wrap && t.IsFixed && !root && divisor is null && shift is > 0 and < 63;
            // A nonnegative sum can use all 64 unsigned bits (including the sign bit) before shifting.
            var unsignedWord = !root && !wrap && !floor && divisor is null && t.Kind == Kind.Fixed64 && step.D.IsPowerOfTwo && step.D.GetBitLength() is > 1 and <= 64
                && f.EndBits(step) > 64 && f.Bounds.Low >= 0 && f.Bounds.High * step.N + step.D / 2 <= ulong.MaxValue;
            var terms = Numerators(f, fast && !unsignedWord, unsignedPair, unsignedWord ? 64 : moduloPair ? 128 : 0);
            var divisors = by is null ? null : Numerators(by);
            var bits = Size(f.EndBits(step));
            var most = BigInteger.Zero;
            if (by is not null) {
                var ends = by.Bounds.Times(step.D);
                bits = Math.Max(bits, Size(ends.Width));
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
                if (!root && divisor is null && !floor && t.IsFixed && shift is > 64 and < 127 && n.Multi && n.Bits == 192) {
                    // Any nonzero discarded low word acts purely as a sticky bit for tie breaking.
                    var pair = Op(Arith.Or, As(n.Words[1], I128), Op(Arith.Shl, As(n.Words[2], I128), 64));
                    return FixedWord(RoundedPair(pair, shift - 64, !wrap && !f.Rounded(scale).Within(Range.Of(t)), false, sticky: n.Low));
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
                if (constant && !step.N.IsOne) quick ??= ByFraction(n, f.Bounds.Times(step.N), new(1, step.D), floor);
                if (constant && bits == 128) quick ??= ByPair(n, f.Bounds.Times(step.N), step.D, floor);
                Number result;
                if (quick is { } whole) result = whole;
                else if (root) result = Root(n, step.D, f.Bounds.High * step.N / step.D);
                else if (divisors is not null) result = Quotient(n, Scale(divisors[i % divisors.Length], step.D, bits), null, most, false);
                else if (step.D.IsPowerOfTwo) result = Shift(n, (int)step.D.GetBitLength() - 1, floor);
                else result = Quotient(n, Num(step.D, bits), step.D, step.D, floor);
                if (t.IsInt) {
                    if (mode == Mode.Sat) {
                        var limits = Range.Of(t);
                        if (result.Multi || limits.High < Range.Of(result.Low.Type).High) {
                            var top = Num(limits.High, result.Bits);
                            result = SelectNumber(CompareNumbers(Cmp.Gt, result, top), top, result);
                        }
                        if (result.Multi || limits.Low > Range.Of(result.Low.Type).Low) {
                            var bottom = Num(limits.Low, result.Bits);
                            result = SelectNumber(CompareNumbers(Cmp.Lt, result, bottom), bottom, result);
                        }
                    }
                    return As(Resize(result, t.Width).Low, t);
                }
                if (wrap) return FixedWord(Resize(result, 64).Low);
                if (result.Multi) {
                    var small = Resize(result, 64).Low;
                    var held = Take(BelowZero(result), Integer(I64, Fixed.Least(t.Kind)), Integer(I64, Fixed.Max(t.Kind)));
                    return FixedWord(Take(Outside(result, small), held, small));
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
