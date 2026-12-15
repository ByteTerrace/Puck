using System.Numerics;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeSheetLawTests {
    // A slab entirely between two fine rows. The first and last cases put one row
    // on a coarse boundary, so the other endpoint may be the only eligible visitor.
    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 5)]
    [InlineData(2, 7)]
    public void SparseSheetPairsKeepEveryCrossingOfTheDenseLayer(int axis, int lower) {
        const int Side = 4;
        const int Factor = 4;
        const float Step = 1f / Factor;
        const float Half = Step / 8f;
        var middle = (lower + 0.5f) * Step;
        float Value(float position) => MathF.Abs(position - middle) - Half;

        var samples = new float[Side * Side * Side];
        for (var i = 0; i < samples.Length; i++) {
            samples[i] = Value(new Vector3(i % Side, i / Side % Side, i / (Side * Side))[axis]);
        }

        var dense = Closed([new(Vector3.Zero, new(3f), Bound: true)]);
        var sparse = Closed([]);
        Assert.NotEmpty(dense);
        Assert.Equal(dense, sparse);

        // On each central line the pair is equidistant. A dense four-point walk
        // closes the lower sample and interpolates to both adjacent neighbours.
        var depth = 0.5f * Step - Half;
        var near = lower * Step - Step * depth / (Step + 2f * depth);
        var u = (axis + 1) % 3;
        var v = (axis + 2) % 3;
        var line = sparse.Where(p => p[u] == 1.5f && p[v] == 1.5f).Select(p => p[axis]).Order().ToArray();
        Assert.Equal(2, line.Length);
        Assert.Equal(near, line[0], 6);
        Assert.Equal(middle, line[1], 6);

        Vector4[] Closed(SdfLatticeRegion[] regions) {
            using var lattice = new SdfSampledLattice(Vector3.Zero, Vector3.One, Side, Side, Side, samples, new int[samples.Length]);
            for (var points = lattice.Refine(Factor, regions); !points.IsEmpty; points = lattice.RefineNear()) {
                var distances = new float[points.Length];
                for (var i = 0; i < distances.Length; i++) { distances[i] = Value(points.Span[i][axis]); }
                lattice.AnswerRefinement(0, distances, new int[points.Length]);
            }
            var (rows, edges) = lattice.SurfaceRows();
            var crossings = lattice.CrossingEdgeCount;
            Assert.All(edges.Span[^crossings..].ToArray(), edge => Assert.Equal(Vector4.Zero, edge));
            return rows.Span[^crossings..].ToArray();
        }
    }
}
