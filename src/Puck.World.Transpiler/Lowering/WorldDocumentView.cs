using System.Text.Json.Nodes;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

/// <summary>The document a lowering builds, as its own statements read it: the one door through which the emitter
/// asks whether a statement stands at the document's root and reads what earlier statements declared there (the
/// state section's spaces and rows, the timeline's clocks).</summary>
/// <remarks>A lowering holds one view (<see cref="Install"/>), and a module's expansion holds its own over the
/// document it expands into. A template call's body expands into an overlay that one merge lands in the document
/// (<see cref="StandIn"/>); while the overlay stands for the root, a statement written into it stands at the root, and a
/// read of a root member reads the root with the overlay over it. Every read of a member goes through
/// <see cref="Member"/>, so a lowering whose result is kept can learn what of the document it read.</remarks>
/// <param name="root">The object the document's root statements write into.</param>
internal sealed class WorldDocumentView(JsonObject root) {
    /// <summary>The annotation a lowering scope holds its view under.</summary>
    public const string Key = "WorldDocumentView";

    // The overlays being written, innermost last, each with the object its merge lands it in (the root, another overlay,
    // or a member's object): each holds what a template body wrote so far.
    private readonly List<(JsonObject Overlay, JsonObject Target)> m_overlays = [];

    /// <summary>Gets the object the document's root statements write into.</summary>
    public JsonObject Root { get; } = root;

    /// <summary>Holds a view of <paramref name="root"/> in <paramref name="annotations"/>.</summary>
    /// <param name="annotations">The lowering scope's annotations.</param>
    /// <param name="root">The object the document's root statements write into.</param>
    public static void Install(Dictionary<string, object?> annotations, JsonObject root) => annotations[Key] = new WorldDocumentView(root: root);
    /// <summary>Returns whether <paramref name="target"/> is the object the document's root statements write into, or
    /// an overlay standing for it, so a statement written there stands at the document's root.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="target">The object a statement lowers into.</param>
    /// <returns><see langword="true"/> at the root.</returns>
    public static bool IsRoot(DocumentScope scope, JsonObject target) => ((Of(scope: scope) is { } view) && ReferenceEquals(objA: view.LandingOf(target: target), objB: view.Root));
    /// <summary>Returns the object what is written into <paramref name="target"/> lands in once every overlay is merged:
    /// the root for an overlay standing for it, <paramref name="target"/> itself otherwise.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="target">The object a statement lowers into.</param>
    /// <returns>The object, whose identity a table about what was written there is keyed by.</returns>
    public static JsonObject Landing(DocumentScope scope, JsonObject target) => (Of(scope: scope)?.LandingOf(target: target) ?? target);
    // A read depends on the prefix that was present at entry and on the expansion's own writes. For a named row
    // only the first match in that prefix matters. For a default, the prefix's cardinality matters as well.
    internal static JsonNode? Row(DocumentScope scope, string section, string array, string? name, string? field = null) {
        var question = new RowFact(Section: section, Array: array, Name: name, Field: field);

        DocumentKeptEvaluations.NoteFact(fact: question, scope: scope);
        return question.Read(scope: scope, stop: null, count: out _);
    }

    internal static IEnumerable<JsonObject> RowsNamed(DocumentScope scope, string section, string array, string name) {
        DocumentKeptEvaluations.NoteFact(fact: new NamedRowsFact(Section: section, Array: array, Name: name), scope: scope);
        return MatchingRows(scope: scope, stop: null, section: section, array: array, name: name);
    }

    private sealed record NamedRowsFact(string Section, string Array, string Name) : IDocumentFact {
        public bool ReadsOutput => true;
        public UInt128 Ask(DocumentScope scope) => Ask(scope: scope, overlay: null);
        public UInt128 Ask(DocumentScope scope, JsonObject? overlay) => DocumentCatalogDigests.Texts(texts:
            MatchingRows(scope: scope, stop: overlay, section: Section, array: Array, name: Name).Select(selector: static row => row.ToJsonString()));
    }

    private static IEnumerable<JsonObject> MatchingRows(DocumentScope scope, JsonObject? stop, string section, string array, string name) =>
        Member(scope: scope, name: section, stop: stop).Rows(name: array).OfType<JsonObject>().Where(predicate: row =>
            string.Equals(a: row["name"]?.ToString(), b: name, comparisonType: StringComparison.Ordinal));

    private sealed record RowFact(string Section, string Array, string? Name, string? Field) : IDocumentFact {
        public bool ReadsOutput => true;
        public UInt128 Ask(DocumentScope scope) => Ask(scope: scope, overlay: null);
        public UInt128 Ask(DocumentScope scope, JsonObject? overlay) {
            var selected = Read(scope: scope, stop: overlay, count: out var count);

            return DocumentCatalogDigests.Texts(texts: [count.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), selected?.ToJsonString()]);
        }
        public JsonNode? Read(DocumentScope scope, JsonObject? stop, out int count) {
            var layers = Member(scope: scope, name: Section, stop: stop);
            JsonObject? selected;

            if (Name is null) {
                count = layers.CountRows(name: Array);
                selected = ((count == 1) ? (layers.Rows(name: Array).First() as JsonObject) : null);
            } else {
                count = 0;
                selected = MatchingRows(scope: scope, stop: stop, section: Section, array: Array, name: Name).FirstOrDefault();
            }
            return (Field is null ? selected : selected?[Field]);
        }
    }

    private static WorldDocumentLayers Member(DocumentScope scope, string name, JsonObject? stop) {
        if (Of(scope: scope) is not { } view) { return default; }
        List<JsonNode>? layers = null;

        if (view.Root[propertyName: name] is { } held) { (layers ??= []).Add(item: held); }
        foreach (var (overlay, _) in view.m_overlays) {
            if (ReferenceEquals(objA: overlay, objB: stop)) { break; }
            if (ReferenceEquals(objA: view.LandingOf(target: overlay), objB: view.Root) && (overlay[propertyName: name] is { } written)) {
                (layers ??= []).Add(item: written);
            }
        }
        return new WorldDocumentLayers(layers: layers);
    }
    /// <summary>Stands <paramref name="overlay"/> for <paramref name="target"/> while a template body expands into it, so
    /// a statement written into the overlay stands where one written into the target would.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="target">The object the template call stands in.</param>
    /// <param name="overlay">The object its body expands into.</param>
    /// <returns>The scope that stands the overlay down; nothing outside a document's lowering.</returns>
    public static Standing StandIn(DocumentScope scope, JsonObject target, JsonObject overlay) {
        if (Of(scope: scope) is not { } view) { return default; }
        view.m_overlays.Add(item: (overlay, target));
        return new Standing(view: view);
    }
    // The object what is written into `target` lands in once every overlay over it is merged.
    private JsonObject LandingOf(JsonObject target) {
        for (var index = (m_overlays.Count - 1); (index >= 0); index--) {
            if (ReferenceEquals(objA: m_overlays[index].Overlay, objB: target)) { target = m_overlays[index].Target; }
        }
        return target;
    }
    /// <summary>An overlay standing for the root (<see cref="StandIn"/>).</summary>
    internal readonly struct Standing(WorldDocumentView? view) : IDisposable {
        /// <summary>Stands the innermost overlay down.</summary>
        public void Dispose() => view?.m_overlays.RemoveAt(index: (view.m_overlays.Count - 1));
    }

    private static WorldDocumentView? Of(DocumentScope scope) => (scope.Annotations.GetValueOrDefault(key: Key) as WorldDocumentView);
}

/// <summary>One root member of the document being built, as its layers hold it:
/// the root's, then each standing overlay's, which merge into one in this order. Read through it, the member is what
/// the merges will leave, and nothing is copied.</summary>
/// <param name="layers">The layers in merge order, or <see langword="null"/> for none.</param>
internal readonly struct WorldDocumentLayers(IReadOnlyList<JsonNode>? layers) {
    /// <summary>Returns the rows of the member's array <paramref name="name"/>, as the merges append them.</summary>
    /// <param name="name">The array's name within the member.</param>
    /// <returns>The rows, borrowed.</returns>
    public IEnumerable<JsonNode?> Rows(string name) {
        foreach (var layer in (layers ?? [])) {
            if ((layer is JsonObject members) && (members[propertyName: name] is JsonArray rows)) {
                foreach (var row in rows) { yield return row; }
            }
        }
    }
    /// <summary>Returns how many rows the member's array <paramref name="name"/> holds once merged.</summary>
    /// <param name="name">The array's name within the member.</param>
    /// <returns>The count.</returns>
    public int CountRows(string name) {
        var count = 0;

        foreach (var layer in (layers ?? [])) {
            if ((layer is JsonObject members) && (members[propertyName: name] is JsonArray rows)) { count += rows.Count; }
        }
        return count;
    }
}
