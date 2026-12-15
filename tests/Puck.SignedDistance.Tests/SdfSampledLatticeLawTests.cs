using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// Laws over <see cref="SdfSampledLattice"/>'s refinement: a disc thinner than a lattice cell, which the lattice's own
/// samples miss in places, refines and contours as one closed two-manifold, with no crack where the contour's resolution
/// changes, and its mesh lies within half a lattice cell of the field.
/// </summary>
public sealed class SdfSampledLatticeLawTests {
    private const float Cell = 0.015f;
    private const int Factor = 3;
    private const int Samples = 33;

    private static readonly Vector3 Origin = new(value: -0.24f);
    private static readonly Vector3 Normal = Vector3.Normalize(value: new Vector3(x: 0.3f, y: 1f, z: 0.2f));

    // A tilted disc 6 mm thick and 18 cm across: thinner than the 15 mm lattice cell, so its inside samples are sparse.
    private static float Field(Vector3 point) {
        var slab = (MathF.Abs(x: Vector3.Dot(vector1: point, vector2: Normal)) - 0.003f);
        var sphere = (point.Length() - 0.18f);

        return MathF.Max(x: slab, y: sphere);
    }
    // A box 10 cm a side whose faces lie off the lattice's planes, turned about y by `turn` radians.
    private static float Box(Vector3 point, float turn) {
        var turned = Vector3.Transform(value: point, rotation: Quaternion.CreateFromAxisAngle(angle: turn, axis: Vector3.UnitY));
        var q = (Vector3.Abs(value: (turned - new Vector3(x: 0.004f, y: 0.007f, z: -0.003f))) - new Vector3(value: 0.05f));

        return (Vector3.Max(value1: q, value2: Vector3.Zero).Length() + MathF.Min(x: MathF.Max(x: q.X, y: MathF.Max(x: q.Y, y: q.Z)), y: 0f));
    }
    // The turned box with a sphere carved from one corner: concave creases where the carve meets the faces.
    private static float Carved(Vector3 point) => MathF.Max(x: Box(point: point, turn: 0.3f), y: -(Vector3.Distance(value1: point, value2: new Vector3(value: 0.03f)) - 0.05f));
    // A round of the lattice's points as positions, copied out before the lattice's next round rewrites its block.
    private static Vector3[] Xyz(ReadOnlyMemory<Vector4> points) => [.. points.ToArray().Select(selector: static point => new Vector3(x: point.X, y: point.Y, z: point.Z))];
    private static Vector3 Position(SdfContour contour, int vertex) =>
        new(x: contour.Positions.Span[(3 * vertex)], y: contour.Positions.Span[((3 * vertex) + 1)], z: contour.Positions.Span[((3 * vertex) + 2)]);
    // The bake kernel's gradient (sdf-mesh-bake.comp.hlsl): four tetrahedral taps a sixty-fourth of a cell out, summed
    // into the field's derivative.
    private static Vector3 Gradient(Func<Vector3, float> field, Vector3 point, float cell = Cell) {
        var spacing = (cell / 64f);
        ReadOnlySpan<Vector3> taps = [new(x: 1f, y: -1f, z: -1f), new(x: -1f, y: -1f, z: 1f), new(x: -1f, y: 1f, z: -1f), new(x: 1f, y: 1f, z: 1f)];
        var gradient = Vector3.Zero;

        foreach (var tap in taps) {
            gradient += (tap * field(arg: (point + (tap * spacing))));
        }

        return (gradient * (0.25f / spacing));
    }
    // Answers the lattice's surface rows as the bake's gradient kernel does, each probe's value and tetrahedral gradient
    // searched by the one rule (SdfEdgeRoot.Search); returns the probes the searched rows took and the rounds of probes
    // the slowest row took.
    private static (long Probes, int Rounds) AnswerSurface(SdfSampledLattice lattice, Func<Vector3, float> field, float cell = Cell) {
        var (rows, edges) = lattice.SurfaceRows();
        var values = new float[rows.Length];
        var answers = new float[(rows.Length * (int)SdfEdgeRoot.AnswerWords)];
        var rounds = 0;
        var probes = SdfEdgeRoot.Search(answers: answers, edges: edges.Span, points: rows.Span, values: values, probe: (points, probed, gradients, tapped) => {
            rounds++;
            for (var index = 0; (index < points.Length); index++) {
                probed[index] = field(arg: points[index]);
                gradients[index] = Gradient(cell: cell, field: field, point: points[index]);
            }
        });
        var plain = 0;

        foreach (var edge in edges.Span) { plain += ((edge == Vector4.Zero) ? 1 : 0); }
        lattice.AnswerSurface(answers: answers, first: 0, values: values);

        return ((probes - plain), rounds);
    }
    private static SdfContour Bake(bool refine) => Bake(field: Field, refine: refine);
    private static SdfContour Bake(Func<Vector3, float> field, bool refine) => Bake(field: field, material: null, refine: refine, regions: []);
    // The lattice's samples of `field` and, when given, `material`; refined `Factor` to a cell when asked.
    private static SdfContour Bake(Func<Vector3, float> field, Func<Vector3, int>? material, bool refine, SdfLatticeRegion[] regions) {
        var count = ((Samples * Samples) * Samples);
        var values = new float[count];
        var materials = new int[count];

        for (var index = 0; (index < count); index++) {
            var at = new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples)));

            values[index] = field(arg: (Origin + (at * Cell)));
            materials[index] = (material?.Invoke(arg: (Origin + (at * Cell))) ?? 0);
        }

        var lattice = new SdfSampledLattice(cell: new Vector3(value: Cell), materials: materials, origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values);

        if (refine) {
            var fine = Xyz(points: lattice.Refine(factor: Factor, regions: regions));

            Assert.NotEmpty(collection: fine);
            // Every round is answered: a cell a region alone refines at an even split names a second (RefineNear).
            for (; (fine.Length > 0); fine = Xyz(points: lattice.RefineNear())) {
                lattice.AnswerRefinement(first: 0, materials: [.. fine.Select(selector: point => (material?.Invoke(arg: point) ?? 0))], values: [.. fine.Select(selector: field)]);
            }
        }

        _ = AnswerSurface(field: field, lattice: lattice);

        return lattice.Contour();
    }
    private static List<(int A, int B, int C)> Triangles(SdfContour contour) {
        var triangles = new List<(int A, int B, int C)>();

        for (var quad = 0; (quad < contour.QuadCount); quad++) {
            var (a, b, c, d) = (contour.Quads.Span[(4 * quad)], contour.Quads.Span[((4 * quad) + 1)], contour.Quads.Span[((4 * quad) + 2)], contour.Quads.Span[((4 * quad) + 3)]);

            triangles.Add(item: (a, b, c));
            if (c != d) {
                triangles.Add(item: (a, c, d));
            }
        }

        return triangles;
    }

    // The thin disc's lattice refined and every round of its fine samples answered, its surface rows not yet listed.
    private static SdfSampledLattice Refined() {
        var count = ((Samples * Samples) * Samples);
        var values = new float[count];

        for (var index = 0; (index < count); index++) {
            values[index] = Field(point: (Origin + (new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples))) * Cell)));
        }

        var lattice = new SdfSampledLattice(cell: new Vector3(value: Cell), materials: new int[count], origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values);

        for (var fine = Xyz(points: lattice.Refine(factor: Factor)); (fine.Length > 0); fine = Xyz(points: lattice.RefineNear())) {
            lattice.AnswerRefinement(first: 0, materials: new int[fine.Length], values: [.. fine.Select(selector: Field)]);
        }

        return lattice;
    }

    [Fact]
    public void SurfaceRowsListedAcrossResumePointsAreTheOneShotListing() {
        // The listing a bake stage runs across its units (BeginSurfaceRows) stops at every resume point under a budget
        // spent from its start, and still lists the rows the one-shot call does, bit for bit, in their order.
        var (expectedRows, expectedEdges) = Refined().SurfaceRows();
        var stepped = Refined();
        var steps = 1;

        using (var listing = stepped.BeginSurfaceRows()) {
            while (!listing.Advance(budget: Puck.Abstractions.Jobs.WorkBudget.Until(deadline: 1L))) { steps++; }
        }

        var (rows, edges) = stepped.ListedSurfaceRows;

        Assert.True(condition: (steps > 10), userMessage: $"the listing took {steps} steps");
        Assert.True(condition: (expectedRows.Length > 100), userMessage: $"only {expectedRows.Length} rows were listed");
        Assert.Equal(expected: expectedRows.ToArray(), actual: rows.ToArray());
        Assert.Equal(expected: expectedEdges.ToArray(), actual: edges.ToArray());
    }
    [Fact]
    public void ThinDiscRefinesIntoAClosedTwoManifold() => AssertClosed(Bake(refine: true));

    [Fact]
    public void AGradedMergeKeepsTheTwoSheetsOnEitherSideOfASaddleSeparate() {
        // The ripples make two neighbouring patches meet the same pair of prospective
        // coarse vertices. Merging both would leave four triangles on one edge.
        static float Ripple(Vector3 p) => p.Length() - 0.107f
            + 0.015f * MathF.Sin((p.X + 0.0031f) * 308f)
                * MathF.Sin((p.Y + 0.0039f) * 308f) * MathF.Sin((p.Z + 0.0081f) * 308f);

        AssertClosed(Bake(field: Ripple, material: null, refine: true,
            regions: [new SdfLatticeRegion(Origin, new(0f, 0.24f, 0.24f), Factor)]));
    }

    private static void AssertClosed(SdfContour contour) {
        var uses = new Dictionary<(int, int), int>();

        foreach (var (a, b, c) in Triangles(contour: contour)) {
            foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) }) {
                var key = ((from < to) ? (from, to) : (to, from));

                uses[key] = (uses.GetValueOrDefault(key: key) + 1);
            }
        }

        Assert.NotEmpty(collection: uses);
        Assert.All(collection: uses, action: static use => Assert.Equal(expected: 2, actual: use.Value));
    }
    [Fact]
    public void RefinedMeshLiesWithinHalfALatticeCellOfTheField() {
        var contour = Bake(refine: true);

        for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
            var point = new Vector3(x: contour.Positions.Span[(3 * vertex)], y: contour.Positions.Span[((3 * vertex) + 1)], z: contour.Positions.Span[((3 * vertex) + 2)]);

            Assert.True(condition: (MathF.Abs(x: Field(point: point)) <= (0.5f * Cell)), userMessage: $"vertex {vertex} at {point} lies {Field(point: point)} from the field");
        }
    }
    // A box with its edges along the lattice's axes and one turned off them: every vertex lies on the box, its edges
    // included. A turned box's corners are left out: a corner cell's planes come from crossings whose gradients the
    // corner's radial field tilts.
    [InlineData(0f)]
    [InlineData(0.3f)]
    [Theory]
    public void BoxEdgesStaySharp(float turn) {
        var contour = Bake(field: point => Box(point: point, turn: turn), refine: false);
        var worst = 0f;

        for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
            var point = Position(contour: contour, vertex: vertex);
            var local = Vector3.Abs(value: (Vector3.Transform(value: point, rotation: Quaternion.CreateFromAxisAngle(angle: turn, axis: Vector3.UnitY)) - new Vector3(x: 0.004f, y: 0.007f, z: -0.003f)));
            var corner = ((turn != 0f) && (MathF.Min(x: local.X, y: MathF.Min(x: local.Y, y: local.Z)) > (0.05f - Cell)));

            worst = (corner ? worst : MathF.Max(x: worst, y: MathF.Abs(x: Box(point: point, turn: turn))));
        }

        Assert.True(condition: (worst <= (0.05f * Cell)), userMessage: $"a vertex lies {worst} from the box, {(worst / Cell)} cells");
    }
    [Fact]
    public void CarvedBoxFacesOut() {
        var contour = Bake(field: Carved, refine: false);
        var inward = 0;
        var detail = "";

        for (var quad = 0; (quad < contour.QuadCount); quad++) {
            var outward = Vector3.Zero;

            for (var corner = 0; (corner < 4); corner++) {
                var vertex = contour.Quads.Span[((4 * quad) + corner)];

                outward += new Vector3(x: contour.Normals.Span[(3 * vertex)], y: contour.Normals.Span[((3 * vertex) + 1)], z: contour.Normals.Span[((3 * vertex) + 2)]);
            }

            var (ia, ib, ic, id) = (contour.Quads.Span[(4 * quad)], contour.Quads.Span[((4 * quad) + 1)], contour.Quads.Span[((4 * quad) + 2)], contour.Quads.Span[((4 * quad) + 3)]);
            var (a, b, c, d) = (Position(contour: contour, vertex: ia), Position(contour: contour, vertex: ib), Position(contour: contour, vertex: ic), Position(contour: contour, vertex: id));
            var d1 = Vector3.Dot(vector1: Vector3.Cross(vector1: (b - a), vector2: (c - a)), vector2: outward);
            var d2 = Vector3.Dot(vector1: Vector3.Cross(vector1: (c - a), vector2: (d - a)), vector2: outward);

            if ((d1 < 0f) || (d2 < 0f)) {
                detail += $"quad {quad} axis={contour.QuadAxes.Span[quad]} d1={d1} d2={d2} outward={outward} a={a}(f={contour.Features.Span[ia]},b={contour.Beside.Span[ia]},n={NormalOf(contour: contour, vertex: ia)}) b={b}(f={contour.Features.Span[ib]},b={contour.Beside.Span[ib]},n={NormalOf(contour: contour, vertex: ib)}) c={c}(f={contour.Features.Span[ic]},b={contour.Beside.Span[ic]},n={NormalOf(contour: contour, vertex: ic)}) d={d}(f={contour.Features.Span[id]},b={contour.Beside.Span[id]},n={NormalOf(contour: contour, vertex: id)}); ";
            }
            inward += ((d1 < 0f) ? 1 : 0);
            inward += ((d2 < 0f) ? 1 : 0);
        }

        Assert.True(condition: (inward == 0), userMessage: $"inward={inward}: {detail}");
    }
    [Fact]
    public void CurvedUnionCreaseKeepsItsVerticesOnIt() {
        static float Superellipsoid(Vector3 point, Vector3 center, float degrees, Vector3 scale, float exponent) {
            var local = Vector3.Transform(value: (point - center), rotation: Quaternion.CreateFromAxisAngle(angle: (-degrees * (MathF.PI / 180f)), axis: Vector3.UnitZ));
            var q = (Vector3.Abs(value: local) / scale);
            var r = MathF.Pow(x: ((MathF.Pow(x: q.X, y: exponent) + MathF.Pow(x: q.Y, y: exponent)) + MathF.Pow(x: q.Z, y: exponent)), y: (1f / exponent));

            if (r <= 1e-6f) { return -MathF.Min(x: scale.X, y: MathF.Min(x: scale.Y, y: scale.Z)); }

            var gx = (MathF.Pow(x: q.X, y: (exponent - 1f)) / scale.X);
            var gy = (MathF.Pow(x: q.Y, y: (exponent - 1f)) / scale.Y);
            var gz = (MathF.Pow(x: q.Z, y: (exponent - 1f)) / scale.Z);
            var grad = MathF.Sqrt(x: (((gx * gx) + (gy * gy)) + (gz * gz)));

            return (((r - 1f) * MathF.Pow(x: r, y: (exponent - 1f))) / grad);
        }
        var shift = new Vector3(x: 0.248f, y: 1.48f, z: 0f);

        float Cap(Vector3 point) => Superellipsoid(center: (new Vector3(x: 0.238f, y: 1.505f, z: 0f) - shift), degrees: 12f, exponent: 2.05f, point: point, scale: new Vector3(x: 0.104f, y: 0.064f, z: 0.108f));
        float Mid(Vector3 point) => Superellipsoid(center: (new Vector3(x: 0.258f, y: 1.452f, z: 0f) - shift), degrees: 18f, exponent: 2.15f, point: point, scale: new Vector3(x: 0.108f, y: 0.054f, z: 0.112f));
        float Union(Vector3 point) => MathF.Min(x: Cap(point: point), y: Mid(point: point));

        const float FineCell = 0.004f;
        const int FineSamples = 70;
        var fineOrigin = new Vector3(value: -0.14f);
        var count = ((FineSamples * FineSamples) * FineSamples);
        var values = new float[count];

        for (var index = 0; (index < count); index++) {
            var at = new Vector3(x: (index % FineSamples), y: ((index / FineSamples) % FineSamples), z: (index / (FineSamples * FineSamples)));

            values[index] = Union(point: (fineOrigin + (at * FineCell)));
        }

        var lattice = new SdfSampledLattice(cell: new Vector3(value: FineCell), materials: new int[count], origin: fineOrigin, samplesX: FineSamples, samplesY: FineSamples, samplesZ: FineSamples, values: values);

        _ = AnswerSurface(cell: FineCell, field: Union, lattice: lattice);

        var contour = lattice.Contour();
        var offCrease = 0;
        var spanning = 0;
        var sampleInfo = "";

        for (var quad = 0; (quad < contour.QuadCount); quad++) {
            var (ia, ib, ic, id) = (contour.Quads.Span[(4 * quad)], contour.Quads.Span[((4 * quad) + 1)], contour.Quads.Span[((4 * quad) + 2)], contour.Quads.Span[((4 * quad) + 3)]);

            foreach (var (u, v, w) in new[] { (ia, ib, ic), (ia, ic, id) }) {
                if ((u == v) || (v == w) || (u == w)) { continue; }
                var (pu, pv, pw) = (Position(contour: contour, vertex: u), Position(contour: contour, vertex: v), Position(contour: contour, vertex: w));
                var triCenter = (((pu + pv) + pw) / 3f);
                var dc = Cap(point: triCenter);
                var dm = Mid(point: triCenter);

                if ((dc > (0.15f * FineCell)) && (dm > (0.15f * FineCell))) {
                    spanning++;
                    if (spanning <= 5) {
                        sampleInfo += $"span tri ({(pu + shift)}, {(pv + shift)}, {(pw + shift)}) dc={dc} dm={dm} f=({contour.Features.Span[u]},{contour.Features.Span[v]},{contour.Features.Span[w]}) b=({contour.Beside.Span[u]},{contour.Beside.Span[v]},{contour.Beside.Span[w]}); ";
                    }
                }
            }
        }
        for (var v = 0; (v < contour.VertexCount); v++) {
            var p = Position(contour: contour, vertex: v);

            if (contour.Features.Span[v] && (contour.Beside.Span[v] == 0) && ((MathF.Abs(x: Cap(point: p)) > (0.02f * FineCell)) || (MathF.Abs(x: Mid(point: p)) > (0.02f * FineCell)))) {
                offCrease++;
                if (offCrease <= 8) {
                    sampleInfo += $"off v={v} at={(p + shift)} cap={(Cap(point: p) / FineCell):F3}c mid={(Mid(point: p) / FineCell):F3}c solved={contour.Solved.Span[v]}; ";
                }
            }
        }

        Assert.True(condition: ((spanning == 0) && (offCrease == 0)), userMessage: $"spanning={spanning} offCrease={offCrease}: {sampleInfo}");
    }
    [Fact]
    public void RefinementKeepsTheDiscWholeWhereTheLatticeAloneBreaksIt() {
        Assert.True(condition: (Pieces(contour: Bake(refine: false)) > 1));
        Assert.Equal(expected: 1, actual: Pieces(contour: Bake(refine: true)));
    }
    // A turned slab with a block standing on it: a concave crease where the block meets the slab's top, running across
    // the lattice's cells. Every vertex within a cell of the crease lies on it, where the mean-point bias once drew it
    // off by a tenth of a cell from cell to cell, a sawtooth along the crease.
    [Fact]
    public void AConcaveCreaseKeepsItsVerticesOnIt() {
        static float Slab(Vector3 point) => (MathF.Abs(x: (point.Y + 0.1f)) - 0.03f);
        static float Block(Vector3 point) => Box(point: (point + new Vector3(x: 0f, y: 0.0f, z: 0f)), turn: 0.3f);
        static float Field(Vector3 point) => MathF.Max(x: MathF.Min(x: Slab(point: point), y: Block(point: point)), y: (point.Length() - 0.2f));

        var contour = Bake(field: Field, refine: false);
        var worst = 0f;

        for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
            var point = Position(contour: contour, vertex: vertex);

            // The crease: on the slab's top face (y = -0.07) and the block's side, away from the block's corners.
            if ((MathF.Abs(x: (point.Y + 0.07f)) > Cell) || (MathF.Abs(x: Block(point: new Vector3(x: point.X, y: 0f, z: point.Z))) > Cell) || (point.Length() > 0.15f)) {
                continue;
            }

            var local = Vector3.Abs(value: (Vector3.Transform(value: point, rotation: Quaternion.CreateFromAxisAngle(angle: 0.3f, axis: Vector3.UnitY)) - new Vector3(x: 0.004f, y: 0.007f, z: -0.003f)));

            if ((local.X > (0.05f - Cell)) && (local.Z > (0.05f - Cell))) {
                continue;
            }
            worst = MathF.Max(x: worst, y: MathF.Abs(x: Field(point: point)));
        }

        Assert.True(condition: (worst <= (0.02f * Cell)), userMessage: $"a crease vertex lies {worst} from the field, {(worst / Cell)} cells");
    }
    // Both openings fall between the ordinary rows. The smaller one also falls between the fine
    // rows, so its two faces require an actual air witness. A touching pair must stay solid.
    [Theory]
    [InlineData(0.21f, false, true)]
    [InlineData(0.03f, true, true)]
    [InlineData(0.03f, false, false)]
    [InlineData(0f, true, false)]
    public void HiddenAirBetweenASheetAndASolidRequiresARealSample(float gap, bool project, bool open) {
        const int Width = 5, Height = 4, Depth = 5;
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        _ = builder.Translate(new(0, 0.89f, 0)).Box(new(10, 0.17f, 10), 0, material)
            .ResetPoint().Translate(new(0, 4.06f + gap, 0)).Box(new(10, 3, 10), 0, material);
        using var field = new SdfFieldEvaluator(builder.Build(), SdfFieldReading.Render);
        float Field(float y) => MathF.Min(MathF.Abs(y - 0.89f) - 0.17f, 1.06f + gap - y);
        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) { values[i] = Field(i / Width % Height); }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Depth, values, new int[values.Length]) {
            ContactField = project ? field : null,
        };
        var region = new SdfLatticeRegion(Vector3.Zero, new Vector3(Width, Height, Depth), Factor: 3, Bound: true);
        var samples = grid.Refine(3, [region], thinFactor: 6);
        var positive = false;
        while (!samples.IsEmpty) {
            var answers = new float[samples.Length];
            for (var i = 0; i < samples.Length; i++) {
                var y = samples.Span[i].Y;
                answers[i] = Field(y);
                if (y > 1f && y < 2f && answers[i] > 0f) { positive = true; }
            }
            grid.AnswerRefinement(0, answers, new int[answers.Length]);
            samples = grid.RefineNear();
        }
        Assert.Equal(gap > 0.2f, positive);
        var (points, edges) = grid.SurfaceRows();
        var roots = new float[points.Length];
        var answersAtRoots = new float[points.Length * (int)SdfEdgeRoot.AnswerWords];
        _ = SdfEdgeRoot.Search(answers: answersAtRoots, edges: edges.Span, points: points.Span, values: roots,
            probe: (probes, distances, gradients, _) => {
                for (var i = 0; i < probes.Length; i++) {
                    var y = probes[i].Y;
                    distances[i] = Field(y);
                    gradients[i] = y > 0.89f && y < 1.06f + 0.5f * gap ? Vector3.UnitY : -Vector3.UnitY;
                }
            });
        grid.AnswerSurface(0, roots, answersAtRoots);
        var mesh = grid.Contour();
        var upper = false;
        var lower = false;
        for (var i = 0; i < mesh.VertexCount; i++) {
            var point = mesh.PositionOf(i);
            if (point.Y < 1f || point.Y > 1.35f || point.X < 1f || point.X > 3f || point.Z < 1f || point.Z > 3f) { continue; }
            upper |= mesh.NormalOf(i).Y > 0.5f;
            lower |= mesh.NormalOf(i).Y < -0.5f;
        }
        Assert.Equal(open, upper);
        Assert.Equal(open, lower);
    }

    // Two blocks meet near a hidden seam. Their coarse endpoints are both inside, but a
    // neighbouring line crosses the end of just one block. Measure a real opening, leave
    // solid contact on the ordinary grid.
    [Theory]
    [InlineData(0.02f, true)]
    [InlineData(0f, false)]
    public void ACornerBehindASlabChecksAnExposedMidpoint(float gap, bool open) {
        const int Width = 5, Height = 4, Depth = 5;
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        _ = builder.Translate(new(1, -0.5f - gap / 2, 0)).Box(new(1.5f, 2, 10), 0, material)
            .ResetPoint().Translate(new(0, 3.5f + gap / 2, 0)).Box(new(10, 2, 10), 0, material);
        using var field = new SdfFieldEvaluator(builder.Build(), SdfFieldReading.Render);
        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) {
            var x = i % Width;
            var y = i / Width % Height;
            values[i] = MathF.Min(MathF.Max(x - 2.5f, y - 1.5f + gap / 2), 1.5f + gap / 2 - y);
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Depth, values, new int[values.Length]) {
            ContactField = field,
        };
        var points = grid.Refine(3, thinFactor: 6);
        Assert.Equal(open, grid.RefinementMap().IsThin(new Vector3(1.5f, 1.5f, 1.5f)));
        Assert.Equal(open, points.Span.Contains(new Vector4(2f, 1.5f, 2f, 1f)));
    }

    // A turned box splits at its edges: each face's quads shade with the face's own normal up to the edge, where its
    // vertex normals had blended the two faces across a band a cell wide. A sphere, which has no crease, keeps every vertex.
    [Fact]
    public void SplittingAtCreasesShadesEachFaceOfABoxAsItselfAndLeavesASphereWhole() {
        var contour = Bake(field: point => Box(point: point, turn: 0.3f), refine: false);
        var split = contour.SplitAtCreases();

        var (blended, area) = Bent(contour: contour);
        var (bent, _) = Bent(contour: split);

        Assert.True(condition: (split.VertexCount > contour.VertexCount));
        Assert.True(condition: ((bent < (0.03f * area)) && (bent < (0.5f * blended))), userMessage: $"{(bent / area):P2} of the box shades more than 10 degrees off its faces, {(blended / area):P2} before the split");

        var sphere = Bake(field: static point => (point.Length() - 0.15f), refine: false);

        Assert.Equal(expected: sphere.VertexCount, actual: sphere.SplitAtCreases().VertexCount);
    }

    // The two faces' average agrees with each side within 25 degrees. Only comparing the incident faces
    // with one another finds this crease, whether the entire fan fits in local scratch or needs to resume.
    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(128)]
    public void ACreaseNearTheEndOfAFanKeepsBothOfItsNormalsAcrossResumes(int faces) {
        var count = 1 + 2 * faces;
        var points = new float[3 * count];
        var normals = new float[3 * count];
        var quads = new int[4 * faces];
        var plain = Vector3.UnitZ;
        var tilted = new Vector3(0, 0.6f, 0.8f);
        Vector3.Normalize(plain + tilted).CopyTo(normals, 0);
        for (var index = 0; index < faces; index++) {
            var b = 1 + 2 * index;
            var normal = index == faces - 1 ? tilted : plain;
            Vector3.UnitX.CopyTo(points, 3 * b);
            Vector3.Cross(normal, Vector3.UnitX).CopyTo(points, 3 * (b + 1));
            normal.CopyTo(normals, 3 * b);
            normal.CopyTo(normals, 3 * (b + 1));
            quads[4 * index + 1] = b;
            quads[4 * index + 2] = quads[4 * index + 3] = b + 1;
        }
        var contour = new SdfContour(points, normals, quads, new int[faces]) { Features = new[] { true } };
        using var pass = contour.BeginFinish(Vector3.One);
        while (!pass.Advance(WorkBudget.Until(1))) { }
        var split = pass.Take();
        Assert.Equal(count + 2, split.VertexCount);
        Assert.Equal(plain, split.NormalOf(count));
        Assert.Equal(tilted, split.NormalOf(count + 1));
        for (var i = 0; i < faces; i++) {
            Assert.Equal(0, contour.Quads.Span[4 * i]);
            Assert.Equal(i == faces - 1 ? count + 1 : count, split.Quads.Span[4 * i]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUncreasedFanStillSplitsWhereTheFieldRoundsOnlyItsCorner(bool feature) {
        var contour = new SdfContour(
            new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
            new float[] { 0, 0.6f, 0.8f, 0, 0, 1, 0, 0, 1 },
            new int[] { 0, 1, 2, 2 }, new int[] { 0 }) { Features = new[] { feature } };
        var split = contour.SplitAtCreases();
        if (feature) { Assert.Same(contour, split); }
        else {
            Assert.Equal(3, split.Quads.Span[0]);
            Assert.Equal(Vector3.UnitZ, split.NormalOf(3));
        }
        Assert.Equal(0, contour.Quads.Span[0]);
    }

    // The area of the turned box's triangles, two cells or more from its corners, whose vertices' normals shade more than
    // ten degrees off the face they lie on, and the area of them all.
    private static (float Bent, float Area) Bent(SdfContour contour) {
        var rotation = Quaternion.CreateFromAxisAngle(angle: 0.3f, axis: Vector3.UnitY);
        var area = 0f;
        var bent = 0f;

        foreach (var (a, b, c) in Triangles(contour: contour)) {
            var centre = (((Position(contour: contour, vertex: a) + Position(contour: contour, vertex: b)) + Position(contour: contour, vertex: c)) / 3f);
            var local = (Vector3.Transform(rotation: rotation, value: centre) - new Vector3(x: 0.004f, y: 0.007f, z: -0.003f));
            var face = Vector3.Abs(value: local);

            if ((face.X > (0.05f - (2f * Cell))) && (face.Y > (0.05f - (2f * Cell))) && (face.Z > (0.05f - (2f * Cell)))) {
                continue;
            }

            var truth = ((face.X >= MathF.Max(x: face.Y, y: face.Z))
                ? new Vector3(x: MathF.Sign(x: local.X), y: 0f, z: 0f)
                : ((face.Y >= face.Z) ? new Vector3(x: 0f, y: MathF.Sign(x: local.Y), z: 0f) : new Vector3(x: 0f, y: 0f, z: MathF.Sign(x: local.Z))));
            var normal = Vector3.Transform(value: Vector3.Normalize(value: ((NormalOf(contour: contour, vertex: a) + NormalOf(contour: contour, vertex: b)) + NormalOf(contour: contour, vertex: c))), rotation: rotation);
            var size = (0.5f * Vector3.Cross(vector1: (Position(contour: contour, vertex: b) - Position(contour: contour, vertex: a)), vector2: (Position(contour: contour, vertex: c) - Position(contour: contour, vertex: a))).Length());

            area += size;
            bent += ((Vector3.Dot(vector1: normal, vector2: truth) < MathF.Cos(x: (10f * (MathF.PI / 180f)))) ? size : 0f);
        }

        return (bent, area);
    }

    // A turned box of two materials, split across the middle: the cells the seam crosses refine and the cells around them
    // merge their fine vertices, and the box's edges stay sharp through both, where a merged vertex at its fine vertices'
    // mean once cut a notch into every edge it crossed.
    // A seam between two materials refines no cell by itself: the material cut places the boundary on the mesh's own
    // edges, and refining the seam's cells merged them into collinear vertices whose quads folded.
    [Fact]
    public void ASeamBetweenTwoMaterialsRefinesNoCell() {
        var count = ((Samples * Samples) * Samples);
        var values = new float[count];
        var materials = new int[count];

        for (var index = 0; (index < count); index++) {
            var point = (Origin + (new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples))) * Cell));

            values[index] = Box(point: point, turn: 0f);
            materials[index] = ((point.X < 0f) ? 1 : 2);
        }

        var lattice = new SdfSampledLattice(cell: new Vector3(value: Cell), materials: materials, origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values);

        Assert.Empty(collection: Xyz(points: lattice.Refine(factor: Factor)));
    }
    // Two boxes whose faces touch (a stair's treads, a board on its table) are one solid: the union's field falls to the
    // surface at the seam between them and rises no further, so no cell refines there. Pulled two fine cells apart, the
    // gap between them is one the fine lattice draws, and its cells refine.
    [InlineData(0f, false)]
    [InlineData(((2f * Cell) / Factor), true)]
    [Theory]
    public void TouchingSolidsRefineNoCellWhereAGapTheFineCellsDrawDoes(float gap, bool refines) {
        static float Slab(Vector3 point, float low, float high) {
            var q = (Vector3.Abs(value: (point - new Vector3(x: (0.5f * (low + high)), y: 0.007f, z: -0.003f))) - new Vector3(x: (0.5f * (high - low)), y: 0.05f, z: 0.05f));

            return (Vector3.Max(value1: q, value2: Vector3.Zero).Length() + MathF.Min(x: MathF.Max(x: q.X, y: MathF.Max(x: q.Y, y: q.Z)), y: 0f));
        }
        var count = ((Samples * Samples) * Samples);
        var values = new float[count];

        for (var index = 0; (index < count); index++) {
            var point = (Origin + (new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples))) * Cell));

            values[index] = MathF.Min(x: Slab(high: 0.0071f, low: -0.0929f, point: point), y: Slab(high: (0.1071f + gap), low: (0.0071f + gap), point: point));
        }

        var lattice = new SdfSampledLattice(cell: new Vector3(value: Cell), materials: new int[count], origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values);

        Assert.Equal(expected: refines, actual: (Xyz(points: lattice.Refine(factor: Factor)).Length > 0));
    }
    // A tilted disc thinner than the fine cell, which the fine samples alone catch in places and step over in others,
    // contours as one closed two-manifold, and no vertex strays from the disc by more than a fine cell. A field that
    // reads at a fifth of the distance (a scoped or flared shape's bound) contours the same, since the lattice measures
    // a step's change against the field's own slope.
    [InlineData(1f)]
    [InlineData(0.2f)]
    [Theory]
    public void ASheetThinnerThanTheFineCellContoursWhole(float scale) {
        static float Sheet(Vector3 point) => MathF.Max(x: (MathF.Abs(x: Vector3.Dot(vector1: point, vector2: Normal)) - 0.0008f), y: (point.Length() - 0.18f));

        var contour = Bake(field: point => (scale * Sheet(point: point)), material: null, refine: true, regions: []);
        var uses = new Dictionary<(int, int), int>();

        foreach (var (a, b, c) in Triangles(contour: contour)) {
            foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) }) {
                var key = ((from < to) ? (from, to) : (to, from));

                uses[key] = (uses.GetValueOrDefault(key: key) + 1);
            }
        }

        Assert.Equal(expected: 1, actual: Pieces(contour: contour));
        Assert.All(collection: uses, action: static use => Assert.Equal(expected: 2, actual: use.Value));
        for (var vertex = 0; (vertex < contour.VertexCount); vertex++) {
            Assert.True(condition: (MathF.Abs(x: Sheet(point: Position(contour: contour, vertex: vertex))) <= (Cell / Factor)), userMessage: $"vertex {vertex} lies {Sheet(point: Position(contour: contour, vertex: vertex))} from the sheet");
        }
    }
    // A plate thinner than the spacing lying between two sample rows changes no edge's sign, and SheetsBetween names both
    // rows' samples over the plate along the axis across it alone: the lines along the plate hold a constant field, a
    // field that reads at a fifth of the distance names the same samples, and the lines a cell beyond the plate's rim,
    // which graze its edge and fall toward its rows from both sides, name none, since their falls meet above the surface.
    [InlineData(1f)]
    [InlineData(0.2f)]
    [Theory]
    public void APlateBetweenTwoSampleRowsIsNamedOnBothRows(float scale) {
        const int Side = 8;
        var dims = (X: Side, Y: Side, Z: Side);
        var cell = new Vector3(value: Cell);
        var plate = new float[((Side * Side) * Side)];

        for (var index = 0; (index < plate.Length); index++) {
            var at = (new Vector3(x: (index % Side), y: ((index / Side) % Side), z: (index / (Side * Side))) * Cell);

            // The plate is 2 mm thick between rows 3 and 4 along y, and reaches six tenths of a cell short of rows 1 and
            // 6 in x and z.
            plate[index] = (scale * MathF.Max(x: (MathF.Abs(x: (at.Y - (3.5f * Cell))) - 0.001f), y: MathF.Max(x: (MathF.Abs(x: (at.X - (3.5f * Cell))) - (1.9f * Cell)), y: (MathF.Abs(x: (at.Z - (3.5f * Cell))) - (1.9f * Cell)))));
        }

        Assert.All(collection: plate, action: static value => Assert.True(condition: (value > 0f)));

        var between = SdfSampledLattice.SheetsBetween(cell: cell, dims: dims, values: plate);

        for (var index = 0; (index < between.Length); index++) {
            var (x, y, z) = ((index % Side), ((index / Side) % Side), (index / (Side * Side)));
            var over = ((x is >= 2 and <= 5) && (z is >= 2 and <= 5) && (y is 3 or 4));

            Assert.True(condition: (between[index] == (over ? 2 : 0)), userMessage: $"sample ({x}, {y}, {z}) named along axes {between[index]}");
        }

        Assert.Throws<ArgumentException>(testCode: () => SdfSampledLattice.SheetsBetween(cell: cell, dims: dims, values: plate.AsSpan(start: 1)));
    }
    // A region refines the surface it holds though no sample asks it to: a sphere refines where a region names it. Its
    // radius turns faster than the lattice's cell contours smooth (RoundCell under Cell), since a region refines a cell no
    // finer than its turn needs.
    [Fact]
    public void ARegionRefinesTheSurfaceItHolds() {
        const float Radius = 0.1f;
        var values = new float[((Samples * Samples) * Samples)];

        Assert.True(condition: (SdfSampledLattice.RoundCell(radius: Radius) < Cell));
        for (var index = 0; (index < values.Length); index++) {
            values[index] = ((Origin + (new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples))) * Cell)).Length() - Radius);
        }

        SdfSampledLattice Lattice() => new(cell: new Vector3(value: Cell), materials: new int[values.Length], origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values.ToArray());

        var plain = Lattice();
        var refined = Lattice();

        _ = plain.Refine(factor: Factor);
        Assert.NotEmpty(collection: Xyz(points: refined.Refine(factor: Factor, regions: [new SdfLatticeRegion(High: new Vector3(value: 0.2f), Low: new Vector3(x: 0.05f, y: -0.2f, z: -0.2f))])));
        Assert.True(condition: (refined.MeasuredCells > (plain.MeasuredCells + 50)), userMessage: $"{refined.MeasuredCells} cells measured with the region, {plain.MeasuredCells} without");
    }
    // A refinement over the fine-sample budget splits each cell into fewer fine cells rather than none, and refuses only
    // when even two a side are over it. Every cell of a lattice whose samples alternate sign half a cell from the surface
    // is measured: at 32 cells a side, eight a cell would measure 257³ samples, past the budget, and four 129³, within it.
    [Fact]
    public void ARefinementOverItsBudgetSplitsCoarserOrRefuses() {
        static SdfSampledLattice OnTheSurface(int samples) {
            var count = ((samples * samples) * samples);
            var values = new float[count];

            for (var index = 0; (index < count); index++) {
                var parity = (((index % samples) + ((index / samples) % samples)) + (index / (samples * samples))) & 1;

                values[index] = ((parity == 0) ? (0.5f * Cell) : (-0.5f * Cell));
            }

            return new(cell: new Vector3(value: Cell), materials: new int[count], origin: Origin, samplesX: samples, samplesY: samples, samplesZ: samples, values: values);
        }
        static SdfLatticeRegion[] Whole(int samples) => [new SdfLatticeRegion(High: (Origin + new Vector3(value: (samples * Cell))), Low: Origin)];

        var fits = OnTheSurface(samples: Samples);
        var fine = Xyz(points: fits.Refine(factor: 8, regions: Whole(samples: Samples)));

        Assert.Equal(expected: 4, actual: fits.Refinement);
        Assert.Equal(expected: (((129 * 129) * 129) - ((Samples * Samples) * Samples)), actual: fine.Length);
        Assert.Empty(collection: Xyz(points: OnTheSurface(samples: 90).Refine(factor: 3, regions: Whole(samples: 90))));
    }
    // A speck apart from the surface, as a sheet thinning to a knife edge leaves, is dropped; a surface that small on its
    // own is the whole part and stays.
    [Fact]
    public void ASpeckApartFromTheSurfaceIsDroppedAndASmallSurfaceAloneStays() {
        static float Speck(Vector3 point) => ((point - new Vector3(x: 0.17f, y: 0.17f, z: 0.17f)).Length() - (0.8f * Cell));

        var withSpeck = Bake(field: static point => MathF.Min(x: (point.Length() - 0.12f), y: Speck(point: point)), refine: false);
        var alone = Bake(field: Speck, refine: false);

        Assert.Equal(expected: 1, actual: Pieces(contour: withSpeck));
        Assert.True(condition: (alone.QuadCount > 0));
    }

    [Fact]
    public void DroppingAnEarlierIslandKeepsTheRemainingFacesAndMaterialsInOrder() {
        static float Main(Vector3 point) => point.Length() - 0.12f;
        static int Color(Vector3 point) => point.Z < -0.15f ? 3 : point.X < 0 ? 1 : 2;
        var expected = Bake(Main, Color, false, []);
        var actual = Bake(static p => MathF.Min(Main(p), (p + new Vector3(0.17f)).Length() - 0.8f * Cell), Color, false, []);
        Assert.True(actual.VertexCount > expected.VertexCount);
        Assert.Equal(expected.QuadCount, actual.QuadCount);
        Assert.True(expected.QuadMaterials.Span.SequenceEqual(actual.QuadMaterials.Span));
        Assert.True(expected.QuadAxes.Span.SequenceEqual(actual.QuadAxes.Span));
        for (var i = 0; i < expected.Quads.Length; i++) {
            Assert.Equal(expected.PositionOf(expected.Quads.Span[i]), actual.PositionOf(actual.Quads.Span[i]));
        }
    }

    [Fact]
    public void ASeparateComponentResolvedByFineSamplesIsNotACoarseSpeck() {
        // The central body has over a hundred times as many faces as the satellite.
        // The satellite spans almost four fine cells, but fewer than two coarse ones.
        static float Field(Vector3 p) => MathF.Min(p.Length() - 0.12f,
            Vector3.Distance(p, new Vector3(0.17f)) - 0.65f * Cell);
        var contour = Bake(Field, null, true, [new(Origin, -Origin, Bound: true)]);
        Assert.Equal(2, Pieces(contour));
    }

    private static Vector3 NormalOf(SdfContour contour, int vertex) =>
        new(x: contour.Normals.Span[(3 * vertex)], y: contour.Normals.Span[((3 * vertex) + 1)], z: contour.Normals.Span[((3 * vertex) + 2)]);
    // The connected pieces of a contour's triangles.
    private static int Pieces(SdfContour contour) {
        var parent = Enumerable.Range(start: 0, count: contour.VertexCount).ToArray();

        int Root(int vertex) {
            while (parent[vertex] != vertex) {
                vertex = parent[vertex] = parent[parent[vertex]];
            }

            return vertex;
        }

        var used = new HashSet<int>();

        foreach (var (a, b, c) in Triangles(contour: contour)) {
            parent[Root(vertex: b)] = Root(vertex: a);
            parent[Root(vertex: c)] = Root(vertex: a);
            _ = used.Add(item: a);
            _ = used.Add(item: b);
            _ = used.Add(item: c);
        }

        return used.Select(selector: Root).Distinct().Count();
    }

    // Every searched crossing of a true distance (a sphere, a turned box, the carved box) lies within a 16,384th of its
    // edge of the zero, so its field is no larger than that; the search takes a few rounds a root, not a dozen.
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [Theory]
    public void ACrossingLandsWithinASixteenThousandthOfItsEdgeInAFewRounds(int shape) {
        Func<Vector3, float> field = shape switch {
            0 => static point => (point.Length() - 0.137f),
            1 => static point => Box(point: point, turn: 0.3f),
            _ => Carved,
        };
        var count = ((Samples * Samples) * Samples);
        var values = new float[count];

        for (var index = 0; (index < count); index++) {
            values[index] = field(arg: (Origin + (new Vector3(x: (index % Samples), y: ((index / Samples) % Samples), z: (index / (Samples * Samples))) * Cell)));
        }

        var lattice = new SdfSampledLattice(cell: new Vector3(value: Cell), materials: new int[count], origin: Origin, samplesX: Samples, samplesY: Samples, samplesZ: Samples, values: values);
        var (samples, rounds) = AnswerSurface(field: field, lattice: lattice);
        var found = lattice.Roots();
        var measured = 0;
        var roots = found.Length;

        foreach (var root in found) {
            var point = new Vector3(x: root.X, y: root.Y, z: root.Z);

            measured += ((root.W > 0f) ? 1 : 0);
            Assert.True(condition: (MathF.Abs(x: field(arg: point)) <= ((Cell / 16384f) + 2e-7f)), userMessage: $"the crossing at {point} reads {field(arg: point)}, past a 16,384th of its {Cell} edge");
        }

        Assert.True(condition: (roots > 100), userMessage: $"only {roots} crossings were checked");
        Assert.True(condition: (measured >= (roots - (roots / 100))), userMessage: $"only {measured} of {roots} crossings kept a trial's gradient");
        // A root no trial lies near takes one final probe at it; every other takes its trials alone.
        Assert.True(condition: (samples <= (((5 * roots) / 2) + (roots - measured))), userMessage: $"{roots} roots took {samples} dual samples");
        // The slowest search's probes, two a round of thirds and its final one: no search takes more than eleven rounds.
        Assert.True(condition: (rounds <= (int)SdfEdgeRoot.MostProbes), userMessage: $"the search took {rounds} rounds of probes");
    }
}
