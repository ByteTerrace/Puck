using Puck.Abstractions;
using Puck.Confinement;
using System.Buffers.Binary;
using Puck.Text;

namespace Puck.Overlays;

/// <summary>
/// A generated SDF glyph atlas flattened into a per-glyph, contiguous signed-distance cell pack — the form every 2D
/// overlay surface carries in its single storage buffer (one RGBA texel per <see cref="uint"/>, little-endian
/// R|G|B|A) so it samples the field with no second texture binding. The source atlas is generated with
/// <see cref="GenerationOptions"/> (one tightly padded rectangle per printable-ASCII glyph, plus this instance's own
/// appended icon glyphs — see <see cref="TryCreate"/>), and each glyph's rectangle is placed into one shared
/// monospace cell box, so every glyph's block has the same size; a shader reconstructs each edge with per-channel
/// bilinear sampling + MEDIAN-OF-3 + a screenPxRange coverage ramp (see <c>Assets/Shaders/overlay-common.hlsli</c>).
/// Carrying all four channels is what graduates the overlays to true multi-channel reconstruction: a replicated
/// single-channel atlas medians to exactly its own value, while a true MTSDF atlas medians to sharp corners.
/// <para>
/// A cell is the distance-field box around the pen position, padding included, so it is wider than the glyph's advance
/// (the JetBrains Mono cell is 47 texels, its advance 28.8): text advances by <see cref="Advance"/>, and neighbouring
/// cells overlap. The words end in a per-glyph metric table, <see cref="MetricWords"/> words per glyph from
/// <see cref="MetricBaseWords"/>: the pen origin's offset from the cell's left edge, then the glyph's advance, both
/// float atlas texels. A shader places glyph <c>g</c>'s cell at its pen position minus that offset.
/// </para>
/// </summary>
/// <remarks>
/// <see cref="TryCreate"/> is a pure function of whatever <see cref="FontAtlas"/> and appended codepoint list it is
/// given (the atlas <see cref="GenerationOptions"/> asked for), so it returns <see langword="null"/> only when the
/// atlas itself is <see langword="null"/> or was not generated at the pack's size — never by reaching into a global.
/// ASCII-95 (<see cref="FirstChar"/>..<see cref="FirstChar"/>+<see cref="AsciiGlyphCount"/>-1) occupies indices
/// 0..94 always; a caller's appended icon codepoints occupy indices <see cref="AsciiGlyphCount"/>.. in the ORDER the
/// caller supplied them (index = AsciiGlyphCount + i for the i-th entry) — the caller is the single source of truth
/// for that ordering (see <c>Puck.World.WorldIconTable</c>), never re-derived here. A wider ASCII charset would page
/// glyphs (non-Latin), not extend this one.
/// </remarks>
public sealed class OverlayGlyphSdfPack {
    private const int HashStart = 32;
    private const int PackHashBytes = Puck.Maths.IdentityKeyBuilder.SizeInBytes;
    private const int PackHeaderBytes = (((sizeof(uint) * 6) + (sizeof(float) * 2)) + (PackHashBytes * 3));
    // The pack is ~1.4 MiB of flattened cells (larger once a world appends icon glyphs), and building it generates an
    // MTSDF atlas for every glyph it carries. The binary artifact below persists the finished pack, keyed by the
    // identity key of the font bytes, of the code that generated and flattened it, AND of the appended codepoint list
    // (in caller order — a different world's icon repertoire is a different pack), so a warm start with the SAME
    // repertoire reads the file and never generates. A miss is derived again; OverlayGlyphAtlasSet.LoadOverlayPack
    // orchestrates.

    // 'P','O','G','P' + format version; raise the version whenever the pack layout changes.
    private const uint PackMagic = 0x50474F50u;
    private const uint PackVersion = 6u;
    // The pack's cell box, in texels at EmTexels to the em, relative to the pen origin (x right, y up): the box every
    // glyph's block is cut from, whatever size its own generated rectangle is. It is JetBrains Mono's, centred on its
    // 0.6 em advance with room for the distance band either side and for the face's tallest and deepest icons. The
    // screen scale of overlay text is the on-screen cell height over CellHeight, so these stay fixed
    // (DesignTokens.Glyph.CellAspectRatio is the other side).
    private const int CellHeight = 83;
    private const int CellLeft = -9;
    private const int CellTop = 60;
    private const int CellWidth = 47;
    private const int GenerationPadding = 6;

    /// <summary>The number of glyphs in the ASCII block (printable ASCII 0x20-0x7E).</summary>
    public const int AsciiGlyphCount = (0x7F - 0x20);
    /// <summary>The signed-distance band width the source atlas is generated with, in atlas texels.</summary>
    public const float DistanceRangeTexels = 6f;
    /// <summary>The em size, in atlas texels, the source atlas is generated at.</summary>
    public const int EmTexels = 48;
    /// <summary>The first code point in the ASCII block (space).</summary>
    public const int FirstChar = 0x20;
    /// <summary>The words each glyph's entry in the metric table holds: the pen origin's offset from the cell's left
    /// edge, then the advance, both float atlas texels. KEEP IN SYNC with <c>OverlayGlyphOrigin</c> and
    /// <c>OverlayGlyphAdvance</c> in <c>overlay-common.hlsli</c>.</summary>
    public const int MetricWords = 2;

    private readonly uint[] m_words;

    private OverlayGlyphSdfPack(int atlasCellWidth, int atlasCellHeight, float distanceRange, float advance, uint[] words, int glyphCount) {
        Advance = advance;
        AtlasCellHeight = atlasCellHeight;
        AtlasCellWidth = atlasCellWidth;
        DistanceRange = distanceRange;
        GlyphCount = glyphCount;
        m_words = words;
    }

    /// <summary>Gets the font's monospace advance, in atlas texels: the pen step between neighbouring glyphs of a text run,
    /// narrower than <see cref="AtlasCellWidth"/>, whose cell carries the distance field's padding.</summary>
    public float Advance { get; }
    /// <summary>The source cell height, in atlas texels — the vertical extent of one glyph's block in
    /// <see cref="Words"/>.</summary>
    public int AtlasCellHeight { get; }
    /// <summary>The source cell width, in atlas texels — the horizontal stride of one glyph's block in
    /// <see cref="Words"/>.</summary>
    public int AtlasCellWidth { get; }
    /// <summary>The signed-distance band width, in atlas texels — the screenPxRange numerator.</summary>
    public float DistanceRange { get; }
    /// <summary>The total glyph count this pack carries: <see cref="AsciiGlyphCount"/> plus however many codepoints
    /// were appended at <see cref="TryCreate"/>.</summary>
    public int GlyphCount { get; }
    /// <summary>Gets the first word of the per-glyph metric table, just past the last glyph's cell.</summary>
    public int MetricBaseWords => ((GlyphCount * AtlasCellWidth) * AtlasCellHeight);
    /// <summary>Gets the pack's words, the storage-buffer upload view: the per-glyph contiguous SDF texels, one RGBA texel
    /// per <see cref="uint"/> (little-endian R|G|B|A), word index of glyph g's atlas texel (x, y)
    /// <c>((g * AtlasCellWidth * AtlasCellHeight) + (y * AtlasCellWidth) + x)</c>; then, from
    /// <see cref="MetricBaseWords"/>, <see cref="MetricWords"/> float words per glyph (see <see cref="OriginOf"/> and
    /// <see cref="AdvanceOf"/>).</summary>
    public ReadOnlySpan<uint> Words => m_words;

    /// <summary>Returns the advance of one glyph, in atlas texels.</summary>
    /// <param name="glyph">The glyph index, below <see cref="GlyphCount"/>.</param>
    /// <returns>The glyph's advance.</returns>
    public float AdvanceOf(int glyph) => BitConverter.UInt32BitsToSingle(value: m_words[((MetricBaseWords + (glyph * MetricWords)) + 1)]);
    /// <summary>Returns where one glyph's pen origin lies in its cell, in atlas texels from the cell's left edge.</summary>
    /// <param name="glyph">The glyph index, below <see cref="GlyphCount"/>.</param>
    /// <returns>The pen origin's offset.</returns>
    public float OriginOf(int glyph) => BitConverter.UInt32BitsToSingle(value: m_words[(MetricBaseWords + (glyph * MetricWords))]);

    /// <summary>Reads a prepacked artifact, returning <see langword="null"/> when the file is absent, malformed, a
    /// different format version or shape, or keyed to different inputs (another font, another build of the code that
    /// generates the pack, or a different appended codepoint list).</summary>
    /// <param name="path">The artifact path.</param>
    /// <param name="fontHash">The identity key of the current font file's bytes.</param>
    /// <param name="buildHash">The identity key of the code that generates the pack.</param>
    /// <param name="extraHash">The identity key of the current appended codepoint list (zero bytes when none).</param>
    internal static OverlayGlyphSdfPack? TryReadPack(string path, ReadOnlySpan<byte> fontHash, ReadOnlySpan<byte> buildHash, ReadOnlySpan<byte> extraHash) {
        byte[] bytes;

        try {
            if (!File.Exists(path: path)) {
                return null;
            }

            bytes = File.ReadAllBytes(path: path);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }

        if (bytes.Length < PackHeaderBytes) {
            return null;
        }

        var span = bytes.AsSpan();

        if (
            (BinaryPrimitives.ReadUInt32LittleEndian(source: span) != PackMagic) ||
            (BinaryPrimitives.ReadUInt32LittleEndian(source: span[4..]) != PackVersion)
        ) {
            return null;
        }

        var cellWidth = BinaryPrimitives.ReadInt32LittleEndian(source: span[8..]);
        var cellHeight = BinaryPrimitives.ReadInt32LittleEndian(source: span[12..]);
        var distanceRange = BinaryPrimitives.ReadSingleLittleEndian(source: span[16..]);
        var wordCount = BinaryPrimitives.ReadInt32LittleEndian(source: span[20..]);
        var glyphCount = BinaryPrimitives.ReadInt32LittleEndian(source: span[24..]);
        var advance = BinaryPrimitives.ReadSingleLittleEndian(source: span[28..]);

        if (
            !span.Slice(
            length: PackHashBytes,
            start: HashStart
        ).SequenceEqual(other: fontHash) ||
            !span.Slice(
            length: PackHashBytes,
            start: (HashStart + PackHashBytes)
        ).SequenceEqual(other: buildHash) ||
            !span.Slice(
            length: PackHashBytes,
            start: (HashStart + (PackHashBytes * 2))
        ).SequenceEqual(other: extraHash)
        ) {
            return null;
        }

        if (
            (cellWidth <= 0) ||
            (cellHeight <= 0) ||
            !float.IsFinite(f: distanceRange) || (distanceRange <= 0) ||
            !float.IsFinite(f: advance) || (advance <= 0) ||
            (glyphCount < AsciiGlyphCount) ||
            (wordCount <= 0) ||
            (((((long)cellWidth) * cellHeight) + MetricWords) > (wordCount / glyphCount)) ||
            (wordCount != (((long)glyphCount) * ((((long)cellWidth) * cellHeight) + MetricWords))) ||
            (bytes.Length != (PackHeaderBytes + (((long)wordCount) * sizeof(uint))))
        ) {
            return null;
        }

        var words = new uint[wordCount];
        var payload = span[PackHeaderBytes..];

        for (var index = 0; (index < wordCount); index++) {
            words[index] = BinaryPrimitives.ReadUInt32LittleEndian(source: payload[(index * sizeof(uint))..]);
        }

        return new OverlayGlyphSdfPack(
            advance: advance,
            atlasCellHeight: cellHeight,
            atlasCellWidth: cellWidth,
            distanceRange: distanceRange,
            glyphCount: glyphCount,
            words: words
        );
    }
    /// <summary>Writes this pack as the prepacked artifact (atomic temp-then-move, so a concurrent reader never sees
    /// a torn file). A write failure is narrated once and swallowed — the cache is an optimization, never a gate.</summary>
    /// <param name="path">The artifact path.</param>
    /// <param name="fontHash">The identity key of the source font file's bytes.</param>
    /// <param name="buildHash">The identity key of the code that generated the pack.</param>
    /// <param name="extraHash">The identity key of the appended codepoint list (zero bytes when none).</param>
    internal void WritePack(string path, ReadOnlySpan<byte> fontHash, ReadOnlySpan<byte> buildHash, ReadOnlySpan<byte> extraHash) {
        var bytes = new byte[(PackHeaderBytes + (m_words.Length * sizeof(uint)))];
        var span = bytes.AsSpan();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: span,
            value: PackMagic
        );
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: span[4..],
            value: PackVersion
        );
        BinaryPrimitives.WriteInt32LittleEndian(
            destination: span[8..],
            value: AtlasCellWidth
        );
        BinaryPrimitives.WriteInt32LittleEndian(
            destination: span[12..],
            value: AtlasCellHeight
        );
        BinaryPrimitives.WriteSingleLittleEndian(
            destination: span[16..],
            value: DistanceRange
        );
        BinaryPrimitives.WriteInt32LittleEndian(
            destination: span[20..],
            value: m_words.Length
        );
        BinaryPrimitives.WriteInt32LittleEndian(
            destination: span[24..],
            value: GlyphCount
        );
        BinaryPrimitives.WriteSingleLittleEndian(
            destination: span[28..],
            value: Advance
        );
        fontHash.CopyTo(destination: span.Slice(
            length: PackHashBytes,
            start: HashStart
        ));
        buildHash.CopyTo(destination: span.Slice(
            length: PackHashBytes,
            start: (HashStart + PackHashBytes)
        ));
        extraHash.CopyTo(destination: span.Slice(
            length: PackHashBytes,
            start: (HashStart + (PackHashBytes * 2))
        ));

        var payload = span[PackHeaderBytes..];

        for (var index = 0; (index < m_words.Length); index++) {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: payload[(index * sizeof(uint))..],
                value: m_words[index]
            );
        }

        try {
            AtomicFile.WriteAllBytes(
                bytes: bytes,
                path: path
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            EngineDiagnostics.For(source: "Puck.Overlays")?.WriteLine(value: $"[Puck.Overlays] could not persist the overlay glyph pack '{path}' ({exception.Message}); the next start decodes the full atlas again.");
        }
    }

    /// <summary>The glyph index of a code point within the ASCII block, or -1 when it is outside the printable-ASCII
    /// range.</summary>
    public static int GlyphIndex(int codePoint) =>
        (((codePoint >= FirstChar) && (codePoint < (FirstChar + AsciiGlyphCount)))
            ? (codePoint - FirstChar)
            : -1
        );
    /// <summary>Returns the options a pack's source atlas is generated with: the printable-ASCII block plus
    /// <paramref name="extraCodePoints"/>, at <see cref="EmTexels"/> texels to the em with a
    /// <see cref="DistanceRangeTexels"/>-texel distance band.</summary>
    /// <param name="extraCodePoints">Additional codepoints appended after the ASCII block, in caller order.</param>
    /// <returns>The generation options.</returns>
    public static FontAtlasGenerationOptions GenerationOptions(IReadOnlyList<int>? extraCodePoints = null) {
        var tokens = new List<string>(capacity: (1 + (extraCodePoints?.Count ?? 0))) {
            $"U+{FirstChar:X4}-U+{((FirstChar + AsciiGlyphCount) - 1):X4}",
        };

        foreach (var codePoint in (extraCodePoints ?? [])) {
            tokens.Add(item: $"U+{codePoint:X4}");
        }

        return new FontAtlasGenerationOptions {
            AllowedCodePointRanges = tokens,
            DistanceRange = DistanceRangeTexels,
            FontPixelSize = EmTexels,
            Padding = GenerationPadding,
        };
    }
    /// <summary>Flattens a generated SDF atlas into the per-glyph cell pack: the ASCII block (indices 0..94) plus, in
    /// order, one cell per entry of <paramref name="extraCodePoints"/> (index = <see cref="AsciiGlyphCount"/> + i —
    /// the caller's own ordering, never re-derived). Each glyph's rectangle is placed into the pack's one cell box
    /// by its pen-relative position, the rest of the cell left outside the field (zero), and ink beyond the box is
    /// clipped. Returns <see langword="null"/> when <paramref name="monoFont"/> is <see langword="null"/>, has no
    /// image, was not generated at <see cref="EmTexels"/> and <see cref="DistanceRangeTexels"/>, or declares no ASCII
    /// glyph advance. A requested extra codepoint the font does not declare leaves a blank cell — the same gap the
    /// ASCII block's own boundless glyphs (e.g. space) take.</summary>
    /// <param name="monoFont">The source atlas, generated with <see cref="GenerationOptions"/>.</param>
    /// <param name="extraCodePoints">Additional codepoints appended after the ASCII block, in caller order.</param>
    public static OverlayGlyphSdfPack? TryCreate(FontAtlas? monoFont, IReadOnlyList<int>? extraCodePoints = null) {
        if (
            (monoFont is not { ImageData: { } image } font) ||
            (font.Size != EmTexels) ||
            (font.DistanceRange != DistanceRangeTexels) ||
            (image.Width != font.Width) ||
            (image.Height != font.Height)
        ) {
            return null;
        }

        // The monospace advance, from the first ASCII glyph the font declares (space has an advance but no ink).
        FontAtlasGlyph? probed = null;

        for (var unicode = FirstChar; ((unicode < (FirstChar + AsciiGlyphCount)) && (probed is null)); unicode++) {
            if (font.TryGetGlyph(
                glyph: out var probe,
                unicode: unicode
            )) {
                probed = probe;
            }
        }

        // Plane bounds are em units and atlas bounds texels, Size texels to the em. The probe's advance is the run
        // advance: the grid is monospace.
        var advance = ((probed?.Advance ?? 0f) * font.Size);

        if (!float.IsFinite(f: advance) || (advance <= 0)) {
            return null;
        }

        var extraCount = (extraCodePoints?.Count ?? 0);
        var glyphCount = (AsciiGlyphCount + extraCount);
        var cellStride = (CellWidth * CellHeight);
        var metricBase = (glyphCount * cellStride);
        var words = new uint[(metricBase + (glyphCount * MetricWords))];

        // A glyph's generated rectangle is a padded box whose left column sits at pen-relative texel Round(plane.Left * Size)
        // and whose top row at Round(-plane.Top * Size) (y down from the baseline), so its texel (k, l) is the cell
        // box's texel (k + that column - CellLeft, l + that row + CellTop).
        void CopyGlyphCell(int glyphIndex, FontAtlasBounds bounds, FontAtlasBounds plane) {
            var pixels = image.RgbaPixels;
            var glyphBase = (glyphIndex * cellStride);
            var left = ((int)bounds.Left);
            var top = ((int)bounds.Top);
            var width = (((int)bounds.Right) - left);
            var height = (((int)bounds.Bottom) - top);
            var column0 = (((int)MathF.Round(x: (plane.Left * font.Size))) - CellLeft);
            var row0 = (((int)MathF.Round(x: (-plane.Top * font.Size))) + CellTop);

            for (var y = Math.Max(val1: 0, val2: row0); (y < Math.Min(val1: CellHeight, val2: (row0 + height))); y++) {
                for (var x = Math.Max(val1: 0, val2: column0); (x < Math.Min(val1: CellWidth, val2: (column0 + width))); x++) {
                    var sourceBase = ((((top + (y - row0)) * image.Width) + (left + (x - column0))) * 4);

                    // All four channels ride along (little-endian R|G|B|A); overlays median RGB at shade time.
                    words[((glyphBase + (y * CellWidth)) + x)] =
                        pixels[sourceBase]
                        | (((uint)pixels[(sourceBase + 1)]) << 8)
                        | (((uint)pixels[(sourceBase + 2)]) << 16)
                        | (((uint)pixels[(sourceBase + 3)]) << 24);
                }
            }
        }

        for (var index = 0; (index < glyphCount); index++) {
            var glyphAdvance = advance;

            if (font.TryGetGlyph(
                glyph: out var glyph,
                unicode: ((index < AsciiGlyphCount)
                    ? (FirstChar + index)
                    : extraCodePoints![(index - AsciiGlyphCount)])
            )) {
                glyphAdvance = (glyph.Advance * font.Size);

                if ((glyph.AtlasBounds is { } bounds) && (glyph.PlaneBounds is { } plane)) {
                    CopyGlyphCell(
                        bounds: bounds,
                        glyphIndex: index,
                        plane: plane
                    );
                }
            }

            // The pen origin lies the same distance in from every cell's left edge, so the metric table carries one value.
            words[(metricBase + (index * MetricWords))] = BitConverter.SingleToUInt32Bits(value: -CellLeft);
            words[((metricBase + (index * MetricWords)) + 1)] = BitConverter.SingleToUInt32Bits(value: glyphAdvance);
        }

        return new OverlayGlyphSdfPack(
            advance: advance,
            atlasCellHeight: CellHeight,
            atlasCellWidth: CellWidth,
            distanceRange: font.DistanceRange,
            glyphCount: glyphCount,
            words: words
        );
    }
}
