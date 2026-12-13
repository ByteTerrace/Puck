using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Puck.Abstractions.Documents;

namespace Puck.World;

/// <summary>One frame an instanced placement stands at (<see cref="WorldPlacement.Instances"/>): instance k of the row
/// stands here in place of the row's own position, yaw and parent.</summary>
/// <param name="Position">The instance's local offset, in its <paramref name="Parent"/>'s frame or the world's.</param>
/// <param name="YawDegrees">The instance's yaw about +Y, degrees, added to its parent's.</param>
/// <param name="Parent">The placement the instance's frame composes over, or <see langword="null"/> for a world-space
/// instance.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldPlacementInstance(
    [property: DocumentUnit("m")] WorldPlacementTranslation Position,
    [property: DocumentUnit("deg")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float YawDegrees = 0f,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent = null
);
/// <summary>
/// Placement instancing: one definition a document carries once and a world stands once an instance. A row carrying
/// <see cref="WorldPlacement.Instances"/> is an instanced row; a row whose id spells <see cref="Token"/> and whose
/// <see cref="WorldPlacement.Parent"/> or <see cref="WorldPlacementAttach.Placement"/> names an instanced row or another
/// such member (by its authored id, which spells the token too) is a member of that row's instances. A room of game
/// stations is one instanced table and its members: every board, console and token is written once.
/// <para>
/// <see cref="TryStand"/> is the one door from the authored form to the rows every reader meets: the authored document
/// parse runs it (a load, a compile's validation, a boot), and it replaces each instanced row and member by one row an
/// instance, in the authored order, member by member, refusing past <see cref="MaxStoodRows"/>. In instance k's row
/// every <see cref="Token"/> any string or key of the row spells (its id, its parent, a response's row or key, a board's
/// topology, an inhabit's keys, a literal text) reads as k, the instanced row stands at the k-th frame, and
/// <see cref="WorldPlacement.Instance"/> is k, so every prototype the row shows reads instance k's state through the
/// same token (<see cref="Resolve(string, int)"/>). A row the door cannot place (a member reaching no instanced row) is
/// left as authored, and validation refuses it by name, as it refuses an instanced row in a document read from
/// canonical bytes or added by a mutation.
/// </para>
/// </summary>
public static class WorldPlacementInstances {
    /// <summary>The token an instanced text spells where the instance's ordinal reads: a whole cell key
    /// (<c>state.gameStationGame.$instance</c>), a family member's index at the end of its row's name
    /// (<c>state.goStoneCodeOf$instance.17</c>), or any part of a member's id or reference.</summary>
    public const string Token = "$instance";

    /// <summary>Returns whether a text spells <see cref="Token"/>.</summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the text spells the token.</returns>
    public static bool Spells(string? text) => ((text is not null) && text.Contains(value: Token, comparisonType: StringComparison.Ordinal));
    /// <summary>Returns whether a name is an instance template an author may write: it spells <see cref="Token"/>, and
    /// the name each instance reads (the first's standing for every one, since an ordinal is digits) is one an author
    /// may write (<see cref="GeneratedName.TryValidateAuthored"/>). The token is the one generated spelling the
    /// placements section admits; any other reserved spelling beside it is refused as it is anywhere.</summary>
    /// <param name="name">The name.</param>
    /// <returns><see langword="true"/> for an instance template whose instances' names are authored names.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static bool IsAuthoredTemplate(string name) => (Spells(text: name) && GeneratedName.TryValidateAuthored(name: Resolve(instance: 0, text: name), reason: out _));
    /// <summary>Returns a text as instance <paramref name="instance"/> reads it: every <see cref="Token"/> it spells
    /// replaced by the instance's ordinal in invariant digits. A text that spells none, or a negative instance (a row that
    /// stands for none), returns the text itself.</summary>
    /// <param name="text">The text: a binding token, a template line, a key or a name.</param>
    /// <param name="instance">The instance's ordinal, or negative for none.</param>
    /// <returns>The resolved text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static string Resolve(string text, int instance) {
        ArgumentNullException.ThrowIfNull(argument: text);

        return (((instance < 0) || !Spells(text: text))
            ? text
            : text.Replace(oldValue: Token, newValue: instance.ToString(provider: CultureInfo.InvariantCulture), comparisonType: StringComparison.Ordinal));
    }
    /// <summary>Returns a text as the placement <paramref name="placement"/> reads it (<see cref="Resolve(string, int)"/>
    /// at its <see cref="WorldPlacement.Instance"/>, or unchanged for a row that stands for none).</summary>
    /// <param name="text">The text.</param>
    /// <param name="placement">The placement reading it.</param>
    /// <returns>The resolved text.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static string Resolve(string text, WorldPlacement placement) {
        ArgumentNullException.ThrowIfNull(argument: placement);

        return Resolve(text: text, instance: (placement.Instance ?? -1));
    }

    /// <summary>The most rows an authored document's placements may stand once its instances expand: the ceiling
    /// <see cref="TryStand"/> refuses past before it writes a row, so a small document cannot ask the load for an
    /// unbounded number of rows.</summary>
    public const int MaxStoodRows = (1 << 17);

    /// <summary>Returns an authored document as the world stands it: every instanced row and member of its placements
    /// replaced by its rows, one an instance (see the type's remarks). The one door from the authored form, run by the
    /// authored document parse (<see cref="WorldJsonPayload"/>) and nowhere else: a document read from its canonical
    /// bytes (a checkpoint, a replay, a delivery, a projection) was written from rows already stood, and one carrying
    /// <see cref="WorldPlacement.Instances"/> is refused by validation rather than expanded.</summary>
    /// <param name="definition">The authored document, as parsed.</param>
    /// <param name="stood">The document holding the stood rows; <paramref name="definition"/> itself when no row is
    /// instanced, or on refusal.</param>
    /// <param name="reason">Why the placements cannot stand: an instanced row with no frame or a missing one, more
    /// rows than <see cref="MaxStoodRows"/>, or a substitution that makes two of a map's keys one; empty on
    /// success.</param>
    /// <returns><see langword="true"/> when the placements stood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool TryStand(WorldDefinition definition, out WorldDefinition stood, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        stood = definition;
        reason = string.Empty;
        if ((definition.PlacementsRaw is not { Rows: { Count: > 0 } rows } section) || !HoldsInstances(rows: rows)) {
            return true;
        }
        if (!TryExpand(expanded: out var expanded, reason: out reason, rows: rows)) {
            return false;
        }

        stood = (definition with { PlacementsRaw = (section with { Rows = expanded }) });

        return true;
    }
    // The rows the world stands: each instanced row and member once an instance, every other row as authored. The
    // instance counts and the total are found before any row is written, so a refusal costs no expansion.
    private static bool TryExpand(IReadOnlyList<WorldPlacement> rows, out IReadOnlyList<WorldPlacement> expanded, out string reason) {
        expanded = rows;

        // The members by authored id: only a row spelling the token can be one, and the first of an id stands for it
        // (validation refuses a repeated id in the rows the expansion leaves).
        var members = new Dictionary<string, WorldPlacement>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            if (Spells(text: row?.Id) && (row!.Id is { } id)) { _ = members.TryAdd(key: id, value: row); }
        }

        var counts = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var walking = new HashSet<string>(comparer: StringComparer.Ordinal);
        var stands = new int[rows.Count];
        var total = 0L;

        for (var index = 0; (index < rows.Count); index++) {
            if (rows[index] is not { } row) {
                total++;

                continue;
            }
            if (row.Instances is { } frames) {
                if (frames.Count == 0) {
                    reason = $"placements[{index}] '{row.Id}' carries instances but names no frame; an instanced row stands at least one instance.";

                    return false;
                }
                for (var frame = 0; (frame < frames.Count); frame++) {
                    if (frames[frame] is null) {
                        reason = $"placements[{index}] '{row.Id}' instances[{frame}] is required.";

                        return false;
                    }
                }
            }
            stands[index] = CountOf(counts: counts, members: members, row: row, walking: walking);
            total += Math.Max(val1: stands[index], val2: 1);
            if (total > MaxStoodRows) {
                reason = $"placements stand more than {MaxStoodRows} rows once their instances expand (at placements[{index}] '{row.Id}').";

                return false;
            }
        }

        var stood = new List<WorldPlacement>(capacity: (int)total);
        var info = WorldJsonContext.Authored.WorldPlacement;

        try {
            for (var index = 0; (index < rows.Count); index++) {
                var row = rows[index];

                if (stands[index] <= 0) {
                    stood.Add(item: row);

                    continue;
                }
                // A member reads as the instance's ordinal throughout; an instanced row also stands at the instance's
                // frame, whose own strings (a bound position, a parent) read the ordinal as the row's do.
                var frames = row.Instances;
                var authored = ((frames is null) ? TreeOf(info: info, row: row) : null);

                for (var instance = 0; (instance < stands[index]); instance++) {
                    var tree = (authored ?? TreeOf(info: info, row: (row with {
                        Instances = null,
                        Parent = frames![instance].Parent,
                        Position = frames[instance].Position,
                        YawDegrees = frames[instance].YawDegrees,
                    })));

                    stood.Add(item: (Read(info: info, tree: tree, instance: instance) with { Instance = instance, Instances = null }));
                }
            }
        } catch (InvalidOperationException exception) {
            reason = exception.Message;

            return false;
        }

        expanded = stood;
        reason = string.Empty;

        return true;
    }

    /// <summary>Returns the prototypes a placement can show: its own, each response's, each deal variant's, each scatter
    /// variant's and its contribution's slot creation, in that order, each as often as the row names it.</summary>
    /// <param name="placement">The placement.</param>
    /// <returns>The prototype ids.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="placement"/> is <see langword="null"/>.</exception>
    public static IEnumerable<string> ShownPrototypes(WorldPlacement placement) {
        ArgumentNullException.ThrowIfNull(argument: placement);

        if (placement.PrototypeId is { } own) { yield return own; }
        foreach (var response in (placement.Respond ?? [])) {
            if (response?.PrototypeId is { } swapped) { yield return swapped; }
        }
        foreach (var variant in (placement.Deal?.Variants?.Map.Values ?? [])) {
            if (variant is not null) { yield return variant; }
        }
        foreach (var variant in (placement.Scatter?.Variants ?? [])) {
            if (variant?.PrototypeId is { } scattered) { yield return scattered; }
        }
        if (placement.Contribution?.SlotCreationId is { } slot) { yield return slot; }
    }
    /// <summary>Returns why a row of a stood document breaks instancing, each reason once and naming
    /// <paramref name="path"/>: an instanced row or a member exists only before the authored parse stands it, so one met
    /// in a stood document was left by that parse (a member reaching no instanced row), delivered or projected, or added
    /// by a mutation; an instance ordinal is non-negative; and a prototype whose paints read an instance's state is shown
    /// only by a still row standing for one (<see cref="StandsStill"/>), the one path presentation resolves the token
    /// on. The validator and a projection's admission (<c>WorldProjection.TryToDefinition</c>) both judge every row
    /// through it.</summary>
    /// <param name="placement">The row.</param>
    /// <param name="path">The row's document path, which each reason opens with.</param>
    /// <param name="prototypeOf">Finds a prototype by id, or <see langword="null"/> for an id the document holds no
    /// row of (which reads no instance here; the document's own check names it).</param>
    /// <returns>The reasons; none for a row that keeps instancing's rules.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static IEnumerable<string> Refusals(WorldPlacement placement, string path, Func<string, WorldPrototype?> prototypeOf) {
        ArgumentNullException.ThrowIfNull(argument: placement);
        ArgumentNullException.ThrowIfNull(argument: path);
        ArgumentNullException.ThrowIfNull(argument: prototypeOf);

        if (placement.Instances is not null) {
            yield return $"{path}.instances stands its instances only as an authored document is parsed; a row in a stood document cannot carry them.";
        }
        if (Spells(text: placement.Id)) {
            yield return $"{path}.id '{placement.Id}' spells '{Token}' but reaches no instanced placement through its parent or its attach placement, so no instance's ordinal can read in it.";
        }
        if (placement.Instance is < 0) {
            yield return $"{path}.instance must be a non-negative instance ordinal.";
        }
        foreach (var id in ShownPrototypes(placement: placement)) {
            if ((prototypeOf(arg: id) is not { } creation) || !ReadsInstance(creation: creation)) {
                continue;
            }
            if (placement.Instance is null) {
                yield return $"{path} shows prototype '{id}', whose paints read '{Token}', but stands for no instance.";
            } else if (!StandsStill(creation: creation, placement: placement)) {
                yield return $"{path} shows prototype '{id}', whose paints read '{Token}', but does not stand still: only a still placement reads a prototype at its instance.";
            }
        }
    }
    /// <summary>Returns whether a row reads a prototype at its instance: it renders as a static stamp
    /// (<see cref="WorldPlacementStamp.IsStatic"/>), a deal template judged as the still children it deals
    /// (<see cref="WorldPlacementDeal.Child"/>), since a template draws nothing itself.</summary>
    /// <param name="creation">The prototype the row shows.</param>
    /// <param name="placement">The row.</param>
    /// <returns><see langword="true"/> when the row stands still.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static bool StandsStill(WorldPrototype creation, WorldPlacement placement) {
        ArgumentNullException.ThrowIfNull(argument: placement);

        return WorldPlacementStamp.IsStatic(creation: creation, placement: ((placement.Deal is null) ? placement : (placement with { Deal = null })));
    }
    private static readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyList<WorldPlacement>, Dictionary<string, int[]>> Showing = new();

    internal static void CarryAcrossHolding(IReadOnlyList<WorldPlacement> before, IReadOnlyList<WorldPlacement> after) {
        if (Showing.TryGetValue(before, out var held)) { Showing.AddOrUpdate(after, held); }
    }

    /// <summary>Returns, for each prototype an instanced placement can show (<see cref="ShownPrototypes"/>), the
    /// instances that show it, ascending and each once: the instances whose state its <see cref="Token"/> reads.</summary>
    /// <param name="placements">The document's placements.</param>
    /// <returns>The instances by prototype id; a prototype no instanced row shows is absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="placements"/> is <see langword="null"/>.</exception>
    public static IReadOnlyDictionary<string, int[]> InstancesShowing(IReadOnlyList<WorldPlacement> placements) {
        ArgumentNullException.ThrowIfNull(argument: placements);

        return Showing.GetValue(placements, static rows => {
            var sets = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var placement in rows) {
                if (placement is not { Instance: { } instance }) { continue; }
                foreach (var id in ShownPrototypes(placement)) {
                    if (!sets.TryGetValue(id, out var set)) { sets.Add(id, set = []); }
                    set.Add(instance);
                }
            }
            var result = new Dictionary<string, int[]>(sets.Count, StringComparer.Ordinal);
            foreach (var (id, set) in sets) {
                set.Sort();
                var count = 0;
                for (var i = 0; i < set.Count; i++) {
                    if (count == 0 || set[i] != set[count - 1]) { set[count++] = set[i]; }
                }
                result.Add(id, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(set)[..count].ToArray());
            }
            return result;
        });
    }
    /// <summary>Returns whether a prototype reads an instance's state: a paint's colour or ink cell, or a text paint's
    /// template or scroll, of its palette spells <see cref="Token"/>. Such a prototype is shown only by a still
    /// placement standing for an instance, whose ordinal the token reads.</summary>
    /// <param name="creation">The prototype.</param>
    /// <returns><see langword="true"/> when the prototype reads an instance's state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="creation"/> is <see langword="null"/>.</exception>
    public static bool ReadsInstance(WorldPrototype creation) {
        ArgumentNullException.ThrowIfNull(argument: creation);

        return Readings.GetValue(key: creation.Document, derive: static document => (ScanReads(document: document) ? ReadsToken : Reads.None)).Value;
    }
    /// <summary>Returns whether a paint reads an instance's state: its colour, its ink cell or its text spells
    /// <see cref="Token"/>.</summary>
    /// <param name="paint">The paint.</param>
    /// <returns><see langword="true"/> when the paint spells the token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="paint"/> is <see langword="null"/>.</exception>
    public static bool ReadsInstance(Puck.World.Authoring.PalettePaintDocument paint) {
        ArgumentNullException.ThrowIfNull(argument: paint);

        return (Spells(text: paint.Color) || Spells(text: paint.Text?.Template) || Spells(text: paint.Text?.Scroll));
    }

    // Whether a creation document reads an instance's state, derived once per document.
    private sealed class Reads(bool value) {
        public static readonly Reads None = new(value: false);

        public bool Value { get; } = value;
    }
    private static readonly Reads ReadsToken = new(value: true);
    private static readonly Puck.Abstractions.CodeDerivedTable<Puck.World.Authoring.CreationDocument, Reads> Readings = new();

    // Only a palette slot's paints are drawn at a placement's instance; an attachment's are refused by validation, since
    // an attachment is worn only through a look, which stands for no instance.
    private static bool ScanReads(Puck.World.Authoring.CreationDocument document) {
        foreach (var entry in (document.Palette ?? [])) {
            foreach (var paint in (entry?.Paints ?? [])) {
                if ((paint is not null) && ReadsInstance(paint: paint)) { return true; }
            }
        }

        return false;
    }
    private static bool HoldsInstances(IReadOnlyList<WorldPlacement> rows) {
        for (var index = 0; (index < rows.Count); index++) {
            if (rows[index]?.Instances is not null) { return true; }
        }

        return false;
    }
    // The instances a row stands for: its own frames' count, or the count of the instanced row or member its parent or
    // attach placement names; zero for a row that is neither, or that reaches a member already on the walk (a cycle,
    // which validation refuses as a parent cycle in the rows left). Each member is counted once.
    private static int CountOf(WorldPlacement row, Dictionary<string, WorldPlacement> members, Dictionary<string, int> counts, HashSet<string> walking) {
        if (row.Instances is { } frames) {
            return frames.Count;
        }
        if (!Spells(text: row.Id)) {
            return 0;
        }
        if (counts.TryGetValue(key: row.Id, value: out var known)) {
            return known;
        }
        if (!walking.Add(item: row.Id)) {
            return 0;
        }

        var count = 0;

        foreach (var reference in (ReadOnlySpan<string?>)[row.Parent, row.Attach?.Placement]) {
            if ((reference is not null) && members.TryGetValue(key: reference, value: out var owner) && !ReferenceEquals(objA: owner, objB: row)) {
                count = CountOf(counts: counts, members: members, row: owner, walking: walking);

                if (count > 0) { break; }
            }
        }

        _ = walking.Remove(item: row.Id);
        counts[row.Id] = count;

        return count;
    }
    // A row's authored tree, the form the substitution walks.
    private static JsonNode TreeOf(WorldPlacement row, JsonTypeInfo<WorldPlacement> info) =>
        (JsonSerializer.SerializeToNode(jsonTypeInfo: info, value: row) ?? throw new InvalidOperationException(message: $"placement '{row.Id}' serializes to null."));
    // A row as instance `instance` reads it: the tree with the token replaced by the ordinal in every string value and
    // every member name, read back through the row's own type. Only strings change, so the structure and every number
    // stand as authored; two member names one ordinal makes equal are refused by name rather than one dropping the other.
    private static WorldPlacement Read(JsonNode tree, int instance, JsonTypeInfo<WorldPlacement> info) {
        var ordinal = instance.ToString(provider: CultureInfo.InvariantCulture);

        return (Substitute(node: tree, ordinal: ordinal).Deserialize(jsonTypeInfo: info)
            ?? throw new InvalidOperationException(message: "an instanced placement reads as null."));
    }
    private static JsonNode? Substitute(JsonNode? node, string ordinal) {
        switch (node) {
            case null:
                return null;
            case JsonObject members: {
                var copy = new JsonObject();
                var authored = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

                foreach (var (name, value) in members) {
                    var stood = (Spells(text: name) ? name.Replace(oldValue: Token, newValue: ordinal, comparisonType: StringComparison.Ordinal) : name);

                    if (!authored.TryAdd(key: stood, value: name)) {
                        throw new InvalidOperationException(message: $"an instanced placement's keys '{authored[stood]}' and '{name}' both read as '{stood}' at instance {ordinal}.");
                    }
                    copy.Add(propertyName: stood, value: Substitute(node: value, ordinal: ordinal));
                }

                return copy;
            }
            case JsonArray elements: {
                var copy = new JsonArray();

                foreach (var element in elements) { copy.Add(item: Substitute(node: element, ordinal: ordinal)); }

                return copy;
            }
            default:
                return (((node.GetValueKind() == JsonValueKind.String) && (node.GetValue<string>() is { } text) && Spells(text: text))
                    ? JsonValue.Create(value: text.Replace(oldValue: Token, newValue: ordinal, comparisonType: StringComparison.Ordinal))
                    : node.DeepClone());
        }
    }
}
