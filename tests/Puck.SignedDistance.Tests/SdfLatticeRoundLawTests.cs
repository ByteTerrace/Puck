using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeRoundLawTests {
    [Theory]
    [InlineData(1f)]
    [InlineData(0.2f)]
    public void OnlyASheetThatCrossesBetweenTheFinalRowsCloses(float gain) {
        // Both fields approach a sheet at y = 1.35 between the fine rows 1.25 and 1.5. The
        // same coarse uncertainty requests measurements for both. Where the opposing faces
        // stop short of meeting, turning a row inside would add a detached, reversed strip.
        Assert.Equal(0, Quads(-0.016f));
        Assert.True(Quads(0.016f) > 0);

        int Quads(float half) {
            float Field(Vector3 p) {
                var value = gain * MathF.Max(MathF.Abs(p.Y - 1.35f) - half, Rim(p));
                Assert.True(value > 0f);
                return value;
            }
            using var grid = RefinedSheet(Field);
            if (half > 0f) {
                // The lower sample closes. From above, the other face must still be at
                // the upper zero. Mirroring the lower sample would put it below the centre.
                var (rows, _) = grid.SurfaceRows();
                Assert.Contains(rows.ToArray(), p => p.X == 2.5f && p.Z == 2.5f &&
                    MathF.Abs(p.Y - (1.35f + half)) < 1e-5f);
            }
            return grid.Contour().QuadCount;
        }
    }

    [Fact]
    public void ATaperKeepsBothSidesOutwardWhenItsTipChangesRows() {
        // The first 16 mm of solid at x = 2.5 lies between fine rows. At the next line
        // the upper face approaches y = 1.5. The two rows must join before the wedge
        // thickens, with the underside's normal kept off the closing wall.
        static float Field(Vector3 p) => MathF.Max(Rim(p), MathF.Max(1.35f - p.Y, p.Y - 1.366f - 0.4f * (p.X - 2.5f)));
        static Vector3 Slope(Vector3 p) {
            const float Step = 0.0001f;
            var slope = Vector3.Zero;
            for (var axis = 0; axis < 3; axis++) {
                var offset = Vector3.Zero;
                offset[axis] = Step;
                slope[axis] = (Field(p + offset) - Field(p - offset)) / (2 * Step);
            }
            return slope;
        }

        using var grid = RefinedSheet(Field);
        var (rows, edges) = grid.SurfaceRows();
        var values = new float[rows.Length];
        var answers = new float[rows.Length * (int)SdfEdgeRoot.AnswerWords];
        _ = SdfEdgeRoot.Search(rows.Span, edges.Span, static (points, distances, gradients, _) => {
            for (var i = 0; i < points.Length; i++) {
                distances[i] = Field(points[i]);
                gradients[i] = Slope(points[i]);
            }
        }, values, answers);
        grid.AnswerSurface(0, values, answers);
        var contour = grid.Contour();
        var uses = new Dictionary<(int, int), int>();
        for (var i = 0; i < contour.QuadCount; i++) {
            var quad = contour.Quads.Span.Slice(i * 4, 4);
            Face(quad[0], quad[1], quad[2]);
            if (quad[2] != quad[3]) { Face(quad[0], quad[2], quad[3]); }
        }
        Assert.NotEmpty(uses);
        Assert.All(uses.Values, count => Assert.Equal(2, count));

        void Face(int i, int j, int k) {
            var a = contour.PositionOf(i);
            var b = contour.PositionOf(j);
            var c = contour.PositionOf(k);
            var middle = (a + b + c) / 3f;
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), Slope(middle)) >= 0f, $"reversed face at {middle}");
            Edge(i, j);
            Edge(j, k);
            Edge(k, i);
        }
        void Edge(int a, int b) {
            var pair = a < b ? (a, b) : (b, a);
            uses[pair] = uses.GetValueOrDefault(pair) + 1;
        }
    }

    private static float Rim(Vector3 p) => MathF.Max(MathF.Abs(p.X - 2.5f), MathF.Abs(p.Z - 2.5f)) - 2.1f;

    private static SdfSampledLattice RefinedSheet(Func<Vector3, float> field) {
        const int Width = 6, Height = 4, Depth = 6;
        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) {
            values[i] = field(new Vector3(i % Width, i / Width % Height, i / (Width * Height)));
        }
        var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Depth, values, new int[values.Length]);
        for (var points = grid.Refine(4); !points.IsEmpty; points = grid.RefineNear()) {
            var samples = new float[points.Length];
            for (var i = 0; i < samples.Length; i++) {
                var p = points.Span[i];
                samples[i] = field(new Vector3(p.X, p.Y, p.Z));
            }
            grid.AnswerRefinement(0, samples, new int[samples.Length]);
        }
        Assert.True(grid.RefinementMap().Thin > 0);
        return grid;
    }

    [Theory]
    [InlineData(0.05f)]
    [InlineData(1f)]
    public void AWideningSheetDoesNotEndAtItsFirstPairOfInsideRows(float gain) {
        // The x=2 line lies just outside at y=1 and y=2. The same rows are both
        // inside at x=3. The field crosses twice on both lines and all the way between.
        const int Width = 6, Height = 4, Depth = 5;
        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) {
            var half = 0.45f + 0.1f * (i % Width - 2);
            values[i] = gain * (MathF.Abs(i / Width % Height - 1.5f) - half);
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Depth, values, new int[values.Length]);
        var points = grid.Refine(4);
        Assert.Equal(SdfCellFlag.Measured, grid.RefinementMap().Flag(new Vector3(2.5f, 1.5f, 2.5f)));
        Assert.Contains(points.ToArray(), p => p.X == 2.5f && p.Y == 1.5f && p.Z == 2.5f);
    }

    // Two adjacent lines see a thin plate. Its taper continues along one line alone,
    // beyond the two-line sheet test. The centred derivative weakens at that taper.
    [Fact]
    public void AThinRimStillMeasuresWhereTheOneSidedSlopeTurnsBack() {
        const int Width = 8, Height = 4, Depth = 8;
        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) {
            var x = i % Width;
            var y = i / Width % Height;
            var z = i / (Width * Height);
            var thickness = z == 3 || (z == 4 && x <= 3) ? 0.03f : -0.18f;
            values[i] = MathF.Abs(y - 1.25f) - thickness;
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Depth, values, new int[values.Length]);
        var region = new SdfLatticeRegion(new Vector3(4.1f, 1.1f, 3.1f), new Vector3(4.9f, 1.9f, 3.9f));
        var points = grid.Refine(4, [region]);
        Assert.Equal(SdfCellFlag.Measured, grid.RefinementMap().Flag(new Vector3(4.5f, 1.5f, 3.5f)));
        Assert.Contains(points.ToArray(), p => p.X == 4.25f && p.Y == 1.25f && p.Z == 3f);
    }

    [Theory]
    [InlineData(false, false, 0.5f)]
    [InlineData(false, true, 1f)]
    [InlineData(true, false, 1f)]
    public void ACloserFloorOffsetMustKeepEveryComponent(bool allOutside, bool detached, float share) {
        // A resolved ball can move its outer shell inward. A detached component
        // with no surviving neighbour needs the full shift.
        var values = new float[9 * 5 * 5];
        for (var i = 0; i < values.Length; i++) {
            var point = new Vector3(i % 9, i / 9 % 5, i / 45);
            values[i] = Vector3.Distance(point, new Vector3(2f)) + (allOutside ? 0.3f : -0.3f);
            if (detached) { values[i] = MathF.Min(values[i], Vector3.Distance(point, new Vector3(7, 2, 2)) + 0.6f); }
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, 9, 5, 5, values, new int[values.Length]);
        using var scan = grid.BeginFloorOffset();
        while (!scan.Advance(WorkBudget.Until(1))) { }
        Assert.Equal(share * 0.5f * Vector3.One.Length(), grid.FloorOffset, precision: 5);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.05f)]
    public void ASubcellSolidUsesItsMeasuredFieldScaleAndKeepsTheOuterRing(float gain) {
        var values = new float[8 * 8 * 8];
        for (var i = 0; i < values.Length; i++) {
            var q = Vector3.Abs(new Vector3(i % 8, i / 8 % 8, i / 64) - new Vector3(3.5f));
            values[i] = gain * (MathF.Max(q.X, MathF.Max(q.Y, q.Z)) - 0.2f);
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, 8, 8, 8, values, new int[values.Length]);
        using var scan = grid.BeginFloorOffset();
        while (!scan.Advance(WorkBudget.Until(1))) { }
        Assert.Equal(0.5f * Vector3.One.Length(), grid.FloorOffset / gain, precision: 5);
        Assert.InRange(grid.FloorOffset, float.BitIncrement(values.Min()), float.BitDecrement(values[0]));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void AnOccupiedFlankDoesNotHideTheAdjacentRim(float sign) {
        // The two outside samples are a little above the two neighbouring
        // shapes. The missing first shape lies between those samples.
        const int Side = 7;
        var origin = new Vector3(-3f);
        var samples = new float[Side * Side * Side];
        static float Distance(float x) => MathF.Min(MathF.Abs(x - 0.35f) - 0.346f, 1.16f - x);
        for (var i = 0; i < samples.Length; i++) { samples[i] = Distance(sign * (i % Side - 3)); }
        using var grid = new SdfSampledLattice(origin, Vector3.One, Side, Side, Side, samples, new int[samples.Length]);
        var fine = grid.Refine(2, []).ToArray();
        Assert.Contains(fine, p => p.X == sign * 0.5f && p.Y == 0f && p.Z == 0f && Distance(sign * p.X) < 0f);
    }

    // A neighbouring film flattens one slope approaching the outer film. The coarse Z rows
    // at 27.6 and 47.2 mm both miss it. A fine row between them passes through its middle.
    [Theory]
    [InlineData(-1f)]
    [InlineData(1f)]
    public void TheOuterFilmOfAStackKeepsBothFaces(float direction) {
        var origin = new Vector3(0f, 0f, direction > 0f ? -0.09f : -0.0668f);
        var cell = new Vector3(0.071f, 0.071f, 0.0196f);
        float Field(float z) {
            var depth = z * direction;
            return MathF.Min(MathF.Min(MathF.Abs(depth), MathF.Abs(depth + 0.035f)),
                MathF.Min(MathF.Abs(depth - 0.035f), MathF.Abs(depth + 0.07f))) - 0.003f;
        }
        var values = new float[5 * 5 * 9];
        for (var i = 0; i < values.Length; i++) { values[i] = Field(origin.Z + i / 25 * cell.Z); }
        using var grid = new SdfSampledLattice(origin, cell, 5, 5, 9, values, new int[values.Length]);
        for (var points = grid.Refine(3); !points.IsEmpty; points = grid.RefineNear()) {
            var samples = new float[points.Length];
            for (var i = 0; i < samples.Length; i++) { samples[i] = Field(points.Span[i].Z); }
            grid.AnswerRefinement(0, samples, new int[samples.Length]);
        }

        var contour = grid.Contour();
        var positions = MemoryMarshal.Cast<float, Vector3>(contour.Positions.Span);
        var faces = 0;
        foreach (var point in positions) {
            var distance = direction * point.Z - 0.035f;
            if (MathF.Abs(distance) < 0.006f) { faces |= distance < 0f ? 1 : 2; }
        }
        Assert.Equal(3, faces);
    }

    // A bar is thinner than a fine X step. The Y interval is narrow enough that a scan along X
    // can mistake either exterior face for a continuation of the bar.
    [Theory]
    [InlineData(0.125f)]
    [InlineData(0.25f)]
    [InlineData(0.375f)]
    public void ClosingAThinBarKeepsItsExteriorFacesOutside(float shift) {
        const int Width = 9, Height = 9, Depth = 15;
        var cell = new Vector3(0.0147f, 0.000782f, 0.0148f);
        var origin = -cell * new Vector3(4, 4, 7);
        var centre = new Vector3(cell.X * shift, 0.00006f, 0);
        var half = new Vector3(0.003f, 0.002f, 0.06f);
        float Field(Vector3 point) {
            var d = Vector3.Abs(point - centre) - half;
            return MathF.Min(0f, MathF.Max(d.X, MathF.Max(d.Y, d.Z))) + Vector3.Max(d, Vector3.Zero).Length();
        }

        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + cell * new Vector3(i % Width, i / Width % Height, i / (Width * Height)));
        }
        using var grid = new SdfSampledLattice(origin, cell, Width, Height, Depth, values, new int[values.Length]);
        for (var points = grid.Refine(2); !points.IsEmpty; points = grid.RefineNear()) {
            var samples = new float[points.Length];
            for (var i = 0; i < samples.Length; i++) {
                var p = points.Span[i];
                samples[i] = Field(new Vector3(p.X, p.Y, p.Z));
            }
            grid.AnswerRefinement(0, samples, new int[samples.Length]);
        }

        var quads = grid.Contour().Quads.Span;
        var sides = new Dictionary<(int, int), int>();
        for (var i = 0; i < quads.Length; i++) {
            var a = quads[i];
            var b = quads[i % 4 == 3 ? i - 3 : i + 1];
            if (a == b) { continue; }
            var side = a < b ? (a, b) : (b, a);
            sides[side] = sides.GetValueOrDefault(side) + 1;
        }
        Assert.NotEmpty(sides);
        Assert.All(sides.Values, static count => Assert.Equal(2, count));
    }

    [Fact]
    public void ARefinedShellUsesTheSameCrossingsAcrossCoarseWordBoundaries() {
        var plain = Crossings(0);
        var across = Crossings(59);
        Assert.NotEmpty(plain.Points);
        Assert.Equal(plain.Points, across.Points);
        Assert.Equal(plain.Edges, across.Edges);

        static (Vector4[] Points, Vector4[] Edges) Crossings(int padding) {
            const int Side = 11;
            var width = padding + Side;
            var origin = new Vector3(-5 - padding, -5, -5);
            var values = new float[width * Side * Side];
            for (var i = 0; i < values.Length; i++) {
                values[i] = (origin + new Vector3(i % width, i / width % Side, i / (width * Side))).Length() - 2.23f;
            }
            using var lattice = new SdfSampledLattice(origin, Vector3.One, width, Side, Side, values, new int[values.Length]);
            var region = new SdfLatticeRegion(new Vector3(-3), new Vector3(3), 4, Bound: true);
            for (var points = lattice.Refine(4, [region]); !points.IsEmpty; points = lattice.RefineNear()) {
                var answer = new float[points.Length];
                for (var row = 0; row < points.Length; row++) {
                    var p = points.Span[row];
                    answer[row] = new Vector3(p.X, p.Y, p.Z).Length() - 2.23f;
                }
                lattice.AnswerRefinement(0, answer, new int[answer.Length]);
            }
            Assert.True(lattice.MeasuredCells > 0);
            var (rows, edges) = lattice.SurfaceRows();
            return (rows.ToArray(), edges.ToArray());
        }
    }

    [Fact]
    public void AReversedMaterialSeamKeepsItsWeldedCopiesTogether() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        var field = new SdfFieldEvaluator(builder.Plane(Vector3.UnitZ, 0f, material).Build());
        Vector3[] vertices = [Vector3.Zero, new(0.01f, 0f, 0f), new(0.003f, -0.01f, 0f),
            new(0.003f, -0.0005f, 0f), new(0.003f, -0.0005f, 0f)];
        var original = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan(0, 3)).ToArray(),
            new float[9], new[] { 1, 0, 2, 2 }, new[] { material });
        uint[] triangles = [0, 1, 4, 1, 0, 2];
        using var cut = original.BeginSettleCut(vertices, triangles, new[] { 0, 1, 2, 3, 3 },
            field, 0.005f, null, null);
        while (!cut.Advance(WorkBudget.Until(1))) { }
        Assert.Equal(vertices[3], vertices[4]);
        for (var i = 0; i < triangles.Length; i += 3) {
            var a = vertices[triangles[i]];
            Assert.True(Vector3.Cross(vertices[triangles[i + 1]] - a, vertices[triangles[i + 2]] - a).Z > 0f);
        }
    }

    [Fact]
    public void AnIndexedRimChecksTheWholeWeldedSiteEvenWhenEveryFaceNeedsAProbe() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Plane(Vector3.UnitZ, 0f, material).Build(),
            SdfFieldReading.Render, regional: true);
        Vector3[] vertices = [Vector3.Zero, new(0.01f, 0f, 0f), new(0.003f, -0.01f, 0f),
            new(0.003f, -0.0005f, 0f), Vector3.Zero, new(0.01f, 0f, 0f)];
        // Each face agrees perfectly with its own corners. Only the two copies at the
        // crease reveal that the first triangle is on the wrong side of the field.
        Vector3[] normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ];
        var original = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan()).ToArray(),
            MemoryMarshal.Cast<Vector3, float>(normals.AsSpan()).ToArray(), new[] { 4, 5, 3, 3, 1, 0, 2, 2 }, new[] { material, material });
        uint[] triangles = [4, 5, 3, 1, 0, 2];
        using var pass = original.BeginSettleFans(vertices, triangles, new[] { 0, 1, 2, 3, 0, 1 },
            field, 0.005f, null, null);
        while (!pass.Advance(WorkBudget.Until(1))) { }
        Assert.Equal(vertices[0], vertices[4]);
        Assert.Equal(vertices[1], vertices[5]);
        for (var i = 0; i < triangles.Length; i += 3) {
            var a = vertices[triangles[i]];
            Assert.True(Vector3.Cross(vertices[triangles[i + 1]] - a, vertices[triangles[i + 2]] - a).Z > 0f);
        }
    }

    [Fact]
    public void IndexedFacesCanAgreeWithTheirWholeFanOnTheWrongWall() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Box(new(5f, 0.02f, 5f), 0f, material).Build(),
            SdfFieldReading.Render, regional: true);
        // This face is the only one at each site. Its normal and every shading copy
        // point up, while the centre is below the midplane of the sheet.
        Vector3[] before = [new(0, -0.17f, 0), new(0, -0.17f, 0.65f), new(0.65f, -0.17f, 0)];
        var original = new SdfContour(MemoryMarshal.Cast<Vector3, float>(before.AsSpan()).ToArray(),
            new float[] { 0, 1, 0, 0, 1, 0, 0, 1, 0 }, new[] { 0, 1, 2, 2 }, new[] { material });
        var resumed = Solve(WorkBudget.Until(1));
        Assert.Equal(Solve(WorkBudget.Unbounded), resumed);
        Assert.All(resumed, p => Assert.InRange(p.Y, 0.0001f, 0.17f));
        Assert.Equal(before[1] - before[0], resumed[1] - resumed[0]);
        Assert.Equal(before[2] - before[0], resumed[2] - resumed[0]);

        Vector3[] Solve(WorkBudget budget) {
            var vertices = before.ToArray();
            var moved = new StrongBox<bool>();
            using var pass = original.BeginSettleFans(vertices, new uint[] { 0, 1, 2 }, new[] { 0, 1, 2 },
                field, 1f, null, null, moved);
            if (budget.Spent) {
                Assert.False(pass.Advance(budget));
                Assert.False(moved.Value);
                Assert.Equal(before, vertices);
            }
            while (!pass.Advance(budget)) { }
            Assert.True(moved.Value);
            return vertices;
        }
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(6, false)]
    public void TheFinalFanChecksOpposedCopiesRegardlessOfTheOriginalVertexCount(int originals, bool indexed) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Plane(Vector3.UnitZ, 0f, material).Build(),
            SdfFieldReading.Render, regional: indexed);
        Vector3[] vertices = [Vector3.Zero, new(0.01f, 0f, 0f), new(0.003f, -0.01f, 0f),
            new(0.003f, -0.0005f, 0f), Vector3.Zero, new(0.01f, 0f, 0f)];
        var original = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan(0, originals)).ToArray(),
            new float[3 * originals], new[] { 1, 0, 2, 2 }, new[] { material });
        uint[] triangles = [4, 5, 3, 1, 0, 2];
        int[] sites = [0, 1, 2, 3, 0, 1];
        Assert.True(Check());
        Assert.Equal(vertices[0], vertices[4]);
        Assert.Equal(vertices[1], vertices[5]);
        for (var i = 0; i < triangles.Length; i += 3) {
            var a = vertices[triangles[i]];
            Assert.True(Vector3.Cross(vertices[triangles[i + 1]] - a, vertices[triangles[i + 2]] - a).Z > 0f);
        }
        var settled = vertices.ToArray();
        Assert.False(Check());
        Assert.Equal(settled, vertices);

        bool Check() {
            var moved = new StrongBox<bool>();
            using var pass = original.BeginSettleFans(vertices, triangles, sites, field, 0.005f, null, null, moved);
            while (!pass.Advance(WorkBudget.Until(1))) { }
            return moved.Value;
        }
    }

    [Fact]
    public void AClosingFaceCanSlideBackToItsWallWhenNoOneCornerCanReachIt() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Box(new(5f, 0.02f, 5f), 0f, material).Build());
        // All three shading normals agree with the winding. Opposite X crossings
        // on the corner patches reveal a turn. The centre must rise by 0.17.
        // One corner moving the full 0.45 cell could lift it only 0.15.
        var rim = new SdfContour(
            Positions: new float[] { 0, -0.17f, 0, 0, -0.17f, 0.65f, 0.65f, -0.17f, 0 },
            Normals: new float[] { 0, 1, 0, 0, 1, 0, 0, 1, 0 },
            Quads: new int[] { 0, 1, 2, 2 },
            QuadMaterials: new[] { material }) {
            QuadAxes = new sbyte[] { 2 },
            Patches = new float[] { -1, 1, 0, 1, 1, 0, 0, 1, 0 },
        };
        using var pass = rim.BeginFinish(Vector3.One, field: field);
        while (!pass.Advance(WorkBudget.Until(1))) { }
        var settled = pass.Take();
        Assert.Equal(1, settled.QuadCount);
        var a = settled.PositionOf(settled.Quads.Span[0]);
        var b = settled.PositionOf(settled.Quads.Span[1]);
        var c = settled.PositionOf(settled.Quads.Span[2]);
        Assert.True(Vector3.Cross(b - a, c - a).Y > 0f);
        Assert.True(a.Y > 0f && MathF.Abs(a.Y - 0.02f) < 0.15f);
        Assert.Equal(a.Y, b.Y);
        Assert.Equal(a.Y, c.Y);
        Assert.Equal(new Vector3(0, 0, 0.65f), b - a);
        Assert.Equal(new Vector3(0.65f, 0, 0), c - a);
    }

    [Fact]
    public void AReversedRimCanMoveItsTipWithoutTurningTheAdjacentFace() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        var field = new SdfFieldEvaluator(builder.Plane(Vector3.UnitZ, 0f, material).Build());
        var rim = new SdfContour(
            Positions: new float[] { 0, 0, 0, 0.01f, 0, 0, 0.003f, -0.0005f, 0, 0.003f, -0.01f, 0 },
            Normals: new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 },
            Quads: new int[] { 0, 1, 2, 2, 1, 0, 3, 3 },
            QuadMaterials: new[] { material, material });

        using var pass = rim.BeginFinish(new Vector3(0.005f), field: field);
        while (!pass.Advance(WorkBudget.Unbounded)) { }
        var settled = pass.Take();
        Assert.Equal(2, settled.QuadCount);
        for (var quad = 0; quad < settled.QuadCount; quad++) {
            var corners = settled.Quads.Span.Slice(4 * quad, 4);
            var a = settled.PositionOf(corners[0]);
            var b = settled.PositionOf(corners[1]);
            var c = settled.PositionOf(corners[2]);
            Assert.True(Vector3.Cross(b - a, c - a).Z > 0f);
            Assert.Equal(0f, c.Z);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AnOpposingGradientAtABlendKeepsTheRootButCannotTiltItsNeighbours(int factor) {
        const int Side = 9;
        var origin = new Vector3(-0.4f);
        var cell = new Vector3(0.1f);
        var values = new float[Side * Side * Side];
        static float Field(Vector3 p) => p.X - 0.023f;
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + cell * new Vector3(i % Side, i / Side % Side, i / (Side * Side)));
        }

        SdfContour Bake(bool blended) {
            using var grid = new SdfSampledLattice(origin, cell, Side, Side, Side, values, new int[values.Length]);
            if (factor > 1) {
                var points = grid.Refine(factor, [new(origin, -origin, Bound: true)]);
                var fine = new float[points.Length];
                for (var i = 0; i < fine.Length; i++) {
                    var p = points.Span[i];
                    fine[i] = Field(new Vector3(p.X, p.Y, p.Z));
                }
                grid.AnswerRefinement(0, fine, new int[fine.Length]);
            }
            var (rows, edges) = grid.SurfaceRows();
            var roots = new float[rows.Length];
            var planes = new float[rows.Length * (int)SdfEdgeRoot.AnswerWords];
            _ = SdfEdgeRoot.Search(rows.Span, edges.Span, (points, probed, gradients, _) => {
                for (var i = 0; i < points.Length; i++) {
                    probed[i] = Field(points[i]);
                    gradients[i] = Vector3.UnitX;
                }
            }, roots, planes, default, 1f);
            if (blended) {
                // Give every fifth root the other branch's normal at the same location.
                // No neighbouring patch loses all four of its supporting planes.
                var changed = 0;
                for (var i = 0; i < rows.Length; i++) {
                    if (edges.Span[i].Z <= 0f || i % 5 != 0) { continue; }
                    var at = i * (int)SdfEdgeRoot.AnswerWords;
                    planes[at] = -0.25f;
                    planes[at + 1] = 0.8f;
                    changed++;
                }
                Assert.True(changed > 0);
            }
            grid.AnswerSurface(0, roots, planes);
            return grid.Contour();
        }
        var clean = Bake(false);
        var other = Bake(true);
        Assert.True(clean.QuadCount > 0);
        Assert.Equal(clean.Quads.ToArray(), other.Quads.ToArray());
        Assert.Equal(clean.VertexCount, other.VertexCount);
        for (var i = 0; i < clean.VertexCount; i++) {
            Assert.InRange(Vector3.Distance(clean.PositionOf(i), other.PositionOf(i)), 0f, 0.000001f);
            Assert.True(Vector3.Dot(Vector3.UnitX, other.NormalOf(i)) > 0.999f);
        }
    }

    // Exercise both a single dense round and a measured second round, with replies split in
    // reverse order to catch a compacted GPU range accidentally treated as consecutive slots.
    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    public void CoarserCertificatesPreserveTheUncertifiedSurface(int factor) {
        const int Side = 11;
        var cell = new Vector3(0.125f);
        var origin = new Vector3(-0.625f);
        var centre = new Vector3(0.023f, -0.017f, 0.031f);
        var values = new float[Side * Side * Side];
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell);
        }

        var expected = Extract(default);
        var actual = Extract(new SdfFieldCertificate(1f, 0.00004f));
        Assert.True(actual.Fine < expected.Fine);
        Assert.True(actual.Rows < expected.Rows);
        Assert.Equal(expected.Mesh.Quads.ToArray(), actual.Mesh.Quads.ToArray());
        Assert.Equal(expected.Mesh.QuadMaterials.ToArray(), actual.Mesh.QuadMaterials.ToArray());
        Assert.Equal(expected.Mesh.VertexCount, actual.Mesh.VertexCount);
        var exact = MemoryMarshal.Cast<float, Vector3>(expected.Mesh.Positions.Span);
        var certified = MemoryMarshal.Cast<float, Vector3>(actual.Mesh.Positions.Span);
        for (var i = 0; i < exact.Length; i++) {
            Assert.InRange(Vector3.Distance(exact[i], certified[i]), 0f, 0.0001f);
        }

        float Field(Vector3 p) => Vector3.Distance(p, centre) - 0.426f;

        (SdfContour Mesh, int Fine, int Rows) Extract(SdfFieldCertificate certificate) {
            using var lattice = new SdfSampledLattice(cell: cell, origin: origin,
                samplesX: Side, samplesY: Side, samplesZ: Side, values: values, materials: new int[values.Length]) {
                Certificate = certificate,
            };
            var count = 0;
            for (var points = lattice.Refine(factor, [new(origin, -origin)]); !points.IsEmpty; points = lattice.RefineNear()) {
                var distances = new float[points.Length];
                var materials = new int[points.Length];
                count += points.Length;
                for (var i = 0; i < points.Length; i++) {
                    var p = points.Span[i];
                    distances[i] = Field(new Vector3(p.X, p.Y, p.Z));
                    materials[i] = p.X < 0 ? 1 : 2;
                }
                var half = distances.Length / 2;
                lattice.AnswerRefinement(half, distances.AsSpan(half), materials.AsSpan(half));
                lattice.AnswerRefinement(0, distances.AsSpan(0, half), materials.AsSpan(0, half));
            }
            var (rows, edges) = lattice.SurfaceRows();
            Assert.Equal(lattice.MostFineSamples, count + lattice.CertifiedSamples);
            Assert.Equal(certificate.Enabled, lattice.CertifiedSamples > 0 && lattice.CertifiedGradientCells > 0);
            var roots = new float[rows.Length];
            var planes = new float[rows.Length * (int)SdfEdgeRoot.AnswerWords];
            _ = SdfEdgeRoot.Search(rows.Span, edges.Span, (points, probed, gradients, _) => {
                for (var i = 0; i < points.Length; i++) {
                    probed[i] = Field(points[i]);
                    gradients[i] = Vector3.Normalize(points[i] - centre);
                }
            }, roots, planes, default, 1f);
            lattice.AnswerSurface(0, roots, planes);
            return (lattice.Contour().Finished(lattice.ContourCell), count, rows.Length);
        }
    }

    // An off-centre ball, its complement and a scaled field. A bound region forces the oracle to
    // sample every candidate densely, including the cells where a tangency misses all coarse corners.
    [Theory]
    [InlineData(1f, 2)]
    [InlineData(-1f, 3)]
    [InlineData(0.125f, 4)]
    public void PlanningDropsNoDenseCrossing(float scale, int factor) {
        const int Side = 15;
        var origin = new Vector3(-0.875f);
        var cell = new Vector3(0.125f);
        var values = new float[Side * Side * Side];
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell);
        }

        using var dense = Make();
        using var planned = Make();
        var expected = Crossings(dense, bound: true);
        var actual = Crossings(planned, bound: false);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        Assert.True(planned.PlannedSamples < dense.PlannedSamples);
        Assert.True(planned.MostFineSamples < dense.MostFineSamples);
        Assert.Equal(0, planned.NearCells.Missed);

        float Field(Vector3 p) => scale * (Vector3.Distance(p, new Vector3(0.023f, -0.035f, 0.057f)) - 0.481f);
        SdfSampledLattice Make() => new(cell: cell, origin: origin, samplesX: Side, samplesY: Side, samplesZ: Side,
            values: values, materials: new int[values.Length]);

        (Vector4 Start, uint Axis, float Length, bool Inside)[] Crossings(SdfSampledLattice lattice, bool bound) {
            _ = lattice.Plan(factor, 0, [new SdfLatticeRegion(origin, -origin, Bound: bound)]);
            for (var points = lattice.RefinePlanned(); !points.IsEmpty; points = lattice.RefineNear()) {
                var samples = new float[points.Length];
                for (var i = 0; i < points.Length; i++) {
                    var p = points.Span[i];
                    samples[i] = Field(new Vector3(p.X, p.Y, p.Z));
                }
                lattice.AnswerRefinement(0, samples, new int[samples.Length]);
            }
            Assert.Equal(factor, lattice.Refinement);
            var (starts, edges) = lattice.SurfaceRows();
            var crossings = new List<(Vector4, uint, float, bool)>();
            for (var i = 0; i < edges.Length; i++) {
                var edge = edges.Span[i];
                if (edge == Vector4.Zero) { continue; }
                crossings.Add((starts.Span[i], (uint)edge.W & SdfEdgeRoot.AxisMask, edge.Z, edge.X < 0f));
            }
            Assert.Equal(lattice.CrossingEdgeCount, crossings.Count);
            return [.. crossings];
        }
    }

    [Fact]
    public void ACurvedCellInsideTheBandSkipsOnlyWhenClearAndUnbound() {
        const int Side = 7;
        var origin = new Vector3(-0.375f);
        var cell = new Vector3(0.125f);
        var values = new float[Side * Side * Side];
        for (var i = 0; i < values.Length; i++) {
            var p = origin + new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell;
            values[i] = p.Z + 0.03125f + 0.5f * (p.X * p.X + p.Y * p.Y);
        }
        // The closest of the eight corners is 1/32 from zero, inside half a cell's diagonal and
        // the curvature stencil's surface band. Half the sum of the second differences is 1/64.
        var clear = new SdfLatticeRegion(new Vector3(0.01f), new Vector3(0.11f));
        using var skipped = Make();
        Assert.Equal(0L, skipped.Plan(4, 0, [clear]));
        Assert.True(skipped.RefinePlanned().IsEmpty);

        using var glyph = Make();
        var dense = glyph.Refine(4, [clear, clear with { Bound = true }]);
        Assert.Equal(5 * 5 * 5 - 8, dense.Length);
        Assert.False(glyph.NearPending);

        using var gap = Make();
        var support = (cell * 0.5f, new Vector3(0.05f), Quaternion.Identity, Vector3.UnitZ);
        Assert.False(gap.Refine(4, [clear with { Factor = 4, Gap = support }]).IsEmpty);
        Assert.Equal(1, gap.RefinementMap().GapPlans);

        using var crossed = Make();
        var below = clear with { Low = clear.Low - Vector3.UnitZ * cell.Z, High = clear.High - Vector3.UnitZ * cell.Z };
        Assert.False(crossed.Refine(4, [below]).IsEmpty);

        SdfSampledLattice Make() => new(cell: cell, origin: origin, samplesX: Side, samplesY: Side, samplesZ: Side,
            values: values, materials: new int[values.Length]);
    }

    [Fact]
    public void DisconnectedPatchesMeasureTheirSharedFacesAndEdgesBeforeTheRing() {
        const int Side = 6;
        var values = new float[Side * Side * Side];
        Array.Fill(values, 0.4f);
        values[2 + Side * (2 + Side * 2)] = -0.2f;
        values[3 + Side * (3 + Side * 3)] = -0.2f;
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Side, Side, Side, values, new int[values.Length]);
        _ = grid.Refine(4);
        var map = grid.RefinementMap();
        Assert.Equal(SdfCellFlag.Measured, map.Flag(new Vector3(2.5f)));
        Assert.Equal(SdfCellFlag.Measured, map.Flag(new Vector3(1.5f, 2.5f, 2.5f)));
        Assert.Equal(SdfCellFlag.Measured, map.Flag(new Vector3(1.5f, 1.5f, 2.5f)));
        Assert.Equal(SdfCellFlag.Ring, map.Flag(new Vector3(1.5f)));
        Assert.False(grid.NearPending);
    }

    [Fact]
    public void ThinAndMultiPatchCellsKeepTheirFullFirstRound() {
        // Two opposite corners inside give two disconnected patches, despite a flat stencil on each axis.
        using var patches = new SdfSampledLattice(cell: Vector3.One, origin: Vector3.Zero,
            samplesX: 2, samplesY: 2, samplesZ: 2, materials: new int[8],
            values: new float[] { -0.2f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, -0.2f });
        Assert.Equal(5 * 5 * 5 - 8, patches.Refine(4, [new(Vector3.Zero, Vector3.One)]).Length);
        Assert.Equal(5 * 5 * 5 - 8, patches.FineCauses.Patches);
        Assert.False(patches.NearPending);

        // A sheet spans all nine cells of one layer, between two outside rows. Even the cells at the
        // edge of the region must measure the interior of the sheet in the first round.
        var values = new float[4 * 4 * 4];
        for (var i = 0; i < values.Length; i++) { values[i] = MathF.Abs(i / 16 - 1.5f) - 0.2f; }
        using var sheet = new SdfSampledLattice(cell: Vector3.One, origin: Vector3.Zero,
            samplesX: 4, samplesY: 4, samplesZ: 4, materials: new int[values.Length], values: values);
        var layer = new SdfLatticeRegion(new Vector3(0, 0, 1.1f), new Vector3(3, 3, 1.9f));
        Assert.Equal(13 * 13 * 5 - 4 * 4 * 2, sheet.Refine(4, [layer]).Length);
        Assert.Equal(9, sheet.RefinementMap().Thin);
        Assert.False(sheet.NearPending);
    }

    [Fact]
    public void SuspendingAtEveryBoundaryKeepsBothRoundsAndTheFinishedContour() {
        const int Side = 13;
        var cell = new Vector3(0.125f);
        var origin = new Vector3(-0.75f);
        var values = new float[Side * Side * Side];
        var regions = new SdfLatticeRegion[] { new(new Vector3(-0.6f), new Vector3(0.6f)) };
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + (new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell));
        }

        using var direct = Make();
        using var sliced = Make();
        var plan = direct.Plan(8, 0, regions);
        Run(sliced.BeginPlan(8, 0, regions, null, null));
        Assert.Equal(plan, sliced.PlannedSamples);
        var points = direct.RefinePlanned();
        Run(sliced.BeginRefinePlanned());
        Assert.False(points.IsEmpty);
        while (!points.IsEmpty) {
            Same<Vector4>(points.Span, sliced.RefinedPoints.Span);
            var distance = new float[points.Length];
            var materials = new int[points.Length];
            for (var i = 0; i < points.Length; i++) {
                var p = points.Span[i];
                distance[i] = Field(new Vector3(p.X, p.Y, p.Z));
                materials[i] = p.X < 0 ? 1 : 2;
            }
            direct.AnswerRefinement(0, distance, materials);
            sliced.AnswerRefinement(0, distance, materials);
            points = direct.RefineNear();
            Run(sliced.BeginRefineNear());
            Assert.Equal(points.Length, sliced.RefinedPoints.Length);
        }

        var (rows, edges) = direct.SurfaceRows();
        Run(sliced.BeginSurfaceRowsPlan());
        Run(sliced.BeginSurfaceRows());
        Same<Vector4>(rows.Span, sliced.ListedSurfaceRows.Points.Span);
        Same<Vector4>(edges.Span, sliced.ListedSurfaceRows.Edges.Span);
        var roots = new float[rows.Length];
        var answers = new float[rows.Length * (int)SdfEdgeRoot.AnswerWords];
        _ = SdfEdgeRoot.Search(answers: answers, edges: edges.Span, points: rows.Span, values: roots, probe: (samples, probed, gradients, _) => {
            for (var i = 0; i < samples.Length; i++) {
                probed[i] = Field(samples[i]);
                gradients[i] = 2 * samples[i];
            }
        });
        direct.AnswerSurface(0, roots, answers);
        sliced.AnswerSurface(0, roots, answers);
        var expected = direct.Contour().Finished(direct.ContourCell);
        using var extraction = sliced.BeginContour();
        var spent = WorkBudget.Until(1);
        while (!extraction.Advance(spent)) { }
        using var finish = extraction.Take().BeginFinish(sliced.ContourCell);
        while (!finish.Advance(spent)) { Assert.False(finish.Ended); }
        var actual = finish.Take();
        Assert.True(actual.QuadCount > 0);
        Same<float>(expected.Positions.Span, actual.Positions.Span);
        Same<float>(expected.Normals.Span, actual.Normals.Span);
        Same<int>(expected.Quads.Span, actual.Quads.Span);
        Same<int>(expected.QuadMaterials.Span, actual.QuadMaterials.Span);
        Same<float>(expected.Patches.Span, actual.Patches.Span);
        Same<bool>(expected.Features.Span, actual.Features.Span);
        Same<bool>(expected.Solved.Span, actual.Solved.Span);
        Same<sbyte>(expected.Beside.Span, actual.Beside.Span);
        Same<sbyte>(expected.QuadAxes.Span, actual.QuadAxes.Span);

        SdfSampledLattice Make() => new(cell: cell, origin: origin, samplesX: Side, samplesY: Side, samplesZ: Side,
            values: values, materials: new int[values.Length]);
        static float Field(Vector3 p) => p.LengthSquared() - 0.18f;
        static void Run(SdfLatticeSteps operation) {
            using (operation) { while (!operation.Advance(WorkBudget.Until(1))) { } }
        }
        static void Same<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right) where T : unmanaged =>
            Assert.True(MemoryMarshal.AsBytes(left).SequenceEqual(MemoryMarshal.AsBytes(right)));
    }
}
