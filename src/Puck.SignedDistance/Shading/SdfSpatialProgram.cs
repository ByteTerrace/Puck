using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Abstractions.Documents;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>Reads field-lattice rows for a <see cref="SdfSpatialProgram"/>, each row addressed by its index in the
/// program's <see cref="SdfSpatialProgram.Fields"/>, which a host binds to its lattices once per program.</summary>
public interface ISpatialFieldReader {
    /// <summary>Samples one of the program's field rows in Q48.16.</summary>
    /// <param name="field">The index of the row in <see cref="SdfSpatialProgram.Fields"/>.</param>
    /// <param name="position">The world position sampled.</param>
    /// <param name="value">The interpolated value, zero when the row or the position is outside every lattice.</param>
    /// <returns><see langword="true"/> when a lattice declaring the row holds the position.</returns>
    bool TrySample(int field, in FixedVector3 position, out FixedQ4816 value);
    /// <summary>Bounds one of the program's field rows over a world box.</summary>
    /// <param name="field">The index of the row in <see cref="SdfSpatialProgram.Fields"/>.</param>
    /// <param name="region">The world box.</param>
    /// <returns>An interval holding every value <see cref="TrySample"/> answers inside <paramref name="region"/>, zero
    /// included where part of the box lies outside the lattice.</returns>
    FixedInterval Bounds(int field, in FixedAabb region);
}
/// <summary>The outputs a spatial program assigns, each a <see cref="SdfShadeExpression"/> of the one shade IR.</summary>
public enum SdfSpatialOutputKind {
    /// <summary>The chance in <c>[0, 1]</c> a candidate is kept: it is kept while its rank is below it.</summary>
    Density,
    /// <summary>A uniform scale factor applied over the variant's own.</summary>
    Scale,
    /// <summary>A yaw in degrees replacing the placement's random yaw.</summary>
    Yaw,
    /// <summary>A tilt in degrees replacing the placement's random tilt.</summary>
    Tilt,
    /// <summary>A variant index, floored and clamped to the declared variants.</summary>
    Variant,
    /// <summary>A palette offset added to the variant's own, rounded to the nearest whole number.</summary>
    MaterialOffset,
    /// <summary>A world offset in metres added to the projected position.</summary>
    Offset,
}
/// <summary>One named output of a <see cref="SdfSpatialDefinition"/>.</summary>
/// <param name="Name">The output's name: <c>density</c>, <c>scale</c>, <c>yaw</c>, <c>tilt</c>, <c>variant</c>,
/// <c>materialOffset</c> or <c>offset</c>.</param>
/// <param name="Value">The expression computing it, in the shade IR over the spatial inputs.</param>
public sealed record SdfSpatialOutput(
    [property: DocumentText("a spatial program output (density, scale, yaw, tilt, variant, materialOffset, offset)")] string Name,
    SdfShadeExpression Value
);
/// <summary>A placement program as a document carries it: shade-IR expressions over <see cref="SdfShadeOps.SpatialInputs"/>,
/// which <see cref="SdfSpatialProgram"/> compiles for the fixed-point spatial evaluator.</summary>
/// <param name="Name">The program's label, excluded from what it computes.</param>
/// <param name="Outputs">The assigned outputs; an omitted output keeps the placement's own rule.</param>
public sealed record SdfSpatialDefinition(
    [property: DocumentText("a spatial program's label")] string Name,
    IReadOnlyList<SdfSpatialOutput> Outputs
);
/// <summary>One candidate a <see cref="SdfSpatialProgram"/> evaluates: the sample and the ground it projected onto.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfSpatialContext(
    FixedVector3 Position,
    FixedVector3 LocalPosition,
    ulong CellId,
    FixedQ4816 Rank,
    uint Seed,
    bool HasSurface,
    FixedVector3 Normal,
    FixedVector3 Up,
    FixedQ4816 Slope,
    FixedQ4816 Altitude,
    FixedQ4816 Curvature,
    FixedQ4816 Depth,
    int Material,
    FixedQ4816 Footprint
);
/// <summary>A region of candidates a <see cref="SdfSpatialProgram"/> bounds: each input as an interval holding every
/// value a candidate in the region can read.</summary>
/// <param name="Box">The world box every candidate position lies in.</param>
/// <param name="LocalBox">The placement-frame box every candidate's local position lies in.</param>
/// <param name="Rank">The ranks the region's candidates take.</param>
/// <param name="Seed">The placement's seed.</param>
/// <param name="Slope">The slopes, in degrees, the region's ground takes.</param>
/// <param name="Altitude">The altitudes, in metres, the region's candidates take.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfSpatialRegion(
    FixedAabb Box,
    FixedAabb LocalBox,
    FixedInterval Rank,
    uint Seed,
    FixedInterval Slope,
    FixedInterval Altitude
);
/// <summary>The outputs a <see cref="SdfSpatialProgram"/> computed for one candidate.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfSpatialResult(
    FixedQ4816 Density,
    bool HasScale,
    FixedQ4816 Scale,
    bool HasYaw,
    FixedQ4816 Yaw,
    bool HasTilt,
    FixedQ4816 Tilt,
    bool HasVariant,
    FixedQ4816 Variant,
    bool HasMaterialOffset,
    int MaterialOffset,
    bool HasOffset,
    FixedVector3 Offset
);
/// <summary>A compiled placement program: the spatial evaluator over <see cref="SdfShadeOp"/>, in Q48.16 with seeded
/// integer hashes, so the authority and every client compute the same candidates bit for bit. It also bounds a program
/// over a region (<see cref="DensityBounds"/>), the interval lowering of the same tape, so a region the density cannot
/// reach is skipped whole. Only <see cref="Of"/> constructs one; evaluation allocates nothing.</summary>
public sealed class SdfSpatialProgram {
    /// <summary>The largest instruction count admitted.</summary>
    public const int MaxSteps = 2048;

    // Words: the first operand holds integer words (UInt or UInt3), which the add, equality and conversions read as such.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Step(SdfShadeOp Op, byte Width, int A, int B, int C, int D, byte AWidth, byte BWidth, byte CWidth, uint Immediate, bool Words);
    // The order of SdfShadeOps.SpatialInputs, which the static constructor checks.
    private enum SpatialInput {
        SamplePosition, SampleLocalPosition, SampleCellId, SampleRank, SampleSeed, SurfacePosition, SurfaceLayerPosition,
        SurfaceNormal, SurfaceUp, SurfaceSlope, SurfaceAltitude, SurfaceCurvature, SurfaceDepth, SurfaceMaterial, SurfaceFootprint,
    }

    static SdfSpatialProgram() {
        var names = Enum.GetNames<SpatialInput>();

        if ((names.Length != SdfShadeOps.SpatialInputs.Count) || names.Where(predicate: (name, i) =>
            !string.Equals(a: name, b: SdfShadeOps.SpatialInputs[i].Name.Replace(oldValue: ".", newValue: string.Empty), comparisonType: StringComparison.OrdinalIgnoreCase)).Any()) {
            throw new InvalidOperationException(message: "The spatial evaluator's inputs disagree with SdfShadeOps.SpatialInputs.");
        }
    }
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Key(SdfShadeOp Op, SdfShadeType Type, uint Immediate, int A, int B, int C, int D, ulong Bits0, ulong Bits1);

    private static readonly Puck.Abstractions.CodeDerivedTable<SdfSpatialDefinition, SdfSpatialProgram> Compiled = new();
    private static readonly FixedInterval UnitInterval = new(lower: FixedQ4816.Zero, upper: FixedQ4816.One);
    private static readonly FixedInterval SignedUnit = new(lower: -FixedQ4816.One, upper: FixedQ4816.One);
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    [ThreadStatic] private static long[]? Registers;
    [ThreadStatic] private static FixedInterval[]? IntervalRegisters;

    private readonly Step[] m_steps;
    private readonly long[] m_constants;
    private readonly (SdfSpatialOutputKind Kind, int Register)[] m_outputs;
    private readonly int m_density;

    private SdfSpatialProgram(string name, Step[] steps, long[] constants, (SdfSpatialOutputKind, int)[] outputs, string[] fields, bool readsSurface, bool readsCurvature, bool readsMaterial) {
        Name = name;
        m_steps = steps;
        m_constants = constants;
        m_outputs = outputs;
        m_density = Array.FindIndex(array: outputs, match: static o => (o.Item1 == SdfSpatialOutputKind.Density));
        m_density = ((m_density < 0) ? -1 : outputs[m_density].Item2);
        Fields = Array.AsReadOnly(array: fields);
        ReadsSurface = readsSurface;
        ReadsCurvature = readsCurvature;
        ReadsMaterial = readsMaterial;
    }

    /// <summary>Gets the program's label.</summary>
    public string Name { get; }
    /// <summary>Gets the field rows the program reads, each a row name or <c>region/row</c>, in the order
    /// <see cref="ISpatialFieldReader"/> addresses them.</summary>
    public ReadOnlyCollection<string> Fields { get; }
    /// <summary>Gets whether the program reads a <c>surface.*</c> input, which needs the projected ground.</summary>
    public bool ReadsSurface { get; }
    /// <summary>Gets whether the program reads <c>surface.curvature</c>.</summary>
    public bool ReadsCurvature { get; }
    /// <summary>Gets whether the program reads <c>surface.material</c>.</summary>
    public bool ReadsMaterial { get; }
    /// <summary>Gets whether the program assigns <see cref="SdfSpatialOutputKind.Density"/>.</summary>
    public bool HasDensity => (m_density >= 0);
    /// <summary>Gets the instruction count.</summary>
    public int StepCount => m_steps.Length;

    /// <summary>Returns the compiled program of a definition, compiled once per definition instance.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The compiled program.</returns>
    /// <exception cref="SdfShadeException"><paramref name="definition"/> names an unknown output, input or operation,
    /// mistypes an operand, reads an operation the spatial evaluator lacks, or exceeds <see cref="MaxSteps"/>.</exception>
    public static SdfSpatialProgram Of(SdfSpatialDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        return Compiled.GetValue(key: definition, derive: static d => Compile(definition: d));
    }
    /// <summary>Splits one of <see cref="Fields"/> into its region, when it names one, and its row.</summary>
    /// <param name="field">The field as <see cref="Fields"/> holds it: <c>row</c> or <c>region/row</c>.</param>
    /// <returns>The region, <see langword="null"/> when any lattice declaring the row answers, and the row.</returns>
    public static (string? Region, string Row) SplitField(string field) {
        ArgumentNullException.ThrowIfNull(argument: field);
        var slash = field.IndexOf(value: '/');

        return ((slash < 0) ? (null, field) : (field[..slash], field[(slash + 1)..]));
    }
    /// <summary>Returns the type an output takes.</summary>
    /// <param name="name">The output's name.</param>
    /// <param name="kind">The output's kind.</param>
    /// <param name="type">The output's value type.</param>
    /// <returns><see langword="true"/> when <paramref name="name"/> is a spatial output.</returns>
    public static bool TryOutput(string? name, out SdfSpatialOutputKind kind, out SdfShadeType type) {
        (kind, type) = name switch {
            "density" => (SdfSpatialOutputKind.Density, SdfShadeType.Float),
            "scale" => (SdfSpatialOutputKind.Scale, SdfShadeType.Float),
            "yaw" => (SdfSpatialOutputKind.Yaw, SdfShadeType.Float),
            "tilt" => (SdfSpatialOutputKind.Tilt, SdfShadeType.Float),
            "variant" => (SdfSpatialOutputKind.Variant, SdfShadeType.Float),
            "materialOffset" => (SdfSpatialOutputKind.MaterialOffset, SdfShadeType.Float),
            "offset" => (SdfSpatialOutputKind.Offset, SdfShadeType.Float3),
            _ => ((SdfSpatialOutputKind)(-1), (SdfShadeType)0),
        };
        return (type != 0);
    }

    private static SdfSpatialProgram Compile(SdfSpatialDefinition definition) {
        if ((definition.Outputs is not { Count: > 0 } outputs) || (definition.Name is null)) {
            throw new SdfShadeException(code: "PUCK127", message: "A spatial program needs a name and at least one output, such as 'density'.");
        }
        var steps = new List<Step>();
        var constants = new List<long>();
        var fields = new List<string>();
        var numbered = new Dictionary<Key, (int Register, SdfShadeType Type)>();
        var lowered = new Dictionary<SdfShadeExpression, (int Register, SdfShadeType Type)>(comparer: ReferenceEqualityComparer.Instance);
        var readsSurface = false;
        var readsCurvature = false;
        var readsMaterial = false;
        var assigned = new List<(SdfSpatialOutputKind, int)>();

        foreach (var output in outputs) {
            if ((output is null) || !TryOutput(name: output.Name, kind: out var kind, type: out var type)) {
                throw new SdfShadeException(code: "PUCK126", message: $"Unknown spatial program output '{output?.Name}'. Expected density, scale, yaw, tilt, variant, materialOffset or offset.");
            }
            if (assigned.Any(predicate: a => (a.Item1 == kind))) { throw new SdfShadeException(code: "PUCK127", message: $"The spatial output '{output.Name}' is assigned twice."); }
            var (register, actual) = Lower(expression: output.Value, depth: 0);

            if (actual != type) { throw new SdfShadeException(code: "PUCK127", message: $"The spatial output '{output.Name}' needs {type}, got {actual}."); }
            assigned.Add(item: (kind, register));
        }
        return new SdfSpatialProgram(name: definition.Name, steps: steps.ToArray(), constants: constants.ToArray(), outputs: assigned.ToArray(),
            fields: fields.ToArray(), readsSurface: readsSurface, readsCurvature: readsCurvature, readsMaterial: readsMaterial);

        (int Register, SdfShadeType Type) Lower(SdfShadeExpression expression, int depth) {
            if ((expression is null) || (expression.Op is null)) { throw new SdfShadeException(code: "PUCK127", message: "A spatial expression requires an operation."); }
            if (depth > 256) { throw new SdfShadeException(code: "PUCK129", message: "A spatial expression nests too deeply."); }
            if (lowered.TryGetValue(key: expression, value: out var known)) { return known; }
            var info = (SdfShadeOps.Table.FirstOrDefault(predicate: o => (o.Name == expression.Op))
                ?? throw new SdfShadeException(code: "PUCK126", message: $"Unknown spatial operation '{expression.Op}'."));

            if (!info.Evaluators.HasFlag(flag: SdfShadeEvaluators.Spatial)) {
                throw new SdfShadeException(code: "PUCK126", message: $"'{info.Name}' is a presentation operation; a placement program cannot read it.");
            }
            var arguments = (expression.Arguments ?? []);

            if (arguments.Count != info.Arity) { throw new SdfShadeException(code: "PUCK127", message: $"'{info.Name}' takes {info.Arity} operands."); }
            Span<(int Register, SdfShadeType Type)> args = stackalloc (int, SdfShadeType)[4];

            for (var i = 0; (i < arguments.Count); i++) { args[i] = Lower(expression: arguments[i], depth: (depth + 1)); }
            var immediate = 0u;
            ulong bits0 = 0, bits1 = 0;
            SdfShadeType type;

            switch (info.Op) {
                case SdfShadeOp.Constant: {
                        var words = (expression.Bits ?? throw new SdfShadeException(code: "PUCK127", message: "A spatial constant requires its bits."));

                        type = expression.Type;
                        if (words.Count != SdfShadeOps.Width(type: type)) { throw new SdfShadeException(code: "PUCK127", message: "A spatial constant has the wrong width for its type."); }
                        for (var i = 0; (i < words.Count); i++) {
                            if (!SdfShadeOps.IsUInt(type: type) && !float.IsFinite(f: BitConverter.UInt32BitsToSingle(value: words[i]))) {
                                throw new SdfShadeException(code: "PUCK127", message: "A spatial constant must be finite.");
                            }
                            if (i < 2) { bits0 |= ((ulong)words[i]) << (32 * i); } else { bits1 |= ((ulong)words[i]) << (32 * (i - 2)); }
                        }
                        immediate = (uint)(constants.Count / 4);
                        for (var lane = 0; (lane < 4); lane++) {
                            var word = ((lane < words.Count) ? words[lane] : 0u);

                            constants.Add(item: (SdfShadeOps.IsUInt(type: type) ? word : FixedQ4816.FromDouble(value: BitConverter.UInt32BitsToSingle(value: word)).Value));
                        }
                        break;
                    }
                case SdfShadeOp.Input: {
                        var index = IndexOf(inputs: SdfShadeOps.SpatialInputs, name: expression.Name);

                        if (index < 0) { throw new SdfShadeException(code: "PUCK126", message: $"Unknown spatial input '{expression.Name}'."); }
                        var name = SdfShadeOps.SpatialInputs[index].Name;

                        readsSurface |= (name.StartsWith(value: "surface.", comparisonType: StringComparison.Ordinal) && (name != "surface.footprint"));
                        readsCurvature |= (name == "surface.curvature");
                        readsMaterial |= (name == "surface.material");
                        type = SdfShadeOps.SpatialInputs[index].Type;
                        immediate = (uint)index;
                        break;
                    }
                case SdfShadeOp.Component:
                    if (!uint.TryParse(s: expression.Name, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out immediate) || (immediate >= SdfShadeOps.Width(type: args[0].Type))) {
                        throw new SdfShadeException(code: "PUCK127", message: "A component is outside its typed vector.");
                    }
                    type = (SdfShadeOps.IsUInt(type: args[0].Type) ? SdfShadeType.UInt : SdfShadeType.Float);
                    break;
                case SdfShadeOp.Field:
                    if (string.IsNullOrWhiteSpace(value: expression.Name)) { throw new SdfShadeException(code: "PUCK127", message: "A field read names its row."); }
                    var field = fields.IndexOf(item: expression.Name);

                    if (field < 0) { field = fields.Count; fields.Add(item: expression.Name); }
                    immediate = (uint)field;
                    type = SdfShadeProgram.TypeOf(op: info.Op, args: [args[0].Type]);
                    break;
                case SdfShadeOp.Parameter:
                    throw new SdfShadeException(code: "PUCK127", message: "A spatial program carries no runtime parameters; its document values are constants.");
                default: {
                        var types = new SdfShadeType[info.Arity];

                        for (var i = 0; (i < types.Length); i++) { types[i] = args[i].Type; }
                        type = SdfShadeProgram.TypeOf(op: info.Op, args: types);
                        break;
                    }
            }
            var key = new Key(info.Op, type, ((info.Op == SdfShadeOp.Constant) ? 0u : immediate),
                (info.Arity > 0) ? args[0].Register : -1, (info.Arity > 1) ? args[1].Register : -1,
                (info.Arity > 2) ? args[2].Register : -1, (info.Arity > 3) ? args[3].Register : -1, bits0, bits1);

            if (numbered.TryGetValue(key: key, value: out var shared)) {
                if (info.Op == SdfShadeOp.Constant) { constants.RemoveRange(index: (constants.Count - 4), count: 4); }
                lowered[expression] = shared;
                return shared;
            }
            if (steps.Count >= MaxSteps) { throw new SdfShadeException(code: "PUCK129", message: $"A spatial program exceeds {MaxSteps} steps."); }
            steps.Add(item: new Step(info.Op, (byte)SdfShadeOps.Width(type: type),
                (info.Arity > 0) ? args[0].Register : 0, (info.Arity > 1) ? args[1].Register : 0,
                (info.Arity > 2) ? args[2].Register : 0, (info.Arity > 3) ? args[3].Register : 0,
                (byte)((info.Arity > 0) ? SdfShadeOps.Width(type: args[0].Type) : 0), (byte)((info.Arity > 1) ? SdfShadeOps.Width(type: args[1].Type) : 0),
                (byte)((info.Arity > 2) ? SdfShadeOps.Width(type: args[2].Type) : 0), immediate,
                ((info.Arity > 0) && SdfShadeOps.IsUInt(type: args[0].Type))));
            var result = ((steps.Count - 1), type);

            numbered.Add(key: key, value: result);
            lowered[expression] = result;
            return result;
        }
    }
    private static int IndexOf(IReadOnlyList<SdfShadeInput> inputs, string? name) {
        for (var i = 0; (i < inputs.Count); i++) {
            if (inputs[i].Name == name) { return i; }
        }
        return -1;
    }

    /// <summary>Evaluates the program for one candidate, deterministically and without allocating.</summary>
    /// <param name="context">The candidate.</param>
    /// <param name="fields">The bound field reader, or <see langword="null"/> to read every field as zero.</param>
    /// <returns>The outputs; the density is clamped to <c>[0, 1]</c> and is one when the program assigns none.</returns>
    public SdfSpatialResult Evaluate(in SdfSpatialContext context, ISpatialFieldReader? fields = null) {
        var regs = Run(context: in context, fields: fields);
        var density = FixedQ4816.One;
        var hasScale = false; var scale = FixedQ4816.One;
        var hasYaw = false; var yaw = FixedQ4816.Zero;
        var hasTilt = false; var tilt = FixedQ4816.Zero;
        var hasVariant = false; var variant = FixedQ4816.Zero;
        var hasMaterial = false; var material = 0;
        var hasOffset = false; var offset = FixedVector3.Zero;

        foreach (var (kind, register) in m_outputs) {
            var x = Lane(regs: regs, register: register, lane: 0);

            switch (kind) {
                case SdfSpatialOutputKind.Density: density = FixedQ4816.Clamp(value: x, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One); break;
                case SdfSpatialOutputKind.Scale: hasScale = true; scale = x; break;
                case SdfSpatialOutputKind.Yaw: hasYaw = true; yaw = x; break;
                case SdfSpatialOutputKind.Tilt: hasTilt = true; tilt = x; break;
                case SdfSpatialOutputKind.Variant: hasVariant = true; variant = x; break;
                case SdfSpatialOutputKind.MaterialOffset: hasMaterial = true; material = (int)((x + Half).Value >> FixedQ4816.FractionBitCount); break;
                case SdfSpatialOutputKind.Offset: hasOffset = true; offset = Vector(regs: regs, register: register); break;
            }
        }
        return new SdfSpatialResult(Density: density, HasMaterialOffset: hasMaterial, HasOffset: hasOffset, HasScale: hasScale, HasTilt: hasTilt,
            HasVariant: hasVariant, HasYaw: hasYaw, MaterialOffset: material, Offset: offset, Scale: scale, Tilt: tilt, Variant: variant, Yaw: yaw);
    }
    /// <summary>Evaluates only the density, the one output a candidate is kept or refused by.</summary>
    /// <param name="context">The candidate.</param>
    /// <param name="fields">The bound field reader, or <see langword="null"/>.</param>
    /// <returns>The density in <c>[0, 1]</c>, one when the program assigns none.</returns>
    public FixedQ4816 Density(in SdfSpatialContext context, ISpatialFieldReader? fields = null) => ((m_density < 0)
        ? FixedQ4816.One
        : FixedQ4816.Clamp(value: Lane(regs: Run(context: in context, fields: fields, last: m_density), register: m_density, lane: 0), minimum: FixedQ4816.Zero, maximum: FixedQ4816.One));
    /// <summary>Bounds the density over a region of candidates: the interval lowering of the same tape.</summary>
    /// <param name="region">The region's input intervals.</param>
    /// <param name="fields">The bound field reader, or <see langword="null"/> to bound every field at zero.</param>
    /// <returns>An interval inside <c>[0, 1]</c> holding the density of every candidate in the region.</returns>
    public FixedInterval DensityBounds(in SdfSpatialRegion region, ISpatialFieldReader? fields = null) {
        Span<FixedInterval> density = stackalloc FixedInterval[3];

        if (!OutputBounds(fields: fields, kind: SdfSpatialOutputKind.Density, lanes: density, region: in region)) { return FixedInterval.FromPoint(value: FixedQ4816.One); }
        return (density[0].IsUnbounded ? UnitInterval : FixedInterval.Clamp(value: density[0], minimum: FixedQ4816.Zero, maximum: FixedQ4816.One));
    }
    /// <summary>Bounds one output over a region of candidates, lane by lane: the interval lowering of the same tape.</summary>
    /// <param name="kind">The output.</param>
    /// <param name="region">The region's input intervals.</param>
    /// <param name="lanes">The destination, one interval per lane the output has (three for an offset, one otherwise).</param>
    /// <param name="fields">The bound field reader, or <see langword="null"/> to bound every field at zero.</param>
    /// <returns><see langword="true"/> when the program assigns <paramref name="kind"/>; the lanes are then written, an
    /// unbounded one as <see cref="FixedInterval.Entire"/>.</returns>
    public bool OutputBounds(SdfSpatialOutputKind kind, in SdfSpatialRegion region, Span<FixedInterval> lanes, ISpatialFieldReader? fields = null) {
        var register = -1;

        foreach (var (assigned, at) in m_outputs) {
            if (assigned == kind) { register = at; }
        }
        if (register < 0) { return false; }
        var regs = (IntervalRegisters is { } held && (held.Length >= ((register + 1) * 4)) ? held : (IntervalRegisters = new FixedInterval[Math.Max(val1: ((register + 1) * 4), val2: 64)]));

        for (var i = 0; (i <= register); i++) { BoundStep(fields: fields, index: i, region: in region, regs: regs); }
        for (var lane = 0; (lane < Math.Min(val1: lanes.Length, val2: 4)); lane++) { lanes[lane] = regs[(register * 4) + lane]; }
        return true;
    }

    /// <summary>Gets a field reader that knows nothing of any field's values: it samples nothing and bounds every row by
    /// the entire line, so an interval walk over it answers what holds whatever the fields hold.</summary>
    public static ISpatialFieldReader UnknownFields { get; } = new Unknown();

    /// <summary>Bounds where each field row is sampled over a region of candidates: the interval lowering of every
    /// position the tape hands a field step, whatever the fields hold, so a candidate of the region samples each row only
    /// inside its box.</summary>
    /// <param name="region">The region's input intervals.</param>
    /// <param name="boxes">The destination, one box per row of <see cref="Fields"/>: the world box the row is sampled in,
    /// empty for a row the tape never samples.</param>
    /// <param name="whole">The destination, one flag per row of <see cref="Fields"/>: set where a sampled position is
    /// unbounded, so the row may be read anywhere and its box is not to be used.</param>
    /// <exception cref="ArgumentException"><paramref name="boxes"/> or <paramref name="whole"/> is shorter than
    /// <see cref="Fields"/>.</exception>
    public void FieldFootprints(in SdfSpatialRegion region, Span<FixedAabb> boxes, Span<bool> whole) {
        if ((boxes.Length < Fields.Count) || (whole.Length < Fields.Count)) {
            throw new ArgumentException(message: $"the destinations must hold one entry per field ({Fields.Count}).", paramName: nameof(boxes));
        }
        boxes[..Fields.Count].Fill(value: FixedAabb.Empty);
        whole[..Fields.Count].Clear();
        var regs = (IntervalRegisters is { } held && (held.Length >= (m_steps.Length * 4)) ? held : (IntervalRegisters = new FixedInterval[Math.Max(val1: (m_steps.Length * 4), val2: 64)]));

        for (var index = 0; (index < m_steps.Length); index++) {
            ref readonly var step = ref m_steps[index];

            if (step.Op == SdfShadeOp.Field) {
                var field = (int)step.Immediate;

                if (TrySampledBox(box: out var box, position: step.A, regs: regs)) {
                    boxes[field] = boxes[field].Enclose(other: in box);
                } else {
                    whole[field] = true;
                }
            }
            BoundStep(fields: UnknownFields, index: index, region: in region, regs: regs);
        }
    }

    private sealed class Unknown : ISpatialFieldReader {
        public bool TrySample(int field, in FixedVector3 position, out FixedQ4816 value) {
            value = FixedQ4816.Zero;
            return false;
        }
        public FixedInterval Bounds(int field, in FixedAabb region) => FixedInterval.Entire;
    }

    private long[] Run(in SdfSpatialContext context, ISpatialFieldReader? fields, int last = int.MaxValue) {
        // Through `last` inclusive; the default runs the whole tape (last + 1 would overflow there).
        var count = ((last < m_steps.Length) ? (last + 1) : m_steps.Length);
        var regs = ((Registers is { } held) && (held.Length >= (m_steps.Length * 4)) ? held : (Registers = new long[Math.Max(val1: (m_steps.Length * 4), val2: 256)]));

        for (var i = 0; (i < count); i++) { RunStep(context: in context, fields: fields, index: i, regs: regs); }
        return regs;
    }
    private static FixedQ4816 Lane(long[] regs, int register, int lane) => FixedQ4816.FromRawBits(value: regs[(register * 4) + lane]);
    private static FixedVector3 Vector(long[] regs, int register) => new(X: Lane(regs, register, 0), Y: Lane(regs, register, 1), Z: Lane(regs, register, 2));
    // A scalar operand reads its one lane for every lane of a wider result, as the GPU's broadcast does.
    private static FixedQ4816 Operand(long[] regs, int register, byte width, int lane) => Lane(regs: regs, register: register, lane: ((width == 1) ? 0 : lane));
    private static void Write(long[] regs, int register, FixedVector3 value) {
        regs[register * 4] = value.X.Value; regs[(register * 4) + 1] = value.Y.Value; regs[(register * 4) + 2] = value.Z.Value;
    }

    private void RunStep(in SdfSpatialContext context, ISpatialFieldReader? fields, int index, long[] regs) {
        ref readonly var step = ref m_steps[index];
        var at = (index * 4);

        switch (step.Op) {
            case SdfShadeOp.Constant:
                Array.Copy(sourceArray: m_constants, sourceIndex: (int)(step.Immediate * 4), destinationArray: regs, destinationIndex: at, length: 4);
                return;
            case SdfShadeOp.Input:
                ReadInput(context: in context, index: (int)step.Immediate, regs: regs, register: index);
                return;
            case SdfShadeOp.Component:
                regs[at] = regs[(step.A * 4) + (int)step.Immediate];
                return;
            case SdfShadeOp.Vector2 or SdfShadeOp.Vector3 or SdfShadeOp.Vector4:
                regs[at] = regs[step.A * 4]; regs[at + 1] = regs[step.B * 4];
                regs[at + 2] = ((step.Width > 2) ? regs[step.C * 4] : 0L); regs[at + 3] = ((step.Width > 3) ? regs[step.D * 4] : 0L);
                return;
            case SdfShadeOp.Xor:
                for (var lane = 0; (lane < step.Width); lane++) { regs[at + lane] = (uint)(regs[(step.A * 4) + lane] ^ regs[(step.B * 4) + lane]); }
                return;
            case SdfShadeOp.Add when step.Words:
                regs[at] = unchecked((uint)(regs[step.A * 4] + regs[step.B * 4]));
                return;
            case SdfShadeOp.Hash: {
                    var (x, y, z) = Pcg3dLatticeNoise.Pcg3d(x: (uint)regs[step.A * 4], y: (uint)regs[(step.A * 4) + 1], z: (uint)regs[(step.A * 4) + 2]);

                    regs[at] = x; regs[at + 1] = y; regs[at + 2] = z;
                    return;
                }
            case SdfShadeOp.Quantize:
                for (var lane = 0; (lane < step.Width); lane++) {
                    regs[at + lane] = BitConverter.SingleToUInt32Bits(value: (float)(regs[(step.A * 4) + lane] >> FixedQ4816.FractionBitCount));
                }
                return;
            case SdfShadeOp.Unit:
                regs[at] = (long)((ulong)(uint)regs[step.A * 4] >> (32 - FixedQ4816.FractionBitCount));
                return;
            case SdfShadeOp.Lattice:
                regs[at] = Pcg3dLatticeNoise.LatticeNoise3(point: Vector(regs, step.A), seed: (uint)regs[step.B * 4]).Value;
                return;
            case SdfShadeOp.Field:
                regs[at] = (((fields is not null) && fields.TrySample(field: (int)step.Immediate, position: Vector(regs, step.A), value: out var sampled)) ? sampled.Value : 0L);
                return;
            case SdfShadeOp.Equal when step.Words:
                regs[at] = (((uint)regs[step.A * 4] == (uint)regs[step.B * 4]) ? FixedQ4816.One.Value : 0L);
                return;
            case SdfShadeOp.Equal or SdfShadeOp.Less or SdfShadeOp.LessEqual: {
                    var a = Lane(regs, step.A, 0);
                    var b = Lane(regs, step.B, 0);
                    var holds = step.Op switch { SdfShadeOp.Equal => (a == b), SdfShadeOp.Less => (a < b), _ => (a <= b) };

                    regs[at] = (holds ? FixedQ4816.One.Value : 0L);
                    return;
                }
            case SdfShadeOp.Select: {
                    var arm = ((regs[step.A * 4] != 0L) ? step.B : step.C);

                    Array.Copy(sourceArray: regs, sourceIndex: (arm * 4), destinationArray: regs, destinationIndex: at, length: 4);
                    return;
                }
            case SdfShadeOp.Dot: {
                    var sum = FixedQ4816.Zero;

                    for (var lane = 0; (lane < step.AWidth); lane++) { sum += (Lane(regs, step.A, lane) * Lane(regs, step.B, lane)); }
                    regs[at] = sum.Value;
                    return;
                }
            case SdfShadeOp.Length:
                regs[at] = LengthOf(regs: regs, register: step.A, width: step.AWidth).Value;
                return;
            case SdfShadeOp.Normalize: {
                    var length = LengthOf(regs: regs, register: step.A, width: step.AWidth);

                    for (var lane = 0; (lane < step.Width); lane++) { regs[at + lane] = ((length.Value == 0L) ? regs[(step.A * 4) + lane] : (Lane(regs, step.A, lane) / length).Value); }
                    return;
                }
            case SdfShadeOp.Cross:
                Write(regs: regs, register: index, value: FixedVector3.Cross(left: Vector(regs, step.A), right: Vector(regs, step.B)));
                return;
            case SdfShadeOp.Reflect: {
                    var d = Vector(regs, step.A);
                    var n = Vector(regs, step.B);

                    Write(regs: regs, register: index, value: (d - (n * (FixedQ4816.FromInteger(value: 2L) * FixedVector3.Dot(left: n, right: d)))));
                    return;
                }
            case SdfShadeOp.Rotate or SdfShadeOp.InverseRotate: {
                    var q = new FixedQuaternion(X: Lane(regs, step.B, 0), Y: Lane(regs, step.B, 1), Z: Lane(regs, step.B, 2), W: Lane(regs, step.B, 3));

                    Write(regs: regs, register: index, value: ((step.Op == SdfShadeOp.Rotate) ? q : q.Conjugate()).Rotate(vector: Vector(regs, step.A)));
                    return;
                }
        }
        for (var lane = 0; (lane < step.Width); lane++) {
            var a = Operand(regs, step.A, step.AWidth, lane);
            var b = ((step.BWidth > 0) ? Operand(regs, step.B, step.BWidth, lane) : FixedQ4816.Zero);
            var c = ((step.CWidth > 0) ? Operand(regs, step.C, step.CWidth, lane) : FixedQ4816.Zero);

            regs[at + lane] = (step.Op switch {
                SdfShadeOp.Add => (a + b),
                SdfShadeOp.Subtract => (a - b),
                SdfShadeOp.Multiply => (a * b),
                SdfShadeOp.Divide => ((b.Value == 0L) ? FixedQ4816.Zero : (a / b)),
                SdfShadeOp.Min => FixedQ4816.Min(x: a, y: b),
                SdfShadeOp.Max => FixedQ4816.Max(x: a, y: b),
                SdfShadeOp.Step => ((b >= a) ? FixedQ4816.One : FixedQ4816.Zero),
                SdfShadeOp.Pow => FixedQ4816.Pow(x: a, y: b),
                SdfShadeOp.Atan2 => FixedQ4816.Atan2(y: a, x: b),
                SdfShadeOp.Negate => -a,
                SdfShadeOp.Abs => FixedQ4816.Abs(value: a),
                SdfShadeOp.Floor => FixedQ4816.Floor(value: a),
                SdfShadeOp.Ceil => FixedQ4816.Ceiling(value: a),
                SdfShadeOp.Round => FixedQ4816.Round(value: a),
                SdfShadeOp.Saturate => FixedQ4816.Clamp(value: a, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One),
                SdfShadeOp.Sqrt => FixedQ4816.Sqrt(value: FixedQ4816.Max(x: a, y: FixedQ4816.Zero)),
                SdfShadeOp.Sin => FixedQ4816.Sin(angle: a),
                SdfShadeOp.Cos => FixedQ4816.Cos(angle: a),
                SdfShadeOp.Tan => FixedQ4816.Tan(angle: a),
                SdfShadeOp.Asin => FixedQ4816.Asin(value: a),
                SdfShadeOp.Acos => FixedQ4816.Acos(value: a),
                SdfShadeOp.Atan => FixedQ4816.Atan2(y: a, x: FixedQ4816.One),
                SdfShadeOp.Exp2 => FixedQ4816.Exp2(value: a),
                SdfShadeOp.Log2 => ((a.Value <= 0L) ? FixedQ4816.Zero : FixedQ4816.Log2(value: a)),
                SdfShadeOp.Mix => (a + ((b - a) * c)),
                SdfShadeOp.Smoothstep => FixedQ4816.Smoothstep(edge0: a, edge1: b, value: c),
                _ => throw new InvalidOperationException(message: $"The spatial evaluator has no arm for '{step.Op}'."),
            }).Value;
        }
    }
    // The interval lowering: each register's lanes as intervals holding every value a candidate of the region computes
    // there. An integer word is a point interval of its raw bits when the region fixes it, the entire line otherwise.
    private void BoundStep(in SdfSpatialRegion region, ISpatialFieldReader? fields, int index, FixedInterval[] regs) {
        ref readonly var step = ref m_steps[index];
        var at = (index * 4);

        switch (step.Op) {
            case SdfShadeOp.Constant:
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = FixedInterval.FromPoint(value: FixedQ4816.FromRawBits(value: m_constants[(step.Immediate * 4) + lane])); }
                return;
            case SdfShadeOp.Input:
                BoundInput(index: (int)step.Immediate, region: in region, register: index, regs: regs);
                return;
            case SdfShadeOp.Component:
                regs[at] = regs[(step.A * 4) + (int)step.Immediate];
                return;
            case SdfShadeOp.Vector2 or SdfShadeOp.Vector3 or SdfShadeOp.Vector4:
                regs[at] = regs[step.A * 4]; regs[at + 1] = regs[step.B * 4];
                regs[at + 2] = ((step.Width > 2) ? regs[step.C * 4] : FixedInterval.FromPoint(value: FixedQ4816.Zero));
                regs[at + 3] = ((step.Width > 3) ? regs[step.D * 4] : FixedInterval.FromPoint(value: FixedQ4816.Zero));
                return;
            case SdfShadeOp.Unit:
                regs[at] = (IsPoint(regs[step.A * 4], out var word)
                    ? FixedInterval.FromPoint(value: FixedQ4816.FromRawBits(value: (long)((ulong)(uint)word.Value >> (32 - FixedQ4816.FractionBitCount))))
                    : UnitInterval);
                return;
            case SdfShadeOp.Lattice:
                regs[at] = SignedUnit;
                return;
            case SdfShadeOp.Field: {
                    var bounded = TrySampledBox(box: out var box, position: step.A, regs: regs);

                    regs[at] = ((fields is null) ? FixedInterval.FromPoint(value: FixedQ4816.Zero) : (bounded ? fields.Bounds(field: (int)step.Immediate, region: in box) : FixedInterval.Entire));
                    return;
                }
            case SdfShadeOp.Hash or SdfShadeOp.Xor or SdfShadeOp.Quantize or SdfShadeOp.Add when step.Words:
                // Integer words are exact or unknown: the region rarely fixes a hash's key, so none is computed.
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = FixedInterval.Entire; }
                return;
            case SdfShadeOp.Equal:
                regs[at] = ((IsPoint(regs[step.A * 4], out var left) && IsPoint(regs[step.B * 4], out var right))
                    ? FixedInterval.FromPoint(value: ((left == right) ? FixedQ4816.One : FixedQ4816.Zero))
                    : UnitInterval);
                return;
            // a < b, a <= b, and step(a, b), which holds where a <= b, lane by lane.
            case SdfShadeOp.Less or SdfShadeOp.LessEqual or SdfShadeOp.Step:
                for (var lane = 0; (lane < step.Width); lane++) {
                    regs[at + lane] = Compare(below: regs[(step.A * 4) + ((step.AWidth == 1) ? 0 : lane)], above: regs[(step.B * 4) + ((step.BWidth == 1) ? 0 : lane)], strict: (step.Op == SdfShadeOp.Less));
                }
                return;
            case SdfShadeOp.Select: {
                    var condition = regs[step.A * 4];
                    var decided = (!condition.IsUnbounded && ((condition.Lower > FixedQ4816.Zero) || (condition.Upper < FixedQ4816.Zero)))
                        ? step.B
                        : (IsPoint(condition, out var zero) && (zero == FixedQ4816.Zero)) ? step.C : -1;

                    for (var lane = 0; (lane < 4); lane++) {
                        regs[at + lane] = ((decided >= 0) ? regs[(decided * 4) + lane] : FixedInterval.Union(first: regs[(step.B * 4) + lane], second: regs[(step.C * 4) + lane]));
                    }
                    return;
                }
            case SdfShadeOp.Dot: {
                    var sum = FixedInterval.FromPoint(value: FixedQ4816.Zero);

                    for (var lane = 0; (lane < step.AWidth); lane++) { sum += (regs[(step.A * 4) + lane] * regs[(step.B * 4) + lane]); }
                    regs[at] = sum;
                    return;
                }
            case SdfShadeOp.Length: {
                    var sum = FixedInterval.FromPoint(value: FixedQ4816.Zero);

                    for (var lane = 0; (lane < step.AWidth); lane++) { sum += FixedInterval.Square(value: regs[(step.A * 4) + lane]); }
                    regs[at] = FixedInterval.Sqrt(value: sum);
                    return;
                }
            case SdfShadeOp.Normalize:
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = SignedUnit; }
                return;
            case SdfShadeOp.Smoothstep:
                for (var lane = 0; (lane < step.Width); lane++) {
                    var e0 = regs[(step.A * 4) + ((step.AWidth == 1) ? 0 : lane)];
                    var e1 = regs[(step.B * 4) + ((step.BWidth == 1) ? 0 : lane)];
                    var x = regs[(step.C * 4) + ((step.CWidth == 1) ? 0 : lane)];

                    // With fixed edges in order the curve is monotone in x (FixedQ4816.Smoothstep holds it by construction).
                    regs[at + lane] = (IsPoint(e0, out var lo) && IsPoint(e1, out var hi) && (lo < hi) && !x.IsUnbounded)
                        ? new FixedInterval(lower: FixedQ4816.Smoothstep(edge0: lo, edge1: hi, value: x.Lower), upper: FixedQ4816.Smoothstep(edge0: lo, edge1: hi, value: x.Upper))
                        : UnitInterval;
                }
                return;
            case SdfShadeOp.Cross or SdfShadeOp.Reflect or SdfShadeOp.Rotate or SdfShadeOp.InverseRotate or SdfShadeOp.Exp2 or SdfShadeOp.Log2 or
                SdfShadeOp.Tan or SdfShadeOp.Asin or SdfShadeOp.Acos or SdfShadeOp.Atan or SdfShadeOp.Atan2 or SdfShadeOp.Hash or SdfShadeOp.Xor or SdfShadeOp.Quantize:
                for (var lane = 0; (lane < 4); lane++) { regs[at + lane] = FixedInterval.Entire; }
                return;
        }
        for (var lane = 0; (lane < step.Width); lane++) {
            var a = regs[(step.A * 4) + ((step.AWidth == 1) ? 0 : lane)];
            var b = ((step.BWidth > 0) ? regs[(step.B * 4) + ((step.BWidth == 1) ? 0 : lane)] : a);
            var c = ((step.CWidth > 0) ? regs[(step.C * 4) + ((step.CWidth == 1) ? 0 : lane)] : a);

            regs[at + lane] = step.Op switch {
                SdfShadeOp.Add => (a + b),
                SdfShadeOp.Subtract => (a - b),
                SdfShadeOp.Multiply => (a * b),
                SdfShadeOp.Divide => (a / b),
                SdfShadeOp.Min => FixedInterval.Min(first: a, second: b),
                SdfShadeOp.Max => FixedInterval.Max(first: a, second: b),
                SdfShadeOp.Pow => FixedInterval.Pow(value: a, exponent: b),
                SdfShadeOp.Negate => -a,
                SdfShadeOp.Abs => FixedInterval.Abs(value: a),
                SdfShadeOp.Floor => FixedInterval.Floor(value: a),
                SdfShadeOp.Ceil => -FixedInterval.Floor(value: -a),
                SdfShadeOp.Round => FixedInterval.Round(value: a),
                SdfShadeOp.Saturate => FixedInterval.Clamp(value: a, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One),
                SdfShadeOp.Sqrt => FixedInterval.Sqrt(value: FixedInterval.Max(first: a, second: FixedInterval.FromPoint(value: FixedQ4816.Zero))),
                SdfShadeOp.Sin => FixedInterval.Sin(angle: a),
                SdfShadeOp.Cos => FixedInterval.Cos(angle: a),
                SdfShadeOp.Mix => (a + ((b - a) * c)),
                _ => FixedInterval.Entire,
            };
        }
    }
    // Whether below <= above (below < above when strict) for every pair the intervals hold: one or zero where the
    // intervals decide it, [0, 1] where they overlap.
    private static FixedInterval Compare(FixedInterval below, FixedInterval above, bool strict) {
        if (below.IsUnbounded || above.IsUnbounded) { return UnitInterval; }
        if (strict ? (below.Upper < above.Lower) : (below.Upper <= above.Lower)) { return FixedInterval.FromPoint(value: FixedQ4816.One); }
        if (strict ? (below.Lower >= above.Upper) : (below.Lower > above.Upper)) { return FixedInterval.FromPoint(value: FixedQ4816.Zero); }
        return UnitInterval;
    }
    // The box a field step's position register spans, from its three lanes' intervals; false when a lane is unbounded.
    private static bool TrySampledBox(FixedInterval[] regs, int position, out FixedAabb box) {
        var (x, y, z) = (regs[position * 4], regs[(position * 4) + 1], regs[(position * 4) + 2]);

        box = new FixedAabb(Maximum: new FixedVector3(X: x.Upper, Y: y.Upper, Z: z.Upper), Minimum: new FixedVector3(X: x.Lower, Y: y.Lower, Z: z.Lower));
        return !(x.IsUnbounded || y.IsUnbounded || z.IsUnbounded);
    }
    private static bool IsPoint(FixedInterval value, out FixedQ4816 point) {
        point = value.Lower;
        return (!value.IsUnbounded && (value.Lower == value.Upper));
    }
    private static void BoundInput(int index, in SdfSpatialRegion region, int register, FixedInterval[] regs) {
        var at = (register * 4);

        void Box(in FixedAabb box) {
            regs[at] = new FixedInterval(lower: box.Minimum.X, upper: box.Maximum.X);
            regs[at + 1] = new FixedInterval(lower: box.Minimum.Y, upper: box.Maximum.Y);
            regs[at + 2] = new FixedInterval(lower: box.Minimum.Z, upper: box.Maximum.Z);
        }
        switch ((SpatialInput)index) {
            case SpatialInput.SamplePosition or SpatialInput.SurfacePosition: Box(box: region.Box); break;
            case SpatialInput.SampleLocalPosition or SpatialInput.SurfaceLayerPosition: Box(box: region.LocalBox); break;
            case SpatialInput.SampleCellId:
                regs[at] = FixedInterval.Entire; regs[at + 1] = FixedInterval.Entire;
                regs[at + 2] = FixedInterval.FromPoint(value: FixedQ4816.FromRawBits(value: region.Seed));
                break;
            case SpatialInput.SampleRank: regs[at] = region.Rank; break;
            case SpatialInput.SampleSeed: regs[at] = FixedInterval.FromPoint(value: FixedQ4816.FromRawBits(value: region.Seed)); break;
            case SpatialInput.SurfaceNormal or SpatialInput.SurfaceUp: regs[at] = SignedUnit; regs[at + 1] = SignedUnit; regs[at + 2] = SignedUnit; break;
            case SpatialInput.SurfaceSlope: regs[at] = region.Slope; break;
            case SpatialInput.SurfaceAltitude: regs[at] = region.Altitude; break;
            case SpatialInput.SurfaceFootprint: regs[at] = FixedInterval.FromPoint(value: FixedQ4816.Zero); break;
            default: regs[at] = FixedInterval.Entire; break;
        }
    }
    private static FixedQ4816 LengthOf(long[] regs, int register, byte width) {
        var sum = FixedQ4816.Zero;

        for (var lane = 0; (lane < width); lane++) { var x = Lane(regs, register, lane); sum += (x * x); }
        return FixedQ4816.Sqrt(value: sum);
    }
    private static void ReadInput(in SdfSpatialContext context, int index, long[] regs, int register) {
        var at = (register * 4);

        switch ((SpatialInput)index) {
            case SpatialInput.SamplePosition: Write(regs: regs, register: register, value: context.Position); break;
            case SpatialInput.SampleLocalPosition: Write(regs: regs, register: register, value: context.LocalPosition); break;
            case SpatialInput.SampleCellId: regs[at] = (uint)context.CellId; regs[at + 1] = (uint)(context.CellId >> 32); regs[at + 2] = context.Seed; break;
            case SpatialInput.SampleRank: regs[at] = context.Rank.Value; break;
            case SpatialInput.SampleSeed: regs[at] = context.Seed; break;
            case SpatialInput.SurfacePosition: Write(regs: regs, register: register, value: (context.HasSurface ? context.Position : FixedVector3.Zero)); break;
            case SpatialInput.SurfaceLayerPosition: Write(regs: regs, register: register, value: (context.HasSurface ? context.LocalPosition : FixedVector3.Zero)); break;
            case SpatialInput.SurfaceNormal: Write(regs: regs, register: register, value: (context.HasSurface ? context.Normal : context.Up)); break;
            case SpatialInput.SurfaceUp: Write(regs: regs, register: register, value: context.Up); break;
            case SpatialInput.SurfaceSlope: regs[at] = context.Slope.Value; break;
            case SpatialInput.SurfaceAltitude: regs[at] = context.Altitude.Value; break;
            case SpatialInput.SurfaceCurvature: regs[at] = context.Curvature.Value; break;
            case SpatialInput.SurfaceDepth: regs[at] = context.Depth.Value; break;
            case SpatialInput.SurfaceMaterial: regs[at] = FixedQ4816.FromInteger(value: context.Material).Value; break;
            case SpatialInput.SurfaceFootprint: regs[at] = context.Footprint.Value; break;
        }
    }
}
