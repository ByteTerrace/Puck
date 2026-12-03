using Puck.Abstractions.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Assets;

namespace Puck.World;

/// <summary>An authored bank of syllables grouped by Unicode characters. Sources resolve beside this set document when loaded from disk, or by
/// their content pins when delivered over the network.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldVoiceSampleSet(
    string Name,
    IReadOnlyList<WorldVoiceSample> Syllables,
    int PlaybackRateThousandths = 1500
);
/// <summary>One sampled sound. Omitted characters supply the fallback for letters and digits.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldVoiceSample(string Source, string? Characters = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hash = null);

/// <summary>Loads a voice's sample bank through the world's document-relative asset path resolver or content resolver.</summary>
public static class WorldVoiceSampleLoader {
    /// <summary>The maximum byte size of a pinned sample-set JSON manifest.</summary>
    public const int MaxPinnedManifestBytes = 16_384;
    /// <summary>The maximum byte size of one syllable WAV asset.</summary>
    public const int MaxPinnedSampleBytes = 1_048_576;

    /// <summary>Canonicalizes a sample-set JSON manifest to deterministic UTF-8 bytes, or returns <see langword="null"/>
    /// if the bytes are invalid.</summary>
    public static byte[]? CanonicalBytes(ReadOnlyMemory<byte> bytes) =>
        (TryCanonicalize(bytes: bytes, canonical: out var canonical, error: out _) ? canonical : null);

    /// <summary>Returns whether <paramref name="bytes"/> are already in canonical sample-set manifest form.</summary>
    public static bool IsCanonical(ReadOnlyMemory<byte> bytes) =>
        ((CanonicalBytes(bytes: bytes) is { } canonical) && canonical.AsSpan().SequenceEqual(other: bytes.Span));

    /// <summary>Returns whether <paramref name="bytes"/> decode as a valid mono PCM wave syllable.</summary>
    public static bool IsValidWave(ReadOnlyMemory<byte> bytes) {
        try {
            _ = PcmWave.ReadMono(bytes: bytes.ToArray());
            return true;
        } catch (Exception exception) when (exception is InvalidDataException or ArgumentException) {
            return false;
        }
    }

    /// <summary>Computes the canonical SHA-256 hex64 pin of a sample-set manifest on disk (used by <c>hash: auto</c>).</summary>
    public static bool TryCanonicalHash(string? documentDirectory, string source, out string pin, out string error) {
        pin = string.Empty;
        if (string.IsNullOrWhiteSpace(value: source)) {
            error = "sampleSet is required.";
            return false;
        }
        if (!WorldDocumentPaths.TryResolve(documentDirectory: documentDirectory, path: source, reason: out var reason, resolved: out var path)) {
            error = reason;
            return false;
        }
        try {
            var raw = File.ReadAllBytes(path: path);
            if (!TryCanonicalize(bytes: raw, canonical: out var canonical, error: out error)) {
                return false;
            }
            pin = ContentPin.Compute(content: canonical).Hex;
            return true;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>Reads a pinned sample-set manifest from <see cref="WorldProjectionContent.Resolver"/> without touching paths.</summary>
    public static bool TryReadPinnedSet(ContentPin pin, ContentAddressedStore? held, out WorldVoiceSampleSet? set) {
        set = null;
        if (!WorldProjectionContent.Resolver.TryRead(content: out var bytes, held: held, maximumBytes: MaxPinnedManifestBytes, pin: pin)) {
            return false;
        }
        try {
            set = JsonSerializer.Deserialize<WorldVoiceSampleSet>(utf8Json: bytes.Span, options: Puck.Assets.Documents.DocumentJsonOptions.Shared);
            if (set is null) { return false; }
            ValidateSetMetadata(set);
            return true;
        } catch (Exception exception) when (exception is JsonException or InvalidDataException) {
            set = null;
            return false;
        }
    }

    /// <summary>Validates a delivered sampled voice's manifest and syllable WAVs from <see cref="WorldProjectionContent.Resolver"/>.
    /// Content this process does not hold passes unchecked so a missing sound never refuses a world.</summary>
    public static string? ValidateDelivered(string source, string hash) {
        if (!WorldAssetRowLoader.TryPin(hash: hash, pin: out var manifestPin)) {
            return $"sampleSet '{source}' carries invalid SHA-256 content pin '{hash}'.";
        }
        if (!WorldProjectionContent.Resolver.Contains(pin: manifestPin)) {
            return null;
        }
        if (!WorldProjectionContent.Resolver.TryRead(content: out var manifestBytes, maximumBytes: MaxPinnedManifestBytes, pin: manifestPin)) {
            return $"sampleSet '{source}' pin {manifestPin} could not be read within {MaxPinnedManifestBytes} bytes.";
        }
        if (!IsCanonical(bytes: manifestBytes)) {
            return $"sampleSet '{source}' pin {manifestPin} is not in canonical sample-set manifest form.";
        }
        try {
            var set = (JsonSerializer.Deserialize<WorldVoiceSampleSet>(utf8Json: manifestBytes.Span, options: Puck.Assets.Documents.DocumentJsonOptions.Shared)
                ?? throw new InvalidDataException(message: "Sample set is empty."));
            ValidateSetMetadata(set: set);
            foreach (var entry in set.Syllables) {
                var (wavSource, wavHash) = (entry.Source, entry.Hash);
                if (!WorldAssetRowLoader.TryPin(hash: wavHash, pin: out var wavPin)) {
                    return $"sampleSet '{source}': syllable '{wavSource}' carries no valid SHA-256 content pin.";
                }
                if (!WorldProjectionContent.Resolver.Contains(pin: wavPin)) {
                    continue;
                }
                if (!WorldProjectionContent.Resolver.TryRead(content: out var wavBytes, maximumBytes: MaxPinnedSampleBytes, pin: wavPin)) {
                    return $"sampleSet '{source}': syllable '{wavSource}' pin {wavPin} could not be read within {MaxPinnedSampleBytes} bytes.";
                }
                if (!IsValidWave(bytes: wavBytes)) {
                    return $"sampleSet '{source}': syllable '{wavSource}' pin {wavPin} is not a valid mono PCM wave.";
                }
            }
            return null;
        } catch (Exception exception) when (exception is InvalidDataException or JsonException) {
            return $"sampleSet '{source}': {exception.Message}";
        }
    }

    /// <summary>Enumerates the pinned syllable WAV content pins declared on <paramref name="set"/>.</summary>
    public static IEnumerable<(string Source, ContentPin Pin)> SyllablePins(WorldVoiceSampleSet set) {
        foreach (var entry in set.Syllables) {
            var (source, hash) = (entry.Source, entry.Hash);
            if (WorldAssetRowLoader.TryPin(hash: hash, pin: out var pin)) {
                yield return (source, pin);
            }
        }
    }

    /// <summary>Loads and validates the manifest and every PCM asset. Each clip retains its declared character group.</summary>
    public static bool TryLoad(string? documentDirectory, string source, out RuneGroupMap<short[]>? samples, out int rate, out string? error, string? hash = null) {
        samples = null;
        rate = 0;
        var delivered = ((documentDirectory is null) && !Path.IsPathRooted(path: source));

        try {
            byte[] rawManifest;
            string? setDirectory = null;

            if (delivered) {
                if (!WorldAssetRowLoader.TryPin(hash: hash, pin: out var manifestPin)) {
                    error = $"sampleSet '{source}' is relative, this document has no directory to resolve it beside, and the voice carries no content pin to read it by.";
                    return false;
                }
                if (!WorldProjectionContent.Resolver.TryRead(content: out var pinnedManifest, maximumBytes: MaxPinnedManifestBytes, pin: manifestPin)) {
                    error = $"sampleSet '{source}' is read by its pin {manifestPin}, which this process does not hold.";
                    return false;
                }
                rawManifest = pinnedManifest.ToArray();
            } else {
                if (!WorldDocumentPaths.TryResolve(documentDirectory: documentDirectory, path: source, reason: out var reason, resolved: out var path)) {
                    error = reason;
                    return false;
                }
                rawManifest = File.ReadAllBytes(path: path);
                setDirectory = WorldDocumentPaths.DirectoryOf(documentPath: path);
            }

            var set = (JsonSerializer.Deserialize<WorldVoiceSampleSet>(utf8Json: rawManifest, options: Puck.Assets.Documents.DocumentJsonOptions.Shared)
                ?? throw new InvalidDataException(message: "Sample set is empty."));

            ValidateSetMetadata(set: set);
            if (!delivered && (hash is not null)) {
                if (!WorldAssetRowLoader.TryPin(hash: hash, pin: out var expectedPin)) {
                    throw new InvalidDataException(message: $"Voice hash '{hash}' is not a valid SHA-256 content pin.");
                }
                if (!TryCanonicalize(bytes: rawManifest, canonical: out var canonical, error: out var canonicalError)) {
                    throw new InvalidDataException(message: canonicalError);
                }
                var actualPin = ContentPin.Compute(content: canonical);
                if (actualPin != expectedPin) {
                    throw new InvalidDataException(message: $"Manifest content pin is '{actualPin.Hex}', expected '{expectedPin.Hex}'.");
                }
            }

            var entries = set.Syllables;
            var loaded = new (string? Characters, short[] Value)[entries.Count];
            var requireSyllablePins = (delivered || (hash is not null));

            for (var index = 0; (index < entries.Count); index++) {
                var (wavSource, characters, wavHash) = entries[index];
                byte[] wavBytes;

                if (delivered) {
                    if (!WorldAssetRowLoader.TryPin(hash: wavHash, pin: out var wavPin)) {
                        throw new InvalidDataException(message: $"Syllable '{wavSource}' carries no content pin for remote delivery.");
                    }
                    if (!WorldProjectionContent.Resolver.TryRead(content: out var pinnedWav, maximumBytes: MaxPinnedSampleBytes, pin: wavPin)) {
                        throw new InvalidDataException(message: $"Syllable '{wavSource}' is read by its pin {wavPin}, which this process does not hold.");
                    }
                    wavBytes = pinnedWav.ToArray();
                } else {
                    var asset = WorldDocumentPaths.Resolve(documentDirectory: setDirectory, path: wavSource);
                    using (var stream = File.OpenRead(path: asset)) {
                        wavBytes = (Puck.Confinement.FileContent.ReadAtMost(maximumBytes: MaxPinnedSampleBytes, stream: stream)
                            ?? throw new InvalidDataException(message: $"Syllable '{wavSource}' exceeds the 1 MiB asset limit."));
                    }
                    if (requireSyllablePins || (wavHash is not null)) {
                        if (!WorldAssetRowLoader.TryPin(hash: wavHash, pin: out var expectedWav)) {
                            throw new InvalidDataException(message: $"Syllable '{wavSource}' requires a valid SHA-256 content pin.");
                        }
                        var actualWav = ContentPin.Compute(content: wavBytes);
                        if (actualWav != expectedWav) {
                            throw new InvalidDataException(message: $"Syllable '{wavSource}' content pin is '{actualWav.Hex}', expected '{expectedWav.Hex}'.");
                        }
                    }
                }
                try {
                    loaded[index] = (characters, PcmWave.ReadMono(bytes: wavBytes));
                } catch (InvalidDataException exception) {
                    throw new InvalidDataException($"Syllable '{wavSource}': {exception.Message}", exception);
                }
            }

            samples = new RuneGroupMap<short[]>(loaded);
            rate = set.PlaybackRateThousandths;
            error = null;
            return true;
        } catch (Exception exception) when ((exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or NotSupportedException)) {
            error = $"sampleSet '{source}': {exception.Message}";
            return false;
        }
    }

    private static void ValidateSetMetadata(WorldVoiceSampleSet set) {
        if (string.IsNullOrWhiteSpace(value: set.Name) || (set.PlaybackRateThousandths is < 250 or > 4000)) {
            throw new InvalidDataException(message: "Sample set needs a name and playbackRateThousandths in [250, 4000].");
        }
        if (set.Syllables is not { Count: > 0 } ||
            set.Syllables.Any(static entry => entry is null || string.IsNullOrWhiteSpace(entry.Source))) {
            throw new InvalidDataException("Sample set needs at least one syllable and a source for each syllable.");
        }
        try {
            _ = new RuneGroupMap<WorldVoiceSample>(set.Syllables.Select(static entry => (entry.Characters, entry)));
        } catch (ArgumentException error) {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static bool TryCanonicalize(ReadOnlyMemory<byte> bytes, out byte[] canonical, out string error) {
        canonical = [];
        try {
            var set = JsonSerializer.Deserialize<WorldVoiceSampleSet>(utf8Json: bytes.Span, options: Puck.Assets.Documents.DocumentJsonOptions.Shared);
            if (set is null) {
                error = "Sample set is empty.";
                return false;
            }
            ValidateSetMetadata(set: set);
            static string? NormalizeOptionalPin(string? raw, string member) {
                if (raw is null) { return null; }
                return (WorldAssetRowLoader.TryPin(hash: raw, pin: out var pin)
                    ? pin.Hex
                    : throw new InvalidDataException(message: $"Sample set '{member}' is not a valid SHA-256 content pin."));
            }
            var normalized = set with {
                Syllables = set.Syllables.Select(static entry => entry with {
                    Hash = NormalizeOptionalPin(entry.Hash, entry.Source)
                }).ToArray()
            };
            canonical = JsonSerializer.SerializeToUtf8Bytes(normalized, Puck.Assets.Documents.DocumentJsonOptions.Shared);
            error = string.Empty;
            return true;
        } catch (Exception exception) when (exception is JsonException or InvalidDataException) {
            error = exception.Message;
            return false;
        }
    }
}
