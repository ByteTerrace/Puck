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

        if ((fieldKey == "shade") && !held) {
            value = WorldShadeLowering.Lower(expression: expression, scope: scope);
            return true;
        }
        if (!held && (DocumentLowering.MemberContext(scope: scope) is Type spatialType) && (spatialType == typeof(Puck.SignedDistance.SdfSpatialDefinition))) {
            value = WorldShadeLowering.LowerSpatial(expression: expression, scope: scope);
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
        if (fieldKey == "hash") {
            if (expression is IdentifierExpressionNode { Name: "auto" } or OperandExpressionNode { Text: "auto" }) {
                value = System.Text.Json.Nodes.JsonValue.Create(value: "auto");
                return true;
            }
            value = DocumentLowering.EvaluateValue(expr: expression, fieldKey: null, scope: scope);
            var spelling = value?.ToString();

            if (ContentPin.TryParse(pin: out _, text: spelling)) {
                return true;
            }
            scope.Diagnostics.ReportError(code: Puck.Transpiler.Diagnostics.PuckDiagnosticCodes.AddonHash,
                message: $"Hash '{spelling}' is not an authored content pin; write hash: auto for automatic hashing or hash: \"sha256/<64 lowercase hex>\" for a digest. Quoted 'auto', bare digests and 'sha256-64/' are refused.", span: expression.Span);
            return true;
        }
        if (
            (expression is ObjectExpressionNode keyed) &&
            WorldDocumentEmitter.TryLowerKeyed(
            fieldKey: fieldKey,
            properties: keyed.Properties,
            scope: scope,
            value: out var keys
        )
        ) {
            value = keys;

            return true;
        }
        if (expression is AssetExpressionNode asset) {
            value = null;
            if ((scope.Annotations.GetValueOrDefault(key: "AssetContext") is not Assets.AssetCompilationContext context) || (scope.BasePath is null)) {
                scope.Diagnostics.ReportError(code: Puck.Transpiler.Diagnostics.PuckDiagnosticCodes.InvalidValue, message: "An asset reference requires a source path and its sibling asset lock.", span: asset.Span);
            } else if (context.TryResolve(asset.Path, scope.BasePath, asset.Span, scope.Diagnostics, out _)) {
                value = System.Text.Json.Nodes.JsonValue.Create(value: RelocateFileReference(path: asset.Path, scope: scope, writtenBeside: scope.BasePath));
            }
            return true;
        }
        // A file path is written relative to the source that wrote its literal, which a module used from another
        // directory is not the document's own, so the value is re-expressed from there whatever expression carries it.
        if (ReferenceEquals(objA: DocumentLowering.MemberContext(scope: scope), objB: FileReferencePosition)) {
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
            (DocumentLowering.MemberContext(scope: scope) is Type model) &&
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
    /// <remarks>A file path is re-expressed for the document's directory, and an interaction's values read the pool
    /// bindings of the rule they stand in, so neither position is kept.</remarks>
    public bool KeepsAt(object? context) => !(ReferenceEquals(objA: context, objB: FileReferencePosition) ||
        ((context is Type model) && ((model == typeof(WorldInteractionsSection)) || (model == typeof(WorldInteraction)))));
    /// <inheritdoc />
    /// <remarks>A position is the model type a value fills. A call names an arm of the polymorphic type at its
    /// position, or the first arm any type declares under that name when the position is unknown, so a call the
    /// model does not declare (a template, a builtin) has no position.</remarks>
    public object? CallContext(object? context, string callName) => WorldCallArguments.ArmType(baseType: (context as Type), discriminator: callName);
    /// <inheritdoc />
    /// <remarks>An arm is any <c>$type</c> the model declares under any polymorphic base.</remarks>
    public bool NamesArm(string callName) => (WorldCallArguments.ArmType(
        baseType: null,
        discriminator: callName
    ) is not null);
    /// <inheritdoc />
    /// <remarks>A member holding a file path (<see cref="WorldArgumentForm.Path"/>) is positioned as a file reference,
    /// so the value written there is re-expressed for the document being lowered.</remarks>
    public object? MemberContext(object? context, string memberName) => ((context is Type owner)
        ? ((WorldCallArguments.Classify(member: memberName, owner: owner) == WorldArgumentForm.Path)
            ? FileReferencePosition
            : WorldCallArguments.MemberType(member: memberName, owner: owner))
        : null
    );
    /// <inheritdoc />
    /// <remarks>The form is the document model's: <see cref="WorldCallArguments"/> reads it from the member's name
    /// registry role where it carries one and from its type otherwise.</remarks>
    public DocumentValueForm ClassifyMember(object? context, string memberName) => (((context is Type owner)
        ? WorldCallArguments.Classify(member: memberName, owner: owner)
        : WorldArgumentForm.Unclassified
    ) switch {
        WorldArgumentForm.Name => DocumentValueForm.Name,
        WorldArgumentForm.Key => DocumentValueForm.Key,
        WorldArgumentForm.Expression => DocumentValueForm.Expression,
        WorldArgumentForm.Choice => DocumentValueForm.Choice,
        WorldArgumentForm.Text or WorldArgumentForm.Path => DocumentValueForm.Text,
        _ => DocumentValueForm.Unclassified,
    });
    /// <inheritdoc />
    public bool IsChoiceWord(object? context, string memberName, string word) => (
        (context is Type owner) &&
        WorldCallArguments.IsChoiceWord(member: memberName, owner: owner, word: word)
    );
    /// <inheritdoc />
    public System.Text.Json.Nodes.JsonNode? NormalizeMemberValue(System.Text.Json.Nodes.JsonNode? value, DocumentValueForm form, DocumentScope scope) => (
        ((form == DocumentValueForm.Name) &&
        (DocumentLowering.MemberContext(scope: scope) is Type type) && (type == typeof(Puck.State.StateChannelRef)))
            ? WorldDocumentEmitter.NormalizeChannelReference(value: value)
            : value
    );
    /// <inheritdoc />
    public UnitDimension ClassifyField(string fieldKey) => WorldDocumentEmitterUnits.Classify(fieldKey: fieldKey);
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
