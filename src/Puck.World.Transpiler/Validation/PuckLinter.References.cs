using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Abstractions.Machines;
using System.Text;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.World.Transpiler.Validation;

// Symbol resolution over the LOWERED JSON, not the AST: it sees exactly what ships, template-expanded and ready to
// compose. Reference families — state row, prototype, placement, camera, spawn point (ResolvedKinds) — plus a
// shape-parent check (each Warning in a root document, with nearest-name suggestions) and a best-effort `$`-prefix
// typo check (Information). Zero false positives is the bar: a `$`-prefixed name is never checked against a
// declared-row set, and a cell key's reserved spellings are read only where they hold an expression.
//
// Every family is found by WorldNameRegistry, not listed here: WorldModuleNamespace.Visit walks the tree
// type-directed and hands back every registered site, the same sites an aliased import rewrites, so a member
// registered there is resolved here without a second edit, against the names the composed tree's Declares sites
// mint (ReferenceCatalog). A site is read by its role — a name or a list of them, an expression as IR or as infix
// text, a `state.<row>` binding, a template's placeholders. What no registered site reaches is walked generically:
// a `state`, `comparandState` or `fromState` field the registry excludes sits at body scope and names a per-body
// slot, resolved against the same catalog, which holds every lane's names; and a shape's `parent`.
//
// A document naming a `basis` or `imports` composes its whole graph through WorldCompileSession — the same
// composition the game boot path and `puck compile` run — so a name only a basis or import supplies resolves
// correctly instead of reading as unresolved. That composed tree is used ONLY to build the name catalog: every
// candidate reference site is still found by walking THIS document's own tree (never the composed one, whose
// merged array order no longer lines up with `sourceMap`), so a reported finding's JSON pointer always traces back
// to this document's own source. Whether an unresolvable name is REPORTED turns on
// WorldSemanticValidator.IsRootDocument instead: a module is a fragment some other, unknown root may import, so a
// name it does not declare may be one that root supplies, which a standalone pass over the module cannot see. The
// shape-parent check is the one exception on both sides: it resolves a shape's `parent` against sibling names in
// the SAME shapes array, a purely local scope no basis or importer could ever change, so it always runs and always
// reports.
public static partial class PuckLinter {
    // Read from RuleFacts' own constants, trimmed of their trailing ':'/'[' separator, so a channel added there is
    // known here without a second edit.
    private static readonly string[] KnownChannelPrefixes = [
        .. new[] {
            RuleFacts.MatchPrefix, RuleFacts.HistoryPrefix, RuleFacts.OddsPrefix, RuleFacts.BagOddsPrefix, RuleFacts.FingerprintPrefix,
            RuleFacts.CellKeyPrefix, RuleFacts.ZoneKeyPrefix,
            RuleFacts.LiveZonePrefix, RuleFacts.ForEachZones, RuleFacts.ForEachBodies, RuleFacts.ExpressionKeyPrefix, RuleFacts.LocalPrefix,
            RuleFacts.TablePrefix, RuleFacts.ReducePrefix, RuleFacts.SymmetryPrefix, RuleFacts.Tick,
        }.Select(selector: static prefix => prefix.TrimEnd(
            ':',
            '['
        )).Distinct(comparer: StringComparer.Ordinal),
    ];

    /// <summary>Lints a canonical lowered <c>puck.world.definition.v1</c> document for unresolved symbolic references.
    /// A document naming a <c>basis</c> or <c>imports</c> composes that whole graph (through
    /// <see cref="WorldCompileSession"/>, rooted beside <paramref name="sourcePath"/> exactly like
    /// <see cref="WorldSemanticValidator.ValidateComposedWorld"/>) to build the name catalog references resolve
    /// against, but always walks <paramref name="document"/>'s own tree — never the composed one — to find
    /// candidate reference sites, so every reported finding's JSON pointer already belongs to this document's own
    /// <paramref name="sourceMap"/>. A document <see cref="WorldSemanticValidator.IsRootDocument"/> calls a module
    /// never reports an unresolvable name (it may be supplied by whichever root imports it), except a shape's
    /// <c>parent</c>, which is scoped to sibling shapes in the same array and never depends on an outside
    /// catalog.</summary>
    /// <param name="document">The lowered world document — this document's own tree, not a composed one.</param>
    /// <param name="sourceMap">The JSON-pointer-to-span map the same lowering pass populated, for diagnostic spans.</param>
    /// <param name="diagnostics">The bag to record findings into.</param>
    /// <param name="sourcePath">This document's own resolved path — a declared <c>basis</c>/<c>imports</c> entry
    /// resolves relative to its directory. Required even for a document with no basis, for parity with
    /// <see cref="WorldSemanticValidator.ValidateComposedWorld"/>'s contract; unused when there is nothing to
    /// compose.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="machines">The selected host machine catalog used for provider composition.</param>
    /// <param name="composed">The document <see cref="WorldSemanticValidator.TryComposeWorld"/> already composed from
    /// <paramref name="document"/>, so a diagnosis that validated it composes once; when omitted, this composes it
    /// and reports a refused composition itself.</param>
    public static void LintReferences(JsonObject document, SourceMap? sourceMap, DiagnosticBag diagnostics, string sourcePath, string catalogFingerprint = "", IMachineValidationCatalog? machines = null, JsonObject? composed = null) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var isRoot = WorldSemanticValidator.IsRootDocument(loweredJson: document);
        var catalogSource = composed;

        if (
            (catalogSource is null) &&
            !WorldSemanticValidator.TryComposeWorld(
                catalogFingerprint: catalogFingerprint,
                chain: out _,
                composed: out catalogSource,
                composedJson: out _,
                diagnostics: diagnostics,
                loweredJson: document,
                machines: machines,
                sourceMap: sourceMap,
                sourcePath: sourcePath
            )
        ) {
            return;
        }

        var references = ReferenceCatalog.Of(composed: catalogSource);

        var registered = new HashSet<(JsonObject Holder, string Member)>();

        WorldModuleNamespace.Visit(
            node: document,
            type: typeof(WorldDefinition),
            visitor: CheckSite
        );
        WalkForReferences(
            document,
            string.Empty,
            references,
            sourceMap,
            diagnostics,
            registered,
            resolveGlobalReferences: isRoot
        );

        void CheckSite(JsonObject holder, string member, JsonNode value, WorldNameField field, Type memberType) {
            _ = registered.Add(item: (holder, member));

            // A computed key can read let slots from the enclosing program. Walk its typed instructions so the
            // diagnostic spelling of a slot never reads back as a row name.
            if ((field.Role == WorldNameRole.Key) && ((Nullable.GetUnderlyingType(nullableType: memberType) ?? memberType) == typeof(StateChannelRef)) &&
                (value is JsonObject call) &&
                (call["channel"] is JsonValue channel) && channel.TryGetValue<string>(value: out var name) && (name == "expr") &&
                (call["arguments"] is JsonArray { Count: 1 } arguments) && (arguments[0] is JsonObject argument) &&
                (argument["expression"] is JsonObject expression)) {
                WorldModuleNamespace.Visit(node: expression, type: typeof(ExpressionProgram), visitor: CheckSite);
                return;
            }

            CheckRegisteredSite(
                catalog: references,
                diagnostics: diagnostics,
                field: field,
                holder: holder,
                member: member,
                resolveGlobalReferences: isRoot,
                sourceMap: sourceMap,
                value: WorldChannelNodes.Spelled(memberType: memberType, value: value)
            );
        }
    }

    // The names the composed document declares, by kind: every Declares site the registry lists (a rule's upserted
    // placement included), and every row of every state section, which holds each lane's names.
    private sealed class ReferenceCatalog {
        private readonly Dictionary<WorldNameKind, HashSet<string>> m_declared = [];

        public HashSet<string> State => Declared(kind: WorldNameKind.State);

        public static ReferenceCatalog Of(JsonObject composed) {
            var catalog = new ReferenceCatalog();

            WorldModuleNamespace.Visit(
                node: composed,
                type: typeof(WorldDefinition),
                visitor: (_, _, value, field, _) => {
                    if ((field.Role == WorldNameRole.Declares) && (value is JsonValue leaf) && leaf.TryGetValue(value: out string? name) && !string.IsNullOrEmpty(value: name)) {
                        _ = catalog.Declared(kind: field.Kind).Add(item: name);
                    }
                }
            );
            catalog.State.UnionWith(other: CollectRowNames(stateSection: (composed["state"] as JsonObject)));

            return catalog;
        }
        public HashSet<string> Declared(WorldNameKind kind) {
            if (!m_declared.TryGetValue(key: kind, value: out var names)) {
                names = new HashSet<string>(comparer: StringComparer.Ordinal);
                m_declared[kind] = names;
            }

            return names;
        }
    }

    // What the lint resolves at a registered site of each kind beyond a state row's: the code and words of the finding.
    // Every other kind is refused by the engine's own validation with a better message than a lint could give.
    private static readonly Dictionary<WorldNameKind, (string Code, string Noun)> ResolvedKinds = new() {
        [WorldNameKind.Prototype] = (PuckDiagnosticCodes.LintUnresolvedPrototype, "prototypeId"),
        [WorldNameKind.Placement] = (PuckDiagnosticCodes.LintUnresolvedPlacementParent, "placement"),
        [WorldNameKind.Camera] = (PuckDiagnosticCodes.LintUnresolvedView, "camera reference"),
        [WorldNameKind.SpawnPoint] = (PuckDiagnosticCodes.LintUnresolvedView, "spawn point reference"),
    };

    private static HashSet<string> CollectRowNames(JsonObject? stateSection) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (stateSection is null) {
            return names;
        }
        foreach (var (_, section) in stateSection) {
            if (section is not JsonArray rows) {
                continue;
            }
            foreach (var row in rows) {
                if (
                    (row is JsonObject rowObj) &&
                    TryGetString(
                    field: "name",
                    obj: rowObj,
                    value: out var name
                )
                ) {
                    names.Add(item: name);
                }
            }
        }
        return names;
    }
    private static bool TryGetString(JsonObject obj, string field, out string value) {
        if (
            (obj[field] is JsonValue jsonValue) &&
            jsonValue.TryGetValue(value: out string? text) &&
            (text is not null)
        ) {
            value = text;
            return true;
        }
        value = string.Empty;
        return false;
    }
    private static void WalkForReferences(JsonNode? node, string pointer, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, HashSet<(JsonObject Holder, string Member)> registered, bool resolveGlobalReferences) {
        switch (node) {
            case JsonObject obj:
                CheckObjectReferences(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    obj: obj,
                    pointer: pointer,
                    registered: registered,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap
                );
                foreach (var (key, value) in obj) {
                    if ((key == "document") && IsBindingProfileDocument(pointer: DocumentJsonPointer.Child(name: key, pointer: pointer))) {
                        continue;
                    }
                    WalkForReferences(
                        catalog: catalog,
                        diagnostics: diagnostics,
                        node: value,
                        pointer: DocumentJsonPointer.Child(name: key, pointer: pointer),
                        registered: registered,
                        resolveGlobalReferences: resolveGlobalReferences,
                        sourceMap: sourceMap
                    );
                }
                break;

            case JsonArray arr:
                // A `shapes` array (a creation document's own row collection) scopes its own `parent` resolution to
                // sibling shape names in the SAME array — never a global name, and never gated by module/root mode.
                if (pointer.EndsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: "/shapes"
                )) {
                    CheckShapeParents(
                        diagnostics: diagnostics,
                        pointer: pointer,
                        shapes: arr,
                        sourceMap: sourceMap
                    );
                }
                for (var index = 0; (index < arr.Count); index++) {
                    WalkForReferences(
                        node: arr[index],
                        pointer: DocumentJsonPointer.Child(index: index, pointer: pointer),
                        catalog: catalog,
                        sourceMap: sourceMap,
                        diagnostics: diagnostics,
                        registered: registered,
                        resolveGlobalReferences: resolveGlobalReferences
                    );
                }
                break;
        }
    }
    // A binding overlay's `document` is a binding profile, not a world body: a context row's `state` there is the
    // family state value a group is chosen for (BindingContextDefinition.State), never a state row's name. The
    // sites in it that do name rows are registered, and the registry walk reads them.
    private static bool IsBindingProfileDocument(string pointer) =>
        (DocumentJsonPointer.TrySegments(pointer: pointer, segments: out var segments) &&
        (segments is ["bindingOverlays", _, "document"]));
    private static void CheckShapeParents(JsonArray shapes, string pointer, SourceMap? sourceMap, DiagnosticBag diagnostics) {
        var siblingNames = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var element in shapes) {
            if (
                (element is JsonObject shape) &&
                TryGetString(
                field: "name",
                obj: shape,
                value: out var name
            )
            ) {
                siblingNames.Add(item: name);
            }
        }
        // An attachment's shapes hang from its base's too (WorldPrototype.AttachesTo): its document is validated composed
        // onto the base, so a parent naming a base shape resolves.
        foreach (var name in BaseShapeNames(shapes: shapes)) {
            siblingNames.Add(item: name);
        }
        for (var index = 0; (index < shapes.Count); index++) {
            if (
                (shapes[index] is JsonObject shapeObj) &&
                TryGetString(
                field: "parent",
                obj: shapeObj,
                value: out var parentName
            ) &&
                !siblingNames.Contains(item: parentName)
            ) {
                Report(
                    code: PuckDiagnosticCodes.UnresolvedParent,
                    diagnostics: diagnostics,
                    message: $"{DiagnosticText.Compose(problem: $"The shape parent '{parentName}' is not the name of a sibling shape in this collection")}{DocumentNearestNames.Suggestion(candidates: siblingNames, name: parentName)} {DiagnosticText.Compose(problem: "A parent is named by another shape in the same 'shapes' array")}",
                    pointer: DocumentJsonPointer.Child(name: "parent", pointer: DocumentJsonPointer.Child(index: index, pointer: pointer)),
                    severity: DiagnosticSeverity.Warning,
                    sourceMap: sourceMap
                );
            }
        }
    }
    // The shape names of the base a prototype row's document attaches to (`attachesTo`, naming another row of the same
    // `prototypes` array), or none for a document that is no attachment's.
    private static IEnumerable<string> BaseShapeNames(JsonArray shapes) {
        if ((shapes.Parent is not JsonObject { Parent: JsonObject row }) || !TryGetString(field: "attachesTo", obj: row, value: out var basis) || (row.Parent is not JsonArray rows)) {
            yield break;
        }
        foreach (var candidate in rows) {
            if ((candidate is not JsonObject other) || !TryGetString(field: "id", obj: other, value: out var id) || !string.Equals(a: id, b: basis, comparisonType: StringComparison.Ordinal) ||
                (other["document"]?["shapes"] is not JsonArray baseShapes)) {
                continue;
            }
            foreach (var element in baseShapes) {
                if ((element is JsonObject shape) && TryGetString(field: "name", obj: shape, value: out var name)) { yield return name; }
            }
        }
    }
    // What the registry walk does not reach: a `state`, `comparandState` or `fromState` field at body scope.
    private static void CheckObjectReferences(JsonObject obj, string pointer, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, HashSet<(JsonObject Holder, string Member)> registered, bool resolveGlobalReferences) {
        foreach (var field in ((ReadOnlySpan<string>)["state", "comparandState", "fromState"])) {
            CheckStateField(
                catalog: catalog,
                diagnostics: diagnostics,
                field: field,
                obj: obj,
                pointer: pointer,
                registered: registered,
                resolveGlobalReferences: resolveGlobalReferences,
                sourceMap: sourceMap
            );
        }
    }
    // A field the registry walk already read is not read twice; what is left names a per-body slot.
    private static void CheckStateField(JsonObject obj, string field, string pointer, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, HashSet<(JsonObject Holder, string Member)> registered, bool resolveGlobalReferences) {
        if (
            !resolveGlobalReferences ||
            registered.Contains(item: (obj, field)) ||
            !TryGetString(
            field: field,
            obj: obj,
            value: out var name
        )
        ) {
            return;
        }
        CheckRowName(
            catalog: catalog,
            diagnostics: diagnostics,
            name: name,
            pointer: () => DocumentJsonPointer.Child(name: field, pointer: pointer),
            resolveGlobalReferences: resolveGlobalReferences,
            sourceMap: sourceMap
        );
    }
    // One registered site, read by its role: a state row's namespace (a zone is a state row, a set of positions is a
    // board row or a declared set), and a name of each kind ResolvedKinds lists against what the document declares.
    private static void CheckRegisteredSite(JsonObject holder, string member, JsonNode value, WorldNameField field, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, bool resolveGlobalReferences) {
        if (field.Role == WorldNameRole.Declares) {
            return;
        }
        if (ResolvedKinds.TryGetValue(key: field.Kind, value: out var resolved)) {
            if (resolveGlobalReferences && (field.Role == WorldNameRole.Names)) {
                var declared = catalog.Declared(kind: field.Kind);

                if (value is JsonArray named) {
                    for (var index = 0; (index < named.Count); index++) {
                        Resolve(element: named[index], index: index);
                    }
                } else {
                    Resolve(element: value, index: -1);
                }

                void Resolve(JsonNode? element, int index) {
                    // A pose's frame may name the placement a swept key names, read when the effect fires.
                    if (
                        (element is not JsonValue leaf) ||
                        !leaf.TryGetValue(value: out string? name) ||
                        IsSkippableName(name: name) ||
                        declared.Contains(item: name) ||
                        ((field.Kind == WorldNameKind.Placement) && string.Equals(a: name, b: WorldPoseCellEffect.FrameEachSpelling, comparisonType: StringComparison.Ordinal))
                    ) {
                        return;
                    }
                    var at = DocumentJsonPointer.Child(name: member, pointer: PointerOf(node: holder));

                    Report(
                        code: resolved.Code,
                        diagnostics: diagnostics,
                        message: $"{DiagnosticText.Compose(problem: $"The {resolved.Noun} '{name}' is not declared")}{DocumentNearestNames.Suggestion(candidates: declared, name: name)} {DiagnosticText.Compose(problem: $"Declare a {resolved.Noun} of that name, or check the spelling")}",
                        pointer: ((index < 0) ? at : DocumentJsonPointer.Child(index: index, pointer: at)),
                        severity: DiagnosticSeverity.Warning,
                        sourceMap: sourceMap
                    );
                }
            }

            return;
        }
        // An interaction side names a property's row, or a region's placement (below), so its kind is Any.
        if ((field.Kind is not (WorldNameKind.State or WorldNameKind.Zone or WorldNameKind.Positions)) && (field.Owner != typeof(WorldInteraction))) {
            return;
        }
        if (
            (field.Kind == WorldNameKind.Positions) &&
            (value is JsonValue positions) &&
            positions.TryGetValue(value: out string? setName) &&
            (setName is not null) &&
            catalog.Declared(kind: WorldNameKind.CellSet).Contains(item: setName)
        ) {
            return;
        }

        // A region interaction's right side is the placement carrying the region, never a row.
        if (
            (field.Owner == typeof(WorldInteraction)) &&
            string.Equals(
                a: field.Member,
                b: nameof(WorldInteraction.Right),
                comparisonType: StringComparison.Ordinal
            ) &&
            TryGetString(
                field: "coOccurrence",
                obj: holder,
                value: out var coOccurrence
            ) &&
            string.Equals(
                a: coOccurrence,
                b: nameof(WorldInteractionCoOccurrence.Region),
                comparisonType: StringComparison.Ordinal
            )
        ) {
            if (
                resolveGlobalReferences &&
                TryGetString(
                    field: member,
                    obj: holder,
                    value: out var placementId
                ) &&
                !catalog.Declared(kind: WorldNameKind.Placement).Contains(item: placementId)
            ) {
                Report(
                    code: PuckDiagnosticCodes.LintUnresolvedPlacementParent,
                    diagnostics: diagnostics,
                    message: $"{DiagnosticText.Compose(problem: $"The region names the placement '{placementId}', which is not declared")}{DocumentNearestNames.Suggestion(candidates: catalog.Declared(kind: WorldNameKind.Placement), name: placementId)} {DiagnosticText.Compose(problem: "Name a placement the document declares in 'placements'")}",
                    pointer: DocumentJsonPointer.Child(name: member, pointer: PointerOf(node: holder)),
                    severity: DiagnosticSeverity.Warning,
                    sourceMap: sourceMap
                );
            }

            return;
        }
        if (value is JsonArray list) {
            if (field.Role != WorldNameRole.Names) {
                return;
            }
            for (var index = 0; (index < list.Count); index++) {
                if (
                    (list[index] is JsonValue element) &&
                    element.TryGetValue(value: out string? item) &&
                    (item is not null)
                ) {
                    CheckRowName(
                        catalog: catalog,
                        diagnostics: diagnostics,
                        name: item,
                        pointer: () => DocumentJsonPointer.Child(index: index, pointer: DocumentJsonPointer.Child(name: member, pointer: PointerOf(node: holder))),
                        resolveGlobalReferences: resolveGlobalReferences,
                        sourceMap: sourceMap
                    );
                }
            }

            return;
        }
        if (
            (value is not JsonValue leaf) ||
            !leaf.TryGetValue(value: out string? text) ||
            (text is null)
        ) {
            // An expression held as IR is walked instruction by instruction, each one a site of its own.
            return;
        }

        string Pointer() => DocumentJsonPointer.Child(name: member, pointer: PointerOf(node: holder));

        switch (field.Role) {
            case WorldNameRole.Names:
                CheckRowName(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    name: text,
                    pointer: Pointer,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap
                );
                break;
            case WorldNameRole.Expression:
                CheckExpressionText(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    pointer: Pointer,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap,
                    text: text
                );
                break;
            case WorldNameRole.Key when text.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: RuleFacts.ExpressionKeyPrefix
            ):
                CheckExpressionText(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    pointer: Pointer,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap,
                    text: text[RuleFacts.ExpressionKeyPrefix.Length..]
                );
                break;
            case WorldNameRole.Binding:
                CheckBinding(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    pointer: Pointer,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap,
                    token: text
                );
                break;
            case WorldNameRole.Template:
                for (var index = 0; (index < text.Length); index++) {
                    if (text[index] != '{') {
                        continue;
                    }
                    if (((index + 1) < text.Length) && (text[(index + 1)] == '{')) {
                        index++;
                        continue;
                    }

                    var close = text.IndexOf(
                        startIndex: index,
                        value: '}'
                    );

                    if (close < 0) {
                        break;
                    }
                    CheckBinding(
                        catalog: catalog,
                        diagnostics: diagnostics,
                        pointer: Pointer,
                        resolveGlobalReferences: resolveGlobalReferences,
                        sourceMap: sourceMap,
                        token: text[(index + 1)..close]
                    );
                    index = close;
                }
                break;
        }
    }
    // A `state.<row>[.<key>]` token; anything else a binding admits (a literal, a host channel) names no row.
    private static void CheckBinding(string token, Func<string> pointer, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, bool resolveGlobalReferences) {
        if (!DocumentIdentifier.IsReference(value: token)) {
            return;
        }

        CheckRowName(
            catalog: catalog,
            diagnostics: diagnostics,
            name: QualifiedName.Parse(text: token[DocumentIdentifier.ReferencePrefix.Length..]).Head,
            pointer: pointer,
            resolveGlobalReferences: resolveGlobalReferences,
            sourceMap: sourceMap
        );
    }
    // Infix text is parsed by the grammar that will run it, so a function or a constant is never mistaken for a
    // row; text the grammar refuses is the engine's to report.
    private static void CheckExpressionText(string text, Func<string> pointer, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, bool resolveGlobalReferences) {
        if (ExpressionSpelling.TryParseVector(
            error: out _,
            text: text,
            token: out var operand
        )) {
            if (operand is VectorOperand.Cell cell) {
                CheckRowName(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    name: cell.Name.Spelling,
                    pointer: pointer,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap
                );
            }

            return;
        }
        if (!ExpressionSpelling.TryParse(
            error: out _,
            program: out var program,
            text: text
        )) {
            return;
        }
        foreach (var instructions in program.Subprograms.Select(selector: static subprogram => subprogram.Instructions).Prepend(element: program.Instructions)) {
            foreach (var instruction in instructions) {
                if ((instruction.Payload switch {
                    InstructionPayload.State state => state.Name.Spelling,
                    InstructionPayload.Fold fold => fold.Family,
                    _ => null,
                }) is { } name) {
                    CheckRowName(
                        catalog: catalog,
                        diagnostics: diagnostics,
                        name: name,
                        pointer: pointer,
                        resolveGlobalReferences: resolveGlobalReferences,
                        sourceMap: sourceMap
                    );
                }
            }
        }
    }
    private static void CheckRowName(string name, Func<string> pointer, ReferenceCatalog catalog, SourceMap? sourceMap, DiagnosticBag diagnostics, bool resolveGlobalReferences) {
        // No row name holds a dot, so a dotted name is a pool field written as text: `binding.field` reads a binding
        // in scope, and `pool[slot].field` reads the pool's own row.
        if ((QualifiedName.Parse(text: name) is { IsQualified: true, Head.Length: > 0 } dotted) && !IsSkippableName(name: name)) {
            if ((name.IndexOf(value: '[') is var open and > 0) && (open < dotted.Head.Length)) {
                CheckRowName(
                    catalog: catalog,
                    diagnostics: diagnostics,
                    name: name[..open],
                    pointer: pointer,
                    resolveGlobalReferences: resolveGlobalReferences,
                    sourceMap: sourceMap
                );
            }

            return;
        }
        // A family member selected live (`pile[$each]`, `pile[index[$each]]`) names its family's row; the rule compiler
        // resolves the index against the declared family (RuleCompiler.TryResolveLiveRow).
        if ((name.IndexOf(value: '[') is var bracket and > 0) && (name[^1] == ']') && !IsSkippableName(name: name)) {
            CheckRowName(
                catalog: catalog,
                diagnostics: diagnostics,
                name: name[..bracket],
                pointer: pointer,
                resolveGlobalReferences: resolveGlobalReferences,
                sourceMap: sourceMap
            );

            return;
        }
        if (IsSkippableName(name: name)) {
            // The channel-prefix typo check is purely local (a fixed known-prefix list, never the document's own
            // catalog), so it runs whether or not this document declares a basis.
            CheckChannelPrefixTypo(
                atPointer: pointer,
                diagnostics: diagnostics,
                name: name,
                sourceMap: sourceMap
            );

            return;
        }
        if (
            resolveGlobalReferences &&
            !catalog.State.Contains(item: name)
        ) {
            Report(
                code: PuckDiagnosticCodes.LintUnresolvedState,
                diagnostics: diagnostics,
                message: $"{DiagnosticText.Compose(problem: $"The state row '{name}' is not declared")}{DocumentNearestNames.Suggestion(candidates: catalog.State, name: name)} {DiagnosticText.Compose(problem: "Declare it in 'state.world', or check the spelling")}",
                pointer: pointer(),
                severity: DiagnosticSeverity.Warning,
                sourceMap: sourceMap
            );
        }
    }
    // The JSON pointer of a node in the tree being linted, from the path System.Text.Json renders for it.
    private static string PointerOf(JsonNode node) {
        var path = node.GetPath();
        var pointer = new StringBuilder(capacity: path.Length);
        var index = 1;

        while (index < path.Length) {
            if (path[index] == '.') {
                var end = path.IndexOfAny(
                    anyOf: ['.', '['],
                    startIndex: (index + 1)
                );

                end = ((end < 0)
                    ? path.Length
                    : end
                );
                _ = pointer.Append(value: '/').Append(
                    count: ((end - index) - 1),
                    startIndex: (index + 1),
                    value: path
                );
                index = end;

                continue;
            }

            var close = path.IndexOf(
                startIndex: index,
                value: ']'
            );
            var inner = path[(index + 1)..close];

            if (inner.StartsWith(value: '\'')) {
                close = path.IndexOf(
                    comparisonType: StringComparison.Ordinal,
                    startIndex: index,
                    value: "']"
                );
                inner = path[(index + 2)..close];
                close++;
            }
            _ = pointer.Append(value: '/').Append(value: inner);
            index = (close + 1);
        }

        return pointer.ToString();
    }
    // Reserved ($-prefixed) names are outside this pass's declared-row universe. A dotted "row.key" read already
    // resolves to its undotted row name by the time it reaches here — ExpressionSpelling splits it at parse time —
    // so it is checked like any other read, never skipped.
    private static bool IsSkippableName(string name) => ((name.Length == 0) || (name[0] == '$'));
    private static void CheckChannelPrefixTypo(string name, Func<string> atPointer, SourceMap? sourceMap, DiagnosticBag diagnostics) {
        if (
            (name.Length == 0) ||
            (name[0] != '$')
        ) {
            return;
        }
        var colon = name.IndexOf(value: ':');
        var prefix = ((colon >= 0)
            ? name[..colon]
            : name
        );

        if (Array.IndexOf(
            array: KnownChannelPrefixes,
            value: prefix
        ) >= 0) {
            return;
        }
        foreach (var known in KnownChannelPrefixes) {
            if (IsOneEditApart(
                a: prefix,
                b: known
            )) {
                Report(
                    code: PuckDiagnosticCodes.LintUnknownChannelPrefix,
                    diagnostics: diagnostics,
                    message: DiagnosticText.Compose(fix: $"Did you mean '{known}'?", problem: $"'{prefix}' is not a reserved-channel prefix"),
                    pointer: atPointer(),
                    severity: DiagnosticSeverity.Information,
                    sourceMap: sourceMap
                );
                return;
            }
        }
    }
    // Whether `a` and `b` differ by at most one character insertion, deletion, or substitution — deliberately
    // narrow (never the full corpus's own extension prefixes, e.g. $physics/$board/$upright, which sit far from
    // every RuleFacts prefix) so this stays a typo check, not a guess at what an extension might register.
    private static bool IsOneEditApart(string a, string b) {
        if (a == b) {
            return true;
        }
        if (Math.Abs(value: (a.Length - b.Length)) > 1) {
            return false;
        }
        if (a.Length < b.Length) {
            (a, b) = (b, a);
        }
        var sameLength = (a.Length == b.Length);
        var i = 0;
        var j = 0;
        var usedEdit = false;

        while (
            (i < a.Length) &&
            (j < b.Length)
        ) {
            if (a[i] == b[j]) {
                i++;
                j++;
                continue;
            }
            if (usedEdit) {
                return false;
            }
            usedEdit = true;
            i++;
            if (sameLength) {
                j++;
            }
        }
        return true;
    }
    // The map registers the nodes the emitter lowered, which are rarely the leaf field a finding names, so the
    // origin is the nearest enclosing node that carries one; a node lowered from an imported module reports against
    // that module's source.
    private static void Report(SourceMap? sourceMap, DiagnosticBag diagnostics, string pointer, string code, DiagnosticSeverity severity, string message) {
        var finding = new Diagnostic(Code: code, Message: message, Severity: ((severity == DiagnosticSeverity.Warning) ? DiagnosticSeverity.Warning : DiagnosticSeverity.Information), Span: SourceSpan.None);

        diagnostics.Report(diagnostic: (sourceMap?.Place(diagnostic: finding, jsonPointer: pointer) ?? finding));
    }
}
