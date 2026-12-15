using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfCrossingPacketLawTests {
    [Fact]
    public void EveryPairOfFacesKeepsExactlyTheEdgesOwnedByTheCell() {
        for (var mask = 0; mask < 256; mask++) {
            for (var high = 0; high < 8; high++) {
                var input = 0x3f800000u | (uint)(high << 16);
                var expected = 0x80000000u;
                if (mask is not (0 or 255)) { expected |= (uint)mask; }
                for (var corner = 0; corner < 8; corner++) {
                    var inside = (mask >> corner) & 1;
                    if (inside != 0) { input |= 1u << ((corner & 6) + 8 * (corner & 1)); }
                    if ((corner & ~high) != 0) { continue; }
                    for (var axis = 0; axis < 3; axis++) {
                        var step = 1 << axis;
                        if ((corner & step) != 0 || ((mask >> (corner + step)) & 1) == inside) { continue; }
                        expected |= 1u << ((axis + 1) * 8 + corner);
                    }
                }
                Assert.Equal(expected, SdfSampledLattice.CrossingsOf(input));
            }
        }
    }

    // One crossed coarse cell on every X line. The last packet either crosses the device threshold
    // with a non-vector multiple, or falls just below it and finishes through the direct path.
    [Theory]
    [InlineData(258, 258, 513)]
    [InlineData(259, 256, 0)]
    public void PacketBoundariesKeepEveryGradientAndEveryDistinctEdgeInOrder(int y, int z, int tail) {
        var account = new Ledger();
        using (var direct = Plane(y, z, account))
        using (var stepped = Plane(y, z, account)) {
            var queue = new SdfGeometryPackets(observer: account);
            stepped.Geometry = queue;
            Assert.Equal(0L, direct.CrossingWorkspaceBytes);
            Assert.Equal(12L * SdfGeometryPackets.MaxRows, stepped.CrossingWorkspaceBytes);

            using var run = stepped.BeginSurfaceRows();
            var dispatched = 0;
            while (!run.Advance(WorkBudget.Unbounded)) {
                var packet = queue.Pending;
                Assert.NotNull(packet);
                Assert.Equal(SdfGeometryKind.Crossings, packet.Kind);
                Assert.Equal(dispatched == 0 ? SdfGeometryPackets.MaxRows : tail, packet.Rows);
                for (var i = 0; i < packet.Rows; i++) {
                    Assert.Equal(0x3f870055u, packet.Input.Span[i]);
                    packet.Output.Span[i] = 0x80005555u;
                }
                dispatched += packet.Rows;
                packet.Answer();
            }
            Assert.Null(queue.Pending);
            Assert.Equal(SdfGeometryPackets.MaxRows + tail, dispatched);
            Assert.Equal(y * z, stepped.CrossingEdgeCount);
            var (points, edges) = direct.SurfaceRows();
            Assert.Equal(3 * y * z, points.Length);
            Assert.True(points.Span.SequenceEqual(stepped.ListedSurfaceRows.Points.Span));
            Assert.True(edges.Span.SequenceEqual(stepped.ListedSurfaceRows.Edges.Span));
        }
        Assert.Equal(0L, account.Bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellingOrFailingAQueuedSelectionReturnsBothBuffers(bool malformed) {
        var account = new Ledger();
        using (var lattice = Plane(33, 33, account)) {
            var queue = new SdfGeometryPackets(observer: account);
            lattice.Geometry = queue;
            Assert.Throws<InvalidOperationException>(() => lattice.PlanSurfaceRows());
            Assert.Throws<InvalidOperationException>(() => lattice.SurfaceRows());
            Assert.Throws<InvalidOperationException>(() => lattice.Contour());

            var run = lattice.BeginSurfaceRowsPlan();
            long charged;
            using (run) {
                Assert.False(run.Advance(WorkBudget.Unbounded));
                var packet = queue.Pending;
                Assert.NotNull(packet);
                Assert.Equal(1024, packet.Rows);
                Assert.False(run.Advance(WorkBudget.Unbounded));
                Assert.Same(packet, queue.Pending);
                charged = account.Bytes;
                if (malformed) {
                    packet.Output.Span.Clear();
                    packet.Answer();
                    Assert.Throws<InvalidOperationException>(() => run.Advance(WorkBudget.Unbounded));
                }
            }
            Assert.Null(queue.Pending);
            Assert.Equal(lattice.CrossingWorkspaceBytes + 8L * 1024, charged - account.Bytes);
        }
        Assert.Equal(0L, account.Bytes);
    }

    private static SdfSampledLattice Plane(int y, int z, Ledger account) {
        var values = new float[2 * y * z];
        for (var i = 0; i < values.Length; i++) { values[i] = (i & 1) - 0.5f; }
        return new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, y, z, values, new int[values.Length], observer: account);
    }

    private sealed class Ledger : IAllocationObserver {
        public long Bytes { get; private set; }
        public void Change(long bytes, MemoryBacking backing) => Bytes += bytes;
    }
}
