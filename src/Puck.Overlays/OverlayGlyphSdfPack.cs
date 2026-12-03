using Puck.Abstractions;
using Puck.Confinement;
using System.Buffers.Binary;
using Puck.Text;

namespace Puck.Overlays;

/// <summary>
/// A shared SDF glyph atlas flattened into a per-glyph, contiguous signed-distance cell pack — the form every 2D
/// overlay surface carries in its single storage buffer (one RGBA texel per <see cref="uint"/>, little-endian
/// R|G|B|A) so it samples the field with no second texture binding. The source atlas is a uniform monospace grid
/// (one cell per printable-ASCII glyph, plus this instance's own appended icon glyphs — see <see cref="TryCreate"/>),
/// so each glyph's cell is copied out into a tightly packed block; a shader reconstructs each edge with per-channel
/// bilinear sampling + MEDIAN-OF-3 + a screenPxRange coverage ramp (see <c>Assets/Shaders/overlay-common.hlsli</c>).
/// Carrying all four channels is what graduates the overlays to true multi-channel reconstruction: a replicated
/// single-channel atlas medians to exactly its own value, while a true MTSDF atlas medians to sharp corners.
/// <para>
/// A cell is the glyph's distance-field box, padding included, so it is wider than the glyph's advance (the shipped
/// JetBrains Mono cell is 47 texels, its advance 28.8): text advances by <see cref="Advance"/>, and neighbouring cells
/// overlap. Where the pen origin sits inside a cell differs per glyph (the atlas centres each glyph's ink in its
/// cell), so the words end in a per-glyph metric table, <see cref="MetricWords"/> words per glyph from
/// <see cref="MetricBaseWords"/>: the pen origin's offset from the cell's left edge, then the glyph's advance, both
/// float atlas texels. A shader places glyph <c>g</c>'s cell at its pen position minus that offset.
/// </para>
/// </summary>
/// <remarks>
/// <see cref="TryCreate"/> is a pure function of whatever <see cref="FontAtlas"/> and appended codepoint list it is
/// given (typically <see cref="OverlayGlyphAtlasSet.MonoFont"/>), so it returns <see langword="null"/> only when the
/// atlas itself is <see langword="null"/> or carries no usable glyph bounds — never by reaching into a global.
/// ASCII-95 (<see cref="FirstChar"/>..<see cref="FirstChar"/>+<see cref="AsciiGlyphCount"/>-1) occupies indices
/// 0..94 always; a caller's appended icon codepoints occupy indices <see cref="AsciiGlyphCount"/>.. in the ORDER the
/// caller supplied them (index = AsciiGlyphCount + i for the i-th entry) — the caller is the single source of truth
/// for that ordering (see <c>Puck.World.WorldIconTable</c>), never re-derived here. A wider ASCII charset would page
/// glyphs (non-Latin), not extend this one.
/// </remarks>
public sealed class OverlayGlyphSdfPack {
    private const int PackHashBytes = Puck.Maths.IdentityKeyBuilder.SizeInBytes;
    private const int HashStart = 32;
    private const int PackHeaderBytes = (((sizeof(uint) * 6) + (sizeof(float) * 2)) + (PackHashBytes * 3));
    // The pack is ~1.4 MiB of already-flattened cells (larger once a world appends icon glyphs), but building it
    // from the atlas decodes the WHOLE combined MTSDF PNG (4435x4440 RGBA ~79 MiB, >=150 MiB transient with the
    // decoder's scanlines) at every startup. The binary artifact below persists the finished pack beside the atlas,
    // keyed by the identity key of the source PNG bytes, the mono-layout JSON bytes, AND the appended codepoint list (in
    // caller order — a different world's icon repertoire is a different pack), so a warm start with the SAME
    // repertoire reads 1.4-ish MiB and never touches the image decoder. Written on first run (a rebake changes the
    // key and rebuilds); OverlayGlyphAtlasSet.LoadOverlayPack orchestrates.

    // 'P','O','G','P' + format version; raise the version whenever the pack layout changes.
    private const uint PackMagic = 0x50474F50u;
    private const uint PackVersion = 5u;

    /// <summary>The number of glyphs in the ASCII block (printable ASCII 0x20-0x7E).</summary>
    public const int AsciiGlyphCount = (0x7F - 0x20);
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
    public int MetricBaseWords => (GlyphCount * AtlasCellWidth * AtlasCellHeight);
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
    /// different format version or shape, or keyed to different source bytes (a rebaked atlas or a different appended
    /// codepoint list).</summary>
    /// <param name="path">The artifact path.</param>
    /// <param name="pngHash">The identity key of the current combined-atlas PNG bytes.</param>
    /// <param name="jsonHash">The identity key of the current mono layout JSON bytes.</param>
    /// <param name="extraHash">The identity key of the current appended codepoint list (zero bytes when none).</param>
    internal static OverlayGlyphSdfPack? TryReadPack(string path, ReadOnlySpan<byte> pngHash, ReadOnlySpan<byte> jsonHash, ReadOnlySpan<byte> extraHash) {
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
        ).SequenceEqual(other: pngHash) ||
            !span.Slice(
            length: PackHashBytes,
            start: (HashStart + PackHashBytes)
        ).SequenceEqual(other: jsonHash) ||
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
    /// <param name="pngHash">The identity key of the source combined-atlas PNG bytes.</param>
    /// <param name="jsonHash">The identity key of the source mono layout JSON bytes.</param>
    /// <param name="extraHash">The identity key of the appended codepoint list (zero bytes when none).</param>
    internal void WritePack(string path, ReadOnlySpan<byte> pngHash, ReadOnlySpan<byte> jsonHash, ReadOnlySpan<byte> extraHash) {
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
        pngHash.CopyTo(destination: span.Slice(
            length: PackHashBytes,
            start: HashStart
        ));
        jsonHash.CopyTo(destination: span.Slice(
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
    /// <summary>Flattens a shared SDF atlas into the per-glyph cell pack: the ASCII block (indices 0..94) plus, in
    /// order, one cell per entry of <paramref name="extraCodePoints"/> (index = <see cref="AsciiGlyphCount"/> + i —
    /// the caller's own ordering, never re-derived). Returns <see langword="null"/> when <paramref name="monoFont"/>
    /// is <see langword="null"/>, carries no usable ASCII glyph bounds or advance, a requested cell is not an equal-sized,
    /// pixel-aligned rectangle contained in the image, or a glyph with a cell has no plane bounds to place its pen
    /// origin. Integer edges and half-integer texel-center bounds are
    /// supported; center bounds include both endpoint texels. Variable-cell generated atlases require the layout-based
    /// text path, not this fixed-grid pack. A requested extra codepoint the font does
    /// not declare leaves a blank cell — the same gap the ASCII block's own boundless glyphs (e.g. space) take.</summary>
    /// <param name="monoFont">The source atlas — a uniform-grid mono atlas (typically
    /// <see cref="OverlayGlyphAtlasSet.MonoFont"/>).</param>
    /// <param name="extraCodePoints">Additional codepoints appended after the ASCII block, in caller order.</param>
    public static OverlayGlyphSdfPack? TryCreate(FontAtlas? monoFont, IReadOnlyList<int>? extraCodePoints = null) {
        if (monoFont is not { ImageData: { } image } font) {
            return null;
        }

        // Probe the first glyph that HAS atlas bounds for the uniform cell size — SPACE carries no bounds in the
        // committed atlas (no ink, no cell); boundless glyphs stay blank cells in the pack.
        FontAtlasGlyph? probed = null;

        for (var unicode = FirstChar; ((unicode < (FirstChar + AsciiGlyphCount)) && (probed is null)); unicode++) {
            if (
                font.TryGetGlyph(
                glyph: out var probe,
                unicode: unicode
            ) &&
                (probe.AtlasBounds is not null)
            ) {
                probed = probe;
            }
        }

        if (probed is not { AtlasBounds: { } probeBounds }) {
            return null;
        }

        // Plane bounds are em units and atlas bounds texels, Size texels to the em. The probe's advance is the run
        // advance: the grid is monospace.
        var advance = (probed.Advance * font.Size);

        if (!float.IsFinite(f: advance) || (advance <= 0)) {
            return null;
        }

        // The shipped msdf-atlas-gen grid describes the first and last texel centers (.5), not outer pixel
        // edges. Include both endpoints rather than rounding away a row/column (or rejecting the whole atlas).
        // GlyphGeometry::getQuadAtlasBounds: https://github.com/Chlumsky/msdf-atlas-gen/blob/master/msdf-atlas-gen/GlyphGeometry.cpp
        static bool PixelRectangle(FontAtlasBounds bounds) =>
            (float.IsFinite(f: bounds.Left) && float.IsFinite(f: bounds.Top) && float.IsFinite(f: bounds.Right) && float.IsFinite(f: bounds.Bottom) &&
            (bounds.Right > bounds.Left) && (bounds.Bottom > bounds.Top) &&
            ((bounds.Left * 2) == MathF.Truncate(x: (bounds.Left * 2))) &&
            ((bounds.Top * 2) == MathF.Truncate(x: (bounds.Top * 2))) &&
            ((bounds.Right - bounds.Left) == MathF.Truncate(x: (bounds.Right - bounds.Left))) &&
            ((bounds.Bottom - bounds.Top) == MathF.Truncate(x: (bounds.Bottom - bounds.Top))));

        if (!PixelRectangle(bounds: probeBounds) || (probeBounds.Left < 0) || (probeBounds.Top < 0) ||
            (probeBounds.Right > image.Width) || (probeBounds.Bottom > image.Height)) { return null; }
        var atlasCellWidth = ((int)(MathF.Ceiling(x: probeBounds.Right) - MathF.Floor(x: probeBounds.Left)));
        var atlasCellHeight = ((int)(MathF.Ceiling(x: probeBounds.Bottom) - MathF.Floor(x: probeBounds.Top)));

        bool FitsCell(FontAtlasBounds bounds) =>
            (PixelRectangle(bounds: bounds) &&
            ((MathF.Ceiling(x: bounds.Right) - MathF.Floor(x: bounds.Left)) == atlasCellWidth) &&
            ((MathF.Ceiling(x: bounds.Bottom) - MathF.Floor(x: bounds.Top)) == atlasCellHeight) &&
            (bounds.Left >= 0) && (bounds.Top >= 0) && (bounds.Right <= image.Width) && (bounds.Bottom <= image.Height));

        var extraCount = (extraCodePoints?.Count ?? 0);
        var cellStrideLong = (((long)atlasCellWidth) * atlasCellHeight);
        var glyphCountLong = (((long)AsciiGlyphCount) + extraCount);

        if ((cellStrideLong + MetricWords) > ((Array.MaxLength / sizeof(uint)) / glyphCountLong)) { return null; }
        if (
            (image.Width != font.Width) ||
            (image.Height != font.Height) ||
            !float.IsFinite(f: font.DistanceRange) ||
            (font.DistanceRange <= 0)
        ) {
            return null;
        }
        for (var index = 0; (index < (((long)AsciiGlyphCount) + extraCount)); index++) {
            var unicode = ((index < AsciiGlyphCount)
                ? (FirstChar + index)
                : extraCodePoints![(index - AsciiGlyphCount)]
            );

            if (
                font.TryGetGlyph(
                glyph: out var glyph,
                unicode: unicode
            ) &&
                (glyph.AtlasBounds is { } bounds) &&
                (!FitsCell(bounds: bounds) || (glyph.PlaneBounds is not { } plane) || !float.IsFinite(f: plane.Left) || !float.IsFinite(f: glyph.Advance))
            ) {
                return null;
            }
        }
        var cellStride = ((int)cellStrideLong);
        var glyphCount = (AsciiGlyphCount + extraCount);
        var metricBase = (glyphCount * cellStride);
        var words = new uint[(metricBase + (glyphCount * MetricWords))];
        var imageWidth = image.Width;
        var imageHeight = image.Height;

        void CopyGlyphCell(int glyphIndex, FontAtlasBounds bounds) {
            var pixels = image.RgbaPixels;
            var left = ((int)MathF.Floor(x: bounds.Left));
            var top = ((int)MathF.Floor(x: bounds.Top));
            var glyphBase = (glyphIndex * cellStride);

            for (var y = 0; (y < atlasCellHeight); y++) {
                var sourceY = Math.Clamp(
                    max: (imageHeight - 1),
                    min: 0,
                    value: (top + y)
                );

                for (var x = 0; (x < atlasCellWidth); x++) {
                    var sourceX = Math.Clamp(
                        max: (imageWidth - 1),
                        min: 0,
                        value: (left + x)
                    );
                    var sourceBase = (((sourceY * imageWidth) + sourceX) * 4);

                    // All four channels ride along (little-endian R|G|B|A); overlays median RGB at shade time.
                    words[((glyphBase + (y * atlasCellWidth)) + x)] =
                        pixels[sourceBase]
                        | (((uint)pixels[(sourceBase + 1)]) << 8)
                        | (((uint)pixels[(sourceBase + 2)]) << 16)
                        | (((uint)pixels[(sourceBase + 3)]) << 24);
                }
            }
        }

        for (var index = 0; (index < glyphCount); index++) {
            var origin = 0f;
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
                        glyphIndex: index
                    );
                    // The cell starts at floor(bounds.Left), and bounds.Left is the plane's left edge: the pen
                    // origin lies plane.Left em to its left.
                    origin = ((bounds.Left - MathF.Floor(x: bounds.Left)) - (plane.Left * font.Size));
                }
            }

            words[(metricBase + (index * MetricWords))] = BitConverter.SingleToUInt32Bits(value: origin);
            words[((metricBase + (index * MetricWords)) + 1)] = BitConverter.SingleToUInt32Bits(value: glyphAdvance);
        }

        return new OverlayGlyphSdfPack(
            advance: advance,
            atlasCellHeight: atlasCellHeight,
            atlasCellWidth: atlasCellWidth,
            distanceRange: font.DistanceRange,
            glyphCount: glyphCount,
            words: words
        );
    }
}
