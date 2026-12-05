using System.Globalization;
using System.Numerics;

namespace Puck.Maths;

/// <summary>Reads the decimal an authored binary floating-point value stands for: the shortest decimal spelling that
/// round-trips to it, which is the decimal the author wrote whenever the author's text spells no more significant
/// digits than the type tells apart (six for a <see cref="float"/>, fifteen for a <see cref="double"/>).</summary>
/// <remarks>A cast to <see cref="decimal"/> is not this function: the runtime decides how much of the binary tail the
/// cast keeps, and the current runtime keeps all of it, so an authored float <c>0.1</c> casts to
/// <c>0.100000001490116119384765625</c>. A rule that reads an authored length or duration as a decimal (a bound met
/// exactly, a duration rounded up to whole ticks) reads it through here, the same on every runtime.</remarks>
public static class DecimalSpelling {
    // A shortest round-trip spelling is at most a sign, seventeen digits, a point and a five-character exponent.
    private const int SpellingLength = 32;

    /// <summary>Returns the decimal a value's shortest round-trip spelling names.</summary>
    /// <typeparam name="T">The binary floating-point type.</typeparam>
    /// <param name="value">The value, finite.</param>
    /// <returns>The decimal.</returns>
    /// <exception cref="OverflowException"><paramref name="value"/> is not finite or lies outside the range of
    /// <see cref="decimal"/>.</exception>
    public static decimal Of<T>(T value) where T : IBinaryFloatingPointIeee754<T> => (TryOf(exact: out var exact, value: value)
        ? exact
        : throw new OverflowException(message: $"{value.ToString(format: null, formatProvider: CultureInfo.InvariantCulture)} names no decimal."));
    /// <summary>Reads the decimal a value's shortest round-trip spelling names.</summary>
    /// <typeparam name="T">The binary floating-point type.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="exact">The decimal, on success; zero otherwise.</param>
    /// <returns><see langword="false"/> when <paramref name="value"/> is not finite or lies outside the range of
    /// <see cref="decimal"/>.</returns>
    public static bool TryOf<T>(T value, out decimal exact) where T : IBinaryFloatingPointIeee754<T> {
        exact = 0m;
        if (!T.IsFinite(value: value)) { return false; }

        Span<char> text = stackalloc char[SpellingLength];

        return (value.TryFormat(charsWritten: out var written, destination: text, format: "R", provider: CultureInfo.InvariantCulture) &&
            decimal.TryParse(provider: CultureInfo.InvariantCulture, result: out exact, s: text[..written], style: NumberStyles.Float));
    }
}
