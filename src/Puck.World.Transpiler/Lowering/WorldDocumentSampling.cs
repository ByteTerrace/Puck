using System.Globalization;
using Puck.Maths;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

// Seeded fixed-point blue-noise point sets, exposed before ordinary map/filter lowering so authors can express
// masks, species and variation without writing another point generator.
internal static class WorldDocumentSampling {
    private static readonly string[] BlueNoise2DArguments = ["width", "depth", "minSpacing", "seed", "worldSeed"];
    private static readonly string[] BlueNoise3DArguments = ["width", "height", "depth", "minSpacing", "seed", "worldSeed"];

    /// <summary>Evaluates 2D progressive blue-noise candidates centered at the origin, returning <c>[x, 0, z]</c> positions.</summary>
    public static DocumentArray BlueNoise2D(CallExpressionNode call, DocumentScope scope) {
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

        var result = new DocumentArrayBuilder();

        foreach (var sample in samples) {
            result.Add(item: DocumentArray.Of(items: [DocumentPrimitive.Create(value: ((double)sample.X)), DocumentPrimitive.Create(value: 0), DocumentPrimitive.Create(value: ((double)sample.Z))]));
        }
        return result.ToValue();
    }
    /// <summary>Evaluates 3D progressive blue-noise candidates centered at the origin, returning <c>[x, y, z]</c> positions.</summary>
    public static DocumentArray BlueNoise3D(CallExpressionNode call, DocumentScope scope) {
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

        var result = new DocumentArrayBuilder();

        foreach (var sample in samples) {
            result.Add(item: DocumentArray.Of(items: [DocumentPrimitive.Create(value: ((double)sample.Position.X)), DocumentPrimitive.Create(value: ((double)sample.Position.Y)), DocumentPrimitive.Create(value: ((double)sample.Position.Z))]));
        }
        return result.ToValue();
    }

    private static (DocumentValue?[] Values, bool[] Supplied) ReadArguments(CallExpressionNode call, DocumentScope scope, string[] names, int requiredCount, string caller) {
        var values = new DocumentValue?[names.Length];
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
    private static FixedQ4816 ReadPositiveNumber(DocumentValue?[] values, int index, string name, string caller, Puck.Transpiler.Diagnostics.SourceSpan span) {
        if (!double.TryParse(s: values[index]?.ToJsonString(), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var parsed) || !double.IsFinite(d: parsed) || (parsed <= 0)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: '{name}' must be positive and finite.", span: span);
        }
        var fixedValue = FixedQ4816.FromDouble(value: parsed);

        if (fixedValue <= FixedQ4816.Zero) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: '{name}' must be representable as a positive fixed-point value.", span: span);
        }
        return fixedValue;
    }
    private static uint ReadSeed(DocumentValue?[] values, bool[] supplied, int index, string caller, Puck.Transpiler.Diagnostics.SourceSpan span) {
        if (!supplied[index]) {
            return 0u;
        }
        if (!uint.TryParse(s: values[index]?.ToJsonString(), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var seed)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: 'seed' must be an unsigned 32-bit integer.", span: span);
        }
        return seed;
    }
    private static ulong ReadWorldSeed(DocumentValue?[] values, bool[] supplied, int index, string caller, Puck.Transpiler.Diagnostics.SourceSpan span) {
        if (!supplied[index]) {
            return 0UL;
        }
        if (!ulong.TryParse(s: values[index]?.ToJsonString(), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var worldSeed)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"{caller}: 'worldSeed' must be an unsigned 64-bit integer.", span: span);
        }
        return worldSeed;
    }
}
