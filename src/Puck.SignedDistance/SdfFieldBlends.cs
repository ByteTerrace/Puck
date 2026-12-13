using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>The field blends (<see cref="SdfBlendOp"/>): each a role (<see cref="SdfBlendRole"/>) read through a seam
/// profile, whose union form is written once in the shared formulas. Every facet the program, the field readers and the
/// kernels consult is derived here from the profile's declared properties and the role.</summary>
[SdfBlendCatalogue]
public static partial class SdfFieldBlends {
    private static readonly SdfBlendCell[] Cells = SdfFieldFormulas.BlendCells;
    // The cells by value, and each role's hard join.
    private static readonly SdfBlendCell?[] ByValue = Index(cells: Cells);
    private static readonly SdfSeamProfile Hard = Cells.Single(static cell => cell.Name == nameof(SdfBlendOp.Union)).Profile;

    private static SdfBlendCell?[] Index(SdfBlendCell[] cells) {
        var byValue = new SdfBlendCell?[cells.Max(static cell => cell.Id) + 1];

        foreach (var cell in cells) {
            byValue[cell.Id] = cell;
        }

        return byValue;
    }
    private static SdfBlendCell CellOf(SdfBlendOp value) => ((((uint)value) < ((uint)ByValue.Length)) && (ByValue[(int)value] is { } cell))
        ? cell
        : throw new ArgumentOutOfRangeException(paramName: nameof(value), actualValue: value, message: "No field blend has this value.");
    private static SdfBlendOp ValueOf(SdfSeamProfile profile, SdfBlendRole role) =>
        (SdfBlendOp)profile.Cells.Single(cell => cell.Role == role).Id;

    /// <summary>Returns the role a blend joins its solids by.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The role; <see cref="SdfBlendRole.Union"/> for a composition with one role (xor, the tube, the morph).</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfBlendRole RoleOf(SdfBlendOp value) => CellOf(value: value).Role;
    /// <summary>Returns the external field inputs a blend reads: a morph's slot lanes, or none.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The inputs.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfFieldResource ResourcesOf(SdfBlendOp value) =>
        ((CellOf(value: value).Profile.Operand == SdfBlendOperand.Weight) ? SdfFieldResource.SlotLanes : SdfFieldResource.None);
    /// <summary>Returns the finest feature a blend's seam draws over its radius.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The feature; <see cref="SdfSeamFeature.None"/> for a blend that draws none.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfSeamFeature SeamFeatureOf(SdfBlendOp value) => CellOf(value: value).Profile.Feature;
    /// <summary>Returns the operand a blend reads that only a scope's pop carries.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The operand; <see cref="SdfBlendOperand.None"/> for a blend that composes at a shape or a pop alike.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfBlendOperand OperandOf(SdfBlendOp value) => CellOf(value: value).Profile.Operand;
    /// <summary>Returns the blend that reads <paramref name="value"/>'s seam profile in <paramref name="role"/>.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <param name="role">The role to read the profile in.</param>
    /// <returns>The profile's blend in that role.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend, or its profile has no
    /// blend in <paramref name="role"/> (a guide has no intersection, and xor, the tube and the morph have one role).</exception>
    public static SdfBlendOp WithRole(SdfBlendOp value, SdfBlendRole role) {
        var profile = CellOf(value: value).Profile;

        foreach (var (cellRole, id) in profile.Cells) {
            if (cellRole == role) {
                return (SdfBlendOp)id;
            }
        }

        throw new ArgumentOutOfRangeException(paramName: nameof(role), actualValue: role, message: $"Blend '{value}' has no form in this role.");
    }
    /// <summary>Returns the smooth minimum a blend rounds its seam with.</summary>
    /// <param name="value">The blend.</param>
    /// <returns>The blend's kind, or <see cref="SdfSmoothKind.None"/> for a blend that is no smooth join or that names no
    /// blend.</returns>
    public static SdfSmoothKind SmoothKindOf(SdfBlendOp value) => (Contains(value: value) ? CellOf(value: value).Profile.Kernel : SdfSmoothKind.None);
    /// <summary>Returns the blend of <paramref name="value"/>'s role that rounds its seam with <paramref name="kind"/>,
    /// when <paramref name="value"/> is a smooth join.</summary>
    /// <param name="value">The blend.</param>
    /// <param name="kind">The smooth minimum to round with; <see cref="SdfSmoothKind.None"/> changes nothing.</param>
    /// <returns>The role's smooth join of that kind, or <paramref name="value"/> unchanged when it is no smooth join.</returns>
    public static SdfBlendOp WithSmoothKind(SdfBlendOp value, SdfSmoothKind kind) {
        if ((kind == SdfSmoothKind.None) || (SmoothKindOf(value: value) == SdfSmoothKind.None)) {
            return value;
        }

        var role = RoleOf(value: value);

        return (SdfBlendOp)Cells.Single(cell => (cell.Profile.Kernel == kind) && (cell.Role == role)).Id;
    }
    /// <summary>Returns the operator a blend is at a zero radius: the hard role a smooth, chamfer or round join rounds or
    /// bevels. The field graph admits a zero radius as that operator (<see cref="SdfFieldGraph"/>), and every emitter's
    /// decision about a shape's blend reads the same answer, with its material and distance rules. A seam feature or a
    /// guide keeps its own operator, since at a zero radius it still reads both operands' magnitudes; a hard blend and a
    /// blend that composes only at a scope's pop with parameters of its own are themselves.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The hard operator, or <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfBlendOp ZeroRadiusFormOf(SdfBlendOp value) {
        var cell = CellOf(value: value);
        var profile = cell.Profile;

        return (((profile.Kind == SdfSeamKind.Join) && (profile.Radius != SdfSeamRadius.None) && (profile.Operand == SdfBlendOperand.None))
            ? ValueOf(profile: Hard, role: cell.Role)
            : value);
    }
    /// <summary>Returns the quadratic smooth join of <paramref name="value"/>'s role, the one every rule about a smooth
    /// join's band reads, since every kind blends over that band.</summary>
    /// <param name="value">The blend.</param>
    /// <returns>The role's quadratic smooth join, or <paramref name="value"/> unchanged when it is no smooth join.</returns>
    public static SdfBlendOp SmoothFamilyOf(SdfBlendOp value) => WithSmoothKind(value: value, kind: SdfSmoothKind.Quadratic);

    /// <summary>Enumerates the map reader's arm for each blend in value order: the call to its cell's formula.</summary>
    /// <returns>Each blend and its arm.</returns>
    public static IEnumerable<(SdfBlendOp Value, SdfShaderAction Action)> ShaderActions() =>
        Cells.OrderBy(static cell => cell.Id).Select(static cell => ((SdfBlendOp)cell.Id, SdfShaderAction.Of(formula: cell.Formula)));
    /// <summary>Enumerates the material arm for each blend in value order: whether the candidate's material wins, and
    /// whether the winner hands its frame slot on. A cut or an intersection shapes a surface that still belongs to the shape
    /// it shapes, so only a union winner does.</summary>
    /// <returns>Each blend and its arm.</returns>
    public static IEnumerable<(SdfBlendOp Value, SdfShaderAction Action)> MaterialShaderActions() =>
        Cells.OrderBy(static cell => cell.Id).Select(static cell => ((SdfBlendOp)cell.Id, new SdfShaderAction(
            Code: $"candidateWins = {cell.Winner.Dispatch(shader: true, ("current", "result.distance"), ("smoothRadius", "smooth"))};{(cell.HandsSlot ? "" : " handsSlot = false;")} break;",
            Operands: SdfShaderOperands.None
        )));
    // Each blend's shared formulas with the facet that names each, in value order: the readable lowering
    // (SdfFormulaTypesetting) reads the catalogue through it.
    internal static IEnumerable<(SdfBlendOp Value, string Facet, SdfFormula Formula)> FormulaUses() {
        foreach (var cell in Cells.OrderBy(static cell => cell.Id)) {
            yield return ((SdfBlendOp)cell.Id, "Formula", cell.Formula);
            yield return ((SdfBlendOp)cell.Id, "Winner", cell.Winner);
            if (cell.Operand is { } operand) {
                yield return ((SdfBlendOp)cell.Id, "Operand", operand);
            }
        }
    }
    /// <summary>Lowers the blends' shared formulas to shader functions.</summary>
    /// <returns>The HLSL text.</returns>
    public static string GenerateFormulasHlsl() => SdfFormula.EmitAll(true, [.. FormulaUses().Select(static use => use.Formula).Distinct()]);
    /// <summary>Lowers the blends' shared formulas to the gradient walk's dual overloads.</summary>
    /// <returns>The HLSL text.</returns>
    public static string GenerateDualFormulasHlsl() => SdfFormula.EmitAllDual([.. FormulaUses().Select(static use => use.Formula).Distinct()]);

    // === Derived facets ===============================================================================================
    // Each is read from the cell's profile and role alone (docs/rendering/sdf/lipschitz-and-field-correctness.md). A profile
    // declares its form's reach, envelopes, depth, halo, slope class and allowance in its polarity frame; the role maps
    // them to the composed field, x = σa·current, y = σb·candidate.

    /// <summary>Returns the class of a blend's partials, which bounds its slope from its operands' (the program's step
    /// scale composes by it): its seam profile's, since a role flips signs only.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The class.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfBlendLipschitzAction LipschitzOf(SdfBlendOp value) => CellOf(value: value).Profile.Lipschitz;
    // Whether the blend reads no radius and no operand: a hard role or xor.
    internal static bool HardOf(SdfBlendOp value) => CellOf(value: value).Profile is { Radius: SdfSeamRadius.None, Operand: SdfBlendOperand.None };
    // Whether the blend is a role's hard seam: min(a, b), max(a, b) or max(a, −b).
    internal static bool IsHardSeamOf(SdfBlendOp value) => (CellOf(value: value).Profile == Hard);
    // What a scope's pop of the blend must carry in its lanes (SdfProgram.RequirePopLanes).
    internal static SdfPopAdmissionAction PopAdmissionOf(SdfBlendOp value) => CellOf(value: value).Profile.Operand switch {
        SdfBlendOperand.Steps => SdfPopAdmissionAction.Stairs,
        SdfBlendOperand.Weight => SdfPopAdmissionAction.Morph,
        _ => SdfPopAdmissionAction.Radius,
    };
    // How far past the candidate's surface, in radii, the composed solid can differ from the hard role's: the coupling halo
    // an instance's bound is inflated by (SdfProgram.MaxSmoothBlendRadius). An intersection is unmaskable instead.
    internal static float HaloScaleOf(SdfBlendOp value) {
        var cell = CellOf(value: value);

        return ((cell.Role == SdfBlendRole.Intersection) ? 0f : ((float)cell.Profile.Halo));
    }
    /// <summary>Returns whether a blend changes the running field away from its candidate's influence: an
    /// intersection, which a far candidate answers, or a composition that keeps no subject (the tube, the morph). Such
    /// a blend at an instance's top level leaves the instance unmaskable; every other blend answers its subject once
    /// its candidate is far enough.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns><see langword="true"/> for a blend no finite bound on its candidate can mask.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static bool ReadsAccumulatorOf(SdfBlendOp value) {
        var cell = CellOf(value: value);

        return ((cell.Role == SdfBlendRole.Intersection) || !cell.Profile.KeepsSubject);
    }
    // Whether the result is at least its subject (an intersection's and subtraction's form never reads above x in its
    // complement frame), so its solid lies in its subject's and, for an intersection, its candidate's (SdfBoundAlgebra).
    internal static bool IsIntersectionOf(SdfBlendOp value) => IsLocal(value: value, role: SdfBlendRole.Intersection);
    internal static bool IsSubtractionOf(SdfBlendOp value) => IsLocal(value: value, role: SdfBlendRole.Subtraction);
    private static bool IsLocal(SdfBlendOp value, SdfBlendRole role) {
        var cell = CellOf(value: value);

        return ((cell.Role == role) && (cell.Profile.Upper is { Rise: null }));
    }
    /// <summary>Returns how far a blend's solid grows past its operands', in radii: a union's solid lies where the lesser
    /// operand reads at most this many radii, and another role's where its subject does. The instance bounds grow by it.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The growth, in multiples of the radius the blend's form reads: a union's profile depth, a role's rise
    /// for one that adds solid within its rise of the candidate, and zero for every other blend.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static double GrowthScaleOf(SdfBlendOp value) {
        var cell = CellOf(value: value);

        return cell.Role switch {
            SdfBlendRole.Union => cell.Profile.Depth,
            _ => (cell.Profile.Upper is { Rise: { } rise } ? rise : 0.0),
        };
    }
    // Whether the blend floors its radius at SdfProgram.SmoothRadiusMin, as the smooth joins do.
    internal static bool FloorsRadiusOf(SdfBlendOp value) => (CellOf(value: value).Profile.Radius == SdfSeamRadius.Smooth);
    /// <summary>Returns the radius a blend's form reads from an authored one, floored as its radius reader floors it.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <param name="radius">The authored radius, in field units.</param>
    /// <returns>The radius the form reads: at least <see cref="SdfProgram.SmoothRadiusMin"/> for a smooth join, at least
    /// zero otherwise.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static FixedQ4816 ReadRadius(SdfBlendOp value, FixedQ4816 radius) =>
        FixedQ4816.Max(x: radius, y: (FloorsRadiusOf(value: value) ? SmoothRadiusFloor : FixedQ4816.Zero));
    // SdfProgram.SmoothRadiusMin on the carrier's grid, the floor the smooth joins' formulas read as SmoothRadiusMin.
    internal static readonly FixedQ4816 SmoothRadiusFloor = FixedQ4816.FromDouble(value: SdfProgram.SmoothRadiusMin);
    /// <summary>Returns how a blend bounds its result below, as its seam profile declares and its role maps: a union with
    /// a lower envelope is at least the least of its operands less its depth, and less its run's bound; a role whose form
    /// never reads above its subject in its complement frame is at least its subject to the raw; and a role whose form
    /// reads above it only within its rise of the candidate is at least the greater of its operands less that rise.
    /// The instance certificates, the distance gain and the box certificate read it.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The bound; <see cref="SdfBlendLoweringKind.None"/> for a blend that can read without bound below both
    /// operands (a chamfered, round or V union, the guides' raised sections, and every blend of a profile that declares
    /// no envelope).</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfBlendLowering LoweringOf(SdfBlendOp value) {
        var cell = CellOf(value: value);
        var profile = cell.Profile;

        if (cell.Role == SdfBlendRole.Union) {
            return ((profile.Lower is { } lower) ? new(Kind: SdfBlendLoweringKind.Operands, Depth: lower.Depth, Run: lower.Run) : default);
        }

        return profile.Upper switch {
            { Rise: null } => new(Kind: SdfBlendLoweringKind.Subject, Depth: 0.0, Run: null),
            { Rise: { } rise } => new(Kind: SdfBlendLoweringKind.Operands, Depth: rise, Run: rise),
            _ => default,
        };
    }
    /// <summary>Returns where a blend returns its subject, the running field, to the raw, with the subject's derivatives
    /// and material: its seam profile's reach in the role's frame. A chain of shapes is skipped by it, and a box walk
    /// leaves an inert join out by it.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The guard; <see langword="null"/> for an intersection, whose far candidate is its answer, and for a blend
    /// that is never its subject (the tube, the morph).</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfBlendGuard? GuardOf(SdfBlendOp value) {
        var cell = CellOf(value: value);
        var profile = cell.Profile;

        return cell.Role switch {
            SdfBlendRole.Union when (profile.Reach is { } reach) => new SdfBlendGuard(Join: reach.Above, Carve: reach.Mirror, Floor: reach.Floor),
            // x = −current: the reach's margin past x is a carve's, and its mirror a join's.
            SdfBlendRole.Subtraction when ((profile.FlippedReach ?? profile.Reach) is { } reach) => new SdfBlendGuard(Join: reach.Mirror, Carve: reach.Above, Floor: reach.Floor),
            _ => null,
        };
    }
    /// <summary>Returns where a union join returns its nearer operand to the raw from either side, with that operand's
    /// derivatives and material: the operands at least <see cref="SdfSeamReach.Above"/> radii apart and the farther at
    /// least <see cref="SdfSeamReach.Floor"/> radii. A box walk hands a chain over to its candidate by it.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns>The reach; <see langword="null"/> for a blend that is no union join.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static SdfSeamReach? SymmetricReachOf(SdfBlendOp value) {
        var cell = CellOf(value: value);

        return (((cell.Role == SdfBlendRole.Union) && (cell.Profile.Kind == SdfSeamKind.Join) && (cell.Profile.Reach is { Mirror: null } reach)) ? reach : null);
    }
    /// <summary>Returns whether a blend's exact form rises with its seam profile's operands and falls with its radius, so
    /// its value over a box lies between its values at two corners: the composed field rises with the running field,
    /// rises or falls with the candidate as the role's two signs agree or differ, and falls or rises with the radius as
    /// the role's outer sign is positive or negative.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <returns><see langword="true"/> for the hard, smooth, chamfered and round joins.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static bool MonotoneOf(SdfBlendOp value) => CellOf(value: value).Profile.Monotone;
    /// <summary>Returns the rounding allowance of a blend's point reader against its exact form (its literals as
    /// rounded): every bound the blend declares of its exact form holds of the point reader within it.</summary>
    /// <param name="value">The blend; a defined <see cref="SdfBlendOp"/>.</param>
    /// <param name="radius">The authored radius, in field units.</param>
    /// <returns>The allowance, in raws of the Q48.16 carrier.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> names no blend.</exception>
    public static long AllowanceRaws(SdfBlendOp value, FixedQ4816 radius) {
        var (raws, shift) = CellOf(value: value).Profile.Allowance;

        return ((shift > 0) ? (raws + (ReadRadius(value: value, radius: radius).Value >> shift)) : raws);
    }
    // A multiple of a radius in raws, rounded up: the profile's declared multiple (a reach, depth, run or halo) taken at its
    // next 2⁻³² above, so the product bounds the exact one, and no product of a carrier radius leaves Int128.
    internal static Int128 RadiiRaws(double radii, FixedQ4816 radius) {
        var numerator = (Int128)Math.Ceiling(a: (radii * 4294967296.0));

        return (((numerator * Math.Max(val1: radius.Value, val2: 0L)) + uint.MaxValue) >> 32);
    }
}

/// <summary>How a blend bounds its result below (<see cref="SdfFieldBlends.LoweringOf"/>).</summary>
public enum SdfBlendLoweringKind {
    /// <summary>The blend has no lower bound in its operands: it can read without bound below both.</summary>
    None,
    /// <summary>The blend reads at least its subject, the running field, to the raw.</summary>
    Subject,
    /// <summary>The blend reads at least the lesser of its operands less a depth.</summary>
    Operands,
}

/// <summary>A blend's lower bound on its result, in multiples of the radius its form reads
/// (<see cref="SdfFieldBlends.LoweringOf"/>). As an operands bound the result is at least <c>min(a, b) − Depth·r</c>
/// and, with a run, at least <c>min(a, b − Run·r)</c>, so a run of such blends never reads below its least operand by
/// more than its widest run. Each holds of the exact form; the point reader is within
/// <see cref="SdfFieldBlends.AllowanceRaws"/> of it.</summary>
/// <param name="Kind">The kind of bound.</param>
/// <param name="Depth">The depth below the lesser operand, in radii; zero for a subject bound.</param>
/// <param name="Run">The run, in radii, or <see langword="null"/> for a blend without one.</param>
public readonly record struct SdfBlendLowering(SdfBlendLoweringKind Kind, double Depth, double? Run);

/// <summary>Where a blend returns its subject to the raw, with the subject's derivatives and material
/// (<see cref="SdfFieldBlends.GuardOf"/>): wherever its candidate stands at least <c>a + Join·r</c>, at least
/// <c>Carve·r − a</c> and at least <c>Floor·r</c>, for the running field <c>a</c> and the radius <c>r</c> its form reads;
/// an absent term imposes nothing.</summary>
/// <param name="Join">The margin past the running field, in radii, or <see langword="null"/>.</param>
/// <param name="Carve">The margin past the running field's negation, in radii, or <see langword="null"/>.</param>
/// <param name="Floor">The floor, in radii, or <see langword="null"/>.</param>
public readonly record struct SdfBlendGuard(double? Join, double? Carve, double? Floor);
