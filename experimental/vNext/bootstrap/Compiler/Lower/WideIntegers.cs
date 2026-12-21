using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Integers of 256 bits. PIR has no value of such a type: each is its four words, the lowest first, and every operation is made of those of 64 bits,
// with the Number of the exact formulas.
public sealed partial class Lowering {
    sealed partial class Body {
        const int WordBits = 64, WideBits = PType.WideWords * WordBits;

        static bool IsWide(Expr e) => e.Type.Pir is { IsWide: true };
        static bool IsSigned(Expr e) => e.Type.Pir!.IsSigned;

        /// <summary>The words of an integer of any width, extended to 256 bits by its sign if its type has one.</summary>
        Number Words(Expr e) {
            if (IsWide(e)) return Number.Of(Eval(e));
            var value = One(e);
            if (value.Type.Width < WordBits) value = As(value, value.Type.IsSigned ? I64 : U64, ConvertOp.Convert);
            return Resize(new(value), WideBits);
        }

        /// <summary>Returns the words of an expression that has 256 bits or is worked out from a number that has them, or null for any other.</summary>
        Value[]? WideValue(Expr e) => e switch {
            Literal when IsWide(e) => Num(e.Range.Low, WideBits).Words,
            Comparison c when IsWide(c.A) => [Compared(c)],
            Cast c when IsWide(c) || IsWide(c.A) => Converted(c),
            Apply a when IsWide(a.A) => Applied(a),
            Operate o when IsWide(o) => Operated(o).Words,
            Limit l when IsWide(l) => Least(Arith.Min, Least(Arith.Max, Words(l.X), Words(l.Low), IsSigned(l)), Words(l.High), IsSigned(l)).Words,
            _ => null,
        };

        Value Compared(Comparison c) {
            var signed = IsSigned(c.A) && !(c.A.Range.Low >= 0 && c.B.Range.Low >= 0);
            return CompareNumbers(c.Op, Words(c.A), Words(c.B), (signed, signed));
        }

        Number Least(Arith op, Number a, Number b, bool signed) => SelectNumber(CompareNumbers(op == Arith.Min ? Cmp.Lt : Cmp.Gt, a, b, (signed, signed)), a, b);

        Number Operated(Operate o) {
            var signed = IsSigned(o);
            if (o.Op is Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr) {
                var number = Words(o.A);
                return Shifted(o.Op, number, IsWide(o.B) ? Eval(o.B)[0] : As(One(o.B), U64, One(o.B).Type.Width < WordBits ? ConvertOp.Convert : ConvertOp.Wrap), o.B is Literal ? (int)o.B.Range.Low : null, signed);
            }
            var (a, b) = (Words(o.A), Words(o.B));
            var signs = (A: signed && o.A.Range.Low < 0, B: signed && o.B.Range.Low < 0);
            switch (o.Op) {
                case Arith.And or Arith.Or or Arith.Xor:
                    return Number.Of([.. a.Words.Zip(b.Words, (x, y) => Op(o.Op, x, y))]);
                case Arith.Min or Arith.Max:
                    return Least(o.Op, a, b, signs.A || signs.B);
                case Arith.Add or Arith.Sub when o.Mode == Mode.Sat:
                    return Saturated(o.Op == Arith.Sub, a, b, signed);
                case Arith.Add or Arith.Sub:
                    return Sum(a, b, o.Op == Arith.Sub);
                case Arith.Mul when o.Mode == Mode.Sat:
                    return SaturatedProduct(a, b, signed);
                case Arith.Mul:
                    return Product(a, b, WideBits, signs);
                case Arith.Div or Arith.Rem:
                    return Divided(o, a, b, signs);
                default:
                    throw new UnreachableException($"`{o.Op}` has no form of 256 bits");
            }
        }

        Number Divided(Operate o, Number a, Number b, (bool A, bool B) signs) {
            var (below, other) = (signs.A ? BelowZero(a) : null, signs.B ? BelowZero(b) : null);
            var (n, d) = (below is null ? a : Magnitude(a, below), other is null ? b : Magnitude(b, other));
            var most = BigInteger.Max(BigInteger.Abs(o.B.Range.Low), BigInteger.Abs(o.B.Range.High));
            var (quotient, rest) = Divide(n, d, o.B is Literal ? most : null, most);
            // The quotient rounds toward zero, and the remainder has the sign of the dividend.
            if (o.Op == Arith.Rem) return below is null ? rest : SelectNumber(below, Negative(rest), rest);
            var sign = below is null ? other : other is null ? below : Test(Cmp.Ne, below, other);
            return sign is null ? quotient : SelectNumber(sign, Negative(quotient), quotient);
        }

        /// <summary>The largest or the smallest number of the type.</summary>
        Number Limit(bool most, bool signed) => Num(most ? Int.MaxOf(signed ? Kind.I256 : Kind.U256) : Int.MinOf(signed ? Kind.I256 : Kind.U256), WideBits);

        /// <summary>Adds or subtracts, and stops at the ends of the type.</summary>
        Number Saturated(bool subtracts, Number a, Number b, bool signed) {
            var sum = Sum(a, b, subtracts);
            // Without a sign, a sum that is too large is less than each part, and a difference below zero is more than what it was taken from.
            if (!signed) return SelectNumber(CompareNumbers(subtracts ? Cmp.Gt : Cmp.Lt, sum, a, (false, false)), Limit(!subtracts, false), sum);
            // With one, it leaves the type if both parts pull the same way and the sum has the other sign.
            var pull = subtracts ? Op(Arith.Xor, a.Top, b.Top) : Op(Arith.Xor, Op(Arith.Xor, a.Top, b.Top), ulong.MaxValue);
            var over = Test(Cmp.Lt, As(Op(Arith.And, pull, Op(Arith.Xor, a.Top, sum.Top)), I64), Integer(I64, 0));
            return SelectNumber(over, SelectNumber(BelowZero(a), Limit(false, true), Limit(true, true)), sum);
        }

        Number SaturatedProduct(Number a, Number b, bool signed) {
            Value? sign = null;
            if (signed) {
                var (x, y) = (BelowZero(a), BelowZero(b));
                (a, b, sign) = (Magnitude(a, x), Magnitude(b, y), Test(Cmp.Ne, x, y));
            }
            // The whole product, of eight words.
            var product = Product(a, b, 2 * WideBits, (false, false)).Words;
            var (low, high) = (Number.Of(product[..PType.WideWords]), product[PType.WideWords..]);
            var over = Test(Cmp.Ne, high.Aggregate((p, q) => Op(Arith.Or, p, q)), Integer(U64, 0));
            if (sign is null) return SelectNumber(over, Limit(true, false), low);
            // The magnitude may be 2^255 if the product is negative, and is less if it is not.
            over = Op(Arith.Or, over, BelowZero(low));
            return SelectNumber(over, SelectNumber(sign, Limit(false, true), Limit(true, true)), SelectNumber(sign, Negative(low), low));
        }

        /// <summary>Shifts or rotates by <paramref name="count"/>, which is less than 256: first by whole words, then by bits.</summary>
        Number Shifted(Arith op, Number number, Value count, int? known, bool signed) {
            var (left, turns) = (op is Arith.Shl or Arith.Rotl, op is Arith.Rotl or Arith.Rotr);
            var words = number.Words;
            var n = words.Length;
            var fill = op == Arith.Shr && signed ? As(Op(Arith.Shr, As(words[^1], I64), WordBits - 1), U64) : Integer(U64, 0);
            // The word that lies `by` words behind word `i`, on the side that the bits come from.
            Value From(Value[] from, int i, int by) => (left ? i - by : i + by) is var k && turns ? from[(k + n) % n] : k >= 0 && k < n ? from[k] : left ? Integer(U64, 0) : fill;
            Value[] By(Value[] from, int by) => [.. Enumerable.Range(0, n).Select(i => From(from, i, by))];
            var (whole, back) = left ? (Arith.Shl, Arith.Shr) : (Arith.Shr, Arith.Shl);
            if (known is { } k0) {
                words = By(words, k0 / WordBits);
                if (k0 % WordBits is > 0 and var bits) {
                    words = [.. Enumerable.Range(0, n).Select(i => Op(Arith.Or, Op(whole, words[i], bits), Op(back, From(words, i, 1), WordBits - bits)))];
                }
                return Number.Of(words);
            }
            for (var by = 1; by < n; by *= 2) {
                var moves = Test(Cmp.Ne, Op(Arith.And, count, by * WordBits), Integer(U64, 0));
                var moved = By(words, by);
                words = [.. words.Select((w, i) => Take(moves, moved[i], w))];
            }
            Value InWord(Value bits) {
                var low = Op(Arith.And, bits, WordBits - 1);
                return Emit(v => new Prove(v, low, 0, WordBits - 1, false), "bits", U64);
            }
            var (rest, other) = (InWord(count), InWord(Op(Arith.Xor, count, WordBits - 1)));
            // Bits from the next word move by 64 - rest, which is no shift of a word if rest is 0: so by 1, and by 63 - rest.
            return Number.Of([.. Enumerable.Range(0, n).Select(i => Op(Arith.Or, Op(whole, words[i], rest), Op(back, Op(back, From(words, i, 1), 1), other)))]);
        }

        Value[] Applied(Apply a) {
            var x = Words(a.A);
            Value Of(Value w) => Emit(v => new Pir.Unary(v, a.Op, w), "t", w.Type);
            switch (a.Op) {
                case UnaryOp.Not: return [.. x.Words.Select(Of)];
                case UnaryOp.Neg: return Negative(x).Words;
                case UnaryOp.Abs: return Magnitude(x, BelowZero(x)).Words;
                case UnaryOp.Bswap: return [.. x.Words.Reverse().Select(Of)];
                case UnaryOp.Popcount: return Counted(x.Words.Select(Of).Aggregate((p, q) => Op(Arith.Add, p, q)), a.Type);
                case UnaryOp.Lzcnt or UnaryOp.Tzcnt: {
                    // The first word that is not zero decides, from the top or from the bottom.
                    var order = a.Op == UnaryOp.Lzcnt ? x.Words.Reverse().ToArray() : x.Words;
                    var count = Op(Arith.Add, Of(order[^1]), (order.Length - 1) * WordBits);
                    for (var i = order.Length - 2; i >= 0; i--) {
                        count = Take(Test(Cmp.Eq, order[i], Integer(U64, 0)), count, i == 0 ? Of(order[i]) : Op(Arith.Add, Of(order[i]), i * WordBits));
                    }
                    return Counted(count, a.Type);
                }
                case UnaryOp.Isqrt: return Rooted(x).Words;
                default: throw new UnreachableException($"`{a.Op}` has no form of 256 bits");
            }

            Value[] Counted(Value count, Ty type) => type.Pir is { IsWide: true } ? Resize(new(count), WideBits).Words : [As(count, type.Pir!)];
        }

        /// <summary>The integer square root, which has at most 128 bits, found bit by bit from the highest.</summary>
        Number Rooted(Number square) {
            // The digit by digit method of base 2: `rest` is what the root so far leaves of the square, and `bit` the square of the digit that is tried.
            var work = new Variable("root", Ty.I64, VariableKind.Local, default);
            var n = PType.WideWords;
            now[work] = [.. square.Words, .. Num(0, WideBits).Words, .. Num(BigInteger.One << (WideBits - 2), WideBits).Words];
            Loop([work], WideBits / 2, _ => { }, () => {
                var w = now[work];
                var (rest, root, bit) = (Number.Of(w[..n]), Number.Of(w[n..(2 * n)]), Number.Of(w[(2 * n)..]));
                var tried = Sum(root, bit);
                var fits = CompareNumbers(Cmp.Ge, rest, tried, (false, false));
                var half = Shifted(Arith.Shr, root, Integer(U64, 1), 1, false);
                now[work] = [.. SelectNumber(fits, Sum(rest, tried, true), rest).Words, .. SelectNumber(fits, Sum(half, bit), half).Words, .. Shifted(Arith.Shr, bit, Integer(U64, 2), 2, false).Words];
            }, false, null);
            var made = Number.Of(now[work][n..(2 * n)]);
            now.Remove(work);
            return made;
        }

        /// <summary>The nearest floating-point number. The largest <c>float32</c> is less than 2^128, so a larger magnitude gives infinity, as the largest of <c>u128</c> does.</summary>
        Value Floated(Number x, bool signed, PType to) {
            var below = signed ? BelowZero(x) : null;
            var size = below is null ? x : Magnitude(x, below);
            var near = Emit(v => new Conversion(v, ConvertOp.Convert, As(Resize(size, 128).Low, PType.Of(Kind.U128))), "near", to);
            var over = Test(Cmp.Ne, Op(Arith.Or, size.Words[2], size.Words[3]), Integer(U64, 0));
            var made = Emit(v => new Select(v, over, Constant(to, BitConverter.SingleToUInt32Bits(float.PositiveInfinity)), near), "t", to);
            return below is null ? made : Emit(v => new Select(v, below, Emit(n => new Unary(n, UnaryOp.Neg, made), "n", to), made), "t", to);
        }

        Value[] Converted(Cast c) {
            var (from, to) = (c.A.Type.Pir!, c.Type.Pir!);
            var x = Words(c.A);
            if (c.Op == ConvertOp.Narrow || to.IsFixed && !c.A.Range.Within(Range.Of(I64))) {
                // Stops at the ends of the type, or for a fixed-point number at those of i64, which are beyond its own.
                var ends = Range.Of(to.IsFixed ? I64 : to);
                var signs = (from.IsSigned && c.A.Range.Low < 0, ends.Low < 0);
                // A limit that no value of the source reaches needs no test. Of the others, the source can hold each.
                var source = Range.Of(from);
                if (ends.High < source.High) x = SelectNumber(CompareNumbers(Cmp.Gt, x, Num(ends.High, WideBits), (signs.Item1, false)), Num(ends.High, WideBits), x);
                if (ends.Low > source.Low) x = SelectNumber(CompareNumbers(Cmp.Lt, x, Num(ends.Low, WideBits), signs), Num(ends.Low, WideBits), x);
            }
            if (to.IsWide) return x.Words;
            if (to.IsFloat) return [Floated(x, from.IsSigned && c.A.Range.Low < 0, to)];
            if (to.IsFixed) return [Emit(v => new Conversion(v, ConvertOp.Convert, As(x.Low, I64)), "t", to)];
            return [to.Width > WordBits ? As(Resize(x, to.Width).Low, to) : As(x.Low, to)];
        }
    }
}
