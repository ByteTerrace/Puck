using System.Globalization;
using System.Numerics;

namespace Puck.Maths;

/// <summary>
/// The one invariant-culture text of a three-component vector (a <see cref="Vector3"/>, a <see cref="FixedVector3"/>
/// or three scalars): a console answer, a report line, a diagnostic. It is a value that formats itself, so an
/// interpolation hole (<c>$"at {new VectorText(value: point, decimals: 2)}"</c>) or a span writer reaches
/// <see cref="TryFormat"/> directly and no per-component string is made; <see cref="ToString()"/> is the one string a
/// standalone answer needs. What callers truly vary is the digits (<c>decimals</c> and whether a shorter number is
/// padded to them), the parentheses and the separator. Components are formatted as doubles, so a single-precision
/// component prints its exact value and a fixed-point one keeps its precision. The text is presentation only, outside
/// the determinism contract, and always reads in the invariant culture. A semantic that collapses uniform components
/// or writes a range is not this type's.
/// </summary>
public readonly struct VectorText : ISpanFormattable {
    /// <summary>The most fractional digits a component is written with; a component's own digits past it are
    /// rounded away.</summary>
    public const int MaximumDecimals = 8;
    /// <summary>The longest separator a <see cref="VectorText"/> admits, which keeps <see cref="ToString()"/> inside
    /// one stack buffer.</summary>
    public const int MaximumSeparatorLength = 8;

    private readonly bool m_padded;
    private readonly bool m_parenthesised;
    private readonly int m_decimals;
    private readonly string m_separator;
    private readonly double m_x;
    private readonly double m_y;
    private readonly double m_z;

    /// <summary>Initializes a new instance of the <see cref="VectorText"/> struct that describes a vector's text.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="decimals">The fractional digits of each component, at most <see cref="MaximumDecimals"/>.</param>
    /// <param name="padded"><see langword="true"/> to write every component with exactly <paramref name="decimals"/>
    /// digits (<c>0.50</c>); <see langword="false"/> to drop trailing zeros (<c>0.5</c>).</param>
    /// <param name="parenthesised"><see langword="true"/> to wrap the components in parentheses.</param>
    /// <param name="separator">The text between components, at most <see cref="MaximumSeparatorLength"/>
    /// characters: <c>", "</c> by default, <c>","</c> for a compact list, <c>"x"</c> for an extent.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative or past <see cref="MaximumDecimals"/>, or <paramref name="separator"/> is longer than <see cref="MaximumSeparatorLength"/>.</exception>
    public VectorText(Vector3 value, int decimals, bool padded = false, bool parenthesised = true, string separator = ", ") : this(
        decimals: decimals,
        padded: padded,
        parenthesised: parenthesised,
        separator: separator,
        x: value.X,
        y: value.Y,
        z: value.Z
    ) { }
    /// <summary>Initializes a new instance of the <see cref="VectorText"/> struct that describes a fixed-point
    /// vector's text.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="decimals">The fractional digits of each component, at most <see cref="MaximumDecimals"/>.</param>
    /// <param name="padded"><see langword="true"/> to write every component with exactly <paramref name="decimals"/>
    /// digits; <see langword="false"/> to drop trailing zeros.</param>
    /// <param name="parenthesised"><see langword="true"/> to wrap the components in parentheses.</param>
    /// <param name="separator">The text between components, at most <see cref="MaximumSeparatorLength"/>
    /// characters.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative or past <see cref="MaximumDecimals"/>, or <paramref name="separator"/> is longer than <see cref="MaximumSeparatorLength"/>.</exception>
    public VectorText(FixedVector3 value, int decimals, bool padded = false, bool parenthesised = true, string separator = ", ") : this(
        decimals: decimals,
        padded: padded,
        parenthesised: parenthesised,
        separator: separator,
        x: ((double)value.X),
        y: ((double)value.Y),
        z: ((double)value.Z)
    ) { }
    /// <summary>Initializes a new instance of the <see cref="VectorText"/> struct that describes three scalars as a
    /// vector's text.</summary>
    /// <param name="x">The first component.</param>
    /// <param name="y">The second component.</param>
    /// <param name="z">The third component.</param>
    /// <param name="decimals">The fractional digits of each component, at most <see cref="MaximumDecimals"/>.</param>
    /// <param name="padded"><see langword="true"/> to write every component with exactly <paramref name="decimals"/>
    /// digits; <see langword="false"/> to drop trailing zeros.</param>
    /// <param name="parenthesised"><see langword="true"/> to wrap the components in parentheses.</param>
    /// <param name="separator">The text between components, at most <see cref="MaximumSeparatorLength"/>
    /// characters.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative or past <see cref="MaximumDecimals"/>, or <paramref name="separator"/> is longer than <see cref="MaximumSeparatorLength"/>.</exception>
    public VectorText(double x, double y, double z, int decimals, bool padded = false, bool parenthesised = true, string separator = ", ") {
        ArgumentOutOfRangeException.ThrowIfNegative(value: decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: decimals, other: MaximumDecimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: separator.Length, other: MaximumSeparatorLength);

        m_decimals = decimals;
        m_padded = padded;
        m_parenthesised = parenthesised;
        m_separator = separator;
        m_x = x;
        m_y = y;
        m_z = z;
    }

    /// <summary>Describes a vector's text as a comma list with no space, the form a console read-back that another
    /// reader splits on commas uses.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="decimals">The fractional digits of each component, at most <see cref="MaximumDecimals"/>.</param>
    /// <param name="parenthesised"><see langword="true"/> to wrap the components in parentheses.</param>
    /// <param name="padded"><see langword="true"/> to write every component with exactly <paramref name="decimals"/>
    /// digits.</param>
    /// <returns>The text.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative or past <see cref="MaximumDecimals"/>.</exception>
    public static VectorText Compact(Vector3 value, int decimals, bool parenthesised = false, bool padded = false) =>
        new(decimals: decimals, padded: padded, parenthesised: parenthesised, separator: ",", value: value);
    /// <summary>Describes a fixed-point vector's text as a comma list with no space.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="decimals">The fractional digits of each component, at most <see cref="MaximumDecimals"/>.</param>
    /// <param name="parenthesised"><see langword="true"/> to wrap the components in parentheses.</param>
    /// <param name="padded"><see langword="true"/> to write every component with exactly <paramref name="decimals"/>
    /// digits.</param>
    /// <returns>The text.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimals"/> is negative or past <see cref="MaximumDecimals"/>.</exception>
    public static VectorText Compact(FixedVector3 value, int decimals, bool parenthesised = false, bool padded = false) =>
        new(decimals: decimals, padded: padded, parenthesised: parenthesised, separator: ",", value: value);
    /// <inheritdoc/>
    public override string ToString() {
        // A report's magnitudes fit the stack buffer; a 309-digit double needs the heap one, which holds the longest
        // possible text (three components of 319 characters, two separators and two parentheses).
        Span<char> buffer = stackalloc char[192];

        if (TryFormat(charsWritten: out var written, destination: buffer, format: default, provider: null)) {
            return new string(value: buffer[..written]);
        }

        var grown = new char[1024];
        var formatted = TryFormat(charsWritten: out written, destination: grown, format: default, provider: null);

        System.Diagnostics.Debug.Assert(condition: formatted);

        return new string(value: grown, startIndex: 0, length: written);
    }
    /// <inheritdoc/>
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();
    /// <summary>Writes the text into a span, in the invariant culture; the arguments the interface carries are
    /// ignored, since the text is the one spelling.</summary>
    /// <param name="destination">The span written to.</param>
    /// <param name="charsWritten">The characters written; zero when this returns <see langword="false"/>.</param>
    /// <param name="format">Ignored.</param>
    /// <param name="provider">Ignored.</param>
    /// <returns><see langword="false"/> when <paramref name="destination"/> is too short.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        Span<char> specifier = stackalloc char[2 + MaximumDecimals];

        specifier[0] = '0';

        var specifierLength = 1;

        if (0 < m_decimals) {
            specifier[1] = '.';
            specifier[2..(2 + m_decimals)].Fill(value: (m_padded ? '0' : '#'));
            specifierLength = (2 + m_decimals);
        }

        var cursor = 0;

        if (m_parenthesised) {
            if (destination.IsEmpty) {
                charsWritten = 0;

                return false;
            }

            destination[cursor++] = '(';
        }

        for (var component = 0; (component < 3); ++component) {
            if (0 < component) {
                if (!m_separator.TryCopyTo(destination: destination[cursor..])) {
                    charsWritten = 0;

                    return false;
                }

                cursor += m_separator.Length;
            }

            var number = ((component == 0) ? m_x : ((component == 1) ? m_y : m_z));

            if (!number.TryFormat(charsWritten: out var written, destination: destination[cursor..], format: specifier[..specifierLength], provider: CultureInfo.InvariantCulture)) {
                charsWritten = 0;

                return false;
            }

            cursor += written;
        }

        if (m_parenthesised) {
            if (destination.Length <= cursor) {
                charsWritten = 0;

                return false;
            }

            destination[cursor++] = ')';
        }

        charsWritten = cursor;

        return true;
    }
}
