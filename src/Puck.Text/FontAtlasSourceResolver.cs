using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Puck.Assets;

namespace Puck.Text;

/// <summary>
/// The content-addressed, caching <see cref="IFontAtlasSourceResolver"/>: it reads the font from disk,
/// keys a least-recently-used cache on a hash of the font contents combined with a normalized hash of the
/// generation options, and delegates a cache miss to an <see cref="IFontAtlasGenerator"/>.
/// </summary>
/// <remarks>
/// Because the cache key is derived from font content rather than from the path, the same font referenced
/// through different paths resolves to a single shared atlas, and a change to the font or to the options
/// produces a distinct entry. The cache retains at most 256 atlases and the configured pixel-byte budget.
/// The budget excludes metadata, transient generation buffers, and atlases still held by callers.
/// </remarks>
/// <param name="fontAtlasGenerator">The generator invoked to produce an atlas on a cache miss.</param>
/// <param name="assetSource">The source from which font bytes are read.</param>
/// <param name="maxCachedPixelBytes">The maximum retained decoded pixel bytes. Oversized atlases are returned without caching. Zero disables pixel retention.</param>
/// <param name="pinned">The reader for catalog pins. Unpinned standalone fonts and prebaked images use
/// <paramref name="assetSource"/>.</param>
/// <exception cref="ArgumentNullException"><paramref name="fontAtlasGenerator"/> or <paramref name="assetSource"/> is <see langword="null"/>.</exception>
/// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCachedPixelBytes"/> is negative.</exception>
public sealed class FontAtlasSourceResolver(
    IFontAtlasGenerator fontAtlasGenerator,
    IAssetSource assetSource,
    long maxCachedPixelBytes = ((64L * 1024) * 1024),
    ContentResolver? pinned = null
)
    : IFontAtlasSourceResolver {
    /// <summary>The most bytes a font read by its pin may hold; a larger one reads as not held.</summary>
    public const int MaxPinnedFontBytes = ((64 * 1024) * 1024);

    private const int MaxCachedFonts = 256;

    private readonly IAssetSource m_assetSource = (assetSource ?? throw new ArgumentNullException(paramName: nameof(assetSource)));
    private readonly IFontAtlasGenerator m_fontAtlasGenerator = (fontAtlasGenerator ?? throw new ArgumentNullException(paramName: nameof(fontAtlasGenerator)));
    private readonly ContentAddressedLruCache<AssetContentHash, FontAtlas> m_fontAtlasCache = new(
        capacity: MaxCachedFonts,
        getWeight: static atlas => ((atlas.ImageData is { } image)
        ? image.RgbaPixels.Length
        : 0),
        weightCapacity: maxCachedPixelBytes
    );
    private readonly FontAtlasLoader m_fontAtlasLoader = new();

    /// <summary>Initializes a resolver with Puck's in-process font generator.</summary>
    /// <param name="assetSource">The source from which font bytes are read.</param>
    /// <param name="pinned">Where a hash-pinned font's bytes are looked for by pin, or <see langword="null"/>.</param>
    public FontAtlasSourceResolver(IAssetSource assetSource, ContentResolver? pinned = null)
        : this(
        fontAtlasGenerator: new ManagedFontAtlasGenerator(),
        assetSource: assetSource,
        pinned: pinned
    ) { }

    private static IReadOnlyList<string> BuildCanonicalRangeTokens(HashSet<int> codePoints) {
        if (codePoints.Count == 0) {
            return [];
        }

        var orderedCodePoints = codePoints.OrderBy(keySelector: static codePoint => codePoint).ToArray();
        var normalized = new List<string>();
        var rangeStart = orderedCodePoints[0];
        var previous = orderedCodePoints[0];

        for (var index = 1; (index < orderedCodePoints.Length); index++) {
            var current = orderedCodePoints[index];

            if (current == (previous + 1)) {
                previous = current;
                continue;
            }

            normalized.Add(item: ToCanonicalRangeToken(
                end: previous,
                start: rangeStart
            ));
            rangeStart = current;
            previous = current;
        }

        normalized.Add(item: ToCanonicalRangeToken(
            end: previous,
            start: rangeStart
        ));
        return normalized;
    }
    private static IReadOnlyList<string> CanonicalizeRequestedCodePoints(FontAtlasGenerationOptions options) {
        var expanded = UnicodeCodePointRangeExpander.Expand(
            ranges: options.AllowedCodePointRanges,
            wildcardSelected: out var wildcardSelected
        );

        var codePoints = expanded;

        if (wildcardSelected) {
            foreach (var codePoint in UnicodeCodePointRangeExpander.EnumerateBmpCodePoints()) {
                codePoints.Add(item: codePoint);
            }
        }

        if (!string.IsNullOrEmpty(value: options.AllowedCharacters)) {
            foreach (var rune in options.AllowedCharacters.EnumerateRunes()) {
                if (!Rune.IsWhiteSpace(value: rune)) {
                    codePoints.Add(item: rune.Value);
                }
            }
        }

        return BuildCanonicalRangeTokens(codePoints: codePoints);
    }
    private static AssetContentHash CombineHashes(AssetContentHash first, AssetContentHash second) {
        Span<byte> bytes = stackalloc byte[16];

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes[..8],
            value: first.Value
        );
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes[8..],
            value: second.Value
        );
        return AssetContentHash.Compute(content: bytes);
    }
    private static AssetContentHash ComputeGenerationOptionsHash(FontAtlasGenerationOptions options) {
        if (options.AllowedCodePointRanges is null) {
            throw new ArgumentException(
                message: "Allowed code point ranges must be provided.",
                paramName: nameof(options)
            );
        }

        var normalizedRequestedCodePoints = CanonicalizeRequestedCodePoints(options: options);
        var content = Encoding.UTF8.GetBytes(s: string.Join(
            '|',
            string.Join(
                separator: ',',
                values: normalizedRequestedCodePoints
            ),
            options.Columns,
            options.DistanceRange.ToString(provider: CultureInfo.InvariantCulture),
            options.FaceIndex,
            options.FontPixelSize,
            options.MaxAtlasDimension,
            options.MaxAtlasPixels,
            options.Padding
        ));

        return AssetContentHash.Compute(content: content);
    }
    // What is left of a delivered catalog's ceilings as its fonts resolve.
    private sealed class DeliveredBudget(TextFontCatalogLimits limits) {
        public TextFontCatalogLimits Limits { get; } = limits;
        public int FontBytes { get; set; } = limits.MaxFontBytes;
        public long Pixels { get; set; } = limits.MaxAtlasPixels;
    }

    // Reads a delivered font by its pin and resolves its atlas inside what is left of the catalog's ceilings. An
    // atlas the cache already held was made under no ceiling, so its pixels are charged like any other's.
    private FontAtlas LoadDelivered(string expectedHash, FontAtlasGenerationOptions generationOptions, DeliveredBudget budget) {
        var requested = budget.Limits.Requested(options: generationOptions);

        if (requested > budget.Limits.MaxGlyphs) {
            throw new InvalidDataException(message: $"A font asks for {requested} glyphs; a delivered catalog asks for at most {budget.Limits.MaxGlyphs}.");
        }

        if (!TryReadPinned(expectedHash: expectedHash, font: out var held, maximumBytes: budget.FontBytes)) {
            throw new InvalidDataException(message: UnheldMessage(expectedHash: expectedHash));
        }

        budget.FontBytes -= held.Length;

        var atlas = LoadFromFont(
            fontBytes: held,
            generationOptions: generationOptions,
            limits: new FontAtlasGenerationLimits {
                MaxAtlasPixels = Math.Max(val1: 1L, val2: budget.Pixels),
                MaxFontBytes = Math.Max(val1: 1, val2: held.Length),
                MaxGlyphs = ((int)Math.Clamp(value: requested, min: 1L, max: 65_535L)),
                MaxWork = budget.Limits.MaxWorkPerFont,
            }
        );

        if (atlas.ImageData is { } image) {
            budget.Pixels -= (((long)image.Width) * image.Height);
        }
        if (budget.Pixels < 0) {
            throw new InvalidDataException(message: $"The font catalog's atlases hold more than {budget.Limits.MaxAtlasPixels} pixels, the most a delivered catalog may.");
        }

        return atlas;
    }
    private FontAtlas LoadFromFont(ReadOnlyMemory<byte> fontBytes, FontAtlasGenerationOptions generationOptions, FontAtlasGenerationLimits? limits = null) {
        var fontHash = AssetContentHash.Compute(content: fontBytes.Span);
        var cacheHash = CombineHashes(
            first: fontHash,
            second: ComputeGenerationOptionsHash(options: generationOptions)
        );

        return m_fontAtlasCache.GetOrAdd(
            hash: cacheHash,
            valueFactory: () => {
                var fontIdentifier = ToContentAddress(
                    hash: fontHash,
                    scheme: "font"
                );

                return m_fontAtlasGenerator.Generate(request: new FontAtlasGenerationRequest {
                    FontBytes = fontBytes,
                    FontIdentifier = fontIdentifier,
                    ImageIdentifier = $"{fontIdentifier}#generated-atlas.png",
                    Limits = (limits ?? new FontAtlasGenerationLimits()),
                    Options = generationOptions,
                });
            }
        );
    }
    private static string ResolveAgainstBase(string path, string basePath) {
        return (Path.IsPathRooted(path: path)
            ? path
            : Path.Combine(
                path1: basePath,
                path2: path
            )
        );
    }
    private static string ToCanonicalRangeToken(int start, int end) {
        return ((start == end)
            ? $"U+{start:X}"
            : $"U+{start:X}-U+{end:X}"
        );
    }
    private static string ToContentAddress(string scheme, AssetContentHash hash) {
        return $"{scheme}://{hash}";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A relative <paramref name="fontPath"/> is combined with <paramref name="basePath"/>; an absolute
    /// path is used as-is. The font file is read in full, and the resulting atlas is cached so that
    /// subsequent calls for the same font content and equivalent options avoid regeneration.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="fontPath"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="generationOptions"/> is <see langword="null"/>.</exception>
    public FontAtlas Resolve(
        string fontPath,
        FontAtlasGenerationOptions generationOptions,
        string basePath
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: fontPath);
        ArgumentNullException.ThrowIfNull(generationOptions);

        var resolvedPath = ResolveAgainstBase(
            basePath: basePath,
            path: fontPath
        );

        return LoadFromFont(
            fontBytes: m_assetSource.Read(path: resolvedPath),
            generationOptions: generationOptions
        );
    }
    /// <summary>Resolves every font by content pin and packs the catalog into one atlas.</summary>
    /// <param name="definition">The catalog, with files already indexed by the owning document.</param>
    /// <param name="delivered">Whether to charge each font against the ceilings for a remote catalog.</param>
    /// <returns>The packed catalog.</returns>
    /// <exception cref="InvalidDataException">A font name is duplicated, a font fails its pin or is not held, or a
    /// delivered catalog is past a ceiling.</exception>
    public PackedFontAtlasCatalog ResolveCatalog(TextFontCatalogDefinition definition, bool delivered) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: definition.DefaultFont);
        ArgumentNullException.ThrowIfNull(definition.Fonts);

        DeliveredBudget? budget = null;

        if (delivered) {
            // Everything the rows alone decide is refused here, before a font is read or a glyph rasterized.
            TextFontCatalogLimits.Delivered.Admit(definition: definition);
            budget = new DeliveredBudget(limits: TextFontCatalogLimits.Delivered);
        }

        var fonts = new Dictionary<string, FontAtlas>(
            capacity: definition.Fonts.Count,
            comparer: StringComparer.Ordinal
        );

        foreach (var row in definition.Fonts) {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentException.ThrowIfNullOrWhiteSpace(argument: row.Name);

            if (fonts.ContainsKey(key: row.Name)) {
                throw new InvalidDataException(message: $"Font name '{row.Name}' is duplicated.");
            }

            var options = row.ToGenerationOptions();
            if (budget is not null) {
                fonts.Add(row.Name, LoadDelivered(row.Hash, options, budget));
            } else if (TryReadPinned(row.Hash, out var font)) {
                fonts.Add(row.Name, LoadFromFont(font, options));
            } else {
                throw new InvalidDataException(UnheldMessage(row.Hash));
            }
        }

        return FontAtlasCatalogPacker.Pack(
            defaultFont: definition.DefaultFont,
            fonts: fonts
        );
    }
    /// <summary>Reads a registered or cached font by its exact content pin without rasterizing it.</summary>
    /// <param name="expectedHash">The canonical <c>sha256/{64 lowercase hex}</c> content pin.</param>
    /// <param name="font">The font's bytes, which hash to the pin, when this returns <see langword="true"/>.</param>
    /// <param name="maximumBytes">The most bytes the caller admits, never more than
    /// <see cref="MaxPinnedFontBytes"/>; a larger font reads as not held.</param>
    /// <returns><see langword="true"/> when this process holds the font.</returns>
    public bool TryReadPinned(string expectedHash, out ReadOnlyMemory<byte> font, int maximumBytes = MaxPinnedFontBytes) {
        font = default;

        return (
            (pinned is not null) &&
            ContentPin.TryParse(pin: out var pin, text: expectedHash) &&
            pinned.TryRead(content: out font, maximumBytes: Math.Min(val1: MaxPinnedFontBytes, val2: maximumBytes), pin: pin)
        );
    }
    /// <summary>Returns the refusal a font that <see cref="TryReadPinned"/> could not read is reported with.</summary>
    /// <param name="expectedHash">The font's content pin.</param>
    /// <returns>The message.</returns>
    public static string UnheldMessage(string expectedHash) =>
        $"Font '{expectedHash}' is not held by this process: no loaded world names a file that holds it and the content store does not hold it.";
    /// <summary>Resolves a pre-baked font atlas metadata file through <see cref="FontAtlasLoader"/> instead of generating one.</summary>
    /// <remarks>
    /// The atlas image is expected alongside <paramref name="atlasPath"/>, sharing its base name with a
    /// <c>.png</c> extension. Like <see cref="Resolve(string, FontAtlasGenerationOptions, string)"/>, the
    /// result is cached under a hash of the metadata and image contents plus the resolved image identifier, so
    /// repeated resolution of the same pre-baked files is free after the first call. Only the resolved image path is
    /// recorded on the returned <see cref="FontAtlas"/> — no image pixels are decoded; use an
    /// <see cref="IFontAtlasImageDataLoader"/> when the pixels are actually needed.
    /// </remarks>
    /// <param name="atlasPath">The path to the font atlas's JSON metadata file. May be absolute or relative to <paramref name="basePath"/>.</param>
    /// <param name="basePath">The base directory used to resolve a relative <paramref name="atlasPath"/>.</param>
    /// <returns>The resolved <see cref="FontAtlas"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="atlasPath"/> is <see langword="null"/>, empty, or whitespace.</exception>
    /// <exception cref="FileNotFoundException">The metadata file or its atlas image was not found.</exception>
    public FontAtlas ResolvePrebaked(
        string atlasPath,
        string basePath
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: atlasPath);

        var resolvedAtlasPath = ResolveAgainstBase(
            basePath: basePath,
            path: atlasPath
        );
        var resolvedImagePath = Path.ChangeExtension(
            extension: ".png",
            path: resolvedAtlasPath
        );

        if (!m_assetSource.Exists(path: resolvedImagePath)) {
            throw new FileNotFoundException(
                fileName: resolvedImagePath,
                message: "Font atlas image file was not found."
            );
        }

        var atlasBytes = m_assetSource.Read(path: resolvedAtlasPath);
        var imageBytes = m_assetSource.Read(path: resolvedImagePath);
        var cacheHash = CombineHashes(
            first: CombineHashes(
                first: AssetContentHash.Compute(content: atlasBytes.Span),
                second: AssetContentHash.Compute(content: imageBytes.Span)
            ),
            second: AssetContentHash.OfText(text: resolvedImagePath)
        );

        return m_fontAtlasCache.GetOrAdd(
            hash: cacheHash,
            valueFactory: () => m_fontAtlasLoader.Load(
                atlasIdentifier: resolvedAtlasPath,
                imagePath: resolvedImagePath,
                jsonContent: atlasBytes
            )
        );
    }
}
