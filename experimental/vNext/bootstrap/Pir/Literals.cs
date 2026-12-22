using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>The numbers that <see cref="UInt128"/> bits stand for as a value of a type, and their text (<c>src/compiler/literals.puck</c> reads and writes that of PIR).</summary>
public static class Literals {
    public static string Print(PType t, UInt128 bits) => t.Kind switch {
        Kind.Bool => bits != 0 ? "true" : "false",
        Kind.Ptr => "null",
        Kind.Open => "0",  // The only value of a type left open that can be written.
        Kind.Unit64 or Kind.Fixed64 => Formats.Fixed.Shortest(t.Kind, (long)bits),
        Kind.Fixed32 => Formats.Fixed.Shortest(Kind.Fixed32, (int)bits),
        Kind.Float32 => Float(BitConverter.Int32BitsToSingle((int)bits)),
        Kind.Float16 => Float((float)BitConverter.UInt16BitsToHalf((ushort)bits)),
        Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.U128 or Kind.I128 or Kind.Snorm16
            => Value(t, bits).ToString(CultureInfo.InvariantCulture),
        Kind.U256 or Kind.I256 => throw new ArgumentException($"A `{t}` is four words, and no value of PIR"),
    };

    /// <summary>Decodes integer, fixed-point (raw), <c>snorm16</c>, or <c>bool</c> bits into a signed or unsigned <see cref="BigInteger"/> value.</summary>
    public static BigInteger Value(PType t, UInt128 bits) {
        if (t.Kind == Kind.Bool) {
            return bits & 1;
        }
        if (t.IsWide) throw OfWords(t);
        BigInteger low = bits & (UInt128.MaxValue >> (128 - t.Width));
        return (t.IsSigned || t.IsFixed || t.Kind == Kind.Snorm16) && !(low >> (t.Width - 1)).IsZero ? low - (BigInteger.One << t.Width) : low;
    }

    /// <summary>Encodes <paramref name="value"/> as two's-complement bits masked to the width of <paramref name="t"/>, which has at most 128 bits.</summary>
    public static UInt128 Bits(PType t, BigInteger value) => t.IsWide ? throw OfWords(t) : (UInt128)(value & ((BigInteger.One << t.Width) - 1));

    static ArgumentException OfWords(PType t) => new($"`{t}` is held in {PType.WideWords} words, so take `{nameof(Words)}` and `{nameof(Number)}`");

    /// <summary>Encodes a number as the lanes of a literal: one, or the 64-bit words of a <see cref="PType.IsWide"/> type, the lowest first.</summary>
    public static UInt128[] Words(PType t, BigInteger value) => !t.IsWide ? [Bits(t, value)]
        : [.. Enumerable.Range(0, PType.WideWords).Select(i => (UInt128)(ulong)((value >> (64 * i)) & ulong.MaxValue))];

    /// <summary>Returns the number whose <see cref="Words"/> are <paramref name="lanes"/>.</summary>
    public static BigInteger Number(PType t, IReadOnlyList<UInt128> lanes) {
        if (!t.IsWide) return Value(t, lanes[0]);
        var number = lanes.Select((word, i) => (BigInteger)word << (64 * i)).Aggregate(BigInteger.Add);
        return t.IsSigned && !(number >> (t.Width - 1)).IsZero ? number - (BigInteger.One << t.Width) : number;
    }

    /// <summary>Returns the number of each lane of a literal, which is one for a <see cref="PType.IsWide"/> type.</summary>
    public static IEnumerable<BigInteger> Numbers(PType t, IReadOnlyList<UInt128> lanes) => t.IsWide ? [Number(t, lanes)] : lanes.Select(l => Value(t.Element, l));

    static string Float(float f) => float.IsPositiveInfinity(f) ? "inf" : float.IsNegativeInfinity(f) ? "-inf"
        : f.ToString("R", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);
}
