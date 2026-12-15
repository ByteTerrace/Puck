using System.Numerics;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// Laws over <see cref="SdfLatticeBand"/>: a lattice whose far blocks keep one value each and store no samples bakes the
/// surface the whole lattice holding the same values bakes, bit for bit, through refinement, the surface rows and the
/// contour, for a sheet thinner than a cell, a region whose refined cells meet the cells that contour whole, and a solid
/// no cell refines; and it keeps state only for the cells its band keeps.
/// </summary>
public sealed class SdfLatticeBandLawTests {
    private const float Cell = 0.015f;
    private const int Factor = 4;
    private const int Samples = 37;

    private static readonly Vector3 Origin = new(value: -0.27f);
    private static readonly Vector3 Normal = Vector3.Normalize(value: new Vector3(x: 0.3f, y: 1f, z: 0.2f));
    // The band a block's samples, and those one cell about them, must all lie past for the block to be skipped, as the
    // bake's bounds judge it: three cell diagonals.
    private static readonly float Band = (3f * new Vector3(value: Cell).Length());

    // A tilted disc 2 mm thick and 18 cm across: thinner than the 15 mm cell, so the lattice refines it as a sheet.
    private static float Sheet(Vector3 point) => MathF.Max(x: (MathF.Abs(x: Vector3.Dot(vector1: point, vector2: Normal)) - 0.001f), y: (point.Length() - 0.18f));
    // A box 10 cm a side, turned about y, with a sphere carved from one corner.
    private static float Carved(Vector3 point) {
        var turned = Vector3.Transform(value: point, rotation: Quaternion.CreateFromAxisAngle(angle: 0.3f, axis: Vector3.UnitY));
        var q = (Vector3.Abs(value: (turned - new Vector3(x: 0.004f, y: 0.007f, z: -0.003f))) - new Vector3(value: 0.05f));
        var box = (Vector3.Max(value1: q, value2: Vector3.Zero).Length() + MathF.Min(x: MathF.Max(x: q.X, y: MathF.Max(x: q.Y, y: q.Z)), y: 0f));

        return MathF.Max(x: box, y: -(Vector3.Distance(value1: point, value2: new Vector3(value: 0.03f)) - 0.05f));
    }
    private static int Material(Vector3 point) => ((point.X > 0.01f) ? 1 : 0);

    // The bake kernel's gradient: four tetrahedral taps a sixty-fourth of a cell out.
    private static Vector3 Gradient(Func<Vector3, float> field, Vector3 point) {
        var spacing = (Cell / 64f);
        ReadOnlySpan<Vector3> taps = [new(x: 1f, y: -1f, z: -1f), new(x: -1f, y: -1f, z: 1f), new(x: -1f, y: 1f, z: -1f), new(x: 1f, y: 1f, z: 1f)];
        var gradient = Vector3.Zero;

        foreach (var tap in taps) { gradient += (tap * field(arg: (point + (tap * spacing)))); }
        return (gradient * (0.25f / spacing));
    }

    // The lattice's samples of a field, and per block the bounds' verdict: a block every sample of whose box, widened by a
    // cell, lies past the band on one side is skipped, its fill the nearest of them, as an exact enclosure's nearer end.
    private static (float[] Values, int[] Materials, float[] Fill) Sampled(Func<Vector3, float> field) {
        var count = ((Samples * Samples) * Samples);
        var values = new float[count];
        var materials = new int[count];

        for (var index = 0; (index < count); index++) {
            var point = (Origin + (new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples))) * Cell));

            values[index] = field(arg: point);
            materials[index] = Material(point: point);
        }

        var blocks = SdfLatticeBand.BlocksAlong(samples: Samples);
        var fill = new float[(blocks * blocks) * blocks];

        for (var block = 0; (block < fill.Length); block++) {
            var (bx, by, bz) = ((block % blocks), ((block / blocks) % blocks), (block / (blocks * blocks)));
            var (nearest, inside, outside) = (float.PositiveInfinity, false, false);

            for (var z = Math.Max(val1: 0, val2: ((bz * SdfLatticeBand.Edge) - 1)); (z <= Math.Min(val1: (Samples - 1), val2: ((bz + 1) * SdfLatticeBand.Edge))); z++) {
                for (var y = Math.Max(val1: 0, val2: ((by * SdfLatticeBand.Edge) - 1)); (y <= Math.Min(val1: (Samples - 1), val2: ((by + 1) * SdfLatticeBand.Edge))); y++) {
                    for (var x = Math.Max(val1: 0, val2: ((bx * SdfLatticeBand.Edge) - 1)); (x <= Math.Min(val1: (Samples - 1), val2: ((bx + 1) * SdfLatticeBand.Edge))); x++) {
                        var value = values[(x + (Samples * (y + (Samples * z))))];

                        nearest = MathF.Min(x: nearest, y: MathF.Abs(x: value));
                        inside |= (value < 0f);
                        outside |= (value >= 0f);
                    }
                }
            }
            fill[block] = (((nearest > Band) && (inside != outside)) ? (inside ? -nearest : nearest) : float.NaN);
        }
        return (values, materials, fill);
    }

    // The whole lattice holding the band's values (a skipped sample its fill and material zero), and the band's samples.
    private static (SdfSampledLattice Whole, SdfSampledLattice Banded, SdfLatticeSamples Samples) Lattices(Func<Vector3, float> field) {
        var (values, materials, fill) = Sampled(field: field);
        var band = new SdfLatticeBand(fill: fill, samples: (Samples, Samples, Samples), stored: [.. fill.Select(selector: float.IsNaN)]);
        var samples = new SdfLatticeSamples(band: band);

        for (var z = 0; (z < Samples); z++) {
            for (var y = 0; (y < Samples); y++) {
                for (var x = 0; (x < Samples); x++) {
                    var index = (x + (Samples * (y + (Samples * z))));
                    var block = band.BlockOf(x: x, y: y, z: z);

                    if (band.Stored(block: block)) {
                        samples.Write(material: materials[index], value: values[index], x: x, y: y, z: z);
                    } else {
                        (values[index], materials[index]) = (band.Fill(block: block), 0);
                    }
                }
            }
        }

        var whole = new SdfSampledLattice(cell: new Vector3(value: Cell), materials: materials, origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values);

        return (whole, new SdfSampledLattice(cell: new Vector3(value: Cell), origin: Origin, samples: samples), samples);
    }

    // Refines a lattice as the bake does (every round answered), answers its surface rows and contours it.
    private static SdfContour Contour(SdfSampledLattice lattice, Func<Vector3, float> field, SdfLatticeRegion[]? regions) {
        if (regions is not null) {
            for (var fine = lattice.Refine(factor: Factor, regions: regions).ToArray(); (fine.Length > 0); fine = lattice.RefineNear().ToArray()) {
                lattice.AnswerRefinement(first: 0, materials: [.. fine.Select(selector: static point => Material(point: new Vector3(x: point.X, y: point.Y, z: point.Z)))], values: [.. fine.Select(selector: point => field(arg: new Vector3(x: point.X, y: point.Y, z: point.Z)))]);
            }
        }

        var (rows, edges) = lattice.SurfaceRows();
        var values = new float[rows.Length];
        var answers = new float[(rows.Length * (int)SdfEdgeRoot.AnswerWords)];

        _ = SdfEdgeRoot.Search(answers: answers, edges: edges.Span, points: rows.Span, values: values, probe: (points, probed, gradients, tapped) => {
            for (var index = 0; (index < points.Length); index++) {
                probed[index] = field(arg: points[index]);
                gradients[index] = Gradient(field: field, point: points[index]);
            }
        });
        lattice.AnswerSurface(answers: answers, first: 0, values: values);
        return lattice.Contour();
    }

    public static TheoryData<string> Fields => ["sheet", "region", "refined", "whole"];

    // A sheet thinner than a cell (refined by its thin cells), the carved box under a region asking for detail over half
    // of it (refined cells beside cells that contour whole), a fully refined box, and the unrefined box each bake the
    // same surface from the band as from the whole lattice holding its values, while the band stores fewer samples and
    // keeps fewer cells than the lattice holds.
    [MemberData(nameof(Fields))]
    [Theory]
    public void ABandBakesTheSurfaceItsWholeLatticeBakes(string name) {
        Func<Vector3, float> field = ((name == "sheet") ? Sheet : Carved);
        SdfLatticeRegion[]? regions = name switch {
            "sheet" => [],
            "region" => [new SdfLatticeRegion(High: new Vector3(x: 0.1f, y: 0.1f, z: 0.1f), Low: new Vector3(x: 0.01f, y: -0.1f, z: -0.1f))],
            "refined" => [new SdfLatticeRegion(Origin, -Origin, Bound: true)],
            _ => null,
        };
        var (whole, banded, samples) = Lattices(field: field);

        using (whole)
        using (banded)
        using (samples) {
            var band = samples.Band;
            var blocks = (band.Blocks.X * band.Blocks.Y * band.Blocks.Z);

            Assert.InRange(actual: band.StoredBlocks, high: (blocks - 1), low: 1);
            Assert.InRange(actual: band.CellBlocks, high: (blocks - 1), low: 1);

            var expected = Contour(field: field, lattice: whole, regions: regions);
            var actual = Contour(field: field, lattice: banded, regions: regions);

            if (regions is not null) {
                Assert.True(condition: (banded.MeasuredCells > 0), userMessage: "the lattice refines");
                Assert.Equal(expected: whole.RefinedCells, actual: banded.RefinedCells);
            }
            Assert.Equal(expected: whole.MeasuredCells, actual: banded.MeasuredCells);
            Assert.Equal(expected: whole.CrossingEdgeCount, actual: banded.CrossingEdgeCount);
            Assert.True(condition: (expected.QuadCount > 0), userMessage: "the field has a surface");
            Assert.Equal(expected: expected.Positions.ToArray(), actual: actual.Positions.ToArray());
            Assert.Equal(expected: expected.Normals.ToArray(), actual: actual.Normals.ToArray());
            Assert.Equal(expected: expected.Quads.ToArray(), actual: actual.Quads.ToArray());
            Assert.Equal(expected: expected.QuadMaterials.ToArray(), actual: actual.QuadMaterials.ToArray());
            Assert.True(expected.QuadAxes.Span.SequenceEqual(actual.QuadAxes.Span));
            Assert.True(expected.Patches.Span.SequenceEqual(actual.Patches.Span));
            Assert.True(expected.Features.Span.SequenceEqual(actual.Features.Span));
            Assert.True(expected.Solved.Span.SequenceEqual(actual.Solved.Span));
            Assert.True(expected.Beside.Span.SequenceEqual(actual.Beside.Span));
            Assert.Equal(expected: whole.SurfaceSlope(), actual: banded.SurfaceSlope());
        }
    }

    // The last bounds block along Y pulls back two rows. Its fill overwrites rows 6 and 7 of the
    // skipped block before it, so that block stores samples. Along Y the fills 22, 6, 6, 22
    // predict a sheet between rows 4 and 5 even though both enclosures proved the field positive.
    [Theory]
    [InlineData(false, 2)]
    [InlineData(false, 4)]
    [InlineData(true, 2)]
    [InlineData(true, 4)]
    public void AnOverlappingFillCannotSeedAThinSheetBeyondTheBand(bool sheet, int thinFactor) {
        var band = new SdfLatticeBand((12, 10, 4),
            fill: [float.NaN, 22, 22, float.NaN, 6, 6, float.NaN, 22, 6],
            stored: [true, false, false, true, true, false, true, false, false]);
        using var samples = new SdfLatticeSamples(band);
        for (var z = 0; z < 4; z++) {
            for (var y = 0; y < 10; y++) {
                for (var x = 0; x < 12; x++) {
                    if (!samples.StoresAt(x, y, z)) { continue; }
                    var value = sheet && x < 3 ? MathF.Abs(y - 1.5f) - 0.125f :
                        x >= 4 && y is 4 or 5 ? 6f : 22f;
                    samples.Write(x: x, y: y, z: z, value: value, material: 0);
                }
            }
        }
        Assert.True(band.SkippedAt(7, 4, 0) && samples.StoresAt(7, 4, 0));
        Assert.Equal(-1, band.CellIndex(8, 4, 0));
        using var lattice = new SdfSampledLattice(cell: Vector3.One, origin: Vector3.Zero, samples: samples);
        var fine = lattice.Refine(factor: 2, thinFactor: thinFactor);
        Assert.Equal(sheet, !fine.IsEmpty);
        Assert.Equal(sheet, lattice.FineCauses.Thin > 0);
        foreach (var point in fine.Span) { Assert.InRange(point.X, 0f, 2f); }
        Assert.Equal(sheet, SdfSampledLattice.AnySheetBetween(samples, Vector3.One));
    }

    // A plate lying between two sample rows, every sample outside it, is found between the band's samples as between the
    // whole lattice's (SheetsBetween), and a ball's lattice answers from its band as from the whole lattice.
    [Fact]
    public void ASheetBetweenSamplesIsFoundFromTheBand() {
        static float Plate(Vector3 point) => MathF.Max(x: (MathF.Abs(x: (point.Y - (0.5f * Cell))) - 0.001f), y: (MathF.Max(x: MathF.Abs(x: point.X), y: MathF.Abs(x: point.Z)) - 0.06f));
        static float Ball(Vector3 point) => (point.Length() - 0.1f);

        foreach (var (field, plate) in ((Func<Vector3, float>, bool)[])[(Plate, true), (Ball, false)]) {
            var (whole, banded, samples) = Lattices(field: field);

            using (whole)
            using (banded)
            using (samples) {
                var expected = Array.Exists(array: SdfSampledLattice.SheetsBetween(cell: new Vector3(value: Cell), dims: (Samples, Samples, Samples), values: samples.ToWholeValues()), match: static mask => (mask != 0));

                Assert.True(condition: (!plate || expected), userMessage: "the plate lies between two sample rows");
                Assert.True(condition: (samples.Band.StoredBlocks < (samples.Band.Blocks.X * samples.Band.Blocks.Y * samples.Band.Blocks.Z)), userMessage: "the band skips blocks");
                Assert.Equal(expected: expected, actual: SdfSampledLattice.AnySheetBetween(cell: new Vector3(value: Cell), samples: samples));
            }
        }
    }
}
