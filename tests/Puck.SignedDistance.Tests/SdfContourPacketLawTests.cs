using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfContourPacketLawTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SmoothPacketsKeepTheHostTopologyAndMetricPositionsAcrossCellScales(bool returnToHost) {
        var account = new Account();
        using (var host = Plane(account))
        using (var stepped = Plane(account)) {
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

    private static SdfSampledLattice Plane(Account account, bool split = false) {
        var distances = new float[2 * 33 * 33];
        for (var i = 0; i < distances.Length; i++) { distances[i] = 2 * (i & 1) - 1f; }
        var lattice = new SdfSampledLattice(Vector3.Zero, new(2f, 0.5f, 0.25f), 2, 33, 33, distances,
            new int[distances.Length], observer: account);
        var (points, _) = lattice.SurfaceRows();
        var answers = new float[points.Length * (int)SdfEdgeRoot.AnswerWords];
        for (var i = 0; i < points.Length; i++) {
            var answer = answers.AsSpan(i * (int)SdfEdgeRoot.AnswerWords);
            answer[0] = split && points.Span[i].Y == 4f ? -1f : 1f;
            answer[3] = split && points.Span[i].Y > 4f ? 0.625f : 0.5f;
            answer[4] = SdfEdgeRoot.BracketedFlag;
        }
        lattice.AnswerSurface(0, new float[points.Length], answers);
        return lattice;
    }

    private sealed class Account : IAllocationObserver {
        public long Bytes { get; private set; }
        public void Change(long bytes, MemoryBacking backing) => Bytes += bytes;
    }
}
