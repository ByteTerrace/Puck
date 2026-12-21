using System.Globalization;
using System.Numerics;

namespace Puck.Formats;

/// <summary>
/// Implements reference arithmetic for <c>fixed64</c> (Q48.16), <c>fixed32</c> (Q16.16), and <c>unit64</c> (Q2.62).
/// </summary>
/// <remarks>
/// Raw values travel as <see cref="long"/> for all three types; <c>fixed32</c> values must fit in <see cref="int"/>.
/// <c>fixed64</c> and <c>fixed32</c> have symmetric ranges excluding <c>MIN</c>; <c>unit64</c> includes <see cref="long.MinValue"/> (<c>[-2, 2)</c>).
/// </remarks>
public static class Fixed {
    public const int FractionBits = 16;
    public const long One = 1L << FractionBits;

    public static int Bits(Kind t) => t == Kind.Unit64 ? 62 : FractionBits;
    public static long Scale(Kind t) => 1L << Bits(t);
    public static long Max(Kind t) => t == Kind.Fixed32 ? int.MaxValue : long.MaxValue;
    public static long Least(Kind t) => t == Kind.Unit64 ? long.MinValue : -Max(t);

    /// <summary>Validates that <paramref name="raw"/> is within the valid raw range of <paramref name="t"/>, throwing <c>FIX01</c> otherwise.</summary>
    public static long Check(Kind t, long raw) {
        var max = Max(t);
        if (raw < Least(t) || raw > max) {
            throw new Refusal("FIX01", $"Raw value `{raw}` for `{t.Name}` is outside `{Least(t)}..={max}`");
        }
        return raw;
    }

    /// <summary>Saturates <paramref name="n"/> to the valid raw range of <paramref name="t"/>.</summary>
    public static long Saturate(Kind t, Int128 n) {
        var max = Max(t);
        return n > max ? max : n < Least(t) ? Least(t) : (long)n;
    }

    /// <summary>Returns <paramref name="n"/> divided by positive <paramref name="d"/>, rounded to the nearest integer with ties to even.</summary>
    public static Int128 RoundDiv(Int128 n, Int128 d) {
        if (d <= 0) {
            throw new ArgumentOutOfRangeException(nameof(d), "Rounding a quotient requires a positive divisor");
        }
        // Compute the floor quotient; power-of-two divisors use an arithmetic right shift.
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
        if (Check(t, raw) < 0) throw new Refusal("FIX05", $"Cannot take the square root of a negative `{t.Name}` value (raw `{raw}`)");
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

    internal static Refusal ByZero(string op) => new("FIX02", $"The divisor of `{op}` is zero. Check for zero before computing the result and handle it separately.");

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
            throw new Refusal("FIX04", $"Lower `clamp` bound `{lo}` exceeds upper bound `{hi}`");
        }
        return Math.Min(Math.Max(x, lo), hi);
    }

    public static long FromInt(Kind t, BigInteger i) => (long)BigInteger.Clamp(i * Scale(t), Least(t), Max(t));
    public static long ToFixed32(long fixedRaw) => Saturate(Kind.Fixed32, Check(Kind.Fixed64, fixedRaw));
    public static long ToFixed(long fixed32Raw) => Check(Kind.Fixed32, fixed32Raw);
    public static long RoundToInt(Kind t, long a) => (long)RoundDiv(Check(t, a), Scale(t));
    public static long FloorToInt(Kind t, long a) => Check(t, a) >> Bits(t);

    /// <summary>
    /// Converts a <c>snorm16</c> value to a fixed-point raw value using Vulkan's SNORM rule (<c>max(v / 32767, -1)</c>).
    /// </summary>
    /// <remarks>
    /// Clamps -32768 to -32767 before <c>RNE(v * 65536 / 32767)</c>, mapping both <c>-32767</c> and <c>-32768</c> to <c>-1</c> and <c>32767</c> to <c>+1</c>.
    /// </remarks>
    public static long FromSnorm16(int v) {
        if (v < short.MinValue || v > short.MaxValue) {
            throw new ArgumentOutOfRangeException(nameof(v), "Expected a signed 16-bit input in `-32768..=32767`");
        }
        if (v == short.MinValue) {
            v = -short.MaxValue;
        }
        var n = (Int128)v * One;
        return (long)(n < 0 ? -RoundDiv(-n, short.MaxValue) : RoundDiv(n, short.MaxValue));
    }

    /// <summary>Parses a decimal literal (<c>-?[0-9]+(\.[0-9]+)?</c>) to the nearest raw value (ties to even), throwing <c>FIX03</c> if out of range.</summary>
    public static long Literal(Kind t, string text) {
        if (!IsLiteral(text)) {
            throw new FormatException($"Invalid fixed-point literal `{text}`. Expected `-?digits[.digits]`.");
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
            throw new Refusal("FIX03", $"Literal `{text}` rounds outside the `{t.Name}` range `{range}`. For `fixed32` and `fixed64`, limits are in units of 1/65536.");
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
    /// Returns the shortest decimal string that parses back to <paramref name="raw"/> (at most 19 fraction digits for <c>unit64</c>, 5 for others).
    /// </summary>
    /// <remarks>Nineteen digits suffice for <c>unit64</c> because <c>10^-19 &lt; 2^-62</c>.</remarks>
    public static string Shortest(Kind t, long raw) {
        Check(t, raw);
        for (var digits = 0; digits <= (t == Kind.Unit64 ? 19 : 5); digits++) {
            var scale = BigInteger.Pow(10, digits);
            // Round raw / Scale(t) to nearest 10^-digits (ties away from zero); Maps verifies round-trip equality.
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
        throw new InvalidOperationException($"Cannot print raw value `{raw}` as a decimal that rounds back to it");
    }

    static bool Maps(Kind t, string text, long raw) {
        try {
            return Literal(t, text) == raw;
        } catch (Refusal) {
            return false;  // Rounded candidate fell outside the range; try more digits.
        }
    }

    static string Decimal(BigInteger q, int digits) {
        var negative = q < 0;
        var s = BigInteger.Abs(q).ToString(CultureInfo.InvariantCulture).PadLeft(digits + 1, '0');
        var text = digits == 0 ? s : s[..^digits] + "." + s[^digits..];
        return negative && q != 0 ? "-" + text : text;
    }
}

/// <summary>Implements reference integer arithmetic using arbitrary-precision <see cref="BigInteger"/> intermediates.</summary>
public static class Int {
    // Newton's method starting above the root; returning early on 0 avoids dividing by zero.
    public static ulong Isqrt(UInt128 n) {
        if (n == 0) return 0;
        var r = (UInt128)1 << (64 - (int)UInt128.LeadingZeroCount(n) / 2);
        while (true) {
            var next = (r + n / r) >> 1;
            if (next >= r) return (ulong)r;
            r = next;
        }
    }

    /// <summary>Returns the integer square root of a nonnegative number of any size.</summary>
    public static BigInteger Isqrt(BigInteger n) {
        if (n <= UInt128.MaxValue) return Isqrt((UInt128)n);
        var r = BigInteger.One << (int)((n.GetBitLength() + 1) / 2);
        while (true) {
            var next = (r + (n / r)) >> 1;
            if (next >= r) return r;
            r = next;
        }
    }

    public static int Width(Kind t) => t.Size * 8;
    public static bool Signed(Kind t) => t.IsSigned || t.IsFixed;
    /// <summary>Reads the number of <paramref name="t"/> at the start of <paramref name="from"/>, the lowest byte first. A fixed-point number counts its steps.</summary>
    public static BigInteger Read(Kind t, ReadOnlySpan<byte> from) => new(from[..t.Size], !(Signed(t) || t == Kind.Snorm16));
    /// <summary>Writes the low bytes of <paramref name="n"/>, as many as <paramref name="t"/> has.</summary>
    public static void Write(Kind t, BigInteger n, Span<byte> to) {
        for (var i = 0; i < t.Size; i++) to[i] = (byte)((n >> (8 * i)) & 255);
    }
    public static BigInteger MinOf(Kind t) => Of(t).Min;
    public static BigInteger MaxOf(Kind t) => Of(t).Max;
    static (BigInteger Min, BigInteger Max) Of(Kind t) => Ends[(int)t] ?? throw new ArgumentOutOfRangeException(nameof(t), t, "names no kind");
    /// <summary>Inclusive minimum and maximum values indexed by <see cref="Kind"/>; undefined enum values hold <see langword="null"/>.</summary>
    static readonly (BigInteger Min, BigInteger Max)?[] Ends = [.. Enumerable.Range(0, Enum.GetValues<Kind>().Max(k => (int)k) + 1).Select(k => (Kind)k).Select(t =>
        !Enum.IsDefined(t) ? ((BigInteger, BigInteger)?)null
        : Signed(t) ? (-((BigInteger)1 << (Width(t) - 1)), ((BigInteger)1 << (Width(t) - 1)) - 1) : (0, ((BigInteger)1 << Width(t)) - 1))];

    static BigInteger In(Kind t, BigInteger v) {
        if (v < MinOf(t) || v > MaxOf(t)) {
            throw new ArgumentOutOfRangeException(nameof(v), $"Integer `{v}` is outside the range of `{t.Name}`");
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

    /// <summary>Validates that exact integer result <paramref name="n"/> fits in <paramref name="t"/>, throwing <c>FIX06</c> on overflow.</summary>
    public static BigInteger Proved(Kind t, string op, BigInteger n) {
        if (n < MinOf(t) || n > MaxOf(t)) {
            throw new Refusal("FIX06", $"Result of `{op}` overflows `{t.Name}`. Value `{n}` is outside `{MinOf(t)}..={MaxOf(t)}`.");
        }
        return n;
    }

    /// <summary>Applies integer operation <paramref name="op"/> (<c>add</c>, <c>sub</c>, or <c>mul</c>, optionally suffixed with <c>.wrap</c> or <c>.sat</c>).</summary>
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
            _ => throw new ArgumentException($"Unknown integer operation `{op}`"),
        };
        return form switch {
            "" => Proved(t, basic, exact),
            "wrap" => Wrap(t, exact),
            "sat" => Sat(t, exact),
            _ => throw new ArgumentException($"Unknown integer overflow rule `{form}`"),
        };
    }

    public static BigInteger Div(Kind t, BigInteger a, BigInteger b) {
        In(t, a);
        In(t, b);
        Divisible(t, "div", a, b);
        return a / b;  // BigInteger division truncates toward zero.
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
            throw new Refusal("FIX07", $"Signed division `{t.Name}` `MIN / -1` overflows. Prove the divisor is not `-1` or the dividend is not `MIN`.");
        }
    }

    /// <summary>Returns the low bits of <c>a × 2^n</c> that fit in <paramref name="t"/>.</summary>
    public static BigInteger Shl(Kind t, BigInteger a, int n) => Wrap(t, Shifted(t, a, n));

    /// <summary>Returns the exact <c>a × 2^n</c>, which may not fit in <paramref name="t"/>. Refuses a count outside its width (<c>FIX08</c>).</summary>
    public static BigInteger Shifted(Kind t, BigInteger a, int n) {
        In(t, a);
        Count(t, n);
        return a << n;
    }

    public static BigInteger Shr(Kind t, BigInteger a, int n) {
        In(t, a);
        Count(t, n);
        return a >> n;  // Arithmetic shift matches logical shift for non-negative unsigned values.
    }

    /// <summary>Validates <paramref name="a"/> as a 16-, 32-, or 64-bit unsigned word and returns it as <see cref="ulong"/>.</summary>
    static ulong Word(Kind t, BigInteger a) => t is Kind.U16 or Kind.U32 or Kind.U64 ? (ulong)In(t, a) : throw new ArgumentException($"Expected `u16`, `u32` or `u64` for a word operation, found `{t.Name}`");

    /// <summary>Validates <paramref name="a"/> as an unsigned integer and returns it.</summary>
    static BigInteger Unsigned(Kind t, BigInteger a) => Signed(t) ? throw new ArgumentException($"Counting bits requires an unsigned integer, found `{t.Name}`") : In(t, a);

    /// <summary>Rotates <paramref name="a"/> by a nonnegative count <paramref name="n"/> bits modulo the width of <paramref name="t"/> (right if <paramref name="right"/> is <see langword="true"/>, otherwise left).</summary>
    public static BigInteger Rotate(Kind t, BigInteger a, BigInteger n, bool right) {
        var (x, w) = (t.IsWide ? In(t, a) : Word(t, a), Width(t));
        var up = (int)((right ? w - (n % w) : n) % w);
        return Wrap(t, (x << up) | (x >> (w - up)));
    }

    /// <summary>Reverses the byte order of unsigned word <paramref name="a"/>.</summary>
    public static BigInteger SwapBytes(Kind t, BigInteger a) {
        var (x, y) = (t.IsWide ? In(t, a) : Word(t, a), BigInteger.Zero);
        for (var i = 0; i < Width(t); i += 8) {
            y = y << 8 | (x >> i & 255);
        }
        return y;
    }

    /// <summary>Returns the 128-bit carry-less product of two <c>u64</c> values in GF(2)[x].</summary>
    public static BigInteger Carryless(BigInteger a, BigInteger b) {
        var (x, y, r) = ((UInt128)Word(Kind.U64, a), Word(Kind.U64, b), UInt128.Zero);
        for (; y != 0; y >>= 1, x <<= 1) {
            r ^= (y & 1) != 0 ? x : 0;
        }
        return r;
    }

    /// <summary>Deposits the low bits of <paramref name="x"/> at the set bits of <paramref name="mask"/>, lowest first (x86 <c>PDEP</c>).</summary>
    public static BigInteger Deposit(Kind t, BigInteger x, BigInteger mask) {
        var (a, m, r, k) = (Word(t, x), Word(t, mask), 0UL, 0);
        for (var i = 0; i < Width(t); i++) {
            if ((m >> i & 1) != 0) {
                r |= (a >> k++ & 1) << i;
            }
        }
        return r;
    }

    /// <summary>Gathers the bits of <paramref name="x"/> under the set bits of <paramref name="mask"/> into the low bits, lowest first (x86 <c>PEXT</c>).</summary>
    public static BigInteger Extract(Kind t, BigInteger x, BigInteger mask) {
        var (a, m, r, k) = (Word(t, x), Word(t, mask), 0UL, 0);
        for (var i = 0; i < Width(t); i++) {
            if ((m >> i & 1) != 0) {
                r |= (a >> i & 1) << k++;
            }
        }
        return r;
    }

    /// <summary>Looks each result bit up in <paramref name="table"/>, at <c>4a + 2b + c</c> for the bits of the three operands at its place (x86 <c>vpternlog</c>).</summary>
    public static BigInteger Ternary(Kind t, byte table, BigInteger a, BigInteger b, BigInteger c) {
        var (x, y, z, r) = ((ulong)a, (ulong)b, (ulong)c, 0UL);
        for (var i = 0; i < 8 * t.Size; i++) {
            r |= (ulong)(table >> (int)((x >> i & 1) << 2 | (y >> i & 1) << 1 | z >> i & 1) & 1) << i;
        }
        return r;
    }

    /// <summary>Updates raw CRC-32C state <paramref name="h"/> with 8 little-endian bytes <paramref name="x"/> without pre- or post-inversion, using reflected polynomial <c>0x82F63B78</c> (<c>0x1EDC6F41</c>).</summary>
    public static BigInteger Crc32(BigInteger h, BigInteger x) {
        var r = Word(Kind.U64, x) ^ Word(Kind.U32, h);
        for (var i = 0; i < 64; i++) {
            r = r >> 1 ^ ((r & 1) != 0 ? 0x82F63B78UL : 0);
        }
        return r;
    }

    /// <summary>Returns the number of set bits in unsigned integer <paramref name="a"/>.</summary>
    public static BigInteger Ones(Kind t, BigInteger a) {
        var n = 0;
        for (var x = Unsigned(t, a); x != 0; x >>= 1) {
            n += (int)(x & 1);
        }
        return n;
    }

    /// <summary>Returns the count of leading zero bits in <paramref name="a"/>, or the bit width of <paramref name="t"/> when zero.</summary>
    public static BigInteger LeadingZeros(Kind t, BigInteger a) => Width(t) - (int)((BigInteger)Unsigned(t, a)).GetBitLength();

    /// <summary>Returns the count of trailing zero bits in <paramref name="a"/>, or the bit width of <paramref name="t"/> when zero.</summary>
    public static BigInteger TrailingZeros(Kind t, BigInteger a) {
        var (x, n) = (Unsigned(t, a), 0);
        while (n < Width(t) && (x >> n & 1) == 0) {
            n++;
        }
        return n;
    }

    static void Count(Kind t, int n) {
        if (n < 0 || n >= Width(t)) {
            throw new Refusal("FIX08", $"Shift count `{n}` is outside `0..={Width(t) - 1}` for `{t.Name}`");
        }
    }
}

/// <summary>Implements PCG32-XSH-RR (O'Neill, 2014), used by tools to generate trial and <c>workload</c> cases. Simulation draws use <see cref="Philox"/>.</summary>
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

    /// <summary>Initializes a generator using the PCG reference <c>pcg32_srandom_r(initstate, initseq)</c> algorithm.</summary>
    public static Pcg32 Seed(ulong initstate, ulong initseq) {
        var g = new Pcg32(0, unchecked((initseq << 1) | 1));
        g.Next();
        g.State = unchecked(g.State + initstate);
        g.Next();
        return g;
    }
}
