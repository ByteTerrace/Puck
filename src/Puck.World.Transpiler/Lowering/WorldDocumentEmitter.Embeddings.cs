using Puck.Assets.Documents;
using Puck.Maths;
using System.Globalization;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.World.Transpiler.Embeddings;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    internal static string? FindDefaultSpace(JsonObject parent) {
        if ((parent["state"]?["spaces"] is JsonArray spacesArr) && (spacesArr.Count == 1)) {
            return spacesArr[0]?["name"]?.ToString();
        }
        return null;
    }
    internal static string? FindRowSpace(JsonObject? rootObj, string rowName) {
        if ((rootObj is not null) && (rootObj["state"]?["world"] is JsonArray worldArr)) {
            foreach (var row in worldArr) {
                if ((row is JsonObject obj) && string.Equals(a: obj["name"]?.ToString(), b: rowName, comparisonType: StringComparison.Ordinal)) {
                    return obj["space"]?.ToString();
                }
            }
        }
        return null;
    }

    private static int ReadDimensions(JsonNode? node) {
        if (node is JsonValue v) {
            if (v.TryGetValue<int>(value: out var i)) {
                return i;
            }
            if (v.TryGetValue<long>(value: out var l)) {
                return ((int)l);
            }
        }
        return 0;
    }

    /// <summary>Reads the embedding identity a lowered document's <c>state.spaces</c> entry declares, reading an
    /// absent model or revision as empty and an absent or non-integer dimension count as zero.</summary>
    /// <param name="space">One object of the lowered document's <c>state.spaces</c> array.</param>
    /// <returns>The declared identity, unvalidated.</returns>
    public static EmbeddingIdentity ReadSpaceIdentity(JsonObject space) {
        ArgumentNullException.ThrowIfNull(argument: space);

        return new EmbeddingIdentity(
            Dimensions: ReadDimensions(node: space["dimensions"]),
            Model: (space["model"]?.ToString() ?? ""),
            Revision: (space["revision"]?.ToString() ?? "")
        );
    }

    internal static EmbeddingIdentity? FindSpaceIdentity(JsonObject? parent, string? spaceName) =>
        ((FindSpace(parent: parent, spaceName: spaceName) is { } space) ? ReadSpaceIdentity(space: space) : null);

    // The lowered declaration of the named space, or of the only one declared when no name is given.
    internal static JsonObject? FindSpace(JsonObject? parent, string? spaceName) {
        if ((parent is null) || (parent["state"]?["spaces"] is not JsonArray spacesArr)) {
            return null;
        }

        if (string.IsNullOrEmpty(value: spaceName)) {
            return (((spacesArr.Count == 1) && (spacesArr[0] is JsonObject defaultObj)) ? defaultObj : null);
        }

        foreach (var node in spacesArr) {
            if ((node is JsonObject obj) && string.Equals(a: obj["name"]?.ToString(), b: spaceName, comparisonType: StringComparison.Ordinal)) {
                return obj;
            }
        }

        return null;
    }

    /// <summary>Reads the metric a lowered document's <c>state.spaces</c> entry declares and, for a euclidean space, its
    /// scale.</summary>
    /// <param name="space">One object of the lowered document's <c>state.spaces</c> array.</param>
    /// <returns>The metric, <see cref="VectorMetric.Cosine"/> unless the entry names euclidean, and the scale's raw
    /// Q48.16 bits, zero when the space is cosine or its scale is absent or does not parse.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    public static (VectorMetric Metric, long ScaleRaw) ReadSpaceMetric(JsonObject space) {
        ArgumentNullException.ThrowIfNull(argument: space);

        var euclidean = string.Equals(a: space["metric"]?.ToString(), b: "euclidean", comparisonType: StringComparison.OrdinalIgnoreCase);
        var scaleRaw = ((euclidean && (space["scale"] is JsonValue scaleNode) &&
            FixedQ4816.TryParse(s: scaleNode.ToJsonString(), provider: CultureInfo.InvariantCulture, result: out var scale))
            ? scale.Value
            : 0L);

        return ((euclidean ? VectorMetric.Euclidean : VectorMetric.Cosine), scaleRaw);
    }
    // The one admission of an authored vector(...) literal, whichever surface wrote it: base64url, carrying exactly
    // as many components as the space it lands in has dimensions. A literal with no space to hold it against — none
    // named and more than one declared — is held to its encoding alone.
    internal static bool TryAdmitVectorLiteral(string text, string? space, DocumentScope scope, SourceSpan span) {
        var root = ((scope.Annotations.TryGetValue(key: "WorldDocumentRoot", value: out var rootNode) && (rootNode is JsonObject rootObj)) ? rootObj : null);
        string? error;
        var declaration = FindSpace(parent: root, spaceName: space);
        var metric = ((declaration is null) ? VectorMetric.Euclidean : ReadSpaceMetric(space: declaration).Metric);
        var admitted = (((declaration is not null) && (ReadSpaceIdentity(space: declaration) is { Dimensions: > 0 } info))
            ? StateVector.TryParseBase64Url(dimensions: info.Dimensions, error: out error, metric: metric, text: text, vector: out _)
            : StateVector.TryParseBase64Url(error: out error, metric: metric, text: text, vector: out _));

        if (!admitted) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorLiteralInvalid,
                message: $"vector(...) literal is invalid: {error}",
                span: span
            );
        }
        return admitted;
    }
    internal static bool TryResolveEmbeddedText(string text, string? space, DocumentScope scope, SourceSpan span, out string base64) {
        base64 = "";
        var resolvedSpace = space;

        if (string.IsNullOrEmpty(value: resolvedSpace)) {
            if (scope.Annotations.TryGetValue(key: "WorldDocumentRoot", value: out var pObj) && (pObj is JsonObject parent)) {
                resolvedSpace = FindDefaultSpace(parent: parent);
            }
        }

        if (!string.IsNullOrEmpty(value: resolvedSpace) &&
            scope.Annotations.TryGetValue(key: "WorldDocumentRoot", value: out var rootNode) &&
            (FindSpace(parent: (rootNode as JsonObject), spaceName: resolvedSpace) is { } declaration) &&
            (ReadSpaceMetric(space: declaration).Metric == VectorMetric.Euclidean)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorOperandMismatch,
                message: $"Euclidean space '{resolvedSpace}' holds positions, so text cannot be embedded into it; write the position as a numeric list.",
                span: span
            );
            return false;
        }

        if (!string.IsNullOrEmpty(value: resolvedSpace)) {
            RecordDiscoveredEmbeddingText(scope: scope, spaceName: resolvedSpace, text: text);
        }

        if (!scope.Annotations.TryGetValue(key: "EmbeddingLock", value: out var lockObj) || (lockObj is not EmbeddingLock lockFile)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbeddingLockMissing,
                message: DiagnosticText.Compose(fix: "Run 'puck embed lock <path>' on the source to resolve its embed(...) texts into the committed lock file", problem: $"The embedding lock has no entry for \"{text}\""),
                span: span
            );
            return false;
        }

        if (string.IsNullOrEmpty(value: resolvedSpace)) {
            if (lockFile.Spaces.Count == 1) {
                resolvedSpace = lockFile.Spaces.Keys.First();
                RecordDiscoveredEmbeddingText(scope: scope, spaceName: resolvedSpace, text: text);
            } else {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.EmbeddingSpaceAmbiguous,
                    message: DiagnosticText.Compose(fix: "Declare a default embedding space in 'spaces', or give the row a 'space(...)' modifier", problem: $"The embedding literal \"{text}\" has no space to be embedded in"),
                    span: span
                );
                return false;
            }
        }

        if (!lockFile.Spaces.TryGetValue(key: resolvedSpace, value: out var lockSpace)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbeddingLockMissing,
                message: DiagnosticText.Compose(fix: "Run 'puck embed lock <path>' on the source to resolve its embed(...) texts into the committed lock file", problem: $"The embedding lock has no entry for \"{text}\""),
                span: span
            );
            return false;
        }

        // Check if space is stale against document declaration
        if (scope.Annotations.TryGetValue(key: "WorldDocumentRoot", value: out var rootObj) && (rootObj is JsonObject rootParent) &&
            (rootParent["state"]?["spaces"] is JsonArray spacesArr)) {
            foreach (var spNode in spacesArr) {
                if ((spNode is JsonObject spObj) && string.Equals(a: spObj["name"]?.ToString(), b: resolvedSpace, comparisonType: StringComparison.Ordinal)) {
                    if (lockFile.IsSpaceStale(identity: ReadSpaceIdentity(space: spObj), spaceName: resolvedSpace)) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.EmbeddingLockStale,
                            message: DiagnosticText.Compose(fix: "Run 'puck embed lock <path>' again to refresh the lock file", problem: $"The embedding lock was made for a different definition of the space '{resolvedSpace}' (its model, revision or dimensions changed)"),
                            span: span
                        );
                        return false;
                    }
                }
            }
        }

        if (lockFile.TryGet(spaceName: resolvedSpace, text: text, vectorBase64Url: out var foundVector)) {
            base64 = foundVector;
            return true;
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.EmbeddingLockMissing,
            message: DiagnosticText.Compose(fix: "Run 'puck embed lock <path>' on the source to resolve its embed(...) texts into the committed lock file", problem: $"The embedding lock has no entry for \"{text}\""),
            span: span
        );
        return false;
    }

    private static void ValidateAndLowerSpacesBlock(BlockNode block, JsonObject stateObj, DocumentScope scope, string statePointer) {
        if (stateObj["spaces"] is not JsonArray spacesArr) {
            spacesArr = [];
            stateObj["spaces"] = spacesArr;
        }

        var spacesPointer = DocumentJsonPointer.Child(name: "spaces", pointer: statePointer);

        scope.SourceMap?.Register(jsonPointer: spacesPointer, span: block.Span);

        var seenSpaceNames = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var existing in spacesArr) {
            if ((existing is JsonObject existingObj) && (existingObj["name"]?.ToString() is { Length: > 0 } existingName)) {
                _ = seenSpaceNames.Add(item: existingName);
            }
        }

        foreach (var (stmt, stmtScope) in DocumentLowering.ExpandBody(
            statements: block.Statements,
            scope: scope,
            inRuleBody: false
        )) {
            if ((stmt is BlockNode spaceBlock) && string.Equals(a: spaceBlock.Identifier, b: "space", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                if (spacesArr.Count >= 16) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: DiagnosticText.Compose(fix: "Merge spaces that share a model and revision, or declare the spaces in separate documents", problem: "The document declares more than 16 embedding spaces, the most one document may hold"),
                        span: spaceBlock.Span
                    );
                    continue;
                }

                var resolvedName = DocumentLowering.ResolveBlockName(block: spaceBlock, scope: stmtScope);

                if (string.IsNullOrEmpty(value: resolvedName) || !CellName.TryParse(candidate: resolvedName, name: out _, reason: out _)) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: $"Embedding space name '{resolvedName}' is invalid — expected a valid cell name.",
                        span: spaceBlock.Span
                    );
                    continue;
                }

                if (!seenSpaceNames.Add(item: resolvedName!)) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: $"Embedding space '{resolvedName}' is declared more than once.",
                        span: spaceBlock.Span
                    );
                    continue;
                }

                var spaceIdx = spacesArr.Count;
                var spacePointer = DocumentJsonPointer.Child(index: spaceIdx, pointer: spacesPointer);
                var oldPointer = stmtScope.CurrentPointer;

                stmtScope.SourceMap?.Register(
                    jsonPointer: spacePointer,
                    span: spaceBlock.Span
                );
                stmtScope.CurrentPointer = spacePointer;

                var spaceObj = DocumentLowering.At(
                    context: WorldDocumentVocabulary.Relaxed(modelType: typeof(StateSpace)),
                    lower: () => LowerBlockToObject(block: spaceBlock, scope: stmtScope),
                    scope: stmtScope
                );

                stmtScope.CurrentPointer = oldPointer;

                spaceObj["name"] = resolvedName;

                // Validate lowered JSON fields so `let` bindings, arithmetic, `if` and templates work identically to literals.
                var model = false;
                var revision = false;
                var dimensions = false;
                var scale = false;
                var euclidean = false;

                foreach (var (fieldName, fieldValue) in spaceObj) {
                    var fieldSpan = (stmtScope.SourceMap?.OriginOf(jsonPointer: DocumentJsonPointer.Child(name: fieldName, pointer: spacePointer))?.Span ?? spaceBlock.Span);

                    switch (fieldName) {
                        case "metric": {
                                var metricName = ((fieldValue is JsonValue mv) && mv.TryGetValue<string>(value: out var mText) ? mText : null);

                                if (string.Equals(a: metricName, b: "euclidean", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                                    euclidean = true;
                                } else if (!string.Equals(a: metricName, b: "cosine", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                                    stmtScope.Diagnostics.ReportError(
                                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                                        message: "Vector space 'metric' must be 'cosine' or 'euclidean'.",
                                        span: fieldSpan
                                    );
                                }
                                break;
                            }
                        case "scale":
                            scale = true;
                            if (!DocumentLowering.TryReadNumber(node: fieldValue, number: out var scaleNum) || (scaleNum <= 0d)) {
                                stmtScope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                                    message: "Vector space 'scale' must be a positive number: the size of one component step in the author's units.",
                                    span: fieldSpan
                                );
                            }
                            break;
                        case "model":
                            model = true;
                            if (!((fieldValue is JsonValue modVal) && modVal.TryGetValue<string>(value: out var mStr) && (mStr.Length is > 0 and <= 128))) {
                                stmtScope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                                    message: "Embedding space 'model' must be a non-empty string of at most 128 characters.",
                                    span: fieldSpan
                                );
                            }
                            break;
                        case "revision":
                            revision = true;
                            if (!((fieldValue is JsonValue revVal) && revVal.TryGetValue<string>(value: out var rStr) && (rStr.Length is > 0 and <= 128))) {
                                stmtScope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                                    message: "Embedding space 'revision' must be a non-empty string of at most 128 characters.",
                                    span: fieldSpan
                                );
                            }
                            break;
                        case "dimensions":
                            dimensions = true;
                            if (!DocumentNumbers.TryInteger(node: fieldValue, number: out var dVal) || (dVal is < 8 or > 1024)) {
                                stmtScope.Diagnostics.ReportError(
                                    code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                                    message: "Embedding space 'dimensions' must be an integer in [8, 1024].",
                                    span: fieldSpan
                                );
                            }
                            break;
                        case "name":
                            break;
                        default:
                            stmtScope.Diagnostics.ReportError(
                                code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                                message: $"Embedding space declares unrecognized field '{fieldName}'.",
                                span: fieldSpan
                            );
                            break;
                    }
                }

                // A euclidean space holds positions no model produced: it takes a scale and refuses an identity; a
                // cosine space is an embedding space, identified by its model and revision.
                if (euclidean) {
                    if (model || revision) {
                        stmtScope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                            message: $"Euclidean space '{resolvedName}' holds positions, not embeddings: it takes no 'model' or 'revision'.",
                            span: spaceBlock.Span
                        );
                    }
                    if (!scale) {
                        stmtScope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                            message: $"Euclidean space '{resolvedName}' requires a 'scale': the size of one component step in the author's units.",
                            span: spaceBlock.Span
                        );
                    }
                } else if (scale) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: $"Embedding space '{resolvedName}' takes a 'scale' only with 'metric: euclidean'.",
                        span: spaceBlock.Span
                    );
                }
                if (!model && !euclidean) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: $"Embedding space '{resolvedName}' requires a 'model' field.",
                        span: spaceBlock.Span
                    );
                }
                if (!revision && !euclidean) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: $"Embedding space '{resolvedName}' requires a 'revision' field.",
                        span: spaceBlock.Span
                    );
                }
                if (!dimensions) {
                    stmtScope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.EmbeddingSpaceInvalid,
                        message: $"Embedding space '{resolvedName}' requires a 'dimensions' field in [8, 1024].",
                        span: spaceBlock.Span
                    );
                }

                spacesArr.AppendNode(item: spaceObj);
            } else {
                ReportUnrecognizedSectionStatement(
                    admitted: "'space' blocks",
                    scope: stmtScope,
                    section: "spaces",
                    stmt: stmt
                );
            }
        }
    }
    // A euclidean row's cell written as a numeric list in the space's units, [x, y, ...], lowers to the one canonical
    // spelling, the base64url of its components quantized by the space's scale (StateSpace.TryQuantize's rule: each value
    // divided by the scale, rounded half to even, exactly).
    private static JsonNode? LowerEuclideanPoint(ArrayExpressionNode point, string context, string spaceName, DocumentScope scope) {
        var root = ((scope.Annotations.TryGetValue(key: "WorldDocumentRoot", value: out var rootNode) && (rootNode is JsonObject rootObj)) ? rootObj : null);

        if ((FindSpace(parent: root, spaceName: spaceName) is not { } declaration) ||
            (ReadSpaceMetric(space: declaration) is not { Metric: VectorMetric.Euclidean, ScaleRaw: > 0L } metric)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorOperandMismatch,
                message: $"A numeric list in {context} names a position, which only a euclidean space with a scale holds; space '{spaceName}' is not one.",
                span: point.Span
            );
            return null;
        }

        var dimensions = ReadSpaceIdentity(space: declaration).Dimensions;

        if (point.Elements.Count != dimensions) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorLiteralInvalid,
                message: $"A position in {context} lists {point.Elements.Count} values where space '{spaceName}' has {dimensions} dimensions.",
                span: point.Span
            );
            return null;
        }

        var raw = new long[dimensions];

        for (var index = 0; (index < dimensions); index++) {
            if (!TryReadAuthoredNumber(expr: point.Elements[index], rawBits: out raw[index], scope: scope)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.VectorLiteralInvalid,
                    message: $"A position in {context} takes numbers; value {index} is not one.",
                    span: point.Elements[index].Span
                );
                return null;
            }
        }

        var components = new sbyte[dimensions];

        if (!SignedByteVectorFunctions.TryDivideRounded(components: raw, destination: components, divisor: metric.ScaleRaw)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorLiteralInvalid,
                message: $"A position in {context} lies beyond 127 steps of space '{spaceName}''s scale on some axis.",
                span: point.Span
            );
            return null;
        }

        return JsonValue.Create(value: StateVector.CreateUnchecked(components: components).ToBase64Url());
    }
    // Resolves a name-taking argument (a bare name, a quoted string, an interpolated string, a `let` binding, or a
    // template parameter) to the text it denotes.
    internal static string? ResolveNameArgument(ExpressionNode expr, DocumentScope scope) =>
        ((DocumentLowering.LowerValue(expr: expr, scope: scope) is JsonValue value) && value.TryGetValue<string>(value: out var text) && (text.Length > 0))
            ? text
            : null;
    // Evaluates a compile-time numeric expression to raw Q48.16 bits.
    private static bool TryReadAuthoredNumber(ExpressionNode expr, DocumentScope scope, out long rawBits) {
        var lowered = DocumentLowering.LowerValue(expr: expr, scope: scope);

        if (lowered is JsonValue value) {
            if (value.TryGetValue<long>(value: out var integer) &&
                FixedQ4816.TryParse(s: integer.ToString(provider: CultureInfo.InvariantCulture), provider: CultureInfo.InvariantCulture, result: out var fixedInt)) {
                rawBits = fixedInt.Value;
                return true;
            }
            if (value.TryGetValue<decimal>(value: out var exact) &&
                FixedQ4816.TryParse(s: exact.ToString(provider: CultureInfo.InvariantCulture), provider: CultureInfo.InvariantCulture, result: out var fixedExact)) {
                rawBits = fixedExact.Value;
                return true;
            }
            if (value.TryGetValue<double>(value: out var number) && double.IsFinite(d: number)) {
                rawBits = FixedQ4816.FromDouble(value: number).Value;
                return true;
            }
        }

        rawBits = 0L;
        return false;
    }
    private static JsonNode? LowerVectorCellValue(
        ExpressionNode expr,
        string context,
        string spaceName,
        DocumentScope scope
    ) {
        if (expr is LiteralExpressionNode { Unit: null, Value: string text }) {
            if (TryResolveEmbeddedText(text, spaceName, scope, expr.Span, out var b64)) {
                return JsonValue.Create(b64)!;
            }
            return null;
        }

        if (expr is ArrayExpressionNode point) {
            return LowerEuclideanPoint(context: context, point: point, scope: scope, spaceName: spaceName);
        }

        if (expr is CallExpressionNode call) {
            if (string.Equals(a: call.Name, b: "embed", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                if ((call.Arguments.Count == 0) || (call.Arguments[0].Value is not LiteralExpressionNode { Value: string embedText })) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.VectorLiteralMisplaced,
                        message: $"embed(...) in {context} expects a string literal argument.",
                        span: call.Span
                    );
                    return null;
                }

                var embedSpace = spaceName;

                if (call.Arguments.Count > 1) {
                    var spaceArg = (call.Arguments.FirstOrDefault(predicate: a => string.Equals(a: a.Name, b: "space", comparisonType: StringComparison.OrdinalIgnoreCase))
                                   ?? call.Arguments[1]);

                    if (ResolveNameArgument(expr: spaceArg.Value, scope: scope) is { } resolvedSpace) {
                        embedSpace = resolvedSpace;
                    }
                }

                if (!string.Equals(a: embedSpace, b: spaceName, comparisonType: StringComparison.Ordinal)) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.VectorOperandMismatch,
                        message: $"embed space '{embedSpace}' does not match row space '{spaceName}'.",
                        span: call.Span
                    );
                    return null;
                }

                if (TryResolveEmbeddedText(embedText, embedSpace, scope, call.Span, out var b64)) {
                    return JsonValue.Create(b64)!;
                }
                return null;
            }

            if (string.Equals(a: call.Name, b: "vector", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                if ((call.Arguments.Count == 0) || (call.Arguments[0].Value is not LiteralExpressionNode { Value: string vecBase64 })) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.VectorLiteralInvalid,
                        message: $"vector(...) in {context} expects a base64url string argument.",
                        span: call.Span
                    );
                    return null;
                }

                return (TryAdmitVectorLiteral(scope: scope, space: spaceName, span: call.Span, text: vecBase64)
                    ? JsonValue.Create(vecBase64)
                    : null);
            }
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.VectorLiteralMisplaced,
            message: $"Value in {context} must be a string, embed(...), or vector(...) literal.",
            span: expr.Span
        );
        return null;
    }
    private static void ValidateVectorCeilings(
        string rowName,
        int? capacity,
        int cellCount,
        int dimensions,
        DocumentScope scope,
        SourceSpan span,
        ref long totalVectorBytes
    ) {
        var rowCeiling = Math.Max(val1: 1, val2: (capacity ?? cellCount));
        var rowBytes = (((long)rowCeiling) * dimensions);

        if (rowBytes > 65536) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorRowTooLarge,
                message: $"Vector row '{rowName}' byte ceiling ({rowCeiling} × {dimensions} = {rowBytes}) exceeds limit of 65536 bytes.",
                span: span
            );
        }

        totalVectorBytes += rowBytes;
        if (totalVectorBytes > ((4L * 1024) * 1024)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorRowTooLarge,
                message: $"Total vector section size ({totalVectorBytes} bytes) exceeds limit of 4194304 bytes (4 MiB).",
                span: span
            );
        }
    }
    private static JsonObject? CreateEmbedsCompanionRow(
        IReadOnlyList<(StateCellEntryNode Cell, DocumentScope Scope)> textCells,
        StateModifierNode embedsMod,
        JsonObject textRowObj,
        JsonObject rootObj,
        DocumentScope scope,
        ref long totalVectorBytes
    ) {
        if (embedsMod.Arguments.Count == 0) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbedsInvalid,
                message: "embeds modifier requires a companion vector table name.",
                span: embedsMod.Span
            );
            return null;
        }

        var companionName = ResolveNameArgument(expr: embedsMod.Arguments[0].Value, scope: scope);

        if (string.IsNullOrEmpty(value: companionName) || !CellName.TryParse(candidate: companionName, name: out _, reason: out _)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbedsInvalid,
                message: $"Companion vector table name '{companionName}' is invalid.",
                span: embedsMod.Span
            );
            return null;
        }

        string? spaceName = null;

        if (embedsMod.Arguments.Count > 1) {
            var spaceArg = (embedsMod.Arguments.FirstOrDefault(predicate: a => string.Equals(a: a.Name, b: "space", comparisonType: StringComparison.OrdinalIgnoreCase))
                           ?? embedsMod.Arguments[1]);

            spaceName = ResolveNameArgument(expr: spaceArg.Value, scope: scope);
        }

        if (string.IsNullOrEmpty(value: spaceName)) {
            spaceName = FindDefaultSpace(parent: rootObj);
        }

        if (string.IsNullOrEmpty(value: spaceName)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbeddingSpaceUnknown,
                message: $"Companion vector row '{companionName}' names no space and there is no default space in the document.",
                span: embedsMod.Span
            );
            return null;
        }

        var spaceInfo = FindSpaceIdentity(parent: rootObj, spaceName: spaceName);

        if (!spaceInfo.HasValue) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.EmbeddingSpaceUnknown,
                message: $"Embedding space '{spaceName}' declared on companion row '{companionName}' was not found in 'spaces'.",
                span: embedsMod.Span
            );
            return null;
        }

        var companionObj = new JsonObject {
            ["name"] = companionName,
            ["kind"] = "Vector",
            ["space"] = spaceName,
        };

        if (textRowObj["capacity"] is JsonValue capVal) {
            companionObj["capacity"] = capVal.DeepClone();
        }
        if (textRowObj["evicts"] is JsonValue evictsVal) {
            companionObj["evicts"] = evictsVal.DeepClone();
        }
        if (textRowObj["visibility"] is JsonValue visVal) {
            companionObj["visibility"] = visVal.DeepClone();
        }

        var cellsArr = new JsonArray();

        foreach (var (cell, _) in textCells) {
            var cellObj = new JsonObject { ["key"] = cell.Key };

            if (cell.Value is LiteralExpressionNode { Value: string textVal }) {
                if (TryResolveEmbeddedText(textVal, spaceName, scope, cell.Span, out var b64)) {
                    cellObj["value"] = b64;
                }
            }
            cellsArr.AppendNode(item: cellObj);
        }

        if (cellsArr.Count > 0) {
            companionObj["cells"] = cellsArr;
        } else if (!companionObj.ContainsKey(propertyName: "capacity")) {
            companionObj["domain"] = new JsonObject { ["$type"] = "keys" };
        }

        int? capInt = (((textRowObj["capacity"] is JsonValue cv) && cv.TryGetValue<int>(value: out var ci)) ? ci : null);

        ValidateVectorCeilings(companionName!, capInt, cellsArr.Count, spaceInfo.Value.Dimensions, scope, embedsMod.Span, ref totalVectorBytes);

        return companionObj;
    }
    private static JsonObject LowerTransformStatement(TransformStatementNode transform, DocumentScope scope) {
        var call = transform.Transform;

        if (call.Name is "mix" or "mean" or "nearest" or "remember" or "point") {
            DocumentLowering.RefuseMisspelledArguments(call: call, scope: scope);
        }

        var inner = DocumentLowering.At(scope: scope, context: typeof(StateTransform), lower: () => call.Name switch {
            "mix" => LowerMixTransform(call: call, scope: scope),
            "mean" => LowerMeanTransform(call: call, scope: scope),
            "point" => LowerPointTransform(call: call, scope: scope),
            "nearest" => LowerNearestTransform(call: call, scope: scope),
            "pushRay" => LowerPushRayTransform(call: call, scope: scope),
            "remember" => LowerRememberTransform(call: call, scope: scope),
            _ => ((JsonObject)LowerExpression(call, scope)!),
        });

        return new JsonObject {
            ["$type"] = "transformState",
            ["transform"] = inner,
        };
    }
    private static JsonObject LowerPushRayTransform(CallExpressionNode call, DocumentScope scope) {
        var lowered = ((JsonObject)LowerExpression(call, scope)!);

        if (
            (lowered["from"] is JsonValue fromValue) &&
            fromValue.TryGetValue<string>(value: out var from) &&
            TryPoolBindingField(binding: out var binding, field: out var field, scope: scope, text: from)
        ) {
            lowered["from"] = StateChannelRefJsonConverter.ToNode(value: StateChannelRef.OfBindingField(
                binding: binding,
                field: field
            ));
        }
        return lowered;
    }
    private static JsonObject LowerMixTransform(CallExpressionNode call, DocumentScope scope) {
        var into = "";
        ExpressionNode? termsExpr = null;

        foreach (var arg in call.Arguments) {
            if (string.Equals(a: arg.Name, b: "into", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                into = FormatTransformOperand(expr: arg.Value, scope: scope);
            } else if (string.Equals(a: arg.Name, b: "terms", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                termsExpr = arg.Value;
            }
        }

        if (string.IsNullOrEmpty(value: into) && (call.Arguments.Count > 0)) {
            into = FormatTransformOperand(expr: call.Arguments[0].Value, scope: scope);
        }
        if ((termsExpr is null) && (call.Arguments.Count > 1)) {
            termsExpr = call.Arguments[1].Value;
        }

        var termsArr = new JsonArray();

        if (termsExpr is ArrayExpressionNode arr) {
            if (arr.Elements.Count is < 1 or > 8) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.VectorMixInvalid,
                    message: $"'mix' requires 1 to 8 terms, got {arr.Elements.Count}.",
                    span: call.Span
                );
            }

            foreach (var elem in arr.Elements) {
                if (elem is ObjectExpressionNode obj) {
                    var fromStr = "";
                    var weight = 0;
                    var hasWeight = false;

                    foreach (var prop in obj.Properties) {
                        if (string.Equals(a: prop.Name, b: "from", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                            fromStr = FormatTransformOperand(expr: prop.Value, scope: scope);
                        } else if (string.Equals(a: prop.Name, b: "weight", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                            if (DocumentNumbers.TryInteger(node: DocumentLowering.LowerValue(expr: prop.Value, scope: scope), number: out var wVal)) {
                                weight = ((int)wVal);
                                hasWeight = true;
                            }
                        }
                    }

                    if (!hasWeight || (weight == 0) || (weight < -1000) || (weight > 1000)) {
                        scope.Diagnostics.ReportError(
                            code: PuckDiagnosticCodes.VectorMixInvalid,
                            message: $"mix term weight must be a non-zero integer in [-1000, 1000], got {weight}.",
                            span: elem.Span
                        );
                    }

                    termsArr.AppendNode(item: new JsonObject {
                        ["from"] = fromStr,
                        ["weight"] = weight,
                    });
                }
            }
        } else {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorMixInvalid,
                message: "'mix' requires a 'terms' array.",
                span: call.Span
            );
        }

        return new JsonObject {
            ["$type"] = "mix",
            ["into"] = into,
            ["terms"] = termsArr,
        };
    }
    // point(into: cell, from: [expr, ...]): each element is an expression a rule evaluates when it fires, bound as a
    // local's expression is and lowered to its IR here, since the document-wide expression walk converts members by
    // name and leaves list elements as text.
    private static JsonObject LowerPointTransform(CallExpressionNode call, DocumentScope scope) {
        var into = "";
        var from = new JsonArray();

        foreach (var arg in call.Arguments) {
            if (string.Equals(a: arg.Name, b: "into", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                into = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
            } else if (string.Equals(a: arg.Name, b: "from", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                if (arg.Value is ArrayExpressionNode values) {
                    foreach (var value in values.Elements) {
                        from.Add(item: WorldExpressionJson.Node(
                            diagnostics: scope.Diagnostics,
                            text: DocumentExpression(text: BindOperand(
                                operand: Puck.Transpiler.Parsing.PuckParser.CreateOperand(expression: value, form: DocumentValueForm.Expression),
                                scope: scope
                            ))
                        ));
                    }
                } else {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.VectorOperandMismatch,
                        message: "point(...) takes 'from' as a list of expressions, one per dimension of its space.",
                        span: arg.Value.Span
                    );
                }
            }
        }

        return new JsonObject {
            ["$type"] = "point",
            ["into"] = into,
            ["from"] = from,
        };
    }
    private static JsonObject LowerMeanTransform(CallExpressionNode call, DocumentScope scope) {
        var from = "";
        var into = "";
        string? where = null;

        foreach (var arg in call.Arguments) {
            if (string.Equals(a: arg.Name, b: "from", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                from = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
            } else if (string.Equals(a: arg.Name, b: "into", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                into = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
            } else if (string.Equals(a: arg.Name, b: "where", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                where = GetStringOrIdent(expr: arg.Value, scope: scope);
            }
        }

        var result = new JsonObject {
            ["$type"] = "mean",
            ["from"] = from,
            ["into"] = into,
        };

        if (!string.IsNullOrEmpty(value: where)) {
            result["where"] = where;
        }

        return result;
    }
    private static JsonObject LowerNearestTransform(CallExpressionNode call, DocumentScope scope) {
        var from = "";
        var query = "";
        var into = "";
        var k = 1;
        string? threshold = null;
        string? where = null;
        string? exclude = null;
        var farthest = false;

        foreach (var arg in call.Arguments) {
            switch (arg.Name?.ToLowerInvariant()) {
                case "from":
                    from = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
                    break;
                case "query":
                    query = FormatTransformOperand(expr: arg.Value, scope: scope);
                    break;
                case "into":
                    into = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
                    break;
                case "k":
                    if (arg.Value is LiteralExpressionNode { Value: long kVal }) {
                        k = ((int)kVal);
                    }
                    break;
                case "threshold":
                    if (arg.Value is LiteralExpressionNode { Value: var tVal }) {
                        threshold = Convert.ToString(tVal, CultureInfo.InvariantCulture);
                    }
                    break;
                case "where":
                    where = GetStringOrIdent(expr: arg.Value, scope: scope);
                    break;
                case "exclude":
                    exclude = GetStringOrIdent(expr: arg.Value, scope: scope);
                    break;
                case "farthest":
                    if (arg.Value is LiteralExpressionNode { Value: bool fVal }) {
                        farthest = fVal;
                    }
                    break;
            }
        }

        if (k is < 1 or > 64) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.VectorOperandMismatch,
                message: $"'nearest' k must be in [1, 64], got {k}.",
                span: call.Span
            );
        }

        var result = new JsonObject {
            ["$type"] = "nearest",
            ["from"] = from,
            ["query"] = query,
            ["into"] = into,
            ["k"] = k,
        };

        if (threshold is not null) {
            result["threshold"] = threshold;
        }
        if (where is not null) {
            result["where"] = where;
        }
        if (exclude is not null) {
            result["exclude"] = exclude;
        }
        if (farthest) {
            result["farthest"] = true;
        }

        return result;
    }
    private static JsonObject LowerRememberTransform(CallExpressionNode call, DocumentScope scope) {
        var into = "";
        var key = "";
        var from = "";
        var unlessWithin = "0.9";

        foreach (var arg in call.Arguments) {
            switch (arg.Name?.ToLowerInvariant()) {
                case "into":
                    into = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
                    break;
                case "key":
                    key = (GetStringOrIdent(expr: arg.Value, scope: scope) ?? "");
                    break;
                case "from":
                    from = FormatTransformOperand(expr: arg.Value, scope: scope);
                    break;
                case "unlesswithin":
                    if (arg.Value is LiteralExpressionNode { Value: var uwVal }) {
                        unlessWithin = (Convert.ToString(uwVal, CultureInfo.InvariantCulture) ?? "0.9");
                    }
                    break;
            }
        }

        if (decimal.TryParse(unlessWithin, NumberStyles.Number, CultureInfo.InvariantCulture, out var uwDec)) {
            // The upper bound depends on the destination space's metric (a cosine in [0, 1], or a euclidean
            // distance), which the rule compiler checks; only a negative threshold is wrong in every space.
            if (uwDec < 0m) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.VectorOperandMismatch,
                    message: $"'remember' unlessWithin must be at least 0, got {unlessWithin}.",
                    span: call.Span
                );
            }
        }

        return new JsonObject {
            ["$type"] = "remember",
            ["into"] = into,
            ["key"] = key,
            ["from"] = from,
            ["unlessWithin"] = unlessWithin,
        };
    }
    private static string FormatTransformOperand(ExpressionNode expr, DocumentScope scope) {
        // A vector operand written bare is held as text; its literal forms are calls, read as one.
        if (
            (expr is OperandExpressionNode { Text: var written }) &&
            (written.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "embed(") || written.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "vector("))
        ) {
            expr = Puck.Transpiler.Parsing.PuckParser.ParseExpression(source: written);
        }
        if (expr is CallExpressionNode call) {
            if (string.Equals(a: call.Name, b: "embed", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                if ((call.Arguments.Count > 0) && (call.Arguments[0].Value is LiteralExpressionNode { Value: string text })) {
                    string? sp = null;

                    if (call.Arguments.Count > 1) {
                        var spArg = (call.Arguments.FirstOrDefault(predicate: a => string.Equals(a: a.Name, b: "space", comparisonType: StringComparison.OrdinalIgnoreCase))
                                    ?? call.Arguments[1]);

                        sp = GetStringOrIdent(expr: spArg.Value, scope: scope);
                    }
                    if (TryResolveEmbeddedText(text, sp, scope, call.Span, out var b64)) {
                        return $"vector(\"{b64}\")";
                    }
                }
            } else if (string.Equals(a: call.Name, b: "vector", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                if ((call.Arguments.Count > 0) && (call.Arguments[0].Value is LiteralExpressionNode { Value: string b64 })) {
                    return $"vector(\"{b64}\")";
                }
            }
        }

        if (expr is LiteralExpressionNode { Value: string literalText }) { return literalText; }
        var operand = Puck.Transpiler.Parsing.PuckParser.CreateOperand(expr, DocumentValueForm.Expression);
        return BindOperand(operand, scope);
    }
    private static string? GetStringOrIdent(ExpressionNode? expr, DocumentScope scope) => expr switch {
        LiteralExpressionNode { Value: string s } => s,
        IdentifierExpressionNode ident => ident.Name,
        OperandExpressionNode operand => (((LowerOperandArgument(operand: operand, scope: scope) is JsonValue lowered) && lowered.TryGetValue<string>(value: out var spelled)) ? spelled : operand.Text),
        _ => null,
    };
    // Resolve vector payloads in the program, including fold bodies. Preserve the subprogram table and avoid
    // allocating a replacement instruction array when no literal needs embedding.
    private static ExpressionProgram ResolveEmbeddedOperands(ExpressionProgram program, string? expectedSpace, DocumentScope scope, SourceSpan span) {
        var instructions = Resolve(instructions: program.Instructions);
        Subprogram[]? subprograms = null;

        for (var index = 0; (index < program.Subprograms.Count); index++) {
            var subprogram = program.Subprograms[index];
            var resolved = Resolve(instructions: subprogram.Instructions);

            if (!ReferenceEquals(objA: resolved, objB: subprogram.Instructions)) {
                subprograms ??= program.Subprograms.ToArray();
                subprograms[index] = subprogram with { Instructions = resolved };
            }
        }
        return ((ReferenceEquals(objA: instructions, objB: program.Instructions) && (subprograms is null))
            ? program : program with { Instructions = instructions, Subprograms = (subprograms ?? program.Subprograms) });

        IReadOnlyList<Instruction> Resolve(IReadOnlyList<Instruction> instructions) {
            Instruction[]? newTokens = null;

            for (var index = 0; (index < instructions.Count); index++) {
                var token = instructions[index];

                if (token.Payload is InstructionPayload.Vector vecCall) {
                    var left = vecCall.Left;
                    var right = vecCall.Right;

                    string? leftRowSpace = null;
                    string? rightRowSpace = null;

                    if (scope.Annotations.TryGetValue(key: "WorldDocumentRoot", value: out var rObj) && (rObj is JsonObject root)) {
                        if (left is VectorOperand.Cell lc) {
                            leftRowSpace = FindRowSpace(rootObj: root, rowName: lc.Name.Spelling);
                        }
                        if (right is VectorOperand.Cell rc) {
                            rightRowSpace = FindRowSpace(rootObj: root, rowName: rc.Name.Spelling);
                        }
                    }

                    if (left is VectorOperand.Embed leftEmbed) {
                        var sp = (leftEmbed.Space ?? (expectedSpace ?? rightRowSpace));

                        if (TryResolveEmbeddedText(leftEmbed.Text, sp, scope, span, out var b64)) {
                            left = new VectorOperand.Literal(Value: b64);
                            newTokens ??= instructions.ToArray();
                        }
                    }

                    if (right is VectorOperand.Embed rightEmbed) {
                        var sp = (rightEmbed.Space ?? (expectedSpace ?? leftRowSpace));

                        if (TryResolveEmbeddedText(rightEmbed.Text, sp, scope, span, out var b64)) {
                            right = new VectorOperand.Literal(Value: b64);
                            newTokens ??= instructions.ToArray();
                        }
                    }

                    if (newTokens is not null) { newTokens[index] = Instruction.Vector(operation: token.Operation, left: left, right: right); }
                }
            }

            return (newTokens ?? instructions);
        }
    }
}
