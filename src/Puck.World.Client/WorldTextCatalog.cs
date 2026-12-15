using Puck.Assets;
using Puck.SdfVm;
using Puck.Text;

namespace Puck.World.Client;

/// <summary>Resolves a world's text by pin and exposes its packed atlas. The directory of a local document
/// supplies the index of available pins. Delivered documents never contribute a path.</summary>
public sealed class WorldTextCatalog {
    // One resolver for the process: every catalog shares its atlas cache, which is keyed by font content, so a world
    // shown through five screens rasterizes each font once. The cache is not thread-safe, hence the gate.
    private static readonly FontAtlasSourceResolver Fonts = new(assetSource: new FileSystemAssetSource(), pinned: WorldProjectionContent.Resolver);
    private static readonly Lock FontsGate = new();

    private TextFontCatalogDefinition? m_definition;
    private bool m_delivered;

    private static void PreflightContent(WorldDefinition definition, PackedFontAtlasCatalog catalog) {
        foreach (var creation in definition.Creations) {
            foreach (var run in (creation.Document.TextRuns ?? [])) {
                var atlas = catalog.Resolve(name: run.Font);

                foreach (var rune in run.Text.EnumerateRunes()) {
                    if (
                        (rune.Value is '\r' or '\n') ||
                        atlas.TryGetGlyph(
                        unicode: rune.Value,
                        glyph: out _
                    )
                    ) {
                        continue;
                    }

                    var fontName = (run.Font ?? catalog.DefaultFont);

                    throw new InvalidDataException(message: $"Creation '{creation.Id}' text font '{fontName}' does not contain authored scalar U+{rune.Value:X} in its generated subset.");
                }
            }
        }

        foreach (var screen in definition.Screens) {
            PreflightScreenText(
                catalog: catalog,
                source: screen.Source,
                subject: $"Screen {screen.Index}"
            );

            foreach (var entry in (screen.Magazine?.Entries ?? [])) {
                PreflightScreenText(
                    catalog: catalog,
                    source: entry,
                    subject: $"Screen {screen.Index} magazine entry"
                );
            }
        }

        foreach (var placement in definition.Placements) {
            foreach (var face in (placement.FaceSources ?? [])) {
                PreflightScreenText(
                    catalog: catalog,
                    source: face.Source,
                    subject: $"Placement '{placement.Id}' face '{face.Face}'"
                );
            }
        }
    }
    // A decal cell renders blank for a scalar outside the generated subset — the same silent gap the creation-run
    // preflight above refuses, so a text screen's lines cross the same gate (whitespace advances no glyph and is
    // exempt, exactly as the decal bake skips it).
    private static void PreflightScreenText(PackedFontAtlasCatalog catalog, WorldScreenSource source, string subject) {
        if (source is not WorldScreenSource.Text text) {
            return;
        }

        var atlas = catalog.Resolve(name: text.Font);

        foreach (var line in text.Lines) {
            foreach (var rune in line.EnumerateRunes()) {
                if (
                    System.Text.Rune.IsWhiteSpace(value: rune) ||
                    atlas.TryGetGlyph(
                    unicode: rune.Value,
                    glyph: out _
                )
                ) {
                    continue;
                }

                var fontName = (text.Font ?? catalog.DefaultFont);

                throw new InvalidDataException(message: $"{subject} text font '{fontName}' does not contain authored scalar U+{rune.Value:X} in its generated subset.");
            }
        }
    }
    private PackedFontAtlasCatalog Resolve(WorldDefinition definition, string? directory) {
        var text = (definition.Text ?? throw new ArgumentException(
            message: "The world declares no text catalog.",
            paramName: nameof(definition)
        ));
        PackedFontAtlasCatalog catalog;

        if (directory is not null) { WorldContentIndex.RegisterFonts(text, directory); }
        lock (FontsGate) {
            catalog = Fonts.ResolveCatalog(text, delivered: directory is null);
        }

        PreflightContent(
            catalog: catalog,
            definition: definition
        );

        return catalog;
    }

    /// <summary>Reconciles a definition using the process's content resolver.</summary>
    /// <param name="definition">The delivered definition.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A font asset row is invalid.</exception>
    /// <exception cref="InvalidDataException">A font asset fails its pin, a font of a document with no directory is not
    /// held by this process, or an authored text holds a scalar its font's generated subset lacks.</exception>
    public void Reconcile(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(definition);

        var text = definition.Text;
        var directory = definition.DocumentDirectory;

        if (text is null) {
            Catalog = null;
            GlyphAtlas = null;
            m_definition = null;

            return;
        }

        if (ReferenceEquals(text, m_definition) && m_delivered == (directory is null)) {
            // The expensive atlas is catalog-identity cached, but a definition revision may change creation runs,
            // screen rows, or creation-face overrides while preserving the exact same text catalog record. Re-run
            // content coverage so a live mutation cannot turn an unselected scalar into a silently blank glyph.
            PreflightContent(
                definition: definition,
                catalog: Catalog!
            );

            return;
        }

        var catalog = Resolve(
            definition: definition,
            directory: directory
        );

        Catalog = catalog;
        GlyphAtlas = new SdfGlyphAtlas(
            Rgba: catalog.ImageData.RgbaMemory,
            Width: ((uint)catalog.ImageData.Width),
            Height: ((uint)catalog.ImageData.Height),
            Content: catalog.ImageData.ContentHash.Value
        );
        m_definition = text;
        m_delivered = directory is null;
    }
    /// <summary>Returns why the fonts of a document another authority delivered cannot all be read, or
    /// <see langword="null"/> when this process holds every one: the ceiling the catalog is past
    /// (<see cref="TextFontCatalogLimits.Delivered"/>), or the first font whose pin nothing here answers. It
    /// reads each font by its pin and rasterizes nothing, so a host that draws no scene can still say whether the
    /// world's text would resolve. A document loaded from a file answers <see langword="null"/>: its fonts are read
    /// beside it.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The fault, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static string? Unheld(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(definition);

        if ((definition.DocumentDirectory is not null) || (definition.Text is not { Fonts: { } fonts } text)) {
            return null;
        }

        // The ceilings the catalog's rows alone decide refuse it here as they do when it is resolved.
        try {
            TextFontCatalogLimits.Delivered.Admit(definition: text);
        } catch (Exception exception) when (exception is ArgumentException or InvalidDataException) {
            return exception.Message.ReplaceLineEndings(replacementText: " ");
        }

        foreach (var font in fonts) {
            if ((font is null) || !Fonts.TryReadPinned(expectedHash: font.Hash, font: out _)) {
                return FontAtlasSourceResolver.UnheldMessage(expectedHash: (font?.Hash ?? string.Empty));
            }
        }

        return null;
    }
    /// <summary>Preflights a candidate catalog without changing the live binding.</summary>
    public bool TryValidate(WorldDefinition definition, string origin, out string reason) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: origin);

        if (definition.Text is null) {
            reason = string.Empty;

            return true;
        }

        try {
            _ = Resolve(
                definition: definition,
                directory: WorldDocumentPaths.DirectoryOf(documentPath: origin)
            );
            reason = string.Empty;

            return true;
        } catch (Exception exception) when ((exception is ArgumentException or InvalidDataException or IOException or KeyNotFoundException or UnauthorizedAccessException or NotSupportedException or OverflowException)) {
            reason = exception.Message.ReplaceLineEndings(replacementText: " ");

            return false;
        }
    }

    /// <summary>Gets the resolved logical font catalog, or null for a world declaring no text fonts.</summary>
    public PackedFontAtlasCatalog? Catalog { get; private set; }
    /// <summary>Gets the single packed texture the SDF engine binds.</summary>
    public SdfGlyphAtlas? GlyphAtlas { get; private set; }
}
