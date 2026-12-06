using Puck.Assets.Documents;
using System.Text.Json.Nodes;
using Puck.SignedDistance;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Diagnostics;
using Puck.World.Transpiler.Vocabulary;

namespace Puck.World.Transpiler.Lowering;

// `shape Type "name" { }` (§4.1, a creation-document row — CreationDocument.Shapes, the live successor to the dead
// `solid`/`"solids"` collector this renames in place) and `placements { policy { } placement "id" { } }` (§4.2).
public static partial class WorldDocumentEmitter {
    private static bool LowerShapeBlock(BlockNode block, JsonObject parent, DocumentScope scope) {
        if (parent["shapes"] is not JsonArray shapesArr) {
            shapesArr = [];
            parent["shapes"] = shapesArr;
        }

        // The shared block grammar puts a lone identifier before '{' into Name (no target); with a second one, the
        // first is Target and the second Name. `shape` always carries a type, optionally a name, so the type is
        // whichever slot the lone-identifier case fills and the name is Name only when Target is also present.
        var resolvedName = DocumentLowering.ResolveBlockName(
            block: block,
            scope: scope
        );
        var type = (block.Target ?? resolvedName);
        var shapeName = ((block.Target is not null)
            ? resolvedName
            : null
        );

        var shapeIdx = shapesArr.Count;
        var shapePointer = DocumentJsonPointer.Child(index: shapeIdx, pointer: DocumentJsonPointer.Child(name: "shapes", pointer: scope.CurrentPointer));

        scope.SourceMap?.Register(
            jsonPointer: shapePointer,
            span: block.Span
        );

        var oldPointer = scope.CurrentPointer;

        scope.CurrentPointer = shapePointer;
        var shapeObj = DocumentLowering.At(
            context: WorldDocumentVocabulary.Relaxed(modelType: typeof(Puck.World.Authoring.ShapeDocument)),
            lower: () => LowerBlockToObject(
                block: block,
                scope: scope
            ),
            scope: scope
        );

        scope.CurrentPointer = oldPointer;

        if (type is not null) {
            if (!Enum.TryParse<SdfSolidPrimitive>(
                type,
                ignoreCase: false,
                out _
            )) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.UnknownShapeType,
                    message: $"{DiagnosticText.Compose(problem: $"'{type}' is not a shape type")}{DocumentNearestNames.Suggestion(candidates: Enum.GetNames<SdfSolidPrimitive>(), name: type)} {DiagnosticText.Compose(problem: "A shape type is written exactly as the primitive is named, with its capitals")}",
                    span: block.Span
                );
            }
            shapeObj["type"] = type;
        }
        if (shapeName is not null) {
            shapeObj["name"] = shapeName;
        }

        // A row carries what the author wrote: whether it is a whole shape or a refinement of an imported one is only
        // known once the document's layers compose, so defaults are completed by WorldDocumentMembers.Canonicalize
        // for a document that composes nothing, and at read time otherwise.
        shapesArr.AppendNode(item: shapeObj);

        return true;
    }
    // `kits [ … ]`: a section that holds only its rows, written as the array of them, lowers to the section object's
    // rows, each row mapped to the text that wrote it.
    private static void LowerSectionRows(PropertyNode property, Type section, string pointer, JsonObject target, DocumentScope scope) {
        if (target[property.Name] is not JsonObject sectionObject) {
            sectionObject = [];
            target[property.Name] = sectionObject;
        }

        var rowsPointer = DocumentJsonPointer.Child(name: WorldSectionRows.Member, pointer: pointer);
        var offset = ((sectionObject[WorldSectionRows.Member] is JsonArray existing) ? existing.Count : 0);
        var lowered = DocumentLowering.LowerMember(
            fieldKey: WorldSectionRows.Member,
            holder: section,
            holderName: null,
            memberName: WorldSectionRows.Member,
            scope: scope,
            sourceIndexOffset: offset,
            sourcePointer: rowsPointer,
            value: property.Value
        );

        if (
            (property.Value is ArrayExpressionNode authored) &&
            (lowered is JsonArray elements) &&
            (elements.Count == authored.Elements.Count)
        ) {
            for (var index = 0; (index < authored.Elements.Count); ++index) {
                scope.SourceMap?.Register(
                    jsonPointer: DocumentJsonPointer.Child(index: (offset + index), pointer: rowsPointer),
                    span: authored.Elements[index].Span
                );
            }
        }
        DocumentLowering.AssignOrExtend(
            key: WorldSectionRows.Member,
            target: sectionObject,
            value: lowered
        );
    }
    private static bool LowerPlacementsBlock(BlockNode block, JsonObject parent, DocumentScope scope) {
        if (parent["placements"] is not JsonObject placementsObj) {
            placementsObj = [];
            parent["placements"] = placementsObj;
        }

        var placementsPointer = DocumentJsonPointer.Child(name: "placements", pointer: scope.CurrentPointer);
        var oldPointer = scope.CurrentPointer;

        scope.SourceMap?.Register(
            jsonPointer: placementsPointer,
            span: block.Span
        );

        foreach (var (stmt, rowScope) in Expand(
            block.Statements,
            scope
        )) {
            if (stmt is BlockNode { Identifier: "placement" } row) {
                // The list exists once a row is written: a section that authors only its policy leaves `rows` absent, and an
                // absent list composes with the imported modules' rows where an empty one would replace them.
                if (placementsObj["rows"] is not JsonArray rowsArr) {
                    rowsArr = [];
                    placementsObj["rows"] = rowsArr;
                }

                var rowIdx = rowsArr.Count;

                rowScope.CurrentPointer = DocumentJsonPointer.Child(index: rowIdx, pointer: DocumentJsonPointer.Child(name: "rows", pointer: placementsPointer));
                rowScope.SourceMap?.Register(
                    jsonPointer: rowScope.CurrentPointer,
                    span: row.Span
                );
                rowsArr.AppendNode(item: LowerPlacementRow(
                    row: row,
                    scope: rowScope
                ));
            } else if (stmt is PropertyNode prop) {
                rowScope.CurrentPointer = placementsPointer;
                DocumentLowering.AssignMember(
                    key: prop.Name,
                    scope: rowScope,
                    span: prop.Span,
                    target: placementsObj,
                    value: DocumentLowering.LowerMember(
                        fieldKey: prop.Name,
                        holder: typeof(WorldPlacementsSection),
                        holderName: null,
                        memberName: prop.Name,
                        scope: rowScope,
                        value: prop.Value
                    )
                );
            } else if (stmt is BlockNode { Name: null, Target: null, NameExpression: null } nested) {
                // An object-valued field of the section, written in block form: `policy { }` is the section's own
                // `policy` object, the same field the property spelling fills.
                rowScope.CurrentPointer = DocumentJsonPointer.Child(name: nested.Identifier, pointer: placementsPointer);
                rowScope.SourceMap?.Register(
                    jsonPointer: rowScope.CurrentPointer,
                    span: nested.Span
                );
                DocumentLowering.AssignMember(
                    key: nested.Identifier,
                    scope: rowScope,
                    span: nested.Span,
                    target: placementsObj,
                    value: DocumentLowering.At(
                        context: rowScope.Vocabulary.MemberContext(context: typeof(WorldPlacementsSection), memberName: nested.Identifier),
                        lower: () => LowerBlockToObject(
                            block: nested,
                            scope: rowScope
                        ),
                        scope: rowScope
                    )
                );
            } else {
                ReportUnrecognizedSectionStatement(
                    admitted: "'placement' rows, nested field blocks and plain properties",
                    scope: rowScope,
                    section: "placements",
                    stmt: stmt
                );
            }
        }

        scope.CurrentPointer = oldPointer;

        return true;
    }
    // A section whose rows are read by a dedicated dispatcher still admits `for` and a template invocation: both
    // are flattened to the statements they produce before the dispatcher sees them, so a generated row is
    // indistinguishable from a written one. Flattening RECURSES, so a template may contain a loop, a loop may
    // invoke a template, and a template may invoke another — the dispatcher never learns that any of it happened.
    private static IEnumerable<(StatementNode Statement, DocumentScope Scope)> Expand(IReadOnlyList<StatementNode> statements, DocumentScope scope) {
        var active = scope;

        foreach (var stmt in statements) {
            if (stmt is LetNode binding) {
                active = DocumentLowering.BindLocalLet(binding: binding, scope: active);
                continue;
            }
            if (stmt is TemplateNode) {
                continue;
            }
            foreach (var produced in ExpandOne(
                scope: active,
                statement: stmt
            )) {
                yield return produced;
            }
        }
    }
    private static IEnumerable<(StatementNode Statement, DocumentScope Scope)> ExpandOne(StatementNode statement, DocumentScope scope) {
        switch (statement) {
            // The parser reported the statement it could not read where it read it; no section reports it again.
            case ErrorStatementNode:
            case LetNode:
            case TemplateNode:
                yield break;

            case ConditionalStatementNode branch:
                foreach (var (produced, active) in DocumentLowering.ExpandConditionalStatements(branch: branch, scope: scope)) {
                    foreach (var nested in ExpandOne(scope: active, statement: produced)) {
                        yield return nested;
                    }
                }

                break;

            case ForStatementNode loop:
                foreach (var (produced, iteration) in DocumentLowering.ExpandForStatements(
                    loop: loop,
                    scope: scope
                )) {
                    foreach (var nested in ExpandOne(
                        scope: iteration,
                        statement: produced
                    )) {
                        yield return nested;
                    }
                }

                break;

            case ExpressionStatementNode { Expression: CallExpressionNode call } when scope.Templates.ContainsKey(key: call.Name):
                foreach (var (produced, invocation) in DocumentLowering.ExpandTemplateStatements(
                    call: call,
                    initializeInvocation: InitializeInvocation,
                    scope: scope
                )) {
                    foreach (var nested in ExpandOne(
                        scope: invocation,
                        statement: produced
                    )) {
                        yield return nested;
                    }
                }

                break;

            // A row declaration's computed name is settled here, the one door every row a section lowers passes, and a
            // family becomes its members' declarations.
            case StateTableDeclarationNode or StateSlotDeclarationNode or StatePileDeclarationNode or StateGridDeclarationNode:
                foreach (var member in ExpandFamily(declaration: DocumentLowering.ResolveDeclarationName(scope: scope, statement: statement), scope: scope)) {
                    yield return member;
                }

                break;

            default:
                yield return (statement, scope);

                break;
        }
    }
    // A statement the section's grammar has no slot for would otherwise be dropped without a trace — a one-letter
    // typo in the row keyword silently loses a whole row and everything nested in it.
    private static void ReportUnrecognizedSectionStatement(string section, string admitted, StatementNode stmt, DocumentScope scope) {
        var spelling = stmt switch {
            BlockNode block => $"'{block.Identifier}' block",
            PropertyNode property => $"'{property.Name}' property",
            _ => "statement",
        };

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.UnrecognizedSectionStatement,
            message: DiagnosticText.Compose(
                fix: $"Write one of the forms the section admits: {admitted}",
                problem: $"'{section}' has no place for {spelling}"
            ),
            span: stmt.Span
        );
    }

    private const string PlacementRowKey = "WorldPlacementRow";

    private static JsonObject LowerPlacementRow(BlockNode row, DocumentScope scope) {
        var outer = scope.Annotations.GetValueOrDefault(key: PlacementRowKey);

        scope.Annotations[PlacementRowKey] = true;
        JsonObject rowObj;

        try {
            rowObj = DocumentLowering.At(
                context: WorldDocumentVocabulary.Relaxed(modelType: typeof(WorldPlacement)),
                lower: () => LowerBlockToObject(
                    block: row,
                    scope: scope
                ),
                scope: scope
            );
        } finally {
            scope.Annotations[PlacementRowKey] = outer;
        }

        // Deviates from the addon/shape precedent of mapping a block's quoted name to "name": WorldPlacement's
        // identity field is literally Id.
        if (
            !rowObj.ContainsKey(propertyName: "id") &&
            (DocumentLowering.ResolveBlockName(
            block: row,
            scope: scope
        ) is { Length: > 0 } rowId)
        ) {
            rowObj["id"] = rowId;
        }

        if (rowObj["prototype"] is { } prototypeNode) {
            rowObj.Remove(propertyName: "prototype");
            if (!rowObj.ContainsKey(propertyName: "prototypeId")) {
                rowObj["prototypeId"] = prototypeNode.DeepClone();
                var map = scope.SourceMap;

                if (map?.OriginOf(jsonPointer: DocumentJsonPointer.Child(name: "prototype", pointer: scope.CurrentPointer)) is { } origin) {
                    map.Register(jsonPointer: DocumentJsonPointer.Child(name: "prototypeId", pointer: scope.CurrentPointer), origin: origin);
                }
            }
        }

        // The bare `solid` flag (PropertyNode never carries it; ProcessStatement leaves it for this row lowering)
        // stands in for `solid: { margin: 0 }`. PUCK028 already
        // refused authoring both spellings on the same row; the explicit object wins when it did.
        var sawBareSolid = row.Statements.Any(predicate: static s => (s is FlagStatementNode { Name: "solid" }));

        if (
            sawBareSolid &&
            !rowObj.ContainsKey(propertyName: "solid")
        ) {
            rowObj["solid"] = WorldDocumentRowDefaults.BareSolid();
        }

        // Only a row carrying its own prototypeId is a whole placement; one without it is either a basis-merge
        // directive or a partial row a basis chain completes, and filling a default there would override the value
        // composition was about to supply. The decompiler elides these two fields on exactly the same condition.
        if (rowObj.ContainsKey(propertyName: "prototypeId")) {
            foreach (var key in WorldDocumentRowDefaults.PlacementKeys) {
                if (!rowObj.ContainsKey(propertyName: key)) {
                    rowObj[key] = WorldDocumentRowDefaults.PlacementDefault(key: key);
                }
            }
        }

        return rowObj;
    }
    private static bool LowerPrototypesBlock(BlockNode block, JsonObject parent, DocumentScope scope) {
        if (parent["prototypes"] is not JsonArray protoArr) {
            protoArr = [];
            parent["prototypes"] = protoArr;
        }

        var prototypesPointer = DocumentJsonPointer.Child(name: "prototypes", pointer: scope.CurrentPointer);
        var oldPointer = scope.CurrentPointer;

        scope.SourceMap?.Register(
            jsonPointer: prototypesPointer,
            span: block.Span
        );

        foreach (var (stmt, rowScope) in Expand(
            block.Statements,
            scope
        )) {
            if (stmt is BlockNode { Identifier: "prototype" } row) {
                var rowIdx = protoArr.Count;

                rowScope.CurrentPointer = DocumentJsonPointer.Child(index: rowIdx, pointer: prototypesPointer);
                rowScope.SourceMap?.Register(
                    jsonPointer: rowScope.CurrentPointer,
                    span: row.Span
                );
                protoArr.AppendNode(item: LowerPrototypeRow(
                    row: row,
                    scope: rowScope
                ));
            } else {
                // `prototypes` lowers to a bare array, so there is no object for a property to land on either.
                ReportUnrecognizedSectionStatement(
                    admitted: "'prototype' rows only",
                    scope: rowScope,
                    section: "prototypes",
                    stmt: stmt
                );
            }
        }

        scope.CurrentPointer = oldPointer;

        return true;
    }

    // Set while a prototype row lowers, so a construct of the creation document it holds (a shape group) is read as one.
    private const string PrototypeRowKey = "WorldPrototypeRow";

    // `WorldPrototype.Id` is the block's quoted name, the same way `WorldPlacement.Id` is; `document` is an
    // ordinary nested block reached through `LowerBlockToObject` -> `ProcessStatement` -> `LowerBlock`, so a `shape`
    // statement inside it hits `LowerShapeBlock` the same way one at document root does.
    private static JsonObject LowerPrototypeRow(BlockNode row, DocumentScope scope) {
        var outer = scope.Annotations.GetValueOrDefault(key: PrototypeRowKey);

        scope.Annotations[PrototypeRowKey] = true;
        JsonObject rowObj;

        try {
            rowObj = DocumentLowering.At(
                context: WorldDocumentVocabulary.Relaxed(modelType: typeof(WorldPrototype)),
                lower: () => LowerBlockToObject(
                    block: row,
                    scope: scope
                ),
                scope: scope
            );
        } finally {
            scope.Annotations[PrototypeRowKey] = outer;
        }

        if (
            !rowObj.ContainsKey(propertyName: "id") &&
            (DocumentLowering.ResolveBlockName(
            block: row,
            scope: scope
        ) is { Length: > 0 } rowId)
        ) {
            rowObj["id"] = rowId;
        }

        return rowObj;
    }
}
