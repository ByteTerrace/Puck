using System.Text.Json;

namespace Puck.Launcher.Release;

/// <summary>The official player release every installer knows without being told: where it is published, its channel and the
/// root key that signs it. It is one reviewed file of the repository (<c>official-release.json</c>), built into the
/// installer, so a first install trusts the key the sources carry and never the one an address serves.</summary>
/// <param name="Source">The official channel tree's root, an <c>https</c> URL.</param>
/// <param name="Channel">The official player channel's name, which no other key may sign.</param>
/// <param name="TrustAnchor">The official root key.</param>
/// <param name="Confirmed">Who compared the key's fingerprint with the one read from where the signing key is kept
/// (<c>puck channel key</c>), and when; <see langword="null"/> until someone has.</param>
public sealed record OfficialRelease(string Source, string Channel, ReleaseTrustAnchor TrustAnchor, string? Confirmed) {
    private static readonly Lazy<OfficialRelease> Built = new(valueFactory: static () => {
        using var stream = typeof(OfficialRelease).Assembly.GetManifestResourceStream(name: "Puck.Launcher.Release.official-release.json")!;

        return JsonSerializer.Deserialize<OfficialRelease>(options: JsonSerializerOptions.Web, utf8Json: stream)!;
    });

    /// <summary>The file in the repository a person edits to confirm or replace the key.</summary>
    public const string RepositoryPath = "src/Puck.Launcher/Release/official-release.json";

    /// <summary>Gets the official release this build carries.</summary>
    public static OfficialRelease Current => Built.Value;
    /// <summary>Gets whether a person has confirmed the key.</summary>
    public bool IsConfirmed => !string.IsNullOrWhiteSpace(value: Confirmed);

    /// <summary>Returns why a release may not be published on a channel under a root key, or <see langword="null"/> when it
    /// may. The official channel takes the confirmed official key alone, so nothing signed by another key, a test key
    /// above all, can ever carry its name.</summary>
    /// <param name="channel">The channel the release names.</param>
    /// <param name="rootKey">The fingerprint of the root key that would sign it.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? RefuseToPublish(string channel, string rootKey) {
        if (!string.Equals(a: channel, b: Channel, comparisonType: StringComparison.OrdinalIgnoreCase)) { return null; }
        if (!IsConfirmed) {
            return $"'{Channel}' is the official channel, and nobody has confirmed its root key yet: read the fingerprint where the signing key is kept (puck channel key --host <host>), compare it with {TrustAnchor.Domain} in {RepositoryPath}, and say so under \"confirmed\" there";
        }
        return (string.Equals(a: rootKey, b: TrustAnchor.Domain, comparisonType: StringComparison.OrdinalIgnoreCase)
            ? null
            : $"'{Channel}' is the official channel, which only the official root key {TrustAnchor.Domain} may sign, not {rootKey}; name a channel of your own");
    }
}
