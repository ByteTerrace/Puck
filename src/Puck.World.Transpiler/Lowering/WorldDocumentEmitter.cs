using System.Collections.Immutable;
using Puck.Assets.Documents;
using Puck.Assets;
using System.Text;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.World.Transpiler.Addons;
using Puck.World.Transpiler.Embeddings;
using Puck.World.Transpiler.Vocabulary;
using Puck.Transpiler;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Diagnostics;

namespace Puck.World.Transpiler.Lowering;

/// <summary>Lowers a Puck authoring AST into a canonical JSON document according to puck.world.definition.v1.</summary>
public static partial class WorldDocumentEmitter {
    // The described vocabulary this pass admits from. Read off the pass's own vocabulary rather than the shipped
    // table, so a law can hand the lowering a description it invented and watch the refusal appear.
    private static WorldConstructTable Constructs(DocumentScope scope) => ((scope.Vocabulary is WorldDocumentVocabulary world)
        ? world.Constructs
        : WorldConstructs.Table
    );
    // The cell kinds a described member is admitted on, and whether one kind is among them. An undescribed member,
    // or one whose admission does not turn on the kind, throws rather than folding to an empty set: an empty set
    // would silently refuse every kind.
    private static IReadOnlyList<string> AdmittedKindsOf(string? enclosing, string keyword, string member, WorldMemberPosition position, DocumentScope scope) {
        var described = (Constructs(scope: scope).TryGet(
            construct: out var construct,
            enclosing: enclosing,
            keyword: keyword
        )
            ? construct!.Members.FirstOrDefault(predicate: candidate => (
                (candidate.Position == position) &&
                string.Equals(
                a: candidate.Name,
                b: member,
                comparisonType: StringComparison.Ordinal
            )
            ))
            : null
        );

        return (((described is not null) && (described.AdmittedKinds.Count > 0))
            ? described.AdmittedKinds
            : throw new InvalidOperationException(message: $"'{keyword}' describes no {position.ToString().ToLowerInvariant()} '{member}' whose admission turns on the row's kind.")
        );
    }
    private static bool AdmitsKind(string? enclosing, string keyword, string member, WorldMemberPosition position, string kind, DocumentScope scope) => AdmittedKindsOf(
        enclosing: enclosing,
        keyword: keyword,
        member: member,
        position: position,
        scope: scope
    ).Contains(
        comparer: StringComparer.Ordinal,
        value: kind
    );
    // The kinds a refusal names, in the order the description lists them.
    private static string KindList(IReadOnlyList<string> kinds) => string.Join(
        separator: " or ",
        values: kinds
    );
    // An undescribed construct throws rather than folding to an empty set, which would silently admit nothing.
    private static HashSet<string> ModifiersOf(string? enclosing, string keyword, DocumentScope scope) => (Constructs(scope: scope).TryGet(
        construct: out var construct,
        enclosing: enclosing,
        keyword: keyword
    )
        ? new HashSet<string>(collection: construct!.ModifierNames, comparer: StringComparer.Ordinal)
        : throw new InvalidOperationException(message: $"'{keyword}' is not a construct described inside {((enclosing is null)
            ? "the document"
            : $"'{enclosing}'")}.")
    );

    /// <summary>Lowers the AST <see cref="DocumentNode"/> into a mutable <see cref="JsonObject"/> with diagnostic reporting.</summary>
    /// <param name="document">The document AST to lower.</param>
    /// <param name="basePath">The optional base directory for resolving relative assets such as WASM addons.</param>
    /// <param name="sourceMap">Optional SourceMap to populate with JSON pointer mappings.</param>
    /// <param name="diagnostics">Optional DiagnosticBag to collect lowering diagnostics.</param>
    /// <param name="cancellationToken">Cancels evaluation and expansion.</param>
    /// <param name="embeddings">Optional embedding lock resolving embed literals to vectors.</param>
    /// <param name="vocabulary">The described vocabulary to lower against; the shipped one when omitted.</param>
    /// <returns>A CompilationResult carrying the structured JsonObject and diagnostics.</returns>
    /// <remarks>One stage of a compile, not a compile: it neither walks the import graph nor finds the embedding
    /// lock beside the source. <see cref="WorldCompiler"/> is what callers outside this assembly reach for.</remarks>
    internal static CompilationResult<JsonObject> LowerWithDiagnostics(
        DocumentNode document,
        string? basePath = null,
        SourceMap? sourceMap = null,
        DiagnosticBag? diagnostics = null,
        CancellationToken cancellationToken = default,
        EmbeddingLock? embeddings = null,
        WorldDocumentVocabulary? vocabulary = null
    ) =>
        LowerWithDiagnostics(
            basePath: basePath,
            cancellationToken: cancellationToken,
            diagnostics: diagnostics,
            discoveredEmbeddings: out _,
            document: document,
            embeddings: embeddings,
            sourceMap: sourceMap,
            testWorlds: out _,
            vocabulary: vocabulary
        );
    /// <summary>Lowers a DocumentNode with diagnostics and reports all discovered embedded texts per space.</summary>
    internal static CompilationResult<JsonObject> LowerWithDiagnostics(
        DocumentNode document,
        string? basePath,
        SourceMap? sourceMap,
        DiagnosticBag? diagnostics,
        CancellationToken cancellationToken,
        EmbeddingLock? embeddings,
        out IReadOnlyDictionary<string, HashSet<string>> discoveredEmbeddings,
        out IReadOnlyList<WorldTestWorld> testWorlds,
        string? testStem = null,
        WorldDocumentVocabulary? vocabulary = null,
        List<WorldOutput>? worldOutputs = null,
        Assets.AssetCompilationContext? assets = null,
        IReadOnlyList<EnumDefinition>? inheritedEnums = null,
        JsonObject? inheritedState = null,
        bool includeTests = true,
        DocumentEvaluationBudget? budget = null,
        WorldSourceDeclaration? declaration = null
    ) {
        ArgumentNullException.ThrowIfNull(document);

        diagnostics ??= new DiagnosticBag();
        sourceMap ??= new SourceMap();

        var root = new JsonObject();

        if (document.Schema is not null) {
            root["schema"] = document.Schema;
            sourceMap.Register(
                jsonPointer: "/schema",
                span: document.Span
            );
        }

        var scope = new DocumentScope(
            (vocabulary ?? WorldDocumentVocabulary.Instance),
            basePath,
            sourceMap: sourceMap,
            diagnostics: diagnostics,
            schema: document.Schema
        ) {
            // The compile's one budget, which its import walk has already charged, when the caller holds one.
            Budget = (budget ?? new DocumentEvaluationBudget { CancellationToken = cancellationToken }),
        };

        var textsMap = DiscoveredEmbeddings(scope: scope);

        EmbeddingLockAnnotation.Set(scope: scope, value: embeddings);
        WorldDocumentView.Install(annotations: scope.Annotations, root: root);
        IncludeTestsAnnotation.Set(scope: scope, value: includeTests);
        InheritedStateAnnotation.Set(scope: scope, value: inheritedState);
        AssetContextAnnotation.Set(scope: scope, value: assets);
        if (basePath is not null) { WorldDocumentVocabulary.DocumentDirectoryAnnotation.Set(scope: scope, value: WorldDocumentPaths.FullDirectory(directory: basePath)); }
        var composition = DocumentCatalog.Opaque(create: () => new Composition(statements: document.Statements), name: CompositionAnnotation, scope: scope);

        _ = GetOrCreateGeneratedNames(scope: scope);
        _ = ModuleAliases(scope: scope);

        WorldBootWork.Count(kind: WorldBootWork.DeclarationsLowered, amount: document.Statements.Count);
        scope.IndexDeclarations(statements: document.Statements);
        IndexInheritedEnums(document: document, enums: (inheritedEnums ?? []), scope: scope);
        RegisterDirectEnums(statements: document.Statements, scope: scope);

        var expandedRoot = ExpandRootStatements(statements: document.Statements, scope: scope, diagnostics: diagnostics);

        IndexExpandedDeclarations(expandedRoot: expandedRoot, scope: scope);
        WorldBootWork.Count(kind: WorldBootWork.DeclarationsEmitted, amount: expandedRoot.Count(predicate: static pair =>
            (pair.Statement is not (LetNode or TemplateNode or TestDeclarationNode or ImportNode { NamesFile: true }))));
        _ = DocumentLowering.At(
            context: typeof(WorldDefinition),
            lower: () => {
                foreach (var (statement, stmtScope) in expandedRoot) {
                    using var origin = stmtScope.EnterOrigin();

                    try {
                        ProcessStatement(
                            scope: stmtScope,
                            statement: statement,
                            target: root
                        );
                    } catch (DocumentEvaluationException error) {
                        diagnostics.Report(diagnostic: error.ToDiagnostic());
                        if ((error.Code == PuckDiagnosticCodes.EvaluationLimit) && (scope.Budget.Work >= DocumentEvaluationBudget.WorkLimit)) {
                            break;
                        }
                    }
                }

                return true;
            },
            scope: scope
        );
        ValidatePoolBindingCollisions(root: root, scope: scope);

        // The programs the uses lowered to keys stay out of every document until canonicalization places the rows each
        // document keeps (WorldDocumentMembers, over WorldShadeLowering.ProgramsOf), so no walk below reads them.
        discoveredEmbeddings = textsMap;
        // A schema-less document that another imports carries its enums too, so the importer's test names their members.
        if ((composition.Worlds.Count == 0) && (declaration ?? WorldSourceDeclaration.Of(document: document)).EmitsDocument) {
            MaterializeDeclaredEnums(root: root, scope: scope);
        }
        EmitStateFamilies(
            root: root,
            scope: scope
        );
        RefuseAuthoredGeneratedNames(
            document: root,
            scope: scope
        );
        RefuseReservedPlacementIds(
            document: root,
            scope: scope
        );
        if (composition.Worlds.Count > 0) {
            var outputs = (worldOutputs ?? []);
            var rootTests = new List<WorldTestWorld>();

            try { FinishComposition(common: root, composition: composition, outputs: outputs, rootTests: rootTests, scope: scope, stem: (testStem ?? "world")); } catch (DocumentEvaluationException error) { diagnostics.Report(diagnostic: error.ToDiagnostic()); }
            testWorlds = [
                .. outputs.SelectMany(selector: static output => output.TestWorlds),
                .. rootTests,
            ];
            if (worldOutputs is null) { diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: "This consumer requires one world; compile the composition to its individual documents first.", span: document.Span); }
            return new CompilationResult<JsonObject>(Diagnostics: diagnostics, Value: root) { EvaluationWork = scope.Budget.Work };
        }
        if (composition.Links.Count > 0) { diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: "A border or door needs declared worlds.", span: document.Span); }
        root.Remove(propertyName: "$composition");
        testWorlds = LowerTests(
            document: root,
            scope: scope,
            stem: (testStem ?? "world")
        );

        return new CompilationResult<JsonObject>(
            Diagnostics: diagnostics,
            Value: root
        ) { EvaluationWork = scope.Budget.Work };
    }

    /// <summary>Records an embedded text discovered during lowering for a space.</summary>
    public static void RecordDiscoveredEmbeddingText(DocumentScope scope, string spaceName, string text) {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(spaceName);
        ArgumentNullException.ThrowIfNull(text);

        var map = DiscoveredEmbeddings(scope: scope);

        if (!map.TryGetValue(key: spaceName, value: out var set)) {
            set = new HashSet<string>(comparer: StringComparer.Ordinal);
            map[spaceName] = set;
        }
        set.Add(item: text);
    }

    // The texts the document's lowering found to embed, by space: compile-wide state the compile reports once it lowers.
    private static Dictionary<string, HashSet<string>> DiscoveredEmbeddings(DocumentScope scope) =>
        DocumentCatalog.Opaque(create: static () => new Dictionary<string, HashSet<string>>(comparer: StringComparer.Ordinal), name: DiscoveredEmbeddingsAnnotation, scope: scope);

    private const string DiscoveredEmbeddingsAnnotation = "DiscoveredEmbeddings";

    // The module aliases each object a use wrote into holds, by the object's identity: state no fact can ask about.
    private static Dictionary<JsonObject, HashSet<string>> ModuleAliases(DocumentScope scope) =>
        DocumentCatalog.Opaque(create: static () => new Dictionary<JsonObject, HashSet<string>>(comparer: ReferenceEqualityComparer.Instance), name: ModuleAliasesAnnotation, scope: scope);

    private const string ModuleAliasesAnnotation = "ModuleAliases";

    // Whether the lowering emits the document's tests; absent means it does.
    private static readonly DocumentAnnotation<bool?> IncludeTestsAnnotation = DocumentAnnotation<bool?>.Input(name: "IncludeTests",
        digest: static include => ((include == false) ? UInt128.One : (UInt128)2));
    // The embedding lock beside the root source, which an embedding literal reads its vector from.
    private static readonly DocumentAnnotation<EmbeddingLock> EmbeddingLockAnnotation = DocumentAnnotation<EmbeddingLock>.Input(name: "EmbeddingLock",
        digest: static embeddings => embeddings.Digest);

    // The asset lock an asset reference resolves through, which a resolution may update: no fact asks it again.
    internal static readonly DocumentAnnotation<Assets.AssetCompilationContext> AssetContextAnnotation = DocumentAnnotation<Assets.AssetCompilationContext>.Input(name: "AssetContext");

    private static void ProcessStatement(StatementNode statement, JsonObject target, DocumentScope scope) {
        scope.Budget.Step(span: statement.Span);

        switch (statement) {
            case WorldDeclarationNode world:
                DeclareWorld(declaration: world, scope: scope);
                break;
            case WorldLinkNode link:
                DeclareLink(declaration: link, scope: scope);
                break;
            case GraphParameterNode parameter:
                LowerGraphParameter(parameter: parameter, scope: scope, target: target);
                break;
            case LetNode:
            case TemplateNode:
            case DerivedStateNode:
                // Already indexed in pre-scan
                break;

            case EnumDeclarationNode enumNode:
                EnsureEnumRegistered(enumNode: enumNode, scope: scope);
                break;

            case FlagStatementNode { Name: "solid" } flag:
                if (PlacementRowAnnotation.Read(scope: scope) is { } placementRow) {
                    placementRow.SawBareSolid = true;
                    placementRow.BareSolidSpan = flag.Span;
                } else {
                    ReportUnrecognizedSectionStatement(admitted: "document members and described constructs", scope: scope, section: "document", stmt: flag);
                }
                break;

            case RecordDeclarationNode or StatePoolDeclarationNode or StatePairPoolDeclarationNode: {
                    if (!WorldDocumentView.IsRoot(scope: scope, target: target)) {
                        var keyword = statement switch {
                            RecordDeclarationNode => "record",
                            StatePoolDeclarationNode => "pool",
                            _ => "pairPool",
                        };

                        ReportUnrecognizedSectionStatement(
                            admitted: $"document members (write '{keyword}' directly at the document root or inside 'state {{ }}')",
                            scope: scope,
                            section: (string.IsNullOrEmpty(value: scope.CurrentPointer) ? "block" : scope.CurrentPointer.TrimStart(trimChar: '/')),
                            stmt: statement
                        );
                        break;
                    }
                    var state = ((target["state"] as JsonObject) ?? new JsonObject());

                    target["state"] = state;
                    _ = TryLowerStateDeclaration(scope: scope, state: state, statePointer: "/state", statement: statement);
                    break;
                }

            case ImportNode importNode: {
                    // The import walk (ModuleResolver.ImportModules) brings a module library's declarations in and
                    // removes its import, so every import left names a document and is a composition entry. A file
                    // spelling was refused where it parsed. A compile that walks no imports (ImportHandling.Ignore)
                    // reads no file, so it lowers every name it holds as a document.
                    if (importNode.NamesFile) { break; }
                    if (target["imports"] is not JsonArray importsArray) {
                        importsArray = [];
                        target["imports"] = importsArray;
                    }

                    var entry = new JsonObject {
                        [WorldImport.DocumentMemberName] = importNode.Path,
                    };

                    if (importNode.Alias is not null) {
                        entry[WorldImport.AsMemberName] = importNode.Alias;
                    }
                    if (importNode.Defaults) { entry[WorldImport.DefaultsMemberName] = true; }
                    scope.SourceMap?.Register(
                        jsonPointer: DocumentJsonPointer.Child(
                            index: importsArray.Count,
                            pointer: DocumentJsonPointer.Child(
                                name: "imports",
                                pointer: scope.CurrentPointer
                            )
                        ),
                        span: importNode.Span
                    );
                    importsArray.AppendNode(item: entry);
                    break;
                }

            case ExportNode exportNode: {
                    var facet = exportNode.Facet.ToLowerInvariant();
                    var facetKey = facet switch {
                        "read" or "reads" => "reads",
                        "action" or "actions" => "actions",
                        "binding" or "bindings" => "bindings",
                        _ => facet
                    };

                    // A re-export names what a module instance of this scope declares, `child.score`.
                    AppendExportFacet(
                        facetKey: facetKey,
                        names: exportNode.Names.Select(selector: name => (scope.TryQualify(qualified: out var instanceName, reference: name) ? instanceName : name)),
                        scope: scope,
                        span: exportNode.Span,
                        target: target
                    );
                    break;
                }

            case ExpressionStatementNode exprStmt: {
                    if (exprStmt.Expression is CallExpressionNode call) {
                        if (exprStmt.IsUse) {
                            ExpandModuleUse(call: call, invocation: out var invocation, scope: scope, statement: exprStmt, target: target);
                            HoistModuleTests(
                                call: call,
                                instance: (exprStmt.UseAlias ?? call.Name),
                                invocation: invocation,
                                scope: scope
                            );
                        } else {
                            ExpandTemplateInvocation(call, target, scope);
                        }
                    }
                    break;
                }

            case ForStatementNode loop:
                DocumentLowering.ExpandFor(
                    loop: loop,
                    scope: scope,
                    sink: ProcessStatement,
                    target: target
                );

                break;

            case ConditionalStatementNode branch:
                DocumentLowering.ExpandConditional(branch: branch, scope: scope, sink: ProcessStatement, target: target);

                break;

            // A member whose name is computed lowers as the member it names, once a block: a loop writing one member an
            // iteration names each differently, and a name taken twice is refused rather than overwritten.
            case PropertyNode { NameExpression: { } computed } named: {
                    var name = DocumentLowering.ComputedText(expression: computed, scope: scope, what: "A computed member name");

                    if (name.Length == 0) {
                        break;
                    }
                    if (target.ContainsKey(propertyName: name)) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.DuplicateName,
                            message: DiagnosticText.Compose(
                                fix: "Compute a name no other member of the block takes",
                                problem: $"The block already has a member named '{name}'"
                            ),
                            span: named.Span
                        );

                        break;
                    }

                    ProcessStatement(scope: scope, statement: (named with { Name = name, NameExpression = null }), target: target);

                    break;
                }

            case PropertyNode propNode: {
                    if (RefusesRawGraphParameters(name: propNode.Name, scope: scope, span: propNode.Span)) {
                        break;
                    }

                    var childPointer = DocumentJsonPointer.Child(name: propNode.Name, pointer: scope.CurrentPointer);
                    var offset = ((target[propNode.Name] is JsonArray existing) ? existing.Count : 0);

                    scope.SourceMap?.Register(
                        jsonPointer: childPointer,
                        span: propNode.Span
                    );

                    if (
                        (propNode.Value is ArrayExpressionNode or CallExpressionNode) &&
                        (DocumentLowering.MemberContext(scope: scope) is Type holder) &&
                        (WorldSectionRows.SectionOf(holder: holder, member: propNode.Name) is { } section)
                    ) {
                        LowerSectionRows(
                            pointer: childPointer,
                            property: propNode,
                            scope: scope,
                            section: section,
                            target: target
                        );
                        break;
                    }

                    var holderContext = DocumentLowering.MemberContext(scope: scope);
                    var lowered = DocumentLowering.LowerMember(
                        fieldKey: propNode.Name,
                        holder: holderContext,
                        holderName: null,
                        memberName: propNode.Name,
                        scope: scope,
                        value: propNode.Value,
                        sourcePointer: childPointer,
                        sourceIndexOffset: offset
                    );

                    var refined = scope.Vocabulary.RefineContext(context: holderContext, memberName: propNode.Name, scope: scope, value: DocumentValue.From(node: (lowered as JsonValue)));

                    if (!ReferenceEquals(objA: refined, objB: holderContext)) {
                        DocumentLowering.MemberContextAnnotation.Set(scope: scope, value: refined);
                    }

                    // An array written element by element maps each element to the text that wrote it, at the index it
                    // lands on once appended to whatever the member already held.
                    if (
                        (propNode.Value is ArrayExpressionNode authored) &&
                        !authored.Elements.Any(predicate: static element => (element is ForExpressionNode)) &&
                        (lowered is JsonArray elements) &&
                        (elements.Count == authored.Elements.Count)
                    ) {
                        for (var index = 0; (index < authored.Elements.Count); ++index) {
                            scope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(index: (offset + index), pointer: childPointer),
                                span: authored.Elements[index].Span
                            );
                        }
                    }
                    DocumentLowering.AssignMember(
                        key: propNode.Name,
                        scope: scope,
                        span: propNode.Span,
                        target: target,
                        value: lowered
                    );
                    break;
                }

            case RuleBlockNode ruleNode: {
                    LowerRuleBlock(
                        parent: target,
                        rule: ruleNode,
                        scope: scope
                    );
                    break;
                }

            case CellSetDeclarationNode setNode: {
                    LowerCellSetDeclaration(
                        parent: target,
                        scope: scope,
                        setNode: setNode
                    );
                    break;
                }

            case PatternDeclarationNode patternNode: {
                    LowerPatternDeclaration(
                        parent: target,
                        pattern: patternNode,
                        scope: scope
                    );
                    break;
                }

            case RuleScopeNode scopeNode: {
                    LowerRuleScope(
                        parent: target,
                        scope: scope,
                        scopeNode: scopeNode
                    );
                    break;
                }

            case StabilizeGroupNode stabilizeNode: {
                    LowerStabilizeGroup(
                        parent: target,
                        scope: scope,
                        stabilizeNode: stabilizeNode
                    );
                    break;
                }

            case WorkflowNode workflowNode: {
                    LowerWorkflow(
                        parent: target,
                        scope: scope,
                        workflowNode: workflowNode
                    );
                    break;
                }

            case AddonRequestNode reqNode: {
                    if (target["requests"] is not JsonArray reqArr) {
                        reqArr = [];
                        target["requests"] = reqArr;
                    }
                    var reqIdx = reqArr.Count;
                    var childPointer = DocumentJsonPointer.Child(index: reqIdx, pointer: DocumentJsonPointer.Child(name: "requests", pointer: scope.CurrentPointer));

                    scope.SourceMap?.Register(
                        jsonPointer: childPointer,
                        span: reqNode.Span
                    );
                    var reqObj = new JsonObject {
                        ["capability"] = reqNode.Capability,
                        ["subject"] = reqNode.Subject,
                    };

                    reqArr.AppendNode(item: reqObj);
                    break;
                }

            case AddonMemoryWatchNode watchNode: {
                    if (target["memoryWatches"] is not JsonArray watchArr) {
                        watchArr = [];
                        target["memoryWatches"] = watchArr;
                    }
                    var watchIdx = watchArr.Count;
                    var childPointer = DocumentJsonPointer.Child(index: watchIdx, pointer: DocumentJsonPointer.Child(name: "memoryWatches", pointer: scope.CurrentPointer));

                    scope.SourceMap?.Register(
                        jsonPointer: childPointer,
                        span: watchNode.Span
                    );
                    var watchObj = new JsonObject {
                        ["screen"] = watchNode.Screen,
                        ["address"] = watchNode.Address,
                        ["length"] = watchNode.WatchLength,
                    };

                    watchArr.AppendNode(item: watchObj);
                    break;
                }

            case ErrorStatementNode:
                // Parser error recovery placeholder; already recorded in DiagnosticBag
                break;

            case TestDeclarationNode test: {
                    if (IncludeTestsAnnotation.Read(scope: scope) is false) { break; }
                    // A test reaches no member of the document it is written in. It is collected against the
                    // scope and lowered once the document is finished, since a generated test world is that
                    // finished document plus what the test asked for.
                    if (!WorldDocumentView.IsRoot(scope: scope, target: target)) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.TestShapeInadmissible,
                            message: $"test '{test.Name}' is written inside another construct — a test states a whole world's or a whole module's behaviour, so it stands at the root of the document or the module body it is about",
                            span: test.Span
                        );

                        break;
                    }
                    CollectTest(
                        scope: scope,
                        test: test
                    );
                    break;
                }

            case StateTableDeclarationNode or StateSlotDeclarationNode or StatePileDeclarationNode or StateGridDeclarationNode: {
                    var keyword = (statement switch {
                        StateTableDeclarationNode => "table",
                        StateSlotDeclarationNode => "slot",
                        StatePileDeclarationNode => "pile",
                        _ => "grid",
                    });

                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.StateDeclarationOutsideWorld,
                        message: $"'{keyword}' is only legal directly inside 'state.world' — declarations in 'state.body', 'state.identity', or anywhere else are refused",
                        span: statement.Span
                    );
                    break;
                }

            case BlockNode blockNode: {
                    if (RefusesRawGraphParameters(name: blockNode.Identifier, scope: scope, span: blockNode.Span)) {
                        break;
                    }
                    LowerBlock(
                        block: blockNode,
                        parent: target,
                        scope: scope
                    );
                    break;
                }

            default:
                ReportUnrecognizedSectionStatement(admitted: "document members and described constructs", scope: scope, section: "document", stmt: statement);
                break;
        }
    }
    // The table names which arm a root construct's block takes; a block whose identifier names no root construct
    // — every block nested inside another construct — takes the generic path.
    private static void LowerBlock(BlockNode block, JsonObject parent, DocumentScope scope) {
        var id = block.Identifier;

        if (TryLowerCompositionEndpointBlock(block: block, parent: parent, scope: scope)) { return; }
        if ((id == "presenting") && WorldDocumentView.IsRoot(scope: scope, target: parent)) {
            LowerRowGroup(block: block, member: "presentationFrame", parent: parent, paths: PresentationRows, scope: scope);
            return;
        }
        if ((id == "group") && (block.Target is null) && (PrototypeRowAnnotation.Read(scope: scope) is true)) {
            LowerRowGroup(block: block, member: "group", parent: parent, paths: ShapeRows, scope: scope);
            return;
        }

        var blockPointer = DocumentJsonPointer.Child(name: id, pointer: scope.CurrentPointer);

        scope.SourceMap?.Register(
            jsonPointer: blockPointer,
            span: block.Span
        );

        var position = scope.Vocabulary.MemberContext(context: DocumentLowering.MemberContext(scope: scope), memberName: id);

        // A section holding only its rows has one spelling, the array of them.
        if (
            (block.Name is null) &&
            (block.Target is null) &&
            (block.NameExpression is null) &&
            (block.Statements is [PropertyNode { Name: WorldSectionRows.Member, Value: ArrayExpressionNode or CallExpressionNode }]) &&
            (DocumentLowering.MemberContext(scope: scope) is Type holder) &&
            (WorldSectionRows.SectionOf(holder: holder, member: id) is not null)
        ) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.SectionRowsWrapped,
                message: $"'{id} {{ rows … }}' holds only its rows, so it is written as the array of them: '{id} [ … ]'",
                span: block.Span
            );
        }

        // A construct with a lowering of its own reads its own grammar, so its body stands at no position; a
        // generic block stands at the member its identifier names. A root construct's keyword names that construct
        // only at the root of the document or module body being lowered, as a test's does: inside another construct
        // a block of that name is an ordinary member (a lattice field's `material`), never a root section. A shape is
        // also a construct of the creation document a prototype holds, so it is read as one at any depth.
        var arm = WorldConstructs.Table.RootArmOf(keyword: id);

        if ((arm is not (null or WorldRootArm.Shapes)) && !WorldDocumentView.IsRoot(scope: scope, target: parent)) {
            arm = null;
        }
        var lowered = DocumentLowering.At(context: null, scope: scope, lower: () => (arm ?? WorldRootArm.Field) switch {
            WorldRootArm.Addons => LowerRowCollectionBlock(
                block: block,
                hashed: true,
                member: "addons",
                parent: parent,
                row: typeof(WorldAddonRow),
                scope: scope
            ),
            WorldRootArm.Cartridge => LowerCartridgeBlock(
                block: block,
                blockPointer: blockPointer,
                parent: parent,
                scope: scope
            ),
            WorldRootArm.Materials => LowerRowCollectionBlock(
                block: block,
                hashed: false,
                member: "materials",
                parent: parent,
                scope: scope
            ),
            WorldRootArm.Placements => LowerPlacementsBlock(
                block: block,
                parent: parent,
                scope: scope
            ),
            WorldRootArm.Prototypes => LowerPrototypesBlock(
                block: block,
                parent: parent,
                scope: scope
            ),
            WorldRootArm.Shapes => LowerShapeBlock(
                block: block,
                parent: parent,
                scope: scope
            ),
            WorldRootArm.State => LowerStateSectionBlock(
                block: block,
                parent: parent,
                scope: scope
            ),
            WorldRootArm.Views => LowerViewsSectionBlock(
                block: block,
                blockPointer: blockPointer,
                parent: parent,
                scope: scope
            ),
            // Written as a statement of its own kind rather than as a block, so no block reaches these; the
            // compile-time layer reaches no document member at all, and `Field` IS the generic path.
            WorldRootArm.CompileTime or WorldRootArm.Field or WorldRootArm.Patterns or WorldRootArm.RuleGroups or WorldRootArm.Rules or WorldRootArm.Sets => false,
            // An arm added to the description with no lowering here throws by name at the first document that
            // takes it, which is what `ConstructRootArmLawTests` drives one probe per root construct to reach.
            _ => throw new NotSupportedException(message: $"'{id}' takes a root arm this lowering has no case for."),
        });

        if (lowered) {
            return;
        }

        if ((position is Type spatialType) && (spatialType == typeof(Puck.SignedDistance.SdfSpatialDefinition))) {
            var oldPointerSpatial = scope.CurrentPointer;

            scope.CurrentPointer = blockPointer;
            var spatialJson = (WorldShadeLowering.IsDocumentForm(members: block.Statements.Select(selector: static statement => statement switch {
                PropertyNode property => property.Name,
                BlockNode nested => nested.Identifier,
                _ => string.Empty,
            }))
                ? DocumentLowering.Write(value: WorldShadeLowering.AdmitSpatial(scope: scope, span: block.Span, value: DocumentValue.From(node: DocumentLowering.At(context: position, lower: () => LowerBlockToObject(block: block, scope: scope), scope: scope))))
                : DocumentLowering.Write(value: WorldShadeLowering.LowerSpatialBlock(block: block, scope: scope)));

            scope.CurrentPointer = oldPointerSpatial;
            DocumentLowering.AssignMember(
                key: id,
                scope: scope,
                span: block.Span,
                target: parent,
                value: spatialJson
            );
            return;
        }

        var oldPointer = scope.CurrentPointer;

        scope.CurrentPointer = blockPointer;
        var blockObj = DocumentLowering.At(
            context: position,
            lower: () => ((ReferenceEquals(objA: position, objB: InteractionsModel) && (position is not null))
                ? WithInteractionSides(lower: () => LowerBlockToObject(block: block, scope: scope), scope: scope)
                : LowerBlockToObject(block: block, scope: scope)
            ),
            scope: scope
        );

        scope.CurrentPointer = oldPointer;

        if (DocumentLowering.ResolveBlockName(
            block: block,
            scope: scope
        ) is { } resolvedblockObj) {
            blockObj["name"] = resolvedblockObj;
        }
        if (block.Target is not null) {
            blockObj["target"] = block.Target;
        }

        if (
            string.Equals(a: id, b: "exports", comparisonType: StringComparison.Ordinal) &&
            WorldDocumentView.IsRoot(scope: scope, target: parent)
        ) {
            MergeExportsObject(incoming: blockObj, scope: scope, span: block.Span, target: parent);
            return;
        }

        DocumentLowering.AssignMember(
            key: id,
            scope: scope,
            span: block.Span,
            target: parent,
            value: blockObj
        );
    }
    // Appends one facet's exported names into `target["exports"][facetKey]`. Names already exported by an earlier
    // `export` statement or `exports { }` block are not duplicated (so two templates exporting the same binding compose
    // cleanly), while duplicates authored within a single statement or block are preserved for schema validation. Each
    // appended name is registered at its own pointer so a refusal of that export lands on the line that wrote it.
    private static void AppendExportFacet(JsonObject target, string facetKey, IEnumerable<string> names, DocumentScope scope, SourceSpan span) {
        if (target["exports"] is not JsonObject exportsObj) {
            exportsObj = [];
            target["exports"] = exportsObj;
        }
        if (exportsObj[facetKey] is not JsonArray facetArr) {
            facetArr = [];
            exportsObj[facetKey] = facetArr;
        }

        var existing = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var entry in facetArr) {
            if ((entry is JsonValue value) && value.TryGetValue<string>(value: out var text)) {
                _ = existing.Add(item: text);
            }
        }

        var facetPointer = DocumentJsonPointer.Child(name: facetKey, pointer: DocumentJsonPointer.Child(name: "exports", pointer: scope.CurrentPointer));

        foreach (var name in names) {
            if (!existing.Contains(item: name)) {
                scope.SourceMap?.Register(jsonPointer: DocumentJsonPointer.Child(index: facetArr.Count, pointer: facetPointer), span: span);
                facetArr.AppendNode(item: JsonValue.Create(value: name));
            }
        }
    }
    // Merges an `exports { ... }` block into `target["exports"]`, appending each facet list onto any earlier `exports`
    // block or `export` statement rather than overwriting it.
    private static void MergeExportsObject(JsonObject target, JsonObject incoming, DocumentScope scope, SourceSpan span) {
        if (target["exports"] is not JsonObject exportsObj) {
            exportsObj = [];
            target["exports"] = exportsObj;
        }

        foreach (var (facetKey, node) in incoming.ToArray()) {
            if (node is JsonArray incomingArr) {
                var names = new List<string>(capacity: incomingArr.Count);

                foreach (var entry in incomingArr) {
                    if ((entry is JsonValue value) && value.TryGetValue<string>(value: out var text)) {
                        names.Add(item: text);
                    }
                }
                AppendExportFacet(facetKey: facetKey, names: names, scope: scope, span: span, target: target);
            } else {
                exportsObj[facetKey] = node?.DeepClone();
            }
        }
    }
    // `views { layout … pipeline … seatRig … seatControl { … } }` — each child has its own semantic mapping, so
    // the section's body is walked rather than lowered key by key.
    private static bool LowerViewsSectionBlock(BlockNode block, JsonObject parent, DocumentScope scope, string blockPointer) {
        var viewsObj = ((parent["views"] as JsonObject) ?? []);

        parent["views"] = viewsObj;

        var oldPointer = scope.CurrentPointer;

        scope.CurrentPointer = blockPointer;
        _ = DocumentLowering.At(
            context: WorldDocumentVocabulary.Relaxed(modelType: typeof(WorldViewDefaults)),
            lower: () => {
                foreach (var (stmt, stmtScope) in DocumentLowering.ExpandBody(
                    statements: block.Statements,
                    scope: scope,
                    inRuleBody: false
                )) {
                    ProcessViewsStatement(
                        scope: stmtScope,
                        stmt: stmt,
                        viewsObj: viewsObj
                    );
                }

                return true;
            },
            scope: scope
        );
        scope.CurrentPointer = oldPointer;

        return true;
    }
    // One `addon { }`/`material { }` block, appended to the named root array under its own pointer. An addon lowers at
    // its model type, so its module path written by a template in another directory is re-expressed for the document,
    // and additionally resolves its content hash.
    private static bool LowerRowCollectionBlock(BlockNode block, JsonObject parent, DocumentScope scope, string member, bool hashed, Type? row = null) {
        var rowObj = AppendNamedBlock(
            block: block,
            context: row,
            scope: scope,
            target: parent,
            targetKey: member
        );

        if (hashed) {
            ResolveAddonHash(
                addon: rowObj,
                isAddon: true,
                scope: scope,
                span: block.Span
            );
        }

        return true;
    }
    private static bool LowerCartridgeBlock(BlockNode block, JsonObject parent, DocumentScope scope, string blockPointer) {
        var oldPointer = scope.CurrentPointer;

        scope.CurrentPointer = blockPointer;
        var cartObj = DocumentLowering.At(
            context: WorldDocumentVocabulary.CartridgePosition,
            lower: () => LowerBlockToObject(
                block: block,
                scope: scope
            ),
            scope: scope
        );

        scope.CurrentPointer = oldPointer;

        ResolveAddonHash(
            addon: cartObj,
            isAddon: false,
            scope: scope,
            span: block.Span
        );
        DocumentLowering.AssignMember(key: "cartridge", scope: scope, span: block.Span, target: parent, value: cartObj);

        return true;
    }

    private static readonly Type? InteractionsModel = WorldCallArguments.MemberType(member: "interactions", owner: typeof(WorldDefinition));

    // An interaction binds the instance on each of its sides as `left` and `right`, so a pool field its effects
    // name is written `left.field` exactly as a rule writes a claimed instance's.
    private static T WithInteractionSides<T>(DocumentScope scope, Func<T> lower) {
        var bindings = PoolBindings(scope: scope).Names;
        var left = bindings.Add(item: "left");
        var right = bindings.Add(item: "right");

        try {
            return lower();
        } finally {
            if (left) {
                _ = bindings.Remove(item: "left");
            }
            if (right) {
                _ = bindings.Remove(item: "right");
            }
        }
    }

    internal static bool TryLowerInteractionValue(ExpressionNode expression, DocumentScope scope, string? fieldKey, out JsonNode? value) {
        value = null;
        if ((DocumentLowering.MemberContext(scope: scope) is not Type model) || ((model != typeof(WorldInteractionsSection)) && (model != typeof(WorldInteraction)))) {
            return false;
        }
        var bindings = PoolBindings(scope: scope).Names;

        if (bindings.Contains(item: "left") && bindings.Contains(item: "right")) {
            return false;
        }

        value = LowerWithInteractionSides(expression: expression, fieldKey: fieldKey, scope: scope);
        return true;
    }

    // Its own method so the closure is built only for a value that binds the sides, never on the way past for
    // every value lowered.
    private static JsonNode? LowerWithInteractionSides(ExpressionNode expression, DocumentScope scope, string? fieldKey) => WithInteractionSides(
        lower: () => DocumentLowering.LowerValue(expr: expression, fieldKey: fieldKey, scope: scope),
        scope: scope
    );

    // `group "door" { shape …; shape … }` in a creation: its statements lower into the creation as if written in its
    // place, and every shape they write joins the group by its name, which the creation numbers when its document is
    // canonicalized (WorldDocumentMembers.NumberNamedGroups). A group composes in a scope of its own, so its booleans
    // reach only its own members (CreationStampEmitter.GroupRuns). A shape that names a group of its own keeps it.
    private static readonly string[][] ShapeRows = [["shapes"]];
    private static readonly string[][] PresentationRows = [["placements"], ["screens"], ["looks"], ["render", "lighting", "lights"]];

    private static JsonArray? GroupRows(JsonObject root, string[] path) {
        JsonNode? node = root;

        foreach (var name in path) { node = (node as JsonObject)?[name]; }
        return ((node as JsonArray) ?? ((node as JsonObject)?["rows"] as JsonArray));
    }
    private static void LowerRowGroup(BlockNode block, JsonObject parent, DocumentScope scope, string member, string[][] paths) {
        var name = DocumentLowering.ResolveBlockName(block: block, scope: scope);

        if (name is not { Length: > 0 }) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: $"'{block.Identifier}' requires a name.", span: block.Span);
            return;
        }
        var starts = Array.ConvertAll(array: paths, converter: path => (GroupRows(path: path, root: parent)?.Count ?? 0));

        LowerMembers(block: block, parent: parent, scope: scope);
        for (var i = 0; (i < paths.Length); i++) {
            if (GroupRows(root: parent, path: paths[i]) is not { } rows) { continue; }
            for (var row = starts[i]; (row < rows.Count); row++) {
                if ((rows[row] is JsonObject item) && !item.ContainsKey(propertyName: member)) { item[member] = name; }
            }
        }
    }
    private static void LowerMembers(BlockNode block, JsonObject parent, DocumentScope scope) {
        var active = scope;

        foreach (var statement in block.Statements) {
            if (statement is LetNode binding) { active = DocumentLowering.BindLocalLet(binding: binding, scope: active); } else { ProcessStatement(scope: active, statement: statement, target: parent); }
        }
    }
    private static JsonObject LowerBlockToObject(BlockNode block, DocumentScope scope) {
        var obj = new JsonObject();

        LowerMembers(block: block, parent: obj, scope: scope);
        return obj;
    }
    private static JsonNode? LowerExpression(ExpressionNode expr, DocumentScope scope, string? fieldKey = null) =>
        DocumentLowering.LowerValue(
            expr: expr,
            fieldKey: fieldKey,
            scope: scope
        );
    private static List<(StatementNode Statement, DocumentScope Scope)> ExpandRootStatements(
        IReadOnlyList<StatementNode> statements,
        DocumentScope scope,
        DiagnosticBag diagnostics
    ) {
        var expanded = new List<(StatementNode Statement, DocumentScope Scope)>(capacity: statements.Count);

        foreach (var statement in statements) {
            try {
                foreach (var produced in DocumentLowering.ExpandBody(
                    statements: [statement],
                    scope: scope,
                    inRuleBody: false,
                    indexedTopLevel: true
                )) {
                    expanded.Add(item: produced);
                }
            } catch (DocumentEvaluationException error) {
                diagnostics.Report(diagnostic: error.ToDiagnostic());
                if ((error.Code == PuckDiagnosticCodes.EvaluationLimit) && (scope.Budget.Work >= DocumentEvaluationBudget.WorkLimit)) {
                    break;
                }
            }
        }

        return expanded;
    }
    // A template call at a statement position: its body expands into an overlay, a fresh object with source-map entries
    // of its own, standing for the root when the call does (WorldDocumentView.StandIn), and one merge lands it in the
    // target (MergeOverlay). The overlay is the one thing the body writes into, so what the expansion wrote is the
    // overlay and its entries.
    private static DocumentKeptEvaluations.ExpansionStamp? ReplayTemplateInvocation(CallExpressionNode call, JsonObject landing, DocumentScope scope, JsonObject? prefix) {
        if (prefix is null) { return ExpandTemplateInvocation(call: call, proving: true, scope: scope, target: landing); }
        using var standing = WorldDocumentView.StandIn(overlay: prefix, scope: scope, target: landing);

        return ExpandTemplateInvocation(call: call, proving: true, scope: scope, target: prefix);
    }
    private static DocumentKeptEvaluations.ExpansionStamp? ExpandTemplateInvocation(CallExpressionNode call, JsonObject target, DocumentScope scope, bool proving = false) {
        var overlay = new JsonObject();
        var pointer = scope.CurrentPointer;

        using (WorldDocumentView.StandIn(overlay: overlay, scope: scope, target: target)) {
            var isolated = scope.SourceMap?.PushIsolatedEntries();

            try {
                var context = (((PlacementRowAnnotation.Read(scope: scope) is not null) ||
                    (PrototypeRowAnnotation.Read(scope: scope) is true) ||
                    (InRuleAnnotation.Read(scope: scope) is true) ||
                    (RuleLocalsOf(scope: scope) is not null) ||
                    (scope.RuleBinders.Count != 0))
                    ? null : $"{WorldDocumentView.IsRoot(scope: scope, target: target)}:{(IncludeTestsAnnotation.Read(scope: scope) is not false)}:{TemplatePoolBindings(scope: scope)}");

                return DocumentLowering.ExpandTemplateOverlay(
                    call: call,
                    context: context,
                    entries: isolated,
                    landing: target,
                    overlay: ref overlay,
                    proving: proving,
                    replay: ReplayTemplateInvocation,
                    scope: scope,
                    sink: ProcessStatement
                );
            } finally {
                isolated?.Dispose();
                if (!proving) { MergeOverlay(entries: isolated?.Entries, overlay: overlay, pointer: pointer, scope: scope, target: target); }
            }
        }
    }

    [ThreadStatic]
    private static Dictionary<string, string>? OverlayMemberNames;

    // Lands an overlay in its target as lowering its body in place would have left both: each member assigned as it was
    // written (DocumentLowering.AssignMembers), and each source-map entry the body registered under the target's pointer
    // registered again where its node lands, a row appended to an array the target held moved by that array's length.
    private static void MergeOverlay(JsonObject target, JsonObject overlay, string pointer, IReadOnlyDictionary<string, SourceOrigin>? entries, DocumentScope scope) {
        List<(string Landing, SourceOrigin Origin)>? landed = null;

        // Where each entry's node lands is read before the merge moves anything, since a row's place depends on the rows
        // the target held before it.
        if ((entries is { Count: > 0 }) && (scope.SourceMap is not null)) {
            var names = (OverlayMemberNames ??= new(comparer: StringComparer.Ordinal));
            var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();

            landed = new(capacity: entries.Count);
            foreach (var (source, origin) in entries) {
                if (Landing(names: lookup, source: source) is { } landing) { landed.Add(item: (landing, origin)); }
            }
            names.Clear();
        }
        DocumentLowering.AssignMembers(incoming: overlay, scope: scope, target: target);
        if (landed is null) { return; }
        foreach (var (landing, origin) in landed) {
            scope.SourceMap!.Register(jsonPointer: landing, origin: origin);
        }

        // The pointer an entry's node lands at: each member under its own name, a row of an array the target already
        // holds after that array's rows; null for an entry that names no node of the overlay. Only the first array the
        // path passes that the target holds moves (a row appended there is new beneath it), so the pointer is the
        // entry's own with that one index replaced.
        string? Landing(string source, Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> names) {
            if (!source.StartsWith(comparisonType: StringComparison.Ordinal, value: pointer) || ((source.Length > pointer.Length) && (source[pointer.Length] != '/'))) {
                return null;
            }
            JsonNode? node = overlay;
            JsonNode? below = target;
            var at = pointer.Length;
            (int Start, int End, int Index)? moved = null;

            while (at < source.Length) {
                var end = source.IndexOf(startIndex: (at + 1), value: '/');

                end = ((end < 0) ? source.Length : end);
                var segment = source.AsSpan(length: ((end - at) - 1), start: (at + 1));

                switch (node) {
                    case JsonObject members: {
                            if (!names.TryGetValue(key: segment, value: out var name)) {
                                var encoded = segment.ToString();

                                name = (segment.Contains(value: '~') ? DocumentJsonPointer.Unescape(value: encoded) : encoded);
                                names.Dictionary.Add(key: encoded, value: name);
                            }

                            if (!members.TryGetPropertyValue(jsonNode: out var member, propertyName: name)) { return null; }
                            below = (below as JsonObject)?[name];
                            node = member;
                            break;
                        }
                    case JsonArray rows when (int.TryParse(s: segment, style: System.Globalization.NumberStyles.None, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var index) && (index < rows.Count) && ((segment.Length == 1) || (segment[0] != '0'))): {
                            if ((below is JsonArray held) && (moved is null)) { moved = ((at + 1), end, (held.Count + index)); }
                            below = null;
                            node = rows[index];
                            break;
                        }
                    default:
                        return null;
                }
                at = end;
            }
            if (moved is not { } shift) { return source; }
            Span<char> ordinal = stackalloc char[11];

            _ = shift.Index.TryFormat(destination: ordinal, charsWritten: out var length, provider: System.Globalization.CultureInfo.InvariantCulture);
            return string.Concat(str0: source.AsSpan(length: shift.Start, start: 0), str1: ordinal[..length], str2: source.AsSpan(start: shift.End));
        }
    }

    internal static bool ReadModuleExports(string name, IReadOnlyList<string> required, SourceSpan span, DocumentScope scope) {
        var expanded = new JsonObject();
        var call = new CallExpressionNode(Name: name, Arguments: [], Offset: span.Offset, Length: span.Length, Line: span.Line, Column: span.Column);
        var annotations = CreateModuleAnnotations(expanded: expanded, scope: scope);
        // A probe's own aliases, generated names and discovered texts start empty and are dropped with it.
        annotations.ForgetCatalog(name: ModuleAliasesAnnotation);
        annotations.ForgetCatalog(name: GeneratedNamesAnnotation);
        annotations.ForgetCatalog(name: DiscoveredEmbeddingsAnnotation);
        IncludeTestsAnnotation.Set(annotations: annotations, value: false);
        if (AssetContextAnnotation.Read(scope: scope) is { } assets) {
            AssetContextAnnotation.Set(annotations: annotations, value: new Assets.AssetCompilationContext(rootSourcePath: assets.RootSourcePath, updateLock: assets.UpdateLock));
        }
        var probe = scope.WithConstants(invocationConstants: scope.Constants, annotations: annotations, diagnostics: new DiagnosticBag());
        using var entries = scope.SourceMap?.PushIsolatedEntries();

        ExpandModuleUse(statement: new ExpressionStatementNode(Expression: call, Offset: span.Offset, Length: span.Length, Line: span.Line, Column: span.Column) { IsUse = true },
            call: call, target: expanded, scope: probe, invocation: out var invocation, requiredExports: required);
        // A probe that ran out of evaluation budget cannot say what the module exports: the limit is the author's
        // refusal, never a claim that the argument breaks the contract.
        if (probe.Diagnostics.FirstOrDefault(predicate: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.EvaluationLimit)) is { } limit) {
            scope.Diagnostics.Report(diagnostic: limit);
            return true;
        }
        return ((invocation is not null) && !probe.Diagnostics.HasErrors);
    }

    private static void ExpandModuleUse(ExpressionStatementNode statement, CallExpressionNode call, JsonObject target, DocumentScope scope, out DocumentScope? invocation, IReadOnlyList<string>? requiredExports = null) {
        var expanded = new JsonObject();
        var replacements = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var moduleAnnotations = CreateModuleAnnotations(expanded: expanded, scope: scope);
        Dictionary<string, SourceOrigin> expandedSpans;
        DocumentScope? expansionScope = null;

        invocation = null;

        var before = scope.Diagnostics.ReportedErrors;

        using (scope.SourceMap?.PushOrigin(moduleInstance: (statement.UseAlias ?? call.Name)))
        using (scope.SourceMap?.PushIsolatedEntries()) {
            var collected = new List<(StatementNode Statement, DocumentScope Scope)>();

            DocumentLowering.ExpandTemplate(
                call,
                expanded,
                scope,
                (bodyStmt, _, bodyScope) => collected.Add(item: (bodyStmt, bodyScope)),
                moduleAnnotations,
                (parameter, value, bindingScope) => PreserveExternalReference(invocationAnnotations: moduleAnnotations, parameter: parameter, replacements: replacements, scope: bindingScope, value: value),
                (invocationScope, statements) => {
                    expansionScope = invocationScope;
                    RegisterDirectEnums(scope: invocationScope, statements: statements);
                }
            );
            if (expansionScope is not null) {
                // Entering the module's origin re-enters its expansion level, so the body's statements, a nested `use`
                // among them, lower beneath it and a chain of modules nests against the same DepthLimit a chain of
                // templates does.
                using var moduleOrigin = expansionScope.EnterOrigin();
                var expandedModuleStatements = ExpandRootStatements(
                    statements: [.. collected.Select(selector: static pair => pair.Statement)],
                    scope: expansionScope,
                    diagnostics: scope.Diagnostics
                );

                IndexExpandedDeclarations(expandedRoot: expandedModuleStatements, scope: expansionScope);
                foreach (var (modStmt, modScope) in expandedModuleStatements) {
                    using var modOrigin = modScope.EnterOrigin();

                    ProcessStatement(scope: modScope, statement: modStmt, target: expanded);
                }
                ValidatePoolBindingCollisions(root: expanded, scope: expansionScope);
                EmitStateFamilies(root: expanded, scope: expansionScope);
                MaterializeDeclaredEnums(root: expanded, scope: expansionScope);
            }
            expandedSpans = CaptureExpandedSpans(node: expanded, sourceMap: scope.SourceMap);
        }
        invocation = expansionScope;

        if (statement.UseAlias is { } alias) {
            var aliasesByTarget = ModuleAliases(scope: scope);
            // Aliases are one namespace per object the uses land in, an overlay's being its target's.
            var landing = WorldDocumentView.Landing(scope: scope, target: target);

            if (!aliasesByTarget.TryGetValue(key: landing, value: out var aliases)) {
                aliases = new HashSet<string>(comparer: StringComparer.Ordinal);
                aliasesByTarget[landing] = aliases;
            }
            if (!aliases.Add(item: alias)) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: $"Module alias '{alias}' is used more than once.", span: statement.Span);
                return;
            }
            // `alias.name` reads the instance, so the alias cannot also be a row or constant the scope reads by name.
            if (
                scope.DeclaredRows.ContainsKey(key: alias) ||
                scope.Constants.ContainsKey(key: alias)
            ) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.ModuleAliasShadowsName,
                    message: $"module alias '{alias}' is spelled like a row or constant this scope declares, so '{alias}.name' would read both the instance's name and a cell or member of '{alias}'; rename one of them",
                    span: statement.Span
                );
                return;
            }
        }
        if ((expansionScope is null) || (scope.Diagnostics.ReportedErrors != before)) { return; }

        var required = (requiredExports ?? scope.RequiredModuleExports(name: call.Name));

        if ((required.Count > 0) && !WorldModuleExports.Provides(module: expanded, required: required)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue,
                message: $"Module argument '{call.Name}' must supply a module exporting {string.Join(separator: ", ", values: required)}.",
                span: statement.Span);
            return;
        }

        if (statement.UseAlias is { } instance) {
            if (!WorldModuleNamespace.TryApply(alias: instance, module: expanded, qualified: out var qualified, reason: out var reason)) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: $"Module instance '{instance}' cannot be expanded: {reason}", span: statement.Span);
                return;
            }
            foreach (var name in qualified) {
                _ = Generated(name: name, scope: scope);
            }
            QualifyCompositionGrounds(alias: instance, module: expanded);
        }
        if (!WorldModuleNamespace.TryRestoreReferences(module: expanded, reason: out var restoreReason, replacements: replacements)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: $"Module arguments cannot be restored: {restoreReason}", span: statement.Span);
            return;
        }
        var moduleName = (statement.UseAlias ?? call.Name);

        if (!WorldModuleExports.TryTake(module: expanded, moduleName: moduleName, exports: out var exports, reason: out var exportReason)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: exportReason, span: statement.Span);
            return;
        }
        if (!exports.IsEmpty && !exports.TryValidate(declared: WorldModuleExports.Declared(module: expanded), facet: out var exportFacet, index: out var exportIndex, reason: out var undeclared)) {
            var pointer = DocumentJsonPointer.Child(index: exportIndex, pointer: DocumentJsonPointer.Child(name: WorldExports.MemberOf(facet: exportFacet)[(WorldExports.MemberName.Length + 1)..], pointer: DocumentJsonPointer.Child(name: WorldExports.MemberName, pointer: "")));

            // The export belongs to the module's source, so the refusal lands on the line that wrote it.
            using var exportOrigin = expansionScope.EnterOrigin();

            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.InvalidValue,
                message: $"{moduleName}: {undeclared}",
                span: (expandedSpans.TryGetValue(key: pointer, value: out var exportSite) ? exportSite.Span : statement.Span)
            );
            return;
        }
        if (expanded["state"] is JsonObject state) { PublishStateNames(scope: scope, state: state); }
        // A use without an alias stamps the module's names where it stands, so its records and pools are the using
        // scope's own: a static slot such as `pieces[0].cell` reads the same beside the use as inside the module.
        if (statement.UseAlias is null) {
            foreach (var (record, definition) in GetOrCreateRecords(scope: expansionScope)) {
                GetOrCreateRecords(scope: scope).TryAdd(key: record, value: definition);
            }
            foreach (var (pool, record) in GetOrCreateRecordPools(scope: expansionScope)) {
                GetOrCreateRecordPools(scope: scope).TryAdd(key: pool, value: record);
            }
        }

        MergeExpandedModule(expanded: expanded, origin: statement, pointer: "", scope: scope, spans: expandedSpans, target: target);
    }
    // Publishes the rows, gates and pools a lowered state object declares into the scope's catalogs: the state the
    // document's imports declare before it lowers, and a used module's once it has expanded.
    private static void PublishStateNames(JsonObject state, DocumentScope scope) {
        if (state["world"] is JsonArray rows) {
            foreach (var row in rows.OfType<JsonObject>()) {
                if (row["name"]?.GetValue<string>() is { } name) {
                    RecordCatalogName(catalogName: "DeclaredRows", name: name, scope: scope);
                    if (string.Equals(a: row["kind"]?.GetValue<string>(), b: "Bool", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        RecordCatalogName(catalogName: "DeclaredGates", name: name, scope: scope);
                    }
                }
            }
        }
        foreach (var member in ((ReadOnlySpan<string>)["pools", "pairPools"])) {
            if (state[member] is not JsonArray pools) { continue; }
            foreach (var pool in pools.OfType<JsonObject>()) {
                if (pool["name"]?.GetValue<string>() is { } name) {
                    RecordCatalogName(catalogName: "DeclaredPools", name: name, scope: scope);
                    RecordCatalogName(catalogName: "DeclaredRows", name: name, scope: scope);
                }
            }
        }
    }
    private static DocumentAnnotations CreateModuleAnnotations(DocumentScope scope, JsonObject expanded) {
        var annotations = new DocumentAnnotations();

        WorldDocumentView.Install(annotations: annotations, root: expanded);

        // A module's declared names start as the using scope's and change apart from them.
        scope.DeclaredRows.Catalog.CopyInto(annotations: annotations);
        scope.DeclaredPools.Catalog.CopyInto(annotations: annotations);
        scope.DeclaredGates.Catalog.CopyInto(annotations: annotations);
        foreach (var shared in ((ReadOnlySpan<DocumentAnnotation>)[IncludeTestsAnnotation, EmbeddingLockAnnotation, AssetContextAnnotation, WorldDocumentVocabulary.DocumentDirectoryAnnotation, DocumentLowering.MemberContextAnnotation])) {
            annotations.Share(key: shared, source: scope.Annotations);
        }
        foreach (var catalog in ((ReadOnlySpan<string>)[DiscoveredEmbeddingsAnnotation, GeneratedNamesAnnotation, ModuleAliasesAnnotation])) {
            annotations.ShareCatalog(name: catalog, source: scope.Annotations);
        }
        return annotations;
    }
    private static ExpressionNode PreserveExternalReference(
        TemplateParameterNode parameter,
        ExpressionNode value,
        DocumentScope scope,
        DocumentAnnotations invocationAnnotations,
        Dictionary<string, string> replacements
    ) {
        if ((parameter.Kind is not ("Row" or "Pool" or "Gate")) ||
            (DocumentLowering.LowerValue(value, scope) is not JsonValue leaf) ||
            !leaf.TryGetValue<string>(value: out var externalName)) {
            return value;
        }
        while (replacements.TryGetValue(key: externalName, value: out var capturedName)) { externalName = capturedName; }

        // The placeholder is a generated name, `arg$<n>`, so no name a document declares can be one; the only names
        // it must step around are the placeholders an enclosing expansion already stands in the catalogs.
        var occupied = scope.DeclaredRows;

        string placeholder;
        var ordinal = replacements.Count;

        do { placeholder = GeneratedName.Join("arg", (ordinal++).ToString(provider: System.Globalization.CultureInfo.InvariantCulture)); } while (occupied.ContainsKey(key: placeholder) || replacements.ContainsKey(key: placeholder));
        replacements.Add(key: placeholder, value: externalName);
        if (parameter.Kind is "Row" or "Gate" or "Pool") { _ = DocumentCatalog<bool>.In(annotations: invocationAnnotations, name: DocumentScope.DeclaredRowsName).TryAdd(key: placeholder, value: true); }
        if (parameter.Kind == "Pool") { _ = DocumentCatalog<bool>.In(annotations: invocationAnnotations, name: DocumentScope.DeclaredPoolsName).TryAdd(key: placeholder, value: true); }
        if (parameter.Kind == "Gate") { _ = DocumentCatalog<bool>.In(annotations: invocationAnnotations, name: DocumentScope.DeclaredGatesName).TryAdd(key: placeholder, value: true); }
        return new LiteralExpressionNode(
            Value: placeholder,
            Offset: value.Offset,
            Length: value.Length,
            Line: value.Line,
            Column: value.Column
        );
    }
    private static Dictionary<string, SourceOrigin> CaptureExpandedSpans(JsonNode node, SourceMap? sourceMap) {
        var spans = new Dictionary<string, SourceOrigin>(comparer: StringComparer.OrdinalIgnoreCase);

        Visit(current: node, pointer: "");
        return spans;

        void Visit(JsonNode current, string pointer) {
            if (sourceMap?.TryGetOrigin(jsonPointer: pointer, origin: out var origin, includeValues: true) == true) { spans[pointer] = origin; }
            if (current is JsonObject obj) {
                foreach (var entry in obj) { if (entry.Value is not null) { Visit(current: entry.Value, pointer: DocumentJsonPointer.Child(name: entry.Key, pointer: pointer)); } }
            } else if (current is JsonArray array) {
                for (var index = 0; (index < array.Count); index++) { if (array[index] is { } child) { Visit(current: child, pointer: DocumentJsonPointer.Child(index: index, pointer: pointer)); } }
            }
        }
    }
    private static void MergeExpandedModule(JsonObject target, JsonObject expanded, StatementNode origin, DocumentScope scope, IReadOnlyDictionary<string, SourceOrigin> spans, string pointer) {
        foreach (var entry in expanded.ToList()) {
            if ((target[entry.Key] is JsonArray targetArray) && (entry.Value is JsonArray expandedArray)) {
                var sourceIndex = 0;

                var items = expandedArray.ToArray();

                expandedArray.Clear();
                foreach (var item in items) {
                    var targetIndex = targetArray.Count;

                    targetArray.AppendNode(item: item);
                    RegisterTree(node: item, sourcePointer: DocumentJsonPointer.Child(index: sourceIndex, pointer: DocumentJsonPointer.Child(name: entry.Key, pointer: pointer)), targetPointer: DocumentJsonPointer.Child(index: targetIndex, pointer: DocumentJsonPointer.Child(name: entry.Key, pointer: pointer)));
                    sourceIndex++;
                }
            } else if ((target[entry.Key] is JsonObject targetObject) && (entry.Value is JsonObject expandedObject)) {
                MergeExpandedModule(target: targetObject, expanded: expandedObject, origin: origin, scope: scope, spans: spans, pointer: DocumentJsonPointer.Child(name: entry.Key, pointer: pointer));
            } else if (target.ContainsKey(propertyName: entry.Key)) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: $"Expanded module writes document member '{entry.Key}' more than once.", span: origin.Span);
            } else {
                expanded.Remove(propertyName: entry.Key);
                target[entry.Key] = entry.Value;
                if (entry.Value is { } value) { RegisterTree(node: value, sourcePointer: DocumentJsonPointer.Child(name: entry.Key, pointer: pointer), targetPointer: DocumentJsonPointer.Child(name: entry.Key, pointer: pointer)); }
            }
        }

        void RegisterTree(JsonNode? node, string sourcePointer, string targetPointer) {
            if (spans.TryGetValue(key: sourcePointer, value: out var sourceOrigin)) { scope.SourceMap?.Register(jsonPointer: targetPointer, origin: sourceOrigin); }
            if (node is JsonObject obj) {
                foreach (var child in obj) { RegisterTree(node: child.Value, sourcePointer: DocumentJsonPointer.Child(name: child.Key, pointer: sourcePointer), targetPointer: DocumentJsonPointer.Child(name: child.Key, pointer: targetPointer)); }
            } else if (node is JsonArray array) {
                for (var index = 0; (index < array.Count); index++) { RegisterTree(node: array[index], sourcePointer: DocumentJsonPointer.Child(index: index, pointer: sourcePointer), targetPointer: DocumentJsonPointer.Child(index: index, pointer: targetPointer)); }
            }
        }
    }
    private static void ProcessViewsStatement(StatementNode stmt, JsonObject viewsObj, DocumentScope scope) {
        if (stmt is BlockNode subBlock) {
            var subId = subBlock.Identifier.ToLowerInvariant();

            if (subId is "layout" or "layouts") {
                AppendNamedBlock(
                    block: subBlock,
                    context: WorldDocumentVocabulary.Relaxed(modelType: typeof(WorldViewLayout)),
                    scope: scope,
                    target: viewsObj,
                    targetKey: "layouts"
                );
            } else if (subId is "graph" or "graphs") {
                AppendNamedBlock(
                    block: subBlock,
                    context: typeof(WorldViewGraph),
                    scope: scope,
                    target: viewsObj,
                    targetKey: "graphs"
                );
            } else if (subId is "post") {
                AppendNamedBlock(
                    block: subBlock,
                    context: typeof(WorldViewPostPass),
                    scope: scope,
                    target: viewsObj,
                    targetKey: "post"
                );
            } else if (subId is "seatrig") {
                scope.SourceMap?.Register(
                    jsonPointer: DocumentJsonPointer.Child(name: "seatRig", pointer: scope.CurrentPointer),
                    span: subBlock.Span
                );
                var seatRigObj = DocumentLowering.At(
                    context: WorldDocumentVocabulary.Relaxed(modelType: typeof(WorldCameraProgram)),
                    lower: () => LowerBlockToObject(
                        block: subBlock,
                        scope: scope
                    ),
                    scope: scope
                );

                if (DocumentLowering.ResolveBlockName(block: subBlock, scope: scope) is { Length: > 0 } rigName) {
                    seatRigObj["name"] = rigName;
                }
                DocumentLowering.AssignMember(key: "seatRig", scope: scope, span: subBlock.Span, target: viewsObj, value: seatRigObj);
            } else if (subId is "seatcontrol") {
                scope.SourceMap?.Register(
                    jsonPointer: DocumentJsonPointer.Child(name: "seatControl", pointer: scope.CurrentPointer),
                    span: subBlock.Span
                );
                DocumentLowering.AssignMember(
                    key: "seatControl",
                    scope: scope,
                    span: subBlock.Span,
                    target: viewsObj,
                    value: DocumentLowering.At(
                        context: typeof(WorldSeatViewControl),
                        lower: () => LowerBlockToObject(
                            block: subBlock,
                            scope: scope
                        ),
                        scope: scope
                    )
                );
            } else if (WorldCallArguments.HasMember(member: subBlock.Identifier, owner: typeof(WorldViewDefaults))) {
                DocumentLowering.AssignMember(
                    key: subBlock.Identifier,
                    scope: scope,
                    span: subBlock.Span,
                    target: viewsObj,
                    value: DocumentLowering.At(
                        context: scope.Vocabulary.MemberContext(context: DocumentLowering.MemberContext(scope: scope), memberName: subBlock.Identifier),
                        lower: () => LowerBlockToObject(
                            block: subBlock,
                            scope: scope
                        ),
                        scope: scope
                    )
                );
            } else {
                ReportUnrecognizedSectionStatement(
                    admitted: "'layout', 'graph', 'post', 'seatRig', 'seatControl' blocks and view properties",
                    scope: scope,
                    section: "views",
                    stmt: subBlock
                );
            }
        } else if (stmt is PropertyNode or ExpressionStatementNode { IsUse: true }) {
            ProcessStatement(scope: scope, statement: stmt, target: viewsObj);
        } else {
            ReportUnrecognizedSectionStatement(
                admitted: "'layout', 'graph', 'post', 'seatRig', 'seatControl' blocks and view properties",
                scope: scope,
                section: "views",
                stmt: stmt
            );
        }
    }
    // One named block appended to a root or section array under its own pointer, its name resolved as its header
    // writes it (an interpolated header included). A row given its model type lowers each member at its own position,
    // so a file path member is re-expressed for the document and a misspelled member is refused.
    private static JsonObject AppendNamedBlock(
        BlockNode block,
        DocumentScope scope,
        JsonObject target,
        string targetKey,
        object? context = null
    ) {
        if (target[targetKey] is not JsonArray array) {
            array = [];
            target[targetKey] = array;
        }
        var rowPointer = DocumentJsonPointer.Child(index: array.Count, pointer: DocumentJsonPointer.Child(name: targetKey, pointer: scope.CurrentPointer));
        var oldPointer = scope.CurrentPointer;

        scope.SourceMap?.Register(
            jsonPointer: rowPointer,
            span: block.Span
        );
        scope.CurrentPointer = rowPointer;
        var obj = ((context is null)
            ? LowerBlockToObject(block: block, scope: scope)
            : DocumentLowering.At(context: context, lower: () => LowerBlockToObject(block: block, scope: scope), scope: scope)
        );

        scope.CurrentPointer = oldPointer;

        if (DocumentLowering.ResolveBlockName(
            block: block,
            scope: scope
        ) is { } resolved) {
            obj["name"] = resolved;
        }
        array.AppendNode(item: obj);

        return obj;
    }
    private static void ResolveAddonHash(JsonObject addon, bool isAddon, DocumentScope scope, SourceSpan span = default) {
        var sourcePath = (addon["modulePath"]?.ToString() ?? (addon["source"]?.ToString() ?? (addon["path"]?.ToString() ?? (addon["rom"]?.ToString() ?? (addon["name"]?.ToString() ?? "addon")))));
        var hashToken = addon["hash"]?.ToString();

        if (!isAddon && ContentPin.TryParse(pin: out var pin, text: hashToken)) {
            hashToken = AssetContentHash.FromDigest(digest: Convert.FromHexString(s: pin.Hex)).ToString();
            addon["hash"] = hashToken;
        }

        if (string.IsNullOrEmpty(value: sourcePath)) {
            return;
        }

        byte[]? wasmBytes = null;
        // An addon's module path is already re-expressed for the document being lowered (LowerRowCollectionBlock), so
        // it resolves beside that document, not beside a template's source that wrote it.
        var beside = ((isAddon && (WorldDocumentVocabulary.DocumentDirectoryAnnotation.Read(scope: scope) is { } document))
            ? document
            : scope.BasePath);

        if (beside is not null) {
            var fullPath = Path.Combine(
                path1: beside,
                path2: sourcePath
            );

            if (CompileInputs.Exists(path: fullPath)) {
                wasmBytes = CompileInputs.ReadAllBytes(path: fullPath);
            }
        }

        if (
            (wasmBytes is null) &&
            CompileInputs.Exists(path: sourcePath)
        ) {
            wasmBytes = CompileInputs.ReadAllBytes(path: sourcePath);
        }

        if (
            isAddon &&
            (wasmBytes is not null) &&
            !wasmBytes.AsSpan().StartsWith(value: WasmBinaryFormat.WasmMagic)
        ) {
            // WebAssembly text is source: the pin covers its bytes exactly as the loader checks them before converting,
            // and the conversion, export check and import refusal run at mount, where the engine that converts it is.
            if (
                string.Equals(
                a: hashToken,
                b: "auto",
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) ||
                string.IsNullOrEmpty(value: hashToken)
            ) {
                addon["hash"] = ContentPin.Compute(content: wasmBytes).ToString();
            }

            return;
        }

        if (wasmBytes is not null) {
            // Inspect WebAssembly binary
            var inspection = WasmModuleInspector.Inspect(wasmBytes: wasmBytes);

            if (!isAddon) {
                inspection = inspection with { ContentHash = WorldDefinitionFileSource.ComputeContentHash(content: wasmBytes) };
            }

            // Collect declared capability requests
            var declaredCapabilities = new List<string>();

            if (addon["requests"] is JsonArray reqArr) {
                foreach (var item in reqArr) {
                    if (
                        (item is JsonObject rObj) &&
                        rObj.TryGetPropertyValue(
                        jsonNode: out var capVal,
                        propertyName: "capability"
                    )
                    ) {
                        declaredCapabilities.Add(item: (capVal?.ToString() ?? ""));
                    }
                }
            }

            WasmModuleInspector.ValidateContract(
                result: inspection,
                modulePath: sourcePath,
                pinnedHash: hashToken,
                declaredCapabilities: declaredCapabilities,
                diagnostics: scope.Diagnostics,
                span: span
            );

            if (
                string.Equals(
                a: hashToken,
                b: "auto",
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) ||
                string.IsNullOrEmpty(value: hashToken)
            ) {
                addon["hash"] = inspection.ContentHash;
            }
        } else if (string.Equals(
            a: hashToken,
            b: "auto",
            comparisonType: StringComparison.OrdinalIgnoreCase
        )) {
            if (isAddon) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.AddonHash,
                    message: $"Cannot compute the addon content pin: module '{sourcePath}' was not found. Auto pins require the module bytes.",
                    span: span);
            } else {
                addon["hash"] = WorldDefinitionFileSource.ComputeContentHash(content: Encoding.UTF8.GetBytes(s: sourcePath));
            }
        }
    }

}
