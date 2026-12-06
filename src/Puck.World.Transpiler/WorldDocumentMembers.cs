using System.Numerics;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.Transpiler.Diagnostics;
using Puck.World.Authoring;
using Puck.World.Transpiler.Lowering;
using Puck.World.Transpiler.Vocabulary;

namespace Puck.World.Transpiler;

// This is a compile contract, independent of optional semantic engine validation. Walk the emitted shape so
// members supplied by a template, a collection builtin or a bound object take the same refusal and the same
// canonical form as literal ones.
internal static class WorldDocumentMembers {
    // Each position type's element type when it is a list (IReadOnlyList<T>), else null: read once a type, where asking
    // the type allocated its arguments at every node the walk visits.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Type?> ListElements = new();
    // The positions whose numbers the model reads as single-precision floats, one by one or as a vector's components.
    private static readonly HashSet<Type> FloatPositions = [
        typeof(float), typeof(DocumentVector2), typeof(DocumentVector3), typeof(DocumentQuaternion), typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Quaternion),
    ];

    // Writes the canonical form of every value whose position the model types (a float's one spelling, a rotation's
    // one sign, a convex profile's one start vertex, a shape member whose zero is the member omitted), and, given
    // diagnostics, refuses a member no document member consumes. `programs` are the compilation's lowered shade
    // programs (WorldShadeLowering.ProgramsOf), canonical as held and kept out of the document until here: the table
    // takes a clone of each one the document keeps, and the walk never reads one.
    internal static void Canonicalize(JsonObject? document, SourceMap sourceMap, DiagnosticBag? diagnostics, string? basePath, IReadOnlyDictionary<string, WorldShadeLowering.ProgramJson> programs) {
        if ((document is null) || ((document["schema"]?.ToString() is { } schema) && (schema != Puck.World.WorldDefinition.SchemaVersion))) { return; }
        // A document that names imports is a delta over documents not yet composed: a shape row of it that omits a
        // member refines the row of that name, so such a row keeps exactly what the author wrote. Only a document that
        // composes nothing is whole, and takes the one canonical form.
        var whole = (document["imports"] is null);
        // The keys the document's shade program uses name, and the programs uses that held one inline were hoisted to.
        var named = new SortedSet<string>(comparer: StringComparer.Ordinal);
        var hoisted = new Dictionary<string, JsonNode>(comparer: StringComparer.Ordinal);
        var segments = new List<(string? Name, int Index)>();

        _ = Visit(node: document, refuse: true, type: typeof(WorldDefinition));
        Tabulate();
        // A lane name stays as written: the load numbers it once the document has composed (WorldRenderLaneNames).
        if (diagnostics is not null) {
            WorldRenderLaneNames.Resolve(document: document, refuse: (kind, message, pointer) => diagnostics.Report(diagnostic: sourceMap.Place(
                diagnostic: Diagnostic.Error(code: ((kind == WorldRenderLaneRefusal.Unknown) ? PuckDiagnosticCodes.UnknownRenderLane : PuckDiagnosticCodes.RenderLaneDeclaration), message: message, span: SourceSpan.None),
                jsonPointer: pointer)), rewrite: false, whole: whole);
        }

        static string? AssetFamily(Type type) =>
            ((type == typeof(WorldMusicRow)) ? Puck.Assets.Documents.AssetRowFamilies.Music
                : (type == typeof(WorldPatch)) ? Puck.Assets.Documents.AssetRowFamilies.Patch
                : (type == typeof(Puck.State.TableRow)) ? Puck.Assets.Documents.AssetRowFamilies.Table
                : (type == typeof(WorldTune)) ? Puck.Assets.Documents.AssetRowFamilies.Tune
                : null);

        void ResolveAutoPin(string family, JsonObject obj) {
            var name = (obj["name"]?.ToString() ?? string.Empty);
            var source = (obj["source"]?.ToString() ?? string.Empty);

            if (WorldAssetRowLoader.TryCanonicalHash(family: family, documentDirectory: basePath, name: name, source: source, pin: out var digest, error: out var error)) {
                obj["hash"] = digest;
            } else {
                diagnostics?.Report(diagnostic: sourceMap.Place(
                    diagnostic: Diagnostic.Error(code: PuckDiagnosticCodes.SemanticValidation, message: $"Cannot compute the {family} content pin of '{name}': {error}", span: SourceSpan.None),
                    jsonPointer: DocumentJsonPointer.Child(name: "hash", pointer: Pointer())));
            }
        }

        // Where the walk stands, spelled as the author reads it: the members from the document root, an index in
        // brackets ("render.lighting.lights[2]").
        string Location() {
            var text = new System.Text.StringBuilder();

            foreach (var (name, index) in segments) {
                if (name is null) {
                    text.Append(value: '[').Append(value: index).Append(value: ']');
                } else {
                    text.Append(value: ((text.Length == 0) ? string.Empty : ".")).Append(value: name);
                }
            }

            return ((text.Length == 0) ? "the document root" : $"'{text}'");
        }
        string Pointer() {
            var pointer = string.Empty;
            foreach (var (name, index) in segments) {
                pointer = name is null ? DocumentJsonPointer.Child(index: index, pointer: pointer) : DocumentJsonPointer.Child(name: name, pointer: pointer);
            }
            return pointer;
        }

        // A program is held once, in the root's `shades` table under its identity, and every use names it by key: a whole
        // document keeps exactly the rows its uses name, and one naming a row no layer could supply is refused; a delta
        // keeps every row, since a basis or a fragment it composes over may use them. A row is a program an inline use
        // held, then the table the document carried as written, then a program the compilation lowered.
        void Tabulate() {
            var carried = (document["shades"] as JsonObject);

            if ((named.Count == 0) && (whole || ((carried is null) && (programs.Count == 0)))) {
                _ = document.Remove(propertyName: "shades");
                return;
            }
            var table = new JsonObject();

            foreach (var key in named) {
                if (hoisted.TryGetValue(key: key, value: out var program) || ((carried is not null) && carried.TryGetPropertyValue(propertyName: key, jsonNode: out program) && (program is not null))) {
                    _ = carried?.Remove(propertyName: key);
                    table[key] = program;
                } else if (programs.TryGetValue(key: key, value: out var lowered)) {
                    table[key] = lowered.Place();
                } else if (whole && (diagnostics is not null)) {
                    diagnostics.Report(diagnostic: sourceMap.Place(diagnostic: Diagnostic.Error(code: PuckDiagnosticCodes.SemanticValidation,
                        message: $"A shade program use names '{key}', which the document's shades table does not hold.", span: SourceSpan.None), jsonPointer: "/shades"));
                }
            }
            if (!whole) {
                // The rows no use names, in ordinal order of their keys.
                var rest = new SortedSet<string>(comparer: StringComparer.Ordinal);

                foreach (var (key, _) in (carried ?? [])) { _ = rest.Add(item: key); }
                foreach (var (key, _) in programs) {
                    if (!table.ContainsKey(propertyName: key)) { _ = rest.Add(item: key); }
                }
                foreach (var key in rest) {
                    if ((carried is not null) && carried.TryGetPropertyValue(propertyName: key, jsonNode: out var written)) {
                        _ = carried.Remove(propertyName: key);
                        table[key] = written;
                    } else {
                        table[key] = programs[key].Place();
                    }
                }
            }
            document["shades"] = table;
            OrderMembers(members: WorldModelShape.Of(type: typeof(WorldDefinition))!.Members, obj: document);
        }

        // Returns the node to keep in the visited one's place: itself, rewritten in place, or a canonical scalar. Below
        // a converter-backed type (a creation document) the walk reads the properties the converter reads, for their
        // canonical form only: the converter, not this walk, owns what such a type admits.
        JsonNode? Visit(JsonNode? node, Type type, bool refuse) {
            type = (Nullable.GetUnderlyingType(nullableType: type) ?? type);
            if (type == typeof(ShadeReference)) {
                return Use(node: node);
            }
            var listed = ListElements.GetOrAdd(key: type, valueFactory: static type => ((type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))) ? type.GetGenericArguments()[0] : null));
            var list = (listed is not null);

            if (listed is not null) { type = listed; }
            // A comparison, `and`, `or` and `not` are worth 1 or 0, as in a rule, so arithmetic reads them as numbers; a
            // position the model types bool reads a number as the truth a gate reads it as, zero false and any other true.
            if (!list && (type == typeof(bool)) && (node is JsonValue truth) && !truth.TryGetValue<bool>(value: out _) && Puck.Transpiler.Lowering.DocumentLowering.TryReadNumber(node: node, number: out var number)) {
                return JsonValue.Create(value: (number != 0));
            }
            if (!list && FloatPositions.Contains(item: type)) {
                if (node is JsonArray components) {
                    for (var index = 0; (index < components.Count); ++index) {
                        if ((WorldDocumentRowDefaults.CanonicalFloat(value: components[index]) is var component) && !ReferenceEquals(objA: component, objB: components[index])) {
                            components[index] = component;
                        }
                    }
                    if (type == typeof(DocumentQuaternion)) {
                        WorldDocumentRowDefaults.CanonicalizeRotation(rotation: components);
                    }
                    return node;
                }
                return WorldDocumentRowDefaults.CanonicalFloat(value: node);
            }
            if (node is JsonArray array) {
                if (type == typeof(ShapeDocument)) {
                    NumberNamedGroups(shapes: array);
                }
                if (whole && (type == typeof(ShapeDocument))) {
                    WorldDocumentRowDefaults.CompleteShapes(shapes: array);
                }
                for (var index = 0; (index < array.Count); ++index) {
                    segments.Add(item: (null, index));
                    var element = Visit(node: array[index], type: type, refuse: refuse);

                    segments.RemoveAt(index: segments.Count - 1);
                    if (!ReferenceEquals(objA: element, objB: array[index])) {
                        array[index] = element;
                    }
                }
                return node;
            }
            if ((node is not JsonObject obj) || (WorldModelShape.Of(type: type) is not { } shape) ||
                ((shape.Kind == System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.None) && (shape.Properties.Count == 0))) { return node; }
            // These rows name canonical documents. Their compiled identity is the canonicalizer's digest;
            // source pins still use the same sha256/ spelling as file-backed assets, including through bindings.
            if (((type == typeof(WorldPrototype)) || (type == typeof(WorldPatch)) || (type == typeof(WorldTune)) || (type == typeof(WorldMusicRow)) || (type == typeof(Puck.State.TableRow)) || (type == typeof(WorldVoiceProfile))) &&
                Puck.Assets.ContentPin.TryParse(text: obj["hash"]?.ToString(), pin: out var pin)) {
                obj["hash"] = pin.Hex;
            }
            // `hash: auto` on a row that references a document is that document's canonical digest, computed here from
            // the source beside the document the row is authored in.
            if ((AssetFamily(type: type) is { } family) && (obj["hash"] is JsonValue { } authored) && authored.TryGetValue<string>(value: out var spelling) &&
                string.Equals(a: spelling, b: "auto", comparisonType: StringComparison.Ordinal)) {
                ResolveAutoPin(family: family, obj: obj);
            }
            if ((type == typeof(WorldVoiceProfile)) && (obj["hash"] is JsonValue { } voiceAuthored) && voiceAuthored.TryGetValue<string>(value: out var voiceSpelling) &&
                string.Equals(a: voiceSpelling, b: "auto", comparisonType: StringComparison.Ordinal)) {
                var sampleSetSource = (obj["sampleSet"]?.ToString() ?? string.Empty);

                if (WorldVoiceSampleLoader.TryCanonicalHash(documentDirectory: basePath, source: sampleSetSource, pin: out var voiceDigest, error: out var voiceError)) {
                    obj["hash"] = voiceDigest;
                } else {
                    diagnostics?.Report(diagnostic: sourceMap.Place(
                        diagnostic: Diagnostic.Error(code: PuckDiagnosticCodes.SemanticValidation, message: $"Cannot compute the voice sampleSet content pin of '{sampleSetSource}': {voiceError}", span: SourceSpan.None),
                        jsonPointer: DocumentJsonPointer.Child(name: "hash", pointer: Pointer())));
                }
            }
            if (whole && (type == typeof(ShapeDocument))) {
                WorldDocumentRowDefaults.OmitAbsentShapeMembers(shape: obj);
            }
            var polymorphic = (shape.Arms.Count > 0);

            if ((obj["$type"] is JsonValue discriminator) && discriminator.TryGetValue<string>(value: out var word) &&
                (shape.Arms.FirstOrDefault(predicate: arm => (arm.Discriminator == word)) is { } arm)) {
                shape = WorldModelShape.Of(type: arm.Type)!;
                if ((arm.Type == typeof(Puck.State.ActionEffect.SetState)) || (arm.Type == typeof(Puck.State.ActionEffect.AddState))) {
                    WorldDocumentEmitter.CanonicalizeEffectSource(effect: obj);
                }
            }
            var members = shape.Members;

            if (shape.Kind == System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.None) {
                (members, refuse) = (shape.Properties, false);
            }
            List<(string Key, JsonNode? Value)>? replaced = null;
            var root = (segments.Count == 0);

            foreach (var (key, value) in obj) {
                Type? memberType = null;

                if (root && (WorldConstructs.Table.RootArmWriting(documentKey: key) is WorldRootArm.Shapes)) {
                    memberType = typeof(IReadOnlyList<ShapeDocument>);
                } else if ((shape.Kind == System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Dictionary) && (shape.ElementType is { } element)) {
                    memberType = element;
                } else if (ReadMembers.GetValue(key: members, derive: IndexReadMembers).TryGetValue(key: key, value: out var member)) {
                    memberType = member.Type;
                } else if (refuse && (diagnostics is not null) && !((polymorphic && (key == "$type")) ||
                    (!root && (key is "$replace" or "$drop" or "$before")) ||
                    (root && (WorldConstructs.Table.RootArmWriting(documentKey: key) is WorldRootArm.Materials or WorldRootArm.Cartridge)) ||
                    ((shape.Members.Any(predicate: static member => ((member.Access & WorldModelAccess.ExtensionData) != 0))) && DocumentExtensionsPolicy.IsReservedKey(key: key)))) {
                    var finding = Diagnostic.Error(
                        code: PuckDiagnosticCodes.UnknownMember,
                        message: UnknownMemberMessage(key: key, location: Location(), members: members, type: type),
                        span: SourceSpan.None
                    );

                    diagnostics.Report(diagnostic: sourceMap.Place(diagnostic: finding, jsonPointer: DocumentJsonPointer.Child(name: key, pointer: Pointer())));
                }
                if (memberType is not null) {
                    segments.Add(item: (key, 0));
                    var kept = Visit(node: value, refuse: refuse, type: memberType);

                    segments.RemoveAt(index: segments.Count - 1);
                    if (!ReferenceEquals(objA: kept, objB: value)) { (replaced ??= []).Add(item: (key, kept)); }
                }
            }
            foreach (var (key, value) in (replaced ?? [])) {
                obj[key] = value;
            }
            if (type == typeof(SdfPrismProfile)) {
                WorldDocumentRowDefaults.CanonicalizeProfile(profile: obj);
            }
            if (type == typeof(Puck.State.StateAdvance)) {
                WorldDocumentRowDefaults.CanonicalizeAdvanceRate(advance: obj);
            }
            if (shape.Kind != System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Dictionary) {
                OrderMembers(members: members, obj: obj);
            }
            return node;
        }
        // A use's one spelling is its program's key: a key is kept and noted, and a program written inline is admitted,
        // hoisted into the table under its identity and replaced by that key.
        JsonNode? Use(JsonNode? node) {
            switch (node) {
                case JsonValue key when key.TryGetValue<string>(value: out var text):
                    _ = named.Add(item: text);
                    return node;
                case JsonObject inline:
                    try {
                        var program = SdfShadeProgram.Compile(definition: (System.Text.Json.JsonSerializer.Deserialize(node: inline, jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition)
                            ?? throw new System.Text.Json.JsonException(message: "a shade program is a definition object")));
                        var identity = ShadeReference.KeyOf(definition: program.Definition);

                        if (!hoisted.ContainsKey(key: identity)) {
                            hoisted[identity] = WorldShadeLowering.JsonOf(program: program).Place();
                        }
                        _ = named.Add(item: identity);
                        return JsonValue.Create(value: identity);
                    } catch (Exception error) when (error is SdfShadeException or System.Text.Json.JsonException) {
                        diagnostics?.Report(diagnostic: sourceMap.Place(diagnostic: Diagnostic.Error(code: PuckDiagnosticCodes.SemanticValidation, message: error.Message, span: SourceSpan.None), jsonPointer: Pointer()));
                        return node;
                    }
                default:
                    return node;
            }
        }
    }

    // A group named rather than numbered (`group "door" { … }`, or `group: "door"` on a shape) takes the next number above
    // every group the creation numbers, the names in the order they first appear, so a name never joins a numbered group.
    private static void NumberNamedGroups(JsonArray shapes) {
        var highest = 0L;
        var named = new Dictionary<string, long>(comparer: StringComparer.Ordinal);

        foreach (var shape in shapes) {
            if ((shape?["group"] is JsonValue value) && Puck.Transpiler.Lowering.DocumentLowering.TryReadNumber(node: value, number: out var number)) {
                highest = Math.Max(val1: highest, val2: (long)number);
            }
        }
        foreach (var shape in shapes) {
            if ((shape is JsonObject row) && (row["group"] is JsonValue value) && value.TryGetValue<string>(value: out var name)) {
                if (!named.TryGetValue(key: name, value: out var group)) {
                    named[name] = group = (highest + named.Count + 1);
                }
                row["group"] = group;
            }
        }
    }
    // An object's members in another order are the same object, so a typed object writes its discriminator first, then
    // its members in the model's declared order, then anything else (an extension key, a basis merge's $replace) as it
    // came. A dictionary's keys are data and keep their order.
    // The refusal of a member the model has no name for. The model is the one this build of the compiler holds, so a
    // member a newer schema added is unknown to an older build; the message says so, beside the nearest known names.
    private static string UnknownMemberMessage(string key, string location, IReadOnlyList<WorldModelMember> members, Type type) {
        var known = members
            .Where(predicate: static member => ((member.Access & (WorldModelAccess.Read | WorldModelAccess.ExtensionData | WorldModelAccess.Ignored)) == WorldModelAccess.Read))
            .Select(selector: static member => member.Name)
            .ToArray();

        var suggestion = DocumentNearestNames.Suggestion(candidates: known, name: key);

        // With no name near the written one, the members the type does take are the nearest help there is.
        if ((suggestion.Length == 0) && (known.Length > 0)) {
            suggestion = $" It takes {string.Join(separator: ", ", values: known.Take(count: MaxListedMembers).Select(selector: static name => $"'{name}'"))}{((known.Length > MaxListedMembers) ? $" and {known.Length - MaxListedMembers} more" : string.Empty)}.";
        }

        return string.Concat(
            DiagnosticText.Compose(problem: $"'{key}' is not a member of {location} ({type.Name}) in this build's schema"),
            suggestion,
            " ",
            DiagnosticText.Compose(problem: "If the member is new, this build of the compiler or the engine may be older than the document: rebuild the CLI and the engine from the same source and compile again")
        );
    }
    private const int MaxListedMembers = 12;
    private static void OrderMembers(JsonObject obj, IReadOnlyList<WorldModelMember> members) {
        if (obj.Count < 2) { return; }
        var rank = Ranks.GetValue(key: members, derive: static list => {
            var ranks = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

            for (var index = 0; (index < list.Count); index++) { _ = ranks.TryAdd(key: list[index].Name, value: index); }
            return ranks;
        });
        var previous = int.MinValue;

        // An object already in order, as most are, is left without a copy of its members: the reorder is a stable sort,
        // so an object whose ranks never fall is exactly the order it would write.
        for (var index = 0; (index < obj.Count); index++) {
            var current = RankOf(key: obj.GetAt(index: index).Key, rank: rank);

            if (current < previous) {
                Reorder(obj: obj, rank: rank);
                return;
            }
            previous = current;
        }
    }
    private static int RankOf(Dictionary<string, int> rank, string key) => ((key == "$type") ? -1 : (rank.TryGetValue(key: key, value: out var at) ? at : int.MaxValue));
    private static void Reorder(JsonObject obj, Dictionary<string, int> rank) {
        var ordered = obj.OrderBy(keySelector: entry => RankOf(key: entry.Key, rank: rank)).ToArray();

        obj.Clear();
        foreach (var (key, value) in ordered) {
            obj[key] = value;
        }
    }

    private static readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyList<WorldModelMember>, Dictionary<string, int>> Ranks = new();
    // The members a document key may consume, by name, the first of a name winning: read, and neither extension data
    // nor ignored.
    private static readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyList<WorldModelMember>, Dictionary<string, WorldModelMember>> ReadMembers = new();

    private static Dictionary<string, WorldModelMember> IndexReadMembers(IReadOnlyList<WorldModelMember> members) {
        var index = new Dictionary<string, WorldModelMember>(comparer: StringComparer.Ordinal);

        foreach (var member in members) {
            if ((member.Access & (WorldModelAccess.Read | WorldModelAccess.ExtensionData | WorldModelAccess.Ignored)) == WorldModelAccess.Read) {
                _ = index.TryAdd(key: member.Name, value: member);
            }
        }
        return index;
    }
}
