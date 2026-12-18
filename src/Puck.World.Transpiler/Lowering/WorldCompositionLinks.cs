using static Puck.Transpiler.Lowering.JsonNodeExtensions;
using Puck.Assets.Documents;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

/// <summary>One source-level relationship between two worlds emitted by the same compilation.</summary>
public sealed record WorldCompositionLink(
    string Kind,
    string LeftWorld,
    string LeftEndpoint,
    string RightWorld,
    string RightEndpoint,
    JsonObject Options,
    SourceOrigin Origin
) {
    /// <summary>Creates a link for an in-memory source without file or module provenance.</summary>
    /// <param name="kind">The border or door construct.</param>
    /// <param name="leftWorld">The source world's declared name.</param>
    /// <param name="leftEndpoint">The source endpoint.</param>
    /// <param name="rightWorld">The destination world's declared name.</param>
    /// <param name="rightEndpoint">The destination endpoint.</param>
    /// <param name="options">The authored link options.</param>
    /// <param name="span">The link's source span.</param>
    public WorldCompositionLink(string kind, string leftWorld, string leftEndpoint, string rightWorld, string rightEndpoint, JsonObject options, SourceSpan span)
        : this(kind, leftWorld, leftEndpoint, rightWorld, rightEndpoint, options, new SourceOrigin(ModuleInstancePath: null, SourcePath: null, Span: span)) { }

    /// <summary>Gets the source span used for link refusals and compilation-budget accounting.</summary>
    public SourceSpan Span => Origin.Span;
}
/// <summary>Lowers source-level borders and doors after every participating world has been emitted.</summary>
public static class WorldCompositionLinks {
    private const string DiagnosticCode = PuckDiagnosticCodes.CompositionRefused;

    /// <summary>Applies every reciprocal link to its two emitted documents.</summary>
    /// <param name="worlds">The emitted documents, keyed by their composition names.</param>
    /// <param name="links">The links to lower.</param>
    /// <param name="diagnostics">The destination for link refusals.</param>
    /// <param name="sourceMaps">The optional per-world generated-source maps.</param>
    /// <param name="budget">The compilation budget charged for copied document subtrees, or
    /// <see langword="null"/> for direct low-level callers outside compilation.</param>
    public static void Apply(IReadOnlyDictionary<string, JsonObject> worlds, IReadOnlyList<WorldCompositionLink> links, DiagnosticBag diagnostics, IReadOnlyDictionary<string, SourceMap>? sourceMaps = null, DocumentEvaluationBudget? budget = null) {
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(diagnostics);

        foreach (var link in links) {
            if (!worlds.TryGetValue(key: link.LeftWorld, value: out var left) || !worlds.TryGetValue(key: link.RightWorld, value: out var right)) {
                Refuse(link: link, diagnostics: diagnostics, message: $"{link.Kind} names a world that this source does not emit ('{link.LeftWorld}', '{link.RightWorld}').");
                continue;
            }
            if (string.Equals(a: link.LeftWorld, b: link.RightWorld, comparisonType: StringComparison.Ordinal)) {
                Refuse(link: link, diagnostics: diagnostics, message: $"{link.Kind} must join two different worlds; both endpoints name '{link.LeftWorld}'.");
                continue;
            }
            var leftShapeValid = HasValidSectionShapes(reason: out var leftShapeReason, world: left);
            var rightShapeValid = HasValidSectionShapes(reason: out var rightShapeReason, world: right);

            if (!leftShapeValid || !rightShapeValid) {
                Refuse(diagnostics: diagnostics, link: link, message: $"world document sections are malformed: {leftShapeReason}{rightShapeReason}");
                continue;
            }

            var diagnosticCount = diagnostics.Count;
            var leftCounts = Counts(world: left);
            var rightCounts = Counts(world: right);

            switch (link.Kind) {
                case "border":
                    ApplyBorder(budget: budget, diagnostics: diagnostics, left: left, link: link, right: right);
                    break;
                case "door":
                    ApplyDoor(budget: budget, diagnostics: diagnostics, left: left, link: link, right: right);
                    break;
                default:
                    Refuse(link: link, diagnostics: diagnostics, message: $"unknown composition link kind '{link.Kind}'.");
                    break;
            }
            if (diagnostics.Count == diagnosticCount) {
                RegisterLinkOrigins(world: left, worldName: link.LeftWorld, origin: link.Origin, sourceMaps: sourceMaps, before: leftCounts, portalDestination: link.LeftEndpoint.Replace(newChar: '-', oldChar: '.'));
                RegisterLinkOrigins(world: right, worldName: link.RightWorld, origin: link.Origin, sourceMaps: sourceMaps, before: rightCounts, portalDestination: ((link.Kind == "door") ? link.LeftWorld : link.RightEndpoint.Replace(newChar: '-', oldChar: '.')));
            }
        }
        foreach (var world in worlds.Values) {
            world.Remove(propertyName: "$composition");
        }
    }

    private static void ApplyBorder(JsonObject left, JsonObject right, WorldCompositionLink link, DiagnosticBag diagnostics, DocumentEvaluationBudget? budget) {
        var admitted = new HashSet<string>(collection: ["center", "yaw", "pitch", "width", "height", "hysteresis"], comparer: StringComparer.Ordinal);

        if (link.Options.Any(predicate: property => !admitted.Contains(item: property.Key))) {
            Refuse(diagnostics: diagnostics, link: link, message: "border admits only center, yaw, pitch, width, height, and hysteresis.");
            return;
        }
        if (((link.Options["hysteresis"] is { } hysteresis) && !TryFiniteNumber(hysteresis, minimumExclusive: false, out _)) ||
            ((link.Options["height"] is { } height) && !TryFiniteNumber(height, minimumExclusive: true, out _)) ||
            ((link.Options["width"] is { } width) && !TryFiniteNumber(width, minimumExclusive: true, out _)) ||
            ((link.Options["yaw"] is { } yaw) && !TryFiniteNumber(yaw, minimumExclusive: false, out _, allowNegative: true)) ||
            ((link.Options["pitch"] is { } pitch) && !TryFiniteNumber(pitch, minimumExclusive: false, out _, allowNegative: true)) ||
            ((link.Options["center"] is { } center) && !FiniteVector3(node: center))) {
            Refuse(diagnostics: diagnostics, link: link, message: "border center/yaw/pitch must be finite, width and height positive finite distances, and hysteresis a non-negative finite distance.");
            return;
        }
        var hasExplicitFrameMember = ((link.Options["center"] is not null) || (link.Options["yaw"] is not null) || (link.Options["pitch"] is not null));

        if (hasExplicitFrameMember && ((link.Options["center"] is null) || (link.Options["width"] is null) || (link.Options["height"] is null))) {
            Refuse(diagnostics: diagnostics, link: link, message: "an explicit border frame requires center, width, and height; yaw and pitch cannot modify an automatic ground side.");
            return;
        }
        var leftValid = TryBoundary(endpoint: link.LeftEndpoint, options: link.Options, world: left, reciprocal: false, link: link, budget: budget, boundary: out var leftBoundary, reason: out var leftReason);
        var rightValid = TryBoundary(endpoint: link.RightEndpoint, options: link.Options, world: right, reciprocal: true, link: link, budget: budget, boundary: out var rightBoundary, reason: out var rightReason);

        if (!leftValid || !rightValid) {
            Refuse(diagnostics: diagnostics, link: link, message: $"border geometry cannot be derived: {leftReason}{rightReason}");
            return;
        }
        if ((Number(node: leftBoundary["width"], fallback: -1d) != Number(node: rightBoundary["width"], fallback: -2d)) ||
            (Number(node: leftBoundary["height"], fallback: -1d) != Number(node: rightBoundary["height"], fallback: -2d))) {
            Refuse(diagnostics: diagnostics, link: link, message: "border endpoints derive different rectangle dimensions; the two ground sides do not meet.");
            return;
        }
        if ((link.Options["center"] is null) && !SameVector(left: (leftBoundary["center"] as JsonArray), right: (rightBoundary["center"] as JsonArray))) {
            Refuse(diagnostics: diagnostics, link: link, message: "automatic border ground sides do not occupy the same edge in composition coordinates.");
            return;
        }
        if ((link.Options["center"] is null) && !AreOppositeCardinalSides(leftEndpoint: link.LeftEndpoint, rightEndpoint: link.RightEndpoint)) {
            Refuse(diagnostics: diagnostics, link: link, message: "automatic border ground sides must face one another (north/south or east/west).");
            return;
        }
        var leftReserved = TryReserveTopology(world: left, destinationName: LinkName(from: link.LeftEndpoint), otherWorld: link.RightWorld, reservedName: out var leftDestination, reason: out var leftTopologyReason);
        var rightReserved = TryReserveTopology(world: right, destinationName: LinkName(from: link.RightEndpoint), otherWorld: link.LeftWorld, reservedName: out var rightDestination, reason: out var rightTopologyReason);

        if (!leftReserved || !rightReserved) {
            Refuse(diagnostics: diagnostics, link: link, message: $"border topology collides with authored rows: {leftTopologyReason}{rightTopologyReason}");
            return;
        }

        Adjacency(world: left, name: link.LeftEndpoint, destination: leftDestination, counterpart: link.RightEndpoint, boundary: leftBoundary);
        Adjacency(world: right, name: link.RightEndpoint, destination: rightDestination, counterpart: link.LeftEndpoint, boundary: rightBoundary);

        // Each side's adjacency row, its hysteresis a copy of the link's own, since a JSON node has one parent.
        void Adjacency(JsonObject world, string name, string destination, string counterpart, JsonObject boundary) =>
            Rows(name: "adjacencies", world: world).AppendNode(item: new JsonObject {
                ["name"] = name,
                ["destination"] = destination,
                ["counterpart"] = counterpart,
                ["boundary"] = boundary,
                ["unavailable"] = "Closed",
                ["hysteresis"] = (Copy(node: link.Options["hysteresis"], link: link, budget: budget) ?? JsonValue.Create(0)),
            });
    }
    private static void ApplyDoor(JsonObject left, JsonObject right, WorldCompositionLink link, DiagnosticBag diagnostics, DocumentEvaluationBudget? budget) {
        if (link.Options.Count != 0) {
            Refuse(diagnostics: diagnostics, link: link, message: "door takes no property block; travel is body-scoped and arrival is the named spawn.");
            return;
        }
        var faceValid = TryFindFace(world: left, endpoint: link.LeftEndpoint, face: out var leftFace, placement: out var leftPlacement, reason: out var faceReason);
        var spawnValid = TryFindSpawn(world: right, endpoint: link.RightEndpoint, spawn: out var arrival, reason: out var spawnReason);

        if (!faceValid || !spawnValid) {
            Refuse(diagnostics: diagnostics, link: link, message: $"door endpoint cannot be resolved: {faceReason}{spawnReason}");
            return;
        }
        if ((arrival["position"] is not JsonArray arrivalPosition) || !FiniteVector3(node: arrivalPosition) ||
            (arrival["yawDegrees"] is not { } arrivalYaw) || !TryFiniteNumber(arrivalYaw, minimumExclusive: false, out _, allowNegative: true)) {
            Refuse(link: link, diagnostics: diagnostics, message: $"spawn '{link.RightEndpoint}' must declare a finite position and yawDegrees.");
            return;
        }
        var returnId = ReturnArchName(endpoint: link.LeftEndpoint, world: link.LeftWorld);

        if (FindNamed(rows: (right["placements"]?["rows"] as JsonArray), member: "id", name: returnId) is not null) {
            Refuse(link: link, diagnostics: diagnostics, message: $"generated return arch placement '{returnId}' already exists in world '{link.RightWorld}'.");
            return;
        }
        if (leftPlacement["parent"] is not null) {
            Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' has a parent; a generated return arch must have a self-contained world transform.");
            return;
        }
        if (leftFace["portal"] is not null) {
            Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' already declares a portal on the selected face.");
            return;
        }
        if ((leftPlacement["faceSources"] is not JsonArray authoredFaces) || authoredFaces.Any(predicate: static face => (face is not JsonObject))) {
            Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' has malformed face source metadata.");
            return;
        }
        foreach (var authoredFace in authoredFaces.OfType<JsonObject>()) {
            if (authoredFace["portal"] is not null) {
                Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' already declares a portal on another copied face; its destination is not part of the return arch.");
                return;
            }
            if ((authoredFace["source"] is not JsonObject source) || (StringValue(node: source["$type"]) is not { } sourceType)) {
                Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' has malformed face source metadata.");
                return;
            }
            // A producer names no row of the document, so it is self-contained; every other kind names one.
            if (sourceType is not ("none" or "producer")) {
                Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' uses dependent face source '{sourceType}'; a generated return arch accepts only self-contained none or producer sources on every copied face.");
                return;
            }
        }
        var sourcePlacement = ((JsonObject)Copy(budget: budget, link: link, node: leftPlacement)!);
        var prototypeId = StringValue(node: sourcePlacement["prototypeId"]);
        var sourcePrototype = ((prototypeId is null) ? null : FindNamed(rows: (left["prototypes"] as JsonArray), member: "id", name: prototypeId));

        if (sourcePrototype is null) {
            Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' names no prototype to copy into the return world.");
            return;
        }
        var existingPrototype = FindNamed(rows: (right["prototypes"] as JsonArray), member: "id", name: prototypeId!);

        if ((existingPrototype is not null) && !JsonNode.DeepEquals(node1: existingPrototype, node2: sourcePrototype)) {
            Refuse(link: link, diagnostics: diagnostics, message: $"return world '{link.RightWorld}' already declares a different prototype '{prototypeId}'.");
            return;
        }
        sourcePlacement["id"] = returnId;
        sourcePlacement["position"] = (Copy(node: arrival["position"], link: link, budget: budget) ?? new JsonArray(0, 0, 0));
        sourcePlacement["yawDegrees"] = (Copy(node: arrival["yawDegrees"], link: link, budget: budget) ?? 0);
        var sourceFaces = ((sourcePlacement["faceSources"] as JsonArray) ?? []);

        sourcePlacement["faceSources"] = sourceFaces;
        var faceName = StringValue(node: leftFace["face"]);
        var sourcePlacementId = StringValue(node: leftPlacement["id"]);
        var returnFace = sourceFaces.OfType<JsonObject>().FirstOrDefault(predicate: candidate => string.Equals(a: StringValue(node: candidate["face"]), b: faceName, comparisonType: StringComparison.Ordinal));

        if ((faceName is null) || (sourcePlacementId is null) || (returnFace is null)) {
            Refuse(link: link, diagnostics: diagnostics, message: $"arch placement '{link.LeftEndpoint}' has malformed id or face metadata.");
            return;
        }
        var outwardReserved = TryReserveTopology(world: left, destinationName: LinkName(from: link.LeftEndpoint), otherWorld: link.RightWorld, reservedName: out var outward, reason: out var outwardReason);
        var returnReserved = TryReserveTopology(world: right, destinationName: LinkName(from: link.LeftEndpoint, world: link.LeftWorld), otherWorld: link.LeftWorld, reservedName: out var returning, reason: out var returnReason);

        if (!outwardReserved || !returnReserved) {
            Refuse(diagnostics: diagnostics, link: link, message: $"door topology collides with authored rows: {outwardReason}{returnReason}");
            return;
        }
        if (existingPrototype is null) {
            Rows(name: "prototypes", world: right).AppendNode(item: Copy(budget: budget, link: link, node: sourcePrototype));
        }
        leftFace["portal"] = new JsonObject {
            ["destination"] = outward,
            ["travel"] = "body",
            ["arrival"] = "mapped",
            ["counterpart"] = $"{returnId}/{faceName}",
        };
        returnFace["portal"] = new JsonObject {
            ["destination"] = returning,
            ["travel"] = "body",
            ["arrival"] = "mapped",
            ["counterpart"] = $"{sourcePlacementId}/{faceName}",
        };
        Rows(name: "placements", world: right).AppendNode(item: sourcePlacement);
    }
    private static bool TryBoundary(string endpoint, JsonObject options, JsonObject world, bool reciprocal, WorldCompositionLink link, DocumentEvaluationBudget? budget, out JsonObject boundary, out string reason) {
        boundary = null!;
        reason = string.Empty;
        if ((options["center"] is JsonArray center) && (options["width"] is JsonValue width) && (options["height"] is JsonValue height)) {
            var explicitYaw = Number(node: options["yaw"], fallback: 0d);
            var pitch = Number(node: options["pitch"], fallback: 0d);

            boundary = Boundary(center: Copy(budget: budget, link: link, node: center)!, yaw: (reciprocal ? (explicitYaw + 180d) : explicitYaw), pitch: (reciprocal ? -pitch : pitch), width: Copy(budget: budget, link: link, node: width)!, height: Copy(budget: budget, link: link, node: height)!);
            return true;
        }

        var dotted = QualifiedName.Parse(text: endpoint);
        var split = (dotted.Qualifier.Length > 0);
        var groundName = (split ? InstanceName(reference: dotted.Qualifier) : string.Empty);
        var side = (split ? dotted.Last : endpoint);
        var grounds = (world["$composition"]?["grounds"] as JsonArray);
        var ground = ((groundName.Length == 0)
            ? ((grounds?.Count == 1) ? (grounds[0] as JsonObject) : null)
            : grounds?.OfType<JsonObject>().FirstOrDefault(predicate: candidate => string.Equals(a: StringValue(node: candidate["name"]), b: groundName, comparisonType: StringComparison.Ordinal))
        );

        if ((ground is null) || (ground["center"] is not JsonArray groundCenter) || !FiniteVector3(node: groundCenter) ||
            (ground["size"] is not JsonArray { Count: 2 } size) ||
            !TryFiniteNumber(size[0]!, minimumExclusive: true, out _) || !TryFiniteNumber(size[1]!, minimumExclusive: true, out _)) {
            reason = $" endpoint '{endpoint}' is not an explicit boundary and names no unique ground descriptor;";
            return false;
        }
        var x = Number(node: groundCenter[0], fallback: 0d);
        var y = Number(node: groundCenter[1], fallback: 0d);
        var z = Number(node: groundCenter[2], fallback: 0d);
        var sx = Number(node: size[0], fallback: 0d);
        var sz = Number(node: size[1], fallback: 0d);
        var heightValue = (Copy(node: options["height"], link: link, budget: budget) ?? JsonValue.Create(16d)!);

        var (dx, dz, yaw, widthValue) = side switch {
            "north" => (0d, (-sz / 2d), 180d, sx),
            "east" => ((sx / 2d), 0d, 90d, sz),
            "south" => (0d, (sz / 2d), 0d, sx),
            "west" => ((-sx / 2d), 0d, -90d, sz),
            _ => (double.NaN, 0d, 0d, 0d),
        };
        if (double.IsNaN(d: dx)) {
            reason = $" endpoint '{endpoint}' must end in north, east, south, or west;";
            return false;
        }
        if (options["width"] is { } authoredWidth) {
            var requested = Number(fallback: double.NaN, node: authoredWidth);

            if (requested > widthValue) {
                reason = $" endpoint '{endpoint}' has only {widthValue} units of ground edge, less than the authored width {requested};";
                return false;
            }
            widthValue = requested;
        }
        boundary = Boundary(center: new JsonArray((x + dx), y, (z + dz)), yaw: yaw, pitch: 0, width: JsonValue.Create(widthValue)!, height: heightValue);
        return true;
    }
    private static JsonObject Boundary(JsonNode center, double yaw, double pitch, JsonNode width, JsonNode height) => new() {
        ["center"] = center,
        ["outwardYawDegrees"] = yaw,
        ["outwardPitchDegrees"] = pitch,
        ["width"] = width,
        ["height"] = height,
    };

    // The first part of the reference and destination a link generates in each world it joins, and of the arch a door
    // generates in the world it returns from.
    internal const string LinkHead = "link";
    internal const string ReturnHead = "return";

    // A ground or placement an endpoint names through the module instances that declared it, written
    // `wing.floor`, is the name the instance declared it under, `wing$floor`: a ground or a placement name never
    // carries a dot of its own.
    private static string InstanceName(string reference) => reference.Replace(newChar: GeneratedName.Joiner, oldChar: '.');

    // An endpoint as written (`ground.north`, `arch/portal`) split into the parts a generated name joins.
    internal static string[] EndpointParts(string endpoint) => endpoint.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ['.', '/']);
    // The reference and destination a link generates for travel out of one endpoint: `link$ground$north`, or, where
    // it returns through a door into the world it came from, `link$hub$arch` — the world and endpoint the door opened
    // from, so two doors into one world each keep their own way back. The decompiler reads a link back by the names
    // this writes.
    internal static string LinkName(string from, string? world = null) => GeneratedName.Join(parts: [LinkHead, .. ((world is null) ? [] : new[] { world }), .. EndpointParts(endpoint: from)]);
    // The arch a door generates in the world it arrives in, standing for the arch it opened from:
    // `return$<world>$<arch>[$<face>]`.
    internal static string ReturnArchName(string world, string endpoint) => GeneratedName.Join(parts: [ReturnHead, world, .. EndpointParts(endpoint: endpoint)]);

    private static bool TryReserveTopology(JsonObject world, string destinationName, string otherWorld, out string reservedName, out string reason) {
        reservedName = destinationName;
        reason = string.Empty;
        if ((FindNamed(rows: Rows(name: "references", world: world), member: "name", name: destinationName) is not null) || (FindNamed(rows: Rows(name: "destinations", world: world), member: "name", name: destinationName) is not null)) {
            reason = $" generated name '{destinationName}' is already declared;";
            return false;
        }
        Rows(name: "references", world: world).AppendNode(item: new JsonObject { ["name"] = destinationName, ["document"] = otherWorld });
        Rows(name: "destinations", world: world).AppendNode(item: new JsonObject { ["name"] = destinationName, ["reference"] = destinationName, ["durability"] = "persisted", ["scope"] = "global" });
        return true;
    }
    private static bool TryFindFace(JsonObject world, string endpoint, out JsonObject face, out JsonObject placement, out string reason) {
        var slash = endpoint.IndexOf(value: '/');
        var placementName = InstanceName(reference: ((slash > 0) ? endpoint[..slash] : endpoint));
        var faceName = ((slash > 0) ? endpoint[(slash + 1)..] : "portal");

        placement = FindNamed(rows: (world["placements"]?["rows"] as JsonArray), member: "id", name: placementName)!;
        face = ((placement?["faceSources"] is JsonArray faces) ? FindNamed(member: "face", name: faceName, rows: faces)! : null!);
        reason = ((face is null) ? $" '{endpoint}' names no placement face;" : string.Empty);
        return (face is not null);
    }
    private static bool TryFindSpawn(JsonObject world, string endpoint, out JsonObject spawn, out string reason) {
        spawn = FindNamed(rows: (world["spawnPoints"] as JsonArray), member: "id", name: endpoint)!;
        reason = ((spawn is null) ? $" '{endpoint}' names no spawn point;" : string.Empty);
        return (spawn is not null);
    }
    private static JsonArray Rows(JsonObject world, string name) {
        if (name == "placements") {
            var section = (world[name] as JsonObject);

            if (section?["rows"] is JsonArray placementRows) {
                return placementRows;
            }
            section ??= [];
            placementRows = [];
            section["rows"] = placementRows;
            world[name] = section;
            return placementRows;
        }
        if (world[name] is JsonArray rows) {
            return rows;
        }
        rows = [];
        world[name] = rows;
        return rows;
    }

    internal static JsonObject? FindNamed(JsonArray? rows, string member, string name) => rows?.OfType<JsonObject>().FirstOrDefault(predicate: row => string.Equals(a: StringValue(node: row[member]), b: name, comparisonType: StringComparison.Ordinal));

    private static JsonNode? Copy(JsonNode? node, WorldCompositionLink link, DocumentEvaluationBudget? budget) => ((budget is null)
        ? node?.DeepClone()
        : budget.CopyWritten(node: node, span: link.Span)
    );
    private static bool HasValidSectionShapes(JsonObject world, out string reason) {
        foreach (var sectionName in new[] { "references", "destinations", "adjacencies", "prototypes", "spawnPoints" }) {
            if (world[sectionName] is not null and not JsonArray) {
                reason = $" section '{sectionName}' must be an array;";
                return false;
            }
        }
        if (world["placements"] is not null and not JsonObject) {
            reason = " section 'placements' must be an object;";
            return false;
        }
        if ((world["placements"] is JsonObject placements) && (placements["rows"] is not null and not JsonArray)) {
            reason = " section 'placements.rows' must be an array;";
            return false;
        }
        if (world["$composition"] is not null and not JsonObject) {
            reason = " section '$composition' must be an object;";
            return false;
        }
        if ((world["$composition"] is JsonObject composition) && (composition["grounds"] is not null and not JsonArray)) {
            reason = " section '$composition.grounds' must be an array;";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private readonly record struct LinkCounts(int References, int Destinations, int Adjacencies, int Prototypes, int Placements);

    private static LinkCounts Counts(JsonObject world) => new(
        References: ((world["references"] as JsonArray)?.Count ?? 0),
        Destinations: ((world["destinations"] as JsonArray)?.Count ?? 0),
        Adjacencies: ((world["adjacencies"] as JsonArray)?.Count ?? 0),
        Prototypes: ((world["prototypes"] as JsonArray)?.Count ?? 0),
        Placements: ((world["placements"]?["rows"] as JsonArray)?.Count ?? 0)
    );
    private static void RegisterLinkOrigins(JsonObject world, string worldName, SourceOrigin origin, IReadOnlyDictionary<string, SourceMap>? sourceMaps, LinkCounts before, string portalDestination) {
        if ((sourceMaps is null) || !sourceMaps.TryGetValue(key: worldName, value: out var map)) {
            return;
        }
        foreach (var (sectionName, start) in new[] {
            ("references", before.References), ("destinations", before.Destinations),
            ("adjacencies", before.Adjacencies), ("prototypes", before.Prototypes),
        }) {
            if (world[sectionName] is not JsonArray rows) {
                continue;
            }
            for (var index = start; (index < rows.Count); index++) {
                map.Register(jsonPointer: DocumentJsonPointer.Child(index: index, pointer: DocumentJsonPointer.Child(name: sectionName, pointer: string.Empty)), origin: origin);
            }
        }
        if (world["placements"]?["rows"] is JsonArray placements) {
            for (var placementIndex = 0; (placementIndex < placements.Count); placementIndex++) {
                if (placementIndex >= before.Placements) {
                    map.Register(jsonPointer: DocumentJsonPointer.Child(index: placementIndex, pointer: "/placements/rows"), origin: origin);
                }
                if (placements[placementIndex]?["faceSources"] is not JsonArray faces) {
                    continue;
                }
                for (var faceIndex = 0; (faceIndex < faces.Count); faceIndex++) {
                    if ((faces[faceIndex] is JsonObject face) && (face["portal"] is JsonObject portal) && string.Equals(a: StringValue(node: portal["destination"]), b: portalDestination, comparisonType: StringComparison.Ordinal)) {
                        map.Register(jsonPointer: DocumentJsonPointer.Child(name: "portal", pointer: DocumentJsonPointer.Child(index: faceIndex, pointer: DocumentJsonPointer.Child(name: "faceSources", pointer: DocumentJsonPointer.Child(index: placementIndex, pointer: "/placements/rows")))), origin: origin);
                    }
                }
            }
        }
    }
    private static double Number(JsonNode? node, double fallback) {
        if (node is not JsonValue value) {
            return fallback;
        }
        if (value.TryGetValue<double>(value: out var number)) {
            return number;
        }
        if (value.TryGetValue<decimal>(value: out var exact)) {
            return ((double)exact);
        }
        if (value.TryGetValue<int>(value: out var integer)) {
            return integer;
        }
        if (value.TryGetValue<long>(value: out var wide)) {
            return wide;
        }
        return fallback;
    }
    private static bool TryFiniteNumber(JsonNode node, bool minimumExclusive, out double number, bool allowNegative = false) {
        number = Number(fallback: double.NaN, node: node);
        return (double.IsFinite(d: number) && (allowNegative || (minimumExclusive ? (number > 0d) : (number >= 0d))));
    }
    private static bool FiniteVector3(JsonNode node) => ((node is JsonArray { Count: 3 } vector) && vector.All(predicate: item => ((item is not null) && TryFiniteNumber(item, minimumExclusive: false, out _, allowNegative: true))));
    private static bool SameVector(JsonArray? left, JsonArray? right) {
        if ((left is not { Count: 3 }) || (right is not { Count: 3 })) {
            return false;
        }
        for (var index = 0; (index < 3); index++) {
            if (Number(node: left[index], fallback: double.NaN) != Number(node: right[index], fallback: double.NaN)) {
                return false;
            }
        }
        return true;
    }
    private static bool AreOppositeCardinalSides(string leftEndpoint, string rightEndpoint) {
        var left = QualifiedName.Parse(text: leftEndpoint).Last;
        var right = QualifiedName.Parse(text: rightEndpoint).Last;

        return ((left, right) is ("north", "south") or ("south", "north") or ("east", "west") or ("west", "east"));
    }
    private static void Refuse(WorldCompositionLink link, DiagnosticBag diagnostics, string message) => diagnostics.ReportError(code: DiagnosticCode, message: $"{link.Kind} {link.LeftWorld}.{link.LeftEndpoint}, {link.RightWorld}.{link.RightEndpoint}: {message}", span: link.Span);
}
