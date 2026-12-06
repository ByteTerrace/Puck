using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;

namespace Puck.World;

/// <summary>One entry of the document root's <c>imports</c> list: the fragment document to fan in, and the optional
/// alias every name the fragment declares composes under (see <see cref="WorldModuleNamespace"/>). An entry with no
/// alias composes the fragment's names as authored, which is how a host that owns its modules' vocabulary imports
/// them; an aliased entry lets the same fragment compose twice, or lets two fragments spelling the same name sit
/// side by side.</summary>
/// <param name="Document">The fragment's file path, resolved against the importing document's own directory exactly
/// like <c>basis</c>.</param>
/// <param name="As">The alias, or <see langword="null"/> to compose the fragment's names unchanged. An alias is a
/// bare identifier — a letter or underscore, then letters, digits, and underscores — so it heads the generated name
/// <c>alias$name</c> each of the fragment's declarations composes as, and a source reads it as <c>alias.name</c>
/// (<see cref="TryValidateAlias"/>).</param>
/// <param name="Defaults">Whether ordinary imports refine this fragment as a lower layer.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldImport(
    [property: DocumentText("a path or document locator")] string Document,
    [property: DocumentText("a module alias")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? As = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Defaults = false
) {
    /// <summary>The JSON member naming the fragment document.</summary>
    public const string DocumentMemberName = "document";
    /// <summary>The JSON member naming the alias.</summary>
    public const string AsMemberName = "as";
    /// <summary>The JSON member marking the import as a lower layer.</summary>
    public const string DefaultsMemberName = "defaults";

    /// <summary>Rewrites the document each of <paramref name="root"/>'s import entries names, in place: how a document
    /// moved between namespaces (a local directory and a flat cloud one) keeps naming what it imports.</summary>
    /// <param name="root">The document whose root <c>imports</c> list is rewritten; one with none is left as it is.</param>
    /// <param name="map">The new spelling of each entry's document, from its authored spelling.</param>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> or <paramref name="map"/> is
    /// <see langword="null"/>.</exception>
    public static void MapDocuments(System.Text.Json.Nodes.JsonObject root, Func<string, string> map) {
        ArgumentNullException.ThrowIfNull(argument: root);
        ArgumentNullException.ThrowIfNull(argument: map);

        if (root[WorldDocumentBasis.ImportsMemberName] is not System.Text.Json.Nodes.JsonArray entries) { return; }
        foreach (var entry in entries.OfType<System.Text.Json.Nodes.JsonObject>()) {
            if ((entry[DocumentMemberName] is System.Text.Json.Nodes.JsonValue value) && value.TryGetValue<string>(value: out var document)) {
                entry[DocumentMemberName] = map(arg: document);
            }
        }
    }

    /// <summary>Validates an alias: non-empty, a letter or underscore first, then letters, digits, and underscores
    /// only — the intersection of what a <see cref="CellName"/> admits, what <see cref="ExpressionSpelling"/> lexes
    /// as one bare name, and what cannot be mistaken for the reserved <c>$</c> vocabulary.</summary>
    /// <param name="alias">The candidate alias.</param>
    /// <param name="reason">Why it was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the alias is admissible.</returns>
    public static bool TryValidateAlias(string? alias, out string reason) {
        if (string.IsNullOrEmpty(value: alias)) {
            reason = "an import alias must be a non-empty bare identifier";

            return false;
        }

        if (!IdentifierSpelling.IsStart(character: alias[0])) {
            reason = $"an import alias must start with a letter or underscore; '{alias}' starts with '{alias[0]}'";

            return false;
        }

        foreach (var character in alias) {
            if (!IdentifierSpelling.IsPart(character: character)) {
                reason = $"an import alias carries only letters, digits, and underscores; '{alias}' carries '{character}'";

                return false;
            }
        }

        reason = string.Empty;

        return true;
    }
}
