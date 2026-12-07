using Puck.Assets.Documents;
using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Units;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    // An inherited enum comes from an import. That layer supplies its runtime definition.
    internal sealed record EnumDefinition(string Name, IReadOnlyList<string> Members, bool Inherited = false, EnumImport? Import = null);
    internal sealed record EnumImport(string Path, string? Alias, SourceSpan Span);
    internal sealed record RecordFieldDefinition(string Name, string TypeName, IReadOnlyList<StateModifierNode> Modifiers, ExpressionNode? Default, SourceSpan Span);
    internal sealed record RecordDefinition(string Name, IReadOnlyList<RecordFieldDefinition> Fields);

    // The bare-member constants an enum declaration bound, each to its declaration, so a later declaration can tell a
    // member it replaces from a let or module parameter it would shadow. Keyed by the constant's own node, so it is
    // right in every scope that shares the binding.
    [SideTable(reason: "records the enum declaration each bound member constant came from")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ExpressionNode, EnumDeclarationNode> EnumMemberConstants = new();

    // The enums, records, derived state and record pools the scope's document declares. An enum's and a record pool's
    // value a kept evaluation may ask about; a record's and a derived row's hold syntax no fact asks about.
    internal static readonly DocumentCatalogEncoding<EnumDefinition> Enums = new(
        name: "WorldEnums", digest: static definition => DocumentCatalogDigests.Texts(texts: [
            definition.Name,
            (definition.Inherited ? "inherited" : "declared"),
            definition.Import?.Path,
            definition.Import?.Alias,
            (definition.Import is { } import ? SpanDigestText(span: import.Span) : null),
            .. definition.Members,
        ]),
        write: static (writer, definition) => {
            writer.Write(value: definition.Name);
            writer.Write(value: definition.Inherited);
            writer.Write(value: definition.Import is not null);
            if (definition.Import is { } import) {
                writer.Write(value: import.Path);
                WriteOptionalText(writer: writer, text: import.Alias);
                import.Span.Write(writer: writer);
            }
            writer.Write(value: definition.Members.Count);
            foreach (var member in definition.Members) { writer.Write(value: member); }
        },
        read: static reader => {
            var name = reader.ReadString();
            var inherited = reader.ReadBoolean();
            var import = (reader.ReadBoolean() ? new EnumImport(reader.ReadString(), ReadOptionalText(reader: reader), SourceSpan.Read(reader: reader)) : null);
            return new EnumDefinition(Name: name, Members: ReadTexts(reader: reader), Inherited: inherited, Import: import);
        });

    private static string SpanDigestText(SourceSpan span) => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"{span.Offset},{span.Length},{span.Line},{span.Column}");

    internal static DocumentCatalogView<EnumDefinition> GetOrCreateEnums(DocumentScope scope) =>
        DocumentCatalog<EnumDefinition>.Of(encoding: Enums, scope: scope);
    internal static DocumentCatalogView<RecordDefinition> GetOrCreateRecords(DocumentScope scope) =>
        DocumentCatalog<RecordDefinition>.Of(name: "WorldRecords", scope: scope);
    internal static DocumentCatalogView<OperandExpressionNode> GetOrCreateDerivedState(DocumentScope scope) =>
        DocumentCatalog<OperandExpressionNode>.Of(name: "WorldDerivedState", scope: scope);
    internal static DocumentCatalogView<string> GetOrCreateRecordPools(DocumentScope scope) =>
        DocumentCatalog<string>.Of(digest: DocumentCatalogDigests.Text, name: "WorldRecordPools", scope: scope);
    private const string ExpandedBlocksCacheKey = "WorldExpandedBlocks";

    private sealed class ReferencePairComparer : IEqualityComparer<(BlockNode Block, DocumentScope Scope)> {
        public static readonly ReferencePairComparer Instance = new();
        public bool Equals((BlockNode Block, DocumentScope Scope) x, (BlockNode Block, DocumentScope Scope) y) =>
            (ReferenceEquals(objA: x.Block, objB: y.Block) && ReferenceEquals(objA: x.Scope, objB: y.Scope));
        public int GetHashCode((BlockNode Block, DocumentScope Scope) obj) =>
            HashCode.Combine(value1: System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: obj.Block), value2: System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: obj.Scope));
    }

    private static Dictionary<(BlockNode Block, DocumentScope Scope), ExpandedBlock> GetOrCreateExpandedBlocksCache(DocumentScope scope) {
        if (ExpandedBlocksCache.Read(scope: scope) is not { } cache) {
            cache = new Dictionary<(BlockNode Block, DocumentScope Scope), ExpandedBlock>(comparer: ReferencePairComparer.Instance);
            ExpandedBlocksCache.Set(scope: scope, value: cache);
        }
        return cache;
    }
    // A block's statements as its expansion left them, with the serial they were derived at: a kept evaluation that
    // began after did not see the reads the expansion made (DocumentKeptEvaluations.NoteMadeAt).
    private sealed record ExpandedBlock(List<(StatementNode Statement, DocumentScope Scope)> Statements, long DerivedAt);
    // Each block's expansion in a scope, by the block and the scope's identity.
    private static readonly DocumentAnnotation<Dictionary<(BlockNode Block, DocumentScope Scope), ExpandedBlock>> ExpandedBlocksCache =
        DocumentAnnotation<Dictionary<(BlockNode Block, DocumentScope Scope), ExpandedBlock>>.Ledger(name: ExpandedBlocksCacheKey);

    internal static List<(StatementNode Statement, DocumentScope Scope)> ExpandBlockCached(BlockNode block, DocumentScope scope, Func<IReadOnlyList<StatementNode>, DocumentScope, IEnumerable<(StatementNode Statement, DocumentScope Scope)>> expander) {
        var cache = GetOrCreateExpandedBlocksCache(scope: scope);
        var key = (block, scope);

        if (cache.TryGetValue(key: key, value: out var cached)) {
            DocumentKeptEvaluations.NoteMadeAt(serial: cached.DerivedAt);
            return cached.Statements;
        }
        var derivedAt = DocumentKeptEvaluations.MadeNow();
        var expanded = expander(block.Statements, scope).ToList();

        cache[key] = new ExpandedBlock(DerivedAt: derivedAt, Statements: expanded);
        return expanded;
    }

    // Registers direct top-level and `state` enums whose names are written out so compile-time `if`/`for`
    // expressions evaluated during root expansion can read enum ordinals.
    internal static void RegisterDirectEnums(IEnumerable<StatementNode> statements, DocumentScope scope) {
        foreach (var stmt in statements) {
            switch (stmt) {
                case EnumDeclarationNode { NameExpression: null } enumNode:
                    RegisterEnum(enumNode: enumNode, inherited: false, scope: scope);
                    break;
                case BlockNode { Identifier: "state" or "world", Name: null, Target: null } block:
                    RegisterDirectEnums(statements: block.Statements, scope: scope);
                    break;
            }
        }
    }

    internal static RecordDefinition RegisterRecord(RecordDeclarationNode recordNode, DocumentScope scope) {
        var name = DocumentLowering.ResolveName(nameExpression: recordNode.NameExpression, scope: scope, written: recordNode.Name);
        var records = GetOrCreateRecords(scope: scope);
        var fieldsList = recordNode.Fields.Select(selector: static f => new RecordFieldDefinition(
            Default: f.Default,
            Modifiers: f.Modifiers,
            Name: f.Name,
            TypeName: f.TypeName,
            Span: f.Span
        )).ToList();
        var definition = new RecordDefinition(Name: name, Fields: fieldsList);

        records[name] = definition;
        return definition;
    }

    internal static void RegisterPool(StatePoolDeclarationNode poolNode, DocumentScope scope) {
        var name = DocumentLowering.ResolveName(nameExpression: poolNode.NameExpression, scope: scope, written: poolNode.Name);

        GetOrCreateRecordPools(scope: scope)[name] = poolNode.RecordName;
        RecordCatalogName(catalogName: DocumentScope.DeclaredPoolsName, name: name, scope: scope);
        RecordCatalogName(catalogName: DocumentScope.DeclaredRowsName, name: name, scope: scope);
    }

    private static void RecordCatalogName(string catalogName, string name, DocumentScope scope) {
        if (!string.IsNullOrEmpty(value: name)) { _ = DocumentCatalog<bool>.Of(digest: DocumentNames.Digest, name: catalogName, scope: scope).Add(item: name); }
    }
    // The unit each clock the document's timeline declares reads its keys' `at` in, known before the timeline lowers.
    internal static readonly DocumentCatalogEncoding<FieldUnit> ClockUnits = new(
        name: "DeclaredClockUnits",
        digest: static unit => DocumentCatalogDigests.Text(text: unit.ToString()),
        write: static (writer, unit) => DocumentKeptEvaluations.WriteUnit(writer: writer, unit: unit),
        read: static reader => (DocumentKeptEvaluations.ReadUnit(reader: reader) ?? throw new InvalidDataException(message: "A kept clock has no field unit.")));

    internal static DocumentCatalogView<FieldUnit> DeclaredClockUnits(DocumentScope scope) =>
        DocumentCatalog<FieldUnit>.Of(encoding: ClockUnits, scope: scope);

    // Indexes all declarations (enums, records, pools, pairPools, derived state, state.world rows & families,
    // timeline clocks, and inherited state) AFTER expansion, so declarations inside `if`, `for`, or templates and
    // declarations written after their references all resolve uniformly.
    internal static void IndexExpandedDeclarations(IReadOnlyList<(StatementNode Statement, DocumentScope Scope)> expandedRoot, DocumentScope scope) {
        var derived = GetOrCreateDerivedState(scope: scope);
        var families = GetOrCreateStateFamilies(scope: scope);

        IndexInheritedStateDeclarations(scope: scope);

        foreach (var (stmt, stmtScope) in expandedRoot) {
            using var origin = stmtScope.EnterOrigin();

            IndexOneStatement(stmt: stmt, stmtScope: stmtScope);
        }

        void IndexOneStatement(StatementNode stmt, DocumentScope stmtScope) {
            switch (stmt) {
                case EnumDeclarationNode enumNode:
                    EnsureEnumRegistered(enumNode: enumNode, scope: stmtScope);
                    break;

                case RecordDeclarationNode recordNode:
                    _ = RegisterRecord(recordNode: recordNode, scope: stmtScope);
                    break;

                case DerivedStateNode deriveNode:
                    derived[deriveNode.Name] = deriveNode.Expression;
                    break;

                case StatePoolDeclarationNode poolNode:
                    RegisterPool(poolNode: poolNode, scope: stmtScope);
                    break;

                case StatePairPoolDeclarationNode pairPoolNode: {
                        var pairName = DocumentLowering.ResolveName(nameExpression: pairPoolNode.NameExpression, scope: stmtScope, written: pairPoolNode.Name);

                        RecordCatalogName(catalogName: "DeclaredPools", name: pairName, scope: stmtScope);
                        RecordCatalogName(catalogName: "DeclaredRows", name: pairName, scope: stmtScope);
                        break;
                    }

                case BlockNode { Identifier: "state", Name: null, Target: null } stateBlock: {
                        var expandedState = ExpandBlockCached(
                            block: stateBlock,
                            expander: static (stmts, s) => DocumentLowering.ExpandBody(statements: stmts, scope: s, inRuleBody: false),
                            scope: stmtScope
                        );

                        foreach (var (s, sScope) in expandedState) {
                            using var stateOrigin = sScope.EnterOrigin();

                            if (s is BlockNode { Identifier: "world", Name: null, Target: null } worldBlock) {
                                IndexStateWorldBlock(worldBlock: worldBlock, worldScope: sScope);
                            } else {
                                IndexOneStatement(stmt: s, stmtScope: sScope);
                            }
                        }
                        break;
                    }

                case BlockNode { Identifier: "timeline", Name: null, Target: null } timelineBlock:
                    IndexTimelineClocks(timelineBlock: timelineBlock, scope: stmtScope);
                    break;
            }
        }

        void IndexStateWorldBlock(BlockNode worldBlock, DocumentScope worldScope) {
            var expandedWorld = ExpandBlockCached(
                block: worldBlock,
                expander: static (stmts, s) => DocumentLowering.ExpandBody(statements: stmts, scope: s, inRuleBody: false),
                scope: worldScope
            );

            foreach (var (wStmt, wScope) in expandedWorld) {
                using var worldOrigin = wScope.EnterOrigin();

                switch (wStmt) {
                    case EnumDeclarationNode enumNode:
                        EnsureEnumRegistered(enumNode: enumNode, scope: wScope);
                        break;

                    case StateTableDeclarationNode or StateSlotDeclarationNode or StatePileDeclarationNode or StateGridDeclarationNode: {
                            var resolved = DocumentLowering.ResolveDeclarationName(scope: wScope, statement: wStmt);

                            if (FamilyOf(statement: resolved) is { NameExpression: null } family) {
                                RegisterFamily(families: families, members: family.Members, name: family.Name, scope: wScope, sizeExpr: family.Size, span: wStmt.Span);
                                if (families.TryGetValue(key: family.Name, value: out var registered)) {
                                    foreach (var memberName in registered.MemberNames) {
                                        RecordCatalogName(catalogName: "DeclaredRows", name: memberName, scope: wScope);
                                        if (IsBoolRowDeclaration(statement: resolved)) {
                                            RecordCatalogName(catalogName: "DeclaredGates", name: memberName, scope: wScope);
                                        }
                                    }
                                }
                            } else {
                                var rowName = (resolved switch {
                                    StateTableDeclarationNode t => t.Name,
                                    StateSlotDeclarationNode s => s.Name,
                                    StatePileDeclarationNode p => p.Name,
                                    StateGridDeclarationNode g => g.Name,
                                    _ => string.Empty,
                                });

                                RecordCatalogName(catalogName: "DeclaredRows", name: rowName, scope: wScope);
                                if (IsBoolRowDeclaration(statement: resolved)) {
                                    RecordCatalogName(catalogName: "DeclaredGates", name: rowName, scope: wScope);
                                }
                            }
                            break;
                        }

                    case BlockNode { Identifier: "row", Name: null, Target: null } rowBlock: {
                            var nameProp = rowBlock.Statements.OfType<PropertyNode>().FirstOrDefault(predicate: static p => (p.Name == "name"));

                            if ((nameProp is not null) && (ResolveNameArgument(expr: nameProp.Value, scope: wScope) is { } rowName)) {
                                RecordCatalogName(catalogName: "DeclaredRows", name: rowName, scope: wScope);
                                var kindProp = rowBlock.Statements.OfType<PropertyNode>().FirstOrDefault(predicate: static p => (p.Name == "kind"));

                                if ((kindProp is not null) && string.Equals(a: ResolveNameArgument(expr: kindProp.Value, scope: wScope), b: "Bool", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                                    RecordCatalogName(catalogName: "DeclaredGates", name: rowName, scope: wScope);
                                }
                            }
                            break;
                        }
                }
            }
        }

        static bool IsBoolRowDeclaration(StatementNode statement) => statement switch {
            StateSlotDeclarationNode { Kind: "Bool" } => true,
            StateSlotDeclarationNode { Value: LiteralExpressionNode { Value: bool } } => true,
            StateTableDeclarationNode { Kind: "Bool" } => true,
            StatePileDeclarationNode => true,
            StateGridDeclarationNode { Kind: "Bool" } => true,
            _ => false,
        };
    }

    private static void IndexInheritedStateDeclarations(DocumentScope scope) {
        if (InheritedStateAnnotation.Read(scope: scope) is not { } inheritedState) {
            return;
        }
        PublishStateNames(state: inheritedState, scope: scope);
        if (inheritedState["pools"] is JsonArray pools) {
            var recordPools = GetOrCreateRecordPools(scope: scope);

            foreach (var pool in pools.OfType<JsonObject>()) {
                if ((pool["name"]?.ToString() is { Length: > 0 } name) && (pool["record"]?.ToString() is { Length: > 0 } recordName)) {
                    recordPools.TryAdd(key: name, value: recordName);
                }
            }
        }
    }

    private static void IndexTimelineClocks(BlockNode timelineBlock, DocumentScope scope) {
        var clockUnits = DeclaredClockUnits(scope: scope);

        foreach (var (stmt, stmtScope) in DocumentLowering.ExpandBody(statements: timelineBlock.Statements, scope: scope, inRuleBody: false)) {
            if ((stmt is PropertyNode { Name: "clocks", Value: ArrayExpressionNode array })) {
                foreach (var element in array.Elements) {
                    if (element is ObjectExpressionNode clockObj) {
                        var nameProp = clockObj.Properties.FirstOrDefault(predicate: static p => (p.Name == "name"));

                        if ((nameProp is not null) && (ResolveNameArgument(expr: nameProp.Value, scope: stmtScope) is { Length: > 0 } clockName)) {
                            var isView = clockObj.Properties.Any(predicate: static p => (p.Name == "view"));

                            clockUnits[clockName] = (isView ? Puck.Transpiler.Units.FieldUnit.Meters : Puck.Transpiler.Units.FieldUnit.Seconds);
                        }
                    }
                }
            }
        }
    }

    // Registers an enum encountered during lowering (for example inside an expanded template or `for`) when indexing
    // has not already registered it.
    private static void EnsureEnumRegistered(EnumDeclarationNode enumNode, DocumentScope scope) {
        var resolved = ((EnumDeclarationNode)DocumentLowering.ResolveDeclarationName(scope: scope, statement: enumNode));

        if (!GetOrCreateEnums(scope: scope).ContainsKey(key: resolved.Name)) {
            RegisterEnum(
                enumNode: resolved,
                inherited: false,
                scope: scope
            );
        }
    }

    // Binds an enum's members: each qualified member, and each bare member no other name in the scope spells.
    private static void RegisterEnum(EnumDeclarationNode enumNode, DocumentScope scope, bool inherited, EnumImport? import = null) {
        GetOrCreateEnums(scope: scope)[enumNode.Name] = new EnumDefinition(Name: enumNode.Name, Members: [.. enumNode.Members.Select(selector: static member => member.Name)], Inherited: inherited, Import: import);
        for (var i = 0; (i < enumNode.Members.Count); i++) {
            var member = enumNode.Members[i].Name;

            scope.BindConstant(name: QualifiedName.Parse(text: enumNode.Name).Append(member: member).ToString(), expression: new LiteralExpressionNode(Value: ((long)i)));

            // A bare member reads as its ordinal, so it cannot share a spelling with a let or a module parameter. Two
            // enums may share a member, and each reads it qualified; the bare spelling then names no one ordinal, so
            // every bare read of it is refused rather than one enum's winning.
            if (scope.Constants.TryGetValue(key: member, value: out var existing)) {
                if (!EnumMemberConstants.TryGetValue(key: existing, value: out var owner)) {
                    var origin = !inherited ? string.Empty : (import is null ? " (inherited)" : $" (imported from '{import.Path}')");
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EnumMemberShadowsConstant,
                        message: $"enum '{enumNode.Name}'{origin} member '{member}' is spelled like a let or module parameter in the same scope, and a bare member reads as its ordinal; rename one, or read the member as '{enumNode.Name}.{member}'",
                        span: enumNode.Members[i].Span
                    );

                    continue;
                }
                if (!ReferenceEquals(objA: owner, objB: enumNode)) {
                    EnumMemberConstants.AddOrUpdate(
                        key: scope.BindRefused(
                            code: PuckDiagnosticCodes.EnumMemberShadowsConstant,
                            message: $"'{member}' is a member of both enum '{owner.Name}' and enum '{enumNode.Name}', so it names no one ordinal bare; read it as '{owner.Name}.{member}' or '{enumNode.Name}.{member}'",
                            name: member
                        ),
                        value: enumNode
                    );

                    continue;
                }
            }

            var ordinal = new LiteralExpressionNode(Value: ((long)i));

            EnumMemberConstants.AddOrUpdate(key: ordinal, value: enumNode);
            scope.BindConstant(name: member, expression: ordinal);
        }
    }

    // Binds enums inherited through document composition before local enum declarations.
    // An enum declared here supplies the vocabulary used by this body.
    internal static void IndexInheritedEnums(IReadOnlyList<EnumDefinition> enums, DocumentNode document, DocumentScope scope) {
        if (enums.Count == 0) {
            return;
        }

        var declared = new HashSet<string>(comparer: StringComparer.Ordinal);

        CollectEnumNames(declared: declared, statements: document.Statements);

        foreach (var inherited in enums) {
            if (declared.Contains(item: inherited.Name)) {
                continue;
            }

            var span = inherited.Import?.Span ?? document.Span;
            RegisterEnum(
                enumNode: new EnumDeclarationNode(
                    Column: span.Column,
                    Length: span.Length,
                    Line: span.Line,
                    Members: [.. inherited.Members.Select(selector: member => new EnumMemberNode(Column: span.Column, Length: span.Length, Line: span.Line, Name: member, Offset: span.Offset))],
                    Name: inherited.Name,
                    Offset: span.Offset
                ),
                import: inherited.Import,
                inherited: true,
                scope: scope
            );
        }

        static void CollectEnumNames(IEnumerable<StatementNode> statements, HashSet<string> declared) {
            foreach (var statement in statements) {
                switch (statement) {
                    case EnumDeclarationNode enumNode:
                        _ = declared.Add(item: enumNode.Name);
                        break;
                    case BlockNode block when ((block.Identifier == "state") || (block.Identifier == "world")):
                        CollectEnumNames(declared: declared, statements: block.Statements);
                        break;
                }
            }
        }
    }
    // A field naming an enum no enum this document can see declares keeps the name, since only the composed document
    // can say whether it holds one, so whole-document validation refuses one the composed section does not hold
    // (PUCK119, at the field): the field's `enum` member is registered at the field for that refusal to land on.
    internal static JsonObject LowerRecordDeclaration(RecordDeclarationNode declaration, JsonObject state, DocumentScope scope, string? pointer) {
        var recordName = DocumentLowering.ResolveName(nameExpression: declaration.NameExpression, scope: scope, written: declaration.Name);
        var records = GetOrCreateRecords(scope: scope);

        if (!records.TryGetValue(key: recordName, value: out var definition)) {
            definition = RegisterRecord(recordNode: declaration, scope: scope);
        }
        var fields = new JsonArray();

        foreach (var field in definition.Fields) {
            var (kind, fieldEnum) = AnnotatedKind(annotation: field.TypeName);
            var fieldObj = new JsonObject {
                ["name"] = field.Name,
                ["kind"] = kind,
            };

            if (fieldEnum is not null) {
                if (records.ContainsKey(key: field.TypeName)) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationNamesRecord,
                        message: $"record '{recordName}' field '{field.Name}' names record '{field.TypeName}', and a record field holds a scalar, vector or enum value; represent relationships between records with a 'pool' or 'pairPool' instead",
                        span: field.Span
                    );
                } else {
                    fieldObj["enum"] = field.TypeName;
                    MaterializeRuntimeEnum(name: field.TypeName, state: state, scope: scope);
                    if (pointer is not null) {
                        scope.SourceMap?.Register(jsonPointer: DocumentJsonPointer.Child(name: "enum", pointer: DocumentJsonPointer.Child(index: fields.Count, pointer: DocumentJsonPointer.Child(name: "fields", pointer: pointer))), span: field.Span);
                    }
                }
            }
            if (field.Default is { } defaultExpr) {
                var context = $"record '{recordName}' field '{field.Name}' default";
                var loweredDefault = ((kind == "Vector")
                    ? DocumentLowering.LowerValue(expr: defaultExpr, scope: scope)
                    : LowerStateScalarValue(
                        context: context,
                        expr: defaultExpr,
                        kind: kind,
                        scope: scope
                    ));

                fieldObj["default"] = TaggedCellValue(
                    context: context,
                    kind: kind,
                    scope: scope,
                    span: defaultExpr.Span,
                    value: loweredDefault
                );
            }
            foreach (var modifier in field.Modifiers) {
                switch (modifier.Name) {
                    case "bounds":
                        LowerStateBoundsModifier(
                            modifier: modifier,
                            rowObj: fieldObj,
                            kind: kind,
                            rowName: QualifiedName.Parse(text: recordName).Append(member: field.Name).ToString(),
                            scope: scope
                        );
                        NormalizeRecordFixedBounds(field: fieldObj, kind: kind, scope: scope, span: modifier.Span);
                        break;
                    case "space" when (modifier.Arguments.Count == 1):
                        fieldObj["space"] = DocumentLowering.LowerValue(expr: modifier.Arguments[0].Value, scope: scope);
                        break;
                    case "advance":
                        fieldObj["advance"] = LowerStateAdvanceModifier(
                            context: $"record field '{recordName}.{field.Name}' advance",
                            modifier: modifier,
                            scope: scope
                        );
                        break;
                    default:
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.StateDeclarationUnknownModifier,
                            message: $"record field '{recordName}.{field.Name}' does not admit modifier '{modifier.Name}'",
                            span: modifier.Span
                        );
                        break;
                }
            }
            fields.Add(item: fieldObj);
        }

        return new JsonObject {
            ["name"] = recordName,
            ["fields"] = fields,
        };
    }

    // A state row naming an enum carries the enum into `state.enums` through the one call a record field uses. A
    // name this document does not declare may be one an import carries into `state.enums`, which only the composed
    // document can say, so whole-document validation refuses one the composed section does not hold (PUCK119, at the
    // row's `enum` member).
    private static void ResolveRowEnum(JsonObject row, StatementNode statement, JsonObject state, DocumentScope scope, string pointer) {
        if ((row["enum"] is not JsonValue value) || !value.TryGetValue<string>(value: out var name)) {
            return;
        }
        if (GetOrCreateEnums(scope: scope).ContainsKey(key: name)) {
            MaterializeRuntimeEnum(name: name, scope: scope, state: state);

            return;
        }

        // The fault is the name, so it is reported at the text that writes it: the explicit row's `enum:` member, or
        // the name a `: Enum` annotation writes.
        var span = statement switch {
            BlockNode block when (block.Statements.OfType<PropertyNode>().FirstOrDefault(predicate: static property => (property.Name == "enum")) is { } property) => property.Span,
            StateSlotDeclarationNode { EnumSpan.Length: > 0 } slot => slot.EnumSpan,
            StateTableDeclarationNode { EnumSpan.Length: > 0 } table => table.EnumSpan,
            StateGridDeclarationNode { EnumSpan.Length: > 0 } grid => grid.EnumSpan,
            _ => statement.Span,
        };

        var rowName = (row["name"]?.ToString() ?? string.Empty);

        if (GetOrCreateRecords(scope: scope).ContainsKey(key: name)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationNamesRecord,
                message: $"state row '{rowName}' names record '{name}', and a row's cells are drawn from an enum; instantiate the record with 'pool {rowName} of {name} capacity(...)' instead",
                span: span
            );
            row.Remove(propertyName: "enum");

            return;
        }

        scope.SourceMap?.Register(
            jsonPointer: DocumentJsonPointer.Child(name: "enum", pointer: pointer),
            span: span
        );
    }

    // Every enum a root document declares is its vocabulary, carried into `state.enums` whether or not one of its own
    // rows names it, so a document composed over it can name the enum's members. A module declares vocabulary for the
    // roots that import it, and carries none of its own.
    internal static void MaterializeDeclaredEnums(JsonObject root, DocumentScope scope) {
        var state = ((root["state"] as JsonObject) ?? new JsonObject());

        foreach (var declared in GetOrCreateEnums(scope: scope).Values) {
            MaterializeRuntimeEnum(name: declared.Name, scope: scope, state: state);
        }
        if ((state.Count > 0) && (root["state"] is null)) {
            root["state"] = state;
        }
    }

    // Carries an enum this document declares into `state.enums`; an enum it does not declare, or one an import
    // declares, is the composed document's to carry.
    private static void MaterializeRuntimeEnum(string name, JsonObject state, DocumentScope scope) {
        if (!GetOrCreateEnums(scope: scope).TryGetValue(key: name, value: out var source) || source.Inherited) {
            return;
        }

        var enums = ((state["enums"] as JsonArray) ?? new JsonArray());

        state["enums"] = enums;
        if (enums.Any(predicate: node => (node?["name"]?.ToString() == name))) {
            return;
        }

        enums.Add(item: ((JsonNode)new JsonObject { ["name"] = name, ["members"] = new JsonArray([.. source.Members.Select(selector: static member => ((JsonNode)member))]) }));
    }
    private static void NormalizeRecordFixedBounds(JsonObject field, string kind, DocumentScope scope, SourceSpan span) {
        if (kind != "Fixed") {
            return;
        }

        foreach (var member in ((string[])["min", "max"])) {
            if (field[member] is { } value) {
                field[member] = TaggedCellValue(
                    context: $"record field bounds {member}",
                    kind: kind,
                    scope: scope,
                    span: span,
                    value: value.DeepClone()
                )["value"]!.DeepClone();
            }
        }
    }

    internal static JsonObject LowerPoolDeclaration(StatePoolDeclarationNode declaration, DocumentScope scope) {
        var poolName = DocumentLowering.ResolveName(nameExpression: declaration.NameExpression, scope: scope, written: declaration.Name);
        var records = GetOrCreateRecords(scope: scope);

        GetOrCreateRecordPools(scope: scope)[poolName] = declaration.RecordName;
        records.TryGetValue(key: declaration.RecordName, value: out var record);
        var capacity = 0;

        if (declaration.Capacity is { } capacityExpr) {
            var loweredCapacity = DocumentLowering.LowerValue(expr: capacityExpr, scope: scope);

            if ((loweredCapacity is JsonValue value) && value.TryGetValue<long>(value: out var count) && (count > 0) && (count <= int.MaxValue)) {
                capacity = ((int)count);
            } else {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                    message: DiagnosticText.Compose(example: $"'pool {poolName} of Record capacity(16)'", fix: "Write the capacity as a positive whole number", problem: $"The capacity of the pool '{poolName}' is not a positive whole number"),
                    span: declaration.Span
                );
            }
        }

        var seeds = new JsonArray();

        if (declaration.Initializer is { } initializer) {
            var seededCount = 0;
            var hasAuthoredObjects = (initializer is ArrayExpressionNode authoredArray) &&
                !authoredArray.Elements.Any(predicate: static element => (element is ForExpressionNode)) &&
                authoredArray.Elements.All(predicate: static element => (element is ObjectExpressionNode));

            if (hasAuthoredObjects && (initializer is ArrayExpressionNode directArray)) {
                seededCount = directArray.Elements.Count;
                for (var slot = 0; (slot < directArray.Elements.Count); slot++) {
                    var instanceObj = ((ObjectExpressionNode)directArray.Elements[slot]);
                    var values = new JsonArray();

                    foreach (var prop in instanceObj.Properties) {
                        var recordField = record?.Fields.FirstOrDefault(predicate: candidate => string.Equals(a: candidate.Name, b: prop.Name, comparisonType: StringComparison.Ordinal));

                        if ((record is not null) && (recordField is null)) {
                            scope.Diagnostics.ReportError(
                                code: PuckDiagnosticCodes.StateDeclarationUnknownReference,
                                message: DiagnosticText.Compose(fix: $"Use a field the record '{declaration.RecordName}' declares", problem: $"The initializer of the pool '{poolName}' names '{prop.Name}', which is not a field of the record '{declaration.RecordName}'"),
                                span: prop.Span
                            );
                            continue;
                        }
                        var fieldKind = ((recordField is null) ? "Int" : AnnotatedKind(annotation: recordField.TypeName).Kind);
                        var fieldContext = $"pool '{poolName}' entry {slot} field '{prop.Name}'";
                        var loweredField = ((fieldKind == "Vector")
                            ? DocumentLowering.LowerValue(expr: prop.Value, scope: scope)
                            : LowerStateScalarValue(
                                context: fieldContext,
                                expr: prop.Value,
                                kind: fieldKind,
                                scope: scope
                            ));

                        values.Add(item: new JsonObject {
                            ["field"] = prop.Name,
                            ["value"] = TaggedCellValue(
                                context: fieldContext,
                                kind: fieldKind,
                                scope: scope,
                                span: prop.Value.Span,
                                value: loweredField
                            ),
                        });
                    }
                    seeds.Add(item: new JsonObject { ["slot"] = slot, ["values"] = values });
                }
            } else {
                var lowered = DocumentLowering.LowerValue(expr: initializer, scope: scope);

                if (lowered is not JsonArray instances) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                        message: DiagnosticText.Compose(
                            example: $"'pool {poolName} of {declaration.RecordName} = [ {{ ... }} ]'",
                            fix: "Write an array of record field blocks",
                            problem: $"The initializer of the pool '{poolName}' is not an array"
                        ),
                        span: initializer.Span
                    );
                } else {
                    seededCount = instances.Count;
                    var elementSpans = ((initializer is ArrayExpressionNode arr && !arr.Elements.Any(predicate: static element => (element is ForExpressionNode)))
                        ? arr.Elements
                        : null);

                    for (var slot = 0; (slot < instances.Count); slot++) {
                        var entrySpan = (((elementSpans is not null) && (slot < elementSpans.Count)) ? elementSpans[slot].Span : initializer.Span);

                        if (instances[slot] is not JsonObject instance) {
                            scope.Diagnostics.ReportError(
                                code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                                message: DiagnosticText.Compose(fix: "Write each initial entry as a block of the record's fields", problem: $"Entry {slot} of the initializer of the pool '{poolName}' is not a block"),
                                span: entrySpan
                            );
                            continue;
                        }
                        var values = new JsonArray();

                        foreach (var (field, value) in instance) {
                            var recordField = record?.Fields.FirstOrDefault(predicate: candidate => string.Equals(a: candidate.Name, b: field, comparisonType: StringComparison.Ordinal));

                            if ((record is not null) && (recordField is null)) {
                                scope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.StateDeclarationUnknownReference,
                                    message: DiagnosticText.Compose(fix: $"Use a field the record '{declaration.RecordName}' declares", problem: $"The initializer of the pool '{poolName}' names '{field}', which is not a field of the record '{declaration.RecordName}'"),
                                    span: entrySpan
                                );
                                continue;
                            }
                            var fieldKind = ((recordField is null) ? "Int" : AnnotatedKind(annotation: recordField.TypeName).Kind);

                            values.Add(item: new JsonObject {
                                ["field"] = field,
                                ["value"] = TaggedCellValue(
                                    context: $"pool '{poolName}' entry {slot} field '{field}'",
                                    kind: fieldKind,
                                    scope: scope,
                                    span: entrySpan,
                                    value: value?.DeepClone()
                                ),
                            });
                        }
                        seeds.Add(item: new JsonObject { ["slot"] = slot, ["values"] = values });
                    }
                }
            }

            if ((capacity > 0) && (seededCount > capacity)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.StateDeclarationCapacityTooSmall,
                    message: DiagnosticText.Compose(fix: $"Raise the capacity to at least {seededCount}, or remove instances", problem: $"The pool '{poolName}' has capacity {capacity}, and its initializer holds {seededCount} instances"),
                    span: declaration.Span
                );
            }
            if ((capacity == 0) && (seededCount > 0)) {
                capacity = seededCount;
            }
        }

        if (capacity == 0) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                message: DiagnosticText.Compose(example: $"'pool {poolName} of Record capacity(16)'", fix: "Add 'capacity(n)' with a positive whole number", problem: $"The pool '{poolName}' declares no capacity"),
                span: declaration.Span
            );
            capacity = 1;
        }

        var pool = new JsonObject {
            ["name"] = poolName,
            ["record"] = declaration.RecordName,
            ["capacity"] = capacity,
        };

        // A pool that seeds nothing carries no list, so a row restating it composes with the imported pool's seeds.
        if (seeds.Count > 0) {
            pool["initial"] = seeds;
        }

        return pool;
    }

    // The one typed cell-value converter shared by record defaults, record fixed bounds, and pool initializers:
    // converts any lowered value into the wire representation its CellKind requires, refusing mismatches with PUCK053.
    private static JsonObject TaggedCellValue(string kind, JsonNode? value, string context, DocumentScope scope, SourceSpan span) {
        JsonNode converted;

        switch (kind) {
            case "Fixed":
                if (TryConvertFixedRaw(node: value, rawBits: out var rawBits)) {
                    converted = JsonValue.Create(value: rawBits)!;
                } else {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                        message: DiagnosticText.Compose(
                            fix: "Write a number (whole or decimal)",
                            problem: $"{context} of a Fixed field takes a number, and '{value?.ToJsonString() ?? "null"}' is not one"
                        ),
                        span: span
                    );
                    converted = JsonValue.Create(value: 0L)!;
                }
                break;

            case "Int":
                if (DocumentNumbers.TryInteger(node: value, number: out var intVal)) {
                    converted = JsonValue.Create(value: intVal)!;
                } else {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                        message: DiagnosticText.Compose(
                            fix: "Write a whole number, or use toInt(value) to convert a Fixed value explicitly",
                            problem: $"{context} of an Int field takes a whole number, and '{value?.ToJsonString() ?? "null"}' is not one"
                        ),
                        span: span
                    );
                    converted = JsonValue.Create(value: 0L)!;
                }
                break;

            case "Bool":
                if ((value is JsonValue boolVal) && boolVal.TryGetValue<bool>(value: out var flag)) {
                    converted = JsonValue.Create(value: flag)!;
                } else {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                        message: DiagnosticText.Compose(
                            fix: "Write 'true' or 'false'",
                            problem: $"{context} of a Bool field takes true or false, and '{value?.ToJsonString() ?? "null"}' is not one"
                        ),
                        span: span
                    );
                    converted = JsonValue.Create(value: false)!;
                }
                break;

            case "Text":
            case "Vector":
                if ((value is JsonValue textVal) && textVal.TryGetValue<string>(value: out var text)) {
                    converted = JsonValue.Create(value: text)!;
                } else {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
                        message: DiagnosticText.Compose(
                            fix: $"Write a {kind} value",
                            problem: $"{context} of a {kind} field takes text, and '{value?.ToJsonString() ?? "null"}' is not one"
                        ),
                        span: span
                    );
                    converted = JsonValue.Create(value: string.Empty)!;
                }
                break;

            default:
                converted = (value ?? JsonValue.Create(value: 0L)!);
                break;
        }

        return new JsonObject {
            ["kind"] = kind,
            ["value"] = converted,
        };

        static bool TryConvertFixedRaw(JsonNode? node, out long rawBits) {
            if (node is JsonValue v) {
                if (v.TryGetValue<string>(value: out var str) &&
                    Puck.Maths.FixedQ4816.TryParse(s: str, provider: CultureInfo.InvariantCulture, result: out var fromStr)) {
                    rawBits = fromStr.Value;
                    return true;
                }
                if (v.TryGetValue<long>(value: out var integer) &&
                    Puck.Maths.FixedQ4816.TryParse(s: integer.ToString(provider: CultureInfo.InvariantCulture), provider: CultureInfo.InvariantCulture, result: out var fromInt)) {
                    rawBits = fromInt.Value;
                    return true;
                }
                if (v.TryGetValue<decimal>(value: out var exact) &&
                    Puck.Maths.FixedQ4816.TryParse(s: exact.ToString(provider: CultureInfo.InvariantCulture), provider: CultureInfo.InvariantCulture, result: out var fromDec)) {
                    rawBits = fromDec.Value;
                    return true;
                }
                if (v.TryGetValue<double>(value: out var dbl) && double.IsFinite(d: dbl)) {
                    rawBits = Puck.Maths.FixedQ4816.FromDouble(value: dbl).Value;
                    return true;
                }
            }
            rawBits = 0L;
            return false;
        }
    }

    internal static JsonObject LowerPairPoolDeclaration(StatePairPoolDeclarationNode declaration, DocumentScope scope) {
        var pairName = DocumentLowering.ResolveName(nameExpression: declaration.NameExpression, scope: scope, written: declaration.Name);
        var value = DocumentLowering.LowerValue(expr: declaration.MaxLive, scope: scope);

        if ((value is not JsonValue number) || !number.TryGetValue<long>(value: out var maxLive) || (maxLive <= 0) || (maxLive > int.MaxValue)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.StateDeclarationInvalidDefault, message: DiagnosticText.Compose(fix: "Write 'maxLive' as a positive whole number", problem: $"The 'maxLive' of the pairPool '{pairName}' is not a positive whole number"), span: declaration.Span);
            maxLive = 1;
        }
        return new JsonObject {
            ["name"] = pairName,
            ["record"] = declaration.RecordName,
            ["leftPool"] = declaration.LeftPool,
            ["rightPool"] = declaration.RightPool,
            ["maxLive"] = maxLive,
            ["directed"] = declaration.Directed,
            ["allowSelf"] = declaration.AllowSelf,
        };
    }

}
