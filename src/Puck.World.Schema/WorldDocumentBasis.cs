using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;

namespace Puck.World;

/// <summary>
/// Layered world-document composition — the mechanism behind the document root's <c>basis</c> member (see
/// <see cref="WorldDefinition.Basis"/>). A world file naming a basis is a delta: at load,
/// <see cref="WorldDefinitionFileSource"/> resolves the basis chain (each file's <c>basis</c> against its own
/// directory), merges each derived tree over its basis with <see cref="TryMerge"/>, strips the consumed <c>basis</c>
/// member, and hands the composed tree to the one strict parse → migrate → validate gate every flat document already
/// crosses. Composition is raw-JSON-tree work, deliberately: a partial basis document (a template authoring only the
/// shared sections) cannot parse as a <see cref="WorldDefinition"/> on its own — the context's required-member
/// posture refuses it — so the model only ever sees the finished composition.
/// </summary>
/// <remarks>
/// <para>Merge rules (derived over basis, derived wins):</para>
/// <list type="bullet">
/// <item><description>Objects merge member-wise, recursively: a member the derived tree authors replaces or refines
/// the basis's; a member it omits inherits; an authored <c>null</c> removes the inherited member (how a derived
/// world clears an optional section its basis authors — e.g. <c>"gravity": null</c> derives a zero-gravity world
/// from a gravity-carrying basis). An object carrying <c>"$replace": true</c> replaces wholesale, keeping its
/// member order and literal null values; the marker itself is consumed.</description></item>
/// <item><description>The root's <c>shades</c> rows compose whole: each is a shade program under its content identity
/// (<see cref="WorldShadeTable"/>), so a layer's row of a key another layer holds is the same program and is adopted
/// whole, never merged member by member, and two imports holding one program never collide.</description></item>
/// <item><description>A <c>$type</c>-discriminated object whose derived discriminator differs from the basis's
/// replaces wholesale — the arms of a union share no members, so merging across them could only compose a row the
/// strict parse refuses.</description></item>
/// <item><description>A row list whose rows all carry the document's settled identity vocabulary — the first of
/// <c>id</c> / <c>name</c> / <c>key</c> / <c>index</c> present on every row of both lists, or, for grant rows, the
/// <c>grantee</c> + <c>capability</c> + <c>subject</c> triple taken together — merges by key: a derived row refines
/// its same-key basis row in place (basis order is preserved — list order is meaning for spawn seats and rules), a
/// new key appends in authored order, and a tombstone row <c>{"&lt;key&gt;": …, "$drop": true}</c> removes the named
/// basis row. A tombstone naming no basis row refuses by name. A row's <c>$before</c> positions it before the named
/// surviving identity after merging; missing targets and cycles refuse.</description></item>
/// <item><description>An effect list (any list holding a row whose <c>$type</c> is one of the effect arms the model
/// declares for <see cref="Puck.State.ActionEffect"/>) is an ordered program, never a keyed set: an effect's
/// <c>key</c> names the cell it writes, and two effects may write one cell. It never keys, so it replaces
/// wholesale as the next rule says.</description></item>
/// <item><description>A list that cannot key (scalar elements, mixed shapes, or duplicate keys on either side)
/// replaces wholesale, and a keyed list can opt into the same with a leading marker row
/// <c>{"$replace": true}</c>. A creation's <c>shapes</c> list is the exception: two non-empty lists that cannot key
/// refuse by name, because a refinement that loses its identity would otherwise discard the basis creation's shapes
/// silently; a creation's shape rows name themselves (an <c>id</c> or a <c>name</c> on every row) or lead with
/// <c>$replace</c>.</description></item>
/// </list>
/// <para><c>$drop</c>/<c>$replace</c>/<c>$before</c> are compose-time vocabulary only: <see cref="TryMerge"/> consumes them, so
/// they never reach the parser; <c>$drop</c> and <c>$before</c> outside a keyed list refuse by name rather
/// than flowing through to an unmapped-member parse failure.</para>
/// <para><c>basis</c> here is the document a delta layers over — unrelated to the coordinate basis the validator's
/// <c>TryCardinalBasis</c>/<c>WorldFaceCatalog</c> geometry speaks of.</para>
/// <para><see cref="Diff"/> is the inverse: given a basis tree and a target tree it computes the delta whose
/// <see cref="TryMerge"/> over the basis reproduces the target — the derivation-preserving <c>world.save</c> path.
/// Callers must verify the round trip (<see cref="TryMerge"/> + <see cref="Puck.Abstractions.Documents.OrderedJson.Equals"/>) before trusting a
/// computed delta, and fall back to a flat save when it fails.</para>
/// <para><c>imports</c> is the fan-in half of composition beside <c>basis</c>'s single-parent chain: an ordered list
/// of <see cref="WorldImport"/> entries (each document resolved against the importing file's own directory, exactly
/// like <c>basis</c>; an entry carrying <c>as</c> composes its fragment's names under that alias through
/// <see cref="WorldModuleNamespace"/>), letting several documents each own one disjoint slice of a world (one per
/// a subsystem used by multiple worlds) rather than forcing every slice through one basis chain. Each import is fully
/// resolved, including its own <c>basis</c> and <c>imports</c>. <see cref="TryMergeImports"/> folds defaults imports
/// and ordinary imports separately in authored order. Composition applies the basis, the two import tiers, and the
/// file's own body in order, each refining the one before. Both consumed
/// members are stripped before the strict parse, exactly like <c>basis</c>. Collision policy: within the basis
/// chain a derived row REFINES its same-key basis row (unchanged, the rule above) — imports are the opposite,
/// siblings within their tier, so a same-name member of an object or of a same-key row, or a same
/// unkeyed list, both authored by two imports is a refusal by name (naming the two importing fragments) UNLESS the importing file's own
/// body also declares that same path — the explicit resolution <see cref="TryMergeImports"/>'s remarks describe. Two
/// imports agreeing on a value (typically because they share a common ancestor somewhere in their own basis/import
/// graphs) never collide, so a shared basis diamond composes fine. Cycles across basis and import edges together
/// refuse by name, and both share the one <see cref="MaxChainDepth"/> ceiling.</para>
/// </remarks>
public static class WorldDocumentBasis {
    /// <summary>The document root member naming the basis document this file layers over.</summary>
    public const string BasisMemberName = "basis";
    /// <summary>The tombstone member: a row carrying <c>"$drop": true</c> beside its identity key removes the
    /// same-key basis row during a keyed-list merge.</summary>
    public const string DropMemberName = "$drop";
    /// <summary>Positions a keyed row before another surviving row's identity during composition.</summary>
    public const string BeforeMemberName = "$before";
    /// <summary>The document root member naming, in order, the fragment documents this file imports — the fan-in
    /// half of composition beside the single-parent <see cref="BasisMemberName"/> chain (see the type remarks).</summary>
    public const string ImportsMemberName = "imports";
    /// <summary>The document root member holding the world's shade programs, each under its content identity; its rows
    /// compose whole (see the type remarks).</summary>
    public const string ShadesMemberName = "shades";
    /// <summary>The basis-chain depth ceiling, refusals included — a recursion bound, not an authoring target; a
    /// chain this deep is unreadable long before it is unloadable. Shared by the import graph: any path through
    /// basis and import edges together is capped at this many documents.</summary>
    public const int MaxChainDepth = 8;
    /// <summary>The wholesale-replacement marker: an object carrying <c>"$replace": true</c> replaces the basis
    /// object; a keyed list whose FIRST element is exactly that marker replaces the basis list instead of merging.</summary>
    public const string ReplaceMemberName = "$replace";

    // The settled row-identity vocabulary, in precedence order (see the type remarks and documents.md's "Identity
    // conventions"): stable string ids, then names, then a state cell's own key, then the screen family's position
    // index, then a grant row's composite identity (grantee, capability and subject together, the triple the grant
    // table itself keys a hold by). A composite key names its members joined by CompositeKeySeparator.
    private static readonly string[] RowKeyPrecedence = ["id", "name", "key", "index", "grantee+capability+subject"];
    private static readonly string[] SelectorCaseKey = ["value"];
    private const char CompositeKeySeparator = '+';

    internal static Dictionary<JsonNode, int> IndexRows(IList<JsonNode?> list, string key, out string duplicate) {
        var rows = new Dictionary<JsonNode, int>(list.Count, DocumentValueEqualityComparer.Instance);
        var firstDuplicate = int.MaxValue;
        duplicate = string.Empty;
        for (var index = 0; index < list.Count; index++) {
            var identity = RowIdentity(list[index], key);
            if (identity is null) { continue; }
            if (!rows.TryAdd(identity, index) && rows[identity] < firstDuplicate) {
                firstDuplicate = rows[identity];
                duplicate = $"{key} {DescribeKey(identity)}";
            }
        }
        return rows;
    }

    // Copies a row's identity members onto another row: the one member of a simple key, every member of a composite.
    private static void CopyRowIdentity(JsonObject source, JsonObject target, string key) {
        foreach (var member in key.Split(separator: CompositeKeySeparator)) {
            target[propertyName: member] = source[propertyName: member]?.DeepClone();
        }
    }
    private static string DescribeKey(JsonNode? value) {
        return (value?.ToJsonString() ?? "(absent)");
    }
    /// <summary>Returns a row's identity under a key <see cref="TryFindRowKey"/> found: the member's value for a simple
    /// key, or a fresh array of the members' values, in key order, for a composite one.</summary>
    /// <param name="row">The row, a JSON object; anything else has no identity.</param>
    /// <param name="key">The identity key <see cref="TryFindRowKey"/> returned.</param>
    /// <returns>The identity node to compare with <see cref="DocumentValueEqualityComparer"/>, or <see langword="null"/> when the
    /// row is not an object or carries no such member.</returns>
    public static JsonNode? RowIdentity(JsonNode? row, string key) {
        ArgumentNullException.ThrowIfNull(argument: key);

        if (row is not JsonObject rowObject) {
            return null;
        }

        if (!key.Contains(value: CompositeKeySeparator)) {
            return rowObject[propertyName: key];
        }

        var identity = new JsonArray();

        foreach (var member in key.Split(separator: CompositeKeySeparator)) {
            identity.Add(value: rowObject[propertyName: member]?.DeepClone());
        }

        return identity;
    }
    private static JsonNode DiffList(JsonArray basis, JsonArray target) {
        if (!TryFindRowKey(
            ambiguity: out _,
            basis: basis,
            key: out var key,
            overlay: target
        )) {
            return ((JsonArray)target.DeepClone());
        }

        // A keyed reconstruction replays surviving basis rows in basis order, then appends new keys in target order.
        // For reordered targets the diff chooses the wholesale marker form rather than synthesizing positions.
        // TryFindRowKey proved every row of both lists carries the key once, so each lookup is one hash probe.
        var basisRows = IndexRows(basis, key, out _);
        var targetRows = IndexRows(target, key, out _);
        var reconstructed = new List<JsonNode?>();

        foreach (var basisRow in basis) {
            var basisKey = RowIdentity(key: key, row: basisRow!)!;

            if (targetRows.ContainsKey(key: basisKey)) {
                reconstructed.Add(item: basisKey);
            }
        }

        foreach (var targetRow in target) {
            var targetKey = RowIdentity(key: key, row: targetRow!)!;

            if (!basisRows.ContainsKey(key: targetKey)) {
                reconstructed.Add(item: targetKey);
            }
        }

        var orderHolds = (reconstructed.Count == target.Count);

        for (var index = 0; (orderHolds && (index < target.Count)); index++) {
            orderHolds = DocumentValueEqualityComparer.Instance.Equals(
                x: reconstructed[index: index],
                y: RowIdentity(key: key, row: target[index: index]!)
            );
        }

        if (!orderHolds) {
            var wholesale = new JsonArray { new JsonObject { [propertyName: ReplaceMemberName] = true } };

            foreach (var row in target) {
                wholesale.Add(value: row?.DeepClone());
            }

            return wholesale;
        }

        var delta = new JsonArray();

        foreach (var targetRow in target) {
            var targetObject = ((JsonObject)targetRow!);

            if (!basisRows.TryGetValue(key: RowIdentity(key: key, row: targetObject)!, value: out var basisIndex)) {
                delta.Add(value: targetObject.DeepClone());

                continue;
            }

            var basisObject = ((JsonObject)basis[index: basisIndex]!);

            if (Puck.Abstractions.Documents.OrderedJson.Equals(
                left: basisObject,
                right: targetObject
            )) {
                continue;
            }

            delta.Add(DiffKeyedRow(key, basisObject, targetObject));
        }

        foreach (var basisRow in basis) {
            var basisObject = ((JsonObject)basisRow!);

            if (!targetRows.ContainsKey(key: RowIdentity(key: key, row: basisObject)!)) {
                delta.Add(DiffKeyedRow(key, basisObject, null));
            }
        }

        return delta;
    }

    private static JsonObject DiffKeyedRow(string key, JsonObject? basis, JsonObject? target) {
        if (target is null) {
            var tombstone = new JsonObject();
            CopyRowIdentity(basis!, tombstone, key);
            tombstone[DropMemberName] = true;
            return tombstone;
        }
        if (basis is null || TypeDiscriminatorsDiffer(basis, target)) { return (JsonObject)target.DeepClone(); }

        var delta = DiffObject(basis, target);
        CopyRowIdentity(target, delta, key);
        return delta;
    }

    internal static bool TryDiffReloadRow(string key, JsonObject? live, JsonObject? next, string path, out JsonObject delta) {
        delta = DiffKeyedRow(key, live, next);
        try {
            var list = live is null ? new JsonArray() : new JsonArray(live.DeepClone());
            var result = MergeList(list, new JsonArray(delta.DeepClone()), new MergePath(path), origins: null, consume: false);
            return next is null ? result.Count == 0 : result.Count == 1 && Puck.Abstractions.Documents.OrderedJson.Equals(result[0], next);
        } catch (JsonException) {
            return false;
        }
    }

    internal static string RowPath(string path, string key, JsonNode identity) => $"{path}[{key}={DescribeKey(identity)}]";

    private static readonly HashSet<string> RowKeyMembers = new(RowKeyPrecedence.SelectMany(key => key.Split(CompositeKeySeparator)), StringComparer.Ordinal);

    internal static bool IsRowKeyMember(string name) => RowKeyMembers.Contains(name);
    private static JsonObject DiffObject(JsonObject basis, JsonObject target) {
        // Member-wise merging keeps surviving basis keys and appends new ones. Replace just this object when that
        // sequence cannot express the target, including a pure key reorder inside an otherwise unchanged row.
        var mergedOrder = basis.Select(member => member.Key).Where(target.ContainsKey)
            .Concat(target.Select(member => member.Key).Where(name => !basis.ContainsKey(name)));
        if (!mergedOrder.SequenceEqual(target.Select(member => member.Key), StringComparer.Ordinal) || HoldsNewNull(basis: basis, target: target)) {
            var replacement = new JsonObject { [ReplaceMemberName] = true };
            foreach (var (name, value) in target) { replacement.Add(name, value?.DeepClone()); }
            return replacement;
        }
        var delta = new JsonObject();

        foreach (var (name, value) in target) {
            var basisHas = basis.TryGetPropertyValue(
                jsonNode: out var basisValue,
                propertyName: name
            );

            if (!basisHas) {
                delta[propertyName: name] = value?.DeepClone();

                continue;
            }

            if (Puck.Abstractions.Documents.OrderedJson.Equals(
                left: basisValue,
                right: value
            )) {
                continue;
            }

            if (
                (basisValue is JsonObject basisObject) &&
                (value is JsonObject targetObject) &&
                !TypeDiscriminatorsDiffer(
                basis: basisObject,
                overlay: targetObject
            )
            ) {
                delta[propertyName: name] = DiffObject(
                    basis: basisObject,
                    target: targetObject
                );

                continue;
            }

            if (
                (basisValue is JsonArray basisList) &&
                (value is JsonArray targetList)
            ) {
                delta[propertyName: name] = DiffList(
                    basis: basisList,
                    target: targetList
                );

                continue;
            }

            delta[propertyName: name] = value?.DeepClone();
        }

        foreach (var (name, _) in basis) {
            if (!target.ContainsKey(propertyName: name)) {
                delta[propertyName: name] = null;
            }
        }

        return delta;
    }
    // Whether the target holds a member as an explicit null where the basis holds a value or no such member. A null
    // in a delta removes the member on merge, so a member-wise delta cannot leave one standing: the object is replaced.
    private static bool HoldsNewNull(JsonObject basis, JsonObject target) {
        foreach (var (name, value) in target) {
            if ((value is null) && (!basis.TryGetPropertyValue(jsonNode: out var held, propertyName: name) || (held is not null))) {
                return true;
            }
        }

        return false;
    }
    // Whether a delta object replaces its target whole rather than merging into it member by member.
    internal static bool ReplacesObject(JsonObject delta) => IsTrue(node: delta[propertyName: ReplaceMemberName]);
    private static bool HasDuplicateKey(IList<JsonNode?> list, string key, out string duplicate) {
        _ = IndexRows(list, key, out duplicate);
        return duplicate.Length != 0;
    }
    private static int IndexOfRowKey(JsonArray list, string key, JsonNode? value) {
        for (var index = 0; (index < list.Count); index++) {
            if (
                (list[index: index] is JsonObject row) &&
                DocumentValueEqualityComparer.Instance.Equals(
                x: RowIdentity(key: key, row: row),
                y: value
            )
            ) {
                return index;
            }
        }

        return -1;
    }
    internal static bool IsReplaceMarker(JsonNode? node) {
        return (
            (node is JsonObject marker) &&
            (marker.Count == 1) &&
            IsTrue(node: marker[propertyName: ReplaceMemberName])
        );
    }
    // Backing-agnostic: an authored file's values are JsonElement-backed while Diff-built markers are CLR-bool-backed,
    // and GetValue<JsonElement> throws on the latter.
    private static bool IsTrue(JsonNode? node) {
        return (
            (node is JsonValue value) &&
            value.TryGetValue<bool>(value: out var parsed) &&
            parsed
        );
    }
    private static bool ListCarriesKey(IList<JsonNode?> list, string key) {
        if (list.Count == 0) {
            return false;
        }

        var members = key.Split(separator: CompositeKeySeparator);
        foreach (var row in list) {
            if (row is not JsonObject rowObject) {
                return false;
            }

            foreach (var member in members) {
                if (rowObject[propertyName: member] is not JsonValue keyValue) {
                    return false;
                }

                if (key == "value") {
                    if (!DocumentNumbers.TryInteger(node: keyValue, number: out _)) { return false; }
                } else if (
                    !keyValue.TryGetValue<string>(value: out _) &&
                    !keyValue.TryGetValue<double>(value: out _)
                ) {
                    return false;
                }
            }
        }

        return true;
    }
    // Ordinary merges carry segments and render the path only for a refusal or a list's compose markers.
    private sealed class MergePath(string root) {
        private readonly List<(string Name, JsonNode? Identity)> m_segments = [];

        public bool IsDocumentRoot => (m_segments.Count == 0) && (root == "$");

        public bool EndsWith(string suffix) {
            if (m_segments.Count == 0) { return root.EndsWith(value: suffix, comparisonType: StringComparison.Ordinal); }
            var (member, identity) = m_segments[^1];

            return (identity is null) && (member.EndsWith(value: suffix, comparisonType: StringComparison.Ordinal) || ((suffix[0] == '.') && member.AsSpan().SequenceEqual(other: suffix.AsSpan(start: 1))));
        }

        public void Push(string name, JsonNode? identity = null) => m_segments.Add((name, identity));
        public void Pop() => m_segments.RemoveAt(m_segments.Count - 1);

        public override string ToString() {
            var path = new System.Text.StringBuilder(root);

            foreach (var (name, identity) in m_segments) {
                if (identity is null) { path.Append('.').Append(name); }
                else { path.Append('[').Append(name).Append('=').Append(DescribeKey(value: identity)).Append(']'); }
            }
            return path.ToString();
        }
    }

    private static JsonArray MergeList(JsonArray basis, JsonArray overlay, MergePath path, WorldDocumentOrigins? origins, bool consume) {
        if (
            (overlay.Count > 0) &&
            IsReplaceMarker(node: overlay[index: 0])
        ) {
            var replaced = new JsonArray();

            for (var index = 1; (index < overlay.Count); index++) {
                RefuseRowMarkers(
                    node: overlay[index: index],
                    path: $"{path}[{index}]",
                    context: "a '$replace'-marked list replaces wholesale; its rows carry no further compose vocabulary"
                );
                replaced.Add(value: WorldDocumentOrigins.Clone(node: overlay[index: index], origins: origins));
            }

            return replaced;
        }

        if (!TryFindRowKey(
            ambiguity: out var ambiguity,
            basis: basis,
            key: out var key,
            overlay: overlay
        )) {
            if (ambiguity.Length > 0) {
                throw new JsonException(message: $"{path} {ambiguity}");
            }

            // A creation's shapes are refined row by row, and replacing them wholesale is a decision the author
            // states with `$replace`: rows that cannot be told apart would silently discard the basis creation's.
            if ((basis.Count > 0) && (overlay.Count > 0) && path.EndsWith(suffix: ".shapes")) {
                throw new JsonException(message: $"{path} cannot refine the basis creation's shapes: they share no identity key (an id or a name on every row of both lists). Name every shape, or lead the list with {{\"{ReplaceMemberName}\": true}} to replace it wholesale.");
            }

            for (var index = 0; (index < overlay.Count); index++) {
                RefuseRowMarkers(
                    node: overlay[index: index],
                    path: $"{path}[{index}]",
                    context: "the list's rows share no identity key (id/name/index on every row of both lists), so it replaces wholesale"
                );
            }

            return ((JsonArray)Take(consume: consume, node: overlay, origins: origins)!);
        }

        var positions = new List<(JsonNode? Row, JsonNode? Before)>();
        // A basis row still carrying a position came from a layer composed before its target's (an imported fragment
        // leading a row of the document importing it), so it is positioned here with the overlay's own, unless the
        // overlay drops it. The basis is this merge's to change.
        var basisPositions = new List<(JsonNode? Row, JsonNode? Before)>();

        foreach (var node in basis) {
            if ((node is not JsonObject row) || !row.TryGetPropertyValue(BeforeMemberName, out var before)) { continue; }
            if (before is null) {
                throw new JsonException($"{path}: '{BeforeMemberName}' needs a surviving target identity.");
            }
            basisPositions.Add((RowIdentity(row, key)?.DeepClone(), before.DeepClone()));
            row.Remove(BeforeMemberName);
        }
        // Only position markers need a private overlay: ordinary overlays are read, never changed.
        var positioned = overlay.Any(static node => node is JsonObject row && row.ContainsKey(BeforeMemberName))
            ? (JsonArray)WorldDocumentOrigins.Clone(node: overlay, origins: origins)!
            : overlay;
        foreach (var node in positioned) {
            var row = (JsonObject)node!;
            if (!row.TryGetPropertyValue(BeforeMemberName, out var before)) { continue; }
            if (before is null || row.ContainsKey(DropMemberName)) {
                throw new JsonException($"{path}: '{BeforeMemberName}' needs a surviving target identity and cannot accompany '{DropMemberName}'.");
            }
            positions.Add((RowIdentity(row, key)?.DeepClone(), before.DeepClone()));
            row.Remove(BeforeMemberName);
        }
        overlay = positioned;
        var merged = basis;
        var consumed = new bool[overlay.Count];
        var overlayRows = IndexRows(overlay, key, out _);
        List<JsonNode?>? survivors = null;

        for (var basisIndex = 0; basisIndex < merged.Count; basisIndex++) {
            var basisObject = ((JsonObject)merged[basisIndex]!);
            var basisKey = RowIdentity(key: key, row: basisObject);
            var overlayIndex = overlayRows.GetValueOrDefault(basisKey!, -1);

            if (overlayIndex < 0) {
                survivors?.Add(basisObject);
                continue;
            }

            consumed[overlayIndex] = true;

            var overlayRow = ((JsonObject)overlay[index: overlayIndex]!);

            if (overlayRow.ContainsKey(propertyName: DropMemberName)) {
                RequireTombstoneShape(
                    row: overlayRow,
                    key: key,
                    path: $"{path}[{key}={DescribeKey(value: basisKey)}]"
                );
                // Compact once after all drops; RemoveAt per tombstone would shift the remaining list repeatedly.
                if (survivors is null) {
                    survivors = new List<JsonNode?>(merged.Count);
                    for (var prior = 0; prior < basisIndex; prior++) { survivors.Add(merged[prior]); }
                }

                continue;
            }

            if (RefineRow(basisObject, overlayRow, key, basisKey!, path, origins, consume) is var refined && !ReferenceEquals(refined, basisObject)) {
                merged[basisIndex] = refined;
            }
            survivors?.Add(merged[basisIndex]);
        }

        if (survivors is not null) {
            merged.Clear();
            foreach (var row in survivors) { merged.Add(row); }
        }

        for (var index = 0; (index < overlay.Count); index++) {
            if (consumed[index]) {
                continue;
            }

            var appended = ((JsonObject)overlay[index: index]!);

            if (appended.ContainsKey(propertyName: DropMemberName)) {
                throw new JsonException(message: $"{path}[{index}] is a tombstone for {key} {DescribeKey(value: RowIdentity(key: key, row: appended))}, which names no basis row — a tombstone that drops nothing is stale authoring; remove it.");
            }

            RefuseRowMarkers(
                context: "an appended row is new content, not compose vocabulary",
                node: appended,
                path: $"{path}[{index}]"
            );
            merged.Add(value: WorldDocumentOrigins.Clone(node: appended, origins: origins));
        }

        if (basisPositions.Count > 0) {
            var surviving = IndexRows(merged, key, out _);

            positions.InsertRange(index: 0, collection: basisPositions.Where(position => ((position.Row is not null) && surviving.ContainsKey(position.Row))));
        }

        return (positions.Count == 0) ? merged : PositionRows(merged, positions, key, path.ToString(), origins);
    }
    // A keyed row refined by its same-key overlay row: replaced by a copy of the overlay when their discriminators differ,
    // otherwise merged member-wise in place.
    private static JsonNode? RefineRow(JsonObject basisObject, JsonObject overlayRow, string key, JsonNode basisKey, MergePath path, WorldDocumentOrigins? origins, bool consume) {
        if (path.EndsWith(suffix: "spaces")) {
            ValidateSpaceCompositionIdentity(basisRow: basisObject, overlayRow: overlayRow, path: path.ToString());
        }
        if (TypeDiscriminatorsDiffer(basis: basisObject, overlay: overlayRow)) {
            return WorldDocumentOrigins.Clone(node: overlayRow, origins: origins);
        }
        path.Push(name: key, identity: basisKey);
        MergeObject(consume: consume, origins: origins, target: basisObject, overlay: overlayRow, path: path);
        path.Pop();
        return basisObject;
    }
    /// <summary>Refines one row of a keyed list by its same-key delta row, as the keyed-list merge refines a basis row
    /// the overlay names.</summary>
    /// <param name="row">The row's tree, which is merged into in place unless the delta replaces it.</param>
    /// <param name="delta">The delta row; it is not changed.</param>
    /// <param name="key">The list's identity key (<see cref="TryFindRowKey"/>).</param>
    /// <param name="path">The list's path, the prefix of a refusal.</param>
    /// <returns>The refined row.</returns>
    /// <exception cref="JsonException">The delta does not merge into the row.</exception>
    internal static JsonObject RefineKeyedRow(JsonObject row, JsonObject delta, string key, string path) =>
        (JsonObject)RefineRow(row, delta, key, RowIdentity(row, key)!, new MergePath(path), origins: null, consume: false)!;
    /// <summary>Refuses a tombstone row whose shape is not exactly its identity and <c>$drop</c>.</summary>
    /// <param name="row">The tombstone row.</param>
    /// <param name="key">The list's identity key.</param>
    /// <param name="path">The list's path, the prefix of a refusal.</param>
    /// <exception cref="JsonException">The row is not a tombstone's shape.</exception>
    internal static void RequireTombstone(JsonObject row, string key, string path) => RequireTombstoneShape(row: row, key: key, path: path);
    /// <summary>Refuses a row appended to a keyed list that carries compose vocabulary.</summary>
    /// <param name="row">The appended row.</param>
    /// <param name="path">The list's path, the prefix of a refusal.</param>
    /// <exception cref="JsonException">The row carries <c>$drop</c>, <c>$before</c> or <c>$replace</c>.</exception>
    internal static void RefuseAppendedRow(JsonObject row, string path) =>
        RefuseRowMarkers(node: row, path: path, context: "an appended row is new content, not compose vocabulary");
    /// <summary>Merges one member's delta into its value as an object merge merges that member, below the document
    /// root.</summary>
    /// <param name="path">The owning object's path, which is not the document root.</param>
    /// <param name="name">The member's name.</param>
    /// <param name="basis">The member's value tree, which the merge takes; <see langword="null"/> for a null value.</param>
    /// <param name="delta">The member's delta; it is not changed.</param>
    /// <param name="present">Whether the member is present after the merge.</param>
    /// <returns>The merged value, or <see langword="null"/> when it is null or absent.</returns>
    /// <exception cref="JsonException">The delta does not merge into the value.</exception>
    internal static JsonNode? MergeMember(string path, string name, JsonNode? basis, JsonNode? delta, out bool present) {
        var target = new JsonObject { [name] = basis };
        MergeObject(target: target, overlay: new JsonObject { [name] = delta?.DeepClone() }, path: new MergePath(path), origins: null, consume: false);
        present = target.TryGetPropertyValue(propertyName: name, jsonNode: out var merged);
        return merged;
    }
    // Stable dependency ordering: unpositioned rows retain their order, and predecessors of a target retain
    // authored order. Resolve after all drops/appends, so forward references work and missing targets refuse.
    private static JsonArray PositionRows(JsonArray rows, List<(JsonNode? Row, JsonNode? Before)> positions,
        string key, string path, WorldDocumentOrigins? origins) {
        var predecessors = new List<int>[rows.Count];
        var positioned = new bool[rows.Count];
        var indexed = IndexRows(rows, key, out _);
        foreach (var (row, before) in positions) {
            var from = row is null ? -1 : indexed.GetValueOrDefault(row, -1);
            var to = before is null ? -1 : indexed.GetValueOrDefault(before, -1);
            if (from < 0 || to < 0) {
                throw new JsonException($"{path}: '{BeforeMemberName}' from {DescribeKey(row)} names missing target {DescribeKey(before)}.");
            }
            (predecessors[to] ??= []).Add(from);
            positioned[from] = true;
        }
        var state = new byte[rows.Count];
        var order = new List<JsonNode?>(rows.Count);
        void Visit(int index) {
            if (state[index] == 2) { return; }
            if (state[index] == 1) { throw new JsonException($"{path}: cyclic '{BeforeMemberName}' positions."); }
            state[index] = 1;
            foreach (var predecessor in predecessors[index] ?? []) { Visit(predecessor); }
            state[index] = 2;
            order.Add(rows[index]);
        }
        for (var index = 0; index < rows.Count; index++) { if (!positioned[index]) { Visit(index); } }
        for (var index = 0; index < rows.Count; index++) { Visit(index); }
        rows.Clear();
        foreach (var row in order) { rows.Add(row); }
        return rows;
    }
    private static void MergeObject(JsonObject target, JsonObject overlay, MergePath path, WorldDocumentOrigins? origins, bool consume) {
        if (IsTrue(overlay[ReplaceMemberName])) {
            target.Clear();
            foreach (var (name, value) in Members(consume: consume, overlay: overlay)) {
                if (name != ReplaceMemberName) { target.Add(name, Take(consume: consume, node: value, origins: origins)); }
            }
            return;
        }
        foreach (var (name, value) in Members(consume: consume, overlay: overlay)) {
            if (
                string.Equals(
                a: name,
                b: DropMemberName,
                comparisonType: StringComparison.Ordinal
            ) ||
                name == BeforeMemberName ||
                string.Equals(
                a: name,
                b: ReplaceMemberName,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                throw new JsonException(message: $"{path} carries '{name}' — '$drop' and '$before' belong to keyed rows; '$replace' must be true on an object or a list's leading marker.");
            }

            if (value is null) {
                target.Remove(propertyName: name);

                continue;
            }

            if (
                (target[propertyName: name] is JsonObject basisObject) &&
                (value is JsonObject overlayObject)
            ) {
                // A shades row is a program under its own content identity: a layer's row of the same key is the same
                // program, so rows are adopted whole and never merged member by member (WorldShadeTable). A delta
                // removes a row with a null and replaces the table whole with "$replace", as it does any object.
                if (path.IsDocumentRoot && (name == ShadesMemberName) && !IsTrue(node: overlayObject[ReplaceMemberName])) {
                    foreach (var (key, row) in overlayObject) {
                        if (row is null) {
                            _ = basisObject.Remove(propertyName: key);
                        } else {
                            basisObject[key] = WorldDocumentOrigins.Clone(node: row, origins: origins);
                        }
                    }

                    continue;
                }
                if (TypeDiscriminatorsDiffer(
                    basis: basisObject,
                    overlay: overlayObject
                )) {
                    target[propertyName: name] = Take(consume: consume, node: overlayObject, origins: origins);
                } else {
                    path.Push(name: name);
                    MergeObject(
                        consume: consume,
                        origins: origins,
                        overlay: overlayObject,
                        path: path,
                        target: basisObject
                    );
                    path.Pop();
                }

                continue;
            }

            if (
                (target[propertyName: name] is JsonArray basisList) &&
                (value is JsonArray overlayList)
            ) {
                path.Push(name: name);
                target[propertyName: name] = MergeList(
                    basis: basisList,
                    consume: consume,
                    origins: origins,
                    overlay: overlayList,
                    path: path
                );
                path.Pop();

                continue;
            }

            target[propertyName: name] = Take(consume: consume, node: value, origins: origins);
        }
    }
    private static JsonArray MergeSiblingArray(JsonArray existing, JsonArray overlay, JsonNode? restated, string overlayName, Dictionary<JsonNode, string> owners, string path, WorldDocumentOrigins? origins, bool consume) {
        // An empty list contributes no row to collide with: siblings each own the rows they author.
        if (overlay.Count == 0) {
            return existing;
        }

        if (existing.Count == 0) {
            var adopted = ((JsonArray)Take(consume: consume, node: overlay, origins: origins)!);

            owners[adopted] = overlayName;

            return adopted;
        }

        // Only sibling contributions share a selector's register. An ordinary overlay can change that register,
        // so it still supplies the whole mapping for the register it selects on.
        var selectorCases = path.EndsWith(value: "].cases", comparisonType: StringComparison.Ordinal) &&
            (path.StartsWith(value: "$.kits.assignment.select[name=", comparisonType: StringComparison.Ordinal) ||
             path.StartsWith(value: "$.looks.assignment.select[name=", comparisonType: StringComparison.Ordinal));
        if (!TryFindKey(
            ambiguity: out var ambiguity,
            basis: existing,
            key: out var key,
            overlay: overlay,
            candidates: (selectorCases ? SelectorCaseKey : RowKeyPrecedence)
        )) {
            if (ambiguity.Length > 0) {
                throw new JsonException(message: $"{path} {ambiguity}");
            }

            if (JsonNode.DeepEquals(
                node1: existing,
                node2: overlay
            )) {
                return existing;
            }

            if (restated is not JsonArray) {
                var earlier = OwnerOf(node: existing, owners: owners);

                throw new JsonException(message: $"{path}: '{earlier}' and '{overlayName}' both author this list, and it cannot merge by row identity — restate the whole list in the importing file to resolve the collision.");
            }

            return existing;
        }

        var merged = existing;
        var restatedArray = (restated as JsonArray);
        var existingRows = IndexRows(merged, key, out _);
        var restatedRows = restatedArray is null ? null : IndexRows(restatedArray, key, out _);

        foreach (var row in overlay) {
            var rowObject = ((JsonObject)row!);
            var rowKey = RowIdentity(key: key, row: rowObject);
            var existingIndex = existingRows.GetValueOrDefault(rowKey!, -1);

            if (existingIndex < 0) {
                var adoptedRow = WorldDocumentOrigins.Clone(node: rowObject, origins: origins)!;

                existingRows.Add(rowKey!, merged.Count);
                merged.Add(value: adoptedRow);
                owners[adoptedRow] = overlayName;

                continue;
            }

            var heldRow = (JsonObject)merged[index: existingIndex]!;
            ValidateSpaceCompositionIdentity(basisRow: heldRow, overlayRow: rowObject, path: path);

            if (JsonNode.DeepEquals(
                node1: heldRow,
                node2: rowObject
            )) {
                continue;
            }

            var rowPath = $"{path}[{key}={DescribeKey(value: rowKey)}]";
            if (selectorCases && (heldRow["row"] is { } first) && (rowObject["row"] is { } second) && !JsonNode.DeepEquals(first, second)) {
                throw new JsonException($"{rowPath}: '{OwnerOf(node: first, owners: owners)}' selects {DescribeKey(first)}, and '{overlayName}' selects {DescribeKey(second)}.");
            }

            // A row both imports author is an object with an identity: its members merge as any object's do, so
            // disjoint members combine and a member both author collides unless the importing file restates it.
            var restatedRow = (((restatedRows is not null) && restatedRows.TryGetValue(rowKey!, out var restatedIndex))
                ? restatedArray![restatedIndex]
                : null);

            MergeSiblingObject(
                consume: false,
                origins: origins,
                overlay: rowObject,
                overlayName: overlayName,
                owners: owners,
                path: rowPath,
                restated: restatedRow,
                target: heldRow
            );
        }

        return merged;
    }
    private static void MergeSiblingObject(JsonObject target, JsonObject overlay, JsonNode? restated, string overlayName, Dictionary<JsonNode, string> owners, string path, WorldDocumentOrigins? origins, bool consume) {
        foreach (var (name, value) in Members(consume: consume, overlay: overlay)) {
            var memberPath = $"{path}.{name}";
            var childRestated = ((restated as JsonObject)?[name]);

            if (!target.TryGetPropertyValue(
                jsonNode: out var existing,
                propertyName: name
            )) {
                var adoptedMember = Take(consume: consume, node: value, origins: origins);

                target[propertyName: name] = adoptedMember;
                if (adoptedMember is not null) { owners[adoptedMember] = overlayName; }

                continue;
            }

            // Two imports using one program hold one row under its content identity: the first is kept whole.
            if ((path == "$") && (name == ShadesMemberName) && (existing is JsonObject held) && (value is JsonObject rows)) {
                foreach (var (key, row) in rows) {
                    if (!held.ContainsKey(propertyName: key)) { held[key] = WorldDocumentOrigins.Clone(node: row, origins: origins); }
                }

                continue;
            }
            if (
                (existing is JsonObject existingObject) &&
                (value is JsonObject overlayObject) &&
                !TypeDiscriminatorsDiffer(
                basis: existingObject,
                overlay: overlayObject
            )
            ) {
                MergeSiblingObject(
                    consume: consume,
                    origins: origins,
                    overlay: overlayObject,
                    overlayName: overlayName,
                    owners: owners,
                    path: memberPath,
                    restated: childRestated,
                    target: existingObject
                );

                continue;
            }

            if (
                (existing is JsonArray existingArray) &&
                (value is JsonArray overlayArray)
            ) {
                target[propertyName: name] = MergeSiblingArray(
                    consume: consume,
                    existing: existingArray,
                    origins: origins,
                    overlay: overlayArray,
                    overlayName: overlayName,
                    owners: owners,
                    path: memberPath,
                    restated: childRestated
                );

                continue;
            }

            if (JsonNode.DeepEquals(
                node1: existing,
                node2: value
            )) {
                continue;
            }

            if (childRestated is null) {
                var earlier = OwnerOf(node: (existing ?? target), owners: owners);

                throw new JsonException(message: $"{memberPath}: '{earlier}' and '{overlayName}' both author this member — restate it in the importing file to resolve the collision.");
            }
        }
    }
    // An overlay node to place in a merge's target: the node itself, detached from the overlay object that holds it, when
    // the merge consumes its overlay (the composer owns every tree it merges and reads none again); a copy otherwise. A
    // list's row is always copied, since the list walks read an overlay's rows by index to its end.
    private static JsonNode? Take(JsonNode? node, WorldDocumentOrigins? origins, bool consume) {
        if (consume && (node?.Parent is JsonObject holder)) {
            _ = holder.Remove(propertyName: node.GetPropertyName());

            return node;
        }

        return WorldDocumentOrigins.Clone(node: node, origins: origins);
    }
    // An overlay object's members as a merge walks them: a copy of the list when the merge consumes the overlay, since
    // taking a member detaches it from the object the walk enumerates.
    private static IEnumerable<KeyValuePair<string, JsonNode?>> Members(JsonObject overlay, bool consume) => (consume ? overlay.ToArray() : overlay);
    // The import that authored a node of a sibling merge's target: the nearest node at or above it that an import's
    // subtree was adopted at. Ownership is recorded once per adopted subtree and read only when a collision is refused,
    // so the walk up a refused node's parents is paid only by a refusal.
    private static string OwnerOf(JsonNode? node, Dictionary<JsonNode, string> owners) {
        for (var current = node; (current is not null); current = current.Parent) {
            if (owners.TryGetValue(key: current, value: out var owner)) {
                return owner;
            }
        }

        return "an earlier import";
    }
    private static void RefuseRowMarkers(JsonNode? node, string path, string context) {
        if (node is not JsonObject row) {
            return;
        }

        if (row.ContainsKey(propertyName: DropMemberName)) {
            throw new JsonException(message: $"{path} carries '{DropMemberName}', but {context}.");
        }

        if (row.ContainsKey(propertyName: BeforeMemberName)) {
            throw new JsonException(message: $"{path} carries '{BeforeMemberName}', but {context}.");
        }
        if (row.ContainsKey(propertyName: ReplaceMemberName)) {
            throw new JsonException(message: $"{path} carries '{ReplaceMemberName}', but {context}.");
        }
    }
    private static void RequireTombstoneShape(JsonObject row, string key, string path) {
        if (!IsTrue(node: row[propertyName: DropMemberName])) {
            throw new JsonException(message: $"{path} carries '{DropMemberName}' with a value other than true — a tombstone is exactly {{\"{key}\": …, \"{DropMemberName}\": true}}.");
        }

        var identity = key.Split(separator: CompositeKeySeparator);

        foreach (var (name, _) in row) {
            if (
                !identity.Contains(value: name, comparer: StringComparer.Ordinal) &&
                !string.Equals(
                a: name,
                b: DropMemberName,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                throw new JsonException(message: $"{path} is a tombstone carrying member '{name}' — a tombstone carries only its identity key and '{DropMemberName}'; content on a dropped row is content lost silently.");
            }
        }
    }

    /// <summary>Finds the unique row identity shared by two lists under the document composition rules.</summary>
    /// <param name="basis">The original list.</param>
    /// <param name="overlay">The changed list.</param>
    /// <param name="key">The shared identity member, or empty.</param>
    /// <param name="ambiguity">The duplicate identity refusal, or empty when the lists simply have no shared key.</param>
    /// <returns>Whether both lists can be matched by one unique identity.</returns>
    public static bool TryFindRowKey(IList<JsonNode?> basis, IList<JsonNode?> overlay, out string key, out string ambiguity) =>
        TryFindKey(basis: basis, overlay: overlay, key: out key, ambiguity: out ambiguity, candidates: RowKeyPrecedence);

    private static bool TryFindKey(IList<JsonNode?> basis, IList<JsonNode?> overlay, out string key, out string ambiguity, string[] candidates) {
        key = string.Empty;
        ambiguity = string.Empty;

        if (HoldsEffect(list: basis) || HoldsEffect(list: overlay)) {
            return false;
        }

        foreach (var candidate in candidates) {
            if (
                !ListCarriesKey(
                key: candidate,
                list: basis
            ) ||
                !ListCarriesKey(
                key: candidate,
                list: overlay
            )
            ) {
                continue;
            }

            if (HasDuplicateKey(
                duplicate: out var basisDuplicate,
                key: candidate,
                list: basis
            )) {
                ambiguity = $"cannot merge by '{candidate}': the basis list carries it more than once ({basisDuplicate}).";

                return false;
            }

            if (HasDuplicateKey(
                duplicate: out var overlayDuplicate,
                key: candidate,
                list: overlay
            )) {
                ambiguity = $"cannot merge by '{candidate}': the derived list carries it more than once ({overlayDuplicate}).";

                return false;
            }

            key = candidate;

            return true;
        }

        return false;
    }

    // The effect arms the model declares, read when a list first holds a discriminated row.
    private static readonly Lazy<System.Collections.Frozen.FrozenSet<string>> EffectDiscriminators = new(valueFactory: static () =>
        System.Collections.Frozen.FrozenSet.ToFrozenSet(
            comparer: StringComparer.Ordinal,
            source: (WorldModelShape.Of(type: typeof(Puck.State.ActionEffect))?.Arms ?? []).Select(selector: static arm => arm.Discriminator).OfType<string>()
        ));
    // Whether a list holds an effect row, which makes it an ordered program rather than a keyed set.
    private static bool HoldsEffect(IList<JsonNode?> list) {
        foreach (var row in list) {
            if ((row is JsonObject rowObject) && (TryGetString(obj: rowObject, propertyName: "$type") is { } discriminator) &&
                EffectDiscriminators.Value.Contains(item: discriminator)) {
                return true;
            }
        }

        return false;
    }
    private static bool TypeDiscriminatorsDiffer(JsonObject basis, JsonObject overlay) {
        return (
            (basis[propertyName: "$type"] is { } basisType) &&
            (overlay[propertyName: "$type"] is { } overlayType) &&
            !JsonNode.DeepEquals(
            node1: basisType,
            node2: overlayType
        )
        );
    }
    private static string? TryGetString(JsonObject obj, string propertyName) {
        if (obj.TryGetPropertyValue(jsonNode: out var node, propertyName: propertyName) && (node is JsonValue val) && val.TryGetValue<string>(value: out var str)) {
            return str;
        }

        return null;
    }
    private static int? TryGetInt(JsonObject obj, string propertyName) {
        if (obj.TryGetPropertyValue(jsonNode: out var node, propertyName: propertyName) && (node is JsonValue val) && val.TryGetValue<int>(value: out var num)) {
            return num;
        }

        return null;
    }
    private static void ValidateSpaceCompositionIdentity(JsonObject basisRow, JsonObject overlayRow, string path) {
        if (!path.EndsWith(comparisonType: StringComparison.Ordinal, value: ".spaces") && !path.EndsWith(comparisonType: StringComparison.Ordinal, value: "spaces")) {
            return;
        }

        var basisModel = TryGetString(obj: basisRow, propertyName: "model");
        var overlayModel = TryGetString(obj: overlayRow, propertyName: "model");
        var basisRevision = TryGetString(obj: basisRow, propertyName: "revision");
        var overlayRevision = TryGetString(obj: overlayRow, propertyName: "revision");
        var basisDimensions = TryGetInt(obj: basisRow, propertyName: "dimensions");
        var overlayDimensions = TryGetInt(obj: overlayRow, propertyName: "dimensions");

        if (
            ((basisModel is not null) && (overlayModel is not null) && !string.Equals(a: basisModel, b: overlayModel, comparisonType: StringComparison.Ordinal)) ||
            ((basisRevision is not null) && (overlayRevision is not null) && !string.Equals(a: basisRevision, b: overlayRevision, comparisonType: StringComparison.Ordinal)) ||
            ((basisDimensions is not null) && (overlayDimensions is not null) && (basisDimensions != overlayDimensions))
        ) {
            var spaceName = (basisRow[propertyName: "name"]?.ToJsonString() ?? "unknown");

            throw new JsonException(message: $"{path}: space {spaceName} redeclaration mismatch — model, revision, and dimensions must match.");
        }
    }

    /// <summary>Computes the minimal delta tree whose <see cref="TryMerge"/> over <paramref name="basis"/> reproduces
    /// <paramref name="target"/> — member-wise for objects, by identity key (tombstones and appends) for keyed lists,
    /// an explicit <c>null</c> for a removed member, and a <c>$replace</c>-marked wholesale list where a keyed
    /// reconstruction cannot express the target's row order. An object whose member order cannot be merged carries
    /// <c>$replace</c> itself. Pure and refusal-free: an inexpressible shape degrades
    /// to a wholesale form, never an error. The caller owns the round-trip proof (see the type remarks).</summary>
    /// <param name="basis">The basis document's tree.</param>
    /// <param name="target">The tree the delta must reproduce over <paramref name="basis"/>.</param>
    /// <returns>The delta tree — empty when <paramref name="target"/> already equals <paramref name="basis"/>.</returns>
    public static JsonObject Diff(JsonObject basis, JsonObject target) {
        ArgumentNullException.ThrowIfNull(argument: basis);
        ArgumentNullException.ThrowIfNull(argument: target);

        return DiffObject(
            basis: basis,
            target: target
        );
    }
    /// <summary>Computes the delta from one value to another under <see cref="Diff"/>'s rules for a value of any
    /// kind: an object's member-wise delta, a list's keyed delta, or the target itself for anything else.</summary>
    /// <param name="basis">The value the delta is taken from.</param>
    /// <param name="target">The value the delta reproduces.</param>
    /// <returns>The delta, or a copy of <paramref name="target"/> when the two are not both objects or both lists.</returns>
    public static JsonNode? DiffValue(JsonNode? basis, JsonNode? target) => (((basis is JsonObject basisObject) && (target is JsonObject targetObject) && !TypeDiscriminatorsDiffer(basis: basisObject, overlay: targetObject))
        ? DiffObject(basis: basisObject, target: targetObject)
        : (((basis is JsonArray basisList) && (target is JsonArray targetList))
            ? DiffList(basis: basisList, target: targetList)
            : target?.DeepClone()));

    /// <summary>Merges the change from <paramref name="previous"/> to <paramref name="next"/> into
    /// <paramref name="live"/>, a value that has moved from <paramref name="previous"/> on its own: a three-way merge
    /// where the next value wins wherever both sides changed the same thing.</summary>
    /// <remarks>Where only one side changed a value, its change is kept. Objects merge member by member; a keyed list
    /// (the identity vocabulary <see cref="TryFindRowKey"/> finds across all three lists) merges row by row, keeping the
    /// live list's order and appending rows only the next list adds. A row both sides changed, a row one side removed
    /// that the other changed, and any other value both sides changed differently are conflicts: the next value is
    /// taken and the conflict's path is added to <paramref name="conflicts"/>, a keyed row named by its identity.
    /// Equality is <see cref="Puck.Abstractions.Documents.OrderedJson.Equals"/>. No input is mutated.</remarks>
    /// <param name="previous">The value both sides moved from.</param>
    /// <param name="live">The value one side moved to.</param>
    /// <param name="next">The value the other side moved to, which wins a conflict.</param>
    /// <param name="path">The value's path, the prefix of each conflict named.</param>
    /// <param name="conflicts">Receives the path of every conflict, in document order.</param>
    /// <returns>The merged value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="conflicts"/> is
    /// <see langword="null"/>.</exception>
    public static JsonNode? MergeThree(JsonNode? previous, JsonNode? live, JsonNode? next, string path, ICollection<string> conflicts) =>
        MergeThree(previous, live, next, path, conflicts, countReloadRows: false);

    internal static JsonNode? MergeThree(JsonNode? previous, JsonNode? live, JsonNode? next, string path, ICollection<string> conflicts, bool countReloadRows) {
        ArgumentNullException.ThrowIfNull(argument: path);
        ArgumentNullException.ThrowIfNull(argument: conflicts);

        return MergeThree(previous: new Side(Node: previous, Present: true), live: new Side(Node: live, Present: true), next: new Side(Node: next, Present: true), path: path, conflicts: conflicts, row: false, countReloadRows: countReloadRows).Node;
    }

    // A member's value on one side of a three-way merge, or its absence.
    private readonly record struct Side(JsonNode? Node, bool Present) {
        public static Side Absent => new(Node: null, Present: false);
        public static Side Of(JsonObject owner, string name) => (owner.TryGetPropertyValue(propertyName: name, jsonNode: out var node) ? new Side(Node: node, Present: true) : Absent);
        public bool Same(Side other) => ((Present == other.Present) && (!Present || Puck.Abstractions.Documents.OrderedJson.Equals(left: Node, right: other.Node)));
        public Side Copy() => (Present ? new Side(Node: Node?.DeepClone(), Present: true) : Absent);
    }

    // A row is merged whole: both sides changing it is one conflict, whatever members each changed.
    private static Side MergeThree(Side previous, Side live, Side next, string path, ICollection<string> conflicts, bool row, bool countReloadRows) {
        if (row) {
            if (countReloadRows) { WorldBootWork.Count(WorldBootWork.ReloadRowsMerged); }
            if (!SourceWinsRow(previous.Node, live.Node, next.Node, out var conflict)) { return live.Copy(); }
            if (conflict) { conflicts.Add(path); }
            return next.Copy();
        }
        if (previous.Same(other: next)) { return live.Copy(); }
        if (previous.Same(other: live) || live.Same(other: next)) { return next.Copy(); }

        if ((previous.Node is JsonObject previousObject) && (live.Node is JsonObject liveObject) && (next.Node is JsonObject nextObject) &&
            !TypeDiscriminatorsDiffer(basis: previousObject, overlay: liveObject) && !TypeDiscriminatorsDiffer(basis: previousObject, overlay: nextObject) &&
            !IsTrue(node: liveObject[ReplaceMemberName]) && !IsTrue(node: nextObject[ReplaceMemberName])) {
            var merged = new JsonObject();
            var names = liveObject.Select(selector: static member => member.Key).Concat(second: nextObject.Select(selector: static member => member.Key).Where(predicate: name => !liveObject.ContainsKey(propertyName: name)));

            foreach (var name in names.ToArray()) {
                var member = MergeThree(
                    conflicts: conflicts,
                    live: Side.Of(name: name, owner: liveObject),
                    next: Side.Of(name: name, owner: nextObject),
                    path: $"{path}.{name}",
                    previous: Side.Of(name: name, owner: previousObject),
                    row: false,
                    countReloadRows: countReloadRows
                );

                if (member.Present) { merged[name] = member.Node; }
            }
            return new Side(Node: merged, Present: true);
        }

        if ((previous.Node is JsonArray previousRows) && (live.Node is JsonArray liveRows) && (next.Node is JsonArray nextRows) &&
            TryFindRowKey(ambiguity: out _, basis: previousRows, key: out var key, overlay: liveRows) &&
            TryFindRowKey(ambiguity: out _, basis: liveRows, key: out var nextKey, overlay: nextRows) && string.Equals(a: key, b: nextKey, comparisonType: StringComparison.Ordinal) &&
            ((liveRows.Count == 0) || !IsReplaceMarker(node: liveRows[0])) && ((nextRows.Count == 0) || !IsReplaceMarker(node: nextRows[0]))) {
            var previousIndex = IndexRows(list: previousRows, key: key, duplicate: out _);
            var nextIndex = IndexRows(list: nextRows, key: key, duplicate: out _);
            var liveIndex = IndexRows(list: liveRows, key: key, duplicate: out _);
            var merged = new JsonArray();

            Side RowOf(JsonArray rows, Dictionary<JsonNode, int> index, JsonNode identity) => (index.TryGetValue(key: identity, value: out var at) ? new Side(Node: rows[at], Present: true) : Side.Absent);
            void Add(Side side) { if (side.Present) { merged.Add(value: side.Node); } }

            foreach (var liveRow in liveRows) {
                var identity = RowIdentity(key: key, row: liveRow)!;

                Add(side: MergeThree(
                    conflicts: conflicts,
                    live: new Side(Node: liveRow, Present: true),
                    next: RowOf(index: nextIndex, identity: identity, rows: nextRows),
                    path: RowPath(path, key, identity),
                    previous: RowOf(index: previousIndex, identity: identity, rows: previousRows),
                    row: true,
                    countReloadRows: countReloadRows
                ));
            }
            foreach (var nextRow in nextRows) {
                var identity = RowIdentity(key: key, row: nextRow)!;

                if (!liveIndex.ContainsKey(key: identity)) {
                    Add(side: MergeThree(
                        conflicts: conflicts,
                        live: Side.Absent,
                        next: new Side(Node: nextRow, Present: true),
                        path: RowPath(path, key, identity),
                        previous: RowOf(index: previousIndex, identity: identity, rows: previousRows),
                        row: true,
                        countReloadRows: countReloadRows
                    ));
                }
            }
            return new Side(Node: merged, Present: true);
        }

        conflicts.Add(item: path);
        return next.Copy();
    }

    internal static bool SourceWinsRow(JsonNode? previous, JsonNode? live, JsonNode? next, out bool conflict) {
        conflict = false;
        if (Puck.Abstractions.Documents.OrderedJson.Equals(previous, next) || Puck.Abstractions.Documents.OrderedJson.Equals(live, next)) { return false; }
        conflict = !Puck.Abstractions.Documents.OrderedJson.Equals(previous, live);
        return true;
    }

    /// <summary>Returns the pointer a node of a composed tree stands at in one of the layers composed into it, so a
    /// finding against the composed document can be read against the layer that authored the node. Each list index
    /// is traced by the merge's own rules: through the row identity key a keyed list merges by, past a leading
    /// <c>$replace</c> marker, or unchanged in a list the layer replaced wholesale.</summary>
    /// <param name="composed">The composed tree the pointer indexes.</param>
    /// <param name="layer">One layer composed into <paramref name="composed"/>: typically the document's own body,
    /// which composes last.</param>
    /// <param name="pointer">The JSON pointer into <paramref name="composed"/>.</param>
    /// <returns>The pointer into <paramref name="layer"/> naming the same node, or naming the deepest node on the way
    /// to it the layer writes when the layer leaves a member below it unwritten; <see langword="null"/> when the way
    /// passes through a list row the layer does not author, one only a basis or an import contributes.</returns>
    public static string? TraceToLayer(JsonNode? composed, JsonNode? layer, string pointer) {
        ArgumentNullException.ThrowIfNull(argument: pointer);

        if (pointer.Length == 0) {
            return pointer;
        }

        if (!Puck.Assets.Documents.DocumentJsonPointer.TrySegments(pointer: pointer, segments: out var segments)) {
            return null;
        }

        var traced = string.Empty;

        foreach (var segment in segments) {
            switch (composed) {
                case JsonObject when (layer is JsonObject): {
                        if (!Puck.Assets.Documents.DocumentJsonPointer.TryChild(child: out var composedChild, node: composed, segment: segment) ||
                            !Puck.Assets.Documents.DocumentJsonPointer.TryChild(child: out var layerChild, node: layer, segment: segment)) {
                            return traced;
                        }

                        composed = composedChild;
                        layer = layerChild;
                        traced = Puck.Assets.Documents.DocumentJsonPointer.Child(name: segment, pointer: traced);

                        break;
                    }
                case JsonArray composedList when ((layer is JsonArray layerList) && Puck.Assets.Documents.DocumentJsonPointer.TryIndex(count: composedList.Count, index: out var index, segment: segment)): {
                        var at = TraceIndex(
                            composed: composedList,
                            index: index,
                            layer: layerList
                        );

                        if (at < 0) {
                            return null;
                        }

                        composed = composedList[index: index];
                        layer = layerList[index: at];
                        traced = Puck.Assets.Documents.DocumentJsonPointer.Child(index: at, pointer: traced);

                        break;
                    }
                default:
                    return traced;
            }
        }

        return traced;
    }

    // The layer's index of the composed list's row at an index, or -1 when the layer authors no such row.
    private static int TraceIndex(JsonArray composed, int index, JsonArray layer) {
        if ((layer.Count > 0) && IsReplaceMarker(node: layer[index: 0])) {
            return (((index + 1) < layer.Count) ? (index + 1) : -1);
        }
        if (TryFindRowKey(ambiguity: out _, basis: composed, key: out var key, overlay: layer)) {
            return IndexOfRowKey(
                key: key,
                list: layer,
                value: RowIdentity(key: key, row: composed[index: index]!)
            );
        }

        // A list that does not key composes wholesale from the last layer that writes it.
        return (((layer.Count == composed.Count) && (index < layer.Count)) ? index : -1);
    }

    /// <summary>Merges <paramref name="overlay"/> (the derived document's tree, its <c>basis</c> member already
    /// removed) over <paramref name="basis"/> under the rules in the type remarks, returning the composed tree.
    /// Neither input is mutated.</summary>
    /// <param name="basis">The basis document's tree.</param>
    /// <param name="overlay">The derived document's tree.</param>
    /// <param name="origins">Optional authored scalar origins carried through retained values.</param>
    /// <param name="composed">The composed tree on success; <see langword="null"/> on refusal.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the merge composed.</returns>
    public static bool TryMerge(JsonObject basis, JsonObject overlay, out JsonObject? composed, out string reason, WorldDocumentOrigins? origins = null) {
        ArgumentNullException.ThrowIfNull(argument: basis);
        ArgumentNullException.ThrowIfNull(argument: overlay);

        var target = ((JsonObject)WorldDocumentOrigins.Clone(node: basis, origins: origins)!);
        if (TryMergeInto(target: target, overlay: overlay, reason: out reason, origins: origins)) {
            composed = target;
            return true;
        }
        composed = null;
        return false;
    }

    // The file composer exclusively owns each parsed/cache-served tree. Mutate that tree across layers instead
    // of cloning inherited content at every merge. Public TryMerge enters through a private copy; callers needing
    // both the pre-body stack and final tree take that one snapshot at their fork. A refused target is discarded.
    // With `consume`, the overlay is the caller's to give up: its subtrees move into the target rather than being copied,
    // and the overlay is left partly emptied.
    internal static bool TryMergeInto(JsonObject target, JsonObject overlay, out string reason, WorldDocumentOrigins? origins = null, bool consume = false) {
        try {
            MergeObject(
                consume: consume,
                origins: origins,
                overlay: overlay,
                path: new MergePath("$"),
                target: target
            );

            reason = string.Empty;

            return true;
        } catch (JsonException exception) {
            reason = exception.Message;

            return false;
        }
    }
    // Both the cold composer and its incremental member merge enter here. A tier has the ordinary sibling
    // rules, and the two tiers refine the basis in order using the ordinary overlay rules.
    internal static bool TryMergeImportLayers(JsonObject target, IReadOnlyList<(string Name, JsonObject Tree, bool Defaults)> imports, JsonObject restated, out string reason, WorldDocumentOrigins? origins = null) {
        var defaults = new List<(string Name, JsonObject Tree)>();
        var ordinary = new List<(string Name, JsonObject Tree)>();

        foreach (var (name, tree, lower) in imports) {
            (lower ? defaults : ordinary).Add((name, tree));
        }

        reason = string.Empty;
        return Merge(defaults, out reason) && Merge(ordinary, out reason);

        bool Merge(List<(string Name, JsonObject Tree)> tier, out string refusal) {
            refusal = string.Empty;
            return (tier.Count == 0) ||
                (TryMergeImports(imports: tier, restated: restated, composed: out var layer, reason: out refusal, origins: origins, consume: true) &&
                    TryMergeInto(target: target, overlay: layer!, reason: out refusal, origins: origins, consume: true));
        }
    }

    /// <summary>Folds <paramref name="imports"/> — each already the FULL recursively composed tree of one imported
    /// fragment, in authored list order — into one layer, refusing a genuine authorship collision between two
    /// imports unless <paramref name="restated"/> (the importing file's own body, basis/imports members already
    /// stripped) also declares the same path, row, or list: the explicit resolution the type remarks describe.
    /// Two imports agreeing on a value at the same path (most commonly because they share a common ancestor
    /// somewhere in their own basis/import graphs) never collide — only a genuine disagreement, which can only arise
    /// from each side's own authored content actually diverging, does. An object member merges member-wise
    /// (recursing when both sides carry an object, so disjoint nested members from two imports combine rather than
    /// colliding on their shared parent); a row list keyed by the settled identity vocabulary unions by row (a key
    /// only one side carries appends; the same key on both sides merges member-wise as an object does, each member
    /// checked against <paramref name="restated"/>'s own row, so a row the importing file restates keeps every member
    /// either import authored); any other shared list or scalar collides wholesale.</summary>
    /// <param name="imports">Each import's display name (for the refusal message) paired with its fully composed
    /// tree, in authored order.</param>
    /// <param name="restated">The importing file's own body — the sole exemption from a sibling collision.</param>
    /// <param name="origins">Optional authored scalar origins carried through retained values.</param>
    /// <param name="composed">The folded layer on success; <see langword="null"/> on refusal.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="consume">Whether the import trees are the caller's to give up: their subtrees move into the folded
    /// layer rather than being copied, and the trees are left partly emptied.</param>
    /// <returns><see langword="true"/> when every import folded without an unresolved collision.</returns>
    public static bool TryMergeImports(IReadOnlyList<(string Name, JsonObject Tree)> imports, JsonObject restated, out JsonObject? composed, out string reason, WorldDocumentOrigins? origins = null, bool consume = false) {
        ArgumentNullException.ThrowIfNull(argument: imports);
        ArgumentNullException.ThrowIfNull(argument: restated);

        var target = new JsonObject();
        var owners = new Dictionary<JsonNode, string>(comparer: ReferenceEqualityComparer.Instance);

        try {
            foreach (var (name, tree) in imports) {
                MergeSiblingObject(
                    consume: consume,
                    origins: origins,
                    overlay: tree,
                    overlayName: name,
                    owners: owners,
                    path: "$",
                    restated: restated,
                    target: target
                );
            }

            composed = target;
            reason = string.Empty;

            return true;
        } catch (JsonException exception) {
            composed = null;
            reason = exception.Message;

            return false;
        }
    }
}
