using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The layout of one lattice's record in the mesh bake's pass block (<see cref="SdfWorldPackage.MeshBakeLattices"/>),
/// which <c>SdfMeshBakeBlock.WriteLattice</c> writes and the bake kernels read (<c>sdf-mesh-bake-mask.comp.hlsl</c>,
/// <c>sdf-mesh-bake-stage.hlsli</c>). The constants here reach the kernels through the generated <c>isa/sdf-isa.hlsli</c>
/// (<see cref="SdfIsaHlsl"/>); the word table below is the one description both sides cite. Offsets are bytes into the
/// record, <see cref="Rows"/> rows of four 32-bit words:
/// <list type="table">
/// <item><term>0, 4, 8</term><description>The first sample's position (float3): in world space, or in its frame slot's
/// frame (offset 60).</description></item>
/// <item><term>12</term><description>The lattice's first sample in the dispatch; the samples of a dispatch's lattices
/// lie back to back.</description></item>
/// <item><term>16, 20, 24</term><description>A grid's spacing along each axis (float3). A points lattice's tap spacing
/// at 16 and the field's step scale its edge searches prove an edge empty by at 20, and the surface iso-value at 24 (floats).</description></item>
/// <item><term>28</term><description>The selection: <see cref="WorldSelection"/> for a lattice that samples the segments
/// no instance owns, otherwise the point-table row its selected instances' runs start at
/// (<c>SdfMeshBakeBatch.SelectionBase</c>), one run a row of exact float values (first instance, count, 0, 0).</description></item>
/// <item><term>32</term><description>The samples along X.</description></item>
/// <item><term>36</term><description>The samples along Y; for a lattice that searches edges (<see cref="SearchFlag"/>),
/// whose rows are one wide, the point-table row its edge rows start at instead (<c>SdfMeshBakeBatch.EdgeBase</c>).</description></item>
/// <item><term>40</term><description>The samples the dispatch writes for the lattice.</description></item>
/// <item><term>44</term><description>The mode word: the mode in <see cref="ModeMask"/> (<see cref="ModeGrid"/>,
/// <see cref="ModeBlocks"/>, <see cref="ModePoints"/>, <see cref="ModeGradients"/>); from <see cref="PlaneShift"/>, in
/// <see cref="PlaneMask"/>, a grid slab's first plane, a block slab's block depth or, for a gradient lattice,
/// <see cref="SearchFlag"/>; from <see cref="RunShift"/>, the selection's run count, zero for the world
/// selection.</description></item>
/// <item><term>48</term><description>The point-table row its group's poses start at (<c>SdfMeshBakeBatch.PoseBase</c>).</description></item>
/// <item><term>52, 56</term><description>The poses' first slot and how many slots they cover.</description></item>
/// <item><term>60</term><description>The frame slot the lattice lies in (signed), negative for none.</description></item>
/// <item><term>64, 68</term><description>The lettering stroke rule's cell and stroke (floats).</description></item>
/// <item><term>72</term><description>A split lattice's first grid sample shifted left one, its low bit set where it
/// reads the frame's live poses.</description></item>
/// <item><term>76</term><description>Its output's first word shifted left two, above the output mode.</description></item>
/// </list>
/// The point table the rows at 28, 36 and 48 name lays out, in order, each lattice's own points or block corners at its
/// first sample, then every lattice's poses, then every searching lattice's edge rows, then every lattice's selection
/// (<c>SdfMeshBakeBatch.PointRuns</c>).
/// </summary>
public static class SdfMeshBakeLattice {
    /// <summary>The rows of four 32-bit words one lattice's record takes.</summary>
    public const int Rows = SdfWorldPackage.MeshBakeLatticeRows;
    /// <summary>The selection word (offset 28) of a lattice that samples the segments no instance owns; no point-table row
    /// reaches it.</summary>
    public const uint WorldSelection = 0x80000000u;
    /// <summary>The mode word's bits that hold the lattice's mode.</summary>
    public const uint ModeMask = 0x3u;
    /// <summary>The mode of a grid slab, every sample of its planes sampled.</summary>
    public const uint ModeGrid = 0u;
    /// <summary>The mode of a block slab, its blocks' samples alone, each block placed by its point-table row.</summary>
    public const uint ModeBlocks = 1u;
    /// <summary>The mode of a points lattice that measures no gradient, each sample at its point-table row.</summary>
    public const uint ModePoints = 2u;
    /// <summary>The mode of a points lattice that measures gradients, which may also search its rows' edges.</summary>
    public const uint ModeGradients = 3u;
    /// <summary>The shift of the mode word's plane field.</summary>
    public const int PlaneShift = 2;
    /// <summary>The plane field's bits, after <see cref="PlaneShift"/>.</summary>
    public const uint PlaneMask = 0x3FFFu;
    /// <summary>The plane field's flag, on a <see cref="ModeGradients"/> lattice, that it searches its rows' edges.</summary>
    public const uint SearchFlag = 0x1u;
    /// <summary>The shift of the mode word's selection run count, which takes the bits above the plane field.</summary>
    public const int RunShift = 16;
    /// <summary>The most runs a selection holds, which the mode word's high half names.</summary>
    public const int MaxRuns = ((1 << (32 - RunShift)) - 1);
    /// <summary>The planes a final lattice holds at most along Z: as many as the plane field names.</summary>
    public const int MaxSlabPlanes = ((int)PlaneMask + 1);

    /// <summary>Packs a lattice's mode word (offset 44).</summary>
    /// <param name="mode">The lattice's mode, one of <see cref="ModeGrid"/> to <see cref="ModeGradients"/>.</param>
    /// <param name="plane">The plane field: a slab's first plane, a block slab's depth, or <see cref="SearchFlag"/>.</param>
    /// <param name="runs">The selection's run count.</param>
    /// <returns>The word.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> passes <see cref="ModeMask"/>,
    /// <paramref name="plane"/> passes <see cref="PlaneMask"/>, or <paramref name="runs"/> is negative or passes
    /// <see cref="MaxRuns"/>.</exception>
    public static uint ModeWord(uint mode, uint plane, int runs) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: mode, other: ModeMask);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: plane, other: PlaneMask);
        ArgumentOutOfRangeException.ThrowIfNegative(value: runs);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: runs, other: MaxRuns);

        return (mode | (plane << PlaneShift) | (((uint)runs) << RunShift));
    }
}
