using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Units;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    private const string CompositionAnnotation = "WorldComposition";

    private sealed class Composition(IEnumerable<StatementNode> statements) {
        public Dictionary<string, PendingWorld> Worlds { get; } = new(comparer: StringComparer.OrdinalIgnoreCase);
        public List<WorldCompositionLink> Links { get; } = [];
        // The world declarations the source writes at its top level, the only ones a parse finds without expanding
        // anything (WorldSourceDeclaration).
        public HashSet<WorldDeclarationNode> TopLevel { get; } = new(
            collection: statements.OfType<WorldDeclarationNode>(),
            comparer: ReferenceEqualityComparer.Instance
        );
    }
    private sealed record PendingWorld(string Name, JsonObject Json, DocumentScope Scope, SourceMap Map, WorldDeclarationNode Declaration);

    // A world is admitted exactly as a parse reads it (WorldSourceDeclaration): declared at the top level of its source,
    // under a name written as a name. A reader resolves a document name to the source that emits it without compiling
    // any source, so a world whose declaration only an expansion reaches, or whose name only an evaluation computes,
    // would be a document no reader could find.
    private static void DeclareWorld(WorldDeclarationNode declaration, DocumentScope scope) {
        if (DocumentCatalog.OpaqueOrNull<Composition>(name: CompositionAnnotation, scope: scope) is not { } composition) {
            Refuse(message: DiagnosticText.Compose(fix: "Move the 'world' declaration to the top level of the composing source", problem: "A 'world' declaration is written inside a world module"), node: declaration, scope: scope);
            return;
        }
        if (!composition.TopLevel.Contains(item: declaration)) {
            Refuse(message: DiagnosticText.Compose(fix: "Declare each world at the top level of its source, so a reader finds every world the source emits without expanding anything", problem: "A 'world' declaration is written inside a loop, a condition or another construct"), node: declaration, scope: scope);
            return;
        }
        if (WorldSourceDeclaration.WorldName(declaration: declaration) is not { } name) {
            Refuse(message: DiagnosticText.Compose(fix: "Write the name as a bare name or a plain quoted string", problem: "A world's name is computed instead of written out"), node: declaration, scope: scope);
            return;
        }

        // A world name heads the names of the worlds its tests generate, joined by '~', so it may never carry one.
        if (!GeneratedName.TryValidateAuthoredFile(
            name: name,
            reason: out var reserved
        )) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.GeneratedNameReserved, message: $"A world name {reserved}.", span: declaration.Span);
            return;
        }
        if (string.IsNullOrEmpty(value: name) || (name.Length > 100) || !char.IsAsciiLetter(c: name[0]) ||
            name.Any(predicate: static c => (!char.IsAsciiLetterOrDigit(c: c) && (c is not '_' and not '-'))) ||
            Puck.Confinement.PortablePath.IsDeviceName(segment: name)) {
            Refuse(message: DiagnosticText.Compose(fix: "Start with an ASCII letter, follow with at most 99 letters, digits, underscores or hyphens, and avoid device names such as 'con' and 'nul'", problem: "A world name is not a portable filename"), node: declaration, scope: scope);
            return;
        }
        if (composition.Worlds.ContainsKey(key: name)) {
            Refuse(message: DiagnosticText.Compose(fix: "Give each world its own name; names that differ only in letter case collide, since each world is written to a file of that name", problem: $"The world '{name}' is declared more than once"), node: declaration, scope: scope);
            return;
        }
        if (composition.Worlds.Count >= 256) {
            Refuse(message: DiagnosticText.Compose(fix: "Split the worlds across several sources", problem: "A source declares more than 256 worlds, the most one source may hold"), node: declaration, scope: scope);
            return;
        }
        if (declaration.Entry && (composition.Worlds.Values.FirstOrDefault(predicate: static world => world.Declaration.Entry) is { } entry)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.CompositionRefused, message: $"World '{name}' is declared the entry, but '{entry.Name}' already is; a composition boots into one world.", span: declaration.Span);
            return;
        }
        var root = new JsonObject();
        var annotations = CreateModuleAnnotations(expanded: root, scope: scope);
        var child = scope.WithConstants(scope.Constants.Derive(), annotations).WithLocals(lambdaLocals: scope.Locals);
        var map = new SourceMap();

        using (scope.SourceMap?.PushOrigin(moduleInstance: name))
        using (scope.SourceMap?.PushIsolatedEntries()) {
            ExpandModuleUse(new ExpressionStatementNode(Expression: declaration.Module, Offset: declaration.Offset, Length: declaration.Length, Line: declaration.Line, Column: declaration.Column) { IsUse = true }, declaration.Module, root, child, out var invocation);
            HoistModuleTests(call: declaration.Module, instance: name, invocation: invocation, qualify: false, scope: child);
            if (scope.SourceMap is { } sourceMap) { map.Restore(snapshot: sourceMap.Snapshot()); }
        }
        composition.Worlds.Add(key: name, value: new PendingWorld(Declaration: declaration, Json: root, Map: map, Name: name, Scope: child));
    }
    private static void DeclareLink(WorldLinkNode declaration, DocumentScope scope) {
        if (DocumentCatalog.OpaqueOrNull<Composition>(name: CompositionAnnotation, scope: scope) is not { } composition) {
            Refuse(message: DiagnosticText.Compose(fix: "Move the 'border' or 'door' to the top level of the composing source, beside the worlds it joins", problem: "A 'border' or 'door' is written away from the composition root"), node: declaration, scope: scope);
            return;
        }
        if (!TryEndpoint(expression: declaration.Left, scope: scope, world: out var leftWorld, endpoint: out var left) ||
            !TryEndpoint(expression: declaration.Right, scope: scope, world: out var rightWorld, endpoint: out var right)) {
            Refuse(message: DiagnosticText.Compose(example: "'door garden.gate, house.front(spawn)'", fix: "Name each endpoint as 'world.endpoint' or 'world.endpoint(argument)'", problem: "A link endpoint is not written as 'world.endpoint'"), node: declaration, scope: scope);
            return;
        }
        var options = new JsonObject();

        foreach (var property in declaration.Properties) {
            if ((property is not PropertyNode p) || options.ContainsKey(propertyName: p.Name)) {
                Refuse(message: DiagnosticText.Compose(fix: "Write each option once, as 'name: value' or a block", problem: "A link's options repeat a name or are not properties"), node: property, scope: scope);
                continue;
            }
            var unit = p.Name switch {
                "center" or "width" or "height" or "hysteresis" => FieldUnit.Meters,
                "pitch" or "yaw" => FieldUnit.DegreesAngle,
                _ => FieldUnit.RefuseUnits,
            };

            options[p.Name] = DocumentLowering.AtDestination(
                destination: unit,
                lower: () => DocumentLowering.LowerValue(expr: p.Value, fieldKey: p.Name, scope: scope)
            );
        }
        scope.Budget.Spend(count: 1, span: declaration.Span);
        var origin = (scope.SourceMap?.CaptureOrigin(span: declaration.Span) ?? new SourceOrigin(Span: declaration.Span, SourcePath: null, ModuleInstancePath: null));

        composition.Links.Add(item: new WorldCompositionLink(Kind: declaration.Kind, LeftWorld: leftWorld, LeftEndpoint: left, RightWorld: rightWorld, RightEndpoint: right, Options: options, Origin: origin));
    }
    private static bool TryEndpoint(ExpressionNode expression, DocumentScope scope, out string world, out string endpoint) {
        world = endpoint = "";
        if (expression is IdentifierExpressionNode qualified) {
            var name = QualifiedName.Parse(text: qualified.Name);

            if (!name.IsQualified || (name.Head.Length == 0) || (name.Tail.Length == 0)) { return false; }
            world = (scope.TryReadBinding(name.Head, out var binding) ? (DocumentLowering.KeyText(node: binding) ?? "") : name.Head);
            endpoint = name.Tail;
            return (world.Length > 0);
        }
        // `world.endpoint.parts` read as members of the world's name: the endpoint is what the chain reads after it.
        if ((expression is MemberAccessExpressionNode member) && (QualifiedName.From(expression: member) is { } path)) {
            ExpressionNode target = member;

            while (target is MemberAccessExpressionNode access) { target = access.Target; }
            var id = ((IdentifierExpressionNode)target);

            world = (DocumentLowering.KeyText(node: DocumentLowering.LowerValue(id, scope)) ?? "");
            endpoint = path.ToString()[(id.Name.Length + 1)..];
            return (world.Length > 0);
        }
        if (expression is CallExpressionNode call) {
            var name = QualifiedName.Parse(text: call.Name);

            if ((name.Segments.Count != 2) || (name.Head.Length == 0) || (call.Arguments.Count != 1) || (call.Arguments[0].Name is not null)) { return false; }
            world = (scope.TryReadBinding(name.Head, out var binding) ? (DocumentLowering.KeyText(node: binding) ?? "") : name.Head);
            var argument = DocumentLowering.KeyText(node: DocumentLowering.LowerValue(call.Arguments[0].Value, scope));

            endpoint = $"{name.Last}{argument}";
            return ((world.Length > 0) && !string.IsNullOrEmpty(value: argument));
        }
        return false;
    }
    private static void FinishComposition(Composition composition, JsonObject common, DocumentScope scope, List<WorldOutput> outputs, List<WorldTestWorld> rootTests, string stem) {
        var commonOrigins = (scope.SourceMap?.Snapshot() ?? new Dictionary<string, SourceOrigin>());

        foreach (var pending in composition.Worlds.Values) {
            var world = pending.Json;

            using (scope.SourceMap?.PushIsolatedEntries()) {
                scope.SourceMap?.Restore(snapshot: pending.Map.Snapshot());
                RefuseAuthoredGeneratedNames(
                    document: world,
                    scope: scope
                );
                RefuseReservedPlacementIds(
                    document: world,
                    scope: scope
                );
                MergeExpandedModule(target: world, expanded: ((JsonObject)scope.Budget.CopyWritten(node: common, span: pending.Declaration.Span)!), origin: pending.Declaration, scope: scope, spans: commonOrigins, pointer: "");
                if ((world["documentId"] is { } id) && ((id is not JsonValue idValue) || !idValue.TryGetValue<string>(value: out var authoredId) || (authoredId != pending.Name))) {
                    Refuse(message: $"World '{pending.Name}' cannot declare a different documentId; its declaration owns its identity.", node: pending.Declaration, scope: scope);
                }
                world["documentId"] = pending.Name;
                if (world["schema"] is null) { world["schema"] = WorldDefinition.SchemaVersion; }
                EmitStateFamilies(root: world, scope: pending.Scope);
                if (scope.SourceMap is { } sourceMap) { pending.Map.Restore(snapshot: sourceMap.Snapshot()); }
            }
        }
        WorldCompositionLinks.Apply(worlds: composition.Worlds.ToDictionary(keySelector: static p => p.Key, elementSelector: static p => p.Value.Json, comparer: StringComparer.Ordinal), links: composition.Links, diagnostics: scope.Diagnostics,
            sourceMaps: composition.Worlds.ToDictionary(keySelector: static p => p.Key, elementSelector: static p => p.Value.Map, comparer: StringComparer.Ordinal), budget: scope.Budget);
        var subjects = new List<TestWorldSubject>(capacity: composition.Worlds.Count);

        foreach (var pending in composition.Worlds.Values) {
            outputs.Add(item: new WorldOutput(Name: pending.Name, Json: pending.Json, SourceMap: pending.Map, TestWorlds: LowerTests(document: pending.Json, scope: pending.Scope, stem: pending.Name), Entry: pending.Declaration.Entry));
            subjects.Add(item: new TestWorldSubject(
                Entry: pending.Declaration.Entry,
                Json: pending.Json,
                Name: pending.Name,
                Scope: pending.Scope
            ));
        }
        // A subjectless test at the composition root is about the composed set: one generated document per world,
        // the entry world carrying the schedule that arms the rest.
        rootTests.AddRange(collection: LowerCompositionTests(
            scope: scope,
            stem: stem,
            worlds: subjects
        ));
    }
    private static void Refuse(string message, SyntaxNode node, DocumentScope scope) => scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: message, span: node.Span);
}
