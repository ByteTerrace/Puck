using System.Numerics;
using Puck.Shaders;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void BakeInputRowsKeepSampleOffsetsAndSavedPosesWithoutTrailingGridStorage(bool withPoses) {
        Vector4[] points = [new(w: 14f, x: 11f, y: 12f, z: 13f), new(w: 24f, x: 21f, y: 22f, z: 23f)];
        Vector4[] poses = [new(w: 1f, x: 0f, y: 0f, z: 0f), new(w: 0f, x: 31f, y: 32f, z: 33f), new(w: 1f, x: 0f, y: 0f, z: 0f), Vector4.Zero];
        SdfMeshBakeRequest[] lattices = [
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (3, 1, 1), Selector: -1, Gradients: false),
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (2, 1, 1), Selector: -2, Gradients: false) { Points = points },
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (7, 1, 1), Selector: -3, Gradients: false),
        ];
        var batch = new SdfMeshBakeBatch(Lattices: lattices, Tickets: ["grid", "points", "trailing-grid"]) {
            Poses = (withPoses ? [(0, ReadOnlyMemory<Vector4>.Empty), (2, poses), (0, ReadOnlyMemory<Vector4>.Empty)] : []),
        };
        var untouched = new Vector4(value: -123f);
        var input = Enumerable.Repeat(element: untouched, count: batch.InputRows).ToArray();
        // The former full samples-plus-poses representation remains an independent layout witness.
        var full = Enumerable.Repeat(count: (12 + (withPoses ? 4 : 0)), element: untouched).ToArray();

        Assert.Equal(expected: 12, actual: batch.Samples);
        Assert.Equal(expected: (withPoses ? 16 : 5), actual: batch.InputRows);
        Assert.True(condition: batch.WritePoints(table: full));
        Assert.True(condition: batch.WritePoints(table: input));
        Assert.Equal(expected: full[..input.Length], actual: input);
        Assert.Equal(expected: points, actual: input[3..5]);
        Assert.All(collection: input[..3], action: row => Assert.Equal(actual: row, expected: untouched));
        Assert.Equal(expected: new Vector3(x: 11f, y: 12f, z: 13f), actual: lattices[1].SampleAt(local: 0));
        Assert.Equal(expected: new Vector3(x: 21f, y: 22f, z: 23f), actual: lattices[1].SampleAt(local: 1));
        if (withPoses) {
            Assert.Equal(expected: 12, actual: batch.PoseBase(lattice: 1));
            Assert.Equal(expected: 16, actual: batch.PoseBase(lattice: 2));
            Assert.All(collection: input[5..12], action: row => Assert.Equal(actual: row, expected: untouched));
            Assert.Equal(expected: poses, actual: input[12..]);
        } else {
            Assert.All(collection: full[5..], action: row => Assert.Equal(actual: row, expected: untouched));
        }

        var grid = new SdfMeshBakeBatch(Lattices: lattices.Select(selector: static lattice => lattice with { Points = ReadOnlyMemory<Vector4>.Empty }).ToArray(), Tickets: []);

        Assert.Equal(expected: 12, actual: grid.Samples);
        Assert.Equal(expected: 0, actual: grid.InputRows);
        Assert.False(condition: grid.WritePoints(table: Span<Vector4>.Empty));
    }

    // A surface lattice's edge rows follow every sample and pose, each surface lattice's after the earlier ones', so the
    // kernel reads a row's edge at the lattice's EdgeBase plus the row; a lattice that asks no gradients holds no edges.
    [Fact]
    public void SurfaceEdgeRowsFollowEverySampleAndPose() {
        Vector4[] points = [new(w: 1f, x: 1f, y: 2f, z: 3f), new(w: 1f, x: 4f, y: 5f, z: 6f)];
        Vector4[] edges = [Vector4.Zero, new(w: 0f, x: 1f, y: 2f, z: 0.5f)];
        Vector4[] later = [new(w: 0f, x: 9f, y: 8f, z: 0.25f)];
        Vector4[] poses = [new(w: 1f, x: 0f, y: 0f, z: 0f), Vector4.Zero];
        SdfMeshBakeRequest[] lattices = [
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (2, 1, 1), Selector: -1, Gradients: true) { Points = points, Edges = edges },
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (3, 1, 1), Selector: -2, Gradients: false) { Points = points.Concat(second: points[..1]).ToArray(), Edges = later },
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (1, 1, 1), Selector: -3, Gradients: true) { Points = points[..1], Edges = later },
        ];
        var batch = new SdfMeshBakeBatch(Lattices: lattices, Tickets: ["first", "values", "last"]) { Poses = [(0, poses)] };
        var input = new Vector4[batch.InputRows];

        Assert.True(condition: lattices[0].Searches);
        Assert.False(condition: lattices[1].Searches);
        Assert.Equal(expected: 6, actual: batch.Samples);
        Assert.Equal(expected: 8, actual: batch.EdgeBase(lattice: 0));
        Assert.Equal(expected: 10, actual: batch.EdgeBase(lattice: 2));
        Assert.Equal(expected: 11, actual: batch.InputRows);
        Assert.True(condition: batch.WritePoints(table: input));
        Assert.Equal(expected: poses, actual: input[6..8]);
        Assert.Equal(expected: edges, actual: input[8..10]);
        Assert.Equal(expected: later, actual: input[10..]);
    }

    // A lattice's selection runs follow every sample, pose and edge row, each lattice's after the earlier ones', and the
    // record the dispatch writes names the same rows the table holds them at: its selection word (offset 28) the runs'
    // first row, its height word (offset 36) a searching lattice's edge rows, its mode word's high half the run count
    // (SdfMeshBakeLattice).
    [Fact]
    public void SelectionRunsFollowEveryEdgeRowAndTheRecordNamesEachBase() {
        Vector4[] points = [new(w: 1f, x: 1f, y: 2f, z: 3f), new(w: 1f, x: 4f, y: 5f, z: 6f)];
        Vector4[] edges = [Vector4.Zero, new(w: 0f, x: 1f, y: 2f, z: 0.5f)];
        Vector4[] poses = [new(w: 1f, x: 0f, y: 0f, z: 0f), Vector4.Zero];
        var split = SdfMeshBakeSelection.Of(instances: [2, 3, 7]);
        var single = SdfMeshBakeSelection.Run(first: 5, count: 1);
        SdfMeshBakeRequest[] lattices = [
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (2, 1, 1), Selector: 1, Gradients: true) { Points = points, Edges = edges, Selection = split },
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (3, 1, 1), Selector: SdfMeshBakeGroup.WorldSelector, Gradients: false),
            new(Origin: Vector3.Zero, Cell: Vector3.One, Dims: (1, 1, 1), Selector: -6, Gradients: false) { Points = points[..1], Selection = single },
        ];
        var batch = new SdfMeshBakeBatch(Lattices: lattices, Tickets: ["searching", "world", "points"]) { Poses = [(0, poses)] };
        var input = new Vector4[batch.InputRows];

        Assert.Equal(expected: 6, actual: batch.Samples);
        Assert.Equal(expected: 8, actual: batch.EdgeBase(lattice: 0));
        Assert.Equal(expected: 10, actual: batch.SelectionBase(lattice: 0));
        Assert.Equal(expected: 12, actual: batch.SelectionBase(lattice: 2));
        Assert.Equal(expected: 13, actual: batch.InputRows);
        Assert.True(condition: batch.WritePoints(table: input));
        Assert.Equal(expected: edges, actual: input[8..10]);
        Assert.Equal(expected: [new Vector4(x: 2f, y: 2f, z: 0f, w: 0f), new Vector4(x: 7f, y: 1f, z: 0f, w: 0f)], actual: input[10..12]);
        Assert.Equal(expected: new Vector4(x: 5f, y: 1f, z: 0f, w: 0f), actual: input[12]);

        var block = new byte[SdfMeshBakeBlock.SizeBytes];
        var records = (int)SdfWorldInterfaces.MeshBakeParameters.BlockOffsetOf(member: SdfWorldPackage.MeshBakeLattices);
        uint Word(int lattice, int offset) => BitConverter.ToUInt32(value: block, startIndex: (records + (lattice * SdfMeshBakeLattice.Rows * 16) + offset));

        SdfMeshBakeBlock.Write(block: block, batch: batch, instanceMaskWordCount: 1u, workCounterRow: 0u, workCounterDetailRow: 0u);
        Assert.Equal(expected: 10u, actual: Word(lattice: 0, offset: 28));
        Assert.Equal(expected: 8u, actual: Word(lattice: 0, offset: 36));
        Assert.Equal(expected: SdfMeshBakeLattice.ModeWord(mode: SdfMeshBakeLattice.ModeGradients, plane: SdfMeshBakeLattice.SearchFlag, runs: 2), actual: Word(lattice: 0, offset: 44));
        Assert.Equal(expected: SdfMeshBakeLattice.WorldSelection, actual: Word(lattice: 1, offset: 28));
        Assert.Equal(expected: 1u, actual: Word(lattice: 1, offset: 36));
        Assert.Equal(expected: 0u, actual: (Word(lattice: 1, offset: 44) >> SdfMeshBakeLattice.RunShift));
        Assert.Equal(expected: 12u, actual: Word(lattice: 2, offset: 28));
        Assert.Equal(expected: SdfMeshBakeLattice.ModeWord(mode: SdfMeshBakeLattice.ModePoints, plane: 0u, runs: 1), actual: Word(lattice: 2, offset: 44));
    }
}
