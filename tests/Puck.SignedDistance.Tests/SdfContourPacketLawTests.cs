using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfContourPacketLawTests {
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SmoothPacketsKeepTheHostTopologyAndMetricPositionsAcrossCellScales(bool returnToHost, bool interpolate) {
        var account = new Account();
        using (var host = Plane(account, interpolate: interpolate))
        using (var stepped = Plane(account, interpolate: interpolate)) {
            var reference = host.Contour();
            var packets = new SdfGeometryPackets(observer: account);
            stepped.Geometry = packets;
            using var contour = stepped.BeginContour();
            var rows = 0;
            while (!contour.Advance(WorkBudget.Unbounded)) {
                var packet = packets.Pending;
                Assert.NotNull(packet);
                Assert.Equal(SdfGeometryKind.Contour, packet.Kind);
                Assert.False(contour.Advance(WorkBudget.Unbounded));
                var (input, output) = SdfGeometryPackets.Width(packet.Kind);
                for (var i = 0; i < packet.Rows; i++) {
                    var cell = packet.Input.Span.Slice(i * input, input);
                    var answer = packet.Output.Span.Slice(i * output, output);
                    var planes = MemoryMarshal.Cast<uint, float>(cell);
                    Assert.Equal(4f, planes[3]);
                    Assert.Equal(2f, planes[4]);
                    Assert.Equal(0.5f, planes[5]);
                    Assert.Equal(0.25f, planes[6]);
                    Assert.Equal(0u, cell[7]);
                    for (var at = 8; at < 24; at += 4) {
                        Assert.Equal(1f, planes[at]);
                        Assert.Equal(0f, planes[at + 1]);
                        Assert.Equal(0f, planes[at + 2]);
                        Assert.Equal(0f, planes[at + 3]);
                    }
                    Assert.False(cell[24..].ContainsAnyExcept(0u));
                    cell[..3].CopyTo(answer);
                    answer[3] = returnToHost ? 0x80000000u : 0x80000001u;
                    Assert.InRange(SdfGeometryPackets.ContourError(cell, answer), 0.0, 0.000001);
                }
                rows += packet.Rows;
                packet.Answer();
            }
            Assert.Equal(1024, rows);
            var actual = contour.Take();
            Assert.True(reference.Quads.Span.SequenceEqual(actual.Quads.Span));
            Assert.Equal(reference.VertexCount, actual.VertexCount);
            for (var i = 0; i < actual.VertexCount; i++) {
                Assert.InRange(Vector3.Distance(reference.PositionOf(i), actual.PositionOf(i)), 0f, 0.0001f);
            }
        }
        Assert.Equal(0L, account.Bytes);
    }

    [Fact]
    public void ADeviceMissIsMeasuredInMetresAndCancellingAtTheDispatchReturnsThePacket() {
        var account = new Account();
        using (var lattice = Plane(account)) {
            var packets = new SdfGeometryPackets(observer: account);
            lattice.Geometry = packets;
            using (var run = lattice.BeginContour()) {
                Assert.False(run.Advance(WorkBudget.Unbounded));
                var packet = packets.Pending;
                Assert.NotNull(packet);
                var cell = packet.Input.Span[..32];
                var vertex = packet.Output.Span[..4];
                cell[..3].CopyTo(vertex);
                vertex[3] = 0x80000001u;
                MemoryMarshal.Cast<uint, float>(vertex)[0] += 0.001f;
                Assert.InRange(SdfGeometryPackets.ContourError(cell, vertex), 0.00199, 0.00201);
                vertex[3] = 0u;
                Assert.Equal(double.PositiveInfinity, SdfGeometryPackets.ContourError(cell, vertex));
            }
            Assert.Null(packets.Pending);
        }
        Assert.Equal(0L, account.Bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostOnlyPatchesBetweenDeviceRowsKeepTheirOwnVertices(bool returnToHost) {
        var account = new Account();
        using (var host = Plane(account, split: true))
        using (var stepped = Plane(account, split: true)) {
            var reference = host.Contour();
            var packets = new SdfGeometryPackets(observer: account);
            stepped.Geometry = packets;
            using var contour = stepped.BeginContour();
            Assert.False(contour.Advance(WorkBudget.Unbounded));
            var packet = packets.Pending;
            Assert.NotNull(packet);
            Assert.Equal(SdfGeometryKind.Contour, packet.Kind);
            // One reversed row of crossing normals keeps the two adjacent rows of patches on the host.
            Assert.Equal(30 * 32, packet.Rows);
            Assert.Equal(packet.Rows * 32, packet.Input.Length);
            Assert.Equal(packet.Rows * 4, packet.Output.Length);
            for (var i = 0; i < packet.Rows; i++) {
                var cell = packet.Input.Span.Slice(i * 32, 32);
                var answer = packet.Output.Span.Slice(i * 4, 4);
                var planes = MemoryMarshal.Cast<uint, float>(cell);
                Assert.Equal(4f, planes[3]);
                Assert.Equal(i % 30 < 7 ? 0.5f : 0.625f, planes[0]);
                cell[..3].CopyTo(answer);
                answer[3] = returnToHost ? 0x80000000u : 0x80000001u;
                Assert.Equal(0.0, SdfGeometryPackets.ContourError(cell, answer));
            }
            packet.Answer();
            Assert.True(contour.Advance(WorkBudget.Unbounded));
            var actual = contour.Take();
            Assert.True(reference.Positions.Span.SequenceEqual(actual.Positions.Span));
            Assert.True(reference.Normals.Span.SequenceEqual(actual.Normals.Span));
            Assert.True(reference.Quads.Span.SequenceEqual(actual.Quads.Span));
            Assert.True(reference.QuadAxes.Span.SequenceEqual(actual.QuadAxes.Span));
            Assert.True(reference.Solved.Span.SequenceEqual(actual.Solved.Span));
        }
        Assert.Equal(0L, account.Bytes);
    }

    [Fact]
    public void DirectContoursReserveOnlyTheirPlacementAndConnectivity() {
        var account = new Account();
        using (var lattice = Plane(account))
        using (var products = new RentedScope(allocator: null, owner: account)) {
            var held = account.Bytes;
            account.ResetPeak();
            var estimate = lattice.ContourWorkspaceBytes;
            var result = lattice.Contour(products: products, helpersIdle: static () => false);
            Assert.Equal(1024, result.VertexCount);
            Assert.True(estimate < lattice.CrossingEdgeCount * SdfSampledLattice.ContourBytesPerCrossing);
            Assert.InRange(account.Peak - held, 1L, estimate);
        }
        Assert.Equal(0L, account.Bytes);
    }

    [Fact]
    public void AMergedPlaneRetainsItsOrderedCrossingsAcrossPacketSuspensions() {
        const int Side = 41;
        const float Surface = 0.365f;
        var account = new Account();
        var values = new float[2 * Side * Side];
        for (var i = 0; i < values.Length; i++) { values[i] = (i & 1) - Surface; }
        using (var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, Side, Side, values, new int[values.Length], observer: account)) {
            // The middle region sets the finest grid. The rest of the plane merges
            // its fine vertices into pieces, many crossings incident to four cells.
            SdfLatticeRegion[] regions = [
                new(Vector3.Zero, new(1, Side - 1, Side - 1), 2, Bound: true),
                new(new(0, 19.1f, 19.1f), new(1, 20.9f, 20.9f), 8, Bound: true),
            ];
            for (var points = lattice.Refine(8, regions); !points.IsEmpty; points = lattice.RefineNear()) {
                var answers = new float[points.Length];
                for (var i = 0; i < points.Length; i++) { answers[i] = points.Span[i].X - Surface; }
                lattice.AnswerRefinement(0, answers, new int[points.Length]);
            }
            var (rows, edges) = lattice.SurfaceRows();
            var distances = new float[rows.Length];
            var roots = new float[rows.Length * (int)SdfEdgeRoot.AnswerWords];
            _ = SdfEdgeRoot.Search(rows.Span, edges.Span, (probes, probed, gradients, _) => {
                for (var i = 0; i < probes.Length; i++) {
                    probed[i] = probes[i].X - Surface;
                    gradients[i] = Vector3.UnitX;
                }
            }, distances, roots);
            lattice.AnswerSurface(0, distances, roots);
            using var release = lattice.BeginReleaseSurfaceRows();
            while (!release.Advance(WorkBudget.Until(1))) { }
            var held = account.Bytes;
            account.ResetPeak();
            Assert.True(lattice.ContourWorkspaceBytes < lattice.CrossingEdgeCount * SdfSampledLattice.ContourBytesPerCrossing);
            var expected = lattice.Contour(helpersIdle: static () => false);
            Assert.InRange(account.Peak - held, 1L, lattice.ContourWorkspaceBytes);
            Assert.True(expected.VertexCount > 0 && expected.VertexCount < lattice.CrossingEdgeCount / 2);
            for (var vertex = 0; vertex < expected.VertexCount; vertex++) {
                Assert.InRange(MathF.Abs(expected.PositionOf(vertex).X - Surface), 0f, 0.0001f);
            }
            Assert.Equal(held, account.Bytes);

            var queue = new SdfGeometryPackets(observer: account);
            lattice.Geometry = queue;
            using var run = lattice.BeginContour(helpersIdle: static () => true);
            var dispatched = 0;
            while (!run.Advance(WorkBudget.Until(1))) {
                if (queue.Pending is not { } packet) { continue; }
                Assert.Equal(SdfGeometryKind.Contour, packet.Kind);
                for (var i = 0; i < packet.Rows; i++) {
                    packet.Output.Span[4 * i + 3] = 0x80000000u;
                }
                dispatched += packet.Rows;
                packet.Answer();
            }
            Assert.True(dispatched > 0);
            var actual = run.Take();
            Assert.InRange(account.Peak - held, 1L, lattice.ContourWorkspaceBytes);
            Assert.True(expected.Positions.Span.SequenceEqual(actual.Positions.Span));
            Assert.True(expected.Normals.Span.SequenceEqual(actual.Normals.Span));
            Assert.True(expected.Quads.Span.SequenceEqual(actual.Quads.Span));
            Assert.True(expected.Patches.Span.SequenceEqual(actual.Patches.Span));
        }
        Assert.Equal(0L, account.Bytes);
    }

    private static SdfSampledLattice Plane(Account account, bool split = false, bool interpolate = false) {
        var distances = new float[2 * 33 * 33];
        for (var i = 0; i < distances.Length; i++) { distances[i] = 2 * (i & 1) - 1f; }
        var origin = interpolate ? new Vector3(5f, 0f, 0f) : Vector3.Zero;
        var lattice = new SdfSampledLattice(origin, new(2f, 0.5f, 0.25f), 2, 33, 33, distances,
            new int[distances.Length], observer: account);
        var (points, edges) = lattice.SurfaceRows();
        var answers = new float[points.Length * (int)SdfEdgeRoot.AnswerWords];
        for (var i = 0; i < points.Length; i++) {
            var answer = answers.AsSpan(i * (int)SdfEdgeRoot.AnswerWords);
            if (interpolate) {
                // A missing crossing gradient must read the corner gradients at the world
                // root. Their opposite Y components cancel only at that midpoint.
                if (edges.Span[i] == Vector4.Zero) {
                    answer[0] = 1f;
                    answer[1] = points.Span[i].X - (origin.X + 1f);
                }
            } else {
                answer[0] = split && points.Span[i].Y == 4f ? -1f : 1f;
            }
            answer[3] = split && points.Span[i].Y > 4f ? 0.625f : 0.5f;
            answer[4] = SdfEdgeRoot.BracketedFlag;
        }
        lattice.AnswerSurface(0, new float[points.Length], answers);
        return lattice;
    }

    private sealed class Account : IAllocationObserver {
        private readonly Lock m_gate = new();
        public long Bytes { get; private set; }
        public long Peak { get; private set; }
        public void ResetPeak() => Peak = Bytes;
        public void Change(long bytes, MemoryBacking backing) {
            lock (m_gate) {
                Bytes += bytes;
                Peak = Math.Max(Peak, Bytes);
            }
        }
    }
}
