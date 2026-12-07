namespace Puck.SdfVm;

/// <summary>
/// The layout of the posed vertices and the pose table they are laid out by, which the residency's tables write
/// (<c>SdfWorldTables</c>), the pose kernel fills (<c>passes/sdf-mesh-pose.comp.hlsl</c>) and every reader of a mesh
/// vertex fetches from (<c>sdfMeshWorldVertexOf</c> in <c>frame/sdf-mesh.hlsli</c>); <see cref="SdfIsaHlsl"/> writes each
/// constant into the kernels.
/// <para>
/// A posed draw is one whose record deforms its mesh every frame: a skin (<see cref="SdfMeshRecord.SkinFlag"/>) or a
/// displacement (<see cref="SdfMeshRecord.DisplacementWord"/>). Each upload poses every posed draw's vertices once a pose
/// set: the shared transform rows, then each distinct pose overlay the frame's views carry
/// (<c>SdfPoseOverlay.SetOf</c>). A set holds every posed draw's vertices one run after another, in staged-row order, so
/// a view reads a draw's vertex at its set's first vertex plus the draw's first plus the vertex.
/// </para>
/// <para>
/// A bent draw (<see cref="SdfMeshRecord.BendFlag"/>) keeps its rigid vertices, which its readers place themselves, and
/// takes one place in a set for its lean: the lateral reach its bend shears its vertices by this frame, sampled once at
/// its root from the flow it bends by, as two floats (then two zero words). Its readers fetch the lean and bend each
/// vertex by it, so no raster stage or shaded pixel samples the flow per vertex.
/// </para>
/// <para>
/// The pose table is words: one a staged draw, the draw's first vertex in a set, its lean's place with
/// <see cref="BendFlag"/> set for a bent draw, or <see cref="Unposed"/> for a rigid draw; then the job count; then the
/// jobs, <see cref="JobWords"/> words each (the draw, its first vertex the job poses, how many it poses, at most
/// <see cref="GroupSize"/>, and that vertex's place in a set; a job of bent draws holds <see cref="BendJob"/> for its first
/// vertex and poses the leans of that many consecutive staged draws from its draw, at consecutive places), one pose kernel
/// group each; then the <see cref="FlowWords"/> words of the flow the leans are posed under (the flow clock, then the four
/// world lanes, as float bits); then a row of four words a set (its overlay's first slot, slot count and first overlay
/// row, all zero for the shared rows, and the set's first vertex). The pose kernel's pushed index holds the staged draws,
/// the word of the job count, below <see cref="SdfKernelInterfaces.MeshLevelShift"/> and the set above it.
/// </para>
/// </summary>
public static class SdfMeshPosed {
    /// <summary>The pose table bit of a bent draw's word, whose other bits are its lean's place in a set. A posed
    /// draw's first vertex stays below it.</summary>
    public const uint BendFlag = 0x80000000u;
    /// <summary>The first-vertex word of a job that poses the leans of consecutive bent draws.</summary>
    public const uint BendJob = uint.MaxValue;
    /// <summary>The words of the flow the leans are posed under, after the jobs: the flow clock and the four world lanes,
    /// padded to a whole vector.</summary>
    public const int FlowWords = 8;
    /// <summary>The words of one posed vertex: its world position as three floats, then its world normal (the normal rows'
    /// image of its object normal) as one word of two 16-bit signed octahedral coordinates, the code a mesh's own vertex
    /// normals carry (<c>SdfMeshVertexGrid.NormalCode</c>), so a unit direction within 7e-5 radians (0.004
    /// degrees, the measured worst of the code) of the normal and +z for a zero one.</summary>
    public const int VertexWords = 4;
    /// <summary>The pose table word of a draw that is not posed: a reader poses its vertices itself, under its pose and
    /// carry alone.</summary>
    public const uint Unposed = uint.MaxValue;
    /// <summary>The words of one pose job in the pose table.</summary>
    public const int JobWords = 4;
    /// <summary>The vertices one pose job poses at most: the pose kernel's threads per group.</summary>
    public const uint GroupSize = 64u;
}
