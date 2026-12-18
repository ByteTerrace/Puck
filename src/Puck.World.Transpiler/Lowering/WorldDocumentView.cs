using System.Text.Json.Nodes;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

/// <summary>The document a lowering builds, as its own statements read it: the one door through which the emitter
/// asks whether a statement stands at the document's root and reads what earlier statements declared there (the
/// state section's spaces and rows, the timeline's clocks).</summary>
/// <remarks>A lowering holds one view (<see cref="Install"/>), and a module's expansion holds its own over the
/// document it expands into. A template call's body expands into an overlay that one merge lands in the document
/// (<see cref="StandIn"/>); while the overlay stands for the root, a statement written into it stands at the root, and a
/// read of a root member reads the root with the overlay over it. Row queries record the prefix at the start of the
/// expansion so its proof can ask the same question.</remarks>
/// <param name="root">The object the document's root statements write into.</param>
internal sealed class WorldDocumentView(JsonObject root) {
    // The annotation a lowering scope holds its view under. A read of the view proves what it reads through the row
    // facts below.
    private static readonly DocumentAnnotation<WorldDocumentView> Key = DocumentAnnotation<WorldDocumentView>.Ledger(name: "WorldDocumentView");

    // The overlays being written, innermost last, each with the object its merge lands it in (the root, another overlay,
    // or a member's object) and the name indexes of its row arrays: each holds what a template body wrote so far.
    private readonly List<(JsonObject Overlay, JsonObject Landing, LayerIndex Index)> m_overlays = [];
    private readonly LayerIndex m_rootIndex = new();

    /// <summary>Gets the object the document's root statements write into.</summary>
    public JsonObject Root { get; } = root;

    /// <summary>Holds a view of <paramref name="root"/> in <paramref name="annotations"/>.</summary>
    /// <param name="annotations">The lowering scope's annotations.</param>
    /// <param name="root">The object the document's root statements write into.</param>
    public static void Install(DocumentAnnotations annotations, JsonObject root) => Key.Set(annotations: annotations, value: new WorldDocumentView(root: root));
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
        if (DocumentKeptEvaluations.ObservesOutput) {
            DocumentKeptEvaluations.NoteFact(fact: new RowFact(Array: array, Field: field, Name: name, Section: section), scope: scope);
        }
        var row = Of(scope: scope)?.Find(array: array, count: out _, name: name, section: section, stop: null);

        return ((field is null) ? row : row?[field]);
    }
    internal static IEnumerable<JsonObject> RowsNamed(DocumentScope scope, string section, string array, string name) {
        if (DocumentKeptEvaluations.ObservesOutput) {
            DocumentKeptEvaluations.NoteFact(fact: new NamedRowsFact(Array: array, Name: name, Section: section), scope: scope);
        }
        return MatchingRows(array: array, name: name, scope: scope, section: section, stop: null);
    }

    internal sealed record NamedRowsFact(string Section, string Array, string Name) : IDocumentFact {
        public bool ReadsOutput => true;

        public UInt128 Ask(DocumentScope scope) => Ask(overlay: null, scope: scope);
        public UInt128 Ask(DocumentScope scope, JsonObject? overlay) => DocumentCatalogDigests.Texts(texts:
            MatchingRows(scope: scope, stop: overlay, section: Section, array: Array, name: Name).Select(selector: static row => row.ToJsonString()));
    }

    private static IEnumerable<JsonObject> MatchingRows(DocumentScope scope, JsonObject? stop, string section, string array, string name) {
        if (Of(scope: scope) is not { } view) { yield break; }
        var layers = new RowLayers(array: array, section: section, stop: stop, view: view);

        while (layers.Next() is { } rows) {
            foreach (var node in rows) {
                if ((node is JsonObject row) && Named(name: name, row: row)) { yield return row; }
            }
        }
    }

    internal sealed record RowFact(string Section, string Array, string? Name, string? Field) : IDocumentFact {
        public bool ReadsOutput => true;

        public UInt128 Ask(DocumentScope scope) => Ask(overlay: null, scope: scope);
        public UInt128 Ask(DocumentScope scope, JsonObject? overlay) {
            var count = 0;
            var row = Of(scope: scope)?.Find(section: Section, array: Array, name: Name, stop: overlay, count: out count);
            var selected = ((Field is null) ? row : row?[Field]);

            return DocumentCatalogDigests.Texts(texts: [count.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), selected?.ToJsonString()]);
        }
    }

    private JsonObject? Find(string section, string array, string? name, JsonObject? stop, out int count) {
        JsonObject? selected = null;
        var layers = new RowLayers(array: array, section: section, stop: stop, view: this);

        count = 0;
        while (layers.Next() is { } rows) {
            if (name is null) {
                count += rows.Count;
                if ((count == 1) && (rows.Count == 1)) { selected = (rows[0] as JsonObject); }
            } else if (layers.Index.Rows(array: array, rows: rows, section: section).First(name: name) is { } row) {
                return row;
            }
        }
        return ((count == 1) ? selected : null);
    }

    private struct RowLayers(WorldDocumentView view, string section, string array, JsonObject? stop) {
        private int m_index = -2;

        // The name indexes of the layer Next last returned.
        public LayerIndex Index { get; private set; } = null!;

        public JsonArray? Next() {
            while (++m_index < view.m_overlays.Count) {
                var layer = view.Root;
                var index = view.m_rootIndex;

                if (m_index >= 0) {
                    var (overlay, landing, overlayIndex) = view.m_overlays[m_index];

                    if (ReferenceEquals(objA: overlay, objB: stop)) { break; }
                    if (!ReferenceEquals(objA: landing, objB: view.Root)) { continue; }
                    layer = overlay;
                    index = overlayIndex;
                }
                if ((layer[section] is JsonObject members) && (members[array] is JsonArray rows)) {
                    Index = index;
                    return rows;
                }
            }
            return null;
        }
    }
    // The row arrays of one layer (the root or one overlay) a lookup has named, each with its rows' first positions by
    // name. A layer's row arrays are few (the state section's world rows and spaces, the timeline's clocks), so they
    // are found by their section and member names rather than by the array's identity.
    private sealed class LayerIndex {
        private readonly List<(string Section, string Array, RowIndex Index)> m_arrays = [];

        public RowIndex Rows(string section, string array, JsonArray rows) {
            for (var index = 0; (index < m_arrays.Count); index++) {
                var entry = m_arrays[index];

                if (string.Equals(a: entry.Section, b: section, comparisonType: StringComparison.Ordinal) &&
                    string.Equals(a: entry.Array, b: array, comparisonType: StringComparison.Ordinal)) {
                    // A member written again holds another array, whose rows are indexed afresh.
                    if (!ReferenceEquals(objA: entry.Index.Array, objB: rows)) {
                        entry.Index = new RowIndex(array: rows);
                        m_arrays[index] = entry;
                    }
                    return entry.Index;
                }
            }

            var created = new RowIndex(array: rows);

            m_arrays.Add(item: (section, array, created));
            return created;
        }
    }
    // The first position of each row name in one row array. A lowering only appends rows, each named before it is
    // appended, or clears an array it moves elsewhere, so the index follows the array by reading the rows appended
    // since it last looked. An array that lost rows, or whose last indexed row moved, is indexed again; a row found at
    // its indexed position is checked to stand there under that name before it is answered.
    private sealed class RowIndex(JsonArray array) {
        private readonly Dictionary<string, int> m_first = new(comparer: StringComparer.Ordinal);

        private int m_indexed;
        private JsonNode? m_last;

        public JsonArray Array { get; } = array;

        // The first row named `name`, as a scan of the array in order finds it.
        public JsonObject? First(string name) {
            Follow();
            if (!m_first.TryGetValue(key: name, value: out var position)) { return null; }
            if ((Array[position] is JsonObject row) && string.Equals(a: NameOf(row: row), b: name, comparisonType: StringComparison.Ordinal)) {
                return row;
            }
            Reindex();
            return (m_first.TryGetValue(key: name, value: out position) ? (Array[position] as JsonObject) : null);
        }

        private void Follow() {
            if ((Array.Count < m_indexed) || ((m_indexed > 0) && !ReferenceEquals(objA: Array[(m_indexed - 1)], objB: m_last))) {
                Reindex();
                return;
            }
            Extend();
        }
        private void Reindex() {
            m_first.Clear();
            m_indexed = 0;
            m_last = null;
            Extend();
        }
        private void Extend() {
            for (; (m_indexed < Array.Count); m_indexed++) {
                var node = Array[m_indexed];

                if ((node is JsonObject row) && (NameOf(row: row) is { } name)) {
                    _ = m_first.TryAdd(key: name, value: m_indexed);
                }
                m_last = node;
            }
        }
    }

    private static string? NameOf(JsonObject row) => row["name"]?.ToString();
    private static bool Named(JsonObject row, string name) => string.Equals(a: NameOf(row: row), b: name, comparisonType: StringComparison.Ordinal);

    /// <summary>Stands <paramref name="overlay"/> for <paramref name="target"/> while a template body expands into it, so
    /// a statement written into the overlay stands where one written into the target would.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="target">The object the template call stands in.</param>
    /// <param name="overlay">The object its body expands into.</param>
    /// <returns>The scope that stands the overlay down; nothing outside a document's lowering.</returns>
    public static Standing StandIn(DocumentScope scope, JsonObject target, JsonObject overlay) {
        if (Of(scope: scope) is not { } view) { return default; }
        view.m_overlays.Add(item: (overlay, view.LandingOf(target: target), new LayerIndex()));
        return new Standing(view: view);
    }

    // The object what is written into `target` lands in once every overlay over it is merged.
    private JsonObject LandingOf(JsonObject target) {
        for (var index = (m_overlays.Count - 1); (index >= 0); index--) {
            if (ReferenceEquals(objA: m_overlays[index].Overlay, objB: target)) { return m_overlays[index].Landing; }
        }
        return target;
    }

    /// <summary>An overlay standing for the root (<see cref="StandIn"/>).</summary>
    internal readonly struct Standing(WorldDocumentView? view) : IDisposable {
        /// <summary>Stands the innermost overlay down.</summary>
        public void Dispose() => view?.m_overlays.RemoveAt(index: (view.m_overlays.Count - 1));
    }

    private static WorldDocumentView? Of(DocumentScope scope) => Key.Read(scope: scope);
}
