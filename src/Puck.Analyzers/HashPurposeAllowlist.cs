namespace Puck.Analyzers;

/// <summary>
/// The one list of sites that may compute SHA-256 (<see cref="HashPurposeAnalyzer"/>, HASH001): the trust boundary, the
/// content-address pins other machines and releases compare, and generators whose output is not a key. A persisted
/// identity, cache or content key is an <c>IdentityKeyBuilder</c> key instead. An entry names the assembly and, where the
/// assembly holds more than the site, the repository-relative source file, and states why the site needs SHA-256.
/// </summary>
public static class HashPurposeAllowlist {
    /// <summary>Gets every allowlisted site.</summary>
    public static IReadOnlyList<HashPurposeEntry> Entries { get; } = [
        new(
            Assembly: "Puck.Abstractions",
            Path: "src/Puck.Abstractions/ContentDigest.cs",
            Reason: "The one SHA-256 of content pins, attestation inputs and the wire's content addresses, which other machines and releases compare by value."
        ),
        new(
            Assembly: "Puck.Attestation",
            Path: null,
            Reason: "Signatures, key identifiers and channel bindings: the trust boundary is SHA-256 by definition."
        ),
        new(
            Assembly: "Puck.Assets",
            Path: "src/Puck.Assets/ContentPin.cs",
            Reason: "The content pin a package, a lock file and a release manifest name an asset by; a pin is compared across machines and trusted as the asset's identity."
        ),
        new(
            Assembly: "Puck.Assets",
            Path: "src/Puck.Assets/AssetContentHash.cs",
            Reason: "The sha256-64 content address every pin in a document or a store names, read by older and newer builds alike."
        ),
        new(
            Assembly: "Puck.World.Schema",
            Path: "src/Puck.World.Schema/WorldDisclosureImages.cs",
            Reason: "The digests of what a world discloses to an audience across an authority boundary, compared by the observer against what it was told."
        ),
        new(
            Assembly: "Puck.World.Schema",
            Path: "src/Puck.World.Schema/WorldDisclosureImages.SceneIdentity.cs",
            Reason: "The scene identity folded from the disclosure digests, which a peer authority verifies."
        ),
        new(
            Assembly: "Puck.World.Schema",
            Path: "src/Puck.World.Schema/WorldDefinitionFileSource.cs",
            Reason: "The length-prefixed part hash that becomes a document's sha256-64 content-address pin."
        ),
        new(
            Assembly: "Puck.World.Schema",
            Path: "src/Puck.World.Schema/IWorldDocumentSource.cs",
            Reason: "The digest of a composed document's bytes, recorded in a world's content-address pins."
        ),
        new(
            Assembly: "Puck.Embeddings",
            Path: "src/Puck.Embeddings/FixtureEmbeddingGenerator.cs",
            Reason: "A deterministic pseudo-random function that fills a fixture's vectors; its output is test data, not a key, and its recorded vectors would move with any other function."
        ),
    ];

    /// <summary>Returns whether a site may compute SHA-256.</summary>
    /// <param name="assembly">The compiling assembly's name.</param>
    /// <param name="path">The source file's path as the compiler was given it, spelled with either separator.</param>
    /// <returns><see langword="true"/> when an entry names the assembly and either every file of it or this file.</returns>
    public static bool Admits(string assembly, string path) {
        foreach (var entry in Entries) {
            if (entry.Path is null) {
                if (string.Equals(a: entry.Assembly, b: assembly, comparisonType: StringComparison.Ordinal)) {
                    return true;
                }

                continue;
            }

            if (AnalyzerAllowlistPath.Matches(assembly: assembly, path: path, expectedAssembly: entry.Assembly, expectedPath: entry.Path)) {
                return true;
            }
        }

        return false;
    }
}
/// <summary>One allowlisted SHA-256 site.</summary>
/// <param name="Assembly">The assembly that compiles the site.</param>
/// <param name="Path">The source file's repository-relative path, spelled with <c>/</c>, or <see langword="null"/> for every file of the assembly.</param>
/// <param name="Reason">Why the site needs SHA-256 rather than an identity key or a probe hash.</param>
public sealed record HashPurposeEntry(string Assembly, string? Path, string Reason);
