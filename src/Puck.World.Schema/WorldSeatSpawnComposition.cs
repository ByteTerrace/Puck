using System.Text.Json.Nodes;

namespace Puck.World;

/// <summary>
/// The one ambiguity a basis can leave in where a world's seats boot. A basis names the spawn points its seats boot at
/// (<c>bodies.seatSpawns</c>); a document built on it that declares spawn points of its own (in its body or an import),
/// none of them a seat's, while leaving the seats on a spawn point only the basis places has said two things at once:
/// its own spawn reads as where its seats start, while they boot where the basis put them. Composition refuses that
/// document, naming its spawn point, the layer that declares it and the seats' spawn, until it names its seats' spawn
/// itself (or restates the basis's). A document that declares no spawn point inherits its basis's seats unasked.
/// </summary>
public static class WorldSeatSpawnComposition {
    /// <summary>Checks a document's layers against its composed basis.</summary>
    /// <param name="basisBodies">The composed basis's <c>bodies</c> member, or <see langword="null"/>.</param>
    /// <param name="basisSpawnPoints">The composed basis's <c>spawnPoints</c> member, or <see langword="null"/>.</param>
    /// <param name="layers">The document's own body and each of its imports: the layer's name, its <c>bodies</c>
    /// member and its <c>spawnPoints</c> member, each <see langword="null"/> when the layer writes none.</param>
    /// <param name="reason">The refusal, or empty when the seats' spawn is unambiguous.</param>
    /// <returns><see langword="true"/> when the document names its seats' spawn, the basis names none, a layer restates a
    /// seat's spawn point, or no layer declares a spawn point.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="layers"/> is <see langword="null"/>.</exception>
    public static bool TryCheck(JsonNode? basisBodies, JsonNode? basisSpawnPoints, IReadOnlyList<(string Layer, JsonNode? Bodies, JsonNode? SpawnPoints)> layers, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: layers);
        reason = string.Empty;

        if ((basisBodies?[propertyName: "seatSpawns"] is not JsonArray { Count: > 0 } seats) ||
            layers.Any(predicate: static layer => (layer.Bodies is JsonObject bodies) && (bodies.ContainsKey(propertyName: "seatSpawns") || bodies.ContainsKey(propertyName: "seatPose")))) {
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

    private static HashSet<string> Ids(JsonNode? spawnPoints) {
        var ids = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (spawnPoints is JsonArray rows) {
            foreach (var row in rows) {
                if ((row?[propertyName: "id"] is JsonValue value) && value.TryGetValue<string>(value: out var id)) {
                    _ = ids.Add(item: id);
                }
            }
        }

        return ids;
    }
}
