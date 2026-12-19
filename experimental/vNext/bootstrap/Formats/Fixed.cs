using System.Globalization;
using System.Numerics;

namespace Puck.Formats;

/// <summary>The fixed-point types of spec/arithmetic.md §2: their raw width and symmetric range.</summary>
public enum FixedType { Fixed, Fixed32 }

/// <summary>
/// The reference evaluator for <c>fixed</c> (Q48.16) and <c>fixed32</c> (Q16.16), spec/arithmetic.md §2. Raw values
/// travel as <see cref="long"/> for both types; a <c>fixed32</c> raw is in the i32 range.
/// </summary>
public static class Fixed {
    public const int FractionBits = 16;
    public const long One = 1L << FractionBits;

    public static long Max(FixedType t) => t == FixedType.Fixed ? long.MaxValue : int.MaxValue;
    public static string Name(FixedType t) => t == FixedType.Fixed ? "fixed" : "fixed32";

    /// <summary>Requires <paramref name="raw"/> to be a value of <paramref name="t"/> (FIX01).</summary>
    public static long Check(FixedType t, long raw) {
        var max = Max(t);
        if (raw < -max || raw > max) {
            throw new Refusal("FIX01", $"{raw} is not a {Name(t)} value: the range is symmetric and MIN is excluded; whatever produced it saturated wrongly, so saturate to ±(2^{(t == FixedType.Fixed ? 63 : 31)} - 1)");
        }
        return raw;
    }

    /// <summary>S_k: saturates an exact integer to the type's symmetric range.</summary>
    public static long Saturate(FixedType t, Int128 n) {
        var max = Max(t);
        return n > max ? max : n < -max ? -max : (long)n;
    }

    /// <summary>RNE(n / d) for d &gt; 0: the nearest integer to the exact quotient, ties to even.</summary>
    public static Int128 RoundDiv(Int128 n, Int128 d) {
        if (d <= 0) {
            throw new ArgumentOutOfRangeException(nameof(d), "RNE takes a positive divisor");
        }
        var q = Int128.DivRem(n, d) is var (tq, tr) && tr < 0 ? tq - 1 : tq;  // floor
        var r = n - q * d;                                                   // 0 <= r < d
        var twice = 2 * r;
        if (twice > d || (twice == d && !Int128.IsEvenInteger(q))) {
            q += 1;
        }
        return q;
    }

    public static long Add(FixedType t, long a, long b) => Saturate(t, (Int128)Check(t, a) + Check(t, b));
    public static long Sub(FixedType t, long a, long b) => Saturate(t, (Int128)Check(t, a) - Check(t, b));
    public static long Neg(FixedType t, long a) => -Check(t, a);
    public static long Abs(FixedType t, long a) => Math.Abs(Check(t, a));
    public static long Min(FixedType t, long a, long b) => Math.Min(Check(t, a), Check(t, b));
    public static long MaxOf(FixedType t, long a, long b) => Math.Max(Check(t, a), Check(t, b));

    public static long Mul(FixedType t, long a, long b) =>
        Saturate(t, RoundDiv((Int128)Check(t, a) * Check(t, b), One));

    internal static Refusal ByZero(string op) => new("FIX02", $"division by zero: the divisor of {op} must be proved non-zero; guard it with 'if b != 0' or divide by a constant");

    public static long Div(FixedType t, long a, long b) {
        Check(t, a);
        Check(t, b);
        if (b == 0) {
            throw ByZero("div");
        }
        Int128 n = (Int128)a * One;
        Int128 d = b;
        if (d < 0) {
            n = -n;
            d = -d;
        }
        return Saturate(t, RoundDiv(n, d));
    }

    public static long Clamp(FixedType t, long x, long lo, long hi) {
        Check(t, x);
        Check(t, lo);
        Check(t, hi);
        if (lo > hi) {
            throw new Refusal("FIX04", $"clamp's lower bound {lo} is above its upper bound {hi}; swap the bounds");
        }
        return Math.Min(Math.Max(x, lo), hi);
    }

    public static long FromInt(FixedType t, BigInteger i) => (long)BigInteger.Clamp(i * One, -Max(t), Max(t));
    public static long ToFixed32(long fixedRaw) => Saturate(FixedType.Fixed32, Check(FixedType.Fixed, fixedRaw));
    public static long ToFixed(long fixed32Raw) => Check(FixedType.Fixed32, fixed32Raw);
    public static long RoundToInt(FixedType t, long a) => (long)RoundDiv(Check(t, a), One);
    public static long FloorToInt(FixedType t, long a) => Check(t, a) >> FractionBits;

    /// <summary>
    /// snorm16 to a fixed raw value by Vulkan's SNORM rule (value = max(v / 32767, -1)): RNE(v × 65536 / 32767), so
    /// ±32767 is exactly ±1 and -32768 is -1 too.
    /// </summary>
    public static long FromSnorm16(int v) {
        if (v < short.MinValue || v > short.MaxValue) {
            throw new ArgumentOutOfRangeException(nameof(v), "a snorm16 is 16 bits");
        }
        if (v == short.MinValue) {
            v = -short.MaxValue;
        }
        var n = (Int128)v * One;
        return (long)(n < 0 ? -RoundDiv(-n, short.MaxValue) : RoundDiv(n, short.MaxValue));
    }

    /// <summary>A decimal literal (<c>-?[0-9]+(\.[0-9]+)?</c>) as the nearest raw value, ties to even (FIX03 if out of range).</summary>
    public static long Literal(FixedType t, string text) {
        if (!IsLiteral(text)) {
            throw new FormatException($"'{text}' is not a fixed literal: write -?digits[.digits]");
        }
        var negative = text.StartsWith('-');
        var body = negative ? text[1..] : text;
        var dot = body.IndexOf('.');
        var whole = dot < 0 ? body : body[..dot];
        var frac = dot < 0 ? "" : body[(dot + 1)..];
        var numerator = BigInteger.Parse(whole + frac, CultureInfo.InvariantCulture);
        var denominator = BigInteger.Pow(10, frac.Length);
        var scaled = numerator * One;
        var q = BigInteger.DivRem(scaled, denominator, out var r);
        if (2 * r > denominator || (2 * r == denominator && !q.IsEven)) {
            q += 1;
        }
        if (negative) {
            q = -q;
        }
        if (BigInteger.Abs(q) > Max(t)) {
            throw new Refusal("FIX03", $"literal {text} is outside {Name(t)}'s range ±{Max(t)}; write a smaller literal or use 'fixed'");
        }
        return (long)q;
    }

    public static bool IsLiteral(string text) {
        var i = text.StartsWith('-') ? 1 : 0;
        var digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i])) { i++; digits++; }
        if (digits == 0) {
            return false;
        }
        if (i == text.Length) {
            return true;
        }
        if (text[i] != '.') {
            return false;
        }
        i++;
        var fraction = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i])) { i++; fraction++; }
        return fraction > 0 && i == text.Length;
    }

    /// <summary>
    /// The shortest decimal (at most five fraction digits) whose literal value is <paramref name="raw"/>: the PIR
    /// printer's spelling (spec/pir.md §3). Five digits always suffice, since 10^-5 &lt; 2^-16.
    /// </summary>
    public static string Shortest(FixedType t, long raw) {
        Check(t, raw);
        for (var digits = 0; digits <= 5; digits++) {
            var scale = BigInteger.Pow(10, digits);
            // nearest multiple of 10^-digits to raw / 2^16, ties away (any candidate that maps back will do)
            var n = (BigInteger)raw * scale;
            var q = BigInteger.DivRem(BigInteger.Abs(n), One, out var r);
            if (2 * r >= One) {
                q += 1;
            }
            if (n < 0) {
                q = -q;
            }
            var text = Decimal(q, digits);
            if (Maps(t, text, raw)) {
                return text;
            }
        }
        throw new InvalidOperationException($"no decimal of five digits reaches raw {raw}");
    }

    static bool Maps(FixedType t, string text, long raw) {
        try {
            return Literal(t, text) == raw;
        } catch (Refusal) {
            return false;  // a nearer decimal past the range end; a longer one will do
        }
    }

    static string Decimal(BigInteger q, int digits) {
        var negative = q < 0;
        var s = BigInteger.Abs(q).ToString(CultureInfo.InvariantCulture).PadLeft(digits + 1, '0');
        var text = digits == 0 ? s : s[..^digits] + "." + s[^digits..];
        return negative && q != 0 ? "-" + text : text;
    }
}

/// <summary>The integer types of spec/arithmetic.md §3.</summary>
public enum IntType { I8, I16, I32, I64, I128, U8, U16, U32, U64, U128 }

/// <summary>The reference evaluator for integers (spec/arithmetic.md §3). Values travel as <see cref="BigInteger"/>.</summary>
public static class Int {
    public static int Width(IntType t) => t switch {
        IntType.I8 or IntType.U8 => 8,
        IntType.I16 or IntType.U16 => 16,
        IntType.I32 or IntType.U32 => 32,
        IntType.I64 or IntType.U64 => 64,
        _ => 128,
    };

    public static bool Signed(IntType t) => t <= IntType.I128;
    public static string Name(IntType t) => t.ToString().ToLowerInvariant();
    public static BigInteger MinOf(IntType t) => Signed(t) ? -((BigInteger)1 << (Width(t) - 1)) : 0;
    public static BigInteger MaxOf(IntType t) => Signed(t) ? ((BigInteger)1 << (Width(t) - 1)) - 1 : ((BigInteger)1 << Width(t)) - 1;

    static BigInteger In(IntType t, BigInteger v) {
        if (v < MinOf(t) || v > MaxOf(t)) {
            throw new ArgumentOutOfRangeException(nameof(v), $"{v} is not an {Name(t)}");
        }
        return v;
    }

    public static BigInteger Wrap(IntType t, BigInteger n) {
        var w = Width(t);
        var mask = ((BigInteger)1 << w) - 1;
        var low = n & mask;
        return Signed(t) && low > MaxOf(t) ? low - ((BigInteger)1 << w) : low;
    }

    public static BigInteger Sat(IntType t, BigInteger n) => n < MinOf(t) ? MinOf(t) : n > MaxOf(t) ? MaxOf(t) : n;

    /// <summary>A plain (proved) result: refused if it is not in range (FIX06).</summary>
    public static BigInteger Proved(IntType t, string op, BigInteger n) {
        if (n < MinOf(t) || n > MaxOf(t)) {
            throw new Refusal("FIX06", $"{op} on {Name(t)} overflows: the exact result {n} is outside [{MinOf(t)}, {MaxOf(t)}]; prove the range, or write {op}.wrap or {op}.sat");
        }
        return n;
    }

    /// <summary>Applies <paramref name="op"/> (<c>add sub mul</c>, each with <c>.wrap</c> or <c>.sat</c> or plain).</summary>
    public static BigInteger Arith(IntType t, string op, BigInteger a, BigInteger b) {
        In(t, a);
        In(t, b);
        var dot = op.IndexOf('.');
        var basic = dot < 0 ? op : op[..dot];
        var form = dot < 0 ? "" : op[(dot + 1)..];
        BigInteger exact = basic switch {
            "add" => a + b,
            "sub" => a - b,
            "mul" => a * b,
            _ => throw new ArgumentException($"unknown integer operation {op}"),
        };
        return form switch {
            "" => Proved(t, basic, exact),
            "wrap" => Wrap(t, exact),
            "sat" => Sat(t, exact),
            _ => throw new ArgumentException($"unknown form {form}"),
        };
    }

    public static BigInteger Div(IntType t, BigInteger a, BigInteger b) {
        In(t, a);
        In(t, b);
        Divisible(t, "div", a, b);
        return a / b;  // BigInteger division truncates toward zero
    }

    public static BigInteger Rem(IntType t, BigInteger a, BigInteger b) {
        In(t, a);
        In(t, b);
        Divisible(t, "rem", a, b);
        return a - a / b * b;
    }

    static void Divisible(IntType t, string op, BigInteger a, BigInteger b) {
        if (b == 0) {
            throw Fixed.ByZero(op);
        }
        if (Signed(t) && a == MinOf(t) && b == -1) {
            throw new Refusal("FIX07", $"{Name(t)} MIN / -1 overflows; prove the divisor is not -1 or the dividend is not MIN, or use div.sat");
        }
    }

    public static BigInteger Shl(IntType t, BigInteger a, int n) {
        In(t, a);
        Count(t, n);
        return Wrap(t, a << n);
    }

    public static BigInteger Shr(IntType t, BigInteger a, int n) {
        In(t, a);
        Count(t, n);
        return a >> n;  // an exact arithmetic shift equals the type's own: logical for an unsigned (non-negative) value
    }

    /// <summary>An unsigned word's value, for the operations that read it as bits and not as a number.</summary>
    static ulong Word(IntType t, BigInteger a) => t is IntType.U16 or IntType.U32 or IntType.U64 ? (ulong)In(t, a) : throw new ArgumentException($"{Name(t)} is no word whose bits are turned or counted");

    /// <summary>The bits moved <paramref name="n"/> places up, or down when <paramref name="right"/>, the ones that leave one end entering at the other. The count is taken modulo the width.</summary>
    public static BigInteger Rotate(IntType t, BigInteger a, BigInteger n, bool right) {
        var (x, w) = (Word(t, a), Width(t));
        var up = (int)((right ? w - (n % w) : n) % w);
        return Wrap(t, ((BigInteger)x << up) | (x >> (w - up) % 64 & (up == 0 ? 0 : ulong.MaxValue)));
    }

    /// <summary>The bytes in the other order.</summary>
    public static BigInteger SwapBytes(IntType t, BigInteger a) {
        var (x, y) = (Word(t, a), 0UL);
        for (var i = 0; i < Width(t); i += 8) {
            y = y << 8 | (x >> i & 255);
        }
        return y;
    }

    /// <summary>The product of two 64-bit numbers without carries: each one of b adds a, as far up as it stands, by exclusive or.</summary>
    public static BigInteger Carryless(BigInteger a, BigInteger b) {
        var (x, y, r) = ((UInt128)Word(IntType.U64, a), Word(IntType.U64, b), UInt128.Zero);
        for (; y != 0; y >>= 1, x <<= 1) {
            r ^= (y & 1) != 0 ? x : 0;
        }
        return r;
    }

    /// <summary>CRC-32C's state after eight more bytes, the lowest first: the remainder by the polynomial 0x1EDC6F41, written with its bits the other way round. Nothing is turned over before or after.</summary>
    public static BigInteger Crc32(BigInteger h, BigInteger x) {
        var r = Word(IntType.U64, x) ^ Word(IntType.U32, h);
        for (var i = 0; i < 64; i++) {
            r = r >> 1 ^ ((r & 1) != 0 ? 0x82F63B78UL : 0);
        }
        return r;
    }

    /// <summary>How many bits are one.</summary>
    public static BigInteger Ones(IntType t, BigInteger a) {
        var n = 0;
        for (var x = Word(t, a); x != 0; x >>= 1) {
            n += (int)(x & 1);
        }
        return n;
    }

    /// <summary>The zeros above the highest one; the width when there is none.</summary>
    public static BigInteger LeadingZeros(IntType t, BigInteger a) => Width(t) - (int)((BigInteger)Word(t, a)).GetBitLength();

    /// <summary>The zeros below the lowest one; the width when there is none.</summary>
    public static BigInteger TrailingZeros(IntType t, BigInteger a) {
        var (x, n) = (Word(t, a), 0);
        while (n < Width(t) && (x >> n & 1) == 0) {
            n++;
        }
        return n;
    }

    static void Count(IntType t, int n) {
        if (n < 0 || n >= Width(t)) {
            throw new Refusal("FIX08", $"shift count {n} is outside [0, {Width(t) - 1}] for {Name(t)}; mask the count or prove its range");
        }
    }
}

/// <summary>PCG32-XSH-RR, spec/arithmetic.md §4: the <c>stream</c> state type's draw and seed rules.</summary>
public struct Pcg32(ulong state, ulong inc) {
    public const ulong Multiplier = 6364136223846793005UL;
    public ulong State = state;
    public ulong Inc = inc;

    public uint Next() {
        var old = State;
        State = unchecked(old * Multiplier + Inc);
        var x = (uint)(((old >> 18) ^ old) >> 27);
        var r = (int)(old >> 59);
        return (x >> r) | (x << ((32 - r) & 31));
    }

    /// <summary>The PCG reference's pcg32_srandom_r(initstate, initseq).</summary>
    public static Pcg32 Seed(ulong initstate, ulong initseq) {
        var g = new Pcg32(0, unchecked((initseq << 1) | 1));
        g.Next();
        g.State = unchecked(g.State + initstate);
        g.Next();
        return g;
    }

    /// <summary>Seeds a stream field from the world, its instance key and its field path (spec/arithmetic.md §4).</summary>
    public static Pcg32 SeedField(Digest world, string instanceKey, string fieldPath) {
        var w = new ByteWriter().D(world).Str(instanceKey).Str(fieldPath);
        var d = Hash.Tagged("puck.stream.v1", w.ToArray());
        var b = d.Bytes;
        return Seed(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(b), System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(b[8..]));
    }
}
