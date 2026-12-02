using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>Reads live or static field-lattice scalars at a world position during <see cref="FixedSpatialProgram"/> evaluation.</summary>
public interface ISpatialFieldReader {
    /// <summary>Samples a scalar column of a declared field lattice in Q48.16 fixed point.</summary>
    /// <param name="regionName">Optional topology/region name, or <see langword="null"/> to match the first region declaring <paramref name="fieldRowName"/>.</param>
    /// <param name="fieldRowName">The declared field row name.</param>
    /// <param name="worldPosition">The world query position.</param>
    /// <param name="value">The interpolated field scalar in Q48.16 units.</param>
    /// <returns><see langword="true"/> when the field row exists and the sample lies inside its bounds; otherwise <see langword="false"/>.</returns>
    bool TrySample(string? regionName, string fieldRowName, FixedVector3 worldPosition, out FixedQ4816 value);
}
/// <summary>Deterministic Q48.16 sample and optional surface context passed into <see cref="FixedSpatialProgram.Evaluate"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct FixedSpatialContext(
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
    int Material
);
/// <summary>Evaluated outputs from a <see cref="FixedSpatialProgram"/> for one candidate point.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct FixedSpatialResult(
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
/// <summary>Compiled, pure-fixed-point CPU spatial program evaluated with zero heap allocations per point.</summary>
public sealed class FixedSpatialProgram {
    private const int DefaultMaxSteps = 256;
    private const int HardMaxSteps = 2048;

    private static readonly FixedQ4816 Log2E = FixedQ4816.FromDouble(value: 1.4426950408889634);
    private static readonly FixedQ4816 SmoothstepZeroWidthFallback = FixedQ4816.Zero;

    private enum OpCode : byte {
        Literal,
        UIntLiteral,
        Input,
        Component,
        FieldSample,
        Float2,
        Float3,
        Float4,
        Add,
        Sub,
        Mul,
        Div,
        Mod,
        Min,
        Max,
        Step,
        Pow,
        Atan2,
        Lt,
        Le,
        Gt,
        Ge,
        Eq,
        Ne,
        Dot,
        Cross,
        Xor,
        Lattice,
        Hash01,
        Neg,
        Abs,
        Floor,
        Ceil,
        Round,
        Fraction,
        Saturate,
        Sqrt,
        Sin,
        Cos,
        Tan,
        Asin,
        Acos,
        Atan,
        Exp,
        Exp2,
        Log2,
        Length,
        Normalize,
        ToUInt,
        Select,
        Clamp,
        Mix,
        Smoothstep,
    }
    private enum InputKind : byte {
        SamplePosition,
        SampleLocalPosition,
        SampleCellId,
        SampleRank,
        SampleSeed,
        SurfacePosition,
        SurfaceLayerPosition,
        SurfaceNormal,
        SurfaceUp,
        SurfaceSlope,
        SurfaceAltitude,
        SurfaceCurvature,
        SurfaceDepth,
        SurfaceMaterial,
        SurfaceFootprint,
    }
    private enum OutputKind : byte {
        Density,
        Scale,
        Yaw,
        Tilt,
        Variant,
        MaterialOffset,
        Offset,
    }
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Instruction(
        OpCode Op,
        int Arg0,
        int Arg1,
        int Arg2,
        int Arg3,
        FixedVal ConstValue,
        InputKind Input,
        byte Selector,
        int FieldIndex
    );
    [StructLayout(LayoutKind.Auto)]
    private struct FixedVal : IEquatable<FixedVal> {
        public FixedQ4816 X;
        public FixedQ4816 Y;
        public FixedQ4816 Z;
        public FixedQ4816 W;
        public uint UX;
        public uint UY;
        public uint UZ;
        public byte Width;
        public bool IsUInt;

        public readonly bool Equals(FixedVal other) => ((X.Value == other.X.Value) &&
            (Y.Value == other.Y.Value) &&
            (Z.Value == other.Z.Value) &&
            (W.Value == other.W.Value) &&
            (UX == other.UX) &&
            (UY == other.UY) &&
            (UZ == other.UZ) &&
            (Width == other.Width) &&
            (IsUInt == other.IsUInt));
        public readonly override bool Equals(object? obj) => ((obj is FixedVal other) && Equals(other: other));
        public readonly override int GetHashCode() {
            var hash = new HashCode();

            hash.Add(value: X.Value);
            hash.Add(value: Y.Value);
            hash.Add(value: Z.Value);
            hash.Add(value: W.Value);
            hash.Add(value: UX);
            hash.Add(value: UY);
            hash.Add(value: UZ);
            hash.Add(value: Width);
            hash.Add(value: IsUInt);
            return hash.ToHashCode();
        }

        public static bool operator ==(FixedVal left, FixedVal right) => left.Equals(other: right);
        public static bool operator !=(FixedVal left, FixedVal right) => !left.Equals(other: right);

        public static FixedVal Scalar(FixedQ4816 x) => new() { W = x, Width = 1, X = x, Y = x, Z = x };
        public static FixedVal FromUInt(uint u) => new() {
            X = FixedQ4816.FromInteger(value: u),
            UX = u,
            Width = 1,
            IsUInt = true,
        };
        public static FixedVal Vec2(FixedQ4816 x, FixedQ4816 y) => new() { Width = 2, X = x, Y = y };
        public static FixedVal Vec3(FixedQ4816 x, FixedQ4816 y, FixedQ4816 z) => new() { Width = 3, X = x, Y = y, Z = z };
        public static FixedVal Vec4(FixedQ4816 x, FixedQ4816 y, FixedQ4816 z, FixedQ4816 w) => new() { W = w, Width = 4, X = x, Y = y, Z = z };
        public readonly FixedVector3 AsVector3() => new(X: X, Y: Y, Z: ((Width >= 3) ? Z : FixedQ4816.Zero));
        public readonly FixedQ4816 Lane(int index) => index switch {
            0 => X,
            1 => Y,
            2 => Z,
            3 => W,
            _ => FixedQ4816.Zero,
        };
        public void SetLane(int index, FixedQ4816 value) {
            switch (index) {
                case 0: X = value; break;
                case 1: Y = value; break;
                case 2: Z = value; break;
                case 3: W = value; break;
            }
        }
        public readonly uint ToUIntScalar() {
            if (IsUInt) {
                return UX;
            }

            var truncated = (X.Value >> FixedQ4816.FractionBitCount);

            return unchecked((uint)truncated);
        }
    }

    private readonly Instruction[] m_instructions;
    private readonly (string? Field, string Column)[] m_fields;
    private readonly (OutputKind Kind, int Register)[] m_outputs;
    private readonly int m_maxSteps;

    private FixedSpatialProgram(
        string name,
        Instruction[] instructions,
        (string? Field, string Column)[] fields,
        (OutputKind Kind, int Register)[] outputs,
        bool readsSurface,
        bool readsCurvature,
        int maxSteps
    ) {
        Name = name;
        m_instructions = instructions;
        m_fields = fields;
        m_outputs = outputs;
        ReadsSurface = readsSurface;
        ReadsCurvature = readsCurvature;
        m_maxSteps = maxSteps;
        ReferencedFields = new ReadOnlyCollection<(string? Field, string Column)>(list: fields);
    }

    /// <summary>Gets the authored program label.</summary>
    public string Name { get; }
    /// <summary>Gets whether the program reads surface geometry inputs other than <c>surface.footprint</c>.</summary>
    public bool ReadsSurface { get; }
    /// <summary>Gets whether the program reads <c>surface.curvature</c>.</summary>
    public bool ReadsCurvature { get; }
    /// <summary>Gets the deduplicated list of <c>(Region, Field)</c> pairs referenced via <c>field</c> ops.</summary>
    public IReadOnlyList<(string? Field, string Column)> ReferencedFields { get; }
    /// <summary>Gets the maximum instruction count admitted by this compiled program.</summary>
    public int StepCount => m_instructions.Length;

    private sealed class CompileState(int maxSteps) {
        public int MaxSteps { get; } = maxSteps;
        public List<Instruction> Instructions { get; } = [];
        public Dictionary<Instruction, int> ValueNumbers { get; } = [];
        public List<(string? Field, string Column)> Fields { get; } = [];

        public bool ReadsCurvature { get; set; }
        public bool ReadsSurface { get; set; }
        public int VisitedNodes { get; set; }
    }

    /// <summary>Compiles an authored <see cref="SdfSpatialProgramDefinition"/> into a deterministic fixed-point tape.</summary>
    /// <param name="definition">The authored spatial program definition.</param>
    /// <param name="program">The compiled program, or <see langword="null"/> on failure.</param>
    /// <param name="reason">The validation or compilation failure reason, or empty on success.</param>
    /// <returns><see langword="true"/> when compiled cleanly; otherwise <see langword="false"/>.</returns>
    public static bool TryCompile(SdfSpatialProgramDefinition definition, out FixedSpatialProgram? program, out string reason) {
        program = null;
        if (definition is null) {
            reason = "Spatial program definition is required.";
            return false;
        }
        if (definition.Outputs is not { Count: > 0 }) {
            reason = "Spatial program must declare at least one output (such as 'density').";
            return false;
        }
        var maxSteps = ((definition.MaxSteps > 0) ? Math.Min(val1: definition.MaxSteps, val2: HardMaxSteps) : DefaultMaxSteps);
        var state = new CompileState(maxSteps: maxSteps);
        var outputs = new List<(OutputKind Kind, int Register)>(capacity: definition.Outputs.Count);
        var seenOutputs = new HashSet<OutputKind>();

        foreach (var output in definition.Outputs) {
            if (output is null) {
                reason = "Spatial program contains a null output entry.";
                return false;
            }
            if (!TryParseOutputKind(name: output.Name, kind: out var outputKind)) {
                reason = $"Unknown spatial program output '{output.Name}'. Expected density, scale, yaw, tilt, variant, materialOffset, or offset.";
                return false;
            }
            if (!seenOutputs.Add(item: outputKind)) {
                reason = $"Spatial program declares duplicate output '{output.Name}'.";
                return false;
            }
            if (!TryLowerNode(
                node: output.Value,
                state: state,
                register: out var reg,
                reason: out reason
            )) {
                return false;
            }
            outputs.Add(item: (outputKind, reg));
        }

        program = new FixedSpatialProgram(
            name: (definition.Name ?? "spatial"),
            instructions: state.Instructions.ToArray(),
            fields: state.Fields.ToArray(),
            outputs: outputs.ToArray(),
            readsSurface: state.ReadsSurface,
            readsCurvature: state.ReadsCurvature,
            maxSteps: maxSteps
        );
        reason = string.Empty;
        return true;
    }
    /// <summary>Evaluates this program for one point sample using deterministic Q48.16 arithmetic and zero heap allocations.</summary>
    /// <param name="context">The point and optional surface context.</param>
    /// <param name="fields">Optional field-lattice reader, or <see langword="null"/>.</param>
    /// <returns>The evaluated output record.</returns>
    public FixedSpatialResult Evaluate(in FixedSpatialContext context, ISpatialFieldReader? fields = null) {
        var regs = ((m_instructions.Length <= 256)
            ? stackalloc FixedVal[m_instructions.Length]
            : ((Span<FixedVal>)new FixedVal[m_instructions.Length]));

        for (var i = 0; (i < m_instructions.Length); i++) {
            ref readonly var inst = ref m_instructions[i];

            regs[i] = inst.Op switch {
                OpCode.Literal or OpCode.UIntLiteral => inst.ConstValue,
                OpCode.Input => ReadInput(input: inst.Input, context: in context),
                OpCode.Component => FixedVal.Scalar(x: regs[inst.Arg0].Lane(index: inst.Selector)),
                OpCode.FieldSample => SampleField(
                    field: m_fields[inst.FieldIndex],
                    point: regs[inst.Arg0].AsVector3(),
                    fields: fields
                ),
                OpCode.Float2 => FixedVal.Vec2(x: regs[inst.Arg0].X, y: regs[inst.Arg1].X),
                OpCode.Float3 => FixedVal.Vec3(x: regs[inst.Arg0].X, y: regs[inst.Arg1].X, z: regs[inst.Arg2].X),
                OpCode.Float4 => FixedVal.Vec4(x: regs[inst.Arg0].X, y: regs[inst.Arg1].X, z: regs[inst.Arg2].X, w: regs[inst.Arg3].X),
                OpCode.Add => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Add),
                OpCode.Sub => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Sub),
                OpCode.Mul => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Mul),
                OpCode.Div => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Div),
                OpCode.Mod => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Mod),
                OpCode.Min => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Min),
                OpCode.Max => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Max),
                OpCode.Step => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Step),
                OpCode.Pow => BinaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], op: OpCode.Pow),
                OpCode.Atan2 => FixedVal.Scalar(x: FixedQ4816.Atan2(y: regs[inst.Arg0].X, x: regs[inst.Arg1].X)),
                OpCode.Lt => FixedVal.Scalar(x: ((regs[inst.Arg0].X < regs[inst.Arg1].X) ? FixedQ4816.One : FixedQ4816.Zero)),
                OpCode.Le => FixedVal.Scalar(x: ((regs[inst.Arg0].X <= regs[inst.Arg1].X) ? FixedQ4816.One : FixedQ4816.Zero)),
                OpCode.Gt => FixedVal.Scalar(x: ((regs[inst.Arg0].X > regs[inst.Arg1].X) ? FixedQ4816.One : FixedQ4816.Zero)),
                OpCode.Ge => FixedVal.Scalar(x: ((regs[inst.Arg0].X >= regs[inst.Arg1].X) ? FixedQ4816.One : FixedQ4816.Zero)),
                OpCode.Eq => FixedVal.Scalar(x: (Equal(a: in regs[inst.Arg0], b: in regs[inst.Arg1]) ? FixedQ4816.One : FixedQ4816.Zero)),
                OpCode.Ne => FixedVal.Scalar(x: (!Equal(a: in regs[inst.Arg0], b: in regs[inst.Arg1]) ? FixedQ4816.One : FixedQ4816.Zero)),
                OpCode.Dot => FixedVal.Scalar(x: FixedVector3.Dot(left: regs[inst.Arg0].AsVector3(), right: regs[inst.Arg1].AsVector3())),
                OpCode.Cross => FromVector3(value: FixedVector3.Cross(left: regs[inst.Arg0].AsVector3(), right: regs[inst.Arg1].AsVector3())),
                OpCode.Xor => FixedVal.FromUInt(u: regs[inst.Arg0].ToUIntScalar() ^ regs[inst.Arg1].ToUIntScalar()),
                OpCode.Lattice => FixedVal.Scalar(x: Pcg3dLatticeNoise.LatticeNoise3(point: regs[inst.Arg0].AsVector3(), seed: regs[inst.Arg1].ToUIntScalar())),
                OpCode.Hash01 => EvalHash01(regs: regs, arg0: inst.Arg0, arg1: inst.Arg1, arg2: inst.Arg2),
                OpCode.Neg => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Neg),
                OpCode.Abs => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Abs),
                OpCode.Floor => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Floor),
                OpCode.Ceil => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Ceil),
                OpCode.Round => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Round),
                OpCode.Fraction => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Fraction),
                OpCode.Saturate => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Saturate),
                OpCode.Sqrt => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Sqrt),
                OpCode.Sin => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Sin),
                OpCode.Cos => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Cos),
                OpCode.Tan => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Tan),
                OpCode.Asin => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Asin),
                OpCode.Acos => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Acos),
                OpCode.Atan => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Atan),
                OpCode.Exp => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Exp),
                OpCode.Exp2 => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Exp2),
                OpCode.Log2 => UnaryLane(a: in regs[inst.Arg0], op: OpCode.Log2),
                OpCode.Length => FixedVal.Scalar(x: EvalLength(a: in regs[inst.Arg0])),
                OpCode.Normalize => EvalNormalize(a: in regs[inst.Arg0]),
                OpCode.ToUInt => FixedVal.FromUInt(u: regs[inst.Arg0].ToUIntScalar()),
                OpCode.Select => ((regs[inst.Arg0].X != FixedQ4816.Zero) ? regs[inst.Arg1] : regs[inst.Arg2]),
                OpCode.Clamp => TernaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], c: in regs[inst.Arg2], op: OpCode.Clamp),
                OpCode.Mix => TernaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], c: in regs[inst.Arg2], op: OpCode.Mix),
                OpCode.Smoothstep => TernaryLane(a: in regs[inst.Arg0], b: in regs[inst.Arg1], c: in regs[inst.Arg2], op: OpCode.Smoothstep),
                _ => FixedVal.Scalar(x: FixedQ4816.Zero),
            };
        }

        var density = FixedQ4816.One;
        var hasScale = false;
        var scale = FixedQ4816.One;
        var hasYaw = false;
        var yaw = FixedQ4816.Zero;
        var hasTilt = false;
        var tilt = FixedQ4816.Zero;
        var hasVariant = false;
        var variant = FixedQ4816.Zero;
        var hasMaterialOffset = false;
        var materialOffset = 0;
        var hasOffset = false;
        var offset = FixedVector3.Zero;

        foreach (var (kind, register) in m_outputs) {
            ref readonly var value = ref regs[register];

            switch (kind) {
                case OutputKind.Density:
                    density = FixedQ4816.Clamp(value: value.X, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);
                    break;
                case OutputKind.Scale:
                    hasScale = true;
                    scale = value.X;
                    break;
                case OutputKind.Yaw:
                    hasYaw = true;
                    yaw = value.X;
                    break;
                case OutputKind.Tilt:
                    hasTilt = true;
                    tilt = value.X;
                    break;
                case OutputKind.Variant:
                    hasVariant = true;
                    variant = value.X;
                    break;
                case OutputKind.MaterialOffset:
                    hasMaterialOffset = true;
                    materialOffset = ((int)(FixedQ4816.Floor(value: (value.X + (FixedQ4816.One / FixedQ4816.FromInteger(value: 2L)))).Value >> FixedQ4816.FractionBitCount));
                    break;
                case OutputKind.Offset:
                    hasOffset = true;
                    offset = value.AsVector3();
                    break;
            }
        }

        return new FixedSpatialResult(
            Density: density,
            HasMaterialOffset: hasMaterialOffset,
            HasOffset: hasOffset,
            HasScale: hasScale,
            HasTilt: hasTilt,
            HasVariant: hasVariant,
            HasYaw: hasYaw,
            MaterialOffset: materialOffset,
            Offset: offset,
            Scale: scale,
            Tilt: tilt,
            Variant: variant,
            Yaw: yaw
        );
    }

    private static bool TryParseOutputKind(string? name, out OutputKind kind) {
        kind = OutputKind.Density;

        switch (name) {
            case "density": kind = OutputKind.Density; return true;
            case "scale": kind = OutputKind.Scale; return true;
            case "yaw": kind = OutputKind.Yaw; return true;
            case "tilt": kind = OutputKind.Tilt; return true;
            case "variant": kind = OutputKind.Variant; return true;
            case "materialOffset": kind = OutputKind.MaterialOffset; return true;
            case "offset": kind = OutputKind.Offset; return true;
            default: return false;
        }
    }
    private static bool TryLowerNode(
        SdfSpatialExpression? node,
        CompileState state,
        out int register,
        out string reason
    ) {
        register = -1;
        if (node is null) {
            reason = "Spatial program contains a null expression node.";
            return false;
        }
        var args = (node.Args ?? []);

        int Emit(Instruction inst) {
            if (state.ValueNumbers.TryGetValue(key: inst, value: out var existing)) {
                return existing;
            }
            var index = state.Instructions.Count;

            state.Instructions.Add(item: inst);
            state.ValueNumbers.Add(key: inst, value: index);
            return index;
        }

        bool CheckCount(int expected, out string error) {
            if (args.Count != expected) {
                error = $"Spatial operation '{node.Op}' requires {expected} argument(s), got {args.Count}.";
                return false;
            }
            error = string.Empty;
            return true;
        }

        bool LowerArgs(int expected, out int a0, out int a1, out int a2, out int a3, out string error) {
            a0 = a1 = a2 = a3 = -1;
            if (!CheckCount(error: out error, expected: expected)) {
                return false;
            }
            if ((expected >= 1) && !TryLowerNode(node: args[0], state: state, register: out a0, reason: out error)) {
                return false;
            }
            if ((expected >= 2) && !TryLowerNode(node: args[1], state: state, register: out a1, reason: out error)) {
                return false;
            }
            if ((expected >= 3) && !TryLowerNode(node: args[2], state: state, register: out a2, reason: out error)) {
                return false;
            }
            if ((expected >= 4) && !TryLowerNode(node: args[3], state: state, register: out a3, reason: out error)) {
                return false;
            }
            return true;
        }

        if (++state.VisitedNodes > (state.MaxSteps * 16)) {
            reason = $"Spatial program exceeds the {state.MaxSteps}-step limit.";
            return false;
        }

        switch (node.Op) {
            case "literal" or "constant": {
                    if (node.Number is { } num) {
                        if (!float.IsFinite(f: num)) {
                            reason = "Spatial literal number must be finite.";
                            return false;
                        }
                        register = Emit(inst: new Instruction(OpCode.Literal, 0, 0, 0, 0, FixedVal.Scalar(x: FixedQ4816.FromDouble(value: num)), 0, 0, -1));
                    } else if (node.Vector is { Count: >= 2 and <= 4 } vec) {
                        foreach (var component in vec) {
                            if (!float.IsFinite(f: component)) {
                                reason = "Spatial vector literal components must be finite.";
                                return false;
                            }
                        }
                        var val = vec.Count switch {
                            2 => FixedVal.Vec2(x: FixedQ4816.FromDouble(value: vec[0]), y: FixedQ4816.FromDouble(value: vec[1])),
                            3 => FixedVal.Vec3(x: FixedQ4816.FromDouble(value: vec[0]), y: FixedQ4816.FromDouble(value: vec[1]), z: FixedQ4816.FromDouble(value: vec[2])),
                            _ => FixedVal.Vec4(x: FixedQ4816.FromDouble(value: vec[0]), y: FixedQ4816.FromDouble(value: vec[1]), z: FixedQ4816.FromDouble(value: vec[2]), w: FixedQ4816.FromDouble(value: vec[3])),
                        };

                        register = Emit(inst: new Instruction(Arg0: 0, Arg1: 0, Arg2: 0, Arg3: 0, ConstValue: val, FieldIndex: -1, Input: 0, Op: OpCode.Literal, Selector: 0));
                    } else if (node.UInt is { } uintVal) {
                        register = Emit(inst: new Instruction(OpCode.UIntLiteral, 0, 0, 0, 0, FixedVal.FromUInt(u: uintVal), 0, 0, -1));
                    } else {
                        reason = $"Spatial literal op '{node.Op}' requires a number, uint, or 2-4 component vector.";
                        return false;
                    }
                    break;
                }
            case "vec": {
                    if (node.Vector is not { Count: >= 2 and <= 4 } vec) {
                        reason = "Spatial 'vec' op requires 2 to 4 components.";
                        return false;
                    }
                    foreach (var component in vec) {
                        if (!float.IsFinite(f: component)) {
                            reason = "Spatial 'vec' components must be finite.";
                            return false;
                        }
                    }
                    var val = vec.Count switch {
                        2 => FixedVal.Vec2(x: FixedQ4816.FromDouble(value: vec[0]), y: FixedQ4816.FromDouble(value: vec[1])),
                        3 => FixedVal.Vec3(x: FixedQ4816.FromDouble(value: vec[0]), y: FixedQ4816.FromDouble(value: vec[1]), z: FixedQ4816.FromDouble(value: vec[2])),
                        _ => FixedVal.Vec4(x: FixedQ4816.FromDouble(value: vec[0]), y: FixedQ4816.FromDouble(value: vec[1]), z: FixedQ4816.FromDouble(value: vec[2]), w: FixedQ4816.FromDouble(value: vec[3])),
                    };

                    register = Emit(inst: new Instruction(Arg0: 0, Arg1: 0, Arg2: 0, Arg3: 0, ConstValue: val, FieldIndex: -1, Input: 0, Op: OpCode.Literal, Selector: 0));
                    break;
                }
            case "uint" when (args.Count == 0): {
                    if (node.UInt is not { } literalUInt) {
                        reason = "Spatial 'uint' literal requires a uint value or one argument.";
                        return false;
                    }
                    register = Emit(inst: new Instruction(OpCode.UIntLiteral, 0, 0, 0, 0, FixedVal.FromUInt(u: literalUInt), 0, 0, -1));
                    break;
                }
            case "uint": {
                    if (!LowerArgs(expected: 1, out var a0, out _, out _, out _, out reason)) { return false; }
                    register = Emit(inst: new Instruction(Arg0: a0, Arg1: 0, Arg2: 0, Arg3: 0, ConstValue: default, FieldIndex: -1, Input: 0, Op: OpCode.ToUInt, Selector: 0));
                    break;
                }
            case "input": {
                    if (!TryParseInputKind(name: node.Name, kind: out var inputKind)) {
                        reason = $"Unknown spatial input '{node.Name}'.";
                        return false;
                    }
                    if (inputKind is InputKind.SurfacePosition or InputKind.SurfaceLayerPosition or InputKind.SurfaceNormal or InputKind.SurfaceUp or InputKind.SurfaceSlope or InputKind.SurfaceAltitude or InputKind.SurfaceCurvature or InputKind.SurfaceDepth or InputKind.SurfaceMaterial) {
                        state.ReadsSurface = true;
                    }
                    if (inputKind == InputKind.SurfaceCurvature) {
                        state.ReadsCurvature = true;
                    }
                    register = Emit(inst: new Instruction(Arg0: 0, Arg1: 0, Arg2: 0, Arg3: 0, ConstValue: default, FieldIndex: -1, Input: inputKind, Op: OpCode.Input, Selector: 0));
                    break;
                }
            case "component": {
                    if (!LowerArgs(expected: 1, out var a0, out _, out _, out _, out reason)) { return false; }
                    if (!TryParseComponent(selector: node.Name, lane: out var lane)) {
                        reason = $"Invalid spatial component selector '{node.Name}'.";
                        return false;
                    }
                    register = Emit(inst: new Instruction(Arg0: a0, Arg1: 0, Arg2: 0, Arg3: 0, ConstValue: default, FieldIndex: -1, Input: 0, Op: OpCode.Component, Selector: lane));
                    break;
                }
            case "field": {
                    if (string.IsNullOrWhiteSpace(value: node.ColumnName)) {
                        reason = "Spatial 'field' op requires columnName (the declared field row name).";
                        return false;
                    }
                    if (!LowerArgs(expected: 1, out var a0, out _, out _, out _, out reason)) { return false; }
                    var regionName = (string.IsNullOrWhiteSpace(value: node.FieldName) ? null : node.FieldName);
                    var key = (regionName, node.ColumnName);
                    var fieldIndex = state.Fields.IndexOf(item: key);

                    if (fieldIndex < 0) {
                        fieldIndex = state.Fields.Count;
                        state.Fields.Add(item: key);
                    }
                    register = Emit(inst: new Instruction(Arg0: a0, Arg1: 0, Arg2: 0, Arg3: 0, ConstValue: default, FieldIndex: fieldIndex, Input: 0, Op: OpCode.FieldSample, Selector: 0));
                    break;
                }
            case "hash01": {
                    if (args.Count == 1) {
                        if (!TryLowerNode(node: args[0], state: state, register: out var a0, reason: out reason)) { return false; }
                        register = Emit(inst: new Instruction(Arg0: a0, Arg1: -1, Arg2: -1, Arg3: 0, ConstValue: default, FieldIndex: -1, Input: 0, Op: OpCode.Hash01, Selector: 0));
                    } else if (args.Count == 3) {
                        if (!LowerArgs(expected: 3, out var a0, out var a1, out var a2, out _, out reason)) { return false; }
                        register = Emit(inst: new Instruction(Arg0: a0, Arg1: a1, Arg2: a2, Arg3: 0, ConstValue: default, FieldIndex: -1, Input: 0, Op: OpCode.Hash01, Selector: 0));
                    } else {
                        reason = $"Spatial 'hash01' op requires 1 vector or 3 scalar arguments, got {args.Count}.";
                        return false;
                    }
                    break;
                }
            default: {
                    if (!TryMapOp(name: node.Op, opCode: out var opCode, arity: out var arity)) {
                        reason = $"Unsupported spatial program operation '{node.Op}'.";
                        return false;
                    }
                    if (!LowerArgs(expected: arity, out var a0, out var a1, out var a2, out var a3, out reason)) {
                        return false;
                    }
                    register = Emit(inst: new Instruction(Arg0: a0, Arg1: a1, Arg2: a2, Arg3: a3, ConstValue: default, FieldIndex: -1, Input: 0, Op: opCode, Selector: 0));
                    break;
                }
        }

        if (state.Instructions.Count > state.MaxSteps) {
            reason = $"Spatial program exceeds the {state.MaxSteps}-step limit.";
            return false;
        }
        reason = string.Empty;
        return true;
    }
    private static bool TryParseInputKind(string? name, out InputKind kind) {
        kind = InputKind.SamplePosition;

        switch (name) {
            case "sample.position": kind = InputKind.SamplePosition; return true;
            case "sample.localPosition": kind = InputKind.SampleLocalPosition; return true;
            case "sample.cellId": kind = InputKind.SampleCellId; return true;
            case "sample.rank": kind = InputKind.SampleRank; return true;
            case "sample.seed": kind = InputKind.SampleSeed; return true;
            case "surface.position": kind = InputKind.SurfacePosition; return true;
            case "surface.layerPosition": kind = InputKind.SurfaceLayerPosition; return true;
            case "surface.normal": kind = InputKind.SurfaceNormal; return true;
            case "surface.up": kind = InputKind.SurfaceUp; return true;
            case "surface.slope": kind = InputKind.SurfaceSlope; return true;
            case "surface.altitude": kind = InputKind.SurfaceAltitude; return true;
            case "surface.curvature": kind = InputKind.SurfaceCurvature; return true;
            case "surface.depth": kind = InputKind.SurfaceDepth; return true;
            case "surface.material": kind = InputKind.SurfaceMaterial; return true;
            case "surface.footprint": kind = InputKind.SurfaceFootprint; return true;
            default: return false;
        }
    }
    private static bool TryParseComponent(string? selector, out byte lane) {
        lane = 0;
        if (string.IsNullOrEmpty(value: selector)) {
            return false;
        }
        switch (selector) {
            case "0" or "x" or "r": lane = 0; return true;
            case "1" or "y" or "g": lane = 1; return true;
            case "2" or "z" or "b": lane = 2; return true;
            case "3" or "w" or "a": lane = 3; return true;
            default:
                if (int.TryParse(s: selector, style: NumberStyles.Integer, provider: CultureInfo.InvariantCulture, result: out var index) && (index is >= 0 and <= 3)) {
                    lane = ((byte)index);
                    return true;
                }
                return false;
        }
    }
    private static bool TryMapOp(string name, out OpCode opCode, out int arity) {
        (opCode, arity) = name switch {
            "float2" => (OpCode.Float2, 2),
            "float3" => (OpCode.Float3, 3),
            "float4" => (OpCode.Float4, 4),
            "+" => (OpCode.Add, 2),
            "-" => (OpCode.Sub, 2),
            "*" => (OpCode.Mul, 2),
            "/" => (OpCode.Div, 2),
            "mod" or "%" => (OpCode.Mod, 2),
            "min" => (OpCode.Min, 2),
            "max" => (OpCode.Max, 2),
            "step" => (OpCode.Step, 2),
            "pow" => (OpCode.Pow, 2),
            "atan2" => (OpCode.Atan2, 2),
            "<" => (OpCode.Lt, 2),
            "<=" => (OpCode.Le, 2),
            ">" => (OpCode.Gt, 2),
            ">=" => (OpCode.Ge, 2),
            "==" => (OpCode.Eq, 2),
            "!=" => (OpCode.Ne, 2),
            "dot" => (OpCode.Dot, 2),
            "cross" => (OpCode.Cross, 2),
            "xor" => (OpCode.Xor, 2),
            "lattice" => (OpCode.Lattice, 2),
            "negate" => (OpCode.Neg, 1),
            "abs" => (OpCode.Abs, 1),
            "floor" => (OpCode.Floor, 1),
            "ceil" => (OpCode.Ceil, 1),
            "round" => (OpCode.Round, 1),
            "fraction" => (OpCode.Fraction, 1),
            "saturate" => (OpCode.Saturate, 1),
            "sqrt" => (OpCode.Sqrt, 1),
            "sin" => (OpCode.Sin, 1),
            "cos" => (OpCode.Cos, 1),
            "tan" => (OpCode.Tan, 1),
            "asin" => (OpCode.Asin, 1),
            "acos" => (OpCode.Acos, 1),
            "atan" => (OpCode.Atan, 1),
            "exp" => (OpCode.Exp, 1),
            "exp2" => (OpCode.Exp2, 1),
            "log2" => (OpCode.Log2, 1),
            "length" => (OpCode.Length, 1),
            "normalize" => (OpCode.Normalize, 1),
            "select" => (OpCode.Select, 3),
            "clamp" => (OpCode.Clamp, 3),
            "mix" => (OpCode.Mix, 3),
            "smoothstep" => (OpCode.Smoothstep, 3),
            _ => (OpCode.Literal, -1),
        };
        return (arity >= 0);
    }
    private static FixedVal FromVector3(FixedVector3 value) => FixedVal.Vec3(x: value.X, y: value.Y, z: value.Z);
    private static FixedVal ReadInput(InputKind input, in FixedSpatialContext context) => input switch {
        InputKind.SamplePosition => FromVector3(value: context.Position),
        InputKind.SampleLocalPosition => FromVector3(value: context.LocalPosition),
        InputKind.SampleCellId => new FixedVal {
            X = FixedQ4816.FromInteger(value: unchecked((uint)(context.CellId ^ (context.CellId >> 32)))),
            UX = unchecked((uint)context.CellId),
            UY = unchecked((uint)(context.CellId >> 32)),
            UZ = context.Seed,
            Width = 1,
            IsUInt = true,
        },
        InputKind.SampleRank => FixedVal.Scalar(x: context.Rank),
        InputKind.SampleSeed => FixedVal.FromUInt(u: context.Seed),
        InputKind.SurfacePosition => FromVector3(value: (context.HasSurface ? context.Position : FixedVector3.Zero)),
        InputKind.SurfaceLayerPosition => FromVector3(value: (context.HasSurface ? context.LocalPosition : FixedVector3.Zero)),
        InputKind.SurfaceNormal => FromVector3(value: (context.HasSurface ? context.Normal : FixedVector3.UnitY)),
        InputKind.SurfaceUp => FromVector3(value: context.Up),
        InputKind.SurfaceSlope => FixedVal.Scalar(x: context.Slope),
        InputKind.SurfaceAltitude => FixedVal.Scalar(x: context.Altitude),
        InputKind.SurfaceCurvature => FixedVal.Scalar(x: context.Curvature),
        InputKind.SurfaceDepth => FixedVal.Scalar(x: context.Depth),
        InputKind.SurfaceMaterial => FixedVal.Scalar(x: FixedQ4816.FromInteger(value: context.Material)),
        InputKind.SurfaceFootprint => FixedVal.Scalar(x: FixedQ4816.Zero),
        _ => FixedVal.Scalar(x: FixedQ4816.Zero),
    };
    private static FixedVal SampleField((string? Field, string Column) field, FixedVector3 point, ISpatialFieldReader? fields) =>
        (((fields is not null) && fields.TrySample(fieldRowName: field.Column, regionName: field.Field, value: out var val, worldPosition: point))
            ? FixedVal.Scalar(x: val)
            : FixedVal.Scalar(x: FixedQ4816.Zero));
    private static FixedVal EvalHash01(ReadOnlySpan<FixedVal> regs, int arg0, int arg1, int arg2) {
        if (arg1 < 0) {
            var v = regs[arg0];

            if ((v.Width == 1) && v.IsUInt) {
                return FixedVal.Scalar(x: Pcg3dLatticeNoise.Hash01(x: v.UX, y: v.UY, z: v.UZ));
            }
            var x = (v.IsUInt ? v.UX : unchecked((uint)(FixedQ4816.Floor(value: v.X).Value >> FixedQ4816.FractionBitCount)));
            var y = ((v.Width >= 2) ? unchecked((uint)(FixedQ4816.Floor(value: v.Y).Value >> FixedQ4816.FractionBitCount)) : 0u);
            var z = ((v.Width >= 3) ? unchecked((uint)(FixedQ4816.Floor(value: v.Z).Value >> FixedQ4816.FractionBitCount)) : 0u);

            return FixedVal.Scalar(x: Pcg3dLatticeNoise.Hash01(x: x, y: y, z: z));
        }

        return FixedVal.Scalar(x: Pcg3dLatticeNoise.Hash01(
            x: regs[arg0].ToUIntScalar(),
            y: regs[arg1].ToUIntScalar(),
            z: regs[arg2].ToUIntScalar()
        ));
    }
    private static bool Equal(in FixedVal a, in FixedVal b) {
        var width = Math.Max(val1: a.Width, val2: b.Width);

        for (var i = 0; (i < width); i++) {
            var la = ((a.Width == 1) ? a.X : a.Lane(index: i));
            var lb = ((b.Width == 1) ? b.X : b.Lane(index: i));

            if (la != lb) {
                return false;
            }
        }

        return true;
    }
    private static FixedVal BinaryLane(in FixedVal a, in FixedVal b, OpCode op) {
        var width = Math.Max(val1: a.Width, val2: b.Width);
        FixedVal result = default;

        result.Width = width;

        for (var i = 0; (i < width); i++) {
            var la = ((a.Width == 1) ? a.X : a.Lane(index: i));
            var lb = ((b.Width == 1) ? b.X : b.Lane(index: i));
            var v = op switch {
                OpCode.Add => (la + lb),
                OpCode.Sub => (la - lb),
                OpCode.Mul => (la * lb),
                OpCode.Div => ((lb.Value == 0L) ? FixedQ4816.Zero : (la / lb)),
                OpCode.Mod => ((lb.Value == 0L) ? FixedQ4816.Zero : (la - (lb * FixedQ4816.Floor(value: (la / lb))))),
                OpCode.Min => FixedQ4816.Min(x: la, y: lb),
                OpCode.Max => FixedQ4816.Max(x: la, y: lb),
                OpCode.Step => ((lb >= la) ? FixedQ4816.One : FixedQ4816.Zero),
                OpCode.Pow => FixedQ4816.Pow(x: la, y: lb),
                _ => FixedQ4816.Zero,
            };

            result.SetLane(index: i, value: v);
        }

        return result;
    }
    private static FixedVal UnaryLane(in FixedVal a, OpCode op) {
        FixedVal result = default;

        result.Width = a.Width;

        for (var i = 0; (i < a.Width); i++) {
            var x = a.Lane(index: i);
            var v = op switch {
                OpCode.Neg => (-x),
                OpCode.Abs => FixedQ4816.Abs(value: x),
                OpCode.Floor => FixedQ4816.Floor(value: x),
                OpCode.Ceil => FixedQ4816.Ceiling(value: x),
                OpCode.Round => FixedQ4816.Round(value: x),
                OpCode.Fraction => (x - FixedQ4816.Floor(value: x)),
                OpCode.Saturate => FixedQ4816.Clamp(value: x, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One),
                OpCode.Sqrt => FixedQ4816.Sqrt(value: x),
                OpCode.Sin => FixedQ4816.Sin(angle: x),
                OpCode.Cos => FixedQ4816.Cos(angle: x),
                OpCode.Tan => TanSafe(angle: x),
                OpCode.Asin => AsinFixed(value: x),
                OpCode.Acos => AcosFixed(value: x),
                OpCode.Atan => FixedQ4816.Atan2(y: x, x: FixedQ4816.One),
                OpCode.Exp => FixedQ4816.Exp2(value: (x * Log2E)),
                OpCode.Exp2 => FixedQ4816.Exp2(value: x),
                OpCode.Log2 => FixedQ4816.Log2(value: x),
                _ => FixedQ4816.Zero,
            };

            result.SetLane(index: i, value: v);
        }

        return result;
    }
    private static FixedVal TernaryLane(in FixedVal a, in FixedVal b, in FixedVal c, OpCode op) {
        var width = Math.Max(val1: Math.Max(val1: a.Width, val2: b.Width), val2: c.Width);
        FixedVal result = default;

        result.Width = width;

        for (var i = 0; (i < width); i++) {
            var la = ((a.Width == 1) ? a.X : a.Lane(index: i));
            var lb = ((b.Width == 1) ? b.X : b.Lane(index: i));
            var lc = ((c.Width == 1) ? c.X : c.Lane(index: i));
            var v = op switch {
                OpCode.Clamp => FixedQ4816.Clamp(maximum: lc, minimum: lb, value: la),
                OpCode.Mix => (la + ((lb - la) * lc)),
                OpCode.Smoothstep => SmoothstepFixed(edge0: la, edge1: lb, x: lc),
                _ => FixedQ4816.Zero,
            };

            result.SetLane(index: i, value: v);
        }

        return result;
    }
    private static FixedQ4816 SmoothstepFixed(FixedQ4816 edge0, FixedQ4816 edge1, FixedQ4816 x) {
        var span = (edge1 - edge0);

        if (span <= SmoothstepZeroWidthFallback) {
            return ((x >= edge0) ? FixedQ4816.One : FixedQ4816.Zero);
        }

        var t = FixedQ4816.Clamp(value: ((x - edge0) / span), minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);
        var three = FixedQ4816.FromInteger(value: 3L);
        var two = FixedQ4816.FromInteger(value: 2L);

        return ((t * t) * (three - (two * t)));
    }
    private static FixedQ4816 TanSafe(FixedQ4816 angle) {
        var (sin, cos) = FixedQ4816.SinCos(angle: angle);

        return ((cos.Value == 0L) ? FixedQ4816.Zero : (sin / cos));
    }
    private static FixedQ4816 AsinFixed(FixedQ4816 value) {
        var clamped = FixedQ4816.Clamp(value: value, minimum: -FixedQ4816.One, maximum: FixedQ4816.One);
        var cosine = FixedQ4816.Sqrt(value: FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedQ4816.One - (clamped * clamped))));

        return FixedQ4816.Atan2(x: cosine, y: clamped);
    }
    private static FixedQ4816 AcosFixed(FixedQ4816 value) {
        var clamped = FixedQ4816.Clamp(value: value, minimum: -FixedQ4816.One, maximum: FixedQ4816.One);
        var sine = FixedQ4816.Sqrt(value: FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedQ4816.One - (clamped * clamped))));

        return FixedQ4816.Atan2(x: clamped, y: sine);
    }
    private static FixedQ4816 EvalLength(in FixedVal a) => a.Width switch {
        1 => FixedQ4816.Abs(value: a.X),
        2 => new FixedVector2(X: a.X, Y: a.Y).Length,
        3 => new FixedVector3(X: a.X, Y: a.Y, Z: a.Z).Length,
        4 => FixedQ4816.Sqrt(value: ((((a.X * a.X) + (a.Y * a.Y)) + (a.Z * a.Z)) + (a.W * a.W))),
        _ => FixedQ4816.Zero,
    };
    private static FixedVal EvalNormalize(in FixedVal a) {
        var len = EvalLength(a: in a);

        if (len.Value == 0L) {
            return a;
        }

        FixedVal result = default;

        result.Width = a.Width;

        for (var i = 0; (i < a.Width); i++) {
            result.SetLane(index: i, value: (a.Lane(index: i) / len));
        }

        return result;
    }
}
