using System.Globalization;
using System.Text;

namespace Puck.Transpiler.Parsing;

/// <summary>The one escape grammar of a plain <c>"…"</c> string: the reader and the printer are both written
/// against it, so what the printer writes is exactly what the reader reads back.</summary>
/// <remarks>
/// <para>The escapes, and nothing else:</para>
/// <list type="table">
/// <item><term><c>\\</c></term><description>a backslash</description></item>
/// <item><term><c>\"</c></term><description>a double quote</description></item>
/// <item><term><c>\n</c> <c>\r</c> <c>\t</c> <c>\0</c></term><description>line feed, carriage return, tab, nul</description></item>
/// <item><term><c>\uXXXX</c></term><description>the UTF-16 code unit those four hexadecimal digits spell</description></item>
/// </list>
/// <para>A backslash in front of anything else is refused rather than guessed at. A raw <c>"""…"""</c> string has
/// no escapes at all.</para>
/// </remarks>
public static class PuckStrings {
    // U+007F has no short escape and is invisible in a source file, so it prints as a code unit like every other
    // control character.
    private const char Delete = '\u007F';

    internal static string Decode(SourceLexemes.Index tokens, int from, int to, bool interpolated, bool raw) {
        var source = tokens.Source;
        var builder = new StringBuilder(to - from);
        for (var index = from; index < to; index++) {
            var character = source[index];
            if (interpolated && (character is '{' or '}') && index + 1 < to && source[index + 1] == character) {
                builder.Append(character);
                index++;
                continue;
            }
            if (raw || character != '\\') {
                builder.Append(character);
                continue;
            }
            var start = index++;
            var escape = source[index];
            if (escape == 'u') {
                var unit = ReadUnit(start);
                index = start + 5;
                if (char.IsHighSurrogate(unit)) {
                    var next = start + 6;
                    if (next + 6 <= to && source.AsSpan(next).StartsWith("\\u")) {
                        var low = ReadUnit(next);
                        if (char.IsLowSurrogate(low)) {
                            builder.Append(unit).Append(low);
                            index += 6;
                            continue;
                        }
                    }
                } else if (!char.IsLowSurrogate(unit)) {
                    builder.Append(unit);
                    continue;
                }
                throw tokens.Fault(start, "A Unicode escape names a lone surrogate. Write the complete character or both Unicode escapes.", length: 6);
            }
            builder.Append(escape switch {
                '\\' => '\\',
                '"' => '"',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '0' => '\0',
                _ => throw tokens.Fault(start, $"'\\{escape}' is not an escape. Write '\\\\' for a backslash.", length: 2),
            });
        }
        return builder.ToString();

        char ReadUnit(int start) {
            if (start + 6 <= to && ushort.TryParse(source.AsSpan(start + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit)) {
                return (char)unit;
            }
            throw tokens.Fault(start, "'\\u' takes exactly four hexadecimal digits.", length: Math.Min(to - start, 6));
        }
    }
    /// <summary>Returns <paramref name="value"/> as a plain string literal, quotes included.</summary>
    /// <param name="value">The value to spell.</param>
    /// <returns>The literal, which the parser reads back as <paramref name="value"/>.</returns>
    public static string Write(string value) {
        ArgumentNullException.ThrowIfNull(argument: value);

        var builder = new StringBuilder(capacity: (value.Length + 2));

        builder.Append(value: '"');
        Escape(
            into: builder,
            text: value
        );
        builder.Append(value: '"');

        return builder.ToString();
    }
    /// <summary>Appends <paramref name="text"/> to <paramref name="into"/> with every character that needs an escape
    /// escaped, and no quotes around it.</summary>
    /// <param name="into">The builder to append to.</param>
    /// <param name="text">The text to escape.</param>
    public static void Escape(StringBuilder into, string text) {
        ArgumentNullException.ThrowIfNull(argument: into);
        ArgumentNullException.ThrowIfNull(argument: text);

        foreach (var character in text) {
            switch (character) {
                case '\\': { into.Append(value: "\\\\"); break; }
                case '"': { into.Append(value: "\\\""); break; }
                case '\n': { into.Append(value: "\\n"); break; }
                case '\r': { into.Append(value: "\\r"); break; }
                case '\t': { into.Append(value: "\\t"); break; }
                case '\0': { into.Append(value: "\\0"); break; }
                default: {
                        if (
                            (character < ' ') ||
                            (character == Delete)
                        ) {
                            into.Append(value: "\\u").Append(value: ((int)character).ToString(
                                format: "X4",
                                provider: CultureInfo.InvariantCulture
                            ));
                        } else { into.Append(value: character); }

                        break;
                    }
            }
        }
    }
    /// <summary>Returns a value indicating whether <paramref name="text"/> can stand inside a <c>"""</c> fence and
    /// read back unchanged: a fence carries no escapes, so it cannot hold its own delimiter, a quote against either
    /// delimiter, or a line break the fence's indent-stripping form would rewrite.</summary>
    /// <param name="text">The text to fence.</param>
    /// <returns><see langword="true"/> when a fence spells <paramref name="text"/> exactly.</returns>
    public static bool CanFence(string text) {
        ArgumentNullException.ThrowIfNull(argument: text);

        return (
            (text.Length > 0) &&
            (text[0] != '"') &&
            (text[^1] != '"') &&
            (text.IndexOf(value: '\n') < 0) &&
            (text.IndexOf(value: '\r') < 0) &&
            !text.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "\"\"\""
            )
        );
    }
}
