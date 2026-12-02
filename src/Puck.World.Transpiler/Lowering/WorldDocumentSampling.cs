using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Maths;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.World.Authoring;

namespace Puck.World.Transpiler.Lowering;

// The same seeded fixed-point sampler as a placement's Scatter region, exposed before ordinary map/filter
// lowering so authors can express masks, species and variation without writing another point generator.
internal static class WorldDocumentSampling {
    private static readonly string[] Arguments = ["cellSize", "width", "depth", "spacing", "radius", "seed", "worldSeed"];

    public static JsonArray Scatter(CallExpressionNode call, DocumentScope scope) {
        var values = new JsonNode?[Arguments.Length];
        var supplied = new bool[Arguments.Length];
        var positional = 0;

        DocumentEvaluationException Invalid(string message) => new($"scatterPoints: {message}", call.Span, PuckDiagnosticCodes.InvalidValue);
        foreach (var argument in call.Arguments) {
            var index = ((argument.Name is null) ? positional++ : Array.IndexOf(array: Arguments, value: argument.Name));

            if ((index < 0) || (index >= Arguments.Length) || supplied[index]) {
                throw Invalid(message: $"unknown or repeated argument '{(argument.Name ?? index.ToString(provider: CultureInfo.InvariantCulture))}'.");
            }
            supplied[index] = true;
            values[index] = DocumentLowering.EvaluateValue(argument.Value, scope);
        }
        for (var i = 0; (i < 4); i++) { if (!supplied[i]) { throw Invalid(message: $"'{Arguments[i]}' is required."); } }
        long Whole(int index, long fallback) {
            if (!supplied[index]) { return fallback; }
            if (!long.TryParse(values[index]?.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) {
                throw Invalid(message: $"'{Arguments[index]}' must be a whole number.");
            }
            return n;
        }
        if (!double.TryParse(values[0]?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var cell) ||
            !float.IsFinite(f: ((float)cell)) || (cell <= 0)) { throw Invalid(message: "cellSize must be positive and finite."); }
        var width = Whole(fallback: 0, index: 1); var depth = Whole(fallback: 0, index: 2); var spacing = Whole(fallback: 0, index: 3); var radius = Whole(fallback: 1, index: 4); var seed = Whole(fallback: 0, index: 5);

        if ((width < 0) || (depth < 0) || (width > int.MaxValue) || (depth > int.MaxValue) || (spacing < 2) || (spacing > int.MaxValue) ||
            (radius < 1) || (radius > (spacing / 2)) || (seed < 0) || (seed > uint.MaxValue) || ((Math.Max(val1: width, val2: depth) + spacing) > int.MaxValue)) {
            throw Invalid(message: "width/depth must be nonnegative cells, spacing at least 2, radius in 1..spacing/2 and seed in the unsigned 32-bit range.");
        }
        var worldSeed = 0UL;

        if (supplied[6] && !ulong.TryParse(values[6]?.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out worldSeed)) {
            throw Invalid(message: "worldSeed must be an unsigned 64-bit integer.");
        }
        var edge = FixedQ4816.FromDouble(value: ((float)cell));

        if (edge <= FixedQ4816.Zero) { throw Invalid(message: "cellSize must be representable as a positive fixed-point edge."); }
        var count = CreationStampSampling.ScatterInstanceCeiling(depth: ((int)depth), spacing: ((int)spacing), width: ((int)width));

        scope.Budget.Collection(count: count, span: call.Span);
        var points = CreationStampSampling.ResolveScatter(cellSize: edge, depth: ((int)depth), radius: ((int)radius),
            seed: ((uint)seed), spacing: ((int)spacing), width: ((int)width), worldSeed: worldSeed);
        var result = new JsonArray();

        foreach (var point in points) {
            result.AppendNode(item: new JsonArray(JsonValue.Create(((double)point.X)), JsonValue.Create(0), JsonValue.Create(((double)point.Z))));
        }
        return result;
    }

    private static readonly string[] BlueNoise2DArguments = ["width", "depth", "minSpacing", "seed", "worldSeed"];
    private static readonly string[] BlueNoise3DArguments = ["width", "height", "depth", "minSpacing", "seed", "worldSeed"];

    /// <summary>Evaluates 2D progressive blue-noise candidates centered at the origin, returning <c>[x, 0, z]</c> positions.</summary>
    public static JsonArray BlueNoise2D(CallExpressionNode call, DocumentScope scope) {
        var (values, supplied) = ReadArguments(call: call, caller: "blueNoisePoints", names: BlueNoise2DArguments, requiredCount: 3, scope: scope);
        var width = ReadPositiveNumber(values: values, index: 0, name: "width", caller: "blueNoisePoints", span: call.Span);
        var depth = ReadPositiveNumber(values: values, index: 1, name: "depth", caller: "blueNoisePoints", span: call.Span);
        var spacing = ReadPositiveNumber(values: values, index: 2, name: "minSpacing", caller: "blueNoisePoints", span: call.Span);
        var seed = ReadSeed(values: values, supplied: supplied, index: 3, caller: "blueNoisePoints", span: call.Span);
        var worldSeed = ReadWorldSeed(values: values, supplied: supplied, index: 4, caller: "blueNoisePoints", span: call.Span);
        var halfWidth = (width * FixedQ4816.FromDouble(value: 0.5));
        var halfDepth = (depth * FixedQ4816.FromDouble(value: 0.5));
        var combinedSeed = seed ^ PackedIntPair.FoldXor(value: worldSeed);
        var samples = new List<ProgressiveBlueNoiseSample2D>();

        ProgressiveBlueNoise.SampleRegion2D(
            destination: samples,
            maxX: halfWidth,
            maxZ: halfDepth,
            minX: -halfWidth,
            minZ: -halfDepth,
            seed: combinedSeed,
            spacing: spacing
        );
        scope.Budget.Collection(count: samples.Count, span: call.Span);

        var result = new JsonArray();

        foreach (var sample in samples) {
            result.AppendNode(item: new JsonArray(JsonValue.Create(((double)sample.X)), JsonValue.Create(0), JsonValue.Create(((double)sample.Z))));
        }
        return result;
    }
    /// <summary>Evaluates 3D progressive blue-noise candidates centered at the origin, returning <c>[x, y, z]</c> positions.</summary>
    public static JsonArray BlueNoise3D(CallExpressionNode call, DocumentScope scope) {
        var (values, supplied) = ReadArguments(call: call, caller: "blueNoisePoints3D", names: BlueNoise3DArguments, requiredCount: 4, scope: scope);
        var width = ReadPositiveNumber(values: values, index: 0, name: "width", caller: "blueNoisePoints3D", span: call.Span);
        var height = ReadPositiveNumber(values: values, index: 1, name: "height", caller: "blueNoisePoints3D", span: call.Span);
        var depth = ReadPositiveNumber(values: values, index: 2, name: "depth", caller: "blueNoisePoints3D", span: call.Span);
        var spacing = ReadPositiveNumber(values: values, index: 3, name: "minSpacing", caller: "blueNoisePoints3D", span: call.Span);
        var seed = ReadSeed(values: values, supplied: supplied, index: 4, caller: "blueNoisePoints3D", span: call.Span);
        var worldSeed = ReadWorldSeed(values: values, supplied: supplied, index: 5, caller: "blueNoisePoints3D", span: call.Span);
        var half = FixedQ4816.FromDouble(value: 0.5);
        var halfExtents = new FixedVector3(X: (width * half), Y: (height * half), Z: (depth * half));
        var combinedSeed = seed ^ PackedIntPair.FoldXor(value: worldSeed);
        var samples = new List<ProgressiveBlueNoiseSample3D>();

        ProgressiveBlueNoise.SampleRegion3D(
            destination: samples,
            max: halfExtents,
            min: -halfExtents,
            seed: combinedSeed,
            spacing: spacing
        );
        scope.Budget.Collection(count: samples.Count, span: call.Span);

        var result = new JsonArray();

        foreach (var sample in samples) {
            result.AppendNode(item: new JsonArray(JsonValue.Create(((double)sample.Position.X)), JsonValue.Create(((double)sample.Position.Y)), JsonValue.Create(((double)sample.Position.Z))));
        }
        return result;
    }

    private static (JsonNode?[] Values, bool[] Supplied) ReadArguments(CallExpressionNode call, DocumentScope scope, string[] names, int requiredCount, string caller) {
        var values = new JsonNode?[names.Length];
        var supplied = new bool[names.Length];
        var positional = 0;

        foreach (var argument in call.Arguments) {
            var index = ((argument.Name is null) ? positional++ : Array.IndexOf(array: names, value: argument.Name));

            if ((index < 0) || (index >= names.Length) || supplied[index]) {
                throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: unknown or repeated argument '{(argument.Name ?? index.ToString(provider: CultureInfo.InvariantCulture))}'.", span: call.Span);
            }
            supplied[index] = true;
            values[index] = DocumentLowering.EvaluateValue(expr: argument.Value, fieldKey: null, scope: scope);
        }
        for (var i = 0; (i < requiredCount); i++) {
            if (!supplied[i]) {
                throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: '{names[i]}' is required.", span: call.Span);
            }
        }
        return (values, supplied);
    }
    private static FixedQ4816 ReadPositiveNumber(JsonNode?[] values, int index, string name, string caller, Puck.Transpiler.Diagnostics.SourceSpan span) {
        if (!double.TryParse(values[index]?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(d: parsed) || (parsed <= 0)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: '{name}' must be positive and finite.", span: span);
        }
        var fixedValue = FixedQ4816.FromDouble(value: parsed);

        if (fixedValue <= FixedQ4816.Zero) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: '{name}' must be representable as a positive fixed-point value.", span: span);
        }
        return fixedValue;
    }
    private static uint ReadSeed(JsonNode?[] values, bool[] supplied, int index, string caller, Puck.Transpiler.Diagnostics.SourceSpan span) {
        if (!supplied[index]) {
            return 0u;
        }
        if (!uint.TryParse(values[index]?.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var seed)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: 'seed' must be an unsigned 32-bit integer.", span: span);
        }
        return seed;
    }
    private static ulong ReadWorldSeed(JsonNode?[] values, bool[] supplied, int index, string caller, Puck.Transpiler.Diagnostics.SourceSpan span) {
        if (!supplied[index]) {
            return 0UL;
        }
        if (!ulong.TryParse(values[index]?.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var worldSeed)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: 'worldSeed' must be an unsigned 64-bit integer.", span: span);
        }
        return worldSeed;
    }
}
