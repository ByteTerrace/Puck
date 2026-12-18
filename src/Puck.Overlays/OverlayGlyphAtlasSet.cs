using Puck.Abstractions;
using Puck.Maths;
using Puck.Text;

namespace Puck.Overlays;

/// <summary>
/// Derives the glyph pack overlay glyph consumers share — the console panel, the binding bar, and the editor HUD —
/// from the vendored mono font (<c>source/JetBrainsMono-Regular.ttf</c> under a caller-supplied assets root), whose
/// MTSDF glyphs <see cref="OverlayGlyphSdfPack"/> flattens. The pack is a derived product: generated in
/// process with <see cref="ManagedFontAtlasGenerator"/> and cached beside the font keyed by the font's bytes, the code
/// that built it and the icon repertoire, so a warm start reads the finished file and a missing or stale one is
/// derived again. When the font is absent or unusable the pack is <see langword="null"/>, reported once to
/// <see cref="EngineDiagnostics"/>.
/// </summary>
public sealed class OverlayGlyphAtlasSet {
    private const string FontPath = "source/JetBrainsMono-Regular.ttf";
    private const string OverlayPackName = "overlay-glyphs.pack";

    private readonly string m_fontsDirectory;
    private readonly string m_packsDirectory;

    /// <summary>Initializes a new instance of the <see cref="OverlayGlyphAtlasSet"/> class over an assets root.</summary>
    /// <param name="fontsDirectory">The directory holding <c>source/JetBrainsMono-Regular.ttf</c>.</param>
    /// <param name="packsDirectory">The directory the derived packs are cached in; <paramref name="fontsDirectory"/> when
    /// <see langword="null"/>. A host whose fonts ship in an installed version names a directory of the person's own, so
    /// nothing is written into the install.</param>
    /// <exception cref="ArgumentException"><paramref name="fontsDirectory"/> is <see langword="null"/>, empty, or whitespace.</exception>
    public OverlayGlyphAtlasSet(string fontsDirectory, string? packsDirectory = null) {
        if (string.IsNullOrWhiteSpace(value: fontsDirectory)) {
            throw new ArgumentException(
                message: "A fonts directory must be provided.",
                paramName: nameof(fontsDirectory)
            );
        }

        m_fontsDirectory = fontsDirectory;
        m_packsDirectory = (packsDirectory ?? fontsDirectory);
    }

    // The appended codepoint list's key contribution — plain int32 little-endian, in caller order, so two callers
    // requesting the same repertoire in the same order (the ordinary case: one WorldIconTable per boot) hash equal.
    private static void HashExtraCodePoints(IReadOnlyList<int>? codePoints, Span<byte> destination) {
        if ((codePoints is not { Count: > 0 })) {
            destination.Clear();

            return;
        }

        Span<byte> bytes = stackalloc byte[(codePoints.Count * sizeof(int))];

        for (var index = 0; (index < codePoints.Count); index++) {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
                destination: bytes[(index * sizeof(int))..],
                value: codePoints[index]
            );
        }

        IdentityKeyBuilder.KeyTo(content: bytes, destination: destination);
    }
    // The code that derives a pack is its identity too: the two assemblies' module ids change with their content, so a
    // rebuilt generator or flattener never reads a pack the earlier one made.
    private static void HashBuild(Span<byte> destination) {
        Span<byte> bytes = stackalloc byte[(2 * 16)];

        typeof(ManagedFontAtlasGenerator).Module.ModuleVersionId.TryWriteBytes(destination: bytes);
        typeof(OverlayGlyphSdfPack).Module.ModuleVersionId.TryWriteBytes(destination: bytes[16..]);
        IdentityKeyBuilder.KeyTo(content: bytes, destination: destination);
    }
    private static OverlayGlyphSdfPack? Derive(byte[] fontBytes, IReadOnlyList<int>? extraCodePoints) {
        try {
            return OverlayGlyphSdfPack.TryCreate(
                extraCodePoints: extraCodePoints,
                monoFont: new ManagedFontAtlasGenerator().Generate(request: new FontAtlasGenerationRequest {
                    FontBytes = fontBytes,
                    FontIdentifier = FontPath,
                    Options = OverlayGlyphSdfPack.GenerationOptions(extraCodePoints: extraCodePoints),
                })
            );
        } catch (ArgumentException exception) {
            EngineDiagnostics.For(source: "Puck.Overlays")?.WriteLine(value: $"[Puck.Overlays] the overlay font could not generate its glyphs ({exception.Message}); overlay text degrades to blank.");

            return null;
        }
    }

    /// <summary>
    /// Loads the overlay glyph pack for an icon repertoire: the cached file when it is keyed to the current font,
    /// code and repertoire, otherwise a pack generated from the font and cached again. Nonempty icon repertoires use
    /// separate <c>overlay-glyphs-{hash}.pack</c> files, so alternating worlds does not evict another repertoire. A
    /// failed cache write is reported and the pack returned anyway.
    /// </summary>
    /// <param name="extraCodePoints">Additional codepoints appended after the ASCII block, in caller order — an
    /// authored world's icon repertoire (see <c>Puck.World.WorldIconTable</c>); <see langword="null"/> or empty
    /// carries the ASCII block only.</param>
    /// <returns>The pack, or <see langword="null"/> when the font is absent or cannot be generated from.</returns>
    public OverlayGlyphSdfPack? LoadOverlayPack(IReadOnlyList<int>? extraCodePoints = null) {
        var fontPath = Path.Combine(
            path1: m_fontsDirectory,
            path2: FontPath
        );
        byte[] fontBytes;

        try {
            fontBytes = File.ReadAllBytes(path: fontPath);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            EngineDiagnostics.For(source: "Puck.Overlays")?.WriteLine(value: $"[Puck.Overlays] the overlay font '{fontPath}' could not be read ({exception.Message}); overlay text degrades to blank.");

            return null;
        }

        Span<byte> buildHash = stackalloc byte[IdentityKeyBuilder.SizeInBytes];
        Span<byte> extraHash = stackalloc byte[IdentityKeyBuilder.SizeInBytes];
        Span<byte> fontHash = stackalloc byte[IdentityKeyBuilder.SizeInBytes];

        IdentityKeyBuilder.KeyTo(content: fontBytes, destination: fontHash);
        HashBuild(destination: buildHash);
        HashExtraCodePoints(
            codePoints: extraCodePoints,
            destination: extraHash
        );

        var packPath = Path.Combine(
            path1: m_packsDirectory,
            path2: ((extraCodePoints is { Count: > 0 })
                ? $"overlay-glyphs-{Convert.ToHexStringLower(bytes: extraHash)}.pack"
                : OverlayPackName)
        );

        if (OverlayGlyphSdfPack.TryReadPack(
            buildHash: buildHash,
            extraHash: extraHash,
            fontHash: fontHash,
            path: packPath
        ) is { } cached) {
            return cached;
        }

        var built = Derive(
            extraCodePoints: extraCodePoints,
            fontBytes: fontBytes
        );

        built?.WritePack(
            buildHash: buildHash,
            extraHash: extraHash,
            fontHash: fontHash,
            path: packPath
        );

        return built;
    }
}
