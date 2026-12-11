using Puck.Text;

namespace Puck.World.Interface;

/// <summary>One glyph of a laid-out text run: the character drawn and its pen position from the run's start, in the
/// surface's logical units.</summary>
/// <param name="Text">The character, as a string (a surrogate pair is one glyph).</param>
/// <param name="X">The glyph's pen position from the run's left edge.</param>
public readonly record struct InterfaceGlyph(string Text, float X);

/// <summary>The font a surface's text is measured and placed in: advances and kerning from the font file
/// (<see cref="OpenTypeFontFace"/>), so a host draws each glyph where this placed it and no second text engine lays a
/// line out.</summary>
public sealed class InterfaceFont {
    private readonly OpenTypeFontFace m_face;
    private readonly Dictionary<(ushort Left, ushort Right), int> m_kerning;

    private InterfaceFont(OpenTypeFontFace face, Dictionary<(ushort Left, ushort Right), int> kerning) {
        m_face = face;
        m_kerning = kerning;
    }

    /// <summary>Gets the distance from a line's top to its baseline, in ems.</summary>
    public float Ascent => ((float)m_face.Ascender / m_face.UnitsPerEm);
    /// <summary>Gets a line's height, ascent to descent with the font's gap, in ems.</summary>
    public float LineHeight => ((float)((m_face.Ascender - m_face.Descender) + m_face.LineGap) / m_face.UnitsPerEm);

    /// <summary>Reads a font file.</summary>
    /// <param name="bytes">The TrueType or OpenType file's bytes.</param>
    /// <returns>The font.</returns>
    /// <exception cref="InvalidDataException">The bytes are no font.</exception>
    public static InterfaceFont Parse(ReadOnlyMemory<byte> bytes) {
        if (!OpenTypeFontFace.HasFontSignature(bytes: bytes.Span)) {
            throw new InvalidDataException(message: "the interface font is not a TrueType or OpenType file.");
        }

        var face = OpenTypeFontFace.Parse(
            faceIndex: 0,
            fontBytes: bytes
        );
        // Kerning between the printable Latin glyphs a surface's labels and numbers use; any other pair kerns by zero.
        var glyphs = new HashSet<ushort>();

        for (var codePoint = 0x20; (codePoint < 0x7F); codePoint++) {
            glyphs.Add(item: face.GetGlyphId(codePoint: codePoint));
        }

        var kerning = new Dictionary<(ushort Left, ushort Right), int>();

        foreach (var pair in face.GetKerningPairs(includedGlyphs: glyphs)) {
            kerning[(pair.Left, pair.Right)] = pair.XAdvance;
        }

        return new InterfaceFont(face: face, kerning: kerning);
    }
    /// <summary>Lays a single line of text out at an em size.</summary>
    /// <param name="text">The text.</param>
    /// <param name="em">The em size, in logical units.</param>
    /// <param name="width">The line's advance width, in logical units.</param>
    /// <returns>Each glyph and its pen position.</returns>
    public IReadOnlyList<InterfaceGlyph> Lay(string text, float em, out float width) {
        ArgumentNullException.ThrowIfNull(argument: text);

        var glyphs = new List<InterfaceGlyph>(capacity: text.Length);
        var scale = (em / m_face.UnitsPerEm);
        var pen = 0f;
        var previous = (ushort)0;
        var hasPrevious = false;

        for (var index = 0; (index < text.Length); index++) {
            var codePoint = char.ConvertToUtf32(s: text, index: index);
            var length = (char.IsHighSurrogate(c: text[index]) ? 2 : 1);
            var glyph = m_face.GetGlyphId(codePoint: codePoint);

            if (hasPrevious && m_kerning.TryGetValue(key: (previous, glyph), value: out var kern)) {
                pen += (kern * scale);
            }

            glyphs.Add(item: new InterfaceGlyph(Text: text.Substring(startIndex: index, length: length), X: pen));
            pen += (m_face.GetAdvanceWidth(glyphId: glyph) * scale);
            previous = glyph;
            hasPrevious = true;
            index += (length - 1);
        }

        width = pen;

        return glyphs;
    }
}
