using System.Numerics;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeGapLawTests {
    [Fact]
    public void ASmallGapTakesTheSpareAfterEveryRegionHasItsBestSharedSplit() {
        // 20^3 coarse cells. Eight per side would cost 161^3 minus the coarse corners,
        // more than the four million samples available. Seven fit, with room for a local
        // split of 28, although that virtual grid alone holds over 175 million cells.
        const int Side = 21;
        var values = new float[Side * Side * Side];
        Array.Fill(values, 0.25f);
        using var lattice = new SdfSampledLattice(origin: Vector3.Zero, cell: Vector3.One,
            samplesX: Side, samplesY: Side, samplesZ: Side, values: values, materials: new int[values.Length]);
        var centre = new Vector3(9.5f);
        var half = new Vector3(0.04f, 0.4f, 0.4f);
        var gap = new SdfLatticeRegion(centre - half, centre + half, 28) {
            Gap = (centre, half, Quaternion.Identity, Vector3.UnitX),
        };
        var whole = new SdfLatticeRegion(Vector3.Zero, new Vector3(Side - 1), 8, Bound: true);
        var planned = lattice.Plan(8, 0, [whole, gap]);
        var points = lattice.RefinePlanned();
        Assert.InRange(planned, points.Length, SdfSampledLattice.MaxFineSamples);
        Assert.Equal(8000, lattice.MeasuredCells);
        Assert.Equal(28, lattice.Refinement);
        Assert.Equal(1, lattice.RefinementMap().GapPlans);
        Assert.Equal(1f / 28f, lattice.CellAt(centre));
        Assert.Equal(1f / 7f, lattice.CellAt(centre + Vector3.UnitX));
        Assert.Equal(1f / 7f, lattice.CellAt(centre - Vector3.UnitZ));
    }

    [Theory]
    [InlineData(0.35f, -0.2f)]
    [InlineData(-1.1f, 0.61f)]
    [InlineData(0f, 0f)]
    public void RingRowsVisitTheShellAndTheCrossedSurface(float ySlope, float zSlope) {
        const int Side = 4;
        const int Split = 16;
        var values = new float[Side * Side * Side];
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(new Vector3(i % Side, i / Side % Side, i / (Side * Side)));
        }
        using var dense = Make();
        using var sparse = Make();
        var centre = new Vector3(1.5f);
        var half = new Vector3(0.25f);
        var gap = new SdfLatticeRegion(centre - half, centre + half, Split) {
            Gap = (centre, half, Quaternion.Identity, Vector3.UnitX),
        };
        var expected = Edges(dense, new SdfLatticeRegion(Vector3.Zero, new Vector3(Side - 1), Split, Bound: true));
        var actual = Edges(sparse, gap);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        Assert.Equal(1, sparse.MeasuredCells);
        Assert.Equal(27, sparse.RefinedCells);
        Assert.InRange(sparse.RingCellsVisited, 1L, 10L * Split * Split * 26);

        float Field(Vector3 p) => 0.1f * (p.X - 1.523f + ySlope * (p.Y - 1.5f) + zSlope * (p.Z - 1.5f));
        SdfSampledLattice Make() => new(cell: Vector3.One, origin: Vector3.Zero,
            samplesX: Side, samplesY: Side, samplesZ: Side, values: values, materials: new int[values.Length]);
        (Vector4 Start, uint Axis)[] Edges(SdfSampledLattice lattice, SdfLatticeRegion region) {
            for (var points = lattice.Refine(Split, [region]); !points.IsEmpty; points = lattice.RefineNear()) {
                var distances = new float[points.Length];
                for (var i = 0; i < points.Length; i++) {
                    var p = points.Span[i];
                    distances[i] = Field(new Vector3(p.X, p.Y, p.Z));
                }
                lattice.AnswerRefinement(0, distances, new int[distances.Length]);
            }
            var (starts, rows) = lattice.SurfaceRows();
            var edges = new List<(Vector4, uint)>();
            for (var i = 0; i < rows.Length; i++) {
                if (rows.Span[i] != Vector4.Zero) { edges.Add((starts.Span[i], (uint)rows.Span[i].W & SdfEdgeRoot.AxisMask)); }
            }
            return [.. edges];
        }
    }
}
