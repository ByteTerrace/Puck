using Puck.State;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler.Embeddings;
using Puck.World.Transpiler.Vocabulary;

namespace Puck.World.Transpiler.Decompiler;

/// <summary>Decompiles canonical Puck JSON definitions back into declarative Puck authoring DSL (.puck).</summary>
public static partial class WorldDecompiler {
    /// <summary>Copies a JSON tree, dropping object members whose value is <see langword="null"/> so absent optional
    /// fields print as omitted rather than explicit <c>null</c> overrides.</summary>
    /// <param name="node">The JSON tree to strip nulls from.</param>
    /// <returns>The copied tree without null-valued object properties.</returns>
    public static JsonNode? WithoutNulls(JsonNode? node) => node switch {
        JsonObject obj => new JsonObject(properties: obj.Where(predicate: static member => (member.Value is not null)).Select(selector: static member => KeyValuePair.Create(key: member.Key, value: WithoutNulls(node: member.Value)))),
        JsonArray array => new JsonArray(items: [.. array.Select(selector: WithoutNulls)]),
        _ => node?.DeepClone(),
    };
    /// <summary>Prints one document value through the same expression printer used by full document decompilation.</summary>
    /// <param name="value">The replacement document value.</param>
    /// <param name="form">The vocabulary's spelling of the authored position.</param>
    /// <returns>The value's source expression.</returns>
    public static string DecompileValue(JsonNode? value, DocumentValueForm form = DocumentValueForm.Unclassified) {
        var text = FormatArgument(node: value, indentLevel: 0, form: form switch {
            DocumentValueForm.Name => WorldArgumentForm.Name,
            DocumentValueForm.Key => WorldArgumentForm.Key,
            DocumentValueForm.Expression => WorldArgumentForm.Expression,
            DocumentValueForm.Choice => WorldArgumentForm.Choice,
            DocumentValueForm.Text => WorldArgumentForm.Text,
            _ => WorldArgumentForm.Unclassified,
        });

        return PuckPrinter.PrintExpression(expression: PuckParser.ParseExpression(source: text));
    }
    /// <summary>Decompiles a JSON text string into formatted Puck source code.</summary>
    /// <param name="jsonText">The raw or canonical JSON text.</param>
    /// <param name="embeddings">Optional companion embedding lock file for resolving vector literals.</param>
    /// <returns>Clean, idiomatic Puck DSL source code.</returns>
    public static string Decompile(string jsonText, EmbeddingLock? embeddings = null) {
        ArgumentNullException.ThrowIfNull(jsonText);

        var node = JsonNode.Parse(jsonText);

        if (node is not JsonObject rootObj) {
            throw new ArgumentException(
                message: "Root JSON must be an object",
                paramName: nameof(jsonText)
            );
        }

        return Decompile(embeddings: embeddings, root: rootObj);
    }

    // Every section prints the document's own spelling of an expression. The finished text is respelled once as an
    // author writes it, outside its string literals and comments: a string argument of a document-form call holds
    // the document's spelling by definition.
    private static string Respell(string text) {
        var into = new StringBuilder(capacity: text.Length);
        var code = 0;

        void Flush(int end) {
            if (end > code) {
                into.Append(value: ExpressionSpelling.ToSourceDialect(text: text[code..end]));
            }
        }

        for (var index = 0; (index < text.Length); index++) {
            var end = SourceLexemes.End(offset: index, source: text);

            if (end <= index) {
                continue;
            }
            // A backquoted name is code: a reserved spelling inside one is respelled with the rest.
            if (text[index] != '`') {
                Flush(end: index);
                into.Append(value: text[index..end]);
                code = end;
            }
            index = (end - 1);
        }

        Flush(end: text.Length);

        return into.ToString();
    }

    // Whether the document being printed names a basis or imports. Its rows refine rows of the documents it
    // composes, so a member written at its default is an override that printing must keep.
    private static readonly AsyncLocal<bool> ComposesDocuments = new();

    /// <summary>Decompiles a root <see cref="JsonObject"/> into formatted Puck source code.</summary>
    /// <param name="root">The root JSON object representing the world definition.</param>
    /// <param name="embeddings">Optional companion embedding lock file for resolving vector literals.</param>
    /// <returns>Clean, idiomatic Puck DSL source code.</returns>
    /// <exception cref="WorldDecompileRefusedException">The document declares a name in the generated form that no
    /// construct the decompiler prints would generate.</exception>
    public static string Decompile(JsonObject root, EmbeddingLock? embeddings = null) {
        ArgumentNullException.ThrowIfNull(root);

        // 0. Header: the source is what a reader edits, so the file says which direction is authoritative. A
        // decompile BOOTSTRAPS a source from a document and is one-way -- `let`, `template` and `for` are a source
        // idea the JSON no longer carries, so re-running it over an edited source discards that work.
        var previous = ComposesDocuments.Value;

        ComposesDocuments.Value = ((root["basis"] is not null) || (root["imports"] is not null));
        try {
            return (Header + DecompileDocument(
                embeddings: embeddings,
                moduleBody: false,
                root: root
            ));
        } finally {
            ComposesDocuments.Value = previous;
        }
    }

    private const string Header = """
        // Bootstrapped from a Puck world document. The '.puck' source is canonical: edit it and
        // compile, never the '.world.json' beside it.
        //
        // Decompiling again would OVERWRITE this file and discard every 'let', 'template' and
        // 'for' in it, none of which the document carries.


        """;

    // A document's statements. A module body that a `world name = module()` declaration expands carries neither
    // `schema` nor `documentId`: the declaration writes both.
    private static string DecompileDocument(JsonObject root, EmbeddingLock? embeddings, bool moduleBody) {
        // Every section prints a reference from its colon spelling, so the copy printed from holds that spelling
        // where the document holds a call node.
        root = ((JsonObject)root.DeepClone());
        WorldChannelNodes.Raise(
            document: root,
            type: typeof(WorldDefinition)
        );

        if (moduleBody) {
            _ = root.Remove(propertyName: "documentId");

            if (root["schema"]?.GetValue<string>() == WorldDefinition.SchemaVersion) {
                _ = root.Remove(propertyName: "schema");
            }
        }

        var names = NamesToSweep(root: root);
        var sb = new StringBuilder();

        // 1. Headers: schema, basis, documentId
        if (
            root.TryGetPropertyValue(
            jsonNode: out var schemaNode,
            propertyName: "schema"
        ) &&
            (schemaNode is not null)
        ) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"schema: {FormatValue(
                    indentLevel: 0,
                    node: schemaNode
                )}"
            );
        }
        if (
            root.TryGetPropertyValue(
            jsonNode: out var basisNode,
            propertyName: "basis"
        ) &&
            (basisNode is not null)
        ) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"basis: {FormatValue(
                    indentLevel: 0,
                    node: basisNode
                )}"
            );
        }
        if (
            root.TryGetPropertyValue(
            jsonNode: out var docIdNode,
            propertyName: "documentId"
        )) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"documentId: {FormatValue(
                    indentLevel: 0,
                    node: docIdNode
                )}"
            );
        }

        var hasHeaders = (sb.Length > 0);

        // 2. Imports
        if (
            root.TryGetPropertyValue(
            jsonNode: out var importsNode,
            propertyName: "imports"
        ) &&
            (importsNode is JsonArray importsArr) &&
            (importsArr.Count > 0) &&
            !HoldsNull(levels: 1, node: importsArr)
        ) {
            if (hasHeaders) {
                sb.AppendLine();
            }
            foreach (var item in importsArr) {
                if (
                    (item is JsonObject importObj) &&
                    importObj.TryGetPropertyValue(
                    jsonNode: out var docPathNode,
                    propertyName: "document"
                )
                ) {
                    var docPath = (docPathNode?.ToString() ?? "");

                    sb.Append(CultureInfo.InvariantCulture, $"import {PuckStrings.Write(value: docPath)}");
                    if (importObj[WorldImport.AsMemberName] is { } alias) {
                        sb.Append(CultureInfo.InvariantCulture, $" as {alias}");
                    }
                    if (importObj[WorldImport.DefaultsMemberName] is JsonValue value &&
                        value.TryGetValue<bool>(out var defaults) && defaults) {
                        sb.Append(" defaults");
                    }
                    sb.AppendLine();
                }
            }
            hasHeaders = true;
        }

        // 3. Exports
        if (
            root.TryGetPropertyValue(
            jsonNode: out var exportsNode,
            propertyName: "exports"
        ) &&
            (exportsNode is JsonObject exportsObj) &&
            (exportsObj.Count > 0) &&
            !HoldsNull(levels: 1, node: exportsObj)
        ) {
            if (hasHeaders) {
                sb.AppendLine();
            }
            // Emit actions, bindings, reads
            EmitExportFacet(
                exportsObj: exportsObj,
                facetKey: "actions",
                keyword: "action",
                sb: sb
            );
            EmitExportFacet(
                exportsObj: exportsObj,
                facetKey: "bindings",
                keyword: "binding",
                sb: sb
            );
            EmitExportFacet(
                exportsObj: exportsObj,
                facetKey: "reads",
                keyword: "read",
                sb: sb
            );

            // Any other export facets
            foreach (var (k, v) in exportsObj) {
                if (
                    (k is not "actions" and not "bindings" and not "reads") &&
                    (v is JsonArray arr)
                ) {
                    EmitExportNames(
                        arr: arr,
                        keyword: k,
                        sb: sb
                    );
                }
            }
            hasHeaders = true;
        }

        // An imports list or exports object the document holds empty replaces what a basis brings, so it prints as the
        // field it is where no statement would carry it.
        foreach (var (rootKey, rootValue) in root) {
            if ((string.Equals(a: rootKey, b: "imports", comparisonType: StringComparison.Ordinal) && (rootValue is null or JsonArray { Count: 0 })) ||
                (string.Equals(a: rootKey, b: "exports", comparisonType: StringComparison.Ordinal) && (rootValue is null or JsonObject { Count: 0 }))) {
                if (hasHeaders) {
                    sb.AppendLine();
                }

                EmitField(
                    indentLevel: 0,
                    key: rootKey,
                    sb: sb,
                    value: rootValue
                );
                hasHeaders = true;
            }
        }

        // 4. Sections & Blocks
        var knownRootKeys = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase) {
            "schema", "basis", "documentId", "imports", "exports",
        };

        // A group and the rules it claims are one construct in source, so the claim is resolved once, before either
        // section prints, and a claimed rule never prints on its own.
        var groupedRules = new Dictionary<string, JsonObject>(comparer: StringComparer.Ordinal);
        var sugaredGroups = (
            (root["ruleGroups"] is JsonArray declaredGroups) &&
            (declaredGroups.Count > 0) &&
            CanSugarRuleGroups(
                claimed: out groupedRules,
                groups: declaredGroups,
                rules: (root["rules"] as JsonArray)
            )
        );

        RefuseUnprintedGeneratedNames(
            groupsPrintAsSugar: sugaredGroups,
            names: names,
            rulesPrintAsSugar: ((root["rules"] is JsonArray printedRules) && CanSugarRules(rules: printedRules))
        );

        foreach (var (key, value) in root) {
            if (knownRootKeys.Contains(item: key) && !(
                (key is "imports" or "exports") && (value is not null) && HoldsNull(node: new JsonObject { [key] = value.DeepClone() }, levels: 2)
            )) {
                continue;
            }
            if (sugaredGroups && string.Equals(
                a: key,
                b: "ruleGroups",
                comparisonType: StringComparison.OrdinalIgnoreCase
            )) {
                // Where the rules print as sugar, each group prints among them, where its members stand.
                if (
                    (root["rules"] is JsonArray sugaredRules) &&
                    CanSugarRules(rules: sugaredRules)
                ) {
                    continue;
                }
                if (sb.Length > 0) {
                    sb.AppendLine();
                }

                DecompileRuleGroupsBlock(
                    claimed: groupedRules,
                    groups: ((JsonArray)value!),
                    indentLevel: 0,
                    sb: sb
                );
                hasHeaders = true;

                continue;
            }

            if (sb.Length > 0) {
                sb.AppendLine();
            }

            // An explicit JSON null is a value a basis-merge document authored deliberately; dropping it would
            // change what the composed document says about that section.
            if (value is null) {
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"{PuckPrinter.PrintPropertyName(level: 0, name: key)}: null"
                );
                continue;
            }

            // A list the document holds empty prints as the field it is: no section's statements would carry it, and
            // dropping it would change what the document composes with.
            if (value is JsonArray { Count: 0 }) {
                EmitField(
                    indentLevel: 0,
                    key: key,
                    sb: sb,
                    value: value
                );
                continue;
            }

            // The table names which arm a root construct's section takes, read off the document key rather than
            // off a keyword the printer does not have. An arm whose guard does not hold prints as an ordinary
            // field, which is the fallback every row's description already names.
            var printed = (WorldConstructs.Table.RootArmWriting(documentKey: key) ?? WorldRootArm.Field) switch {
                WorldRootArm.Addons => TryDecompileAddons(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Materials => TryDecompileMaterials(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Patterns => TryDecompilePatterns(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Placements => TryDecompilePlacements(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Prototypes => TryDecompilePrototypes(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Rules => TryDecompileRules(
                    claimed: groupedRules,
                    groups: (sugaredGroups
                        ? (root["ruleGroups"] as JsonArray)
                        : null),
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Sets => TryDecompileCellSets(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Shapes => TryDecompileShapes(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.State => TryDecompileState(
                    embeddings: embeddings,
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Views => TryDecompileViews(
                    sb: sb,
                    value: value
                ),
                WorldRootArm.Cartridge => TryDecompileCartridge(
                    sb: sb,
                    value: value
                ),
                // A `ruleGroups` array is resolved with the rules it claims before either section prints, above;
                // unsugared, it prints as an ordinary field, which is also what `host` and the
                // compile-time layer take.
                WorldRootArm.CompileTime or WorldRootArm.Field or WorldRootArm.RuleGroups => false,
                // An arm added to the description with no printer here throws by name at the first document that
                // takes it, which is what `ConstructRootArmLawTests` drives one probe per root construct to reach.
                _ => throw new NotSupportedException(message: $"'{key}' takes a root arm this printer has no case for."),
            };

            if (!printed) {
                EmitField(
                    sb,
                    key,
                    value,
                    holder: typeof(WorldDefinition),
                    indentLevel: 0
                );
            }
        }

        return Respell(text: (sb.ToString().TrimEnd() + "\n"));
    }
    // One printer per root arm. Each answers whether it printed the section as its construct: a node whose shape
    // or sugar requirement does not hold prints as an ordinary field instead, which is the fallback the row's own
    // description names.
    private static bool TryDecompileCartridge(StringBuilder sb, JsonNode? value) {
        if (value is not JsonObject cartridge) {
            return false;
        }

        sb.AppendLine(value: "cartridge {");
        foreach (var (k, v) in cartridge) {
            if ((k == "hash") && (v is null)) {
                continue;
            }
            if (k == "hash") {
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"    {PuckPrinter.PrintPropertyName(level: 1, name: k)}: {FormatFieldArgument(context: null, form: WorldArgumentForm.Hash, indentLevel: 1, node: v)}"
                );
            } else {
                EmitField(sb: sb, key: k, value: v, indentLevel: 1);
            }
        }
        sb.AppendLine(value: "}");

        return true;
    }
    private static bool TryDecompileAddons(StringBuilder sb, JsonNode? value) {
        if ((value is not JsonArray addons) || HoldsNull(levels: 1, node: addons)) {
            return false;
        }
        DecompileNamedRows(sb: sb, keyword: "addon", rows: addons, holder: typeof(WorldAddonRow));

        return true;
    }
    private static bool TryDecompileCellSets(StringBuilder sb, JsonNode? value) {
        if (
            (value is not JsonArray sets) ||
            !CanSugarCellSets(sets: sets)
        ) {
            return false;
        }
        DecompileCellSetsBlock(
            indentLevel: 0,
            sb: sb,
            sets: sets
        );

        return true;
    }
    private static bool TryDecompileMaterials(StringBuilder sb, JsonNode? value) {
        if (value is not JsonArray materials) {
            return false;
        }
        DecompileNamedRows(sb: sb, keyword: "material", rows: materials);

        return true;
    }
    private static bool TryDecompilePatterns(StringBuilder sb, JsonNode? value) {
        if (
            (value is not JsonArray patterns) ||
            !CanSugarPatterns(patterns: patterns)
        ) {
            return false;
        }
        DecompilePatternsBlock(
            patterns: patterns,
            sb: sb
        );

        return true;
    }
    private static bool TryDecompilePlacements(StringBuilder sb, JsonNode? value) {
        if (
            (value is not JsonObject placements) ||
            HoldsNull(levels: 2, node: placements) ||
            !CanSugarPlacements(placements: placements)
        ) {
            return false;
        }
        DecompilePlacementsBlock(
            sb,
            placements,
            indentLevel: 0
        );

        return true;
    }
    private static bool TryDecompilePrototypes(StringBuilder sb, JsonNode? value) {
        if (
            (value is not JsonArray prototypes) ||
            !CanSugarPrototypes(prototypes: prototypes)
        ) {
            return false;
        }
        DecompilePrototypesBlock(
            sb,
            prototypes,
            indentLevel: 0
        );

        return true;
    }
    // A group prints where its first member stands among the rules, so a source that interleaves groups and rules
    // compiles back to the same rules array.
    private static bool TryDecompileRules(StringBuilder sb, JsonNode? value, IReadOnlyDictionary<string, JsonObject> claimed, JsonArray? groups) {
        if (
            (value is not JsonArray rules) ||
            !CanSugarRules(rules: rules)
        ) {
            return false;
        }
        if (groups is null) {
            DecompileRulesBlock(
                sb,
                Unclaimed(
                    claimed: claimed,
                    rules: rules
                ),
                indentLevel: 0
            );

            return true;
        }

        var groupOf = new Dictionary<string, JsonObject>(comparer: StringComparer.Ordinal);

        foreach (var item in groups) {
            if (
                (item is JsonObject group) &&
                (group["steps"] is JsonArray steps)
            ) {
                foreach (var step in steps) {
                    if ((step as JsonObject)?["rule"]?.ToString() is { } member) {
                        groupOf[member] = group;
                    }
                }
            }
        }

        var printed = new HashSet<JsonObject>(comparer: ReferenceEqualityComparer.Instance);
        var first = true;

        foreach (var item in rules) {
            if (item is not JsonObject rule) {
                continue;
            }

            var name = (rule["name"]?.ToString() ?? "");

            if (claimed.ContainsKey(key: name)) {
                if (
                    !groupOf.TryGetValue(key: name, value: out var group) ||
                    !printed.Add(item: group)
                ) {
                    continue;
                }
                if (!first) {
                    sb.AppendLine();
                }

                first = false;
                AppendRuleGroupBlock(
                    claimed: claimed,
                    group: group,
                    indentLevel: 0,
                    sb: sb
                );

                continue;
            }
            if (!first) {
                sb.AppendLine();
            }

            first = false;
            AppendRuleBlock(
                indentLevel: 0,
                rule: rule,
                sb: sb
            );
        }

        return true;
    }
    private static bool TryDecompileShapes(StringBuilder sb, JsonNode? value) {
        if (
            (value is not JsonArray shapes) ||
            (shapes.Count == 0) ||
            !CanSugarShapes(shapes: shapes)
        ) {
            return false;
        }
        DecompileShapesBlock(
            sb,
            shapes,
            indentLevel: 0
        );

        return true;
    }
    private static bool TryDecompileState(StringBuilder sb, JsonNode? value, EmbeddingLock? embeddings) {
        if (value is not JsonObject state) {
            return false;
        }
        DecompileStateBlock(
            embeddings: embeddings,
            indentLevel: 0,
            sb: sb,
            state: state
        );

        return true;
    }
    // Whether a node holds an explicit null in a member within `levels` containers (arrays do not count as a level). A
    // construct prints the members it names, so a null where it has no spelling for one would be dropped; the section
    // prints as the field it is instead, which keeps it.
    private static bool HoldsNull(JsonNode? node, int levels) {
        switch (node) {
            case JsonObject holder:
                foreach (var (_, member) in holder) {
                    if ((member is null) || ((levels > 1) && HoldsNull(levels: (levels - 1), node: member))) {
                        return true;
                    }
                }

                return false;
            case JsonArray items:
                foreach (var item in items) {
                    if (HoldsNull(levels: levels, node: item)) {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }
    // The nulls the views block has no spelling for: a section held null, a row without its name, and the seat rig's own
    // name, version and operations. Any other member prints as a property of its block, null included.
    private static bool HoldsUnprintedNull(JsonObject views) {
        if (HoldsNull(levels: 1, node: views)) {
            return true;
        }
        foreach (var key in ((ReadOnlySpan<string>)["graphs", "layouts", "post"])) {
            if ((views[key] is JsonArray rows) && rows.OfType<JsonObject>().Any(predicate: static row => (row.ContainsKey(propertyName: "name") && (row["name"] is null)))) {
                return true;
            }
        }
        if ((views["graphs"] is JsonArray graphs) && graphs.OfType<JsonObject>().Any(predicate: static row => (row.ContainsKey(propertyName: "parameters") && (row["parameters"] is null)))) {
            return true;
        }

        return ((views["seatRig"] is JsonObject rig) && ((rig.ContainsKey(propertyName: "name") && (rig["name"] is null)) || (rig.ContainsKey(propertyName: "version") && (rig["version"] is null)) || (rig.ContainsKey(propertyName: "operations") && (rig["operations"] is null))));
    }
    private static bool TryDecompileViews(StringBuilder sb, JsonNode? value) {
        if ((value is not JsonObject views) || HoldsUnprintedNull(views: views)) {
            return false;
        }
        DecompileViewsBlock(
            sb: sb,
            views: views
        );

        return true;
    }
    private static void EmitExportFacet(StringBuilder sb, JsonObject exportsObj, string facetKey, string keyword) {
        if (
            exportsObj.TryGetPropertyValue(
            jsonNode: out var node,
            propertyName: facetKey
        ) &&
            (node is JsonArray arr)
        ) {
            EmitExportNames(
                arr: arr,
                keyword: keyword,
                sb: sb
            );
        }
    }
    // An empty array still prints its facet keyword, with no names, so the facet's presence (as
    // opposed to its absence) survives the round trip.
    private static void EmitExportNames(StringBuilder sb, string keyword, JsonArray arr) {
        if (arr.Count == 0) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"export {keyword}"
            );
            return;
        }

        var names = string.Join(
            separator: ", ",
            values: arr.Select(selector: static n => PuckPrinter.PrintExportName(name: (n?.ToString() ?? "")))
        );

        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"export {keyword} {names}"
        );
    }
    private static void DecompileViewsBlock(StringBuilder sb, JsonObject views) {
        sb.AppendLine(value: "views {");

        var first = true;

        // Layouts
        if (
            views.TryGetPropertyValue(
            jsonNode: out var layoutsNode,
            propertyName: "layouts"
        ) &&
            (layoutsNode is JsonArray layoutsArr)
        ) {
            first = EmitEmptyViewsList(
                first: first,
                list: layoutsArr,
                name: "layouts",
                sb: sb
            );
            foreach (var layoutItem in layoutsArr) {
                if (layoutItem is JsonObject layoutObj) {
                    if (!first) {
                        sb.AppendLine();
                    }
                    first = false;

                    var name = (layoutObj.TryGetPropertyValue(
                        jsonNode: out var n,
                        propertyName: "name"
                    )
                        ? n?.ToString()
                        : null
                    );

                    DecompileNamedBlock(
                        sb,
                        "layout",
                        name,
                        layoutObj,
                        indentLevel: 1,
                        excludedKeys: ["name"]
                    );
                }
            }
        }

        // SeatControl
        if (
            views.TryGetPropertyValue(
            jsonNode: out var scNode,
            propertyName: "seatControl"
        ) &&
            (scNode is JsonObject scObj)
        ) {
            if (!first) {
                sb.AppendLine();
            }
            first = false;
            // Each member in the form the seat control's model gives it, so a closed word such as its yaw reference
            // prints bare.
            DecompileNamedBlock(
                sb,
                "seatControl",
                null,
                scObj,
                indentLevel: 1,
                holder: typeof(WorldSeatViewControl)
            );
        }

        // SeatRig
        if (
            views.TryGetPropertyValue(
            jsonNode: out var srNode,
            propertyName: "seatRig"
        ) &&
            (srNode is JsonObject srObj)
        ) {
            if (!first) {
                sb.AppendLine();
            }
            first = false;
            var name = (srObj.TryGetPropertyValue(
                jsonNode: out var n,
                propertyName: "name"
            )
                ? n?.ToString()
                : null
            );

            DecompileSeatRigBlock(
                sb,
                name,
                srObj,
                indentLevel: 1
            );
        }

        // Graph instances and post passes: each row prints as its named block, each member in the form its row's model
        // gives it, so a closed word such as a graph's tier prints bare.
        foreach (var (rowsKey, keyword, holder) in ((ReadOnlySpan<(string, string, Type)>)[("graphs", "graph", typeof(WorldViewGraph)), ("post", "post", typeof(WorldViewPostPass))])) {
            if (
                !views.TryGetPropertyValue(
                jsonNode: out var rowsNode,
                propertyName: rowsKey
            ) ||
                (rowsNode is not JsonArray rows)
            ) {
                continue;
            }

            first = EmitEmptyViewsList(
                first: first,
                list: rows,
                name: rowsKey,
                sb: sb
            );
            foreach (var row in rows) {
                if (row is JsonObject rowObj) {
                    if (!first) {
                        sb.AppendLine();
                    }
                    first = false;
                    var name = (rowObj.TryGetPropertyValue(
                        jsonNode: out var n,
                        propertyName: "name"
                    )
                        ? n?.ToString()
                        : null
                    );

                    DecompileNamedBlock(
                        sb,
                        keyword,
                        name,
                        rowObj,
                        indentLevel: 1,
                        excludedKeys: ["name"],
                        holder: holder
                    );
                }
            }
        }

        // Other views properties
        var handledViewsKeys = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase) {
            "layouts", "seatControl", "seatRig", "graphs", "post",
        };

        foreach (var (k, v) in views) {
            if (handledViewsKeys.Contains(item: k)) {
                continue;
            }
            if (!first) {
                sb.AppendLine();
            }
            first = false;
            EmitField(
                indentLevel: 1,
                key: k,
                sb: sb,
                value: v
            );
        }

        sb.AppendLine(value: "}");
    }
    // A present empty list prints as its own property: it replaces the imported rows where an absent one keeps them, and
    // no row would carry it. Returns the block's `first` flag after it.
    private static bool EmitEmptyViewsList(bool first, JsonArray list, string name, StringBuilder sb) {
        if (list.Count != 0) {
            return first;
        }
        if (!first) {
            sb.AppendLine();
        }
        EmitField(
            indentLevel: 1,
            key: name,
            sb: sb,
            value: list
        );

        return false;
    }
    private static void DecompileSeatRigBlock(StringBuilder sb, string? name, JsonObject srObj, int indentLevel) {
        var indent = new string(
            c: ' ',
            count: (indentLevel * 4)
        );

        if (name is not null) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{indent}seatRig {PuckStrings.Write(value: name)} {{"
            );
        } else {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{indent}seatRig {{"
            );
        }

        var innerIndent = new string(
            c: ' ',
            count: ((indentLevel + 1) * 4)
        );

        if (
            srObj.TryGetPropertyValue(
            jsonNode: out var verNode,
            propertyName: "version"
        ) &&
            (verNode is not null)
        ) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{innerIndent}version: {FormatValue(
                    indentLevel: (indentLevel + 1),
                    node: verNode
                )}"
            );
        }

        if (
            srObj.TryGetPropertyValue(
            jsonNode: out var opsNode,
            propertyName: "operations"
        ) &&
            (opsNode is JsonArray opsArr)
        ) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{innerIndent}operations ["
            );
            var opIndent = new string(
                c: ' ',
                count: ((indentLevel + 2) * 4)
            );

            foreach (var opItem in opsArr) {
                if (
                    (opItem is JsonObject opObj) &&
                    opObj.ContainsKey(propertyName: "$type")
                ) {
                    sb.AppendLine(
                        CultureInfo.InvariantCulture,
                        $"{opIndent}{FormatCallForm(
                            indentLevel: (indentLevel + 2),
                            obj: opObj
                        )}"
                    );
                } else {
                    sb.AppendLine(
                        CultureInfo.InvariantCulture,
                        $"{opIndent}{FormatValue(
                            indentLevel: (indentLevel + 2),
                            node: opItem
                        )}"
                    );
                }
            }
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{innerIndent}]"
            );
        }

        // Remaining properties
        foreach (var (k, v) in srObj) {
            if (k is "name" or "version" or "operations") {
                continue;
            }
            EmitField(
                indentLevel: (indentLevel + 1),
                key: k,
                sb: sb,
                value: v
            );
        }

        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"{indent}}}"
        );
    }
    private static void DecompileNamedRows(StringBuilder sb, string keyword, JsonArray rows, Type? holder = null) {
        foreach (var item in rows) {
            if (item is JsonObject row) {
                DecompileNamedBlock(
                    sb,
                    keyword,
                    row["name"]?.ToString(),
                    row,
                    indentLevel: 0,
                    excludedKeys: ["name"],
                    holder: holder
                );
                sb.AppendLine();
            }
        }
    }
    // Whether a value PRINTS as a container. Not the same question as whether it IS one: an object carrying a
    // `$type` discriminator prints as a call (`compare(left: …)`), which is leaf-shaped and keeps its colon.
    private static bool RendersAsContainer(JsonNode? value) => value switch {
        JsonArray => true,
        JsonObject obj => !PrintsAsCall(obj: obj),
        _ => false,
    };
    // An object carrying a `$type` discriminator prints as a call, unless the discriminator spells a compile-time
    // builtin (an envelope's `range`): the call would evaluate as the builtin wherever the position names no arm, so
    // the object stays a literal carrying its `$type`. A call prints its arguments named, which a positional-only builtin
    // (`any`, `all`) leaves to the arm of the same name.
    private static bool PrintsAsCall(JsonObject obj) => (
        (obj["$type"] is JsonValue typeVal) &&
        typeVal.TryGetValue<string>(value: out var typeName) &&
        (!DocumentBuiltins.Names.Contains(item: typeName) || (DocumentBuiltins.Collections.TryGetValue(key: typeName, value: out var builtin) && builtin.PositionalOnly))
    );
    // The separator a field writes before its value: none in front of a container, ": " in front of a leaf. The
    // colon is what tells a reader "this is a leaf", so it never appears in front of a '{' or a '['.
    // The rules no group claims, in document order. A group prints its own members inside its block.
    private static JsonArray Unclaimed(JsonArray rules, IReadOnlyDictionary<string, JsonObject> claimed) {
        if (claimed.Count == 0) {
            return rules;
        }

        var kept = new JsonArray();

        foreach (var item in rules) {
            if (
                (item is JsonObject rule) &&
                (rule["name"]?.ToString() is { } name) &&
                claimed.ContainsKey(key: name)
            ) {
                continue;
            }

            kept.AppendNode(item: item?.DeepClone());
        }

        return kept;
    }

    internal static string FieldSeparator(JsonNode? value) => (RendersAsContainer(value: value)
        ? " "
        : ": "
    );
    // One field, in the one spelling its value's shape calls for.
    internal static void EmitField(StringBuilder sb, string key, JsonNode? value, int indentLevel, Type? holder = null) {
        var position = ((holder is null) ? null : WorldCallArguments.MemberType(member: key, owner: holder));
        var form = ((holder is null) ? WorldArgumentForm.Unclassified : WorldCallArguments.Classify(member: key, owner: holder));
        // A null content pin carries no digest; its authored spelling is the absence of a pin.
        if ((form == WorldArgumentForm.Hash) && (value is null)) { return; }
        var indent = new string(
            c: ' ',
            count: (indentLevel * 4)
        );

        // A section holding only its rows prints as the array of them, its one spelling.
        if (
            (holder is not null) &&
            (value is JsonObject { Count: 1 } section) &&
            (section[WorldSectionRows.Member] is JsonArray rows) &&
            (WorldSectionRows.SectionOf(holder: holder, member: key) is { } sectionType)
        ) {
            position = WorldCallArguments.MemberType(member: WorldSectionRows.Member, owner: sectionType);
            form = WorldCallArguments.Classify(member: WorldSectionRows.Member, owner: sectionType);
            value = rows;
        }

        var text = PrintsAsText(form: form, node: value);

        if (
            !text &&
            (value is JsonObject obj) &&
            RendersAsContainer(value: value)
        ) {
            DecompileNamedBlock(
                sb,
                key,
                null,
                obj,
                indentLevel,
                holder: position
            );

            return;
        }

        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"{indent}{PuckPrinter.PrintPropertyName(level: indentLevel, name: key)}{(text ? ": " : FieldSeparator(value: value))}{FormatFieldArgument(
                context: position,
                form: form,
                indentLevel: indentLevel,
                node: value
            )}"
        );
    }

    private static void DecompileNamedBlock(
        StringBuilder sb,
        string identifier,
        string? name,
        JsonObject blockObj,
        int indentLevel,
        HashSet<string>? excludedKeys = null,
        Type? holder = null
    ) {
        var indent = new string(
            c: ' ',
            count: (indentLevel * 4)
        );

        if (name is not null) {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{indent}{identifier} {PuckStrings.Write(value: name)} {{"
            );
        } else {
            // With no name the block is a document member, whose key is spelled as a property's.
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{indent}{PuckPrinter.PrintPropertyName(level: indentLevel, name: identifier)} {{"
            );
        }

        var innerIndent = new string(
            c: ' ',
            count: ((indentLevel + 1) * 4)
        );

        foreach (var (k, v) in blockObj) {
            if (
                (excludedKeys is not null) &&
                excludedKeys.Contains(item: k)
            ) {
                continue;
            }
            if (
                string.Equals(a: identifier, b: "graph", comparisonType: StringComparison.Ordinal) &&
                string.Equals(a: k, b: "parameters", comparisonType: StringComparison.Ordinal) &&
                (v is JsonObject bound)
            ) {
                DecompileGraphParameters(indentLevel: (indentLevel + 1), parameters: bound, sb: sb);
                continue;
            }
            if (
                string.Equals(
                a: k,
                b: "shapes",
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) &&
                (v is JsonArray shapesArr) &&
                (shapesArr.Count > 0) &&
                CanSugarShapes(shapes: shapesArr)
            ) {
                DecompileShapesBlock(
                    indentLevel: (indentLevel + 1),
                    sb: sb,
                    shapes: shapesArr
                );
            } else {
                EmitField(
                    holder: holder,
                    indentLevel: (indentLevel + 1),
                    key: k,
                    sb: sb,
                    value: v
                );
            }
        }

        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"{indent}}}"
        );
    }
    // A graph row's parameters print one `parameter pass.member = value` statement a bound member, the one spelling
    // the lowering reads them in.
    private static void DecompileGraphParameters(StringBuilder sb, JsonObject parameters, int indentLevel) {
        var indent = new string(c: ' ', count: (indentLevel * 4));

        foreach (var (pass, members) in parameters) {
            foreach (var (member, value) in ((members as JsonObject) ?? [])) {
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"{indent}parameter {PuckPrinter.PrintName(name: pass)}.{PuckPrinter.PrintName(name: member)} = {FormatValue(indentLevel: indentLevel, node: value)}"
                );
            }
        }
    }
    // An optional minus sign, digits, and an optional fraction: no exponent, which the number grammar spells differently.
    private static bool IsPlainDecimal(string text) {
        var index = (text.StartsWith(value: '-') ? 1 : 0);
        var digits = 0;

        while ((index < text.Length) && char.IsAsciiDigit(c: text[index])) {
            ++index;
            ++digits;
        }
        if ((digits == 0) || (index == text.Length)) {
            return (digits > 0);
        }
        if (text[index++] != '.') {
            return false;
        }

        digits = 0;
        while ((index < text.Length) && char.IsAsciiDigit(c: text[index])) {
            ++index;
            ++digits;
        }

        return ((digits > 0) && (index == text.Length));
    }
    private static string FormatValue(JsonNode? node, int indentLevel, Type? context = null) {
        if (node is null) {
            return "null";
        }

        if (node is JsonValue val) {
            if (val.TryGetValue<bool>(value: out var b)) {
                return (b
                    ? "true"
                    : "false"
                );
            }
            // A number prints in the spelling the document holds it in when that is a plain decimal: `0.0` and `0` lower to
            // different values where a member is untyped, so the point is part of what the document says.
            if (val.GetValueKind() == System.Text.Json.JsonValueKind.Number) {
                var spelled = val.ToJsonString();

                if (IsPlainDecimal(text: spelled)) {
                    return spelled;
                }
            }
            if (val.TryGetValue<long>(value: out var l)) {
                return l.ToString(provider: CultureInfo.InvariantCulture);
            }
            if (val.TryGetValue<double>(value: out var d)) {
                return d.ToString(provider: CultureInfo.InvariantCulture);
            }
            if (val.TryGetValue<string>(value: out var s)) {
                return PuckStrings.Write(value: s);
            }
            return val.ToString();
        }

        if (node is JsonArray arr) {
            if (arr.Count == 0) {
                return "[]";
            }

            // If array of numbers or small primitives, format inline
            var isSmallPrimitive = arr.All(predicate: item => ((item is JsonValue jv) && !jv.TryGetValue<string>(value: out _)));

            if (
                isSmallPrimitive &&
                (arr.Count <= 4)
            ) {
                var items = string.Join(
                    separator: ", ",
                    values: arr.Select(selector: i => FormatValue(
                        context: context,
                        indentLevel: 0,
                        node: i
                    ))
                );

                return $"[{items}]";
            }

            var indent = new string(
                c: ' ',
                count: (indentLevel * 4)
            );
            var itemIndent = new string(
                c: ' ',
                count: ((indentLevel + 1) * 4)
            );
            var sb = new StringBuilder();

            sb.AppendLine(value: "[");
            for (var index = 0; index < arr.Count; index++) {
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"{itemIndent}{FormatValue(
                        context: context,
                        indentLevel: (indentLevel + 1),
                        node: arr[index]
                    )}{((index + 1) < arr.Count ? "," : "")}"
                );
            }
            sb.Append(
                CultureInfo.InvariantCulture,
                $"{indent}]"
            );
            return sb.ToString();
        }

        if (node is JsonObject obj) {
            if (obj.Count == 0) {
                return "{}";
            }

            // The call-form escape hatch (§7): any object carrying a `$type` discriminator prints as
            // `type(k: v, ...)` — the ActionPredicate/ActionEffect/StateTransform family and every extension arm
            // the DSL's dedicated sugar does not otherwise cover, wherever it appears in the document.
            if (PrintsAsCall(obj: obj)) {
                return FormatCallForm(
                    context: context,
                    indentLevel: indentLevel,
                    obj: obj
                );
            }

            var indent = new string(
                c: ' ',
                count: (indentLevel * 4)
            );
            var itemIndent = new string(
                c: ' ',
                count: ((indentLevel + 1) * 4)
            );
            var sb = new StringBuilder();

            sb.AppendLine(value: "{");
            foreach (var (k, v) in obj) {
                var memberForm = ((context is null) ? WorldArgumentForm.Unclassified : WorldCallArguments.Classify(member: k, owner: context));

                if ((memberForm == WorldArgumentForm.Hash) && (v is null)) { continue; }
                // An object literal follows the same one-spelling rule a block does: no colon in front of a
                // container. The literal grammar admits `key { }` and `key [ ]` directly.
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"{itemIndent}{PuckPrinter.PrintPropertyName(level: (indentLevel + 1), name: k)}{(PrintsAsText(form: memberForm, node: v) ? ": " : FieldSeparator(value: v))}{FormatFieldArgument(
                        context: ((context is null) ? null : WorldCallArguments.MemberType(member: k, owner: context)),
                        form: memberForm,
                        indentLevel: (indentLevel + 1),
                        node: v
                    )}"
                );
            }
            sb.Append(
                CultureInfo.InvariantCulture,
                $"{indent}}}"
            );
            return sb.ToString();
        }

        return node.ToString();
    }
    // The universal call-form printer: `type(k: v, ...)`, always with NAMED arguments (never positional — the
    // emitter's positional heuristics only exist for `orbit`/`fov`, so a named spelling is the only one guaranteed
    // to round-trip any `$type` object). Recurses through `FormatValue` for nested arguments, so a `$type` object
    // nested inside another call's argument prints as a nested call too.
    private static string FormatCallForm(JsonObject obj, int indentLevel, Type? context = null) {
        var type = (obj["$type"]?.ToString() ?? "");
        var args = new List<string>();
        var arm = WorldCallArguments.ArmType(baseType: context, discriminator: type);

        foreach (var (k, v) in obj) {
            var argForm = ((arm is null) ? WorldArgumentForm.Unclassified : WorldCallArguments.Classify(member: k, owner: arm));

            if ((argForm == WorldArgumentForm.Hash) && (v is null)) { continue; }
            if (string.Equals(
                a: k,
                b: "$type",
                comparisonType: StringComparison.Ordinal
            )) {
                continue;
            }
            // A name in a `fromState` position is a row's; a rule's local reads as one only through an expression, which
            // compiles back to the same local reference.
            if ((k == "fromState") && (obj["fromKey"] is null) && (v is not null)) {
                var source = (((v is JsonValue spelled) && spelled.TryGetValue<string>(value: out var spelling))
                    ? StateChannelRef.Parse(spelling: spelling)
                    : StateChannelRefJsonConverter.FromNode(node: v));

                if (source.Call?.Channel == "local") {
                    args.Add(item: $"expression: {source.Spelling}");
                    continue;
                }
            }
            args.Add(item: $"{k}: {FormatFieldArgument(
                context: ((arm is null) ? null : WorldCallArguments.MemberType(member: k, owner: arm)),
                form: argForm,
                indentLevel: indentLevel,
                node: v
            )}");
        }
        return $"{((type == "not") ? "`not`" : type)}({string.Join(
            separator: ", ",
            values: args
        )})";
    }
    // An expression program prints as its infix text where the model says the member holds an expression, which is
    // where a source's bare text lowers back to the program; anywhere else it prints as the object it is.
    private static bool PrintsAsText(JsonNode? node, WorldArgumentForm form) =>
        (form == WorldArgumentForm.Expression) && (PrintableExpression(node: node) is not null);

    // Use the explicit program when binding the infix spelling would change it, for example by evaluating a
    // closed call during compilation.
    private static string? PrintableExpression(JsonNode? node) =>
        (node is JsonObject { } program) && (program["instructions"] is JsonArray) &&
        (WorldExpressionJson.SourceText(node: node) is { Length: > 0 } text) &&
        ExpressionSpelling.TryParseSyntax(text: text, atoms: [], syntax: out _, error: out _) &&
        JsonNode.DeepEquals(node1: node, node2: WorldExpressionJson.Node(text: BindSourceOperand(text: text)))
            ? text
            : null;
    // An argument is printed in its one spelling: a name, a key, an expression and a closed word bare, text quoted.
    // The bare forms print the document's spelling and the finished text is respelled with the rest of the source;
    // a key is the exception, since its document spelling reads as an operand anywhere outside brackets.
    private static string FormatFieldArgument(JsonNode? node, WorldArgumentForm form, int indentLevel, Type? context = null) {
        if ((form == WorldArgumentForm.Hash) && (node is JsonValue value) && value.TryGetValue<string>(value: out var hash)) {
            if ((hash == "auto") || Puck.Assets.AssetContentHash.TryParse(hash: out _, text: hash)) { return "auto"; }
            if (Puck.Assets.ContentPin.TryParseHex(hex: hash, pin: out var pin)) { return PuckStrings.Write(value: pin.ToString()); }
        }
        return FormatArgument(context: context, form: form, indentLevel: indentLevel, node: node);
    }
    private static string FormatArgument(JsonNode? node, WorldArgumentForm form, int indentLevel, Type? context = null) {
        if ((form == WorldArgumentForm.Expression) && (PrintableExpression(node: node) is { } text)) {
            return text;
        }
        if ((node is JsonObject reference) && (form == WorldArgumentForm.Name) &&
            ((reference["field"] is not null) || (reference["channel"] is not null))) {
            return DocumentLowering.BareSpelling(form: DocumentValueForm.Name, written: StateChannelRefJsonConverter.FromNode(node: reference).Spelling);
        }
        if ((node is JsonArray array) && (form is WorldArgumentForm.Name or WorldArgumentForm.Choice or WorldArgumentForm.Key or WorldArgumentForm.Expression) &&
            array.All(predicate: item => ((item is JsonValue) || PrintsAsText(node: item, form: form)))) {
            return $"[{string.Join(
                separator: ", ",
                values: array.Select(selector: item => FormatArgument(context: context, form: form, indentLevel: indentLevel, node: item))
            )}]";
        }
        if ((node is JsonValue value) && value.TryGetValue<string>(value: out var written) && (written.Length > 0)) {
            switch (form) {
                case WorldArgumentForm.Name:
                    if ((context == typeof(StateChannelRef)) && (StateChannelRef.Parse(spelling: written) is { Call: not null } stateReference) &&
                        ExpressionSpelling.TryPrintSource(program: new ExpressionProgram(Instructions: [Instruction.Operand(name: stateReference)]), text: out var spelling)) {
                        return spelling;
                    }
                    return DocumentLowering.BareSpelling(form: DocumentValueForm.Name, written: written);
                case WorldArgumentForm.Expression:
                    return ((ExpressionSpelling.TryParse(error: out _, program: out var expression, text: written) &&
                        ExpressionSpelling.TryPrintSource(program: expression, text: out var source)) ? source : written);
                case WorldArgumentForm.Choice:
                    return written;
                case WorldArgumentForm.Key:
                    return DocumentLowering.BareSpelling(form: DocumentValueForm.Key, written: written);
            }
        }

        return FormatValue(
            context: context,
            indentLevel: indentLevel,
            node: node
        );
    }
}
