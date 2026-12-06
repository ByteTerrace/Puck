using System.Text.Json.Nodes;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

/// <summary>The document a lowering builds, as its own statements read it: the one door through which the emitter
/// asks whether a statement stands at the document's root and reads what earlier statements declared there (the
/// state section's spaces and rows, the timeline's clocks).</summary>
/// <remarks>A lowering holds one view (<see cref="Install"/>), and a module's expansion holds its own over the
/// document it expands into. Every read of a member goes through <see cref="Member"/>, so a lowering whose result is
/// kept can learn what of the document it read.</remarks>
/// <param name="root">The object the document's root statements write into.</param>
internal sealed class WorldDocumentView(JsonObject root) {
    /// <summary>The annotation a lowering scope holds its view under.</summary>
    public const string Key = "WorldDocumentView";

    /// <summary>Gets the object the document's root statements write into.</summary>
    public JsonObject Root { get; } = root;

    /// <summary>Holds a view of <paramref name="root"/> in <paramref name="annotations"/>.</summary>
    /// <param name="annotations">The lowering scope's annotations.</param>
    /// <param name="root">The object the document's root statements write into.</param>
    public static void Install(Dictionary<string, object?> annotations, JsonObject root) => annotations[Key] = new WorldDocumentView(root: root);
    /// <summary>Returns whether <paramref name="target"/> is the object the document's root statements write into, so
    /// a statement written there stands at the document's root.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="target">The object a statement lowers into.</param>
    /// <returns><see langword="true"/> at the root.</returns>
    public static bool IsRoot(DocumentScope scope, JsonObject target) => ((Of(scope: scope) is { } view) && ReferenceEquals(objA: target, objB: view.Root));
    /// <summary>Reads one of the document's root members as the statements lowered so far wrote it.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="name">The member's name.</param>
    /// <returns>The member, borrowed and never written; <see langword="null"/> when no statement wrote it, or outside
    /// a document's lowering.</returns>
    /// <remarks>What the document holds is no fact a kept evaluation's record can ask again, so a read while one is
    /// recorded leaves it unkept (<see cref="DocumentKeptEvaluations.NoteUnheld"/>).</remarks>
    public static JsonNode? Member(DocumentScope scope, string name) {
        DocumentKeptEvaluations.NoteUnheld();
        return Of(scope: scope)?.Root[propertyName: name];
    }

    private static WorldDocumentView? Of(DocumentScope scope) => (scope.Annotations.GetValueOrDefault(key: Key) as WorldDocumentView);
}
