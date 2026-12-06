using Puck.Assets;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Units;
using Puck.World.Transpiler.Vocabulary;

namespace Puck.World.Transpiler.Lowering;

/// <summary>The <c>puck.world.definition.v1</c> answers to the questions generic value lowering cannot settle for
/// itself.</summary>
/// <param name="constructs">The described vocabulary the parser and the lowering ask; the shipped
/// <see cref="WorldConstructs.Table"/> when omitted.</param>
/// <remarks>The description is a constructor argument rather than a static read so a law can hand one pass a
/// description it invented and watch every reader of that pass follow it.</remarks>
public sealed class WorldDocumentVocabulary(WorldConstructTable? constructs = null) : IDocumentVocabulary {
    /// <summary>The annotation holding the directory the lowered document's relative file paths resolve against.</summary>
    public const string DocumentDirectoryAnnotation = "DocumentDirectory";

    // The position a file-path member's value fills: its value is re-expressed from the writing source's directory.
    private static readonly object FileReferencePosition = new();
    // The position a content-pin (`hash`) member's value fills: `auto` or `"sha256/<hex64>"`.
    private static readonly object HashReferencePosition = new();
    // The position of a root `cartridge { }` block, which is not a member on WorldDefinition.
    internal static readonly object CartridgePosition = new();

    // A model position whose schema supplies units, hash/shade contracts and child positions without enforcing
    // bare-word spelling on legacy quoted-string blocks (placements, prototypes, shapes, views).
    internal sealed record ModelContext(Type ModelType);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, ModelContext> RelaxedContexts = new();
    internal static ModelContext Relaxed(Type modelType) => RelaxedContexts.GetOrAdd(key: modelType, valueFactory: static type => new ModelContext(ModelType: type));
    // A bindable value position carrying the owning field's physical unit and (once seen) its clock name.
    internal sealed record KeyedValueContext(Type ValueType, FieldUnit? ValueUnit, string? Clock = null);
    // A key-array element position carrying the parent field's value unit and clock name.
    internal sealed record KeyedKeysContext(Type KeyType, FieldUnit? ValueUnit, string? Clock);
    // A clocked section (WorldRenderLighting / WorldRenderSky) carrying the clock name for its `keys` array.
    internal sealed record KeyedSectionContext(Type SectionType, string? Clock);

    internal static Type? ModelTypeOf(object? context) => context switch {
        Type type => type,
        ModelContext relaxed => relaxed.ModelType,
        KeyedValueContext keyed => keyed.ValueType,
        KeyedKeysContext keys => keys.KeyType,
        KeyedSectionContext section => section.SectionType,
        _ => null,
    };

    private static FieldUnit? ParseMemberUnit(Type owner, string memberName) => (
        (WorldCallArguments.MemberUnit(member: memberName, owner: owner) is { } unitText) &&
        FieldUnit.TryParse(result: out var parsed, unit: unitText)
            ? parsed
            : null
    );

    /// <summary>Re-expresses a file path written relative to one source's directory for the document being
    /// lowered: the one relocation every file reference takes, whichever source uses the module that wrote it
    /// (<see cref="WorldDocumentPaths.RelocateBetween"/>).</summary>
    /// <param name="path">The path as its source writes it.</param>
    /// <param name="writtenBeside">The directory of the source that wrote the path, or <see langword="null"/> for the
    /// document's own.</param>
    /// <param name="scope">A scope of the lowering pass, carrying the document's directory.</param>
    /// <returns>The path relative to the document's directory, or <paramref name="path"/> unchanged when it was written
    /// in the document's own directory or either directory is unknown.</returns>
    public static string RelocateFileReference(string path, string? writtenBeside, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: path);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return (((writtenBeside is not null) &&
            (scope.Annotations.GetValueOrDefault(key: DocumentDirectoryAnnotation) is string document) &&
            !Puck.Abstractions.PuckPaths.Comparer.Equals(x: WorldDocumentPaths.FullDirectory(directory: writtenBeside), y: document))
            ? WorldDocumentPaths.RelocateBetween(path: path, sourceDirectory: writtenBeside, targetDirectory: document)
            : path
        );
    }
    /// <inheritdoc />
    /// <remarks>A string written in a source outside the document's directory is recorded with that source's
    /// directory on the compilation's budget, which carries the record through every copy, so a file path reaching a
    /// file-path member through a <c>let</c>, a module argument, a collection or any other expression is re-expressed
    /// from where its literal was written.</remarks>
    public void NoteWrittenString(System.Text.Json.Nodes.JsonValue value, DocumentScope scope) {
        if (
            (scope.BasePath is { } written) &&
            !((scope.Annotations.GetValueOrDefault(key: DocumentDirectoryAnnotation) is string document) &&
            Puck.Abstractions.PuckPaths.Comparer.Equals(x: WorldDocumentPaths.FullDirectory(directory: written), y: document))
        ) {
            scope.Budget.NoteWrittenBeside(directory: WorldDocumentPaths.FullDirectory(directory: written), value: value);
        }
    }

    /// <summary>The shared instance; the vocabulary is a pure lookup and carries no per-pass state.</summary>
    public static WorldDocumentVocabulary Instance { get; } = new();

    /// <summary>Gets the described constructs this pass parses and lowers against.</summary>
    public WorldConstructTable Constructs { get; } = (constructs ?? WorldConstructs.Table);

    /// <inheritdoc />
    /// <remarks>A bare flag is a described member of <see cref="WorldMemberKind.Flag"/> written where a modifier
    /// stands, so the parser reads exactly the flags the table carries.</remarks>
    public bool IsBareModifier(string keyword, string modifier) => (
        Constructs.TryGet(
        construct: out var construct,
        keyword: keyword
    ) &&
        construct!.TryGetMember(
        member: out var member,
        name: modifier
    ) &&
        (member!.Kind == WorldMemberKind.Flag) &&
        (member.Position is WorldMemberPosition.Modifier or WorldMemberPosition.Cell)
    );
    /// <inheritdoc />
    public bool TryLowerValue(ExpressionNode expression, DocumentScope scope, string? fieldKey, out System.Text.Json.Nodes.JsonNode? value) {
        // A program member held null clears what a basis brings, as any member held null does, so it is no program to lower.
        var held = (expression is LiteralExpressionNode { Value: null });
        var context = DocumentLowering.MemberContext(scope: scope);

        if (!held && (context is Type shadeType) && (shadeType == typeof(Puck.World.Authoring.ShadeReference))) {
            value = DocumentLowering.At(
                context: null,
                lower: static state => WorldShadeLowering.Lower(expression: state.Expression, scope: state.Scope),
                scope: scope,
                state: (Expression: expression, Scope: scope)
            );
            return true;
        }
        if (!held && (context is Type spatialType) && (spatialType == typeof(Puck.SignedDistance.SdfSpatialDefinition))) {
            value = DocumentLowering.At(
                context: null,
                lower: static state => WorldShadeLowering.LowerSpatial(expression: state.Expression, scope: state.Scope),
                scope: scope,
                state: (Expression: expression, Scope: scope)
            );
            return true;
        }
        if (expression is CallExpressionNode { Name: "blueNoisePoints" } blue2D) {
            value = WorldDocumentSampling.BlueNoise2D(call: blue2D, scope: scope);
            return true;
        }
        if (expression is CallExpressionNode { Name: "blueNoisePoints3D" } blue3D) {
            value = WorldDocumentSampling.BlueNoise3D(call: blue3D, scope: scope);
            return true;
        }
        if (ReferenceEquals(objA: context, objB: HashReferencePosition)) {
            if (held) {
                value = null;
                return true;
            }
            if (expression is IdentifierExpressionNode { Name: "auto" } or OperandExpressionNode { Text: "auto" }) {
                value = System.Text.Json.Nodes.JsonValue.Create(value: "auto");
                return true;
            }
            value = DocumentLowering.EvaluateAtNoPosition(expr: expression, fieldKey: null, scope: scope);
            var spelling = value?.ToString();

            if (ContentPin.TryParse(pin: out _, text: spelling)) {
                return true;
            }
            scope.Diagnostics.ReportError(code: Puck.Transpiler.Diagnostics.PuckDiagnosticCodes.AddonHash,
                message: $"Hash '{spelling}' is not an authored content pin; write hash: auto for automatic hashing or hash: \"sha256/<64 lowercase hex>\" for a digest. Quoted 'auto', bare digests and 'sha256-64/' are refused.", span: expression.Span);
            return true;
        }
        if (expression is AssetExpressionNode asset) {
            value = null;
            if ((scope.Annotations.GetValueOrDefault(key: "AssetContext") is not Assets.AssetCompilationContext assetContext) || (scope.BasePath is null)) {
                scope.Diagnostics.ReportError(code: Puck.Transpiler.Diagnostics.PuckDiagnosticCodes.InvalidValue, message: "An asset reference requires a source path and its sibling asset lock.", span: asset.Span);
            } else if (assetContext.TryResolve(asset.Path, scope.BasePath, asset.Span, scope.Diagnostics, out _)) {
                value = System.Text.Json.Nodes.JsonValue.Create(value: RelocateFileReference(path: asset.Path, scope: scope, writtenBeside: scope.BasePath));
            }
            return true;
        }
        // A file path is written relative to the source that wrote its literal, which a module used from another
        // directory is not the document's own, so the value is re-expressed from there whatever expression carries it.
        if (ReferenceEquals(objA: context, objB: FileReferencePosition)) {
            var borrowed = DocumentLowering.EvaluateAtNoPosition(expr: expression, fieldKey: fieldKey, scope: scope);

            value = (((borrowed is System.Text.Json.Nodes.JsonValue written) && written.TryGetValue<string>(value: out var path) && (path.Length > 0))
                ? System.Text.Json.Nodes.JsonValue.Create(value: RelocateFileReference(
                    path: path,
                    scope: scope,
                    writtenBeside: (scope.Budget.TryGetWrittenBeside(directory: out var beside, value: borrowed) ? beside : null)
                ))
                : scope.Budget.Copy(span: expression.Span, value: borrowed)
            );
            return true;
        }
        if (WorldDocumentEmitter.TryLowerInteractionValue(expression: expression, fieldKey: fieldKey, scope: scope, value: out value)) {
            return true;
        }
        if (
            (expression is IdentifierExpressionNode binding) &&
            (context is Type model) &&
            ((model == typeof(WorldInteractionsSection)) || (model == typeof(WorldInteraction))) &&
            scope.TryLowerContextualBinding(fieldKey: fieldKey, name: binding.Name, value: out value)
        ) {
            return true;
        }
        if (expression is OperandExpressionNode operand) {
            value = WorldDocumentEmitter.LowerOperandArgument(operand: operand, scope: scope);
            return true;
        }
        // A family's member read by index (`turn[seat]`); a name a local or constant binds is that binding, never a family
        // of the same name, so a value indexing a binding rests on the binding alone.
        if ((expression is IndexExpressionNode { Target: IdentifierExpressionNode { Name: var familyName } }) &&
            !scope.Locals.ContainsKey(key: familyName) && !scope.Constants.ContainsKey(key: familyName) &&
            WorldDocumentEmitter.GetOrCreateStateFamilies(scope: scope).ContainsKey(key: familyName)) {
            value = WorldDocumentEmitter.LowerOperandArgument(
                operand: Puck.Transpiler.Parsing.PuckParser.CreateOperand(expression: expression, form: DocumentValueForm.Name),
                scope: scope);
            return true;
        }

        value = null;
        return false;
    }
    /// <inheritdoc />
    /// <remarks>A file path is re-expressed for the document's directory, a shade program writes into the compilation's
    /// program table, a keyed key reads the document's timeline clocks, and an interaction's values read the pool
    /// bindings of the rule they stand in, so none of those positions is kept.</remarks>
    public bool KeepsAt(object? context) => !(
        ReferenceEquals(objA: context, objB: FileReferencePosition) ||
        ReferenceEquals(objA: context, objB: HashReferencePosition) ||
        (context is KeyedKeysContext) ||
        ((context is Type model) && (
            (model == typeof(WorldInteractionsSection)) ||
            (model == typeof(WorldInteraction)) ||
            (model == typeof(Puck.World.Authoring.ShadeReference)) ||
            (model == typeof(Puck.SignedDistance.SdfSpatialDefinition))
        ))
    );
    /// <inheritdoc />
    /// <remarks>A position is the model type a value fills. A call names an arm of the polymorphic type at its
    /// position, or the first arm any type declares under that name when the position is unknown, so a call the
    /// model does not declare (a template, a builtin) has no position.</remarks>
    public object? CallContext(object? context, string callName) => WorldCallArguments.ArmType(baseType: ModelTypeOf(context: context), discriminator: callName);
    /// <inheritdoc />
    /// <remarks>An arm is any <c>$type</c> the model declares under any polymorphic base.</remarks>
    public bool NamesArm(string callName) => (WorldCallArguments.ArmType(
        baseType: null,
        discriminator: callName
    ) is not null);
    /// <inheritdoc />
    /// <remarks>A member holding a file path (<see cref="WorldArgumentForm.Path"/>) is positioned as a file reference,
    /// a content pin (<see cref="WorldArgumentForm.Hash"/>) as a hash reference, and a bindable value carries its
    /// owning field's physical unit into its keys.</remarks>
    public object? MemberContext(object? context, string memberName) {
        if (ReferenceEquals(objA: context, objB: CartridgePosition)) {
            return memberName switch {
                "hash" => HashReferencePosition,
                "rom" or "source" or "path" or "modulePath" => FileReferencePosition,
                _ => null,
            };
        }
        if (context is KeyedValueContext keyed) {
            if (memberName == "keys") {
                return new KeyedKeysContext(
                    Clock: keyed.Clock,
                    KeyType: (WorldCallArguments.MemberType(member: "keys", owner: keyed.ValueType) ?? typeof(WorldKey<>)),
                    ValueUnit: keyed.ValueUnit
                );
            }

            return WorldCallArguments.MemberType(member: memberName, owner: keyed.ValueType);
        }
        if (context is KeyedKeysContext keys) {
            var nestedType = WorldCallArguments.MemberType(member: memberName, owner: keys.KeyType);

            if ((memberName == "value") && (nestedType is not null) && WorldKeyedValues.IsKeyable(type: nestedType)) {
                return new KeyedValueContext(ValueType: nestedType, ValueUnit: keys.ValueUnit);
            }

            return nestedType;
        }
        if (context is KeyedSectionContext section) {
            if ((memberName == "keys") && (WorldCallArguments.MemberType(member: "keys", owner: section.SectionType) is { } sectionKeyType)) {
                return new KeyedKeysContext(Clock: section.Clock, KeyType: sectionKeyType, ValueUnit: null);
            }

            context = section.SectionType;
        }

        if (ModelTypeOf(context: context) is not { } owner) {
            return null;
        }

        var form = WorldCallArguments.Classify(member: memberName, owner: owner);

        if (form == WorldArgumentForm.Path) {
            return FileReferencePosition;
        }
        if (form == WorldArgumentForm.Hash) {
            return HashReferencePosition;
        }

        var memberType = WorldCallArguments.MemberType(member: memberName, owner: owner);

        if (memberType is null) {
            return null;
        }
        if (WorldKeyedValues.IsKeyable(type: memberType)) {
            return new KeyedValueContext(ValueType: memberType, ValueUnit: ParseMemberUnit(memberName: memberName, owner: owner));
        }
        if (
            (memberType == typeof(Puck.World.Authoring.ShadeReference)) ||
            (memberType == typeof(Puck.SignedDistance.SdfSpatialDefinition)) ||
            (memberType == typeof(Puck.State.StateChannelRef))
        ) {
            return memberType;
        }
        if (!WorldCallArguments.HasStructure(owner: memberType)) {
            return null;
        }
        if (context is ModelContext) {
            if (
                (memberType == typeof(WorldPlacementScatter)) ||
                (memberType == typeof(WorldRenderLight)) ||
                (memberType == typeof(WorldSeatViewControl)) ||
                (memberType == typeof(WorldViewGraph)) ||
                (memberType == typeof(WorldViewPostPass))
            ) {
                return memberType;
            }

            return Relaxed(modelType: memberType);
        }

        return memberType;
    }
    /// <inheritdoc />
    /// <remarks>The form is the document model's: <see cref="WorldCallArguments"/> reads it from the member's name
    /// registry role where it carries one and from its type otherwise.</remarks>
    public DocumentValueForm ClassifyMember(object? context, string memberName) => (
        ((context is not ModelContext) && (ModelTypeOf(context: context) is { } owner)
            ? WorldCallArguments.Classify(member: memberName, owner: owner)
            : WorldArgumentForm.Unclassified
        ) switch {
            WorldArgumentForm.Name => DocumentValueForm.Name,
            WorldArgumentForm.Key => DocumentValueForm.Key,
            WorldArgumentForm.Expression => DocumentValueForm.Expression,
            WorldArgumentForm.Choice => DocumentValueForm.Choice,
            WorldArgumentForm.Text or WorldArgumentForm.Path => DocumentValueForm.Text,
            _ => DocumentValueForm.Unclassified,
        }
    );
    /// <inheritdoc />
    public bool IsChoiceWord(object? context, string memberName, string word) => (
        (context is not ModelContext) &&
        (ModelTypeOf(context: context) is { } owner) &&
        WorldCallArguments.IsChoiceWord(member: memberName, owner: owner, word: word)
    );
    /// <inheritdoc />
    public System.Text.Json.Nodes.JsonNode? NormalizeMemberValue(System.Text.Json.Nodes.JsonNode? value, DocumentValueForm form, DocumentScope scope) => (
        ((form == DocumentValueForm.Name) &&
        (ModelTypeOf(context: DocumentLowering.MemberContext(scope: scope)) == typeof(Puck.State.StateChannelRef)))
            ? WorldDocumentEmitter.NormalizeChannelReference(value: value)
            : value
    );
    /// <inheritdoc />
    public object? RefineContext(object? context, string memberName, System.Text.Json.Nodes.JsonNode? value, DocumentScope scope) {
        if ((memberName != "clock") || (JsonNodeExtensions.StringValue(node: value) is not { Length: > 0 } clockName)) {
            return context;
        }

        return context switch {
            KeyedValueContext keyed => (keyed with { Clock = clockName }),
            Type type when ((type == typeof(WorldRenderLighting)) || (type == typeof(WorldRenderSky))) => new KeyedSectionContext(Clock: clockName, SectionType: type),
            KeyedSectionContext section => (section with { Clock = clockName }),
            _ => context,
        };
    }
    /// <inheritdoc />
    public FieldUnit? ClassifyDestination(object? context, string? memberName, DocumentScope scope) {
        if ((context is null) || (memberName is null)) {
            return null;
        }
        if (ReferenceEquals(objA: context, objB: CartridgePosition)) {
            return FieldUnit.RefuseUnits;
        }
        if (context is KeyedKeysContext keys) {
            if (memberName == "value") {
                return (keys.ValueUnit ?? FieldUnit.RefuseUnits);
            }
            if (memberName == "at") {
                return ClockAtUnit(clockName: keys.Clock, scope: scope);
            }

            return (ParseMemberUnit(memberName: memberName, owner: keys.KeyType) ?? FieldUnit.RefuseUnits);
        }
        if (ModelTypeOf(context: context) is { } owner) {
            if ((memberName == "at") && ((owner == typeof(WorldRenderLightingKey)) || (owner == typeof(WorldRenderSkyKey)))) {
                return ClockAtUnit(clockName: null, scope: scope);
            }

            return (ParseMemberUnit(memberName: memberName, owner: owner) ?? FieldUnit.RefuseUnits);
        }

        return null;
    }
    private static FieldUnit? ClockAtUnit(string? clockName, DocumentScope scope) {
        if (string.IsNullOrEmpty(value: clockName)) {
            return null;
        }
        if (
            (scope.Annotations.GetValueOrDefault(key: "WorldDocumentRoot") is System.Text.Json.Nodes.JsonObject root) &&
            (root["timeline"] is System.Text.Json.Nodes.JsonObject timeline) &&
            (timeline["clocks"] is System.Text.Json.Nodes.JsonArray clocks)
        ) {
            foreach (var entry in clocks) {
                if ((entry is System.Text.Json.Nodes.JsonObject clock) && string.Equals(a: JsonNodeExtensions.StringValue(node: clock["name"]), b: clockName, comparisonType: StringComparison.Ordinal)) {
                    if (clock["spanSeconds"] is not null) { return FieldUnit.Seconds; }
                    if (clock["view"] is not null) { return FieldUnit.Meters; }
                    if (clock["periodSeconds"] is not null) { return FieldUnit.Seconds; }
                    if (clock["state"] is not null) { return FieldUnit.RefuseUnits; }
                    return null;
                }
            }
        }
        if (
            (scope.Annotations.GetValueOrDefault(key: "DeclaredClockUnits") is Dictionary<string, FieldUnit?> declared) &&
            declared.TryGetValue(key: clockName, value: out var unit)
        ) {
            return unit;
        }

        return null;
    }
    /// <inheritdoc />
    /// <remarks>A name resolves as a world document name does (<see cref="WorldDocumentName"/>): to the <c>.puck</c>
    /// source beside the importer, or else its <c>.world.json</c> document. A source that emits no document
    /// (<see cref="WorldSourceDeclaration.EmitsDocument"/>) is a module library; any other source, and a
    /// <c>.world.json</c> document, is a document the composer reads at run time. A source that does not parse is
    /// refused by name.</remarks>
    public bool TryResolveImport(string directory, string name, out string? library, out string reason) {
        library = null;

        if (!WorldDefinitionFileSource.TryResolveDocumentIn(
            directory: directory,
            documentPath: out var documentPath,
            name: name,
            reason: out reason,
            sourcePath: out var sourcePath
        )) {
            return false;
        }

        if (CompileInputs.Exists(path: sourcePath)) {
            // A source that does not parse cleanly cannot say whether it is a library or a document, so the importer
            // is refused rather than left to compose or drop it.
            if (Composition.WorldSourceIndex.Declaration(path: sourcePath) is not { } declaration) {
                var faults = Composition.WorldSourceIndex.ParseFaults(path: sourcePath);

                var intro = DiagnosticText.Compose(problem: $"The imported source '{name}' does not parse, so the importer cannot tell whether it is a library or a document");
                var fix = ((faults.Count == 0)
                    ? DiagnosticText.Compose(problem: $"Compile '{sourcePath}' alone to read its faults")
                    : DiagnosticText.Compose(problem: $"Fix {((faults.Count == 1) ? "that error" : "those errors")} in '{sourcePath}' and compile again")
                );

                reason = ((faults.Count == 0)
                    ? $"{intro} {fix}"
                    : $"{intro} The source reports:\n{Diagnostic.Summarize(diagnostics: faults, filePath: sourcePath)}\n{fix}"
                );

                return false;
            }

            library = (declaration.EmitsDocument ? null : sourcePath);

            return true;
        }

        if (CompileInputs.Exists(path: documentPath)) {
            return true;
        }

        reason = $"Imported '{name}' has neither a source nor a document.";

        return false;
    }
    /// <inheritdoc />
    /// <remarks>The camera-program ops and rewindGroup take positional arguments; everything else is written by name and falls
    /// through to the generic <c>arg&lt;n&gt;</c> spelling.</remarks>
    public string? NameCallArgument(string callName, int positionalIndex) {
        if ((callName == "rewindGroup") && (positionalIndex == 0)) {
            return "group";
        }
        if (string.Equals(
            a: callName,
            b: "orbit",
            comparisonType: StringComparison.OrdinalIgnoreCase
        )) {
            return positionalIndex switch {
                0 => "distance",
                1 => "pitch",
                2 => "yaw",
                _ => null,
            };
        }

        if (string.Equals(
            a: callName,
            b: "fieldOfView",
            comparisonType: StringComparison.OrdinalIgnoreCase
        )) {
            return "fieldOfViewRadians";
        }

        return null;
    }
}
