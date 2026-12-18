using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfCrossingRowsLawTests {
    [Fact]
    public void PlanningADenseSurfaceDoesNotBuyItsCrossingAnswers() {
        const int Side = 33;
        var values = new float[((Side * Side) * Side)];
        // Odd row and layer pitches put a crossing on every edge of all three axes.
        for (var i = 0; (i < values.Length); i++) { values[i] = ((i & 1) - 0.5f); }
        var ledger = new Ledger();

        using (var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, Side, Side, Side, values, new int[values.Length], observer: ledger)) {
            var initial = ledger.Bytes;
            var plan = lattice.PlanSurfaceRows(maximumRows: 257);
            var edges = (((3 * (Side - 1)) * Side) * Side);

            Assert.Equal(expected: edges, actual: lattice.CrossingEdgeCount);
            // Keys, crossed cells and gradient indices, including spare capacity. No answer per edge.
            Assert.InRange(actual: (ledger.Bytes - initial), low: 1L, high: (24L * edges));
            var planned = ledger.Bytes;
            using var listing = lattice.BeginSurfaceRows(first: 0, maximumRows: 257);

            while (!listing.Advance(budget: WorkBudget.Unbounded)) { }
            Assert.Equal(expected: (planned + plan.Bytes), actual: ledger.Bytes);
        }
        Assert.Equal(expected: 0L, actual: ledger.Bytes);
    }
    // Every X line has one root. Squaring the field makes each linear estimate differ from its searched
    // root, so losing even one row in a collision moves the tangent planes of the cells sharing that edge.
    [Theory]
    [InlineData(7)]
    [InlineData(33)]
    public void TheFirstCellNamesEachGradientAndEveryEdgeFindsItsOwnRoot(int side) {
        var values = new float[((2 * side) * side)];

        for (var i = 0; (i < values.Length); i++) {
            var root = Root(y: ((i / 2) % side), z: (i / (2 * side)));

            values[i] = ((i & 1) - (root * root));
        }
        using var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, side, side, values, new int[values.Length]);

        var (points, edges) = lattice.SurfaceRows();
        var seen = new HashSet<Vector4>();
        var row = 0;

        for (var z = 0; (z < (side - 1)); z++) {
            for (var y = 0; (y < (side - 1)); y++) {
                for (var corner = 0; (corner < 8); corner++) {
                    var p = new Vector4(w: 1, x: corner & 1, y: (y + ((corner >> 1) & 1)), z: (z + (corner >> 2)));

                    if (!seen.Add(item: p)) { continue; }
                    Assert.Equal(expected: p, actual: points.Span[row]);
                    Assert.Equal(expected: Vector4.Zero, actual: edges.Span[row++]);
                }
            }
        }
        Assert.Equal(actual: row, expected: ((2 * side) * side));
        Assert.Equal(expected: (side * side), actual: lattice.CrossingEdgeCount);
        Assert.Equal(expected: (row + lattice.CrossingEdgeCount), actual: points.Length);

        var answers = new float[(points.Length * ((int)SdfEdgeRoot.AnswerWords))];

        for (var i = 0; (i < points.Length); i++) {
            var answer = answers.AsSpan(length: ((int)SdfEdgeRoot.AnswerWords), start: (i * ((int)SdfEdgeRoot.AnswerWords)));

            answer[0] = 1f;
            answer[1] = (-1f / 128f);
            answer[2] = (-1f / 256f);
            if (i < row) { continue; }
            var (y, z) = (((i - row) % side), ((i - row) / side));
            Assert.Equal(expected: new Vector4(w: 1, x: 0, y: y, z: z), actual: points.Span[i]);
            Assert.Equal(expected: 1f, actual: edges.Span[i].Z);
            answer[3] = Root(y: y, z: z);
            answer[4] = SdfEdgeRoot.BracketedFlag;
        }
        lattice.AnswerSurface(first: 0, values: new float[points.Length], answers: answers);
        var contour = lattice.Contour();

        Assert.Equal(expected: ((side - 2) * (side - 2)), actual: contour.QuadCount);
        for (var i = 0; (i < contour.VertexCount); i++) {
            var point = contour.PositionOf(vertex: i);

            Assert.InRange(actual: MathF.Abs(x: (point.X - Root(y: point.Y, z: point.Z))), low: 0f, high: 0.00001f);
        }

        static float Root(float y, float z) => ((0.125f + (y / 128f)) + (z / 256f));
    }
    // Moving the grid's origin by whole coarse cells shifts the fine keys above 32 bits without moving
    // the geometry, the measured cell or any of its shared corners. No dense fine volume is needed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSameSparseSurfaceKeepsItsRowsAndContourAboveFourBillion(bool queued) {
        var near = Bake(queued: false, side: 4);
        var far = Bake(queued: queued, side: 35);

        Assert.NotEmpty(collection: near.Points);
        Assert.Equal(actual: far.Points, expected: near.Points);
        Assert.Equal(actual: far.Edges, expected: near.Edges);
        Assert.True(condition: (near.Mesh.QuadCount > 0));
        Assert.Equal(expected: near.Mesh.Quads.ToArray(), actual: far.Mesh.Quads.ToArray());
        Assert.Equal(expected: near.Mesh.VertexCount, actual: far.Mesh.VertexCount);
        for (var i = 0; (i < near.Mesh.VertexCount); i++) {
            Assert.InRange(actual: Vector3.Distance(value1: near.Mesh.PositionOf(vertex: i), value2: far.Mesh.PositionOf(vertex: i)), low: 0f, high: 0.000001f);
        }

        static (Vector4[] Points, Vector4[] Edges, SdfContour Mesh) Bake(int side, bool queued) {
            const int Split = 32;
            var origin = new Vector3(value: (4 - side));
            var centre = new Vector3(value: 1.5f);
            var half = new Vector3(value: 0.25f);
            var gap = new SdfLatticeRegion((centre - half), (centre + half), Split) {
                Gap = (centre, half, Quaternion.Identity, Vector3.UnitX),
            };

            float Field(Vector3 p) => (Vector3.Distance(value1: p, value2: centre) - 0.23f);
            var values = new float[((side * side) * side)];

            for (var i = 0; (i < values.Length); i++) {
                values[i] = Field(p: (origin + new Vector3(x: (i % side), y: ((i / side) % side), z: (i / (side * side)))));
            }
            var account = new Ledger();
            using var lattice = new SdfSampledLattice(origin, Vector3.One, side, side, side, values, new int[values.Length], observer: account);

            for (var fine = lattice.Refine(8, [gap]); !fine.IsEmpty; fine = lattice.RefineNear()) {
                var measured = new float[fine.Length];

                for (var i = 0; (i < fine.Length); i++) {
                    var p = fine.Span[i];

                    measured[i] = Field(p: new Vector3(x: p.X, y: p.Y, z: p.Z));
                }
                lattice.AnswerRefinement(0, measured, new int[fine.Length]);
            }
            Assert.Equal(expected: Split, actual: lattice.Refinement);
            if (queued) {
                var queue = new SdfGeometryPackets();

                lattice.Geometry = queue;
                using var run = lattice.BeginSurfaceRowsPlan();
                var dispatched = 0;

                while (!run.Advance(budget: WorkBudget.Until(deadline: 1))) {
                    if (queue.Pending is not { } packet) { continue; }
                    Assert.Equal(expected: SdfGeometryKind.Crossings, actual: packet.Kind);
                    for (var i = 0; (i < packet.Rows); i++) { packet.Output.Span[i] = SdfSampledLattice.CrossingsOf(input: packet.Input.Span[i]); }
                    dispatched += packet.Rows;
                    packet.Answer();
                }
                Assert.True(condition: (dispatched > 0));
                lattice.Geometry = null;
            }
            var (points, edges) = lattice.SurfaceRows();
            var distance = new float[points.Length];
            var answers = new float[(points.Length * ((int)SdfEdgeRoot.AnswerWords))];

            _ = SdfEdgeRoot.Search(points: points.Span, edges: edges.Span, probe: (probes, probed, gradients, _) => {
                for (var i = 0; (i < probes.Length); i++) {
                    probed[i] = Field(p: probes[i]);
                    gradients[i] = Vector3.Normalize(value: (probes[i] - centre));
                }
            }, values: distance, answers: answers, tapped: default, stepScale: 1f);
            lattice.AnswerSurface(answers: answers, first: 0, values: distance);
            var listed = (Points: points.ToArray(), Edges: edges.ToArray());

            if (queued) {
                var held = account.Bytes;
                var samples = lattice.MostFineSamples;
                using var release = lattice.BeginReleaseSurfaceRows();

                while (!release.Advance(budget: WorkBudget.Until(deadline: 1))) { }
                Assert.True(condition: ((held - account.Bytes) >= ((32L * listed.Points.Length) + (8L * samples))));
                Assert.True(condition: lattice.ListedSurfaceRows.Points.IsEmpty);
                Assert.Equal(expected: samples, actual: lattice.MostFineSamples);
                Assert.Throws<InvalidOperationException>(testCode: () => lattice.PlanSurfaceRows());
            }
            return (listed.Points, listed.Edges, lattice.Contour());
        }
    }
    // Two faces of opposite sign. The first edge lands in a request that starts with gradients,
    // and later searches must read their own signs from the reused request buffers.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SurfaceWindowsKeepTheirAnswersAndReuseOnlyConsumedInput(bool retire) {
        const int Side = 23, Width = 257;
        var values = new float[((3 * Side) * Side)];

        for (var i = 0; (i < values.Length); i++) { values[i] = (MathF.Abs(x: ((i % 3) - 1)) - 0.35f); }
        var ledger = new Ledger();
        using var whole = new SdfSampledLattice(Vector3.Zero, Vector3.One, 3, Side, Side, values, new int[values.Length]);

        var (points, edges) = whole.SurfaceRows();
        var distances = new float[points.Length];
        var answers = new float[(points.Length * ((int)SdfEdgeRoot.AnswerWords))];

        _ = SdfEdgeRoot.Search(points.Span, edges.Span, (probes, probed, gradients, _) => {
            for (var i = 0; (i < probes.Length); i++) {
                probed[i] = (MathF.Abs(x: (probes[i].X - 1f)) - 0.35f);
                gradients[i] = ((probes[i].X < 1f) ? -Vector3.UnitX : Vector3.UnitX);
            }
        }, distances, answers);
        whole.AnswerSurface(answers: answers, first: 0, values: distances);
        using (var streamed = new SdfSampledLattice(Vector3.Zero, Vector3.One, 3, Side, Side, values, new int[values.Length], observer: ledger)) {
            using (var plan = streamed.BeginSurfaceRowsPlan(maximumRows: Width)) {
                while (!plan.Advance(budget: WorkBudget.Until(deadline: 1))) { }
            }
            var held = ledger.Bytes;
            var all = streamed.PlanSurfaceRows();
            var window = streamed.PlanSurfaceRows(maximumRows: Width);

            Assert.Equal(expected: points.Length, actual: window.Rows);
            Assert.True(condition: ((window.Rows > Width) && ((window.Rows % Width) != 0)));
            Assert.Equal(actual: (all.Bytes - window.Bytes), expected: (32L * (window.Rows - Width)));
            for (var first = 0; (first < window.Rows); first += Width) {
                using var listing = streamed.BeginSurfaceRows(first: first, maximumRows: Width);

                Assert.False(condition: listing.Advance(budget: WorkBudget.Until(deadline: 1)));
                Assert.True(condition: streamed.ListedSurfaceRows.Points.IsEmpty);
                if (retire && (first > 0)) { break; }
                while (!listing.Advance(budget: WorkBudget.Until(deadline: 1))) { }
                var count = Math.Min(val1: Width, val2: (window.Rows - first));
                var rows = streamed.ListedSurfaceRows;

                Assert.True(condition: points.Span.Slice(length: count, start: first).SequenceEqual(other: rows.Points.Span));
                Assert.True(condition: edges.Span.Slice(length: count, start: first).SequenceEqual(other: rows.Edges.Span));
                Assert.Equal(expected: (held + window.Bytes), actual: ledger.Bytes);
                if (first > 0) {
                    Assert.Throws<ArgumentException>(testCode: () => streamed.AnswerSurface(first: 0, values: distances.AsSpan(length: 1, start: 0),
                        answers: answers.AsSpan(length: ((int)SdfEdgeRoot.AnswerWords), start: 0)));
                }
                for (var at = 0; (at < count); at += 37) {
                    var n = Math.Min(val1: 37, val2: (count - at));
                    var words = ((int)SdfEdgeRoot.AnswerWords);

                    streamed.AnswerSurface(first: (first + at), values: distances.AsSpan(length: n, start: (first + at)), answers: answers.AsSpan(length: (n * words), start: ((first + at) * words)));
                    if ((at == 0) && (first == 0)) {
                        using var early = streamed.BeginSurfaceRows(first: Width, maximumRows: Width);

                        Assert.Throws<InvalidOperationException>(testCode: () => early.Advance(budget: WorkBudget.Unbounded));
                        Assert.True(condition: rows.Edges.Span.SequenceEqual(other: streamed.ListedSurfaceRows.Edges.Span));
                    }
                }
            }
            if (!retire) {
                Assert.True(condition: whole.Roots().AsSpan().SequenceEqual(other: streamed.Roots()));
                using var release = streamed.BeginReleaseSurfaceRows();

                while (!release.Advance(budget: WorkBudget.Until(deadline: 1))) { }
                Assert.Equal(expected: ((held + window.Bytes) - window.ReleasedBytes), actual: ledger.Bytes);
                Assert.True(condition: streamed.ListedSurfaceRows.Points.IsEmpty);
                var expected = whole.Contour(helpersIdle: static () => false);
                var actual = streamed.Contour(helpersIdle: static () => false);

                Assert.True(condition: (actual.QuadCount > 0));
                Assert.True(condition: expected.Quads.Span.SequenceEqual(other: actual.Quads.Span));
                Assert.True(condition: expected.Positions.Span.SequenceEqual(other: actual.Positions.Span));
                Assert.True(condition: expected.Normals.Span.SequenceEqual(other: actual.Normals.Span));
                Assert.True(condition: expected.Solved.Span.SequenceEqual(other: actual.Solved.Span));
            }
        }
        Assert.Equal(expected: 0L, actual: ledger.Bytes);
    }
    [Fact]
    public void AnInterruptedContourReturnsItsEntireCrossingIndex() {
        var account = new Ledger();
        var values = new float[((2 * 33) * 33)];

        for (var i = 0; (i < values.Length); i++) { values[i] = ((i & 1) - 0.5f); }
        using (var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, 2, 33, 33, values, new int[values.Length], observer: account)) {
            _ = lattice.SurfaceRows();
            var held = account.Bytes;
            var index = ((2L * sizeof(int)) * lattice.CrossingEdgeCount);

            Assert.Equal(expected: (33 * 33), actual: lattice.CrossingEdgeCount);
            Assert.True(condition: (lattice.ContourWorkspaceBytes >= index));
            using (var run = lattice.BeginContour()) {
                Assert.False(condition: run.Advance(budget: WorkBudget.Until(deadline: 1)));
                Assert.Equal(expected: (held + index), actual: account.Bytes);
            }
            Assert.Equal(expected: held, actual: account.Bytes);
        }
        Assert.Equal(expected: 0L, actual: account.Bytes);
    }

    private sealed class Ledger : IAllocationObserver {
        public long Bytes { get; private set; }

        public void Change(long bytes, MemoryBacking backing) => Bytes += bytes;
    }
}
