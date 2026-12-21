using System.Numerics;
// A whole number of any size, as two's complement bits that grow with each operation: what an answer must be is written with these.
public readonly struct Whole(Bdd b, int[] bits) {
    public readonly Bdd B = b; public readonly int[] Bits = bits;
    public int this[int n] => Bits[Math.Min(n, Bits.Length - 1)];
    public static Whole Of(Bdd b, BigInteger n) { var size = (int)(n < 0 ? -n : n).GetBitLength() + 1; return new(b, [.. Enumerable.Range(0, size).Select(i => (n >> i & 1) == 1 ? Bdd.True : Bdd.False)]); }
    public static Whole Signed(Bdd b, int[] bits) => new(b, bits);
    public static Whole Unsigned(Bdd b, int[] bits) => new(b, [.. bits, Bdd.False]);
    public static Whole operator +(Whole x, Whole y) => Sum(x, y, Bdd.False, 0);
    public static Whole operator -(Whole x, Whole y) => Sum(x, y, Bdd.True, 1);
    public static Whole operator +(Whole x, long n) => x + Of(x.B, n);
    public static Whole operator -(Whole x, long n) => x - Of(x.B, n);
    // Not with the carry by which the model of the processor adds, but as a difference with a borrow:
    // x + y + c = x - ~y - (1 - c), since -~y = y + 1. A borrow is left where the place takes more than it has.
    static Whole Sum(Whole x, Whole y, int carry, int flip) {
        var b = x.B; var n = Math.Max(x.Bits.Length, y.Bits.Length) + 1;
        var r = new int[n]; var borrow = carry ^ 1;
        for (var i = 0; i < n; i++) {
            var (top, take) = (x[i], y[i] ^ flip ^ 1);
            r[i] = b.Xor(b.Xor(top, take), borrow);
            borrow = b.Or(b.And(top ^ 1, take), b.And(b.Xor(top, take) ^ 1, borrow));
        }
        return new(b, r);
    }
    /// Rounded down.
    public Whole Over(int power) => new(B, power >= Bits.Length ? [Bits[^1]] : Bits[power..]);
    public Whole Times(int power) => new(B, [.. Enumerable.Repeat(Bdd.False, power), .. Bits]);
    public int Negative => Bits[^1];
    public int Less(Whole y) => (this - y).Negative;
    public int Same(Whole y) { var all = Bdd.True; for (var i = 0; i < Math.Max(Bits.Length, y.Bits.Length); i++) all = B.And(all, B.Xor(this[i], y[i]) ^ 1); return all; }
    public Whole If(int c, Whole other) { var (me, b) = (this, B); return new(b, [.. Enumerable.Range(0, Math.Max(Bits.Length, other.Bits.Length)).Select(i => b.Pick(c, me[i], other[i]))]); }
    public Whole Within(BigInteger least, BigInteger most) { var (l, m) = (Of(B, least), Of(B, most)); return l.If(Less(l), m.If(m.Less(this), this)); }
    /// Divided by a power of two, to the nearest, and of two as near to the even one.
    public Whole Nearest(int power) {
        var down = Over(power); var rest = this - down.Times(power); var half = Of(B, BigInteger.One << power - 1);
        return (down + 1).If(B.Or(half.Less(rest), B.And(half.Same(rest), down[0])), down);
    }
    public int[] Low(int n) { var me = this; return [.. Enumerable.Range(0, n).Select(i => me[i])]; }
}
