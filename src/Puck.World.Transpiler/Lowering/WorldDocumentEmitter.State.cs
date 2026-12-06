using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Units;
using Puck.World.Transpiler.Vocabulary;

namespace Puck.World.Transpiler.Lowering;

// `state { world { table/slot/row declarations } }` (the concise-authoring surface over StateRow) — see
// src/Puck.World.Transpiler/README.md's syntax-contract section for the exact grammar, lowering, and refusals.
public static partial class WorldDocumentEmitter {
    // The cell kinds, read straight off Puck.State.CellKind rather than a construct member's admitted-word list.
    private static readonly HashSet<string> AdmittedRowKinds = [.. Enum.GetNames<CellKind>()];

    // The type a record field's `: Type` names: a cell kind (`Fixed`), or else an enum, whose cells are Int ordinals.
    private static (string Kind, string? Enum) AnnotatedKind(string annotation) =>
        (AdmittedRowKinds.Contains(item: annotation) ? (annotation, null) : ("Int", annotation));
    // Resolves `: Type` on a row declaration when `Type` names a compile-time text binding (such as a template's
    // `kind` parameter) rather than a declared enum or record.
    private static (string Kind, string? Enum) ResolveDeclarationAnnotation(string kind, string? enumName, DocumentScope scope) {
        if (
            (kind.Length == 0) &&
            (enumName is not null) &&
            !GetOrCreateEnums(scope: scope).ContainsKey(key: enumName) &&
            !GetOrCreateRecords(scope: scope).ContainsKey(key: enumName) &&
            scope.TryReadBinding(fieldKey: null, name: enumName, value: out var bound) &&
            (bound is JsonValue value) &&
            value.TryGetValue<string>(value: out var text) &&
            (text.Length > 0)
        ) {
            return AnnotatedKind(annotation: text);
        }

        return (kind, enumName);
    }

    private static bool LowerStateSectionBlock(BlockNode block, JsonObject parent, DocumentScope scope) {
        if (parent["state"] is not JsonObject stateObj) {
            stateObj = [];
            parent["state"] = stateObj;
        }

        var statePointer = DocumentJsonPointer.Child(name: "state", pointer: scope.CurrentPointer);
        var oldPointer = scope.CurrentPointer;

        scope.SourceMap?.Register(
            jsonPointer: statePointer,
            span: block.Span
        );

        var expanded = ExpandBlockCached(
            block: block,
            expander: static (stmts, s) => DocumentLowering.ExpandBody(statements: stmts, scope: s, inRuleBody: false),
            scope: scope
        );

        // Pre-pass: Lower spaces block first so that world block can reference declared spaces
        foreach (var (stmt, stmtScope) in expanded) {
            if (stmt is BlockNode { Identifier: "spaces", Name: null, Target: null } spacesBlock) {
                using var origin = stmtScope.EnterOrigin();

                ValidateAndLowerSpacesBlock(
                    block: spacesBlock,
                    scope: stmtScope,
                    stateObj: stateObj,
                    statePointer: statePointer
                );
            }
        }

        foreach (var (stmt, stmtScope) in expanded) {
            using var origin = stmtScope.EnterOrigin();

            if (stmt is BlockNode { Identifier: "spaces", Name: null, Target: null }) {
                continue;
            }

            if (stmt is BlockNode { Identifier: "world", Name: null, Target: null } worldBlock) {
                LowerStateWorldBlock(
                    block: worldBlock,
                    scope: stmtScope,
                    stateObj: stateObj,
                    statePointer: statePointer
                );

                continue;
            }

            if (stmt is RecordDeclarationNode recordNode) {
                var records = ((stateObj["records"] as JsonArray) ?? new JsonArray());

                stateObj["records"] = records;
                records.Add(item: LowerRecordDeclaration(declaration: recordNode, pointer: DocumentJsonPointer.Child(index: records.Count, pointer: DocumentJsonPointer.Child(name: "records", pointer: statePointer)), scope: stmtScope, state: stateObj));
                continue;
            }

            if (stmt is StatePoolDeclarationNode poolNode) {
                var pools = ((stateObj["pools"] as JsonArray) ?? new JsonArray());

                stateObj["pools"] = pools;
                stmtScope.SourceMap?.Register(jsonPointer: DocumentJsonPointer.Child(index: pools.Count, pointer: DocumentJsonPointer.Child(name: "pools", pointer: statePointer)), span: poolNode.Span);
                pools.Add(item: LowerPoolDeclaration(declaration: poolNode, scope: stmtScope));
                continue;
            }
            if (stmt is StatePairPoolDeclarationNode pairPoolNode) {
                var pairPools = ((stateObj["pairPools"] as JsonArray) ?? new JsonArray());

                stateObj["pairPools"] = pairPools;
                stmtScope.SourceMap?.Register(jsonPointer: DocumentJsonPointer.Child(index: pairPools.Count, pointer: DocumentJsonPointer.Child(name: "pairPools", pointer: statePointer)), span: pairPoolNode.Span);
                pairPools.Add(item: LowerPairPoolDeclaration(declaration: pairPoolNode, scope: stmtScope));
                continue;
            }

            var rowsBefore = ((stateObj["world"] as JsonArray)?.Count ?? 0);

            stmtScope.CurrentPointer = statePointer;
            ProcessStatement(
                scope: stmtScope,
                statement: stmt,
                target: stateObj
            );

            // The array form composes with declaration blocks as a second writing of any section does: its rows append,
            // and a row name stays unique across every writing of `state.world` in this scope.
            if ((stmt is PropertyNode { Name: "world" } prop) && (stateObj["world"] is JsonArray written)) {
                var seenNames = StateWorldNames(scope: stmtScope);

                for (var index = rowsBefore; (index < written.Count); index++) {
                    if ((written[index] is JsonObject { } row) && (row["name"] is JsonValue rowName) &&
                        rowName.TryGetValue<string>(value: out var name) && !seenNames.Add(item: name)) {
                        stmtScope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationDuplicateName,
                            message: $"'state.world' declares row '{name}' more than once",
                            span: prop.Span
                        );
                    }
                }
            }
        }

        CanonicalizeFixedCells(world: (stateObj["world"] as JsonArray));
        scope.CurrentPointer = oldPointer;

        return true;
    }
    // A Fixed row's values are decimal text in the document (StateRowJsonConverter.RequireFixed), so a row written as an
    // object (`{ kind: "Fixed", value: v }`, `cells [{ key: "start", value: start }]`) takes a number, as a `table`
    // declaration does, written as the decimal text it denotes. Text that does not parse is left for the converter to refuse.
    private static void CanonicalizeFixedCells(JsonArray? world) {
        foreach (var row in (world ?? [])) {
            if ((row is not JsonObject { } rowObject) || (rowObject["kind"] is not JsonValue kind) ||
                (kind.GetValueKind() != System.Text.Json.JsonValueKind.String) || (kind.GetValue<string>() != nameof(CellKind.Fixed))) {
                continue;
            }
            AsDecimalText(holder: rowObject);
            foreach (var cell in ((rowObject["cells"] as JsonArray) ?? [])) {
                if (cell is JsonObject { } cellObject) {
                    AsDecimalText(holder: cellObject);
                }
            }
        }

        static void AsDecimalText(JsonObject holder) {
            if ((holder["value"] is JsonValue number) && (number.GetValueKind() == System.Text.Json.JsonValueKind.Number) &&
                Puck.Maths.FixedQ4816.TryParse(s: number.ToJsonString(), provider: System.Globalization.CultureInfo.InvariantCulture, result: out _)) {
                holder["value"] = number.ToJsonString();
            }
        }
    }
    // The row names every writing of `state.world` in this scope has declared, array form and declaration blocks alike.
    private static HashSet<string> StateWorldNames(DocumentScope scope) {
        if (scope.Annotations.TryGetValue(key: "StateWorldNames", value: out var declared) && (declared is HashSet<string> names)) {
            return names;
        }

        names = new HashSet<string>(comparer: StringComparer.Ordinal);
        scope.Annotations["StateWorldNames"] = names;

        return names;
    }
    private static IEnumerable<(StatementNode Statement, DocumentScope Scope)> ExpandStateWorld(BlockNode block, DocumentScope scope) {
        var expanded = ExpandBlockCached(
            block: block,
            expander: static (stmts, s) => DocumentLowering.ExpandBody(statements: stmts, scope: s, inRuleBody: false),
            scope: scope
        );

        foreach (var (stmt, stmtScope) in expanded) {
            if (stmt is StateTableDeclarationNode or StateSlotDeclarationNode or StatePileDeclarationNode or StateGridDeclarationNode) {
                foreach (var member in ExpandFamily(declaration: DocumentLowering.ResolveDeclarationName(scope: stmtScope, statement: stmt), scope: stmtScope)) {
                    yield return member;
                }
                continue;
            }
            yield return (stmt, stmtScope);
        }
    }
    private static void LowerStateWorldBlock(BlockNode block, JsonObject stateObj, DocumentScope scope, string statePointer) {
        // Authoring is judged per scope: rows a `use` stamped here were authored by that module, so a block written
        // beside them appends to them rather than authoring the section twice. Declaration blocks and the array form
        // compose as every other section written twice does (a template's block beside the document's own appends to
        // it), and a row name is unique across all of them.
        var seenNames = StateWorldNames(scope: scope);
        JsonArray worldArr;

        if (stateObj["world"] is JsonArray existingArr) {
            worldArr = existingArr;
        } else {
            worldArr = [];
            stateObj["world"] = worldArr;
        }

        var worldPointer = DocumentJsonPointer.Child(name: "world", pointer: statePointer);

        scope.SourceMap?.Register(
            jsonPointer: worldPointer,
            span: block.Span
        );

        var pendingReferences = new List<PendingStateReference>();
        var totalVectorBytes = 0L;

        foreach (var (stmt, rowScope) in ExpandStateWorld(
            block: block,
            scope: scope
        )) {
            using var origin = rowScope.EnterOrigin();
            // A template that declares rows over an enum carries the enum beside them, so a call of it here declares
            // the enum as one written in the state block does.
            if (stmt is EnumDeclarationNode enumNode) {
                EnsureEnumRegistered(enumNode: enumNode, scope: rowScope);

                continue;
            }

            JsonObject? companionRow = null;
            var latticesBefore = ((stateObj["lattices"] as JsonArray)?.Count ?? 0);
            var rowObj = (stmt switch {
                StateTableDeclarationNode table => LowerStateTableDeclaration(
                    companionRow: out companionRow,
                    scope: rowScope,
                    table: table,
                    totalVectorBytes: ref totalVectorBytes
                ),
                StateSlotDeclarationNode slot => LowerStateSlotDeclaration(
                    scope: rowScope,
                    slot: slot,
                    totalVectorBytes: ref totalVectorBytes
                ),
                StatePileDeclarationNode pile => LowerStatePileDeclaration(
                    pending: pendingReferences,
                    pile: pile,
                    scope: rowScope
                ),
                StateGridDeclarationNode grid => LowerStateGridDeclaration(
                    grid: grid,
                    pending: pendingReferences,
                    scope: rowScope,
                    stateObj: stateObj
                ),
                BlockNode { Identifier: "row", Name: null, Target: null } rowBlock => LowerBlockToObject(
                    block: rowBlock,
                    scope: rowScope
                ),
                _ => null,
            });

            if (rowObj is null) {
                ReportUnrecognizedSectionStatement(
                    admitted: "'table', 'slot', 'pile', 'grid', and 'row' declarations",
                    scope: rowScope,
                    section: "state.world",
                    stmt: stmt
                );

                continue;
            }

            if (
                (rowObj["name"] is JsonValue nameVal) &&
                nameVal.TryGetValue<string>(value: out var name) &&
                !seenNames.Add(item: name)
            ) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationDuplicateName,
                    message: $"'state.world' declares row '{name}' more than once",
                    span: stmt.Span
                );
            }

            var rowIdx = worldArr.Count;

            rowScope.SourceMap?.Register(
                jsonPointer: DocumentJsonPointer.Child(index: rowIdx, pointer: worldPointer),
                span: stmt.Span
            );
            worldArr.AppendNode(item: rowObj);
            ResolveRowEnum(
                pointer: DocumentJsonPointer.Child(index: rowIdx, pointer: worldPointer),
                row: rowObj,
                scope: rowScope,
                state: stateObj,
                statement: stmt
            );

            // A grid also declares the lattice its board lies over, authored by the same declaration.
            if (((stateObj["lattices"] as JsonArray)?.Count is { } latticesAfter) && (latticesAfter > latticesBefore)) {
                rowScope.SourceMap?.Register(
                    jsonPointer: DocumentJsonPointer.Child(index: latticesBefore, pointer: DocumentJsonPointer.Child(name: "lattices", pointer: statePointer)),
                    span: stmt.Span
                );
            }

            if (companionRow is not null) {
                if ((companionRow["name"]?.ToString() is { } compName) && !seenNames.Add(item: compName)) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbedsInvalid,
                        message: $"Companion vector table name '{compName}' collides with an existing row name.",
                        span: stmt.Span
                    );
                } else {
                    var compIdx = worldArr.Count;

                    rowScope.SourceMap?.Register(
                        jsonPointer: DocumentJsonPointer.Child(index: compIdx, pointer: worldPointer),
                        span: stmt.Span
                    );
                    worldArr.AppendNode(item: companionRow);
                }
            }
        }

        ValidateStateCrossReferences(
            pending: pendingReferences,
            scope: scope,
            worldArr: worldArr
        );
    }
    private static JsonObject LowerStateTableDeclaration(
        StateTableDeclarationNode table,
        DocumentScope scope,
        ref long totalVectorBytes,
        out JsonObject? companionRow
    ) {
        companionRow = null;

        table = (StateTableDeclarationNode)StateRowKinds.Canonical(table);
        var (resolvedTableKind, resolvedTableEnum) = ResolveDeclarationAnnotation(kind: table.Kind, enumName: table.Enum, scope: scope);
        if ((resolvedTableKind != table.Kind) || (resolvedTableEnum != table.Enum)) {
            table = table with { Kind = resolvedTableKind, Enum = resolvedTableEnum };
        }
        var written = DocumentLowering.ExpandCellBody(body: table.Cells, scope: scope).ToList();
        var initial = ((table.Initializer is { } initializer)
            ? InitializerCells(initializer: initializer, rowName: table.Name, scope: scope)
            : []);

        if (table.Kind.Length == 0) {
            table = table with { Kind = (table.Enum is null ? InferTableKind(initial: initial, scope: scope, table: table, written: written) : "Int") };
        }
        ValidateStateRowName(
            kind: "table",
            name: table.Name,
            scope: scope,
            span: table.Span
        );
        ValidateStateKind(
            kind: table.Kind,
            rowName: table.Name,
            scope: scope,
            span: table.Span
        );

        var rowObj = new JsonObject {
            ["name"] = table.Name,
            ["kind"] = table.Kind,
        };

        if (table.Enum is { } tableEnum) {
            rowObj["enum"] = tableEnum;
        }

        var state = WorldDocumentView.Member(name: "state", scope: scope);

        var (spaceName, spaceInfo) = ResolveVectorSpace(
            declarationKind: "row",
            kind: table.Kind,
            missingDeclContext: "table",
            modifiers: table.Modifiers,
            name: table.Name,
            state: state,
            rowObj: rowObj,
            scope: scope,
            span: table.Span
        );

        var cellsArr = new JsonArray();
        var seenKeys = new HashSet<string>(comparer: StringComparer.Ordinal);
        var outer = scope;

        foreach (var (cell, cellScope) in written) {
            // Each cell's value and modifiers lower in the scope its body's loops and lets left it; the row's own
            // modifiers below lower in the declaration's.
            scope = cellScope;
            if (!seenKeys.Add(item: cell.Key)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationDuplicateName,
                    message: $"table '{table.Name}' declares cell '{cell.Key}' more than once",
                    span: cell.Span
                );
            }
            if (cell.Key.StartsWith(value: '$')) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationReservedKey,
                    message: $"table '{table.Name}' cell key '{cell.Key}' carries the reserved '$' prefix — reserved keys are engine-minted",
                    span: cell.Span
                );
            }

            var cellObj = new JsonObject { ["key"] = cell.Key };

            if (table.Kind == "Vector") {
                cellObj["value"] = LowerVectorCellValue(
                    context: $"table '{table.Name}' cell '{cell.Key}'",
                    expr: cell.Value,
                    scope: scope,
                    spaceName: (spaceName ?? "")
                );
            } else {
                cellObj["value"] = LowerStateScalarValue(
                    context: $"table '{table.Name}' cell '{cell.Key}'",
                    expr: cell.Value,
                    kind: table.Kind,
                    scope: scope
                );
            }

            ApplyStateCellModifiers(
                cellKey: cell.Key,
                cellObj: cellObj,
                cellSpan: cell.Span,
                kind: table.Kind,
                modifiers: cell.Modifiers,
                rowName: table.Name,
                scope: scope
            );

            cellsArr.AppendNode(item: cellObj);
        }

        scope = outer;
        foreach (var (key, value, source, sourceScope, ownExpression) in initial) {
            if (key.StartsWith(value: '$')) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationReservedKey,
                    message: $"table '{table.Name}' cell key '{key}' carries the reserved '$' prefix — reserved keys are engine-minted",
                    span: table.Span
                );
            }
            cellsArr.AppendNode(item: new JsonObject {
                ["key"] = key,
                ["value"] = (table.Kind == "Vector" ? value?.DeepClone() : LowerResolvedStateScalar(
                    context: $"table '{table.Name}' cell '{key}'",
                    expr: source,
                    kind: table.Kind,
                    scope: sourceScope,
                    // An element written as its own expression lands in the row's kind as the cell written there would.
                    value: (ownExpression ? KindedValue(expr: source, kind: table.Kind, scope: sourceScope) : value)
                )),
            });
        }

        if (cellsArr.Count > 0) {
            rowObj["cells"] = cellsArr;
        }

        ApplyStateRowModifiers(
            authoredCellCount: cellsArr.Count,
            keyword: "table",
            kind: table.Kind,
            modifiers: table.Modifiers,
            rowName: table.Name,
            rowObj: rowObj,
            scope: scope
        );

        if (
            (rowObj["capacity"] is JsonValue capVal) &&
            capVal.TryGetValue<int>(value: out var capacity) &&
            (capacity < cellsArr.Count)
        ) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationCapacityTooSmall,
                message: $"table '{table.Name}' declares capacity {capacity} smaller than its {cellsArr.Count} authored cells",
                span: table.Span
            );
        }

        // Cells, a capacity, an explicit domain, or a phase trait already establish a non-slot row; only a table
        // with none of them needs its domain spelled, or it would be read back as a slot.
        if (
            (cellsArr.Count == 0) &&
            !rowObj.ContainsKey(propertyName: "capacity") &&
            !rowObj.ContainsKey(propertyName: "domain") &&
            !rowObj.ContainsKey(propertyName: "phase")
        ) {
            rowObj["domain"] = new JsonObject { ["$type"] = "keys" };
        }

        if ((table.Kind == "Vector") && spaceInfo.HasValue) {
            int? capInt = (((rowObj["capacity"] is JsonValue cv) && cv.TryGetValue<int>(value: out var ci)) ? ci : null);

            ValidateVectorCeilings(table.Name, capInt, cellsArr.Count, spaceInfo.Value.Dimensions, scope, table.Span, ref totalVectorBytes);
        }

        if (table.Kind == "Text") {
            var embedsMod = table.Modifiers.FirstOrDefault(predicate: m => string.Equals(a: m.Name, b: "embeds", comparisonType: StringComparison.OrdinalIgnoreCase));

            if (embedsMod is not null) {
                companionRow = CreateEmbedsCompanionRow(embedsMod: embedsMod, scope: scope, state: state, textRowObj: rowObj, textCells: written, totalVectorBytes: ref totalVectorBytes);
            }
        }

        return rowObj;
    }
    // One cell of a table's `= value`: its key and value, and the expression it came from with the scope that
    // expression is written in. `Written` marks an element written as its own expression (DocumentLowering
    // .WrittenElements), which a row of a numeric kind folds in that kind; any other cell's source is the whole
    // initializer, and its value is the one the initializer evaluated to.
    private readonly record struct InitialCell(string Key, JsonNode? Value, ExpressionNode Source, DocumentScope SourceScope, bool Written);
    // A table's `= value`: an array keys its elements 0, 1, ... in order, and an object keys each member by its name, so
    // a computed object (a `let`, a `with`, a builtin's result) writes its keys as they stand. Any other value is
    // refused where it is written, never dropped.
    private static List<InitialCell> InitializerCells(ExpressionNode initializer, string rowName, DocumentScope scope) {
        var cells = new List<InitialCell>();
        var lowered = DocumentLowering.LowerValue(expr: initializer, scope: scope);
        var elements = (((lowered is JsonArray or JsonObject) && (DocumentLowering.WrittenElements(expr: initializer, scope: scope) is { } traced)) ? traced : null);

        switch (lowered) {
            case JsonArray values:
                for (var index = 0; (index < values.Count); index++) {
                    var key = index.ToString(provider: System.Globalization.CultureInfo.InvariantCulture);

                    cells.Add(item: ((elements?.Count == values.Count)
                        ? new InitialCell(Key: key, Source: elements[index].Expression, SourceScope: elements[index].Scope, Value: values[index], Written: true)
                        : new InitialCell(Key: key, Source: initializer, SourceScope: scope, Value: values[index], Written: false)));
                }

                break;
            case JsonObject members:
                foreach (var (key, value) in members) {
                    cells.Add(item: ((elements?.FirstOrDefault(predicate: element => (element.Key == key)) is { Expression: not null } element)
                        ? new InitialCell(Key: key, Source: element.Expression, SourceScope: element.Scope, Value: value, Written: true)
                        : new InitialCell(Key: key, Source: initializer, SourceScope: scope, Value: value, Written: false)));
                }

                break;
            default:
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                    message: DiagnosticText.Compose(
                        example: "'table scores = [0, 0, 0]' or 'table prices = { apple: 2, pear: 3 }'",
                        fix: "Write an array, keyed 0, 1, ... in order, or an object, keyed by its members",
                        problem: $"table '{rowName}' is initialized with a value that is neither an array nor an object"
                    ),
                    span: initializer.Span
                );

                break;
        }

        return cells;
    }
    private static JsonObject LowerStateSlotDeclaration(
        StateSlotDeclarationNode slot,
        DocumentScope scope,
        ref long totalVectorBytes
    ) {
        slot = (StateSlotDeclarationNode)StateRowKinds.Canonical(slot);
        var (resolvedSlotKind, resolvedSlotEnum) = ResolveDeclarationAnnotation(kind: slot.Kind, enumName: slot.Enum, scope: scope);
        if ((resolvedSlotKind != slot.Kind) || (resolvedSlotEnum != slot.Enum)) {
            slot = slot with { Kind = resolvedSlotKind, Enum = resolvedSlotEnum };
        }
        if (slot.Kind.Length == 0) {
            slot = slot with { Kind = (slot.Enum is null ? InferSlotKind(scope: scope, slot: slot) : "Int") };
        }
        ValidateStateRowName(
            kind: "slot",
            name: slot.Name,
            scope: scope,
            span: slot.Span
        );
        ValidateStateKind(
            kind: slot.Kind,
            rowName: slot.Name,
            scope: scope,
            span: slot.Span
        );

        var rowObj = new JsonObject {
            ["name"] = slot.Name,
            ["kind"] = slot.Kind,
        };

        if (slot.Enum is { } slotEnum) {
            rowObj["enum"] = slotEnum;
        }

        var state = WorldDocumentView.Member(name: "state", scope: scope);

        var (spaceName, spaceInfo) = ResolveVectorSpace(
            declarationKind: "slot",
            kind: slot.Kind,
            missingDeclContext: "slot",
            modifiers: slot.Modifiers,
            name: slot.Name,
            state: state,
            rowObj: rowObj,
            scope: scope,
            span: slot.Span
        );

        if (slot.Value is { } value) {
            if (slot.Kind == "Vector") {
                rowObj["value"] = LowerVectorCellValue(
                    context: $"slot '{slot.Name}'",
                    expr: value,
                    scope: scope,
                    spaceName: (spaceName ?? "")
                );
            } else {
                rowObj["value"] = LowerStateScalarValue(
                    context: $"slot '{slot.Name}'",
                    expr: value,
                    kind: slot.Kind,
                    scope: scope
                );
            }
        }

        ApplyStateRowModifiers(
            keyword: "slot",
            kind: slot.Kind,
            modifiers: slot.Modifiers,
            rowName: slot.Name,
            rowObj: rowObj,
            scope: scope
        );

        if ((slot.Kind == "Vector") && spaceInfo.HasValue) {
            ValidateVectorCeilings(slot.Name, capacity: 1, cellCount: 1, spaceInfo.Value.Dimensions, scope, slot.Span, ref totalVectorBytes);
        }

        return rowObj;
    }

    // A cross-row reference a `pile`/`grid` declaration cannot resolve at its own point in `state.world` — the
    // referenced row may be declared earlier or later in the same block. Collected while lowering each declaration
    // and settled once by `ValidateStateCrossReferences` after every row in the block has its own JSON object, so
    // reference order never matters.
    private enum PendingStateReferenceKind {
        PileTokenDomain,
        GridPositions,
        GridInverse,
    }
    private sealed record PendingStateReference(PendingStateReferenceKind Kind, SourceSpan Span, string OwnRowName, string RowName, string? SecondaryRowName = null, int? Capacity = null);

    private static JsonObject LowerStatePileDeclaration(StatePileDeclarationNode pile, DocumentScope scope, List<PendingStateReference> pending) {
        pile = pile with { TokenRow = DocumentLowering.ResolveRowReference(expression: pile.TokenRowExpression, scope: scope, written: pile.TokenRow), TokenRowExpression = null };
        ValidateStateRowName(
            kind: "pile",
            name: pile.Name,
            scope: scope,
            span: pile.Span
        );

        var rowObj = new JsonObject {
            ["name"] = pile.Name,
            ["kind"] = nameof(Puck.State.CellKind.Bool),
            ["domain"] = new JsonObject { ["$type"] = "keysOf", ["row"] = pile.TokenRow, ["ordered"] = true },
        };

        var cellsArr = new JsonArray();
        var seenKeys = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var token in pile.Tokens) {
            if (!seenKeys.Add(item: token.Key)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationDuplicateToken,
                    message: $"pile '{pile.Name}' declares token '{token.Key}' more than once",
                    span: token.Span
                );

                continue;
            }
            if (token.Key.StartsWith(value: '$')) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationReservedKey,
                    message: $"pile '{pile.Name}' token '{token.Key}' carries the reserved '$' prefix — reserved keys are engine-minted",
                    span: token.Span
                );
            }

            cellsArr.Add(item: new JsonObject { ["key"] = token.Key, ["value"] = true });
        }

        if (pile.Initializer is not null) {
            var initVal = DocumentLowering.LowerValue(expr: pile.Initializer, scope: scope);

            if (initVal is not JsonArray) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                    message: DiagnosticText.Compose(
                        example: "'pile deck of cards = map(range(0, 52), k => $\"{k}\")'",
                        fix: "Write an array of the token keys the pile starts with, first at the bottom",
                        problem: $"pile '{pile.Name}' is initialized with a value that is not an array"
                    ),
                    span: pile.Initializer.Span
                );
            }
            if (initVal is JsonArray initArr) {
                foreach (var item in initArr) {
                    var key = (item?.ToString() ?? string.Empty);

                    if (!seenKeys.Add(item: key)) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationDuplicateToken,
                            message: $"pile '{pile.Name}' declares token '{key}' more than once",
                            span: pile.Span
                        );

                        continue;
                    }

                    if (key.StartsWith(value: '$')) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationReservedKey,
                            message: $"pile '{pile.Name}' token '{key}' carries the reserved '$' prefix — reserved keys are engine-minted",
                            span: pile.Initializer.Span
                        );
                    }

                    cellsArr.Add(item: new JsonObject { ["key"] = key, ["value"] = true });
                }
            }
        }

        // A pile's body is its cells, so an empty body lowers to an empty cells array rather than none.
        rowObj["cells"] = cellsArr;

        ApplyStateRowModifiers(
            authoredCellCount: cellsArr.Count,
            keyword: "pile",
            kind: nameof(Puck.State.CellKind.Bool),
            modifiers: pile.Modifiers,
            rowName: pile.Name,
            rowObj: rowObj,
            scope: scope
        );

        var capacity = (((rowObj["capacity"] is JsonValue capVal) && capVal.TryGetValue<int>(value: out var cap))
            ? ((int?)cap)
            : null
        );

        if (
            (capacity is { } declaredCapacity) &&
            (declaredCapacity < cellsArr.Count)
        ) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationCapacityTooSmall,
                message: $"pile '{pile.Name}' declares capacity {declaredCapacity} smaller than its {cellsArr.Count} authored tokens",
                span: pile.Span
            );
        }

        pending.Add(item: new PendingStateReference(
            Capacity: capacity,
            Kind: PendingStateReferenceKind.PileTokenDomain,
            OwnRowName: pile.Name,
            RowName: pile.TokenRow,
            Span: pile.Span
        ));

        return rowObj;
    }

    private static JsonObject LowerStateGridDeclaration(StateGridDeclarationNode grid, DocumentScope scope, JsonObject stateObj, List<PendingStateReference> pending) {
        var (resolvedGridKind, resolvedGridEnum) = ResolveDeclarationAnnotation(kind: grid.Kind, enumName: grid.Enum, scope: scope);
        if ((resolvedGridKind != grid.Kind) || (resolvedGridEnum != grid.Enum)) {
            grid = grid with { Kind = resolvedGridKind, Enum = resolvedGridEnum };
        }
        var written = DocumentLowering.ExpandCellBody(body: grid.Cells, scope: scope).ToList();

        if (grid.Kind.Length == 0) {
            grid = grid with { Kind = (grid.Enum is null ? InferGridKind(grid: grid, scope: scope, written: written) : "Int") };
        }
        ValidateStateRowName(
            kind: "grid",
            name: grid.Name,
            scope: scope,
            span: grid.Span
        );

        if (grid.Kind is not ("Int" or "Bool")) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationKindNotAdmitted,
                message: $"'grid {grid.Name}' names kind '{grid.Kind}' — a grid admits only Int or Bool cells",
                span: grid.Span
            );
        }

        var width = 0L;
        var depth = 0L;
        var sawDimensions = false;
        var wrap = "None";
        var cellSize = 1.0;
        var originX = 0.0;
        var originY = 0.0;
        var originZ = 0.0;
        var band = 0.0;
        var emptyValue = 0L;
        string? positionsRow = null;
        var positionsSpan = grid.Span;
        string? inverseTokens = null;
        string? inverseCodes = null;
        var inverseSpan = grid.Span;
        var sawWrap = false;
        var sawCellSize = false;
        var sawOrigin = false;
        var sawBand = false;
        var sawEmpty = false;
        var sawPositions = false;
        var sawInverse = false;
        var sawBounds = false;
        var rowObj = new JsonObject {
            ["name"] = grid.Name,
            ["kind"] = grid.Kind,
        };

        if (grid.Enum is { } gridEnum) {
            rowObj["enum"] = gridEnum;
        }

        var gridWrapChoices = Constructs(scope: scope).TryGet(construct: out var gridConstruct, enclosing: "world", keyword: "grid") &&
            gridConstruct!.TryGetMember(member: out var wrapMember, name: "wrap")
            ? wrapMember!.Choices
            : [];
        var sharedModifiers = new List<StateModifierNode>();

        foreach (var modifier in grid.Modifiers) {
            switch (modifier.Name) {
                case "dimensions":
                    if (sawDimensions) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawDimensions = true;

                    ExpressionNode? widthExpr = null;
                    ExpressionNode? depthExpr = null;

                    foreach (var arg in modifier.Arguments) {
                        switch (arg.Name) {
                            case "width":
                                widthExpr = arg.Value;
                                break;
                            case "depth":
                                depthExpr = arg.Value;
                                break;
                            default:
                                scope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                                    message: $"'dimensions' on 'grid {grid.Name}' admits only 'width' and 'depth' — not '{(arg.Name ?? "a positional argument")}'",
                                    span: arg.Span
                                );

                                break;
                        }
                    }
                    if (
                        (widthExpr is null) ||
                        !TryResolveStatePositiveWholeNumber(
                        expr: widthExpr,
                        scope: scope,
                        value: out width
                    )
                    ) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'dimensions' on 'grid {grid.Name}' requires a positive whole-number 'width'",
                            span: modifier.Span
                        );
                    }
                    if (
                        (depthExpr is null) ||
                        !TryResolveStatePositiveWholeNumber(
                        expr: depthExpr,
                        scope: scope,
                        value: out depth
                    )
                    ) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'dimensions' on 'grid {grid.Name}' requires a positive whole-number 'depth'",
                            span: modifier.Span
                        );
                    }

                    break;
                case "wrap":
                    if (sawWrap) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawWrap = true;

                    if (
                        (modifier.Arguments.Count == 1) &&
                        (modifier.Arguments[0].Name is null) &&
                        (modifier.Arguments[0].Value is IdentifierExpressionNode { Name: { } wrapName }) &&
                        gridWrapChoices.Contains(value: wrapName, comparer: StringComparer.Ordinal)
                    ) {
                        wrap = wrapName;
                    } else {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'wrap' on 'grid {grid.Name}' takes one of 'None', 'X', 'Y', or 'Both'",
                            span: modifier.Span
                        );
                    }

                    break;
                case "cellSize":
                    if (sawCellSize) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawCellSize = true;

                    if (
                        (modifier.Arguments.Count != 1) ||
                        (modifier.Arguments[0].Name is not null) ||
                        !TryResolveStateLength(
                        expr: modifier.Arguments[0].Value,
                        fieldKey: "cellSize",
                        scope: scope,
                        value: out cellSize
                    ) ||
                        (cellSize <= 0.0)
                    ) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'cellSize' on 'grid {grid.Name}' takes one positive number",
                            span: modifier.Span
                        );
                    }

                    break;
                case "origin":
                    if (sawOrigin) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawOrigin = true;

                    if (
                        (modifier.Arguments.Count != 3) ||
                        modifier.Arguments.Any(predicate: a => (a.Name is not null)) ||
                        !TryResolveStateLength(
                        expr: modifier.Arguments[0].Value,
                        fieldKey: "origin",
                        scope: scope,
                        value: out originX
                    ) ||
                        !TryResolveStateLength(
                        expr: modifier.Arguments[1].Value,
                        fieldKey: "origin",
                        scope: scope,
                        value: out originY
                    ) ||
                        !TryResolveStateLength(
                        expr: modifier.Arguments[2].Value,
                        fieldKey: "origin",
                        scope: scope,
                        value: out originZ
                    )
                    ) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'origin' on 'grid {grid.Name}' takes exactly three numbers (x, y, z)",
                            span: modifier.Span
                        );
                    }

                    break;
                case "band":
                    if (sawBand) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawBand = true;

                    if (
                        (modifier.Arguments.Count != 1) ||
                        (modifier.Arguments[0].Name is not null) ||
                        !TryResolveStateLength(
                        expr: modifier.Arguments[0].Value,
                        fieldKey: "band",
                        scope: scope,
                        value: out band
                    )
                    ) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'band' on 'grid {grid.Name}' takes one number",
                            span: modifier.Span
                        );
                    }

                    break;
                case "empty":
                    if (sawEmpty) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawEmpty = true;

                    if (
                        (modifier.Arguments.Count == 1) &&
                        (modifier.Arguments[0].Name is null)
                    ) {
                        emptyValue = LowerStateBoardEmptyValue(
                            context: $"'grid {grid.Name}' empty",
                            expr: modifier.Arguments[0].Value,
                            kind: grid.Kind,
                            scope: scope
                        );
                    } else {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'empty' on 'grid {grid.Name}' takes one value of the grid's own kind",
                            span: modifier.Span
                        );
                    }

                    break;
                case "positions":
                    if (sawPositions) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawPositions = true;

                    if (
                        (modifier.Arguments.Count == 1) &&
                        (modifier.Arguments[0].Name is null) &&
                        (ResolveRowArgument(expr: modifier.Arguments[0].Value, scope: scope) is { Length: > 0 } positionsName)
                    ) {
                        positionsRow = positionsName;
                        positionsSpan = modifier.Span;
                    } else {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'positions' on 'grid {grid.Name}' takes one row name",
                            span: modifier.Span
                        );
                    }

                    break;
                case "inverse":
                    if (sawInverse) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }

                    sawInverse = true;
                    inverseSpan = modifier.Span;

                    foreach (var arg in modifier.Arguments) {
                        switch (arg.Name) {
                            case "tokens" when (ResolveRowArgument(expr: arg.Value, scope: scope) is { Length: > 0 } tokensName):
                                inverseTokens = tokensName;
                                break;
                            case "codes" when (ResolveRowArgument(expr: arg.Value, scope: scope) is { Length: > 0 } codesName):
                                inverseCodes = codesName;
                                break;
                            default:
                                scope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                                    message: $"'inverse' on 'grid {grid.Name}' admits only row-name arguments 'tokens' and 'codes'",
                                    span: arg.Span
                                );

                                break;
                        }
                    }
                    if (
                        (inverseTokens is null) ||
                        (inverseCodes is null)
                    ) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                            message: $"'inverse' on 'grid {grid.Name}' requires both 'tokens' and 'codes'",
                            span: modifier.Span
                        );
                    }

                    break;
                case "bounds":
                    if (sawBounds) {
                        ReportGridModifierRepeated(
                            grid: grid,
                            modifier: modifier,
                            scope: scope
                        );

                        break;
                    }
                    if (!AdmitsKind(
                        enclosing: "world",
                        keyword: "grid",
                        kind: grid.Kind,
                        member: "bounds",
                        position: WorldMemberPosition.Modifier,
                        scope: scope
                    )) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                            message: $"'bounds' is only legal where the row's kind is {KindList(kinds: AdmittedKindsOf(
                                enclosing: "world",
                                keyword: "grid",
                                member: "bounds",
                                position: WorldMemberPosition.Modifier,
                                scope: scope
                            ))} — 'grid {grid.Name}' is {grid.Kind}",
                            span: modifier.Span
                        );

                        break;
                    }

                    sawBounds = true;

                    LowerStateBoundsModifier(
                        kind: grid.Kind,
                        modifier: modifier,
                        rowName: grid.Name,
                        rowObj: rowObj,
                        scope: scope
                    );

                    break;
                default:
                    sharedModifiers.Add(item: modifier);

                    break;
            }
        }

        if (sharedModifiers.Count > 0) {
            ApplyStateRowModifiers(
                keyword: "grid",
                kind: grid.Kind,
                modifiers: sharedModifiers,
                rowName: grid.Name,
                rowObj: rowObj,
                scope: scope
            );
        }

        if (!sawDimensions) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                message: $"'grid {grid.Name}' requires 'dimensions(width:, depth:)'",
                span: grid.Span
            );
        }

        var domainObj = new JsonObject { ["$type"] = "cellsOf", ["topology"] = grid.Name };

        if (emptyValue != 0L) {
            domainObj["empty"] = JsonValue.Create(value: emptyValue);
        }

        rowObj["domain"] = domainObj;

        var cellsArr = new JsonArray();
        var seenKeys = new HashSet<string>(comparer: StringComparer.Ordinal);
        var cellCeiling = (((width > 0) && (depth > 0))
            ? (width * depth)
            : long.MaxValue);

        foreach (var (cell, cellScope) in written) {
            if (!seenKeys.Add(item: cell.Key)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationDuplicateToken,
                    message: $"grid '{grid.Name}' declares cell '{cell.Key}' more than once",
                    span: cell.Span
                );

                continue;
            }
            if (
                !long.TryParse(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                result: out var ordinal,
                s: cell.Key,
                style: System.Globalization.NumberStyles.Integer
            ) ||
                (ordinal < 0) ||
                (ordinal >= cellCeiling)
            ) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInvalidCellReference,
                    message: $"grid '{grid.Name}' cell '{cell.Key}' is not a whole-number topology cell ordinal inside 0..{(cellCeiling - 1)}",
                    span: cell.Span
                );

                continue;
            }
            if (cell.Modifiers.Count > 0) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                    message: $"grid '{grid.Name}' cell '{cell.Key}' admits no modifier — a board cell is a literal value",
                    span: cell.Modifiers[0].Span
                );
            }

            cellsArr.Add(item: new JsonObject {
                ["key"] = cell.Key,
                ["value"] = LowerStateScalarValue(
                    context: $"grid '{grid.Name}' cell '{cell.Key}'",
                    expr: cell.Value,
                    kind: grid.Kind,
                    scope: cellScope
                ),
            });
        }

        if (cellsArr.Count > 0) {
            if (sawInverse) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInverseWithAuthoredCells,
                    message: $"grid '{grid.Name}' combines 'inverse(...)' with an authored cell body — a derived board's cells come from its tokens/codes rows alone",
                    span: grid.Span
                );
            } else {
                rowObj["cells"] = cellsArr;
            }
        }

        if (sawInverse && (inverseTokens is not null) && (inverseCodes is not null)) {
            rowObj["inverse"] = new JsonObject { ["tokens"] = inverseTokens, ["codes"] = inverseCodes };

            pending.Add(item: new PendingStateReference(
                Kind: PendingStateReferenceKind.GridInverse,
                OwnRowName: grid.Name,
                RowName: inverseTokens,
                SecondaryRowName: inverseCodes,
                Span: inverseSpan
            ));
        }
        if (sawPositions && (positionsRow is not null)) {
            pending.Add(item: new PendingStateReference(
                Kind: PendingStateReferenceKind.GridPositions,
                OwnRowName: grid.Name,
                RowName: positionsRow,
                Span: positionsSpan
            ));
        }

        var lattices = ((stateObj["lattices"] as JsonArray) ?? ((JsonArray)(stateObj["lattices"] = new JsonArray())));
        var duplicateTopology = false;

        foreach (var existingTopology in lattices) {
            if (
                (existingTopology is JsonObject existingObj) &&
                (existingObj["name"] is JsonValue existingNameVal) &&
                existingNameVal.TryGetValue<string>(value: out var existingName) &&
                (existingName == grid.Name)
            ) {
                duplicateTopology = true;

                break;
            }
        }

        if (duplicateTopology) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationDuplicateTopologyName,
                message: $"'state.lattices' already declares a topology named '{grid.Name}'",
                span: grid.Span
            );
        } else {
            var topologyObj = new JsonObject {
                ["$type"] = "grid",
                ["name"] = grid.Name,
                ["origin"] = new JsonArray { CreateNumberNode(value: originX), CreateNumberNode(value: originY), CreateNumberNode(value: originZ) },
                ["cellSize"] = JsonValue.Create(value: cellSize),
                ["width"] = JsonValue.Create(value: width),
                ["depth"] = JsonValue.Create(value: depth),
            };

            if (wrap != "None") {
                topologyObj["wrap"] = wrap;
            }
            if (band != 0.0) {
                topologyObj["band"] = JsonValue.Create(value: band);
            }

            lattices.Add(item: topologyObj);
        }

        return rowObj;
    }
    // A board's `domain.empty` is a raw `long` on the wire (`StateDomain.CellsOf.Empty`) regardless of the row's
    // own `Kind` — unlike a cell's own `value`, it carries no hand-rolled per-kind spelling, so a Bool grid's
    // `true`/`false` literal still lowers to the numeric 1/0 the field's C# type requires.
    private static long LowerStateBoardEmptyValue(ExpressionNode expr, string context, string kind, DocumentScope scope) {
        var literal = ResolveStateLiteral(
            expr: expr,
            scope: scope
        );

        if (
            (kind == "Bool") &&
            (literal is LiteralExpressionNode { Unit: null, Value: bool b })
        ) {
            return (b ? 1L : 0L);
        }
        if (literal is LiteralExpressionNode { Unit: null, Value: long l }) {
            return l;
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
            message: $"{context} must be {((kind == "Bool") ? DocumentValueKind.Boolean : DocumentValueKind.WholeNumber).Words()} for a {kind} grid",
            span: expr.Span
        );

        return 0L;
    }
    // Declared as `JsonNode` (not the `JsonValue?` `JsonValue.Create` itself returns) so a `new JsonArray { ... }`
    // collection initializer resolves to `JsonArray.Add(JsonNode?)` rather than its generic `Add<T>(T)` overload —
    // an exact-type generic match otherwise wins overload resolution over the non-generic one, and that overload
    // carries the trim/AOT warnings `Puck.World.Transpiler`'s Native AOT-compatible LSP build treats as errors.
    private static JsonNode CreateNumberNode(double value) => JsonValue.Create(value: value)!;
    // A row names the enum its cells are drawn from after its name, so `enum(...)` is refused with that spelling by
    // every declaration that reads modifiers.
    private static string EnumModifierRefusal(string keyword, string rowName) =>
        $"'enum' is not a modifier — a row names the enum its cells are drawn from after its name, as a record field does: '{keyword} {rowName}: Enum'";
    private static void ReportGridModifierRepeated(StateGridDeclarationNode grid, StateModifierNode modifier, DocumentScope scope) {
        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationBehaviorConflict,
            message: $"'grid {grid.Name}' declares '{modifier.Name}' more than once",
            span: modifier.Span
        );
    }
    private static bool TryResolveStatePositiveWholeNumber(ExpressionNode expr, DocumentScope scope, out long value) {
        if (
            TryResolveStateWholeNumber(
            expr: expr,
            scope: scope,
            value: out value
        ) &&
            (value > 0)
        ) {
            return true;
        }

        value = 0;

        return false;
    }
    private static bool TryResolveStateWholeNumber(ExpressionNode expr, DocumentScope scope, out long value) {
        var literal = ResolveStateLiteral(
            expr: expr,
            scope: scope
        );

        switch (literal) {
            case LiteralExpressionNode { Unit: null, Value: long l }:
                value = l;

                return true;
            case LiteralExpressionNode { Unit: null, Value: ulong ul } when (ul <= long.MaxValue):
                value = ((long)ul);

                return true;
            default:
                value = 0;

                return false;
        }
    }
    private static string? ResolveRowArgument(ExpressionNode expr, DocumentScope scope) => expr switch {
        IdentifierExpressionNode { Name: { Length: > 0 } written } => DocumentLowering.ResolveRowReference(expression: null, scope: scope, written: written),
        _ => ResolveNameArgument(expr: expr, scope: scope),
    };
    private static bool TryResolveStateLength(ExpressionNode expr, string fieldKey, DocumentScope scope, out double value) {
        var lowered = DocumentLowering.AtDestination(
            destination: FieldUnit.Meters,
            lower: static state => DocumentLowering.LowerValue(expr: state.expr, fieldKey: state.fieldKey, scope: state.scope),
            state: (expr, fieldKey, scope)
        );

        return DocumentLowering.TryReadNumber(node: lowered, number: out value);
    }
    // A pile's `of` and a grid's `positions`/`inverse` name another `state.world` row that may be declared earlier
    // or later in the same block — settled once every row has its own JSON object, so declaration order never
    // matters. Mutates the referenced row's own object in place for `positions` (adding `valuesFrom`); a grid's
    // own `inverse` member is already set at its declaration site and is only checked, not written, here.
    private static void ValidateStateRowName(string kind, string name, DocumentScope scope, SourceSpan span) {
        if (name.StartsWith(value: '$')) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationReservedKey,
                message: $"{kind} name '{name}' carries the reserved '$' prefix — reserved row names are engine-minted",
                span: span
            );
        }
    }
    private static void ValidateStateKind(string kind, string rowName, DocumentScope scope, SourceSpan span) {
        if (!AdmittedRowKinds.Contains(item: kind)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.UnknownKindAnnotation,
                message: $"'{rowName}' names an unrecognized kind '{kind}' — expected {string.Join(
                    separator: ", ",
                    values: AdmittedRowKinds.Order(comparer: StringComparer.Ordinal)
                )}",
                span: span
            );
        }
    }
    private static void ApplyStateCellModifiers(
        JsonObject cellObj,
        IReadOnlyList<StateModifierNode> modifiers,
        string kind,
        string rowName,
        string cellKey,
        SourceSpan cellSpan,
        DocumentScope scope
    ) {
        if (modifiers.Count == 0) {
            return;
        }

        _ = Constructs(scope: scope).TryGet(construct: out var construct, enclosing: "world", keyword: "table");
        var cellMembers = ((construct?.Members ?? [])
            .Where(predicate: static m => ((m.Position == WorldMemberPosition.Cell) && !m.Required))
            .ToDictionary(keySelector: static m => m.Name, comparer: StringComparer.Ordinal));
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);
        var sawCellNone = false;
        var context = $"table '{rowName}' cell '{cellKey}'";

        foreach (var modifier in modifiers) {
            if (!cellMembers.TryGetValue(key: modifier.Name, value: out var member)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                    message: $"'{modifier.Name}' is not a modifier a table cell admits — expected {string.Join(separator: ", ", values: cellMembers.Keys.Order(comparer: StringComparer.Ordinal))}",
                    span: modifier.Span
                );

                continue;
            }
            if ((member.AdmittedKinds.Count > 0) && !member.AdmittedKinds.Contains(value: kind, comparer: StringComparer.Ordinal)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                    message: $"'{modifier.Name}' is only legal where the row's kind is {KindList(kinds: member.AdmittedKinds)} — {context} is {kind}",
                    span: modifier.Span
                );

                continue;
            }
            if (!seen.Add(item: modifier.Name)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationBehaviorConflict,
                    message: $"{context} declares '{modifier.Name}' more than once",
                    span: modifier.Span
                );

                continue;
            }

            switch (modifier.Name) {
                case "advance":
                    cellObj["advance"] = LowerStateAdvanceModifier(
                        context: $"{context} advance",
                        modifier: modifier,
                        scope: scope
                    );

                    break;
                case "behavior":
                    sawCellNone = LowerStateBehaviorModifier(
                        cellObj: cellObj,
                        context: context,
                        modifier: modifier,
                        scope: scope
                    );

                    break;
                default:
                    if (member.DocumentKeys.Count == 1) {
                        var documentKey = member.DocumentKeys[0];
                        var modelType = WorldDocumentWalker.MemberType(name: documentKey, owner: typeof(StateCell));

                        ApplyStateObjectModifier(
                            context: context,
                            documentKey: documentKey,
                            modelType: modelType,
                            modifier: modifier,
                            scope: scope,
                            target: cellObj
                        );
                    }

                    break;
            }
        }

        if (sawCellNone && (cellObj.ContainsKey(propertyName: "advance") || cellObj.ContainsKey(propertyName: "dynamics") || cellObj.ContainsKey(propertyName: "cycle"))) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationBehaviorConflict,
                message: $"{context} declares both 'behavior(none)' and a cell trait — a cell opting out of its row's behavior carries no trait of its own",
                span: cellSpan
            );
        }
    }
    private static void ApplyStateRowModifiers(JsonObject rowObj, IReadOnlyList<StateModifierNode> modifiers, string kind, string keyword, string rowName, DocumentScope scope, int authoredCellCount = -1) {
        _ = Constructs(scope: scope).TryGet(construct: out var construct, enclosing: "world", keyword: keyword);
        var admittedMembers = ((construct?.Members ?? [])
            .Where(predicate: static m => (m.Position == WorldMemberPosition.Modifier))
            .ToDictionary(keySelector: static m => m.Name, comparer: StringComparer.Ordinal));
        var slotModifiers = ModifiersOf(
            enclosing: "world",
            keyword: "slot",
            scope: scope
        );
        // The modifiers a table admits and a slot does not: a slot is always exactly one cell, so these get their
        // own refusal rather than the generic one.
        var tableOnly = new HashSet<string>(
            collection: ModifiersOf(
                enclosing: "world",
                keyword: "table",
                scope: scope
            ),
            comparer: StringComparer.Ordinal
        );

        tableOnly.ExceptWith(other: slotModifiers);
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var modifier in modifiers) {
            if (!admittedMembers.TryGetValue(key: modifier.Name, value: out var member)) {
                scope.Diagnostics.ReportError(
                    code: ((slotModifiers.Contains(item: modifier.Name) || tableOnly.Contains(item: modifier.Name))
                        ? PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted
                        : PuckDiagnosticCodes.StateDeclarationUnknownModifier
                    ),
                    message: ((modifier.Name == "enum")
                        ? EnumModifierRefusal(keyword: keyword, rowName: rowName)
                        : (((keyword == "slot") && tableOnly.Contains(item: modifier.Name))
                        ? $"'{modifier.Name}' is only legal on a 'table' declaration — 'slot {rowName}' is always exactly one cell"
                        : $"'{modifier.Name}' is not a modifier '{keyword} {rowName}' admits — expected {string.Join(separator: ", ", values: admittedMembers.Keys.Order(comparer: StringComparer.Ordinal))}")
                    ),
                    span: modifier.Span
                );

                continue;
            }
            if ((member.AdmittedKinds.Count > 0) && !member.AdmittedKinds.Contains(value: kind, comparer: StringComparer.Ordinal)) {
                var (code, message) = modifier.Name switch {
                    "space" => (PuckDiagnosticCodes.EmbeddingSpaceUnknown, $"Row '{rowName}' of kind '{kind}' cannot declare 'space' — only a row whose kind is {KindList(kinds: member.AdmittedKinds)} names a space."),
                    "embeds" => (PuckDiagnosticCodes.EmbedsInvalid, $"'embeds' is only legal where the row's kind is {KindList(kinds: member.AdmittedKinds)} — table '{rowName}' is {kind}."),
                    _ => (PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted, $"'{modifier.Name}' is only legal where the row's kind is {KindList(kinds: member.AdmittedKinds)} — '{rowName}' is {kind}"),
                };

                scope.Diagnostics.ReportError(code: code, message: message, span: modifier.Span);

                continue;
            }
            if (!seen.Add(item: modifier.Name)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationBehaviorConflict,
                    message: $"'{rowName}' declares '{modifier.Name}' more than once",
                    span: modifier.Span
                );

                continue;
            }

            switch (modifier.Name) {
                case "capacity":
                    rowObj["capacity"] = LowerStateCapacityModifier(
                        authoredCellCount: authoredCellCount,
                        modifier: modifier,
                        rowName: rowName,
                        scope: scope
                    );

                    break;
                case "space":
                    var spaceName = ((modifier.Arguments.Count > 0) ? ResolveNameArgument(expr: modifier.Arguments[0].Value, scope: scope) : null);
                    if (string.IsNullOrEmpty(value: spaceName)) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                            message: $"Row '{rowName}' declares 'space' without a valid space name.",
                            span: modifier.Span
                        );
                        break;
                    }
                    rowObj["space"] = spaceName;
                    break;
                case "embeds":
                    break;
                case "bounds":
                    LowerStateBoundsModifier(
                        kind: kind,
                        modifier: modifier,
                        rowName: rowName,
                        rowObj: rowObj,
                        scope: scope
                    );

                    break;
                case "advance":
                    rowObj["advance"] = LowerStateAdvanceModifier(
                        context: $"'{rowName}' advance",
                        modifier: modifier,
                        scope: scope
                    );

                    break;
                default:
                    if (member.DocumentKeys.Count != 1) {
                        // The admission above comes from the construct table, so a modifier described for this
                        // declaration but not lowered here would otherwise be accepted and dropped. A description is
                        // honoured or refused by name, never inert.
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                            message: $"'{modifier.Name}' is described for '{rowName}' but this vocabulary does not lower it",
                            span: modifier.Span
                        );

                        break;
                    }

                    var documentKey = member.DocumentKeys[0];

                    switch (member.Kind) {
                        case WorldMemberKind.Flag:
                            ApplyStateFlagModifier(
                                context: $"'{rowName}'",
                                documentKey: documentKey,
                                modifier: modifier,
                                scope: scope,
                                target: rowObj
                            );

                            break;
                        case WorldMemberKind.Reference:
                            ApplyStateReferenceModifier(
                                context: $"'{rowName}'",
                                documentKey: documentKey,
                                modifier: modifier,
                                scope: scope,
                                target: rowObj
                            );

                            break;
                        case WorldMemberKind.Value:
                            ApplyStateObjectModifier(
                                context: $"'{rowName}'",
                                documentKey: documentKey,
                                modelType: WorldDocumentWalker.MemberType(name: documentKey, owner: typeof(WorldStateRow)),
                                modifier: modifier,
                                scope: scope,
                                target: rowObj
                            );

                            break;
                        default:
                            scope.Diagnostics.ReportError(
                                code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                                message: $"'{modifier.Name}' is described for '{rowName}' but this vocabulary does not lower it",
                                span: modifier.Span
                            );

                            break;
                    }

                    break;
            }
        }

        if ((rowObj["evicts"] is JsonValue evictsValue) && evictsValue.TryGetValue<bool>(value: out var evictsEnabled) && evictsEnabled && !rowObj.ContainsKey(propertyName: "capacity")) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                message: $"table '{rowName}' declares 'evicts' without 'capacity' — evicts requires capacity",
                span: modifiers.First(predicate: m => (m.Name == "evicts")).Span
            );
        }
    }
    private static void ApplyStateFlagModifier(StateModifierNode modifier, string documentKey, JsonObject target, string context, DocumentScope scope) {
        if (modifier.Arguments.Count == 0) {
            target[documentKey] = true;

            return;
        }
        if ((modifier.Arguments.Count == 1) && (modifier.Arguments[0].Name is null)) {
            var lowered = DocumentLowering.LowerValue(expr: modifier.Arguments[0].Value, scope: scope);

            if (lowered is JsonValue value) {
                if (value.TryGetValue<bool>(value: out var flag)) {
                    if (flag) {
                        target[documentKey] = true;
                    }

                    return;
                }
                if (value.TryGetValue<long>(value: out var truth) && (truth is 0 or 1)) {
                    if (truth == 1) {
                        target[documentKey] = true;
                    }

                    return;
                }
            }
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
            message: $"'{modifier.Name}' on {context} is a flag — write it bare or with a boolean expression",
            span: modifier.Span
        );
    }
    private static void ApplyStateReferenceModifier(StateModifierNode modifier, string documentKey, JsonObject target, string context, DocumentScope scope) {
        if ((modifier.Arguments.Count == 1) && (modifier.Arguments[0].Name is null)) {
            var expr = modifier.Arguments[0].Value;

            if (expr is LiteralExpressionNode { Value: null }) {
                return;
            }
            if ((expr is IdentifierExpressionNode id) && scope.TryReadBinding(fieldKey: null, name: id.Name, value: out var bound)) {
                if (bound is null) {
                    return;
                }
                if ((bound is JsonValue boundVal) && boundVal.TryGetValue<string>(value: out var boundText) && (boundText.Length > 0)) {
                    target[documentKey] = boundText;

                    return;
                }
            }
            if (ResolveRowArgument(expr: expr, scope: scope) is { Length: > 0 } resolved) {
                target[documentKey] = resolved;

                return;
            }
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
            message: $"'{modifier.Name}' on {context} takes one name argument",
            span: modifier.Span
        );
    }
    private static void ApplyStateObjectModifier(
        StateModifierNode modifier,
        string documentKey,
        Type? modelType,
        JsonObject target,
        string context,
        DocumentScope scope
    ) {
        if (modifier.Arguments.Count == 0) {
            target[documentKey] = new JsonObject();

            return;
        }
        if ((modifier.Arguments.Count == 1) && (modifier.Arguments[0].Name is null)) {
            var expr = modifier.Arguments[0].Value;

            if ((documentKey == "domain") && (expr is IdentifierExpressionNode { Name: "keys" or "slot" } domainWord) &&
                !scope.TryReadBinding(fieldKey: null, name: domainWord.Name, value: out _)) {
                target[documentKey] = new JsonObject { ["$type"] = domainWord.Name };

                return;
            }
            if (modelType == typeof(StateDynamics)) {
                if (expr is LiteralExpressionNode { Value: null }) {
                    return;
                }
                if ((expr is IdentifierExpressionNode id) && scope.TryReadBinding(fieldKey: null, name: id.Name, value: out var bound)) {
                    if (bound is null) {
                        return;
                    }
                    if (bound is JsonObject boundObj) {
                        target[documentKey] = boundObj.DeepClone();

                        return;
                    }
                    if ((bound is JsonValue boundVal) && boundVal.TryGetValue<string>(value: out var boundRow) && (boundRow.Length > 0)) {
                        target[documentKey] = new JsonObject { ["row"] = boundRow };

                        return;
                    }
                }
                if (expr is not ObjectExpressionNode) {
                    var loweredRow = DocumentLowering.LowerMember(
                        fieldKey: "row",
                        holder: typeof(StateDynamics),
                        holderName: modifier.Name,
                        memberName: "row",
                        scope: scope,
                        value: expr
                    );

                    if ((loweredRow is JsonValue rowVal) && rowVal.TryGetValue<string>(value: out var rowText) && (rowText.Length > 0)) {
                        target[documentKey] = new JsonObject { ["row"] = rowText };

                        return;
                    }
                    if (loweredRow is null) {
                        return;
                    }
                }
            }

            var lowered = DocumentLowering.At(
                context: modelType,
                lower: static state => DocumentLowering.LowerValue(expr: state.Expr, scope: state.Scope),
                scope: scope,
                state: (Expr: expr, Scope: scope)
            );

            if (lowered is null) {
                return;
            }
            if (lowered is JsonObject obj) {
                target[documentKey] = obj;

                return;
            }

            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                message: $"'{modifier.Name}' on {context} expects named arguments or an object value",
                span: modifier.Span
            );

            return;
        }

        var result = new JsonObject();

        foreach (var arg in modifier.Arguments) {
            if (arg.Name is null) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                    message: $"'{modifier.Name}' on {context} expects named arguments — not a positional argument",
                    span: arg.Span
                );

                continue;
            }

            result[arg.Name] = DocumentLowering.LowerMember(
                fieldKey: arg.Name,
                holder: modelType,
                holderName: modifier.Name,
                memberName: arg.Name,
                scope: scope,
                value: arg.Value
            );
        }

        target[documentKey] = result;
    }
    private static JsonNode LowerStateCapacityModifier(StateModifierNode modifier, string rowName, DocumentScope scope, int authoredCellCount = -1) {
        if (
            (modifier.Arguments.Count == 1) &&
            (modifier.Arguments[0].Name is null) &&
            (modifier.Arguments[0].Value is IdentifierExpressionNode { Name: "auto" })
        ) {
            if (authoredCellCount > 0) {
                return JsonValue.Create(value: authoredCellCount)!;
            }

            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                message: $"'capacity(auto)' on '{rowName}' requires at least one authored cell to count",
                span: modifier.Span
            );

            return JsonValue.Create(value: 1)!;
        }
        if (
            (modifier.Arguments.Count == 1) &&
            (modifier.Arguments[0].Name is null) &&
            (ResolveStateLiteral(
                expr: modifier.Arguments[0].Value,
                scope: scope
            ) is LiteralExpressionNode { Unit: null, Value: long capacity }) &&
            (capacity > 0) &&
            (capacity <= int.MaxValue)
        ) {
            return JsonValue.Create(value: ((int)capacity))!;
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
            message: $"'capacity' on '{rowName}' takes one positive whole-number argument or 'auto'",
            span: modifier.Span
        );

        return JsonValue.Create(value: 1)!;
    }
    private static void LowerStateBoundsModifier(StateModifierNode modifier, JsonObject rowObj, string kind, string rowName, DocumentScope scope) {
        ExpressionNode? minExpr = null;
        ExpressionNode? maxExpr = null;
        ExpressionNode? overflowExpr = null;
        var sawRange = false;

        foreach (var arg in modifier.Arguments) {
            if ((arg.Name is null) && (arg.Value is RangeExpressionNode range) && !sawRange) {
                sawRange = true;
                minExpr = range.Start;
                maxExpr = range.End;
                continue;
            }
            switch (arg.Name) {
                case "overflow":
                    overflowExpr = arg.Value;
                    break;
                default:
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                        message: $"'bounds' on '{rowName}' admits a 'minimum..maximum' range and optional 'overflow' — not '{(arg.Name ?? "a positional argument")}'",
                        span: arg.Span
                    );

                    break;
            }
        }

        if (!sawRange) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                message: $"'bounds' on '{rowName}' requires the canonical 'minimum..maximum', 'minimum..', or '..maximum' range spelling",
                span: modifier.Span
            );
        }

        if (minExpr is not null) {
            rowObj["min"] = LowerStateScalarValue(
                context: $"'{rowName}' bounds minimum",
                expr: minExpr,
                kind: kind,
                scope: scope
            );
        }
        if (maxExpr is not null) {
            rowObj["max"] = LowerStateScalarValue(
                context: $"'{rowName}' bounds maximum",
                expr: maxExpr,
                kind: kind,
                scope: scope
            );
        }
        if (overflowExpr is IdentifierExpressionNode { Name: "Refuse" or "Saturate" } overflowId) {
            // "Refuse" is the wire default and is omitted rather than written — matches the explicit row form,
            // which simply would not author the field for the default policy.
            if (overflowId.Name == "Saturate") {
                rowObj["overflow"] = "Saturate";
            }
        } else if (overflowExpr is not null) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                message: $"'{rowName}' bounds overflow must be 'Refuse' or 'Saturate'",
                span: overflowExpr.Span
            );
        }
    }
    private static JsonObject LowerStateAdvanceModifier(StateModifierNode modifier, string context, DocumentScope scope) {
        ExpressionNode? rateExpr = null;
        ExpressionNode? numeratorExpr = null;
        ExpressionNode? denominatorExpr = null;

        foreach (var arg in modifier.Arguments) {
            if (arg.Name is "perSecond" or null) {
                if (rateExpr is not null) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                        message: $"{context} takes one 'perSecond' argument",
                        span: arg.Span
                    );

                    continue;
                }

                rateExpr = arg.Value;
            } else if (arg.Name == "perSecondNumerator") {
                numeratorExpr = arg.Value;
            } else if (arg.Name == "perSecondDenominator") {
                denominatorExpr = arg.Value;
            } else {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                    message: $"{context} admits 'perSecond' or 'perSecondNumerator'/'perSecondDenominator' — not '{arg.Name}'",
                    span: arg.Span
                );
            }
        }

        if ((numeratorExpr is not null) || (denominatorExpr is not null)) {
            if (rateExpr is not null) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationBehaviorConflict,
                    message: $"{context} cannot combine 'perSecond' with 'perSecondNumerator'/'perSecondDenominator'",
                    span: modifier.Span
                );
            }
            if ((numeratorExpr is null) || !TryResolveStateWholeNumber(expr: numeratorExpr, scope: scope, value: out var exactNum)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                    message: $"{context} requires a whole-number 'perSecondNumerator'",
                    span: (numeratorExpr?.Span ?? modifier.Span)
                );

                return new JsonObject { ["perSecondNumerator"] = 0L, ["perSecondDenominator"] = 1L };
            }
            if ((denominatorExpr is null) || !TryResolveStatePositiveWholeNumber(expr: denominatorExpr, scope: scope, value: out var exactDen)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                    message: $"{context} requires a positive whole-number 'perSecondDenominator'",
                    span: (denominatorExpr?.Span ?? modifier.Span)
                );

                return new JsonObject { ["perSecondNumerator"] = 0L, ["perSecondDenominator"] = 1L };
            }

            // A rate is one number however it is spelled, so the document carries it in lowest terms, as `perSecond:`
            // lowers it: 1000/5000 and 0.2 compile to one advance.
            var exact = new Rational(Numerator: exactNum, Denominator: exactDen);

            return new JsonObject { ["perSecondNumerator"] = ((long)exact.Numerator), ["perSecondDenominator"] = ((long)exact.Denominator) };
        }

        if (rateExpr is null) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                message: $"{context} requires a 'perSecond' rate or 'perSecondNumerator'/'perSecondDenominator'",
                span: modifier.Span
            );

            return new JsonObject { ["perSecondNumerator"] = 0L, ["perSecondDenominator"] = 1L };
        }

        if (!TryReduceRate(
            denominator: out var denominator,
            expr: ResolveStateLiteral(
                expr: rateExpr,
                scope: scope
            ),
            numerator: out var numerator
        )) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationRateInexact,
                message: $"{context}'s rate does not reduce to an exact 64-bit fraction",
                span: rateExpr.Span
            );

            return new JsonObject { ["perSecondNumerator"] = 0L, ["perSecondDenominator"] = 1L };
        }

        return new JsonObject { ["perSecondNumerator"] = numerator, ["perSecondDenominator"] = denominator };
    }
    private static bool LowerStateBehaviorModifier(StateModifierNode modifier, JsonObject cellObj, string context, DocumentScope scope) {
        if (
            (modifier.Arguments.Count == 1) &&
            (modifier.Arguments[0].Name is null) &&
            (modifier.Arguments[0].Value is IdentifierExpressionNode { Name: "none" })
        ) {
            cellObj["behavior"] = nameof(Puck.State.StateCellBehavior.None);

            return true;
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
            message: $"{context}'s 'behavior' modifier admits only 'none'",
            span: modifier.Span
        );

        return false;
    }
    // Converts an authored default/bound literal into the exact JSON spelling `StateRowJsonConverter` reads back
    // for the row's kind: a plain number for Int, a 0/1 boolean for Bool, a plain string for Text, and — Fixed's own
    // convention throughout the engine — a decimal STRING (never raw Q48.16 bits) for Fixed.
    // A declaration value or modifier argument may be any compile-time expression, a `let` constant included: it is
    // evaluated once and read back as the literal it produces, so every literal rule below applies unchanged.
    private static (string? SpaceName, EmbeddingIdentity? SpaceIdentity) ResolveVectorSpace(
        string kind,
        IReadOnlyList<StateModifierNode> modifiers,
        string name,
        string declarationKind,
        string missingDeclContext,
        SourceSpan span,
        JsonObject rowObj,
        JsonNode? state,
        DocumentScope scope
    ) {
        if (kind != "Vector") {
            return (null, null);
        }

        string? spaceName = null;
        var spaceMod = modifiers.FirstOrDefault(predicate: m => string.Equals(a: m.Name, b: "space", comparisonType: StringComparison.OrdinalIgnoreCase));

        if ((spaceMod is not null) && (spaceMod.Arguments.Count > 0)) {
            spaceName = ResolveNameArgument(expr: spaceMod.Arguments[0].Value, scope: scope);
        }

        if (string.IsNullOrEmpty(value: spaceName)) {
            spaceName = FindDefaultSpace(state: state);
        }

        EmbeddingIdentity? spaceInfo = null;

        if (string.IsNullOrEmpty(value: spaceName)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbeddingSpaceUnknown,
                message: $"Vector {declarationKind} '{name}' has no space and no default space was declared.",
                span: span
            );
        } else {
            rowObj["space"] = spaceName;
            spaceInfo = FindSpaceIdentity(spaceName: spaceName, state: state);
            if (!spaceInfo.HasValue) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.EmbeddingSpaceUnknown,
                    message: $"Embedding space '{spaceName}' declared on {missingDeclContext} '{name}' was not found in 'spaces'.",
                    span: span
                );
            }
        }

        return (spaceName, spaceInfo);
    }
}
