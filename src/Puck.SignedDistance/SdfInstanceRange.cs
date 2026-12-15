using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>One per-object instance's declaration: the instruction slice it owns (<see cref="First"/>..<see cref="End"/>,
/// exclusive) plus its world-space bounding sphere — the mesh bake masks instances per lattice
/// (<see cref="SdfProgram.InstanceMaskWordCount"/> uints, ceiling <see cref="SdfProgramBuilder.MaxInstances"/> bits) so
/// <c>mapCore</c> evaluates an instance's slice only where its group bakes, and the walk skips an instance whose sphere
/// cannot win. Declared via
/// <see cref="SdfProgramBuilder.BeginInstance"/>/<see cref="SdfProgramBuilder.BeginInstanceDynamic"/>/
/// <see cref="SdfProgramBuilder.EndInstance"/>; packed into the program word stream by <see cref="SdfProgram"/>.</summary>
/// <param name="First">The instance's first instruction index (inclusive).</param>
/// <param name="End">The instance's instruction end index (exclusive).</param>
/// <param name="IsDynamic">Whether the bound center tracks a dynamic-transform slot (<see cref="Slot"/>) rather than
/// being a fixed world-space point.</param>
/// <param name="Center">A STATIC instance's finite world-space bound center; a DYNAMIC instance's finite pre-dynamic
/// offset, world-axis by default or rotated with its slot when <see cref="BoundInSlotFrame"/>.</param>
/// <param name="Radius">The finite, non-negative bound radius (post-dynamic local geometry folded in for a dynamic
/// instance).</param>
/// <param name="Slot">The dynamic-transform slot index; meaningless when <see cref="IsDynamic"/> is <see langword="false"/>.</param>
/// <param name="Active">Whether the instance contributes to the field. A PARKED instance (<see langword="false"/>)
/// remains an addressable program entry, but the walk skips it (the packed bound carries a negative-radius sentinel —
/// see <see cref="SdfProgram"/>) and the bake gives it no group.</param>
/// <param name="BakeUnion">The bake union a static instance is a member of (<see cref="SdfProgramBuilder.BeginBakeUnion"/>),
/// by an ordinal its emitter assigns, or -1 for none; only equality between two instances' ordinals means anything. The
/// baked-mesh path's group of one rigid copy is a run of adjacent instances of one union, so shapes that share a face
/// bake as their union rather than as meshes fighting over the face. An emission may stand an instance of no union
/// between two members (<see cref="SdfProgramBuilder.BeginInstance"/>'s <c>apart</c>); the field graph schedules it
/// past the union's later members where that order cannot be observed, and otherwise it stays and splits the union
/// there (<see cref="SdfFieldGraph"/>). Meaningless for a dynamic instance, whose group is its slot's unless
/// <see cref="BakesSeparately"/>.</param>
/// <param name="Detail">The finest feature, in world units, the instance carries that its bound does not imply, such as an
/// embossed glyph's relief; zero for none. The bake contours the instance's region of its group (a static union, or a
/// dynamic slot's group in that slot's frame) at no coarser a spacing.</param>
public readonly record struct SdfInstanceRange(
    int First,
    int End,
    bool IsDynamic,
    Vector3 Center,
    float Radius,
    int Slot,
    bool Active = true,
    int BakeUnion = -1,
    float Detail = 0f
) {
    /// <summary>Gets whether the field is intersected with its declared box inside the instance's outer scope.</summary>
    public bool HasClosingBox { get; internal init; }
    /// <summary>The rectangular parts of the closing box that reach into adjacent pieces of the
    /// same field. A zero extent names the face axis. The tile's field still has to prove each
    /// patch solid before its box clips it.</summary>
    public ReadOnlyMemory<(Vector3 Low, Vector3 High)> SiblingFaces { get; internal init; }
    /// <summary>Gets whether every referenced slot is a rigid delta from authored rest. The mesh bakes those deltas at identity.</summary>
    public bool RestPoseSkin { get; init; }
    /// <summary>Gets whether this instance has its own bake while sharing its motion owner's transform.</summary>
    public bool BakesSeparately { get; init; }
    /// <summary>Gets whether the instance belongs to the same object as the instance declared just before it
    /// (<see cref="SdfProgramBuilder.BeginObject"/>): one placed creation, whatever groups its shapes, tiles, text and glass
    /// bake into. Its draws carry one object key, so a view reads no edge or overlap between them. It shapes no field and no
    /// bake.</summary>
    public bool JoinsPreviousObject { get; init; }
    /// <summary>Gets what the instance is, as its emitter names it across programs: its object's key
    /// (<see cref="SdfProgramBuilder.BeginObject(ulong)"/>) mixed with its place among that object's instances, so the
    /// same part of the same placed creation keeps its key whatever the programs before and around it hold. Zero for an
    /// instance of an object its emitter keyed nothing, or of none. It shapes no field and no bake: the mesh bake pairs a
    /// group of a new program with the group its part held before by it.</summary>
    public ulong Part { get; init; }
    /// <summary>Gets whether a dynamic bound's offset is expressed in its slot's rotating local frame.</summary>
    public bool BoundInSlotFrame { get; init; }
    /// <summary>Gets a static instance's world-axis box, where its emitter knows one tighter than its bound sphere's cube:
    /// the part of a static union whose surface the bake refines for this instance (<see cref="Detail"/>), so a long,
    /// thin member refines its own surface rather than its neighbours' across a cube its length wide.
    /// <see langword="null"/> where the sphere alone bounds the instance.</summary>
    public (Vector3 Low, Vector3 High)? Box { get; init; }
    /// <summary>Gets whether the instance's box (<see cref="Box"/>, or a dynamic instance's <see cref="Parts"/>) is
    /// fitted to its surface: the box holds the whole surface and little else, so the mesh bake contours over it as
    /// it stands instead of searching the bound for the surface. A search samples at a spacing its bound sets, and
    /// steps over a surface made of features thinner than that spacing, such as a line of glyphs' strokes. The
    /// builder declares it for an instance of text alone (<see cref="SdfProgramBuilder.Text"/>).</summary>
    public bool Fitted { get; init; }
    /// <summary>Gets a static instance's glyphs (<see cref="SdfProgramBuilder.Text"/>): the box their cells span and the
    /// spacing their strokes ask, which the mesh bake refines inside that box alone, whatever the rest of the instance
    /// declares (<see cref="Detail"/>). <see langword="null"/> for an instance with no glyph, or a dynamic one.</summary>
    public SdfGlyphSpan? Glyphs { get; init; }
    /// <summary>Gets the shapes the instance holds, each the box it occupies (a dynamic instance's in its own slot's frame,
    /// a static instance's in world axes) and the detail it declares (<see cref="SdfInstancePart"/>): the members its
    /// group's union lattice refines one by one, as a static union refines each instance's box, in place of the
    /// instance's bound. Empty where the instance's bound alone describes it.</summary>
    public IReadOnlyList<SdfInstancePart> Parts { get; init; } = [];
    /// <summary>Gets the cutters a dynamic instance holds that ride a slot of their own against the surface they cut, each
    /// the box the cutter occupies in its slot's frame (<see cref="SdfInstancePart"/>): an operand of the instance's group.
    /// The group's mesh is baked with each operand where its slot stands, snapped to a step of the group's tier, and is
    /// planned again when an operand moves a step; no vertex rides an operand's slot. A slot several entries name is one
    /// operand. Empty for an instance with no moving cutter.</summary>
    public IReadOnlyList<SdfInstancePart> Operands { get; init; } = [];
    /// <summary>Gets the displacement a static instance's draws are moved by as they are drawn: a height field's heights
    /// over its baked reference (<see cref="SdfProgramBuilder.HeightField"/>), or a sheet's node offsets over a mesh baked
    /// at rest (<see cref="SdfProgramBuilder.BeginDisplaced"/>), bound by <see cref="SdfProgram.Displacements"/>;
    /// <see langword="null"/> for an instance drawn as it was baked.</summary>
    public SdfDisplacement? Displacement { get; init; }
    /// <summary>Gets a ball, in world space, certified wholly inside the solid that the object this static instance
    /// belongs to draws, so a viewpoint outside the ball sees nothing that lies behind it (<see cref="SdfSolidCore"/>).
    /// The mesh bake's demand counts no demand point a core hides a box from. <see langword="null"/> for none.</summary>
    public SdfSolidCore? Core { get; init; }
}
