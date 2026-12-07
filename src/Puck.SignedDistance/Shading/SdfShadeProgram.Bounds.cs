using Puck.Maths;

namespace Puck.SignedDistance;

public sealed partial class SdfShadeProgram {
    /// <summary>Returns the interval each input of the stage's stamp (<see cref="SdfShadeOps.Inputs"/>) holds whatever the
    /// surface: a unit direction (the normals, the ray, a light's direction) every lane in <c>[-1, 1]</c>, every other input
    /// the entire line.</summary>
    /// <returns>A new array, four lanes an input in table order, for a caller to narrow (a material's own values,
    /// <see cref="SdfShadeGloss.Of"/>) before <see cref="Bound"/> reads it.</returns>
    public static FixedInterval[] InputDomains() {
        var domains = new FixedInterval[SdfShadeOps.Inputs.Count * 4];

        Array.Fill(array: domains, value: FixedInterval.Entire);
        for (var input = 0; (input < SdfShadeOps.Inputs.Count); input++) {
            if (SdfShadeOps.Inputs[input].Name is "surface.normal" or "surface.geometricNormal" or "surface.rayDirection" or "light.direction") {
                domains.AsSpan(start: (input * 4), length: 3).Fill(value: SdfShadeIntervals.SignedUnit);
            }
        }
        return domains;
    }
    /// <summary>Returns the index of a stamp input in <see cref="SdfShadeOps.Inputs"/>.</summary>
    /// <param name="name">The input's name, such as <c>material.roughness</c>.</param>
    /// <returns>The index.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> names no input.</exception>
    public static int InputIndex(string name) {
        for (var input = 0; (input < SdfShadeOps.Inputs.Count); input++) {
            if (SdfShadeOps.Inputs[input].Name == name) { return input; }
        }
        throw new ArgumentException(message: $"'{name}' is no shade input.", paramName: nameof(name));
    }

    /// <summary>Bounds every value one phase of the program computes over intervals: the interval lowering of its
    /// straight form (<see cref="Straight"/>), each op taking its rule from the one table (<see cref="SdfShadeIntervals"/>),
    /// a constant the exact value of its binary32 bits, a parameter the program's own value or the entire line, an input
    /// what <paramref name="inputs"/> holds, and a lattice row's sample the entire line.</summary>
    /// <param name="phase">The phase.</param>
    /// <param name="inputs">Each input's lanes, four an entry of <see cref="SdfShadeOps.Inputs"/> in its order
    /// (<see cref="InputDomains"/>).</param>
    /// <param name="parameters"><see langword="true"/> to read the program's runtime parameter values
    /// (<see cref="ParameterWords"/>), <see langword="false"/> to bound over every value a parameter may take.</param>
    /// <returns>Four lanes a value of the phase, at its index in <see cref="SdfShadeStraight.Phases"/>, which an output's
    /// binding (<see cref="SdfShadeStraight.Outputs"/>) names. Each holds the real value of the program's arithmetic
    /// wherever that is finite; a binary32 result differs from it by its rounding, and a non-finite one is the stage's to
    /// replace.</returns>
    /// <exception cref="ArgumentException"><paramref name="inputs"/> holds fewer than four lanes an input.</exception>
    public FixedInterval[] Bound(SdfShadePhase phase, ReadOnlySpan<FixedInterval> inputs, bool parameters) {
        if (inputs.Length < (SdfShadeOps.Inputs.Count * 4)) {
            throw new ArgumentException(message: "The inputs hold four lanes an input of the stamp.", paramName: nameof(inputs));
        }
        var values = Straight.Phases[(int)phase];
        var regs = new FixedInterval[values.Count * 4];

        for (var index = 0; (index < values.Count); index++) {
            var value = values[index];
            var at = (index * 4);
            var width = SdfShadeOps.Width(type: value.Result.Type);
            var words = SdfShadeOps.IsUInt(type: value.Result.Type);

            switch (value.Op) {
                case SdfShadeOp.Constant:
                    for (var lane = 0; (lane < width); lane++) { regs[at + lane] = Leaf(word: m_words[(((int)value.Immediate) * 4) + lane], words: words); }
                    break;
                case SdfShadeOp.Parameter:
                    for (var lane = 0; (lane < width); lane++) {
                        regs[at + lane] = (parameters ? Leaf(word: m_parameters[(((int)value.Immediate) * 4) + lane], words: words) : FixedInterval.Entire);
                    }
                    break;
                case SdfShadeOp.Input:
                    inputs.Slice(start: (((int)value.Immediate) * 4), length: 4).CopyTo(destination: regs.AsSpan(start: at, length: 4));
                    break;
                case SdfShadeOp.Field:
                    regs.AsSpan(start: at, length: 4).Fill(value: FixedInterval.Entire);
                    break;
                default:
                    SdfShadeIntervals.Bound(step: StepOf(value: value), index: index, registers: regs);
                    break;
            }
        }
        return regs;
    }
    // An unsigned word is a point of its raw bits, as the spatial tier holds one; a float the exact value of its bits,
    // as the GPU reads them.
    private static FixedInterval Leaf(uint word, bool words) => (words
        ? FixedInterval.FromPoint(value: FixedQ4816.FromRawBits(value: word))
        : FixedInterval.Enclosing(value: BitConverter.UInt32BitsToSingle(value: word)));
    private static SdfShadeStep StepOf(SdfShadeInstruction value) {
        var operands = value.Operands;

        int At(int operand) => ((operand < operands.Count) ? operands[operand].Index : 0);
        byte Width(int operand) => (byte)((operand < operands.Count) ? SdfShadeOps.Width(type: operands[operand].Type) : 0);

        return new SdfShadeStep(value.Op, (byte)SdfShadeOps.Width(type: value.Result.Type), At(0), At(1), At(2), At(3), Width(0), Width(1), Width(2),
            value.Immediate, ((operands.Count > 0) && SdfShadeOps.IsUInt(type: operands[0].Type)));
    }
    // The greatest value any lane of an operand can take, rounded up to binary32; infinite when a lane is unbounded.
    private static float UpperOf(FixedInterval[] regs, SdfShadeOperand operand) {
        var upper = float.NegativeInfinity;

        for (var lane = 0; (lane < SdfShadeOps.Width(type: operand.Type)); lane++) {
            var bound = regs[(operand.Index * 4) + lane];

            upper = (bound.IsUnbounded ? float.PositiveInfinity : MathF.Max(x: upper, y: SdfShadeGloss.Above(value: bound.Upper)));
        }
        return upper;
    }
    // The shadow demand: the most wrap and normal tilt the surface phase can write and whether a light response reaches
    // past the terminator, over every row and parameter value, since one program's demand serves each material wearing it.
    private SdfShadeDemand DemandOf() {
        var surface = Bound(inputs: InputDomains(), parameters: false, phase: SdfShadePhase.Surface);
        var phase = Straight.Phases[(int)SdfShadePhase.Surface];
        var normal = InputIndex(name: "surface.normal");
        var wrap = 0f;
        var tilt = 0f;
        var everySide = false;
        FixedInterval[]? light = null;

        foreach (var output in Straight.Outputs) {
            if ((output.Phase == SdfShadePhase.Surface) && (output.Name == "wrap")) {
                wrap = Math.Clamp(UpperOf(regs: surface, operand: output.Value), 0f, 1f);
            }
            if ((output.Phase == SdfShadePhase.Surface) && (output.Name == "normal")) {
                var value = phase[output.Value.Index];

                if (ReadsInput(value: value, input: normal)) { } else if ((value.Op == SdfShadeOp.Tilt) && ReadsInput(value: phase[value.Operands[0].Index], input: normal)) {
                    tilt = Math.Clamp(UpperOf(regs: surface, operand: value.Operands[2]), 0f, MathF.PI);
                } else { everySide = true; }
            }
            // An arbitrary authored diffuse response is not proved to vanish behind the base terminator.
            if ((output.Phase == SdfShadePhase.Light) && (output.Name is "diffuse" or "rim" or "specular")) {
                light ??= Bound(inputs: InputDomains(), parameters: false, phase: SdfShadePhase.Light);
                everySide |= (UpperOf(regs: light, operand: output.Value) > 0f);
            }
        }
        return new(EverySide: everySide, MaxTiltRadians: tilt, MaxWrap: wrap);

        static bool ReadsInput(SdfShadeInstruction value, int input) => ((value.Op == SdfShadeOp.Input) && (value.Immediate == (uint)input));
    }
}

/// <summary>The glossiest point a material's surface can take before views runs its shade program: the least roughness
/// and the greatest specular, metal and coat its row and its program's surface phase can produce. The passes that decide
/// before views how glossy a pixel is (the reflection pass, which picks the pixels that trace a mirror ray, and the rate
/// survey, which keeps a narrow lobe at full rate) read it in place of the row's own values, and views, which knows the
/// roughness the program wrote, takes the traced reflection in the ratio of the two lobes. A material's row 23 carries it
/// (<see cref="SdfAppearance"/>); a view or a world default that binds the material another program carries its own
/// table.</summary>
/// <remarks>
/// <para>The envelope is the program's, not the pixel's: a row whose program can write a mirror anywhere traces at the
/// mirror's lobe everywhere, so a wet film beside a pool takes a reflection traced as sharp as the pool's, and a dry
/// pixel of a row that can be wet still traces a ray its views share then scales to nothing.</para>
/// <para>The bound holds the real value of the program's arithmetic over every input the surface phase reads, its
/// parameters at their values; the stage replaces a non-finite output by the row's own value, which the envelope
/// therefore always includes, and clamps the rest to the output's range. A binary32 rounding past the bound moves no
/// decision either pass makes from it, and views never takes more than the traced share.</para>
/// </remarks>
/// <param name="Roughness">The least roughness.</param>
/// <param name="Specular">The greatest specular reflectance.</param>
/// <param name="Metal">The greatest metalness.</param>
/// <param name="Coat">The greatest clearcoat.</param>
public readonly record struct SdfShadeGloss(float Roughness, float Specular, float Metal, float Coat) {
    /// <summary>Returns the glossiest point a material's surface can take wearing a program: the row's own values where the
    /// program writes none of them (or where none is worn), else each value the program's surface phase can write, over
    /// the material's row values and the program's parameter values, joined with the row's own.</summary>
    /// <param name="material">The material, whose row the stage loads.</param>
    /// <param name="program">The program the material wears, or <see langword="null"/> for none.</param>
    /// <returns>The envelope.</returns>
    public static SdfShadeGloss Of(in SdfMaterial material, SdfShadeProgram? program) {
        var row = new SdfShadeGloss(Coat: material.Coat, Metal: material.Metal, Roughness: material.Roughness, Specular: material.Specular);

        if ((program is null) || !program.Authors(phase: SdfShadePhase.Surface)) { return row; }
        var outputs = program.Straight.Outputs;
        var bound = (FixedInterval[]?)null;
        var gloss = row;

        foreach (var output in outputs) {
            if ((output.Phase != SdfShadePhase.Surface) || (output.Name is not ("roughness" or "specular" or "metal" or "coat"))) { continue; }
            bound ??= program.Bound(inputs: InputsOf(material: in material), parameters: true, phase: SdfShadePhase.Surface);
            var value = bound[output.Value.Index * 4];

            // The stage clamps roughness, metal and coat to [0, 1] and specular to [0, float.MaxValue] (sdfShadeUnit,
            // sdfShadeColor), so an unbounded side lands on the range's end.
            gloss = output.Name switch {
                "roughness" => (gloss with { Roughness = MathF.Min(x: gloss.Roughness, y: (value.IsUnbounded ? 0f : Math.Clamp(Below(value: value.Lower), 0f, 1f))) }),
                "specular" => (gloss with { Specular = MathF.Max(x: gloss.Specular, y: (value.IsUnbounded ? float.MaxValue : MathF.Max(x: Above(value: value.Upper), y: 0f))) }),
                "metal" => (gloss with { Metal = MathF.Max(x: gloss.Metal, y: (value.IsUnbounded ? 1f : Math.Clamp(Above(value: value.Upper), 0f, 1f))) }),
                _ => (gloss with { Coat = MathF.Max(x: gloss.Coat, y: (value.IsUnbounded ? 1f : Math.Clamp(Above(value: value.Upper), 0f, 1f))) }),
            };
        }
        return gloss;
    }
    /// <summary>Returns the least binary32 value at least a fixed-point value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value rounded up to binary32.</returns>
    internal static float Above(FixedQ4816 value) {
        var rounded = (float)value;

        return (((double)rounded < (double)value) ? MathF.BitIncrement(x: rounded) : rounded);
    }
    private static float Below(FixedQ4816 value) {
        var rounded = (float)value;

        return (((double)rounded > (double)value) ? MathF.BitDecrement(x: rounded) : rounded);
    }
    // The stamp's inputs as the views stage fills them for the material: its row's own values for the material members
    // (its albedo only where no paint draws on it first), the rest whatever the surface.
    private static FixedInterval[] InputsOf(in SdfMaterial material) {
        var inputs = SdfShadeProgram.InputDomains();

        void Set(string name, float value) => inputs[SdfShadeProgram.InputIndex(name: name) * 4] = FixedInterval.Enclosing(value: value);
        void Set3(string name, System.Numerics.Vector3 value) {
            var at = (SdfShadeProgram.InputIndex(name: name) * 4);

            inputs[at] = FixedInterval.Enclosing(value: value.X);
            inputs[at + 1] = FixedInterval.Enclosing(value: value.Y);
            inputs[at + 2] = FixedInterval.Enclosing(value: value.Z);
        }
        Set(name: "material.roughness", value: material.Roughness);
        Set(name: "material.metal", value: material.Metal);
        Set(name: "material.specular", value: material.Specular);
        Set(name: "material.coat", value: material.Coat);
        Set(name: "material.sheen", value: material.Sheen);
        Set(name: "material.wrap", value: material.Wrap);
        Set(name: "material.emissive", value: material.Emissive);
        Set3(name: "material.fill", value: material.Fill);
        if (material.Paints is not { Count: > 0 }) { Set3(name: "material.albedo", value: material.Albedo); }
        return inputs;
    }
}

/// <summary>The glossiest point (<see cref="SdfShadeGloss"/>) each material of a palette can take wearing one program
/// apiece, as one binding of the palette gives them: a material row's own (<see cref="SdfAppearance.Gloss"/>), a world
/// default's under every material without a program of its own (<see cref="SdfAppearance.GlossUnder"/>), or a view's.
/// Immutable; its <see cref="Signature"/> is what a pass that reads the envelopes signs with.</summary>
public sealed class SdfShadeGlossTable {
    private readonly SdfShadeGloss[] m_materials;

    /// <summary>Initializes a new instance of the <see cref="SdfShadeGlossTable"/> class, bounding each material under the
    /// program it wears.</summary>
    /// <param name="materials">The palette, in material order.</param>
    /// <param name="programOf">The program the material at an index wears, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> or <paramref name="programOf"/> is
    /// <see langword="null"/>.</exception>
    public SdfShadeGlossTable(IReadOnlyList<SdfMaterial> materials, Func<int, SdfShadeProgram?> programOf) {
        ArgumentNullException.ThrowIfNull(argument: materials);
        ArgumentNullException.ThrowIfNull(argument: programOf);
        m_materials = new SdfShadeGloss[materials.Count];
        var hash = ProbeHash.Create();

        for (var index = 0; (index < m_materials.Length); index++) {
            var gloss = SdfShadeGloss.Of(material: materials[index], program: programOf(arg: index));

            m_materials[index] = gloss;
            hash.AddBits(value: new System.Numerics.Vector4(gloss.Roughness, gloss.Specular, gloss.Metal, gloss.Coat));
        }
        Materials = Array.AsReadOnly(array: m_materials);
        Signature = hash.Value;
    }

    /// <summary>Gets each material's envelope, in material order.</summary>
    public IReadOnlyList<SdfShadeGloss> Materials { get; }
    /// <summary>Gets the hash of every envelope in material order.</summary>
    public ulong Signature { get; }

    /// <summary>Writes each material's envelope as one vector (<see cref="WriteVector"/>).</summary>
    /// <param name="destination">The words, four a material.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> holds fewer than four words a material.</exception>
    public void Write(Span<uint> destination) {
        if (destination.Length < (m_materials.Length * 4)) {
            throw new ArgumentException(message: "A gloss table is four words a material.", paramName: nameof(destination));
        }
        for (var index = 0; (index < m_materials.Length); index++) {
            WriteVector(destination: destination.Slice(start: (index * 4), length: 4), gloss: m_materials[index]);
        }
    }
    /// <summary>Writes one envelope as the four words of a vector, the layout the kernels read it in
    /// (<c>sdfMaterialEnvelope</c> in <c>shade/sdf-material.hlsli</c>): the least roughness, then the greatest specular,
    /// metal and coat, as float bits.</summary>
    /// <param name="destination">The four words.</param>
    /// <param name="gloss">The envelope.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> holds fewer than four words.</exception>
    public static void WriteVector(Span<uint> destination, SdfShadeGloss gloss) {
        if (destination.Length < 4) { throw new ArgumentException(message: "An envelope is four words.", paramName: nameof(destination)); }
        destination[0] = BitConverter.SingleToUInt32Bits(value: gloss.Roughness);
        destination[1] = BitConverter.SingleToUInt32Bits(value: gloss.Specular);
        destination[2] = BitConverter.SingleToUInt32Bits(value: gloss.Metal);
        destination[3] = BitConverter.SingleToUInt32Bits(value: gloss.Coat);
    }
}
