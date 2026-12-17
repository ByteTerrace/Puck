using System.Globalization;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>A set of evdev codes, one bit each, as the kernel lists what a device can report and which keys are
/// down.</summary>
internal sealed class EvdevCodeSet {
    private readonly ulong[] m_words;

    /// <summary>Creates a set over the kernel's words, the lowest codes first.</summary>
    public EvdevCodeSet(ulong[] words) => m_words = words;

    /// <summary>The empty set.</summary>
    public static EvdevCodeSet Empty { get; } = new(words: []);

    /// <summary>Creates a set of codes.</summary>
    public static EvdevCodeSet Of(params ReadOnlySpan<ushort> codes) {
        var words = new ulong[EvdevCodes.KeyCount / 64];

        foreach (var code in codes) {
            words[code / 64] |= (1UL << (code % 64));
        }

        return new EvdevCodeSet(words: words);
    }
    /// <summary>Parses a sysfs <c>capabilities</c> file: hexadecimal 64-bit words separated by spaces, the highest codes
    /// first, with leading zero words left out.</summary>
    /// <param name="text">The file's text.</param>
    /// <returns>The set; empty for text that is not such a list.</returns>
    public static EvdevCodeSet Parse(string? text) {
        var fields = (text ?? string.Empty).Split(options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), separator: ' ');
        var words = new ulong[fields.Length];

        for (var index = 0; (index < fields.Length); ++index) {
            if (!ulong.TryParse(
                provider: CultureInfo.InvariantCulture,
                result: out words[(fields.Length - 1) - index],
                s: fields[index],
                style: NumberStyles.HexNumber
            )) {
                return Empty;
            }
        }

        return new EvdevCodeSet(words: words);
    }

    /// <summary>Whether the set holds a code.</summary>
    public bool Contains(int code) {
        var word = (code / 64);

        return ((word < m_words.Length) && (((m_words[word] >> (code % 64)) & 1UL) != 0UL));
    }
    /// <summary>Whether the set holds any code of a range.</summary>
    /// <param name="first">The range's first code.</param>
    /// <param name="last">The range's last code.</param>
    public bool ContainsAny(int first, int last) {
        for (var code = first; (code <= last); ++code) {
            if (Contains(code: code)) {
                return true;
            }
        }

        return false;
    }
}
