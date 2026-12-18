using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfCrossingPacketLawTests {
    [Fact]
    public void EveryPairOfFacesKeepsExactlyTheEdgesOwnedByTheCell() {
        for (var mask = 0; (mask < 256); mask++) {
            for (var high = 0; (high < 8); high++) {
                var input = 0x3f800000u | ((uint)(high << 16));
                var expected = 0x80000000u;

                if (mask is not (0 or 255)) { expected |= ((uint)mask); }
                for (var corner = 0; (corner < 8); corner++) {
                    var inside = (mask >> corner) & 1;

                    if (inside != 0) { input |= (1u << ((corner & 6) + (8 * (corner & 1)))); }
                    if ((corner & ~high) != 0) { continue; }
                    for (var axis = 0; (axis < 3); axis++) {
                        var step = (1 << axis);

                        if (((corner & step) != 0) || (((mask >> (corner + step)) & 1) == inside)) { continue; }
                        expected |= (1u << (((axis + 1) * 8) + corner));
                    }
                }
                Assert.Equal(expected: expected, actual: SdfSampledLattice.CrossingsOf(input: input));
            }
        }
    }
    // Compare against an independent dense walk. Each set of four X lines spans many
    // unaligned sign words. The axis planes leave 225 or 256 mixed cells, on opposite
    // sides of the dispatch threshold, and the sloping plane cuts multiple cells per row.
    [Theory]
    [InlineData(15, 0)]
    [InlineData(16, 0)]
    [InlineData(16, 1)]
    [InlineData(16, 2)]
    [InlineData(16, 3)]
    public void OnlyMixedFineCellsReachTheDeviceInDenseOrder(int split, int axis) {
        float Field(Vector3 p) => ((axis == 3) ? ((((4f * p.X) + p.Y) - (2f * p.Z)) - 1.5f) : (p[axis] - 0.5f));
        static Vector3 Offset(int i) => new(x: i & 1, y: (i >> 1) & 1, z: (i >> 2));
        var values = new float[8];

        for (var i = 0; (i < 8); i++) { values[i] = Field(p: Offset(i: i)); }
        using var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, 2, 2, values, new int[8]);

        for (var rows = lattice.Refine(split, [new(Vector3.Zero, Vector3.One, split, Bound: true)]); !rows.IsEmpty; rows = lattice.RefineNear()) {
            var answers = new float[rows.Length];

            for (var i = 0; (i < answers.Length); i++) {
                var p = rows.Span[i];

                answers[i] = Field(p: new(x: p.X, y: p.Y, z: p.Z));
            }
            lattice.AnswerRefinement(0, answers, new int[answers.Length]);
        }
        Assert.Equal(expected: split, actual: lattice.Refinement);
        var expected = new List<uint>();

        for (var z = 0; (z < split); z++) {
            for (var y = 0; (y < split); y++) {
                for (var x = 0; (x < split); x++) {
                    var input = 0x3f800000u;
                    var inside = 0;

                    for (var i = 0; (i < 8); i++) {
                        if (Field(p: ((new Vector3(x: x, y: y, z: z) + Offset(i: i)) / split)) >= 0f) { continue; }
                        input |= (1u << ((i & 6) + (8 * (i & 1))));
                        inside++;
                    }
                    if (inside is 0 or 8) { continue; }
                    if ((x + 1) == split) { input |= (1u << 16); }
                    if ((y + 1) == split) { input |= (1u << 17); }
                    if ((z + 1) == split) { input |= (1u << 18); }
                    expected.Add(item: input);
                }
            }
        }
        var queue = new SdfGeometryPackets();

        lattice.Geometry = queue;
        using var run = lattice.BeginSurfaceRowsPlan();
        var actual = new List<uint>();

        while (!run.Advance(budget: WorkBudget.Until(deadline: 1))) {
            if (queue.Pending is not { } packet) { continue; }
            Assert.Equal(expected: SdfGeometryKind.Crossings, actual: packet.Kind);
            for (var i = 0; (i < packet.Rows); i++) {
                actual.Add(item: packet.Input.Span[i]);
                packet.Output.Span[i] = SdfSampledLattice.CrossingsOf(input: packet.Input.Span[i]);
            }
            packet.Answer();
        }
        if (axis != 3) { Assert.Equal(expected: ((split + 1) * (split + 1)), actual: lattice.CrossingEdgeCount); }
        if (expected.Count < 256) { Assert.Empty(collection: actual); } else { Assert.Equal(actual: actual, expected: expected); }
    }
    // One crossed coarse cell on every X line. The last packet either crosses the device threshold
    // with a non-vector multiple, or falls just below it and finishes through the direct path.
    [Theory]
    [InlineData(258, 258, 513)]
    [InlineData(259, 256, 0)]
    public void PacketBoundariesKeepEveryGradientAndEveryDistinctEdgeInOrder(int y, int z, int tail) {
        var account = new Ledger();

        using (var direct = Plane(account: account, y: y, z: z))
        using (var stepped = Plane(account: account, y: y, z: z)) {
            var queue = new SdfGeometryPackets(observer: account);

            stepped.Geometry = queue;
            Assert.Equal(expected: 0L, actual: direct.CrossingWorkspaceBytes);
            Assert.Equal(expected: (12L * SdfGeometryPackets.MaxRows), actual: stepped.CrossingWorkspaceBytes);

            using var run = stepped.BeginSurfaceRows();
            var dispatched = 0;

            while (!run.Advance(budget: WorkBudget.Unbounded)) {
                var packet = queue.Pending;

                Assert.NotNull(@object: packet);
                Assert.Equal(expected: SdfGeometryKind.Crossings, actual: packet.Kind);
                Assert.Equal(expected: ((dispatched == 0) ? SdfGeometryPackets.MaxRows : tail), actual: packet.Rows);
                for (var i = 0; (i < packet.Rows); i++) {
                    var row = (dispatched + i);
                    var high = 1u | (((row % (y - 1)) == (y - 2)) ? 2u : 0u) | (((row / (y - 1)) == (z - 2)) ? 4u : 0u);

                    Assert.Equal(expected: 0x3f800055u | (high << 16), actual: packet.Input.Span[i]);
                    packet.Output.Span[i] = SdfSampledLattice.CrossingsOf(input: packet.Input.Span[i]);
                }
                dispatched += packet.Rows;
                packet.Answer();
            }
            Assert.Null(@object: queue.Pending);
            Assert.Equal(actual: dispatched, expected: (SdfGeometryPackets.MaxRows + tail));
            Assert.Equal(expected: (y * z), actual: stepped.CrossingEdgeCount);
            var (points, edges) = direct.SurfaceRows();
            Assert.Equal(expected: ((3 * y) * z), actual: points.Length);
            Assert.True(condition: points.Span.SequenceEqual(other: stepped.ListedSurfaceRows.Points.Span));
            Assert.True(condition: edges.Span.SequenceEqual(other: stepped.ListedSurfaceRows.Edges.Span));
        }
        Assert.Equal(expected: 0L, actual: account.Bytes);
    }
    [InlineData(false, 0u)]
    [InlineData(true, 0u)]
    [InlineData(true, 0x80000000u)]
    [Theory]
    public void CancellingOrFailingAQueuedSelectionReturnsBothBuffers(bool malformed, uint answer) {
        var account = new Ledger();

        using (var lattice = Plane(account: account, y: 33, z: 33)) {
            var queue = new SdfGeometryPackets(observer: account);

            lattice.Geometry = queue;
            Assert.Throws<InvalidOperationException>(testCode: () => lattice.PlanSurfaceRows());
            Assert.Throws<InvalidOperationException>(testCode: () => lattice.SurfaceRows());
            Assert.Throws<InvalidOperationException>(testCode: () => lattice.Contour());

            var run = lattice.BeginSurfaceRowsPlan();
            long charged;

            using (run) {
                Assert.False(condition: run.Advance(budget: WorkBudget.Unbounded));
                var packet = queue.Pending;

                Assert.NotNull(@object: packet);
                Assert.Equal(expected: 1024, actual: packet.Rows);
                Assert.False(condition: run.Advance(budget: WorkBudget.Unbounded));
                Assert.Same(expected: packet, actual: queue.Pending);
                charged = account.Bytes;
                if (malformed) {
                    packet.Output.Span.Fill(value: answer);
                    packet.Answer();
                    Assert.Throws<InvalidOperationException>(testCode: () => run.Advance(budget: WorkBudget.Unbounded));
                }
            }
            Assert.Null(@object: queue.Pending);
            Assert.Equal(expected: (lattice.CrossingWorkspaceBytes + (8L * 1024)), actual: (charged - account.Bytes));
        }
        Assert.Equal(expected: 0L, actual: account.Bytes);
    }

    private static SdfSampledLattice Plane(int y, int z, Ledger account) {
        var values = new float[((2 * y) * z)];

        for (var i = 0; (i < values.Length); i++) { values[i] = ((i & 1) - 0.5f); }
        return new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, y, z, values, new int[values.Length], observer: account);
    }

    private sealed class Ledger : IAllocationObserver {
        public long Bytes { get; private set; }

        public void Change(long bytes, MemoryBacking backing) => Bytes += bytes;
    }
}
