using Puck.Assets;

namespace Puck.World;

/// <summary>Indexes the content a document this process loaded from a directory names by pin, so the process's one
/// resolver (<see cref="WorldProjectionContent.Resolver"/>) answers each pin from the file beside that document. A
/// document another authority delivered names the same content by the same pins and has no directory, so its content
/// is found here whenever a loaded world ships it, whichever of the two is read first.</summary>
/// <remarks>Indexing opens no file: it records where a pin's bytes are said to be, and the resolver's reader hashes
/// them against the pin at every read. Only a document with a directory is indexed, and only a document this process
/// loaded from a file has one (<see cref="WorldDefinition.DocumentDirectory"/> is never serialized), so no path a
/// delivery names is ever recorded. A family of content row that carries a pin owes a branch here.</remarks>
public static class WorldContentIndex {
    /// <summary>Records every pinned content file a loaded document names. A document with no directory, and a member
    /// the previous document already carried as the same instance, record nothing.</summary>
    /// <param name="definition">The document that became live.</param>
    /// <param name="previous">The document it replaced, or <see langword="null"/> for the first.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static void Register(WorldDefinition definition, WorldDefinition? previous = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (definition.DocumentDirectory is not { } directory) {
            return;
        }

        var moved = !string.Equals(a: directory, b: previous?.DocumentDirectory, comparisonType: StringComparison.Ordinal);

        if (definition.Text is { } text && (moved || !ReferenceEquals(text, previous?.Text))) {
            RegisterFonts(text, directory);
        }
        // An asset row's pin names its family's canonical document, not the file as written, so its entry carries the
        // family's canonicalizer and a read answers the canonical bytes.
        if (
            moved ||
            !ReferenceEquals(objA: definition.Music, objB: previous?.Music) ||
            !ReferenceEquals(objA: definition.Tables, objB: previous?.Tables) ||
            !ReferenceEquals(objA: definition.Tunes, objB: previous?.Tunes) ||
            !ReferenceEquals(objA: definition.Patches, objB: previous?.Patches)
        ) {
            foreach (var (family, name, source, hash) in WorldAssetRowLoader.PinnedRows(definition: definition)) {
                RegisterFile(canonical: WorldAssetRowLoader.Canonical(family: family, name: name), directory: directory, hash: hash, source: source);
            }
        }
        if (
            moved ||
            !ReferenceEquals(objA: definition.Hud, objB: previous?.Hud) ||
            !ReferenceEquals(objA: definition.Identity, objB: previous?.Identity)
        ) {
            var registeredSets = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var voice in Voices(hud: definition.Hud, identity: definition.Identity)) {
                if ((voice.SampleSet is not { } sampleSet) || (voice.Hash is not { } hash)) {
                    continue;
                }
                RegisterFile(canonical: WorldVoiceSampleLoader.CanonicalBytes, directory: directory, hash: hash, source: sampleSet);
                if (
                    WorldDocumentPaths.TryResolve(documentDirectory: directory, path: sampleSet, reason: out _, resolved: out var setPath) &&
                    registeredSets.Add(item: setPath) &&
                    File.Exists(path: setPath)
                ) {
                    try {
                        var set = System.Text.Json.JsonSerializer.Deserialize<WorldVoiceSampleSet>(
                            utf8Json: File.ReadAllBytes(path: setPath),
                            options: Puck.Assets.Documents.DocumentJsonOptions.Shared
                        );
                        if (set is not null) {
                            var setDirectory = WorldDocumentPaths.DirectoryOf(documentPath: setPath);
                            foreach (var (wavSource, wavPin) in WorldVoiceSampleLoader.SyllablePins(set: set)) {
                                RegisterFile(canonical: null, directory: setDirectory, hash: wavPin.Hex, source: wavSource);
                            }
                        }
                    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
                }
            }
        }
    }
    /// <summary>Indexes fonts from a local document, including candidates checked before an install.</summary>
    /// <param name="text">The local catalog.</param>
    /// <param name="directory">The directory of its carrying document.</param>
    public static void RegisterFonts(Puck.Text.TextFontCatalogDefinition text, string directory) {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var font in text.Fonts) {
            if (font is not null) { RegisterFile(directory, font.Source, font.Hash); }
        }
    }

    /// <summary>Fetches the content a delivered document names by pin that this process does not hold, so the
    /// presentation's later reads by pin find it without touching the network. It runs where a delivery is decoded, on
    /// the stream's own thread. Content already held is not read, and content that cannot be fetched is left
    /// missing: its reader then says which pin, and the rest of the document still shows.</summary>
    /// <param name="definition">The delivered definition.</param>
    /// <param name="held">The store the sender's content is kept in, or <see langword="null"/> for the process's.</param>
    /// <param name="fetch">The sender's authorized fetch door, or <see langword="null"/> to fetch nothing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static void Fetch(WorldDefinition definition, ContentAddressedStore? held, Func<ContentPin, byte[]?>? fetch) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if ((fetch is null) || (definition.DocumentDirectory is not null)) {
            return;
        }

        var resolver = WorldProjectionContent.Resolver;

        // Two passes: the first fetches any missing voice sample-set manifests into held so the second pass can read
        // their syllable WAV pins out of held and fetch any missing WAVs on the same delivery.
        for (var pass = 0; (pass < 2); pass++) {
            foreach (var (pin, maximumBytes, admit) in Named(hud: definition.Hud, held: held, identity: definition.Identity, music: definition.Music, patches: definition.Patches, text: definition.Text, tunes: definition.Tunes)) {
                if (!resolver.Contains(held: held, pin: pin)) {
                    _ = resolver.TryRead(admit: admit, content: out _, fetch: fetch, held: held, maximumBytes: maximumBytes, pin: pin);
                }
            }
        }
    }
    /// <summary>Returns whether a projection names a pin among the content its recipient reads by pin, apart from its
    /// prototype bodies: the test an authority's fetch door applies to a recipient's current delivery, so a pin alone
    /// grants no access.</summary>
    /// <param name="projection">The projection as the recipient is delivered it.</param>
    /// <param name="pin">The requested pin.</param>
    /// <param name="maximumBytes">The most bytes content of the pin's family holds, when this returns
    /// <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a pinned content row of the projection carries the pin.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    public static bool Names(WorldProjectionDocument projection, ContentPin pin, out int maximumBytes) {
        ArgumentNullException.ThrowIfNull(argument: projection);

        return Names(maximumBytes: out maximumBytes, named: Named(hud: projection.Hud, music: projection.Music, patches: projection.Patches, text: projection.Text, tunes: projection.Tunes), pin: pin);
    }
    /// <summary>Returns whether a document names a pin among the content its recipient reads by pin: the test an
    /// authority's fetch door applies to the document a replica-tier recipient is currently delivered.</summary>
    /// <param name="definition">The document as the recipient is delivered it.</param>
    /// <param name="pin">The requested pin.</param>
    /// <param name="maximumBytes">The most bytes content of the pin's family holds, when this returns
    /// <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a pinned content row of the document carries the pin.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool Names(WorldDefinition definition, ContentPin pin, out int maximumBytes) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return Names(maximumBytes: out maximumBytes, named: Named(hud: definition.Hud, identity: definition.Identity, music: definition.Music, patches: definition.Patches, text: definition.Text, tunes: definition.Tunes), pin: pin);
    }

    private static bool Names(IEnumerable<(ContentPin Pin, int MaximumBytes, Func<ReadOnlyMemory<byte>, bool> Admit)> named, ContentPin pin, out int maximumBytes) {
        foreach (var (candidate, bound, _) in named) {
            if (candidate == pin) {
                maximumBytes = bound;

                return true;
            }
        }

        maximumBytes = 0;

        return false;
    }

    // Every pin a document's presentation reads content by, with the most bytes its family admits and the check
    // fetched bytes must pass before they are stored. A family of content row that carries a pin owes a branch here as
    // well. A table is not here: only rules read one, and a recipient runs no rules of a world it presents.
    private static IEnumerable<(ContentPin Pin, int MaximumBytes, Func<ReadOnlyMemory<byte>, bool> Admit)> Named(Puck.Text.TextFontCatalogDefinition? text, IReadOnlyList<WorldTune>? tunes, IReadOnlyList<WorldPatch>? patches, IReadOnlyList<WorldMusicRow>? music, WorldHudSection? hud = null, WorldIdentityDefinition? identity = null, ContentAddressedStore? held = null) {
        foreach (var font in (text?.Fonts ?? [])) {
            if ((font is not null) && ContentPin.TryParse(pin: out var pin, text: font.Hash)) {
                yield return (pin, Puck.Text.FontAtlasSourceResolver.MaxPinnedFontBytes, static bytes => Puck.Text.OpenTypeFontFace.HasFontSignature(bytes: bytes.Span));
            }
        }
        foreach (var (family, _, _, hash) in WorldAssetRowLoader.PinnedRows(music: music, patches: patches, tables: null, tunes: tunes)) {
            if (WorldAssetRowLoader.TryPin(hash: hash, pin: out var pin)) {
                yield return (pin, WorldAssetRowLoader.MaxPinnedRowBytes, bytes => WorldAssetRowLoader.IsCanonical(bytes: bytes, family: family));
            }
        }
        foreach (var voice in Voices(hud: hud, identity: identity)) {
            if ((voice.SampleSet is null) || !WorldAssetRowLoader.TryPin(hash: voice.Hash, pin: out var setPin)) {
                continue;
            }
            yield return (setPin, WorldVoiceSampleLoader.MaxPinnedManifestBytes, WorldVoiceSampleLoader.IsCanonical);
            if (WorldVoiceSampleLoader.TryReadPinnedSet(pin: setPin, held: held, set: out var set) && (set is not null)) {
                foreach (var (_, wavPin) in WorldVoiceSampleLoader.SyllablePins(set: set)) {
                    yield return (wavPin, WorldVoiceSampleLoader.MaxPinnedSampleBytes, WorldVoiceSampleLoader.IsValidWave);
                }
            }
        }
    }

    private static IEnumerable<WorldVoiceProfile> Voices(WorldHudSection? hud, WorldIdentityDefinition? identity) {
        if (identity?.Voice is { } identityVoice) {
            yield return identityVoice;
        }
        foreach (var panel in (hud?.Panels ?? [])) {
            if (panel is null) { continue; }
            foreach (var element in (panel.Elements ?? [])) {
                if (element?.Voice is { } elementVoice) {
                    yield return elementVoice;
                }
            }
        }
    }

    // A row the validator would refuse (no pin, a path that resolves nowhere) records nothing; its reader refuses it by
    // name.
    private static void RegisterFile(string directory, string source, string hash, Func<ReadOnlyMemory<byte>, byte[]?>? canonical = null) {
        if (
            WorldAssetRowLoader.TryPin(hash: hash, pin: out var pin) &&
            WorldDocumentPaths.TryResolve(documentDirectory: directory, path: source, reason: out _, resolved: out var resolved)
        ) {
            WorldProjectionContent.Resolver.Register(canonical: canonical, path: Path.GetFullPath(path: resolved), pin: pin);
        }
    }
}
