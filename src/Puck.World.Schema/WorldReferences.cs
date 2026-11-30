using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;

namespace Puck.World;

/// <summary>
/// One row of the <c>references</c> section — a world NAMING another world, the primitive a wall-mounted portal
/// placement (or any future consumer) resolves against. Authored data only: a row asserts nothing about the named
/// world's existence or shape at boot — resolution is a consumer's job, not this section's (no boot-time
/// existence check). Names its target through exactly one of two mutually exclusive spellings — a local document
/// path (<see cref="Document"/>), or a remote owner-named world (<see cref="Owner"/>+<see cref="World"/> together,
/// since worlds ARE users) — never both, never neither; <see cref="WorldDefinitionValidator.ValidateReferences"/>
/// refuses any other shape. <see cref="NeighbourKey"/> folds whichever spelling was authored into the one opaque
/// string every <see cref="IWorldNeighbourResolver"/> call site already passes around.
/// </summary>
/// <param name="Name">The reference's own name — <see cref="SafeName"/>-shaped, unique within the section.</param>
/// <param name="Document">The referenced world's document name (e.g. <c>"modules/dive"</c>, see
/// <see cref="WorldDocumentName"/>), authored verbatim and relative to the referring document.
/// Mutually exclusive with <see cref="Owner"/>/<see cref="World"/>.</param>
/// <param name="Owner">The remote world's owning platform user id (a UUID) — worlds ARE users, so naming the
/// owner names the world's account. Required together with <see cref="World"/>; refused alone.</param>
/// <param name="World">The remote world's own <see cref="SafeName"/>-shaped id within its owner's account.
/// Required together with <see cref="Owner"/>; refused alone.</param>
public sealed record WorldReference(
    SafeName Name,
    [property: DocumentText("a path or document locator")] string? Document = null,
    Guid? Owner = null,
    SafeName? World = null
) {
    /// <summary>The prefix every owner-named <see cref="NeighbourKey"/> carries, and no <see cref="Document"/> may.</summary>
    public const string OwnerKeyPrefix = "owner/";

    /// <summary>
    /// Gets the opaque key every <see cref="IWorldNeighbourResolver"/> call site resolves against — the authored
    /// <see cref="Document"/> path verbatim, or, for the owner-named arm, <c>"owner/{Owner:D}/{World}"</c>. Never
    /// serialized: this is a derived read of whichever arm the row authored, not a third spelling a document could
    /// author directly (<see cref="WorldDefinitionValidator.ValidateReferences"/> refuses a <see cref="Document"/>
    /// beginning with the reserved <c>"owner/"</c> prefix for exactly this reason — the local file resolver would
    /// otherwise satisfy an owner-shaped key with no signature ever checked).
    /// </summary>
    [DocumentText("a neighbour document key")]
    [JsonIgnore]
    public string NeighbourKey => (Document ?? $"{OwnerKeyPrefix}{Owner:D}/{World}");

    /// <summary>Returns the document file a neighbour key names for the document that authors the reference: the
    /// referring document's own path when the key names its own document id (a world composed into a generated file
    /// still names itself by its id), an owner-named key unchanged, and otherwise the key's document file
    /// (<see cref="WorldDocumentName.DocumentFile"/>) resolved beside the referring document. The path is a function
    /// of the three strings alone; nothing asks the file system whether it exists.</summary>
    /// <param name="neighbourKey">The reference's <see cref="NeighbourKey"/>.</param>
    /// <param name="sourcePath">The referring document's path, or <see langword="null"/> when it has none, which leaves
    /// a relative document file relative.</param>
    /// <param name="sourceDocumentId">The referring document's <see cref="WorldDefinition.DocumentId"/>, or
    /// <see langword="null"/>.</param>
    /// <returns>The document path the reference names.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="neighbourKey"/> is <see langword="null"/>.</exception>
    public static string DocumentPath(string neighbourKey, string? sourcePath, string? sourceDocumentId) {
        ArgumentNullException.ThrowIfNull(argument: neighbourKey);

        if ((sourcePath is { Length: > 0 } ownPath) && (sourceDocumentId is { Length: > 0 } ownId) && string.Equals(a: neighbourKey, b: ownId, comparisonType: StringComparison.Ordinal)) {
            return ownPath;
        }
        if (neighbourKey.StartsWith(comparisonType: StringComparison.Ordinal, value: OwnerKeyPrefix)) {
            return neighbourKey;
        }

        var documentPath = WorldDocumentName.DocumentFile(name: neighbourKey);

        return ((!Path.IsPathRooted(path: documentPath) && (sourcePath is { Length: > 0 } beside) &&
            WorldDocumentPaths.TryResolve(documentDirectory: WorldDocumentPaths.DirectoryOf(documentPath: beside), path: documentPath, reason: out _, resolved: out var resolved))
            ? resolved
            : documentPath);
    }
}
