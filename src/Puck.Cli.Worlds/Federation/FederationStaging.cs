using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.Attestation;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Transpiler.Composition;

namespace Puck.Cli;

/// <summary>One authority's throwaway federation identity: a fresh ECDSA P-256 key, its self-certifying domain
/// fingerprint and its SPKI bytes, ready to pin into a peer's admission row. The one place a staged run's keys are made,
/// whether a canary leg, a benchmark pair or <c>world federate</c> stages them.</summary>
/// <param name="Domain">The hex digest of the public key, which a pinned row names as its domain.</param>
/// <param name="PublicKeyBase64">The base64 SPKI the pinned row carries.</param>
/// <param name="Pkcs8">The private key as <c>--federation-key-file</c> reads it.</param>
public readonly record struct FederationIdentity(string Domain, string PublicKeyBase64, byte[] Pkcs8) {
    /// <summary>Makes a fresh identity.</summary>
    /// <returns>The identity.</returns>
    public static FederationIdentity Generate() {
        using var ecdsa = System.Security.Cryptography.ECDsa.Create(curve: System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var spki = ecdsa.ExportSubjectPublicKeyInfo();

        return new FederationIdentity(
            Domain: ContentDigest.HexOf(content: spki),
            PublicKeyBase64: Convert.ToBase64String(inArray: spki),
            Pkcs8: ecdsa.ExportPkcs8PrivateKey()
        );
    }

    /// <summary>The admission row a world pins this identity under: it trusts a claim this key signs as
    /// <paramref name="subject"/>, and grants it nothing beyond that.</summary>
    /// <param name="subject">The subject the identity's process signs as.</param>
    /// <returns>The row.</returns>
    public WorldAdmissionEntry Pin(string subject) => new(
        Domain: Domain,
        Mode: WorldAdmissionTrustMode.SignsDirectly,
        Grants: [],
        Subject: subject,
        Algorithm: AttestationAlgorithms.EcdsaP256Sha256,
        PublicKey: PublicKeyBase64
    );
}

/// <summary>What staging a run's federated worlds shares: the subject a world signs as, the admission list as a
/// document member, and a delta over a world's entry composed with every document it reaches.</summary>
public static class FederationStaging {
    /// <summary>The subject a world's process signs its federation claims as: its <c>host.authorityNamespace</c>, else
    /// the boot instance's name, exactly as <c>Puck.World</c> chooses it when no <c>--federation-subject</c> names one.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The subject.</returns>
    public static string SigningSubject(WorldDefinition definition) =>
        ((definition.Host.AuthorityNamespace is { Length: > 0 } authored) ? authored : WorldDefinitionLoader.BootInstanceName);

    /// <summary>Writes an admission list as the document member a delta carries.</summary>
    /// <param name="entries">The rows.</param>
    /// <returns>The member's value.</returns>
    public static JsonNode AdmissionNode(IReadOnlyList<WorldAdmissionEntry> entries) =>
        JsonSerializer.SerializeToNode(
            value: entries,
            jsonTypeInfo: WorldJsonContext.Default.For<IReadOnlyList<WorldAdmissionEntry>>())!;

    /// <summary>Composes a delta over the entry it names as its basis and stages the result, with every document its
    /// references reach, under <paramref name="directory"/>. The delta resolves its basis from the entry's directory, so
    /// the staged world needs nothing beside the entry and nothing is written there.</summary>
    /// <param name="delta">The delta, whose <c>basis</c> names the entry.</param>
    /// <param name="directory">The directory the staged documents are written to.</param>
    /// <param name="entry">The full path of the entry the delta stands over.</param>
    /// <param name="reached">Called with each reached document's name, resolved path and tree before it is staged, and
    /// may change the tree (<see cref="WorldStaging.TryStageReaching"/>).</param>
    /// <returns>The full path of the staged world.</returns>
    /// <exception cref="InvalidOperationException">The delta does not compose over the entry.</exception>
    public static string StageDelta(JsonObject delta, string directory, string entry, Func<string, string, JsonObject, string?>? reached = null) {
        if (!WorldStaging.TryStageReaching(
            catalog: CliWorldVocabulary.EnsureInstalled(),
            directory: directory,
            name: WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: entry)),
            path: out var staged,
            reached: reached,
            reason: out var reason,
            sourceDirectory: Path.GetDirectoryName(path: entry)!,
            world: delta
        )) {
            throw new InvalidOperationException(message: $"the staged delta does not compose over {PuckPaths.Normalize(path: entry)}: {reason}");
        }

        return staged;
    }
}
