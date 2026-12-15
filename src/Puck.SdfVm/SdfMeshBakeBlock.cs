using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Shaders;
using static Puck.Shaders.ShaderParameterWriter;

namespace Puck.SdfVm;

/// <summary>Writes the mask and sampling parameters of one mesh-bake dispatch, independently of view rendering.</summary>
public static class SdfMeshBakeBlock {
    internal const int LatticeBytes = (SdfMeshBakeLattice.Rows * 16);
    // The mesh bake's own pass block, which its mask and sampler read in place of the world interface's.
    private static readonly ShaderPipelineParameterLayout Layout = SdfWorldInterfaces.MeshBakeParameters;
    private static readonly int BakeInstanceMaskWordCountOffset = Offset(member: SdfWorldPackage.InstanceMaskWordCount);
    private static readonly int BakeWorkCounterRowOffset = Offset(member: ShaderWorkCounters.Row);
    private static readonly int BakeWorkCounterDetailRowOffset = Offset(member: ShaderWorkCounters.DetailRow);
    private static readonly int MeshBakeLatticesOffset = Offset(member: SdfWorldPackage.MeshBakeLattices);
    private static readonly int MeshBakeCountOffset = Offset(member: SdfWorldPackage.MeshBakeCount);

    /// <summary>Gets the bytes of the mesh bake's pass block (<see cref="Write"/>), a multiple of 16.</summary>
    public static int SizeBytes => ((int)Layout.SizeBytes);

    private static int Offset(string member) =>
        ((int)Layout.BlockOffsetOf(member: member));

    internal static void WriteGeometry(Span<byte> block, int rows) {
        block.Clear();
        WriteUInt32(block: block, offset: BakeWorkCounterRowOffset, value: GpuKernelCounters.DisabledRow);
        WriteUInt32(block: block, offset: MeshBakeCountOffset, value: (uint)rows);
    }

    /// <summary>Writes the mesh bake's pass block (<see cref="SdfWorldInterfaces.MeshBakeParameters"/>), all its mask
    /// and sampler read beside the extent the node writes: the live program's instance-mask width, the pass's rows of the
    /// work counters, and each lattice one bake dispatch samples as one record of <see cref="SdfMeshBakeLattice.Rows"/>
    /// rows (<see cref="SdfWorldPackage.MeshBakeLattices"/>), whose words <see cref="SdfMeshBakeLattice"/> tables. The
    /// lattices' samples lie back to back, and every point-table row a record names comes from the batch's own layout
    /// (<see cref="SdfMeshBakeBatch.PoseBase"/>, <see cref="SdfMeshBakeBatch.EdgeBase"/>,
    /// <see cref="SdfMeshBakeBatch.SelectionBase"/>).</summary>
    /// <param name="block">The bake's pass block, at least <see cref="SizeBytes"/> bytes.</param>
    /// <param name="batch">The batch.</param>
    /// <param name="instanceMaskWordCount">The live program's instance-mask width, in words
    /// (<see cref="SdfPassValues.InstanceMaskWordCount"/>).</param>
    /// <param name="workCounterRow">The pass's row of the work counters (<see cref="ShaderWorkCounters.Row"/>).</param>
    /// <param name="workCounterDetailRow">The pass's first named detail row, zero for none
    /// (<see cref="ShaderWorkCounters.DetailRow"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="batch"/> holds more than
    /// <see cref="SdfWorldPackage.MeshBakeBatch"/> lattices, which the bake kernels' search assumes it never does, or a
    /// lattice whose first plane reaches <see cref="SdfMeshBakeLattice.MaxSlabPlanes"/> or whose selection holds more than
    /// <see cref="SdfMeshBakeLattice.MaxRuns"/> runs.</exception>
    public static void Write(Span<byte> block, SdfMeshBakeBatch batch, uint instanceMaskWordCount, uint workCounterRow, uint workCounterDetailRow) {
        ArgumentNullException.ThrowIfNull(argument: batch);
        if (batch.Lattices.Length > SdfWorldPackage.MeshBakeBatch) {
            throw new ArgumentException(message: $"A bake dispatch holds at most {SdfWorldPackage.MeshBakeBatch} lattices; this batch holds {batch.Lattices.Length}.", paramName: nameof(batch));
        }

        var first = 0u;
        var outputWord = 0u;

        WriteUInt32(block: block, offset: BakeInstanceMaskWordCountOffset, value: instanceMaskWordCount);
        WriteUInt32(block: block, offset: BakeWorkCounterRowOffset, value: workCounterRow);
        WriteUInt32(block: block, offset: BakeWorkCounterDetailRowOffset, value: workCounterDetailRow);
        WriteUInt32(block: block, offset: MeshBakeCountOffset, value: ((uint)batch.Lattices.Length));
        for (var index = 0; (index < batch.Lattices.Length); index++) {
            var lattice = batch.Lattices[index];
            var (poseFirst, poseRows) = ((index < batch.Poses.Length) ? batch.Poses[index] : (0, ReadOnlyMemory<Vector4>.Empty));
            WriteLattice(block.Slice(MeshBakeLatticesOffset + (index * LatticeBytes), LatticeBytes), in lattice,
                first, batch.PoseBase(lattice: index), poseFirst, poseRows.Length, selectionBase: batch.SelectionBase(lattice: index), outputWord: outputWord, edgeBase: batch.EdgeBase(lattice: index));
            outputWord += (uint)(lattice.OutputBytes / sizeof(uint));
            first += ((uint)lattice.Samples);
        }
    }

    // Packs one lattice's record, word for word as SdfMeshBakeLattice tables it (KEEP IN SYNC with that table and with
    // the record's readers, sdf-mesh-bake-mask.comp.hlsl and sdf-mesh-bake-stage.hlsli). `selectionBase` and `edgeBase`
    // are the point-table rows the batch's layout puts the lattice's selection runs and edge rows at; a lattice with no
    // selection or no search ignores the one it lacks.
    internal static void WriteLattice(Span<byte> block, in SdfMeshBakeRequest lattice, uint first, int poseBase, int poseFirst, int poseRowCount, int selectionBase, uint outputWord = 0, int edgeBase = 0) {
        var runs = (lattice.SamplesWorld ? 0 : lattice.Selection.RunCount);

        if (!lattice.SamplesWorld && (((uint)selectionBase) >= SdfMeshBakeLattice.WorldSelection)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(selectionBase), message: $"A lattice's selection starts below point-table row {SdfMeshBakeLattice.WorldSelection}; this one starts at {selectionBase}.");
        }
        if ((lattice.Slab >= SdfMeshBakeLattice.MaxSlabPlanes) || (runs > SdfMeshBakeLattice.MaxRuns)) {
            throw new ArgumentException(message: $"A bake lattice names its first plane in {SdfMeshBakeLattice.MaxSlabPlanes} planes and its selection in {SdfMeshBakeLattice.MaxRuns} runs; this one names plane {lattice.Slab} and {runs} runs.", paramName: nameof(lattice));
        }

        WriteVector3(block: block, offset: 0, value: lattice.Origin);
        WriteUInt32(block: block, offset: 12, value: first);
        WriteVector3(block: block, offset: 16, value: (lattice.Points.IsEmpty ? lattice.Cell : new Vector3(x: lattice.TapSpacing, y: lattice.StepScale, z: lattice.SurfaceIso)));
        WriteUInt32(block: block, offset: 28, value: (lattice.SamplesWorld ? SdfMeshBakeLattice.WorldSelection : ((uint)selectionBase)));
        WriteUInt32(block: block, offset: 32, value: ((uint)lattice.Dims.X));
        WriteUInt32(block: block, offset: 36, value: (lattice.Searches ? ((uint)edgeBase) : ((uint)lattice.Dims.Y)));
        WriteUInt32(block: block, offset: 40, value: (uint)lattice.Samples);
        var (mode, plane) = (!lattice.Points.IsEmpty ? ((lattice.Gradients ? SdfMeshBakeLattice.ModeGradients : SdfMeshBakeLattice.ModePoints), (lattice.Searches ? SdfMeshBakeLattice.SearchFlag : 0u))
            : !lattice.Blocks.IsEmpty ? (SdfMeshBakeLattice.ModeBlocks, ((uint)lattice.BlockDepth))
            : (SdfMeshBakeLattice.ModeGrid, ((uint)Math.Max(val1: 0, val2: lattice.Slab))));
        WriteUInt32(block: block, offset: 44, value: SdfMeshBakeLattice.ModeWord(mode: mode, plane: plane, runs: runs));

        WriteUInt32(block: block, offset: 48, value: ((uint)poseBase));
        WriteUInt32(block: block, offset: 52, value: ((uint)poseFirst));
        WriteUInt32(block: block, offset: 56, value: ((uint)(poseRowCount / 3)));
        WriteUInt32(block: block, offset: 60, value: unchecked((uint)lattice.FrameSlot));
        WriteVector4(block: block, offset: 64, value: new Vector4(x: lattice.Glyphs.Cell, y: lattice.Glyphs.Stroke, z: 0f, w: 0f));
        WriteUInt32(block, offset: 72, value: ((uint)lattice.Window.First << 1) | (lattice.LivePoses ? 1u : 0u));
        WriteUInt32(block, offset: 76, value: (outputWord << 2) | lattice.OutputMode);
    }
}
