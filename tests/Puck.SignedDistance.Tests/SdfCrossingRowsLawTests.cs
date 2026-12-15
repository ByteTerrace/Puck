using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfCrossingRowsLawTests {
    // Every X line has one root. Squaring the field makes each linear estimate differ from its searched
    // root, so losing even one row in a collision moves the tangent planes of the cells sharing that edge.
    [Theory]
    [InlineData(7)]
    [InlineData(33)]
    public void TheFirstCellNamesEachGradientAndEveryEdgeFindsItsOwnRoot(int side) {
        var values = new float[2 * side * side];
        for (var i = 0; i < values.Length; i++) {
            var root = Root(i / 2 % side, i / (2 * side));
            values[i] = (i & 1) - root * root;
        }
        using var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, side, side, values, new int[values.Length]);
        var (points, edges) = lattice.SurfaceRows();
        var seen = new HashSet<Vector4>();
        var row = 0;

        for (var z = 0; z < side - 1; z++) {
            for (var y = 0; y < side - 1; y++) {
                for (var corner = 0; corner < 8; corner++) {
                    var p = new Vector4(corner & 1, y + ((corner >> 1) & 1), z + (corner >> 2), 1);
                    if (!seen.Add(p)) { continue; }
                    Assert.Equal(p, points.Span[row]);
                    Assert.Equal(Vector4.Zero, edges.Span[row++]);
                }
            }
        }
        Assert.Equal(2 * side * side, row);
        Assert.Equal(side * side, lattice.CrossingEdgeCount);
        Assert.Equal(row + lattice.CrossingEdgeCount, points.Length);

        var answers = new float[points.Length * (int)SdfEdgeRoot.AnswerWords];
        for (var i = 0; i < points.Length; i++) {
            var answer = answers.AsSpan(i * (int)SdfEdgeRoot.AnswerWords, (int)SdfEdgeRoot.AnswerWords);
            answer[0] = 1f;
            answer[1] = -1f / 128f;
            answer[2] = -1f / 256f;
            if (i < row) { continue; }
            var (y, z) = ((i - row) % side, (i - row) / side);
            Assert.Equal(new Vector4(0, y, z, 1), points.Span[i]);
            Assert.Equal(1f, edges.Span[i].Z);
            answer[3] = Root(y, z);
            answer[4] = SdfEdgeRoot.BracketedFlag;
        }
        lattice.AnswerSurface(0, new float[points.Length], answers);
        var contour = lattice.Contour();
        Assert.Equal((side - 2) * (side - 2), contour.QuadCount);
        for (var i = 0; i < contour.VertexCount; i++) {
            var point = contour.PositionOf(i);
            Assert.InRange(MathF.Abs(point.X - Root(point.Y, point.Z)), 0f, 0.00001f);
        }

        static float Root(float y, float z) => 0.125f + y / 128f + z / 256f;
    }

    // Moving the grid's origin by whole coarse cells shifts the fine keys above 32 bits without moving
    // the geometry, the measured cell or any of its shared corners. No dense fine volume is needed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSameSparseSurfaceKeepsItsRowsAndContourAboveFourBillion(bool queued) {
        var near = Bake(4, false);
        var far = Bake(35, queued);
        Assert.NotEmpty(near.Points);
        Assert.Equal(near.Points, far.Points);
        Assert.Equal(near.Edges, far.Edges);
        Assert.True(near.Mesh.QuadCount > 0);
        Assert.Equal(near.Mesh.Quads.ToArray(), far.Mesh.Quads.ToArray());
        Assert.Equal(near.Mesh.VertexCount, far.Mesh.VertexCount);
        for (var i = 0; i < near.Mesh.VertexCount; i++) {
            Assert.InRange(Vector3.Distance(near.Mesh.PositionOf(i), far.Mesh.PositionOf(i)), 0f, 0.000001f);
        }

        static (Vector4[] Points, Vector4[] Edges, SdfContour Mesh) Bake(int side, bool queued) {
            const int Split = 32;
            var origin = new Vector3(4 - side);
            var centre = new Vector3(1.5f);
            var half = new Vector3(0.25f);
            var gap = new SdfLatticeRegion(centre - half, centre + half, Split) {
                Gap = (centre, half, Quaternion.Identity, Vector3.UnitX),
            };
            float Field(Vector3 p) => Vector3.Distance(p, centre) - 0.23f;
            var values = new float[side * side * side];
            for (var i = 0; i < values.Length; i++) {
                values[i] = Field(origin + new Vector3(i % side, i / side % side, i / (side * side)));
            }
            var account = new Ledger();
            using var lattice = new SdfSampledLattice(origin, Vector3.One, side, side, side, values, new int[values.Length], observer: account);
            for (var fine = lattice.Refine(8, [gap]); !fine.IsEmpty; fine = lattice.RefineNear()) {
                var measured = new float[fine.Length];
                for (var i = 0; i < fine.Length; i++) {
                    var p = fine.Span[i];
                    measured[i] = Field(new Vector3(p.X, p.Y, p.Z));
                }
                lattice.AnswerRefinement(0, measured, new int[fine.Length]);
            }
            Assert.Equal(Split, lattice.Refinement);
            if (queued) {
                var queue = new SdfGeometryPackets();
                lattice.Geometry = queue;
                using var run = lattice.BeginSurfaceRowsPlan();
                var dispatched = 0;
                while (!run.Advance(WorkBudget.Until(1))) {
                    if (queue.Pending is not { } packet) { continue; }
                    Assert.Equal(SdfGeometryKind.Crossings, packet.Kind);
                    for (var i = 0; i < packet.Rows; i++) { packet.Output.Span[i] = SdfSampledLattice.CrossingsOf(packet.Input.Span[i]); }
                    dispatched += packet.Rows;
                    packet.Answer();
                }
                Assert.True(dispatched > 0);
                lattice.Geometry = null;
            }
            var (points, edges) = lattice.SurfaceRows();
            var distance = new float[points.Length];
            var answers = new float[points.Length * (int)SdfEdgeRoot.AnswerWords];
            _ = SdfEdgeRoot.Search(points.Span, edges.Span, (probes, probed, gradients, _) => {
                for (var i = 0; i < probes.Length; i++) {
                    probed[i] = Field(probes[i]);
                    gradients[i] = Vector3.Normalize(probes[i] - centre);
                }
            }, distance, answers, default, 1f);
            lattice.AnswerSurface(0, distance, answers);
            var listed = (Points: points.ToArray(), Edges: edges.ToArray());
            if (queued) {
                var held = account.Bytes;
                var samples = lattice.MostFineSamples;
                using var release = lattice.BeginReleaseSurfaceRows();
                while (!release.Advance(WorkBudget.Until(1))) { }
                Assert.True(held - account.Bytes >= 32L * listed.Points.Length + 8L * samples);
                Assert.True(lattice.ListedSurfaceRows.Points.IsEmpty);
                Assert.Equal(samples, lattice.MostFineSamples);
                Assert.Throws<InvalidOperationException>(() => lattice.PlanSurfaceRows());
            }
            return (listed.Points, listed.Edges, lattice.Contour());
        }
    }

    [Fact]
    public void AnInterruptedContourReturnsItsEntireCrossingIndex() {
        var account = new Ledger();
        var values = new float[2 * 33 * 33];
        for (var i = 0; i < values.Length; i++) { values[i] = (i & 1) - 0.5f; }
        using (var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, 33, 33, values, new int[values.Length], observer: account)) {
            _ = lattice.SurfaceRows();
            var held = account.Bytes;
            var index = 2L * sizeof(int) * lattice.CrossingEdgeCount;
            Assert.Equal(33 * 33, lattice.CrossingEdgeCount);
            Assert.True(lattice.ContourWorkspaceBytes >= index);
            using (var run = lattice.BeginContour()) {
                Assert.False(run.Advance(WorkBudget.Until(1)));
                Assert.Equal(held + index, account.Bytes);
            }
            Assert.Equal(held, account.Bytes);
        }
        Assert.Equal(0L, account.Bytes);
    }

    private sealed class Ledger : IAllocationObserver {
        public long Bytes { get; private set; }
        public void Change(long bytes, MemoryBacking backing) => Bytes += bytes;
    }
}
