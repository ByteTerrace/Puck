namespace Puck.SignedDistance;

/// <summary>How a blend joins the running field's solid and the candidate's: the signs its seam profile is read
/// through. A role reads its profile's union form <c>H</c> at <c>x = σa·a</c>, <c>y = σb·b</c> and answers
/// <c>σa·H(x, y)</c>.</summary>
public enum SdfBlendRole {
    /// <summary>Keeps both solids: the profile's own form, <c>H(a, b)</c>.</summary>
    Union,
    /// <summary>Keeps their overlap: <c>−H(−a, −b)</c>.</summary>
    Intersection,
    /// <summary>Keeps the running field's solid outside the candidate's: <c>−H(−a, b)</c>, the union taken through the
    /// subject's complement.</summary>
    Subtraction,
}

/// <summary>The smooth minimum a soft join rounds its seam with. Every kind blends over the same band, where the operands
/// lie within the blend's radius of each other, and returns the hard seam's answer outside it.</summary>
public enum SdfSmoothKind {
    /// <summary>The blend keeps a hard seam, or shapes it some other way (a chamfer, a round, stairs, a groove).</summary>
    None,
    /// <summary>The quadratic smooth minimum: continuous in slope, sagging a quarter of the radius at the seam.</summary>
    Quadratic,
    /// <summary>The cubic smooth minimum: continuous in curvature, sagging a sixth of the radius at the seam.</summary>
    Cubic,
    /// <summary>The circular smooth minimum: a circular arc across the band, sagging <c>1 − √½</c> (about 0.293) of the
    /// radius at the seam.</summary>
    Circular,
}

/// <summary>The finest feature a blend's seam draws over its radius, which a bake's cells must resolve.</summary>
public enum SdfSeamFeature {
    /// <summary>The seam draws no feature of its own: a hard seam, xor or a morph.</summary>
    None,
    /// <summary>An arc of the blend radius: a smooth or round fillet, a groove's channel, a pipe's bead or a tube.</summary>
    Arc,
    /// <summary>Flat faces about half the blend radius wide: a chamfer's bevel, a square or V section.</summary>
    Face,
    /// <summary>Steps sharing the blend radius over the scope's step count.</summary>
    Step,
}

/// <summary>The class of a blend's two partials <c>(∂f/∂a, ∂f/∂b)</c>, which bounds its slope from its operands'
/// slopes <c>La</c> and <c>Lb</c>. A role flips the partials' signs, never their magnitudes.</summary>
public enum SdfBlendLipschitzAction {
    /// <summary>A convex pair, <c>|p| + |q| ≤ 1</c>: the slope is at most <c>max(La, Lb)</c>.</summary>
    Maximum,
    /// <summary>A vector of at most unit length, <c>p² + q² ≤ 1</c>: the slope is at most <c>hypot(La, Lb)</c>.</summary>
    RoundSeam,
    /// <summary>A convex pair or the chamfer's <c>(√½, √½)</c>: the slope is at most
    /// <c>max(La, Lb, (La + Lb)·√½)</c>.</summary>
    Chamfer,
}

// How a profile composes: a join of both solids (H ≤ min(x, y)), a seam feature applied to the role's hard join (its
// effect fixed in every role, so its polarity-frame form takes the role's outer sign), a guide whose candidate only guides
// a section raised on or cut into the subject, or a composition with one role.
internal enum SdfSeamKind { Join, Feature, Guide, Single }

// The radius a profile reads: none, the smooth family's (floored at SdfProgram.SmoothRadiusMin) or a plain one (floored
// at zero).
internal enum SdfSeamRadius { None, Smooth, Plain }

/// <summary>The operand a blend reads that only a scope's pop carries, so a blend that reads one composes only at a pop
/// (<c>SdfProgramBuilder.PushFieldStairs</c>, <c>SdfProgramBuilder.PushFieldMorph</c>).</summary>
public enum SdfBlendOperand {
    /// <summary>The blend reads no operand beyond its radius, and composes at a shape or a pop alike.</summary>
    None,
    /// <summary>The stairs' step count over the blend radius.</summary>
    Steps,
    /// <summary>The morph's weight, its lane's place between two bounds.</summary>
    Weight,
}

// Whose material a profile's join shows: the role's (the candidate wins where y < x), the guide's section where it is the
// answer, the candidate always, or the morph's weight past one half.
internal enum SdfSeamWinner { Role, Section, Always, Weight }

/// <summary>Where a seam profile's union form is its subject to the raw: <c>H(x, y) = x</c>, with the subject's
/// derivatives and material, wherever <c>y ≥ x + Above·r</c>, <c>y ≥ Floor·r</c> and <c>y ≥ Mirror·r − x</c>, each in
/// multiples of the radius the form reads; an absent term imposes nothing.</summary>
/// <param name="Above">How far past the subject the candidate stands, in radii.</param>
/// <param name="Floor">How far past its own surface the candidate stands, in radii, or <see langword="null"/>.</param>
/// <param name="Mirror">How far past the subject's negation the candidate stands, in radii, or <see langword="null"/>.</param>
public readonly record struct SdfSeamReach(double Above, double? Floor = null, double? Mirror = null);

// A profile's union form's lower envelope, where it lowers the field: H ≥ min(x, y) − Depth·r everywhere, and, with a
// run, H ≥ min(min(x, y), max(x, y) − Run·r), so a run of such joins never reads below its least operand by more than its
// widest run.
internal readonly record struct SdfSeamLower(double Depth, double? Run);

// A profile's upper envelope in its complement frame (the roles whose outer sign is negative): H ≤ x to the raw (Rise
// null), so the role never reads below its subject; or H ≤ max(x, Rise·r − y), so the role lowers its subject only within
// Rise of the candidate.
internal readonly record struct SdfSeamUpper(double? Rise);

// A seam profile: its union form in the polarity frame, the cells it admits, and the properties of its form every facet
// of every cell is derived from (SdfFieldBlends). Each property is a claim about the form that a law checks against the
// fixed-point and dual readers.
internal sealed record SdfSeamProfile {
    // The profile's name, which leads each cell's (empty for the hard joins), and what it does, for the generated enum: a
    // guide's raised section, and in CutSummary its section cut by the subtraction.
    internal string Name { get; init; } = "";
    internal string Summary { get; init; } = "";
    internal string? CutSummary { get; init; }
    internal SdfSeamKind Kind { get; init; }
    // Each role the profile admits and the SdfBlendOp value its cell takes.
    internal (SdfBlendRole Role, int Id)[] Cells { get; init; } = [];
    // The union form in the polarity frame, over the blend's radius reader, x, y and whether the role's outer sign is
    // negative (the complement frame, which only a seam feature reads). A guide gives its section instead, and its form is
    // min(x, Section(x, y)).
    internal Func<SdfFieldFormulas.BlendRadius, SdfValue<SdfScalar>, SdfValue<SdfScalar>, bool, SdfValue<SdfScalar>>? Form { get; init; }
    internal Func<SdfFieldFormulas.BlendRadius, SdfValue<SdfScalar>, SdfValue<SdfScalar>, SdfValue<SdfScalar>>? Section { get; init; }
    internal SdfSeamRadius Radius { get; init; }
    internal SdfSeamFeature Feature { get; init; }
    internal SdfSmoothKind Kernel { get; init; }
    internal SdfBlendLipschitzAction Lipschitz { get; init; }
    internal SdfBlendOperand Operand { get; init; }
    internal SdfSeamWinner Winner { get; init; }
    // The reach in the union frame and, for a seam feature, in its complement frame (absent: never neutral).
    internal SdfSeamReach? Reach { get; init; }
    internal SdfSeamReach? FlippedReach { get; init; }
    internal SdfSeamLower? Lower { get; init; }
    internal SdfSeamUpper? Upper { get; init; }
    // Whether the form rises with x and y and falls with r, so its range over a box lies between its two corners.
    internal bool Monotone { get; init; }
    // The most min(x, y) − H reaches where H ≥ 0, in radii: how far the composed solid grows past its operands.
    internal double Depth { get; init; }
    // How far past the candidate's surface, in radii, the composed solid can differ from the hard role's.
    internal double Halo { get; init; }
    // Whether the form keeps the subject away from the candidate. The tube and the morph do not: far from its candidate
    // the tube keeps nothing and the morph reads the weighted mean, so each reads the whole accumulator.
    internal bool KeepsSubject { get; init; } = true;
    // The rounding allowance of the fixed-point form against the exact one, in raws: Raws plus the radius's raws shifted
    // right by Shift (no radius term at zero).
    internal (long Raws, int Shift) Allowance { get; init; }
}

// One SdfBlendOp value: its name, its profile and role, the formula every reader lowers, its material winner and the
// operand a pop of it passes, and whether its winner hands its frame slot on.
internal sealed record SdfBlendCell(
    string Name, int Id, string Summary, SdfSeamProfile Profile, SdfBlendRole Role, SdfFormula Formula, SdfFormula Winner, SdfFormula? Operand, bool HandsSlot
);
