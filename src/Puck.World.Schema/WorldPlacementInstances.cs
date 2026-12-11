using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
/// <see cref="Expand(WorldPlacementsSection?)"/> is the one door from the authored form to the rows every reader meets:
/// it runs as a document is constructed from its members (a load, a compile's validation, a boot), and replaces each
/// instanced row and member by one row an instance, in the authored order, member by member. In instance k's row every
/// <see cref="Token"/> any of its members spells (its id, its parent, a response's row or key, a board's topology, an
/// inhabit's keys) reads as k, the instanced row stands at the k-th frame, and <see cref="WorldPlacement.Instance"/> is
/// k, so every prototype the row shows reads instance k's state through the same token
/// (<see cref="Resolve(string, int)"/>). A row the door cannot place (a member reaching no instanced row) is left as
/// authored, and validation refuses it by name, as it refuses an instanced row a mutation adds after the load.
/// </para>
/// </summary>
public static class WorldPlacementInstances {
    /// <summary>The token an instanced text spells where the instance's ordinal reads: a whole cell key
    /// (<c>state.gameStationGame.$instance</c>), a family member's index at the end of its row's name
    /// (<c>state.goStoneCodeOf$instance.17</c>), or any part of a member's id or reference.</summary>
    public const string Token = "$instance";

    private static readonly byte[] TokenUtf8 = Encoding.UTF8.GetBytes(s: Token);

    /// <summary>Returns whether a text spells <see cref="Token"/>.</summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the text spells the token.</returns>
    public static bool Spells(string? text) => ((text is not null) && text.Contains(value: Token, comparisonType: StringComparison.Ordinal));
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

    /// <summary>Returns a placements section as the world stands it: every instanced row and member replaced by its rows,
    /// one an instance (see the type's remarks). A section holding no instanced row is returned as it is.</summary>
    /// <param name="section">The authored section, or <see langword="null"/>.</param>
    /// <returns>The section the document holds.</returns>
    public static WorldPlacementsSection? Expand(WorldPlacementsSection? section) {
        if ((section?.Rows is not { Count: > 0 } rows) || !HoldsInstances(rows: rows)) {
            return section;
        }

        return (section with { Rows = Expand(rows: rows) });
    }
    /// <summary>Returns placement rows as the world stands them (<see cref="Expand(WorldPlacementsSection?)"/>).</summary>
    /// <param name="rows">The authored rows.</param>
    /// <returns>The rows the document holds; <paramref name="rows"/> itself when none is instanced.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldPlacement> Expand(IReadOnlyList<WorldPlacement> rows) {
        ArgumentNullException.ThrowIfNull(argument: rows);

        if (!HoldsInstances(rows: rows)) {
            return rows;
        }

        // The members by authored id: only a row spelling the token can be one, and the first of an id stands for it
        // (validation refuses a repeated id in the rows the expansion leaves).
        var members = new Dictionary<string, WorldPlacement>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            if (Spells(text: row?.Id) && (row!.Id is { } id)) { _ = members.TryAdd(key: id, value: row); }
        }

        var counts = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var expanded = new List<WorldPlacement>(capacity: rows.Count);
        var info = WorldJsonContext.Default.WorldPlacement;

        foreach (var row in rows) {
            var count = ((row is not null) ? CountOf(row: row, members: members, counts: counts, depth: 0) : 0);

            if (count <= 0) {
                expanded.Add(item: row!);

                continue;
            }

            var authored = JsonSerializer.SerializeToUtf8Bytes(value: (row! with { Instances = null }), jsonTypeInfo: info);

            for (var instance = 0; (instance < count); instance++) {
                var stood = (JsonSerializer.Deserialize(utf8Json: Substitute(utf8: authored, instance: instance), jsonTypeInfo: info)! with { Instance = instance });

                if (row.Instances is { } frames) {
                    var frame = frames[instance];

                    stood = stood with { Position = frame.Position, YawDegrees = frame.YawDegrees, Parent = frame.Parent };
                }

                expanded.Add(item: stood);
            }
        }

        return expanded;
    }

    /// <summary>Returns the prototypes a placement can show: its own, each response's and each deal variant's, in that
    /// order, each as often as the row names it.</summary>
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
    }
    /// <summary>Returns, for each prototype an instanced placement can show (<see cref="ShownPrototypes"/>), the
    /// instances that show it, ascending and each once: the instances whose state its <see cref="Token"/> reads.</summary>
    /// <param name="placements">The document's placements.</param>
    /// <returns>The instances by prototype id; a prototype no instanced row shows is absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="placements"/> is <see langword="null"/>.</exception>
    public static IReadOnlyDictionary<string, int[]> InstancesShowing(IReadOnlyList<WorldPlacement> placements) {
        ArgumentNullException.ThrowIfNull(argument: placements);

        var sets = new Dictionary<string, SortedSet<int>>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < placements.Count); index++) {
            if (placements[index] is not { Instance: { } instance } placement) { continue; }
            foreach (var id in ShownPrototypes(placement: placement)) {
                if (!sets.TryGetValue(key: id, value: out var set)) {
                    set = [];
                    sets.Add(key: id, value: set);
                }
                _ = set.Add(item: instance);
            }
        }

        return sets.ToDictionary(comparer: StringComparer.Ordinal, elementSelector: static pair => pair.Value.ToArray(), keySelector: static pair => pair.Key);
    }
    /// <summary>Returns whether a prototype reads an instance's state: a paint's colour or ink cell, or a text paint's
    /// template or scroll, of its palette or its attachment entries spells <see cref="Token"/>. Such a prototype is
    /// shown only by a still placement standing for an instance, whose ordinal the token reads.</summary>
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

    private static bool ScanReads(Puck.World.Authoring.CreationDocument document) {
        foreach (var entry in (document.Palette ?? [])) {
            foreach (var paint in (entry?.Paints ?? [])) {
                if ((paint is not null) && ReadsInstance(paint: paint)) { return true; }
            }
        }
        foreach (var entry in (document.PaletteAttach ?? [])) {
            foreach (var paint in (entry?.Paints ?? []).Concat(second: (entry?.Define?.Paints ?? []))) {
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
    // attach placement names; zero for a row that is neither (or reaches a cycle, which validation refuses as a
    // parent cycle in the rows left).
    private static int CountOf(WorldPlacement row, Dictionary<string, WorldPlacement> members, Dictionary<string, int> counts, int depth) {
        if (row.Instances is { } frames) {
            return frames.Count;
        }
        if (!Spells(text: row.Id) || (depth > members.Count)) {
            return 0;
        }
        if (counts.TryGetValue(key: row.Id, value: out var known)) {
            return known;
        }

        var count = 0;

        foreach (var reference in (ReadOnlySpan<string?>)[row.Parent, row.Attach?.Placement]) {
            if ((reference is not null) && members.TryGetValue(key: reference, value: out var owner) && !ReferenceEquals(objA: owner, objB: row)) {
                count = CountOf(row: owner, members: members, counts: counts, depth: (depth + 1));

                if (count > 0) { break; }
            }
        }

        counts[row.Id] = count;

        return count;
    }
    // The row's serialized bytes with every token replaced by the instance's ordinal. The serializer escapes no '$',
    // so the token stands in the bytes as authored.
    private static byte[] Substitute(byte[] utf8, int instance) {
        Span<byte> digits = stackalloc byte[11];

        if (!instance.TryFormat(utf8Destination: digits, bytesWritten: out var length, provider: CultureInfo.InvariantCulture)) {
            throw new InvalidOperationException(message: "an instance ordinal does not format.");
        }

        var occurrences = utf8.AsSpan().Count(value: TokenUtf8);
        var output = new byte[(utf8.Length + (occurrences * (length - TokenUtf8.Length)))];
        var source = utf8.AsSpan();
        var target = output.AsSpan();

        for (var at = source.IndexOf(value: TokenUtf8); (at >= 0); at = source.IndexOf(value: TokenUtf8)) {
            source[..at].CopyTo(destination: target);
            digits[..length].CopyTo(destination: target[at..]);
            target = target[(at + length)..];
            source = source[(at + TokenUtf8.Length)..];
        }
        source.CopyTo(destination: target);

        return output;
    }
}
