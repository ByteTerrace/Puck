using System.Text.Json.Nodes;

namespace Puck.World;

/// <summary>
/// The one ambiguity the documents a world refines (its basis: the <c>defaults</c> imports, composed) can leave in where
/// its seats boot. A basis names the spawn points its seats boot at (<c>bodies.seatSpawns</c>); a document built on it
/// that declares spawn points of its own (in its body or an ordinary import), none of them a seat's, while leaving the
/// seats on a spawn point only the basis places has said two things at once: its own spawn reads as where its seats
/// start, while they boot where the basis put them. Composition refuses that document, naming its spawn point, the
/// layer that declares it and the seats' spawn, until it names its seats' spawn itself (or restates the basis's). A
/// document that declares no spawn point inherits its basis's seats unasked.
/// </summary>
public static class WorldSeatSpawnComposition {
    /// <summary>Checks a document's layers against its composed basis.</summary>
    /// <param name="basisBodies">The composed basis's <c>bodies</c> member, or <see langword="null"/>.</param>
    /// <param name="basisSpawnPoints">The composed basis's <c>spawnPoints</c> member, or <see langword="null"/>.</param>
    /// <param name="layers">The document's own body and each of its ordinary imports: the layer's name, its
    /// <c>bodies</c> member and its <c>spawnPoints</c> member, each <see langword="null"/> when the layer writes
    /// none.</param>
    /// <param name="reason">The refusal, or empty when the seats' spawn is unambiguous.</param>
    /// <returns><see langword="true"/> when the document names its seats' spawn, the basis names none, a layer restates a
    /// seat's spawn point, or no layer declares a spawn point.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="layers"/> is <see langword="null"/>.</exception>
    public static bool TryCheck(JsonNode? basisBodies, JsonNode? basisSpawnPoints, IReadOnlyList<(string Layer, JsonNode? Bodies, JsonNode? SpawnPoints)> layers, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: layers);
        reason = string.Empty;

        if ((basisBodies?[propertyName: SeatSpawnsMemberName] is not JsonArray { Count: > 0 } seats) ||
            layers.Any(predicate: static layer => (layer.Bodies is JsonObject bodies) && (bodies.ContainsKey(propertyName: SeatSpawnsMemberName) || bodies.ContainsKey(propertyName: SeatPoseMemberName)))) {
            return true;
        }

        var basisIds = Ids(spawnPoints: basisSpawnPoints);
        var seatIds = seats.Select(selector: static seat => ((seat is JsonValue value) && value.TryGetValue<string>(value: out var id)) ? id : null).OfType<string>().Distinct(comparer: StringComparer.Ordinal).ToArray();
        string? declared = null;
        string? declarer = null;

        foreach (var (layer, _, spawnPoints) in layers) {
            foreach (var id in Ids(spawnPoints: spawnPoints)) {
                if (seatIds.Contains(value: id, comparer: StringComparer.Ordinal)) {
                    return true;
                }
                // A spawn point the basis also declares is a move, the plainest sign of where the author means to stand.
                if ((declared is null) || (basisIds.Contains(value: id) && !basisIds.Contains(value: declared))) {
                    (declared, declarer) = (id, layer);
                }
            }
        }
        if (declared is null) {
            return true;
        }

        var verb = (basisIds.Contains(value: declared) ? "moves the basis's" : "declares");

        reason = $"spawnPoints: {declarer} {verb} spawn point '{declared}', but the seats still boot at {string.Join(separator: ", ", values: seatIds.Select(selector: static id => $"'{id}'"))}, which only the basis places (its bodies.seatSpawns); name the seats' spawn in this document's bodies.seatSpawns";

        return false;
    }

    /// <summary>Puts back into a save's delta the seats' spawn a document states for composition's sake. A delta drops
    /// a member equal to its stack's, so a restated <c>bodies.seatSpawns</c> or <c>bodies.seatPose</c> would vanish,
    /// though it is what lets the document's own spawn points stand beside its basis's seats (<see cref="TryCheck"/>).
    /// The delta keeps each such member the document wrote, and the seats' spawn when the delta declares spawn points
    /// while the document wrote neither.</summary>
    /// <param name="written">The document's own layer as it stood before the save, or <see langword="null"/>.</param>
    /// <param name="target">The canonical document the save reproduces.</param>
    /// <param name="delta">The delta the save writes over its basis and imports; the restatement is added to it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="delta"/> is
    /// <see langword="null"/>.</exception>
    public static void KeepRestatement(JsonObject? written, JsonObject target, JsonObject delta) {
        ArgumentNullException.ThrowIfNull(argument: target);
        ArgumentNullException.ThrowIfNull(argument: delta);

        var bodies = (delta[propertyName: BodiesMemberName] as JsonObject);

        if ((target[propertyName: BodiesMemberName] is not JsonObject targetBodies) ||
            ((bodies is not null) && (bodies.ContainsKey(propertyName: SeatSpawnsMemberName) || bodies.ContainsKey(propertyName: SeatPoseMemberName)))) {
            return;
        }

        var writtenBodies = ((written is null) ? null : (written[propertyName: BodiesMemberName] as JsonObject));
        string[] members = [.. SeatMembers.Where(predicate: name => (writtenBodies?.ContainsKey(propertyName: name) ?? false))];

        if ((members.Length == 0) && delta.ContainsKey(propertyName: SpawnPointsMemberName)) {
            members = [SeatSpawnsMemberName];
        }
        foreach (var name in members) {
            if (targetBodies[propertyName: name] is { } value) {
                if (bodies is null) {
                    bodies = [];
                    delta[propertyName: BodiesMemberName] = bodies;
                }
                bodies[propertyName: name] = value.DeepClone();
            }
        }
    }

    private const string BodiesMemberName = "bodies";
    private const string SeatPoseMemberName = "seatPose";
    private const string SeatSpawnsMemberName = "seatSpawns";
    private const string SpawnPointsMemberName = "spawnPoints";
    private static readonly string[] SeatMembers = [SeatSpawnsMemberName, SeatPoseMemberName];

    // The spawn points a layer declares: a tombstone row (`$drop`) removes one and declares nothing.
    private static HashSet<string> Ids(JsonNode? spawnPoints) {
        var ids = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (spawnPoints is JsonArray rows) {
            foreach (var row in rows) {
                if ((row?[propertyName: WorldDocumentBasis.DropMemberName] is JsonValue drop) && drop.TryGetValue<bool>(value: out var dropped) && dropped) {
                    continue;
                }
                if ((row?[propertyName: "id"] is JsonValue value) && value.TryGetValue<string>(value: out var id)) {
                    _ = ids.Add(item: id);
                }
            }
        }

        return ids;
    }
}
