using Puck.Maths;
using System.Text;

namespace Puck.SignedDistance;

/// <summary>Operations of the presentation IR. The table supplies typing, work and HLSL for both future tiers.</summary>
public enum SdfShadeOp {
    Constant, Parameter, Input, Component, Vector2, Vector3, Vector4,
    Add, Subtract, Multiply, Divide, Min, Max, Negate, Abs, Floor, Ceil,
    Equal, Less, LessEqual, Select, Saturate, Mix, Smoothstep, Step,
    Pow, Exp2, Log2, Sin, Cos, Tan, Asin, Acos, Atan, Sqrt,
    Dot, Cross, Normalize, Length, Rotate, InverseRotate, Quantize, Hash,
    Lattice, LatticeGradient, Lines, Reflect, Refract, Tilt, ToLayer, ToWorld, DrawDirection, Shape, Xor, Atan2, Cells, CellsGradient, CellBorder, CellBorderGradient, Round,
    Unit, Field, Lane, FieldGradient,
}
/// <summary>The evaluators an op has an implementation in: the presentation stage (binary32 on the GPU, the shade
/// program's interpreter and straight-line arms) and the spatial tier (Q48.16 on the CPU, <see cref="SdfSpatialProgram"/>,
/// which places and scatters for the authority and the client alike). One formula tree reaches both; each compiler
/// refuses an op its evaluator lacks.</summary>
[Flags]
public enum SdfShadeEvaluators {
    /// <summary>No evaluator.</summary>
    None = 0,
    /// <summary>The GPU shade stage.</summary>
    Presentation = 1,
    /// <summary>The deterministic fixed-point spatial tier.</summary>
    Spatial = 2,
    /// <summary>Both evaluators.</summary>
    Both = Presentation | Spatial,
}
/// <summary>One op's complete description. Template placeholders are a, b, c and result, never author text.</summary>
public sealed record SdfShadeOpInfo(SdfShadeOp Op, string Name, int Arity, uint Work, string Template, bool Commutative = false, SdfShadeEvaluators Evaluators = SdfShadeEvaluators.Both);
/// <summary>One stamp field, with its phase availability, type and cadence dependencies.</summary>
public sealed record SdfShadeInput(string Name, SdfShadeType Type, SdfShadePhase? Phase = null, SdfShadeReads Reads = SdfShadeReads.None, bool AfterSurface = false);
/// <summary>The one shade vocabulary and semantics. Every intermediate is binary32 or uint32; only exact IEEE
/// arithmetic folds on the host. The template result is precise, and neither tier contracts or reassociates ops.</summary>
public static class SdfShadeOps {
    /// <summary>Per-instruction bound for decoding, named-register selection and immediate output writes.</summary>
    public const uint DispatchWork = 256;

    /// <summary>All op descriptions in opcode order.</summary>
    public static IReadOnlyList<SdfShadeOpInfo> Table { get; } = Array.AsReadOnly(array: new[] {
        D(SdfShadeOp.Constant, "constant", 0, 1, "sdfShadeConstant(slice, immediate)"),
        D(SdfShadeOp.Parameter, "parameter", 0, 1, "sdfShadeParameter(parameters, immediate)"),
        D(SdfShadeOp.Input, "input", 0, 1, "stamp.values[immediate]"),
        D(SdfShadeOp.Component, "component", 1, 1, "a[immediate]"),
        D(SdfShadeOp.Vector2, "float2", 2, 1, "float2(a.x, b.x)"),
        D(SdfShadeOp.Vector3, "float3", 3, 1, "float3(a.x, b.x, c.x)"),
        D(SdfShadeOp.Vector4, "float4", 4, 1, "float4(a.x, b.x, c.x, d.x)"),
        D(arity: 2, commutative: true, name: "+", op: SdfShadeOp.Add, template: "(a + b)", work: 1),
        D(SdfShadeOp.Subtract, "-", 2, 1, "(a - b)"),
        D(arity: 2, commutative: true, name: "*", op: SdfShadeOp.Multiply, template: "(a * b)", work: 1),
        D(SdfShadeOp.Divide, "/", 2, 4, "(a / b)"),
        D(arity: 2, commutative: true, name: "min", op: SdfShadeOp.Min, template: "min(a, b)", work: 1),
        D(arity: 2, commutative: true, name: "max", op: SdfShadeOp.Max, template: "max(a, b)", work: 1),
        D(SdfShadeOp.Negate, "negate", 1, 1, "(-a)"),
        D(SdfShadeOp.Abs, "abs", 1, 1, "abs(a)"),
        D(SdfShadeOp.Floor, "floor", 1, 1, "floor(a)"),
        D(SdfShadeOp.Ceil, "ceil", 1, 1, "ceil(a)"),
        D(SdfShadeOp.Equal, "==", 2, 1, "(a == b)", true),
        D(SdfShadeOp.Less, "<", 2, 1, "(a < b)"),
        D(SdfShadeOp.LessEqual, "<=", 2, 1, "(a <= b)"),
        D(SdfShadeOp.Select, "select", 3, 1, "(a.x != 0.0 ? b : c)"),
        D(SdfShadeOp.Saturate, "saturate", 1, 1, "saturate(a)"),
        D(SdfShadeOp.Mix, "mix", 3, 3, "(a + ((b - a) * c))"),
        D(SdfShadeOp.Smoothstep, "smoothstep", 3, 8, "smoothstep(a, b, c)"),
        D(SdfShadeOp.Step, "step", 2, 1, "step(a, b)"),
        D(SdfShadeOp.Pow, "pow", 2, 16, "pow(a, b)"),
        D(SdfShadeOp.Exp2, "exp2", 1, 8, "exp2(a)"),
        D(SdfShadeOp.Log2, "log2", 1, 8, "log2(a)"),
        D(SdfShadeOp.Sin, "sin", 1, 8, "sin(a)"),
        D(SdfShadeOp.Cos, "cos", 1, 8, "cos(a)"),
        D(SdfShadeOp.Tan, "tan", 1, 16, "tan(a)"),
        D(SdfShadeOp.Asin, "asin", 1, 16, "asin(a)"),
        D(SdfShadeOp.Acos, "acos", 1, 16, "acos(a)"),
        D(SdfShadeOp.Atan, "atan", 1, 16, "atan(a)"),
        D(SdfShadeOp.Sqrt, "sqrt", 1, 8, "sqrt(a)"),
        D(SdfShadeOp.Dot, "dot", 2, 7, "dot(a, b)"),
        D(SdfShadeOp.Cross, "cross", 2, 9, "cross(a, b)"),
        D(SdfShadeOp.Normalize, "normalize", 1, 16, "normalize(a)"),
        D(SdfShadeOp.Length, "length", 1, 15, "length(a)"),
        D(SdfShadeOp.Rotate, "rotate", 2, 30, "rotatePointByQuaternion(a, b)"),
        D(SdfShadeOp.InverseRotate, "inverseRotate", 2, 30, "rotatePointByInverseQuaternion(a, b)"),
        D(SdfShadeOp.Quantize, "quantize", 1, 2, "asuint(floor(a))"),
        D(SdfShadeOp.Hash, "hash", 1, 48, "sdfPcg3d(a)"),
        D(SdfShadeOp.Lattice, "lattice", 2, 512, "sdfLatticeNoise3(a, b)"),
        D(SdfShadeOp.LatticeGradient, "latticeGradient", 2, 640, "sdfLatticeNoiseGradient3(a, b)", evaluators: Gpu),
        D(SdfShadeOp.Lines, "lines", 3, 128, "sdfLineCoverage(a, b, c)", evaluators: Gpu),
        D(SdfShadeOp.Reflect, "reflect", 2, 12, "reflect(a, b)"),
        D(SdfShadeOp.Refract, "refract", 3, 32, "refract(a, b, c)", evaluators: Gpu),
        D(SdfShadeOp.Tilt, "tilt", 3, 128, "sdfShadeTilt(a, b, c)", evaluators: Gpu),
        D(SdfShadeOp.ToLayer, "toLayer", 1, 30, "sdfShadeToLayer(stamp, a)", evaluators: Gpu),
        D(SdfShadeOp.ToWorld, "toWorld", 1, 30, "sdfShadeToWorld(stamp, a)", evaluators: Gpu),
        D(SdfShadeOp.DrawDirection, "drawDirection", 1, 48, "sdfShadeDrawDirection(stamp, a)", evaluators: Gpu),
        D(SdfShadeOp.Shape, "shape", 1, 0, "sdfShadeShape(slice, immediate, a, asfloat(sdfShadeInput(stamp, SDF_SHADE_INPUT_SURFACE_FOOTPRINT)).x)", evaluators: Gpu),
        D(SdfShadeOp.Xor, "xor", 2, 1, "(a ^ b)", true),
        D(SdfShadeOp.Atan2, "atan2", 2, 16, "atan2(a, b)"),
        D(SdfShadeOp.Cells, "cells", 2, 900, "sdfShadeCells(a, b)", evaluators: Gpu),
        D(SdfShadeOp.CellsGradient, "cellsGradient", 2, 920, "sdfShadeCellsGradient(a, b, immediate)", evaluators: Gpu),
        D(SdfShadeOp.CellBorder, "cellBorder", 2, 2400, "sdfShadeCellBorder(a, b)", evaluators: Gpu),
        D(SdfShadeOp.CellBorderGradient, "cellBorderGradient", 2, 2440, "sdfShadeCellBorderGradient(a, b)", evaluators: Gpu),
        D(SdfShadeOp.Round, "round", 1, 1, "round(a)"),
        // An unsigned word as a number in [0, 1): the one conversion from bits to a value, a hash to a chance.
        D(SdfShadeOp.Unit, "unit", 1, 2, "(float(a) * 2.3283064365386963e-10)"),
        // A field-lattice row sampled at a point, the row named by the expression: the spatial tier reads the lattice, the
        // GPU stage the frame's copy of the row, found by its name's key (NameKey, the op's immediate).
        D(SdfShadeOp.Field, "field", 1, 64, "sdfShadeField(immediate, a)"),
        // A world render lane read by its name (`lane("name")`), its operand the name's key (NameKey) as a constant: the
        // lane the frame's sampled table says carries that name, or zero where none does.
        D(SdfShadeOp.Lane, "lane", 1, 12, "sdfShadeLane(stamp, a)", evaluators: Gpu),
        D(SdfShadeOp.FieldGradient, "fieldGradient", 1, 76, "sdfShadeFieldSample(immediate, a, true)", evaluators: Gpu),
    });
    /// <summary>The spatial tier's fixed inputs (<see cref="SdfSpatialProgram"/>): the candidate sample and the ground a
    /// placement projected it onto. Indices are generated from this table, never supplied as author addresses.</summary>
    public static IReadOnlyList<SdfShadeInput> SpatialInputs { get; } = Array.AsReadOnly(array: new[] {
        I("sample.position", SdfShadeType.Float3), I("sample.localPosition", SdfShadeType.Float3),
        I("sample.cellId", SdfShadeType.UInt3), I("sample.rank"), I("sample.seed", SdfShadeType.UInt),
        I("surface.position", SdfShadeType.Float3), I("surface.layerPosition", SdfShadeType.Float3),
        I("surface.normal", SdfShadeType.Float3), I("surface.up", SdfShadeType.Float3),
        I("surface.slope"), I("surface.altitude"), I("surface.curvature"), I("surface.depth"),
        I("surface.material"), I("surface.footprint"),
    });
    /// <summary>The fixed stamp. Indices are generated from this table, never supplied as author addresses.</summary>
    public static IReadOnlyList<SdfShadeInput> Inputs { get; } = Array.AsReadOnly(array: new[] {
        I("surface.position", SdfShadeType.Float3), I("surface.layerPosition", SdfShadeType.Float3),
        I("surface.objectPosition", SdfShadeType.Float3),
        I("surface.geometricNormal", SdfShadeType.Float3), I("surface.normal", SdfShadeType.Float3),
        I("surface.curvature"), I("surface.footprint", reads: SdfShadeReads.Footprint), I("surface.pixel", reads: SdfShadeReads.Footprint),
        I("surface.rayDirection", SdfShadeType.Float3), I("surface.contact", reads: SdfShadeReads.Contact),
        I("surface.thickness"), I("surface.sheltered", reads: SdfShadeReads.Sheltered),
        I("paint.coverage", reads: SdfShadeReads.PaintCoverage), I("clock", reads: SdfShadeReads.Clock),
        I("material.albedo", SdfShadeType.Float3), I("material.roughness"), I("material.metal"),
        I("material.specular"), I("material.coat"), I("material.sheen"), I("material.wrap"),
        I("material.fill", SdfShadeType.Float3), I("material.emissive"),
        new SdfShadeInput("surface.albedo", SdfShadeType.Float3, AfterSurface: true),
        new SdfShadeInput("surface.roughness", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.metal", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.specular", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.coat", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.sheen", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.wrap", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.fill", SdfShadeType.Float3, AfterSurface: true),
        new SdfShadeInput("surface.emissive", SdfShadeType.Float, AfterSurface: true),
        new SdfShadeInput("surface.reveal", SdfShadeType.Float, AfterSurface: true),
        I("lanes.slot0", reads: SdfShadeReads.Slot0), I("lanes.slot1", reads: SdfShadeReads.Slot1),
        I("lanes.slot2", reads: SdfShadeReads.Slot2), I("lanes.slot3", reads: SdfShadeReads.Slot3),
        I("lanes.world0", reads: SdfShadeReads.World0), I("lanes.world1", reads: SdfShadeReads.World1),
        I("lanes.world2", reads: SdfShadeReads.World2), I("lanes.world3", reads: SdfShadeReads.World3),
        I("light.direction", SdfShadeType.Float3, SdfShadePhase.Light), I("light.position", SdfShadeType.Float3, SdfShadePhase.Light),
        I("light.color", SdfShadeType.Float3, SdfShadePhase.Light), I("light.weight", phase: SdfShadePhase.Light),
        I("light.kind", SdfShadeType.UInt, SdfShadePhase.Light), I("light.reach", phase: SdfShadePhase.Light),
        I("light.visibility", phase: SdfShadePhase.Light), I("light.occlusion", phase: SdfShadePhase.Light),
        I("light.probeShare", phase: SdfShadePhase.Light, reads: SdfShadeReads.ProbeShare), I("light.cosine", phase: SdfShadePhase.Light),
        I("compose.radiance", SdfShadeType.Float3, SdfShadePhase.Compose), I("compose.rim", SdfShadeType.Float3, SdfShadePhase.Compose),
        I("compose.specular", SdfShadeType.Float3, SdfShadePhase.Compose), I("compose.attenuation", phase: SdfShadePhase.Compose),
        I("compose.indirect", SdfShadeType.Float3, SdfShadePhase.Compose), I("compose.reflection", SdfShadeType.Float3, SdfShadePhase.Compose),
        I("compose.environment", SdfShadeType.Float3, SdfShadePhase.Compose), I("compose.adaptation", phase: SdfShadePhase.Compose),
        I("compose.exposure", phase: SdfShadePhase.Compose), I("compose.line", phase: SdfShadePhase.Compose),
        I("edge.depth", reads: SdfShadeReads.Edges), I("edge.crease", reads: SdfShadeReads.Edges),
        I("edge.object", reads: SdfShadeReads.Edges), I("edge.material", reads: SdfShadeReads.Edges),
        I("edge.creaseCosine", reads: SdfShadeReads.Edges), I("edge.depthGap", reads: SdfShadeReads.Edges),
        I("ink.under", SdfShadeType.Float3, SdfShadePhase.Ink), I("ink.line", phase: SdfShadePhase.Ink),
        I("ink.exposure", phase: SdfShadePhase.Ink),
        // A generated particle (the particle pass, passes/sdf-particles.comp.hlsl): the light arriving at it toward the
        // eye per unit of scatter (the sky about it and each light by the emitter's phase), the share of the exposure each
        // texel of its streak holds it for (its width over its streak's length on the image; one for a point), its speed
        // and velocity, its place and its distance from the eye, the seconds since it landed (negative while it falls),
        // which piece it is (zero its own streak, n the nth its landing threw), a hash of it in [0, 1), and its emitter's
        // scatter and emission.
        I("particle.incident", SdfShadeType.Float3, SdfShadePhase.Particle), I("particle.share", phase: SdfShadePhase.Particle),
        I("particle.speed", phase: SdfShadePhase.Particle), I("particle.velocity", SdfShadeType.Float3, SdfShadePhase.Particle),
        I("particle.position", SdfShadeType.Float3, SdfShadePhase.Particle), I("particle.distance", phase: SdfShadePhase.Particle),
        I("particle.landed", phase: SdfShadePhase.Particle), I("particle.piece", phase: SdfShadePhase.Particle),
        I("particle.random", phase: SdfShadePhase.Particle), I("particle.scatter", SdfShadeType.Float3, SdfShadePhase.Particle),
        I("particle.emission", SdfShadeType.Float3, SdfShadePhase.Particle),
    });
    /// <summary>The inputs every phase reads alike, the particle phase included: the shading clock and the world's render
    /// lanes. Every other phase-free input describes a surface or the draw that shows it (a slot lane among them), which a
    /// particle has none of.</summary>
    public static bool ReadsAnywhere(string name) => (name == "clock") || name.StartsWith(value: "lanes.world", comparisonType: StringComparison.Ordinal);
    /// <summary>The stamp's edge distances, in the order the view's edge search packs them: the display pixels from the
    /// pixel to the nearest edge of each class on its own surface, <see cref="EdgeFar"/> where none lies within the
    /// search's reach.</summary>
    public static IReadOnlyList<string> EdgeInputs { get; } = Array.AsReadOnly(array: new[] { "edge.depth", "edge.crease", "edge.object", "edge.material" });
    /// <summary>The distance an <c>edge.*</c> member reads where no edge of its class lies within the search's reach, in
    /// display pixels: finite, so a width profile over it is ordinary arithmetic, and wider than any line the reach
    /// draws.</summary>
    public const float EdgeFar = 1024f;
    /// <summary>The edge search's reach in render pixels: how far from a pixel the view looks for an edge. A line drawn
    /// from an <c>edge.*</c> distance is at most this wide on each side of its edge.</summary>
    public const int EdgeReach = 4;

    /// <summary>The most lattice rows a world's shade programs read with <c>field</c>, all of which a frame carries.</summary>
    public const int MaxFields = 16;
    /// <summary>Returns the key a GPU read by name finds what it names by in the frame's sampled table: a <c>field</c>
    /// read's row (<c>row</c>, or <c>region/row</c>) or a <c>lane</c> read's world render lane. A hash of the name, never
    /// zero, so the program's text and the frame's table agree without either naming a slot.</summary>
    /// <param name="name">The read's name, as <see cref="SdfShadeExpression.Name"/> holds it.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/>, empty or white space.</exception>
    public static uint NameKey(string name) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: name);
        var hash = ProbeHash.Create();

        hash.Add(value: name);
        var folded = unchecked((uint)(hash.Value ^ (hash.Value >> 32)));

        return ((folded == 0u) ? 1u : folded);
    }
    /// <summary>Returns the rows a shade program's <c>field</c> reads name, each once, in the order they first appear.</summary>
    /// <param name="definition">The program.</param>
    /// <returns>The names, as <see cref="SdfShadeExpression.Name"/> holds them; empty for a program that reads none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<string> FieldsOf(SdfShadeDefinition definition) =>
        NamesOf(definition: definition, matches: static op => op is "field" or "fieldGradient");
    /// <summary>Returns the world render lanes a shade program's <c>lane</c> reads name, each once, in the order they first
    /// appear.</summary>
    /// <param name="definition">The program.</param>
    /// <returns>The names; empty for a program that reads none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<string> LanesOf(SdfShadeDefinition definition) =>
        NamesOf(definition: definition, matches: static op => op == "lane");
    // The names a program's reads of one op carry, each once, in the order they first appear.
    private static List<string> NamesOf(SdfShadeDefinition definition, Func<string, bool> matches) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        var names = new List<string>();
        var pending = new Stack<SdfShadeExpression>();

        foreach (var output in definition.Outputs) { pending.Push(item: output.Value); }
        foreach (var value in (definition.Values ?? [])) { pending.Push(item: value.Value); }
        while (pending.TryPop(result: out var expression)) {
            if (matches(expression.Op) && (expression.Name is { Length: > 0 } name) && !names.Contains(item: name)) { names.Add(item: name); }
            foreach (var argument in (expression.Arguments ?? [])) { pending.Push(item: argument); }
        }
        return names;
    }
    /// <summary>Gets an operation by its opcode; rejects undefined opcodes.</summary>
    public static SdfShadeOpInfo Get(SdfShadeOp op) => Table.Single(predicate: x => (x.Op == op));
    /// <summary>Returns the exact width of a supported type.</summary>
    public static int Width(SdfShadeType type) => type switch {
        SdfShadeType.Float or SdfShadeType.UInt => 1,
        SdfShadeType.Float2 => 2,
        SdfShadeType.Float3 or SdfShadeType.UInt3 => 3,
        SdfShadeType.Float4 => 4,
        _ => throw new SdfShadeException(code: "PUCK127", message: "Unknown shade value type."),
    };
    /// <summary>Returns whether a type holds unsigned bits rather than floating-point values.</summary>
    public static bool IsUInt(SdfShadeType type) => (type is SdfShadeType.UInt or SdfShadeType.UInt3);

    /// <summary>Derives identity from the live table and the embedded helper sources, including their include closure.</summary>
    public static string Fingerprint { get; } = DescribeFingerprint();

    private static string DescribeFingerprint() {
        var text = new StringBuilder(value: "shade:binary32-rne-precise:uint32:quantize-floor-bitcast:sanitize-stage:v1\n");

        foreach (var op in Table) { text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{((uint)op.Op)}|{op.Name}|{op.Arity}|{op.Work}|{op.Template}|{op.Commutative}|{((int)op.Evaluators)}\n"); }
        foreach (var input in Inputs) { text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{input.Name}|{((int)input.Type)}|{input.Phase}|{((uint)input.Reads)}|{input.AfterSurface}\n"); }
        var assembly = typeof(SdfShadeOps).Assembly;

        foreach (var name in assembly.GetManifestResourceNames().Where(predicate: n => n.StartsWith(comparisonType: StringComparison.Ordinal, value: "ShadeHelper.")).Order(comparer: StringComparer.Ordinal)) {
            using var stream = assembly.GetManifestResourceStream(name: name)!;
            using var reader = new StreamReader(stream: stream);

            text.Append(value: name).Append(value: '\n').Append(value: reader.ReadToEnd()).Append(value: '\n');
        }
        // The field helpers include the generated shared formulas, which this assembly lowers from its own definitions.
        text.Append(value: SdfFieldShapes.GenerateFormulasHlsl()).Append(value: SdfFieldBlends.GenerateFormulasHlsl());
        return IdentityKeyBuilder.HexOfText(text: text);
    }
    private const SdfShadeEvaluators Gpu = SdfShadeEvaluators.Presentation;

    private static SdfShadeOpInfo D(SdfShadeOp op, string name, int arity, uint work, string template, bool commutative = false, SdfShadeEvaluators evaluators = SdfShadeEvaluators.Both) =>
        new(Arity: arity, Commutative: commutative, Evaluators: evaluators, Name: name, Op: op, Template: template, Work: checked((work + DispatchWork)));
    private static SdfShadeInput I(string name, SdfShadeType type = SdfShadeType.Float, SdfShadePhase? phase = null, SdfShadeReads reads = SdfShadeReads.None) => new(name, type, phase, reads);
}
