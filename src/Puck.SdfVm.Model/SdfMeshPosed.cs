namespace Puck.SdfVm;

/// <summary>
/// The layout of the posed vertices and the pose table they are laid out by, which the residency's tables write
/// (<c>SdfWorldTables</c>), the pose kernel fills (<c>passes/sdf-mesh-pose.comp.hlsl</c>) and every reader of a mesh
/// vertex fetches from (<c>sdfMeshWorldVertexOf</c> in <c>frame/sdf-mesh.hlsli</c>); <see cref="SdfIsaHlsl"/> writes each
/// constant into the kernels.
/// <para>
/// A posed draw is one whose record deforms its mesh every frame: a skin (<see cref="SdfMeshRecord.SkinFlag"/>) or a
/// displacement (<see cref="SdfMeshRecord.DisplacementWord"/>). A set holds every posed draw's vertices: the shared
/// transform rows', then one set for each distinct pose overlay the frame's views carry (<c>SdfPoseOverlay.SetOf</c>).
/// Each posed draw keeps a run of a set's places for as long as it is posed with the same vertex count
/// (<c>SdfMeshPosedRows</c>), so a view reads a draw's vertex at its set's first place plus the draw's first plus the
/// vertex, and an upload poses, once a set, only the draws whose inputs moved since the buffer it writes last held them.
/// </para>
/// <para>
/// A bent draw (<see cref="SdfMeshRecord.BendFlag"/>) keeps its rigid vertices, which its readers place themselves, and
/// takes one place in a set for its lean. The two float pairs hold the current and preceding lateral reach sampled at
/// their respective roots. Reprojection uses the second pair when the view's preceding flow matches the header in the
/// bound posed buffer, written by the same dispatch that poses the rows.
/// </para>
/// <para>
/// The pose table is words: one a row of the draw region's capacity, the draw's first place in a set, its lean's place
/// with <see cref="BendFlag"/> set for a bent draw, or <see cref="Unposed"/> for a rigid draw; then the
/// <see cref="HeaderWords"/> header words (the open upload's job count and the word its jobs start at); then the
/// <see cref="FlowWords"/> words of the current and preceding flows (each a clock and four world lanes as float bits),
/// then a row of four words a set (its overlay's first slot, slot count and first overlay row, all zero for
/// the shared rows, and the set's first place); then the open upload's jobs, <see cref="JobWords"/> words each (the draw,
/// its first vertex the job poses, how many it poses, at most <see cref="GroupSize"/>, and that vertex's place in a set; a
/// job of bent draws holds <see cref="BendJob"/> for its first vertex and poses the leans of that many consecutive staged
/// draws from its draw, at consecutive places), one pose kernel group each. The pose kernel's pushed index holds the
/// header's word below <see cref="SdfKernelInterfaces.MeshLevelShift"/> and the set above it.
/// </para>
/// </summary>
public static class SdfMeshPosed {
    /// <summary>The pose table bit of a bent draw's word, whose other bits are its lean's place in a set. A posed
    /// draw's first vertex stays below it.</summary>
    public const uint BendFlag = 0x80000000u;
    /// <summary>The first-vertex word of a job that poses the leans of consecutive bent draws.</summary>
    public const uint BendJob = uint.MaxValue;
    /// <summary>The words naming one flow, its clock and four world lanes.</summary>
    public const int FlowInputWords = 5;
    /// <summary>The words naming both flows, padded to a whole vector.</summary>
    public const int FlowWords = 12;
    /// <summary>The flow's first padding word, which the pose audit (world.mesh.posed) sets to the posed vertices' pair the
    /// stamps start at, zero while it is disarmed; the next word is the upload that stamps.</summary>
    public const int StampBaseWord = 10;
    /// <summary>The posed buffer's header in pairs of words. It holds the preceding flow, padded to two places.</summary>
    public const int PosedHeaderPairs = 4;
    /// <summary>The pose table's header words, after the per-row words: the open upload's job count, then the word its
    /// jobs start at.</summary>
    public const int HeaderWords = 2;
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
