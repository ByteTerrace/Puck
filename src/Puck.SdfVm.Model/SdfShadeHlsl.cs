using System.Text;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>Code a binned shade unit can omit for every binding of every arm. Zero assumes nothing.</summary>
[Flags]
public enum SdfShadeVariant {
    /// <summary>Accept every binding and view.</summary>
    Full = 0,
    /// <summary>The pass block selects the final picture.</summary>
    Final = 1,
    /// <summary>No paint can change albedo or coverage.</summary>
    NoPaint = 2,
    /// <summary>No material calls an inset, weathering or flow layer.</summary>
    NoLayers = 4,
    /// <summary>No emissive reads a render lane.</summary>
    NoEmissiveLane = 8,
    /// <summary>The whole light table fits one selection word.</summary>
    Untiled = 16,
}

/// <summary>Generates the shade interpreter (tier 1) and the straight-line kernels that specialize a program set
/// (tier 2) from the same typed op functions, so both tiers evaluate every op through one template.</summary>
public static partial class SdfShadeHlsl {
    /// <summary>The generated include alongside the field ISA.</summary>
    public const string FileName = "sdf-shade.hlsli";

    /// <summary>The readiness bit of the unsplit views kernel: a material's readiness word (material row 33's z, the
    /// default program's <c>shadeDemand.w</c>) carries it when its program's published unit holds that kernel's
    /// specialization, so the interpreter of that kernel leaves the material's pixels to it.</summary>
    public const uint ReadyViews = 1u;
    /// <summary>The readiness bit of the glass shading kernel (<see cref="ReadyViews"/>).</summary>
    public const uint ReadyGlass = 2u;
    /// <summary>The readiness bit of the binned views kernel (<see cref="ReadyViews"/>).</summary>
    public const uint ReadyViewsBinned = 4u;
    /// <summary>The readiness bit of the particle kernel: an emitter's binding carries it when its program's published
    /// unit holds that kernel's specialization, so the particle pass draws its particles with the unit's kernel.</summary>
    public const uint ReadyParticles = 8u;
    /// <summary>Threads per interpreted particle group. Each owns one column of the stamp and register banks.</summary>
    public const uint ParticleInterpreterLanes = 16u;
    /// <summary>The bit of a binned tile's program word that marks a tile holding a pixel the views interpreter owns (a
    /// program no published unit holds, the default's included), which the views filter pass sets and the interpreter's
    /// binned dispatch tests, so the interpreter skips every tile its units and the plain kernel shade whole.</summary>
    public const uint TileInterpreted = (1u << 31);
    /// <summary>The bit of a binned tile's program word that marks a tile holding a pixel no program shades (a miss, or a
    /// material with neither a program of its own nor a default), which the views filter pass sets and the plain kernel's
    /// binned dispatch tests: the plain kernel shades those pixels in every bin, so a tile mixing them with programmed
    /// pixels never runs the interpreter for them.</summary>
    public const uint TilePlain = (1u << 30);
    /// <summary>The bit of a binned views job's pushed index, above its bin's, that has the plain kernel shade every pixel
    /// of a shaded bin's tiles rather than only the pixels no program shades (<c>SDF_SHADE_OWNS_ALL</c>,
    /// sdf-pixel-entry.hlsli): a recording whose plan priced fewer programs than the residency's tier, which shades every
    /// pixel of a program it never priced plainly that frame.</summary>
    public const uint OwnsAllBit = 8u;
    /// <summary>The first bit of a binned job's pushed index that names the owner whose tiles it shades, plus one
    /// (<c>SdfWorldPackage.ShadeOwners</c>), in <see cref="OwnerBits"/> bits: zero for a job over its whole bin's tile
    /// list. <c>SDF_SHADE_OWNER_SHIFT</c> in the generated include.</summary>
    public const int OwnerShift = 4;
    /// <summary>The bits of a binned job's owner field (<see cref="OwnerShift"/>).</summary>
    public const int OwnerBits = 6;
    /// <summary>The first bit of a binned job's pushed index that holds its first entry in its range: its bin's tile list,
    /// or its owner's range of the owner list. <c>SDF_SHADE_ENTRY_SHIFT</c> in the generated include.</summary>
    public const int EntryShift = (OwnerShift + OwnerBits);
    /// <summary>Returns the owner a unit's tiles are listed under: the one tile bit its programs' identities mark
    /// (<see cref="TileBit"/>), or -1 when they mark several, whose jobs then walk their whole bin.</summary>
    /// <param name="identities">The unit's programs' identity words.</param>
    /// <returns>The owner's bit, or -1.</returns>
    public static int OwnerOf(IEnumerable<uint> identities) {
        var mask = 0u;

        foreach (var identity in identities) { mask |= TileBit(identity: identity); }
        return (System.Numerics.BitOperations.PopCount(value: mask) == 1) ? System.Numerics.BitOperations.TrailingZeroCount(value: mask) : -1;
    }

    /// <summary>Returns the bit of a binned tile's program word that a program sets from its identity's first word: one of
    /// the 30 below <see cref="TilePlain"/>, so two programs may share one and only keep extra groups alive.</summary>
    /// <param name="identity">The first word of the program's identity vector.</param>
    /// <returns>The program's tile bit.</returns>
    public static uint TileBit(uint identity) => (1u << (int)(identity % 30u));

    /// <summary>Generates declarations, the slice reader, shared typed op bodies and the interpreter. A kernel that
    /// defines <c>SDF_SHADE_EMPTY</c> before including it (the plain views and glass kernels) compiles with no
    /// interpreter and no program state: every binding folds to none.</summary>
    /// <returns>The include's text.</returns>
    public static string Generate() => GenerateCore(programs: null);

    /// <summary>Generates the include a specialized kernel compiles in place of <see cref="Generate"/>: the same
    /// declarations and op functions, then each program of <paramref name="programs"/> as straight-line phases selected by
    /// its identity, and no interpreter. A binding naming a program outside the set binds none (<c>sdfShadeBinding</c>),
    /// so its material shades as one with no program: a frame whose active programs the set holds only in part records
    /// with it while the set that holds them all compiles.</summary>
    /// <param name="programs">The admitted programs; duplicates by identity are ignored and order is canonical.</param>
    /// <param name="variant">The omissions proved for this unit.</param>
    /// <returns>The include's text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    public static string Specialize(IEnumerable<SdfShadeProgram> programs, SdfShadeVariant variant = SdfShadeVariant.Full) {
        ArgumentNullException.ThrowIfNull(programs);

        return GenerateCore(programs: Canonical(programs: programs), variant: variant);
    }
    /// <summary>Returns a program set in its canonical order: one program per identity, ordered by identity.</summary>
    /// <param name="programs">The programs.</param>
    /// <returns>The canonical set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    public static SdfShadeProgram[] Canonical(IEnumerable<SdfShadeProgram> programs) {
        ArgumentNullException.ThrowIfNull(programs);

        return [.. programs.DistinctBy(keySelector: static p => p.Identity).OrderBy(keySelector: static p => p.Identity, comparer: StringComparer.Ordinal)];
    }

    private static string GenerateCore(SdfShadeProgram[]? programs, SdfShadeVariant variant = SdfShadeVariant.Full) {
        var text = new StringBuilder(value: "// Generated by SdfShadeHlsl. Regenerate with puck shaders generate.\n#ifndef SDF_SHADE_HLSLI\n#define SDF_SHADE_HLSLI\n");

        if (programs is { Length: 0 }) {
            text.Append("#define SDF_SHADE_EMPTY\n");
            programs = null;
        }
        if ((variant & SdfShadeVariant.Final) != 0) { text.Append("#define SDF_SHADE_FINAL\n"); }
        if ((variant & SdfShadeVariant.NoPaint) != 0) { text.Append("#define SDF_SHADE_NO_PAINT\n"); }
        if ((variant & SdfShadeVariant.NoLayers) != 0) { text.Append("#define SDF_SHADE_NO_LAYERS\n"); }
        if ((variant & SdfShadeVariant.NoEmissiveLane) != 0) { text.Append("#define SDF_SHADE_NO_EMISSIVE_LANE\n"); }
        if ((variant & SdfShadeVariant.Untiled) != 0) { text.Append("#define SDF_SHADE_UNTILED\n"); }
        text.Append(value: "// Op semantics and helper content: ").Append(value: SdfShadeOps.Fingerprint).Append(value: '\n');
        text.Append(value: "#define SDF_SHADE_MAX_REGISTERS ").Append(value: SdfShadeProgram.MaxRegisters).Append(value: "u\n");
        text.Append(value: "#define SDF_SHADE_MAX_OPS ").Append(value: SdfShadeProgram.MaxOps).Append(value: "u\n");
        text.Append("#define SDF_SHADE_MAX_PHASE_WORK ").Append(SdfShadeProgram.MaxPhaseWork).Append("u\n");
        // The straight-line arms the include holds: zero for the interpreter, which shades every bound program.
        text.Append("#define SDF_SHADE_ARMS ").Append((programs?.Length ?? 0)).Append("u\n");
        // How a shading walk repeats its body for each side of the light list (SdfLightSidesDirectional): unrolled, so each
        // copy drops the other side's state, except around the interpreter, which a second copy would double for no
        // registers it does not already spill.
        text.Append(value: "#if defined(SDF_SHADE_EMPTY) || (SDF_SHADE_ARMS != 0u)\n#define SDF_SHADE_LIGHT_SIDES [unroll]\n#else\n#define SDF_SHADE_LIGHT_SIDES [loop]\n#endif\n");
        // A binned tile's program word (the views filter pass writes it): one bit a program from its identity, below the
        // two top bits, which mark a tile holding a pixel the interpreter owns and one no program shades, so the
        // interpreter's and the plain kernel's dispatches skip every other tile of the shaded bins.
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_TILE_INTERPRETED {TileInterpreted}u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_TILE_PLAIN {TilePlain}u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_TILE_PROGRAMS {~(TileInterpreted | TilePlain)}u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_OWNS_ALL {OwnsAllBit}u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_OWNER_SHIFT {OwnerShift}u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_OWNER_FIELD {(1u << OwnerBits) - 1u}u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_ENTRY_SHIFT {EntryShift}u\n");
        if (programs is { Length: > 0 }) {
            uint mask = 0;
            foreach (var program in programs) {
                mask |= TileBit(identity: program.Words[SdfShadeProgram.IdentityVector * 4]);
            }
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_TILE_MASK {mask}u\n");
        }
        text.Append("#define SDF_SHADE_IDENTITY_VECTOR ").Append(SdfShadeProgram.IdentityVector).Append("u\n");
        text.Append("#define SDF_SHADE_READY_VIEWS ").Append(ReadyViews).Append("u\n");
        text.Append("#define SDF_SHADE_READY_GLASS ").Append(ReadyGlass).Append("u\n");
        text.Append("#define SDF_SHADE_READY_VIEWS_BINNED ").Append(ReadyViewsBinned).Append("u\n");
        text.Append("#define SDF_SHADE_READY_PARTICLES ").Append(ReadyParticles).Append("u\n");
        text.Append("#define SDF_SHADE_READ_PAINT ").Append((uint)SdfShadeReads.PaintCoverage).Append("u\n");
        text.Append("#define SDF_SHADE_READ_PROBE_SHARE ").Append((uint)SdfShadeReads.ProbeShare).Append("u\n");
        text.Append("#define SDF_SHADE_READ_EDGES ").Append((uint)SdfShadeReads.Edges).Append("u\n");
        text.Append("#define SDF_SHADE_READ_SHELTERED ").Append((uint)SdfShadeReads.Sheltered).Append("u\n");
        text.Append("#define SDF_SHADE_PHASES ").Append(SdfShadeProgram.PhaseCount).Append("u\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#define SDF_SHADE_EDGE_FAR {SdfShadeOps.EdgeFar:0.0}\n");

        foreach (var op in SdfShadeOps.Table) { text.Append(value: "#define SDF_SHADE_").Append(value: op.Op.ToString().ToUpperInvariant()).Append(value: ' ').Append(value: ((uint)op.Op)).Append(value: "u\n"); }
        // The stamp: the inputs, then its frame (its layer rotation and draw direction, which the frame operations read),
        // held outside the stamp struct, since a stamp passed by value copies its members at every call: a thread holds
        // one stamp at a time (sdfShadeStamp clears it), read and written through sdfShadeStampRead and
        // sdfShadeStampWrite. The interpreter indexes it by an operand, so for it the stamp is one thread-private array,
        // which the driver answers from memory. A straight-line arm indexes it by constants alone, so for it every entry
        // is a variable of its own behind a switch the constant index folds: an entry it never reads is dead, and the rest
        // stay in registers. As one array, NVIDIA's Direct3D 12 compiler kept the arm's stamp in local memory, zeroed and
        // filled every shaded pixel, where its Vulkan compiler promoted it.
        text.Append(value: "#define SDF_SHADE_INPUTS ").Append(value: SdfShadeOps.Inputs.Count).Append(value: "u\n");
        text.Append(value: "#define SDF_SHADE_FRAME SDF_SHADE_INPUTS\n");
        var stampEntries = (SdfShadeOps.Inputs.Count + 4);
        if (programs is null) {
            // A particle can read its own inputs, the clock and the world lanes. Number just
            // those inputs in its group bank. Every lane owns a column, so the writes need no
            // barriers and remain independent when particles end their streaks at different times.
            var particleInputs = SdfShadeOps.Inputs.Select((input, index) => (input, index))
                .Where(static item => item.input.Phase == SdfShadePhase.Particle || SdfShadeOps.ReadsAnywhere(item.input.Name))
                .ToArray();

            text.Append(value: "#if defined(SDF_SHADE_PARTICLE) && !defined(SDF_SHADE_EMPTY)\n");
            text.Append(value: "#define SDF_SHADE_PARTICLE_LANES ").Append(ParticleInterpreterLanes).Append(value: "u\n");
            text.Append(value: "#define SDF_PARTICLE_STAMP_WORDS ").Append(particleInputs.Length).Append(value: "u\n");
            text.Append(value: "static uint sdfParticleLane;\ngroupshared uint4 sdfParticleStamp[SDF_PARTICLE_STAMP_WORDS * SDF_SHADE_PARTICLE_LANES];\n");
            text.Append(value: "uint sdfParticleStampRow(uint index) {\n    switch (index) {\n");
            for (var row = 0; row < particleInputs.Length; row++) {
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"    case {particleInputs[row].index}u: return {row}u;\n");
            }
            text.Append(value: """
    default: return SDF_PARTICLE_STAMP_WORDS;
    }
}
uint4 sdfShadeStampRead(uint index) {
    uint row = sdfParticleStampRow(index);
    if (row >= SDF_PARTICLE_STAMP_WORDS) { return 0u; }
    return sdfParticleStamp[row * SDF_SHADE_PARTICLE_LANES + sdfParticleLane];
}
void sdfShadeStampWrite(uint index, uint4 value) {
    uint row = sdfParticleStampRow(index);
    if (row < SDF_PARTICLE_STAMP_WORDS) { sdfParticleStamp[row * SDF_SHADE_PARTICLE_LANES + sdfParticleLane] = value; }
}
#else

""");
            text.Append(value: "static uint4 sdfShadeStampInputs[SDF_SHADE_INPUTS + 4u];\n");
            text.Append(value: "uint4 sdfShadeStampRead(uint index) { return sdfShadeStampInputs[index]; }\n");
            text.Append(value: "void sdfShadeStampWrite(uint index, uint4 value) { sdfShadeStampInputs[index] = value; }\n#endif\n");
        } else {
            for (var i = 0; (i < stampEntries); i++) { text.Append(System.Globalization.CultureInfo.InvariantCulture, $"static uint4 sdfShadeStamp{i};\n"); }
            text.Append(value: "uint4 sdfShadeStampRead(uint index) {\nswitch (index) {\n");
            for (var i = 0; (i < stampEntries); i++) { text.Append(System.Globalization.CultureInfo.InvariantCulture, $"case {i}u: return sdfShadeStamp{i};\n"); }
            text.Append(value: "default: return 0u;\n}\n}\n");
            text.Append(value: "void sdfShadeStampWrite(uint index, uint4 value) {\nswitch (index) {\n");
            for (var i = 0; (i < stampEntries); i++) { text.Append(System.Globalization.CultureInfo.InvariantCulture, $"case {i}u: sdfShadeStamp{i} = value; break;\n"); }
            text.Append(value: "default: break;\n}\n}\n");
        }
        text.Append(value: "struct SdfShadeStamp { uint unused; };\n");
        text.Append(value: "float4 sdfShadeStampLayerRotation(SdfShadeStamp stamp) { return asfloat(sdfShadeStampRead(SDF_SHADE_FRAME)); }\n");
        text.Append(value: "float3x3 sdfShadeStampDrawDirection(SdfShadeStamp stamp) { return float3x3(asfloat(sdfShadeStampRead(SDF_SHADE_FRAME + 1u).xyz), asfloat(sdfShadeStampRead(SDF_SHADE_FRAME + 2u).xyz), asfloat(sdfShadeStampRead(SDF_SHADE_FRAME + 3u).xyz)); }\n");
        text.Append(value: "struct SdfShadeOutputs { uint assigned; ");
        for (var i = 0; (i < SdfShadeProgram.OutputCapacity); i++) { text.Append(value: "uint4 o").Append(value: i).Append(value: "; "); }
        // A material's program as the stage holds it: its slice and parameter ranges, and the straight-line arm a
        // specialized kernel selected for it once a pixel (zero for the interpreter, and for none).
        text.Append(value: "};\nstruct SdfShadeBinding { uint4 range; uint arm; bool unstyled; };\n");
        // The light phase's values a specialized arm computes once a pixel for the whole walk, as many as the arm that
        // carries most; the interpreter carries nothing.
        var plans = (programs ?? []).Select(selector: LightPlan.Of).ToArray();
        var carried = plans.Select(selector: static plan => plan.Carried.Length).DefaultIfEmpty(0).Max();

        text.Append(value: "struct SdfShadeCarry { ");
        if (carried == 0) { text.Append(value: "uint unused; "); }
        for (var i = 0; (i < carried); i++) { text.Append(value: "uint4 c").Append(value: i).Append(value: "; "); }
        text.Append(value: "};\n");
        text.Append(value: "uint4 sdfShadeInput(SdfShadeStamp stamp, uint index) { return ((index < SDF_SHADE_INPUTS) ? sdfShadeStampRead(index) : 0u); }\n");
        text.Append(value: "void sdfShadeWriteOutputs(inout SdfShadeOutputs outputs, uint mask, uint4 value) {\noutputs.assigned |= mask;\n");
        for (var i = 0; (i < SdfShadeProgram.OutputCapacity); i++) { text.Append(value: "if ((mask & ").Append(value: (1u << i)).Append(value: "u) != 0u) outputs.o").Append(value: i).Append(value: " = value;\n"); }
        text.Append(value: "}\n");
        for (var i = 0; (i < SdfShadeOps.Inputs.Count); i++) {
            text.Append(value: "#define SDF_SHADE_INPUT_").Append(value: SdfShadeOps.Inputs[i].Name.Replace(newChar: '_', oldChar: '.').ToUpperInvariant()).Append(value: ' ').Append(value: i).Append(value: "u\n");
            var input = SdfShadeOps.Inputs[i];
            text.Append("void sdfShadeSet_").Append(input.Name.Replace('.', '_')).Append("(inout SdfShadeStamp stamp, ")
                .Append(Type(input.Type)).Append(" value) { sdfShadeStampWrite(").Append(i).Append("u, ").Append(Encode("value", input.Type)).Append("); }\n");
        }
        text.Append(value: Helpers);
        var signatures = new Dictionary<SdfShadeOp, List<(SdfShadeType[] Args, SdfShadeType Result)>>();
        // An interpreter must accept every admitted signature. A specialization already has a typed stream: do not
        // enumerate and compile the unused overloads of the entire language for every program set and kernel.
        var used = programs?.SelectMany(static program => program.Straight.Phases.SelectMany(static phase => phase)).ToLookup(static value => value.Op);

        foreach (var info in SdfShadeOps.Table.Where(predicate: o => ((o.Arity > 0) && (o.Op != SdfShadeOp.Component) && o.Evaluators.HasFlag(flag: SdfShadeEvaluators.Presentation)))) {
            var admitted = new List<(SdfShadeType[], SdfShadeType)>();

            var candidates = used is null ? Signatures(count: info.Arity)
                : used[info.Op].Select(static value => value.Operands.Select(static operand => operand.Type).ToArray()).DistinctBy(Signature);
            foreach (var args in candidates) {
                SdfShadeType result;

                try { result = SdfShadeProgram.TypeOf(info.Op, args); } catch (SdfShadeException) { continue; }
                admitted.Add(item: (args, result));
                text.Append(value: "precise ").Append(value: Type(type: result)).Append(value: ' ').Append(value: Function(op: info.Op, types: args))
                    .Append(value: "(uint2 slice, SdfShadeStamp stamp, uint immediate");
                for (var i = 0; (i < args.Length); i++) { text.Append(value: ", ").Append(value: Type(type: args[i])).Append(value: ' ').Append(value: ((char)('a' + i))); }
                text.Append(value: ") { precise ").Append(value: Type(type: result)).Append(value: " result = ").Append(value: info.Template).Append(value: "; return result; }\n");
            }
            signatures.Add(key: info.Op, value: admitted);
        }
        if (programs is null) {
            Interpreter(signatures: signatures, text: text);
        } else {
            Arms(plans: plans, programs: programs, text: text);
        }
        text.Append(Invocation).Append("\n#endif\n");
        return text.ToString();
    }
    // One table owns the four non-signature ops (Constant, Parameter, Input, Component) for both tiers, so the
    // interpreter and straight-line arms evaluate them through the same HLSL helpers and never disagree on out-of-range
    // scalar lanes. A straight-line arm writes a constant as the literal of the same bits instead (Literal).
    private sealed record SpecialOpArm(SdfShadeOp Op, Func<string, string?, string> Expression);

    private static readonly SpecialOpArm[] SpecialOps = [
        new(SdfShadeOp.Constant, static (immediate, _) => $"sdfShadeRead(slice, {immediate})"),
        new(SdfShadeOp.Parameter, static (immediate, _) => $"sdfShadeRead(parameters, {immediate})"),
        new(SdfShadeOp.Input, static (immediate, _) => $"sdfShadeInput(stamp, {immediate})"),
        new(SdfShadeOp.Component, static (immediate, operand) => $"sdfShadeComponent({operand}, {immediate})"),
    ];

    // Tier 1. The plain kernels define SDF_SHADE_EMPTY: their binding is constant none, so every program branch of the
    // stages folds away and no interpreter state is allocated.
    private static void Interpreter(Dictionary<SdfShadeOp, List<(SdfShadeType[] Args, SdfShadeType Result)>> signatures, StringBuilder text) {
        text.Append(value: """
#ifndef SDF_SHADE_EMPTY

#if defined(SDF_SHADE_PARTICLE_LANES)
groupshared uint4 sdfParticleRegs[SDF_SHADE_MAX_REGISTERS * SDF_SHADE_PARTICLE_LANES];
#define SDF_SHADE_REG(i) sdfParticleRegs[(i) * SDF_SHADE_PARTICLE_LANES + sdfParticleLane]
#else
#define SDF_SHADE_REG(i) regs[i]
#endif
void sdfShadeInterpret(uint2 slice, uint2 parameters, uint phase, SdfShadeStamp stamp, out SdfShadeOutputs outputs) {
#ifndef SDF_SHADE_PARTICLE_LANES
    uint4 regs[SDF_SHADE_MAX_REGISTERS];
#endif
    [unroll] for (uint r = 0u; r < SDF_SHADE_MAX_REGISTERS; r++) { SDF_SHADE_REG(r) = 0u; }
    outputs = (SdfShadeOutputs)0;
    if (phase >= SDF_SHADE_PHASES) return;
    uint4 header = sdfShadeRead(slice, phase);
    uint count = min(header.y, SDF_SHADE_MAX_OPS);
    if (header.x > slice.y || count > (slice.y - header.x) / 3u) return;
    [loop] for (uint i = 0u; i < count; i++) {
        uint offset = header.x + i * 3u;
        uint4 op = sdfShadeRead(slice, offset);
        uint4 indices = sdfShadeRead(slice, offset + 1u);
        uint4 types = sdfShadeRead(slice, offset + 2u);
        indices &= SDF_SHADE_MAX_REGISTERS - 1u;
        op.y &= SDF_SHADE_MAX_REGISTERS - 1u;
        uint4 a = SDF_SHADE_REG(indices.x), b = SDF_SHADE_REG(indices.y);
        uint4 c = SDF_SHADE_REG(indices.z), d = SDF_SHADE_REG(indices.w);
        uint signature = types.x | (types.y << 4u) | (types.z << 8u) | (types.w << 12u);
        uint4 value = 0u;
        switch (op.x) {
""");
        foreach (var special in SpecialOps) {
            text.Append(value: "        case SDF_SHADE_").Append(value: special.Op.ToString().ToUpperInvariant())
                .Append(value: ": value = ").Append(value: special.Expression("op.w", "a")).Append(value: "; break;\n");
        }
        foreach (var (op, variants) in signatures) {
            text.Append(value: "        case SDF_SHADE_").Append(value: op.ToString().ToUpperInvariant()).Append(value: ": switch (signature) {\n");
            foreach (var (args, result) in variants) {
                var operands = args.Select(selector: (type, i) => Decode(((char)('a' + i)).ToString(), type)).ToArray();

                text.Append(value: "            case ").Append(value: Signature(types: args)).Append(value: "u: { precise ").Append(value: Type(type: result))
                    .Append(value: " result = ").Append(value: Function(op: op, types: args)).Append(value: "(slice, stamp, op.w, ").AppendJoin(", ", operands)
                    .Append(value: "); value = ").Append(value: Encode(type: result, value: "result")).Append(value: "; break; }\n");
            }
            text.Append(value: "        } break;\n");
        }
        text.Append(value: "        }\n        SDF_SHADE_REG(op.y) = value;\n        sdfShadeWriteOutputs(outputs, op.z >> 8u, value);\n    }\n    sdfWorkShadeOperations += count;\n}\n#undef SDF_SHADE_REG\n");
        text.Append(value: """
uint sdfShadeArm(uint2 slice) { return 0u; }
uint4 sdfShadeHeader(SdfShadeBinding binding, uint phase) { return (binding.range.y != 0u && phase < SDF_SHADE_PHASES) ? sdfShadeRead(binding.range.xy, phase) : 0u; }
SdfShadeCarry sdfShadeLightCarry(SdfShadeBinding binding, SdfShadeStamp stamp) { return (SdfShadeCarry)0; }

""");
        Executes(text: text, body: static phase => $"sdfShadeInterpret(binding.range.xy, binding.range.zw, {phase}u, stamp, outputs);");
        text.Append(value: """
#else
uint sdfShadeArm(uint2 slice) { return 0u; }
uint4 sdfShadeHeader(SdfShadeBinding binding, uint phase) { return 0u; }
SdfShadeCarry sdfShadeLightCarry(SdfShadeBinding binding, SdfShadeStamp stamp) { return (SdfShadeCarry)0; }

""");
        Executes(text: text, body: static _ => "outputs = (SdfShadeOutputs)0;");
        text.Append(value: "#endif\n\n");
    }
    // One execute function a phase (sdfShadeExecute{phase}), each call site naming its phase, so a unit's call site holds
    // only that phase's arms whatever the compiler folds: SPIR-V compiles at -O0 (ShaderCompiler.DefaultSpirvOptimization),
    // which keeps every branch of a phase switch, and one function taking the phase put every arm's every phase at each of
    // the four call sites.
    private static void Executes(StringBuilder text, Func<int, string> body) {
        for (var phase = 0; (phase < SdfShadeProgram.PhaseCount); phase++) {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"void sdfShadeExecute{phase}(SdfShadeBinding binding, SdfShadeStamp stamp, SdfShadeCarry carry, out SdfShadeOutputs outputs) {{ {body(phase)} }}\n");
        }
    }
    // Tier 2. Each program is an arm of straight-line phases; the arm is chosen once a pixel by the identity the program's
    // header carries (SdfShadeProgram.IdentityVector), and a phase the program does not declare is statically absent. A
    // light phase's values that read no light input are the same for every light the walk visits, so the arm computes
    // them once a pixel before the walk (sdfShadeArm{n}Carry, through sdfShadeLightCarry) and each light reads them from
    // the carry: the loop-invariant hoist hand-written shading has, which the shader compiler does not make out of a
    // switch arm inside the walk.
    private static void Arms(SdfShadeProgram[] programs, IReadOnlyList<LightPlan> plans, StringBuilder text) {
        for (var arm = 1; (arm <= programs.Length); arm++) {
            var program = programs[arm - 1];
            var plan = plans[arm - 1];

            for (var phase = 0; (phase < SdfShadeProgram.PhaseCount); phase++) {
                if (program.Phases[phase].Count == 0) { continue; }
                if (phase == ((int)SdfShadePhase.Light)) {
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"void sdfShadeArm{arm}Carry(uint2 slice, uint2 parameters, SdfShadeStamp stamp, inout SdfShadeCarry carry) {{\n")
                        .Append(value: EmitValues(plan: plan, program: program, phase: SdfShadePhase.Light, carryOnly: true)).Append(value: "}\n");
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"SdfShadeOutputs sdfShadeArm{arm}Phase{phase}(uint2 slice, uint2 parameters, SdfShadeStamp stamp, SdfShadeCarry carry) {{\n")
                        .Append(value: EmitValues(program: program, phase: SdfShadePhase.Light, plan: plan)).Append(value: "return outputs;\n}\n");
                    continue;
                }
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"SdfShadeOutputs sdfShadeArm{arm}Phase{phase}(uint2 slice, uint2 parameters, SdfShadeStamp stamp) {{\n")
                    .Append(value: Emit(program: program, phase: ((SdfShadePhase)phase))).Append(value: "return outputs;\n}\n");
            }
        }
        text.Append(value: "SdfShadeCarry sdfShadeLightCarry(SdfShadeBinding binding, SdfShadeStamp stamp) {\nSdfShadeCarry carry = (SdfShadeCarry)0;\nswitch (binding.arm) {\n");
        for (var arm = 1; (arm <= programs.Length); arm++) {
            if (plans[arm - 1].Carried.Length == 0) { continue; }
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"case {arm}u: sdfShadeArm{arm}Carry(binding.range.xy, binding.range.zw, stamp, carry); break;\n");
        }
        text.Append(value: "default: break;\n}\nreturn carry;\n}\n");
        text.Append(value: "uint sdfShadeArm(uint2 slice) {\n");
        if (programs.Length != 0) {
            for (var vector = 0; (vector < SdfShadeProgram.IdentityVectors); vector++) {
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"uint4 id{vector} = sdfShadeRead(slice, {(SdfShadeProgram.IdentityVector + vector)}u);\n");
            }
            for (var arm = 1; (arm <= programs.Length); arm++) {
                var words = programs[arm - 1].Words.Slice(start: (SdfShadeProgram.IdentityVector * 4), length: (SdfShadeProgram.IdentityVectors * 4)).ToArray()
                    .Select(selector: static w => w.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) + "u").ToArray();
                var matches = Enumerable.Range(start: 0, count: SdfShadeProgram.IdentityVectors)
                    .Select(selector: vector => $"all(id{vector} == uint4({string.Join(',', words[(vector * 4)..((vector + 1) * 4)])}))");

                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"if ({string.Join(separator: " && ", values: matches)}) return {arm}u;\n");
            }
        }
        text.Append(value: "return 0u;\n}\nuint4 sdfShadeHeader(SdfShadeBinding binding, uint phase) {\nswitch (binding.arm) {\n");
        for (var arm = 1; (arm <= programs.Length); arm++) {
            var words = programs[arm - 1].Words;

            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"case {arm}u:\nswitch (phase) {{\n");
            for (var phase = 0; (phase < SdfShadeProgram.PhaseCount); phase++) {
                var at = (phase * 4);

                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"case {phase}u: return uint4({words[at]}u, {words[at + 1]}u, {words[at + 2]}u, {words[at + 3]}u);\n");
            }
            text.Append(value: "default: return 0u;\n}\n");
        }
        text.Append(value: "default: return 0u;\n}\n}\n");
        Executes(text: text, body: phase => {
            var cases = new StringBuilder(value: "outputs = (SdfShadeOutputs)0;\nswitch (binding.arm) {\n");
            var carry = ((phase == ((int)SdfShadePhase.Light)) ? ", carry" : "");

            for (var arm = 1; (arm <= programs.Length); arm++) {
                if (programs[arm - 1].Phases[phase].Count == 0) { continue; }
                cases.Append(System.Globalization.CultureInfo.InvariantCulture, $"case {arm}u: outputs = sdfShadeArm{arm}Phase{phase}(binding.range.xy, binding.range.zw, stamp{carry}); break;\n");
            }
            return cases.Append(value: "default: break;\n}").ToString();
        });
    }
    /// <summary>Emits one admitted phase in its straight-line form (<see cref="SdfShadeProgram.Straight"/>): each canonical
    /// value once, as a precise local computed by exactly the interpreter's generated op function, then the phase's
    /// outputs.</summary>
    /// <param name="program">The admitted program.</param>
    /// <param name="phase">The phase whose values are emitted.</param>
    /// <returns>The statements, which declare <c>outputs</c> and read <c>slice</c>, <c>parameters</c> and
    /// <c>stamp</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    public static string Emit(SdfShadeProgram program, SdfShadePhase phase) {
        ArgumentNullException.ThrowIfNull(program);

        return EmitValues(phase: phase, plan: null, program: program);
    }
    /// <summary>Returns the values a program's light phase carries across the light walk: the invariant values, other than
    /// constants, that a light-dependent value or a light output reads, each one 16-byte slot of
    /// <c>SdfShadeCarry</c> computed once a pixel before the walk.</summary>
    /// <param name="program">The program.</param>
    /// <returns>The carried values; zero for a program with no light phase.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    public static int CarriedValues(SdfShadeProgram program) {
        ArgumentNullException.ThrowIfNull(program);

        return LightPlan.Of(program: program).Carried.Length;
    }

    // A program's light phase split for the walk: Invariant marks each value that reads no light input (a constant, a
    // parameter, a stamp member of another phase, or an op over such values only), and Carried lists, in order, the
    // invariant values other than constants that a light-dependent value or an output reads, which the carry holds.
    // Constants are re-emitted where they are read, costing no carried register.
    //
    // Rematerialized marks the invariant values each light recomputes rather than carries: a constant, a parameter (a
    // read of the material's slice), a stamp input (which the walk's own surface state holds live already), or an op of
    // at most RematerializedWork; such an op reads its operands per light, so an expensive invariant operand is carried in
    // its place. A carried value is a register live across the whole walk, where the views kernels' registers peak, so a
    // few cheap instructions a light cost less than the occupancy a register held across the loop takes.
    internal sealed record LightPlan(bool[] Invariant, bool[] Rematerialized, int[] Carried) {
        private const uint RematerializedWork = 8u;

        public static LightPlan Of(SdfShadeProgram program) {
            var values = program.Straight.Phases[(int)SdfShadePhase.Light];
            var invariant = new bool[values.Count];
            var rematerialized = new bool[values.Count];

            for (var i = 0; (i < values.Count); i++) {
                var value = values[i];

                invariant[i] = value.Op switch {
                    SdfShadeOp.Constant or SdfShadeOp.Parameter => true,
                    SdfShadeOp.Input => (SdfShadeOps.Inputs[(int)value.Immediate].Phase != SdfShadePhase.Light),
                    _ => value.Operands.All(predicate: operand => invariant[operand.Index]),
                };
                rematerialized[i] = value.Op switch {
                    SdfShadeOp.Constant or SdfShadeOp.Parameter => true,
                    SdfShadeOp.Input => invariant[i],
                    _ => (invariant[i] && ((SdfShadeOps.Get(op: value.Op).Work - SdfShadeOps.DispatchWork) <= RematerializedWork)),
                };
            }
            var read = new bool[values.Count];

            for (var i = 0; (i < values.Count); i++) {
                if (invariant[i] && !rematerialized[i]) { continue; }
                foreach (var operand in values[i].Operands) { read[operand.Index] = true; }
            }
            foreach (var output in program.Straight.Outputs.Where(predicate: static o => (o.Phase == SdfShadePhase.Light))) { read[output.Value.Index] = true; }
            return new(invariant, rematerialized, [.. Enumerable.Range(start: 0, count: values.Count).Where(predicate: i => (invariant[i] && read[i] && !rematerialized[i]))]);
        }
    }

    // A phase or its light carry, counted at the same door that selects the values to emit. A carry computes invariant
    // values once before the walk; a light phase reads them from the carry and emits only light-dependent values and constants.
    private static string EmitValues(SdfShadeProgram program, SdfShadePhase phase, LightPlan? plan, bool carryOnly = false) {
        var values = program.Straight.Phases[(int)phase];
        var text = new StringBuilder(value: carryOnly ? "" : "SdfShadeOutputs outputs = (SdfShadeOutputs)0;\n");
        var operations = 0;
        var owners = (plan is null) ? LazySides(roots: program.Straight.Outputs.Where(predicate: o => (o.Phase == phase)).Select(selector: static o => o.Value.Index), values: values) : null;
        var searches = CellSearches(values: values, block: i => (owners is not null) ? owners[i]
            : (carryOnly ? plan!.Invariant[i] : (!plan!.Invariant[i] || plan.Rematerialized[i])) ? (-1, 0) : NotEmitted);

        if (owners is not null) {
            EmitOwned(owner: (-1, 0));

            // The values one owner holds, in dependency order: the phase's own (owner -1), or one side of a select.
            void EmitOwned((int Select, int Side) owner) {
                for (var i = 0; (i < values.Count); i++) {
                    if (owners[i] != owner) { continue; }
                    var value = values[i];

                    operations++;
                    if ((value.Op != SdfShadeOp.Select) || !Array.Exists(array: owners, match: o => (o.Select == i))) {
                        AppendValue(program: program, text: text, value: value, searches: searches);
                        continue;
                    }
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"precise {Type(value.Result.Type)} v{i};\n[branch] if (v{value.Operands[0].Index}.x != 0.0) {{\n");
                    EmitOwned(owner: (i, 1));
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"v{i} = v{value.Operands[1].Index};\n}} else {{\n");
                    EmitOwned(owner: (i, 2));
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"v{i} = v{value.Operands[2].Index};\n}}\n");
                }
            }
        }
        for (var i = 0; ((plan is not null) && (i < values.Count)); i++) {
            var value = values[i];

            if (carryOnly ? plan.Invariant[i] : (!plan.Invariant[i] || plan.Rematerialized[i])) {
                AppendValue(program: program, text: text, value: value, searches: searches);
                operations++;
            } else if (!carryOnly && (Array.IndexOf(array: plan.Carried, value: i) is var slot and >= 0)) {
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"precise {Type(value.Result.Type)} v{i} = {Decode($"carry.c{slot}", value.Result.Type)};\n");
            }
        }
        if (carryOnly && plan is not null) {
            for (var slot = 0; slot < plan.Carried.Length; slot++) {
                var value = values[plan.Carried[slot]];

                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"carry.c{slot} = {Encode($"v{value.Result.Index}", value.Result.Type)};\n");
            }
        } else {
            foreach (var output in program.Straight.Outputs.Where(predicate: o => (o.Phase == phase))) {
                var index = (int)SdfShadeProgram.OutputIndex(name: output.Name, phase: phase);

                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"outputs.assigned |= {1u << index}u;\noutputs.o{index} = {Encode($"v{output.Value.Index}", output.Value.Type)};\n");
            }
        }
        // Count the values selected above, including constants re-emitted per light, but not loads from the carry.
        // One update per phase keeps instrumentation out of the straight-line body's mutable dependency chain.
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"sdfWorkShadeOperations += {operations}u;\n");
        return text.ToString();
    }
    // A select's side is computed under a branch when the values only that side reads cost at least this much work, in
    // the op table's units less the interpreter's dispatch; a cheaper side stays in line, where a ternary costs less.
    private const uint LazySideWork = 64u;

    // For each value of a phase, the select and its side (operand 1 or 2) that alone read it, directly or through
    // values they alone read, or (-1, 0) for a value the phase computes everywhere. A specialized arm computes an owned
    // value only where its select takes that side, so a pixel pays for a costly term only where the term shows. The
    // interpreter computes every value and the results agree, since an op has no effect but its value. Selects are
    // visited in dependency order, so a value two nested selects could own goes to the inner one.
    private static (int Select, int Side)[] LazySides(IReadOnlyList<SdfShadeInstruction> values, IEnumerable<int> roots) {
        var owners = new (int Select, int Side)[values.Count];
        var uses = new List<(int Reader, int Position)>[values.Count];
        var rooted = new bool[values.Count];
        var member = new bool[values.Count];

        Array.Fill(array: owners, value: (-1, 0));
        foreach (var root in roots) { rooted[root] = true; }
        for (var i = 0; (i < values.Count); i++) {
            uses[i] = [];
            for (var position = 0; (position < values[i].Operands.Count); position++) { uses[values[i].Operands[position].Index].Add(item: (i, position)); }
        }
        for (var select = 0; (select < values.Count); select++) {
            if (values[select].Op != SdfShadeOp.Select) { continue; }
            for (var side = 1; (side <= 2); side++) {
                var work = 0u;

                Array.Clear(array: member);
                for (var i = (select - 1); (i >= 0); i--) {
                    member[i] = (!rooted[i] && (uses[i].Count != 0) && uses[i].TrueForAll(match: use => (((use.Reader == select) && (use.Position == side)) || member[use.Reader])));
                    if (member[i]) { work += (SdfShadeOps.Get(op: values[i].Op).Work - SdfShadeOps.DispatchWork); }
                }
                if (work < LazySideWork) { continue; }
                for (var i = 0; (i < select); i++) {
                    if (member[i] && (owners[i].Select < 0)) { owners[i] = (select, side); }
                }
            }
        }
        return owners;
    }
    // Marks a value no emission of the phase writes in the block CellSearches groups by.
    private static readonly (int Select, int Side) NotEmitted = (-2, 0);

    // For each cell op of a phase (cells, cellsGradient, cellBorder, cellBorderGradient), the first value of its group:
    // the cell ops of one point and seed that one block emits, which read one nearest-feature search (SdfCellSearch,
    // sdf-noise.hlsli) the first of them writes, so a program reading a pattern's value, its gradient and its id pays for
    // the 27 cells once. Values a block emits are written in dependency order inside it, so the first member's search
    // stands before every other member's read. Cell ops in different blocks keep searches of their own, so sharing never
    // moves a search out of a branch that holds it. -1 for every other value.
    private static int[] CellSearches(IReadOnlyList<SdfShadeInstruction> values, Func<int, (int Select, int Side)> block) {
        var first = new int[values.Count];
        var groups = new Dictionary<(int Point, int Seed, (int Select, int Side) Block), int>();

        Array.Fill(array: first, value: -1);
        for (var i = 0; (i < values.Count); i++) {
            var value = values[i];

            if (value.Op is not (SdfShadeOp.Cells or SdfShadeOp.CellsGradient or SdfShadeOp.CellBorder or SdfShadeOp.CellBorderGradient)) { continue; }
            var owner = block(arg: i);

            if (owner == NotEmitted) { continue; }
            var key = (value.Operands[0].Index, value.Operands[1].Index, owner);

            if (!groups.TryGetValue(key: key, value: out var head)) { groups.Add(key: key, value: (head = i)); }
            first[i] = head;
        }
        return first;
    }
    private static void AppendValue(StringBuilder text, SdfShadeInstruction value, SdfShadeProgram program, int[] searches) {
        var result = value.Result;
        var args = value.Operands.Select(selector: static a => $"v{a.Index}").ToArray();

        if (searches[result.Index] is var head and >= 0) {
            if (head == result.Index) { text.Append(System.Globalization.CultureInfo.InvariantCulture, $"SdfCellSearch c{head} = sdfShadeCellSearch({args[0]}, {args[1]});\n"); }
            var read = value.Op switch {
                SdfShadeOp.Cells => $"sdfShadeCellsOf(c{head})",
                SdfShadeOp.CellsGradient => $"sdfShadeCellsGradientOf(c{head}, {value.Immediate}u)",
                SdfShadeOp.CellBorder => $"sdfShadeCellBorderOf({args[0]}, {args[1]}, c{head})",
                _ => $"sdfShadeCellBorderGradientOf({args[0]}, {args[1]}, c{head})",
            };

            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"precise {Type(result.Type)} v{result.Index} = {read};\n");
            return;
        }
        var special = Array.Find(array: SpecialOps, match: s => (s.Op == value.Op));
        var expression = (value.Op == SdfShadeOp.Constant)
            ? Decode(value: Literal(program: program, vector: value.Immediate), type: result.Type)
            : (special is not null)
            ? Decode(value: special.Expression($"{value.Immediate}u", ((args.Length != 0) ? Encode(value: args[0], type: value.Operands[0].Type) : null)), type: result.Type)
            : $"{Function(op: value.Op, types: value.Operands.Select(selector: a => a.Type).ToArray())}(slice, stamp, {value.Immediate}u, {string.Join(", ", args)})";

        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"precise {Type(result.Type)} v{result.Index} = {expression};\n");
    }
    // A constant's vector as a literal: its bits are part of the program's identity, so a specialized arm folds them
    // where the interpreter reads them from the slice. A vector past the slice reads zero, as sdfShadeRead answers.
    private static string Literal(SdfShadeProgram program, uint vector) {
        var words = program.Words;
        var first = ((long)vector * 4L);

        if ((first + 4L) > words.Length) { return "uint4(0u, 0u, 0u, 0u)"; }
        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"uint4(0x{words[(int)first]:X8}u, 0x{words[(int)first + 1]:X8}u, 0x{words[(int)first + 2]:X8}u, 0x{words[(int)first + 3]:X8}u)");
    }
    private static string Function(SdfShadeOp op, SdfShadeType[] types) => $"sdfShade_{op}_{Signature(types: types)}";
    private static uint Signature(SdfShadeType[] types) { var value = 0U; for (var i = 0; (i < types.Length); i++) { value |= (((uint)types[i]) << (4 * i)); } return value; }
    private static string Type(SdfShadeType type) => ((SdfShadeOps.IsUInt(type: type) ? "uint" : "float") + ((SdfShadeOps.Width(type: type) == 1) ? "" : SdfShadeOps.Width(type: type).ToString(provider: System.Globalization.CultureInfo.InvariantCulture)));
    private static string Decode(string value, SdfShadeType type) => (((SdfShadeOps.IsUInt(type: type) ? value : $"asfloat({value})") + ".") + "xyzw"[..SdfShadeOps.Width(type: type)]);
    private static string Encode(string value, SdfShadeType type) {
        var bits = (SdfShadeOps.IsUInt(type: type) ? value : $"asuint({value})");

        return ((SdfShadeOps.Width(type: type) == 4) ? bits : $"uint4({bits}{string.Concat(values: Enumerable.Repeat(", 0u", (4 - SdfShadeOps.Width(type: type))))})");
    }
    private static IEnumerable<SdfShadeType[]> Signatures(int count) {
        if (count == 0) { yield return []; yield break; }
        foreach (var prefix in Signatures(count: (count - 1))) {
            foreach (var type in Enum.GetValues<SdfShadeType>()) { yield return [.. prefix, type]; }
        }
    }

    private const string Helpers = """
// The one read door: relative range first, whole allocation second. No authored address is absolute.
uint4 sdfShadeRead(uint2 slice, uint relative) {
    if (relative >= slice.y || !sdfProgramRange(slice.x, slice.y, 1u)) return 0u;
    return asuint(sdfWords[slice.x + relative]);
}
uint4 sdfShadeComponent(uint4 a, uint lane) {
    return uint4(lane == 0u ? a.x : lane == 1u ? a.y : lane == 2u ? a.z : lane == 3u ? a.w : 0u, 0u, 0u, 0u);
}
precise float3 sdfShadeToLayer(SdfShadeStamp stamp, float3 v) { return rotatePointByInverseQuaternion(v, sdfShadeStampLayerRotation(stamp)); }
precise float3 sdfShadeToWorld(SdfShadeStamp stamp, float3 v) { return rotatePointByQuaternion(v, sdfShadeStampLayerRotation(stamp)); }
precise float3 sdfShadeDrawDirection(SdfShadeStamp stamp, float3 v) { return mul(sdfShadeStampDrawDirection(stamp), v); }
precise float3 sdfShadeTilt(float3 normal, float3 slope, float angle) {
    precise float3 tangent = slope - normal * dot(slope, normal);
    precise float magnitude = length(tangent);
    precise float theta = min(atan(magnitude), clamp(angle, 0.0, 3.14159265358979323846));
    return magnitude > 0.0 ? normalize(normal * cos(theta) + (tangent / magnitude) * sin(theta)) : normal;
}
precise float sdfShadeShape(uint2 slice, uint relative, float3 position, float footprint) {
    if (relative > slice.y || slice.y - relative < 7u) return 0.0;
    uint4 header = sdfShadeRead(slice, relative);
    precise float4 data0 = asfloat(sdfShadeRead(slice, relative + 1u));
    precise float4 data1 = asfloat(sdfShadeRead(slice, relative + 2u));
    precise float4 scale = asfloat(sdfShadeRead(slice, relative + 3u));
    precise float3 center = asfloat(sdfShadeRead(slice, relative + 4u)).xyz;
    precise float3 extent = asfloat(sdfShadeRead(slice, relative + 5u)).xyz;
    precise float4 rotation = asfloat(sdfShadeRead(slice, relative + 6u));
    // Like paints, only the footprint neighbourhood needs the expensive exact field. Outside the bound the
    // positive box lower bound preserves coverage; shape is a coverage-distance op, not a geometry query.
    precise float3 outside = abs(position - center) - extent;
    precise float bound = max(outside.x, max(outside.y, outside.z));
    if (header.z == 0u && bound > max(footprint, 0.0)) return bound;
    uint table = relative + 7u;
    uint vectors = (header.y + 3u) / 4u;
    if (header.y > SDF_MAX_CONVEX_VERTICES * 2u || table > slice.y || vectors > slice.y - table || !sdfProgramRange(slice.x, slice.y, 1u)) return 0.0;
    // The existing helpers receive an absolute address only after the complete owned side table passes this door.
    if (header.x == SDF_SHAPE_SWEEP) data0.x = asfloat(slice.x + table);
    if (header.x == SDF_SHAPE_CONVEX_POLYGON) {
        uint reference = asuint(data0.x);
        data0.x = asfloat(((slice.x + table) << SDF_CONVEX_COUNT_BITS) | (reference & ((1u << SDF_CONVEX_COUNT_BITS) - 1u)));
    }
    return evaluateShape(header.x, rotatePointByInverseQuaternion(position / scale.xyz, rotation), data0, data1) * scale.w;
}
// A lane read by name: the world render lane whose name's key the frame's sampled table holds where the read's key is
// (SdfFrameSampled.TableLaneKeysWord), read as the stamp's world lane; zero where no lane carries the name, the first
// lane where several do. Every lane is read at its constant stamp index and the match kept by a mask: a lane chosen by
// branch or select becomes one read at a computed index, which addresses the stamp dynamically and keeps its whole array
// in thread memory (local memory on NVIDIA) for the kernel's life.
float sdfShadeLane(SdfShadeStamp stamp, uint key) {
    uint bits = 0u;
    bool found = false;
    [unroll] for (uint lane = 0u; lane < SDF_FRAME_SAMPLED_LANE_KEY_WORDS; lane++) {
        bool match = (!found && (sdfFrameSampled[SDF_FRAME_SAMPLED_LANE_KEYS_WORD + lane] == key));
        bits |= (sdfShadeInput(stamp, SDF_SHADE_INPUT_LANES_WORLD0 + lane).x & (match ? 0xFFFFFFFFu : 0u));
        found = (found || match);
    }
    return asfloat(bits);
}
// A field read: the frame's copy of the lattice row whose key the read carries (SdfFrameSampled's shade fields), sampled
// as the lattice samples it (FieldLattice.TrySampleBilinear): in the layer the point's height stands in, bilinear between
// cell centres and held at the edge cells inside the lattice; zero outside it, and for a row the frame does not carry.
precise float4 sdfShadeFieldSample(uint key, float3 position, bool gradient) {
    uint words;
    uint stride;
    sdfFrameSampled.GetDimensions(words, stride);
    uint base = sdfFrameSampled[SDF_FRAME_SAMPLED_FIELD_BASE_WORD];
    if (base == 0u || base >= words) return 0.0;
    uint count = min(min(sdfFrameSampled[base], SDF_SHADE_FIELD_MAX), (words - base - 1u) / SDF_SHADE_FIELD_HEADER_WORDS);
    [loop] for (uint field = 0u; field < count; field++) {
        uint header = base + 1u + field * SDF_SHADE_FIELD_HEADER_WORDS;
        if (sdfFrameSampled[header + SDF_SHADE_FIELD_KEY_WORD] != key) continue;
        uint columns = sdfFrameSampled[header + SDF_SHADE_FIELD_COLUMNS_WORD];
        uint rows = sdfFrameSampled[header + SDF_SHADE_FIELD_ROWS_WORD];
        uint layers = sdfFrameSampled[header + SDF_SHADE_FIELD_LAYERS_WORD];
        uint values = sdfFrameSampled[header + SDF_SHADE_FIELD_VALUES_WORD];
        precise float3 origin = asfloat(uint3(sdfFrameSampled[header + SDF_SHADE_FIELD_ORIGIN_WORD], sdfFrameSampled[header + SDF_SHADE_FIELD_ORIGIN_WORD + 1u], sdfFrameSampled[header + SDF_SHADE_FIELD_ORIGIN_WORD + 2u]));
        precise float cell = asfloat(sdfFrameSampled[header + SDF_SHADE_FIELD_CELL_WORD]);
        if (columns == 0u || rows == 0u || layers == 0u || !(cell > 0.0) || values >= words || (words - values) / columns / layers < rows) return 0.0;
        precise float3 local = (position - origin) / cell;
        if (local.x < 0.0 || local.z < 0.0 || local.x > float(columns) || local.z > float(rows)) return 0.0;
        uint layer = (local.y > 0.0) ? min(uint(local.y), layers - 1u) : 0u;
        precise float2 centre = local.xz - 0.5;
        precise float2 last = float2(columns - 1u, rows - 1u);
        precise float2 at = clamp(centre, 0.0, last);
        uint2 low = uint2(at);
        uint2 high = min(low + 1u, uint2(columns - 1u, rows - 1u));
        precise float2 f = at - float2(low);
        uint lowRow = values + ((low.y * layers) + layer) * columns;
        uint highRow = values + ((high.y * layers) + layer) * columns;
        precise float a = asfloat(sdfFrameSampled[lowRow + low.x]);
        precise float b = asfloat(sdfFrameSampled[lowRow + high.x]);
        precise float c = asfloat(sdfFrameSampled[highRow + low.x]);
        precise float d = asfloat(sdfFrameSampled[highRow + high.x]);
        precise float near = lerp(a, b, f.x);
        precise float far = lerp(c, d, f.x);
        precise float value = lerp(near, far, f.y);
        if (!gradient) return float4(value, 0.0, 0.0, 0.0);
        // Outside the first and last cell centres the held axis is flat. Y selects a discrete layer.
        precise float dx = (centre.x >= 0.0 && centre.x < last.x) ? lerp(b - a, d - c, f.y) / cell : 0.0;
        precise float dz = (centre.y >= 0.0 && centre.y < last.y) ? lerp(c - a, d - b, f.x) / cell : 0.0;
        return float4(value, dx, 0.0, dz);
    }
    return 0.0;
}
precise float sdfShadeField(uint key, float3 position) {
    return sdfShadeFieldSample(key, position, false).x;
}
// Called by the stage for every assigned output, using its base/default value and declared domain.
precise float4 sdfShadeSanitize(float4 value, float4 fallback, float4 low, float4 high) {
    value = float4(isfinite(value.x) ? value.x : fallback.x, isfinite(value.y) ? value.y : fallback.y,
        isfinite(value.z) ? value.z : fallback.z, isfinite(value.w) ? value.w : fallback.w);
    return clamp(value, low, high);
}
precise float3 sdfShadeSanitizeNormal(float3 value, float3 fallback) {
    precise float squared = dot(value, value);
    return all(isfinite(value)) && isfinite(squared) && squared > 0.0 ? value / sqrt(squared) : fallback;
}

""";
}
