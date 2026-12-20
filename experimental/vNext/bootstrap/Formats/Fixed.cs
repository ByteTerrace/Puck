using System.Globalization;
using System.Numerics;

namespace Puck.Formats;

/// <summary>
/// The reference evaluator for <c>fixed64</c> (Q48.16) <c>fixed32</c> (Q16.16) and <c>unit64</c> (Q2.62), spec/arithmetic.md §2. Raw values
/// travel as <see cref="long"/> for all three types; a <c>fixed32</c> raw is in the i32 range.
/// </summary>
public static class Fixed {
    public const int FractionBits = 16;
    public const long One = 1L << FractionBits;

    public static int Bits(Kind t) => t == Kind.Unit64 ? 62 : FractionBits;
    public static long Scale(Kind t) => 1L << Bits(t);
    public static long Max(Kind t) => t == Kind.Fixed32 ? int.MaxValue : long.MaxValue;
    public static long Least(Kind t) => t == Kind.Unit64 ? long.MinValue : -Max(t);

    /// <summary>Requires <paramref name="raw"/> to be a value of <paramref name="t"/> (FIX01).</summary>
    public static long Check(Kind t, long raw) {
        var max = Max(t);
        if (raw < Least(t) || raw > max) {
            throw new Refusal("FIX01", $"{raw} is not a {t.Name} value: the range is symmetric and MIN is excluded; whatever produced it saturated wrongly, so saturate to ±(2^{(t == Kind.Fixed64 ? 63 : 31)} - 1)");
        }
        return raw;
    }

    /// <summary>S_k: saturates an exact integer to the type's range.</summary>
    public static long Saturate(Kind t, Int128 n) {
        var max = Max(t);
        return n > max ? max : n < Least(t) ? Least(t) : (long)n;
    }

    /// <summary>RNE(n / d) for d &gt; 0: the nearest integer to the exact quotient, ties to even.</summary>
    public static Int128 RoundDiv(Int128 n, Int128 d) {
        if (d <= 0) {
            throw new ArgumentOutOfRangeException(nameof(d), "RNE takes a positive divisor");
        }
        // The floor of the quotient. Most divisors are a scale, and then it is a shift.
        var q = Int128.IsPow2(d) ? n >> (int)Int128.TrailingZeroCount(d) : Int128.DivRem(n, d) is var (tq, tr) && tr < 0 ? tq - 1 : tq;
        var r = n - q * d;                                                   // 0 <= r < d
        var twice = 2 * r;
        if (twice > d || (twice == d && !Int128.IsEvenInteger(q))) {
            q += 1;
        }
        return q;
    }

    public static long Add(Kind t, long a, long b) => Saturate(t, (Int128)Check(t, a) + Check(t, b));
    public static long Sub(Kind t, long a, long b) => Saturate(t, (Int128)Check(t, a) - Check(t, b));
    public static long Neg(Kind t, long a) => Saturate(t, -(Int128)Check(t, a));
    public static long Abs(Kind t, long a) => Saturate(t, Int128.Abs(Check(t, a)));
    public static long Sqrt(Kind t, long raw) {
        if (Check(t, raw) < 0) throw new Refusal("FIX05", "sqrt needs a nonnegative argument; use max(x, 0)");
        var n = (UInt128)raw << Bits(t);
        var r = Int.Isqrt(n);
        return (long)(n > (UInt128)r * (r + 1) ? r + 1 : r);
    }

    public static long Min(Kind t, long a, long b) => Math.Min(Check(t, a), Check(t, b));
    public static long MaxOf(Kind t, long a, long b) => Math.Max(Check(t, a), Check(t, b));

    public static long Mul(Kind t, long a, long b) =>
        Saturate(t, RoundDiv((Int128)Check(t, a) * Check(t, b), Scale(t)));

    public static long Mixed(long a, long b) =>
        Saturate(Kind.Fixed64, RoundDiv((Int128)a * b, Scale(Kind.Unit64)));

    public static long Rescale(Kind from, Kind to, long a) =>
        Saturate(to, RoundDiv((Int128)Check(from, a) * Scale(to), Scale(from)));

    internal static Refusal ByZero(string op) => new("FIX02", $"division by zero: the divisor of {op} must be proved non-zero; guard it with 'if b != 0' or divide by a constant");

    public static long Div(Kind t, long a, long b) {
        Check(t, a);
        Check(t, b);
        if (b == 0) {
            throw ByZero("div");
        }
        Int128 n = (Int128)a * Scale(t);
        Int128 d = b;
        if (d < 0) {
            n = -n;
            d = -d;
        }
        return Saturate(t, RoundDiv(n, d));
    }

    public static long Clamp(Kind t, long x, long lo, long hi) {
        Check(t, x);
        Check(t, lo);
        Check(t, hi);
        if (lo > hi) {
            throw new Refusal("FIX04", $"clamp's lower bound {lo} is above its upper bound {hi}; swap the bounds");
        }
        return Math.Min(Math.Max(x, lo), hi);
    }

    public static long FromInt(Kind t, BigInteger i) => (long)BigInteger.Clamp(i * Scale(t), Least(t), Max(t));
    public static long ToFixed32(long fixedRaw) => Saturate(Kind.Fixed32, Check(Kind.Fixed64, fixedRaw));
    public static long ToFixed(long fixed32Raw) => Check(Kind.Fixed32, fixed32Raw);
    public static long RoundToInt(Kind t, long a) => (long)RoundDiv(Check(t, a), Scale(t));
    public static long FloorToInt(Kind t, long a) => Check(t, a) >> Bits(t);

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
    public static long Literal(Kind t, string text) {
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
        var scaled = numerator * Scale(t);
        var q = BigInteger.DivRem(scaled, denominator, out var r);
        if (2 * r > denominator || (2 * r == denominator && !q.IsEven)) {
            q += 1;
        }
        if (negative) {
            q = -q;
        }
        if (q < Least(t) || q > Max(t)) {
            var range = t == Kind.Unit64 ? "[-2, 2)" : $"±{Max(t)}";
            throw new Refusal("FIX03", $"literal {text} is outside {t.Name}'s range {range}; write a smaller literal or use 'fixed64'");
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
    /// The shortest decimal (at most 19 fraction digits) whose literal value is <paramref name="raw"/>: the PIR
    /// printer's spelling (spec/pir.md §3). 19 digits suffice since 10^-19 &lt; 2^-62.
    /// </summary>
    public static string Shortest(Kind t, long raw) {
        Check(t, raw);
        for (var digits = 0; digits <= (t == Kind.Unit64 ? 19 : 5); digits++) {
            var scale = BigInteger.Pow(10, digits);
            // nearest multiple of 10^-digits to raw / scale, ties away (any candidate that maps back will do)
            var n = (BigInteger)raw * scale;
            var q = BigInteger.DivRem(BigInteger.Abs(n), Scale(t), out var r);
            if (2 * r >= Scale(t)) {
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
        throw new InvalidOperationException($"no decimal reaches raw {raw}");
    }

    static bool Maps(Kind t, string text, long raw) {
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

/// <summary>The reference evaluator for integers (spec/arithmetic.md §3). Values travel as <see cref="BigInteger"/>.</summary>
public static class Int {
    // Newton from above. Zero is the only input for which the divisor could vanish.
    public static ulong Isqrt(UInt128 n) {
        if (n == 0) return 0;
        var r = (UInt128)1 << (64 - (int)UInt128.LeadingZeroCount(n) / 2);
        while (true) {
            var next = (r + n / r) >> 1;
            if (next >= r) return (ulong)r;
            r = next;
        }
    }

    public static int Width(Kind t) => t.Size * 8;
    public static bool Signed(Kind t) => t.IsSigned || t.IsFixed;
    public static BigInteger MinOf(Kind t) => Ends[(int)t].Min;
    public static BigInteger MaxOf(Kind t) => Ends[(int)t].Max;
    static readonly (BigInteger Min, BigInteger Max)[] Ends = [.. Enumerable.Range(0, Enum.GetValues<Kind>().Max(k => (int)k) + 1).Select(k => (Kind)k).Select(t =>
        Signed(t) ? (-((BigInteger)1 << (Width(t) - 1)), ((BigInteger)1 << (Width(t) - 1)) - 1) : (0, ((BigInteger)1 << Width(t)) - 1))];

    static BigInteger In(Kind t, BigInteger v) {
        if (v < MinOf(t) || v > MaxOf(t)) {
            throw new ArgumentOutOfRangeException(nameof(v), $"{v} is not an {t.Name}");
        }
        return v;
    }

    public static BigInteger Wrap(Kind t, BigInteger n) {
        if (n >= MinOf(t) && n <= MaxOf(t)) {
            return n;
        }
        var w = Width(t);
        var mask = ((BigInteger)1 << w) - 1;
        var low = n & mask;
        return Signed(t) && low > MaxOf(t) ? low - ((BigInteger)1 << w) : low;
    }

    public static BigInteger Sat(Kind t, BigInteger n) => n < MinOf(t) ? MinOf(t) : n > MaxOf(t) ? MaxOf(t) : n;

    /// <summary>A plain (proved) result: refused if it is not in range (FIX06).</summary>
    public static BigInteger Proved(Kind t, string op, BigInteger n) {
        if (n < MinOf(t) || n > MaxOf(t)) {
            throw new Refusal("FIX06", $"{op} on {t.Name} overflows: the exact result {n} is outside [{MinOf(t)}, {MaxOf(t)}]; prove the range, or write {op}.wrap or {op}.sat");
        }
        return n;
    }

    /// <summary>Applies <paramref name="op"/> (<c>add sub mul</c>, each with <c>.wrap</c> or <c>.sat</c> or plain).</summary>
    public static BigInteger Arith(Kind t, string op, BigInteger a, BigInteger b) {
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

    public static BigInteger Div(Kind t, BigInteger a, BigInteger b) {
        In(t, a);
        In(t, b);
        Divisible(t, "div", a, b);
        return a / b;  // BigInteger division truncates toward zero
    }

    public static BigInteger Rem(Kind t, BigInteger a, BigInteger b) {
        In(t, a);
        In(t, b);
        Divisible(t, "rem", a, b);
        return a - a / b * b;
    }

    static void Divisible(Kind t, string op, BigInteger a, BigInteger b) {
        if (b == 0) {
            throw Fixed.ByZero(op);
        }
        if (Signed(t) && a == MinOf(t) && b == -1) {
            throw new Refusal("FIX07", $"{t.Name} MIN / -1 overflows; prove the divisor is not -1 or the dividend is not MIN");
        }
    }

    public static BigInteger Shl(Kind t, BigInteger a, int n) {
        In(t, a);
        Count(t, n);
        return Wrap(t, a << n);
    }

    public static BigInteger Shr(Kind t, BigInteger a, int n) {
        In(t, a);
        Count(t, n);
        return a >> n;  // an exact arithmetic shift equals the type's own: logical for an unsigned (non-negative) value
    }

    /// <summary>An unsigned word's value, for the operations that read it as bits and not as a number.</summary>
    static ulong Word(Kind t, BigInteger a) => t is Kind.U16 or Kind.U32 or Kind.U64 ? (ulong)In(t, a) : throw new ArgumentException($"{t.Name} is no word whose bits are turned");

    /// <summary>The same of any unsigned number, whose bits are counted.</summary>
    static UInt128 Unsigned(Kind t, BigInteger a) => Signed(t) ? throw new ArgumentException($"{t.Name} has a sign, and its bits are not counted") : (UInt128)In(t, a);

    /// <summary>The bits moved <paramref name="n"/> places up, or down when <paramref name="right"/>, the ones that leave one end entering at the other. The count is taken modulo the width.</summary>
    public static BigInteger Rotate(Kind t, BigInteger a, BigInteger n, bool right) {
        var (x, w) = (Word(t, a), Width(t));
        var up = (int)((right ? w - (n % w) : n) % w);
        return Wrap(t, ((BigInteger)x << up) | (x >> (w - up) % 64 & (up == 0 ? 0 : ulong.MaxValue)));
    }

    /// <summary>The bytes in the other order.</summary>
    public static BigInteger SwapBytes(Kind t, BigInteger a) {
        var (x, y) = (Word(t, a), 0UL);
        for (var i = 0; i < Width(t); i += 8) {
            y = y << 8 | (x >> i & 255);
        }
        return y;
    }

    /// <summary>The product of two 64-bit numbers without carries: each one of b adds a, as far up as it stands, by exclusive or.</summary>
    public static BigInteger Carryless(BigInteger a, BigInteger b) {
        var (x, y, r) = ((UInt128)Word(Kind.U64, a), Word(Kind.U64, b), UInt128.Zero);
        for (; y != 0; y >>= 1, x <<= 1) {
            r ^= (y & 1) != 0 ? x : 0;
        }
        return r;
    }

    /// <summary>CRC-32C's state after eight more bytes, the lowest first: the remainder by the polynomial 0x1EDC6F41, written with its bits the other way round. Nothing is turned over before or after.</summary>
    public static BigInteger Crc32(BigInteger h, BigInteger x) {
        var r = Word(Kind.U64, x) ^ Word(Kind.U32, h);
        for (var i = 0; i < 64; i++) {
            r = r >> 1 ^ ((r & 1) != 0 ? 0x82F63B78UL : 0);
        }
        return r;
    }

    /// <summary>How many bits are one.</summary>
    public static BigInteger Ones(Kind t, BigInteger a) {
        var n = 0;
        for (var x = Unsigned(t, a); x != 0; x >>= 1) {
            n += (int)(x & 1);
        }
        return n;
    }

    /// <summary>The zeros above the highest one; the width when there is none.</summary>
    public static BigInteger LeadingZeros(Kind t, BigInteger a) => Width(t) - (int)((BigInteger)Unsigned(t, a)).GetBitLength();

    /// <summary>The zeros below the lowest one; the width when there is none.</summary>
    public static BigInteger TrailingZeros(Kind t, BigInteger a) {
        var (x, n) = (Unsigned(t, a), 0);
        while (n < Width(t) && (x >> n & 1) == 0) {
            n++;
        }
        return n;
    }

    static void Count(Kind t, int n) {
        if (n < 0 || n >= Width(t)) {
            throw new Refusal("FIX08", $"shift count {n} is outside [0, {Width(t) - 1}] for {t.Name}; mask the count or prove its range");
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
