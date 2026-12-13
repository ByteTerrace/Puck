using System.Numerics;

using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// <see cref="SdfFieldEvaluator.TryDistanceBounds(Puck.Maths.FixedPosition, Puck.Maths.FixedPosition, out Puck.Maths.FixedInterval)"/> is certified: over a box, its interval holds every
/// <see cref="SdfFieldEvaluator.TryDistance(FixedPosition, out FixedQ4816, out int)"/> answer at a point of the box. Each op, shape and blend is swept through
/// boxes from a single point to several units across, its corners and interior points evaluated by the point
/// interpreter; a point box's interval stays within a few raws of its one answer, so a rule widened to the whole line
/// fails as surely as one that misses an answer; only a sweep, whose rule encloses every parameter its point search
/// could pick rather than following the search, is exempt from that width. The sync laws hold the bounds interpreter's
/// rule sets to the point interpreter's: every op and shape the point side accepts has a rule.
/// </summary>
public sealed class SdfFieldBoundsLawTests {
    // A point box's interval spans its one answer plus the outward raws of every step between: a rotation's two fused
    // stages, a blend's few products and a norm's root add a handful each. The render reading every law here reads also
    // takes each parameter off the grid as its enclosure, a raw about its float, which a turn's enclosed map carries as a
    // few raws per unit of the point's reach: twice the allowance still fails a rule widened past its step.
    private const long PointBoxWidthRaw = 192L;
    // How far a folded polyhedron's distance may stand from the unfolded exact one, in raws.
    private const long FoldExactnessRaw = 8L;
    // A smooth union's bound widens by four rounding allowances of eight raws, so a run of sixteen (SmoothChain) may span
    // that much more.
    private const long ChainPointBoxWidthRaw = (PointBoxWidthRaw + (16L * 4L * 8L));
    private const int BoxesPerCase = 48;
    private const int InteriorPointsPerBox = 12;

    // The cases whose rule encloses a search, a hashed choice or a bounded move instead of mirroring a step, so a point
    // box is not a few raws wide: the sweeps and every render op but the shear and the noise relief; and the reliefs
    // whose finest octave multiplies the rotation's few raws of slack by thousands of lattice cells a unit.
    private static readonly HashSet<string> EnclosingCases = [
        "shape Sweep", "shape Sweep bulged and twisted", "shape Sweep three strands", "shape Path stroke",
        "op AxialProfile", "op RotatePlane", "op GaussianPush", "op DomainWarp",
        "op WallpaperFold Pmm", "op WallpaperFold P4M", "op WallpaperFold P3M1", "op WallpaperFold P6M", "op LogSphere",
        "op CellJitter White", "op CellJitter Blue", "op CellJitter Gaussian", "op CellJitter tumbled", "op LaneErode", "op LaneErode skipped",
        "op Displace", "op NoiseDisplace terrain", "op NoiseDisplace rough", "op ReliefRow", "op ReliefRow plane",
    ];

    public static TheoryData<string> Cases() {
        var data = new TheoryData<string>();

        foreach (var name in Programs.Keys) {
            data.Add(row: name);
        }

        return data;
    }

    [Theory]
    [InlineData(-2, 1)]
    [InlineData(0, 4)]
    [InlineData(-4, 2)]
    [InlineData(2, 5)]
    public void RepeatRangeContainsFixedSamplesAcrossCellWallsAndEndCopies(int start, int stop) {
        const float Spacing = 1.25f;
        const float Radius = 0.18f;
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        var evaluator = new SdfFieldEvaluator(builder.ResetPoint()
            .RepeatLimited(new Vector3(Spacing), new Vector3(start, -1f, 0f), new Vector3(stop, 2f, 0f))
            .Sphere(material: material, radius: Radius).Build(), reading: SdfFieldReading.Render);

        for (var index = start - 2; index <= stop + 1; index++) {
            var wall = FixedQ4816.FromDouble((index + 0.5) * Spacing);
            var lower = At(wall - FixedQ4816.Epsilon);
            var upper = At(wall + FixedQ4816.Epsilon);
            Assert.True(evaluator.TryDistanceBounds(lower, upper, out var interval));
            foreach (var point in new[] { lower, At(wall), upper }) {
                Assert.True(evaluator.TryDistance(point, out var distance, out _));
                Assert.True(interval.Contains(distance), $"cell {index}, range [{start}, {stop}]: {distance} outside {interval}");
            }
        }

        for (var index = start - 1; index <= stop + 1; index++) {
            Assert.True(evaluator.TryDistance(At(FixedQ4816.FromDouble(index * Spacing)), out var distance, out _));
            Assert.Equal(index >= start && index <= stop, distance < FixedQ4816.Zero);
        }

        static FixedPosition At(FixedQ4816 x) => FixedPosition.FromLocal(new FixedVector3(x, FixedQ4816.Zero, FixedQ4816.Zero));
    }

    public static TheoryData<SdfPolyhedron, float> PolyhedronVariants() {
        var data = new TheoryData<SdfPolyhedron, float>();

        foreach (var solid in Enum.GetValues<SdfPolyhedron>()) {
            data.Add(solid, 0f);
            data.Add(solid, 0.05f);
        }

        return data;
    }

    /// <summary>
    /// Reflection-chamber exactness law: for every <see cref="SdfPolyhedron"/> variant (across the tetrahedral,
    /// octahedral, and icosahedral reflection groups), the folded <see cref="SdfShapeType.Polyhedron"/> evaluation
    /// matches an independent unfolded exact convex-polyhedron distance (max over all unfolded face planes inside, and
    /// exact nearest boundary triangle less rounding outside) at sampled points across every chamber inside and outside.
    /// <para>Tolerance: <see cref="FoldExactnessRaw"/> (8 raws, ~0.12 mm). The Q48.16 chamber reflections,
    /// icosahedral and face-normal projections and the float32 eroded-vertex packing reach at most 5 raws over these
    /// samples; the point-box width keeps its own contract (<see cref="PointBoxWidthRaw"/>).</para>
    /// </summary>
    [MemberData(memberName: nameof(PolyhedronVariants))]
    [Theory]
    public void FoldedPolyhedronMatchesUnfoldedExactDistanceOverAllChambers(SdfPolyhedron solid, float rounding) {
        const float Radius = 0.8f;
        var rootHalf = Math.Sqrt(d: 0.5);
        var rootThird = Math.Sqrt(d: (1.0 / 3.0));
        var golden = ((1.0 + Math.Sqrt(d: 5.0)) * 0.5);
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.ResetPoint().Polyhedron(material: material, radius: Radius, rounding: rounding, solid: solid);

        var program = builder.Build();
        var contactEvaluator = new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Contact);
        var renderEvaluator = new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Render);

        double[][] chamber = SdfPolyhedra.GroupOf(solid: solid) switch {
            SdfReflectionGroup.Tetrahedral => [
                [rootHalf, -rootHalf, 0.0], [0.0, rootHalf, -rootHalf], [0.0, rootHalf, rootHalf],
                [1.0, 0.0, 0.0], [rootThird, rootThird, -rootThird], [rootThird, rootThird, rootThird],
            ],
            SdfReflectionGroup.Octahedral => [
                [rootHalf, -rootHalf, 0.0], [0.0, rootHalf, -rootHalf], [0.0, 0.0, 1.0],
                [1.0, 0.0, 0.0], [rootHalf, rootHalf, 0.0], [rootThird, rootThird, rootThird],
            ],
            _ => [
                [1.0, 0.0, 0.0], [0.0, 1.0, 0.0], NormalizeArr([-0.5, -(golden * 0.5), (0.5 / golden)]),
                NormalizeArr([1.0, 0.0, golden]), NormalizeArr([0.0, 1.0, (golden * golden)]), [0.0, 0.0, 1.0],
            ],
        };
        static double[] NormalizeArr(double[] v) {
            var l = Math.Sqrt(d: (((v[0] * v[0]) + (v[1] * v[1])) + (v[2] * v[2])));

            return [(v[0] / l), (v[1] / l), (v[2] / l)];
        }
        var expectedOrder = SdfPolyhedra.GroupOf(solid: solid) switch {
            SdfReflectionGroup.Tetrahedral => 24,
            SdfReflectionGroup.Octahedral => 48,
            _ => 120,
        };
        var groupMatrices = GenerateReflectionGroup(roots: [
            ToDouble3(v: chamber[0]),
            ToDouble3(v: chamber[1]),
            ToDouble3(v: chamber[2]),
        ]);

        Assert.Equal(expected: expectedOrder, actual: groupMatrices.Count);

        var erodedVertex = SdfPolyhedra.ErodedVertex(radius: Radius, rounding: rounding, solid: solid);
        var generatorVertex = ((double)erodedVertex.X, (double)erodedVertex.Y, (double)erodedVertex.Z);
        var vertices = BuildOrbitVertices(group: groupMatrices, generator: generatorVertex);
        var (faces, triangles) = BuildUnfoldedPolyhedron(chamber: chamber, generator: generatorVertex, group: groupMatrices, vertices: vertices);

        Assert.True(condition: (faces.Count >= 4), userMessage: $"{solid}: expected at least 4 faces, got {faces.Count}");

        var chamberRays = ((double X, double Y, double Z)[])[
            ToDouble3(v: chamber[3]),
            ToDouble3(v: chamber[4]),
            ToDouble3(v: chamber[5]),
        ];
        var samples = new List<(double X, double Y, double Z)>(capacity: (groupMatrices.Count * 6) + 96);

        // Fundamental-chamber interior and face/edge/vertex Voronoi exterior samples mapped across every chamber.
        (double X, double Y, double Z)[] canonicalChamberSeeds = [
            Normalize3(v: Add3(a: chamberRays[0], b: Add3(a: Scale3(v: chamberRays[1], s: 0.7), b: Scale3(v: chamberRays[2], s: 0.4)))),
            Normalize3(v: Add3(a: Scale3(v: chamberRays[0], s: 0.85), b: Scale3(v: chamberRays[1], s: 0.25))),
            Normalize3(v: chamberRays[0]),
            Normalize3(v: chamberRays[1]),
            Normalize3(v: chamberRays[2]),
            Normalize3(v: Add3(a: generatorVertex, b: Scale3(v: Add3(a: chamberRays[0], b: chamberRays[1]), s: 0.5))),
        ];

        foreach (var seed in canonicalChamberSeeds) {
            Assert.True(condition: SdfPolyhedra.InChamber(group: SdfPolyhedra.GroupOf(solid: solid), point: new Vector3((float)seed.X, (float)seed.Y, (float)seed.Z), tolerance: 1e-4f));
        }

        foreach (var matrix in groupMatrices) {
            foreach (var scale in (ReadOnlySpan<double>)[0.25, 0.72, 1.35]) {
                var seed = canonicalChamberSeeds[0];

                samples.Add(item: Transform3(m: matrix, v: Scale3(v: seed, s: scale)));
            }

            samples.Add(item: Transform3(m: matrix, v: Scale3(v: Normalize3(v: generatorVertex), s: 1.5)));
        }

        // Additional deterministic samples across origin, faces, vertices, and random interior/exterior positions.
        samples.Add(item: (0.0, 0.0, 0.0));
        samples.Add(item: generatorVertex);

        var random = new Random(Seed: StableSeed(name: $"chamber-{solid}-{rounding}"));

        for (var i = 0; (i < 64); i++) {
            samples.Add(item: (
                NextSigned(random: random, scale: 2.2f),
                NextSigned(random: random, scale: 2.2f),
                NextSigned(random: random, scale: 2.2f)
            ));
        }

        foreach (var point in samples) {
            var fixedPoint = new FixedVector3(
                X: FixedQ4816.FromDouble(value: point.X),
                Y: FixedQ4816.FromDouble(value: point.Y),
                Z: FixedQ4816.FromDouble(value: point.Z)
            );
            var quantizedPoint = ((double)fixedPoint.X, (double)fixedPoint.Y, (double)fixedPoint.Z);
            var exact = UnfoldedPolyhedronDistance(faces: faces, p: quantizedPoint, rounding: rounding, triangles: triangles);
            var pos = FixedPosition.FromLocal(local: fixedPoint);

            Assert.True(condition: contactEvaluator.TryDistance(distance: out var foldedContact, material: out _, position: pos));
            Assert.True(condition: renderEvaluator.TryDistance(distance: out var foldedRender, material: out _, position: pos));
            Assert.Equal(expected: foldedContact.Value, actual: foldedRender.Value);

            var expectedRaw = FixedQ4816.FromDouble(value: exact).Value;
            var diffRaw = Math.Abs(value: (foldedContact.Value - expectedRaw));

            Assert.True(
                condition: (diffRaw <= FoldExactnessRaw),
                userMessage: $"{solid} (rounding={rounding}) at {fixedPoint}: folded={foldedContact} ({foldedContact.Value}) differs from unfolded exact={exact:0.######} ({expectedRaw}) by {diffRaw} raws (tolerance {FoldExactnessRaw})."
            );

            Assert.True(condition: renderEvaluator.TryDistanceBounds(distance: out var pointBox, lower: pos, upper: pos));
            Assert.True(condition: pointBox.Contains(value: foldedRender), userMessage: $"{solid}: point-box {pointBox} misses {foldedRender} at {fixedPoint}");
            Assert.True(condition: ((((Int128)pointBox.Upper.Value) - pointBox.Lower.Value) <= PointBoxWidthRaw), userMessage: $"{solid}: point-box {pointBox} wider than {PointBoxWidthRaw} raws");
        }

        static (double X, double Y, double Z) ToDouble3(double[] v) => (v[0], v[1], v[2]);
        static (double X, double Y, double Z) Add3((double X, double Y, double Z) a, (double X, double Y, double Z) b) => ((a.X + b.X), (a.Y + b.Y), (a.Z + b.Z));
        static (double X, double Y, double Z) Sub3((double X, double Y, double Z) a, (double X, double Y, double Z) b) => ((a.X - b.X), (a.Y - b.Y), (a.Z - b.Z));
        static (double X, double Y, double Z) Scale3((double X, double Y, double Z) v, double s) => ((v.X * s), (v.Y * s), (v.Z * s));
        static double Dot3((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (((a.X * b.X) + (a.Y * b.Y)) + (a.Z * b.Z));
        static (double X, double Y, double Z) Cross3((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            (((a.Y * b.Z) - (a.Z * b.Y)), ((a.Z * b.X) - (a.X * b.Z)), ((a.X * b.Y) - (a.Y * b.X)));
        static (double X, double Y, double Z) Normalize3((double X, double Y, double Z) v) {
            var length = Math.Sqrt(d: Dot3(a: v, b: v));

            return (length > 0.0) ? ((v.X / length), (v.Y / length), (v.Z / length)) : (0.0, 0.0, 0.0);
        }
        static (double X, double Y, double Z) Transform3(double[] m, (double X, double Y, double Z) v) => (
            (((m[0] * v.X) + (m[1] * v.Y)) + (m[2] * v.Z)),
            (((m[3] * v.X) + (m[4] * v.Y)) + (m[5] * v.Z)),
            (((m[6] * v.X) + (m[7] * v.Y)) + (m[8] * v.Z))
        );

        static List<double[]> GenerateReflectionGroup((double X, double Y, double Z)[] roots) {
            var generators = new double[roots.Length][];

            for (var r = 0; (r < roots.Length); r++) {
                var n = roots[r];

                generators[r] = [
                    (1.0 - (2.0 * (n.X * n.X))), (-2.0 * (n.X * n.Y)), (-2.0 * (n.X * n.Z)),
                    (-2.0 * (n.Y * n.X)), (1.0 - (2.0 * (n.Y * n.Y))), (-2.0 * (n.Y * n.Z)),
                    (-2.0 * (n.Z * n.X)), (-2.0 * (n.Z * n.Y)), (1.0 - (2.0 * (n.Z * n.Z))),
                ];
            }

            var group = new List<double[]> { new double[] { 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0 } };

            for (var cursor = 0; (cursor < group.Count); cursor++) {
                var current = group[cursor];

                foreach (var gen in generators) {
                    var product = MultiplyMatrix(a: gen, b: current);

                    if (!group.Any(predicate: existing => MatrixEqual(a: existing, b: product))) {
                        group.Add(item: product);
                    }
                }
            }

            return group;

            static double[] MultiplyMatrix(double[] a, double[] b) {
                var m = new double[9];

                for (var r = 0; (r < 3); r++) {
                    for (var c = 0; (c < 3); c++) {
                        m[(r * 3) + c] = (((a[(r * 3) + 0] * b[c]) + (a[(r * 3) + 1] * b[3 + c])) + (a[(r * 3) + 2] * b[6 + c]));
                    }
                }

                return m;
            }
            static bool MatrixEqual(double[] a, double[] b) {
                for (var i = 0; (i < 9); i++) {
                    if (Math.Abs(value: (a[i] - b[i])) > 1e-6) { return false; }
                }

                return true;
            }
        }

        static List<(double X, double Y, double Z)> BuildOrbitVertices(List<double[]> group, (double X, double Y, double Z) generator) {
            var list = new List<(double X, double Y, double Z)>();

            foreach (var matrix in group) {
                var candidate = Transform3(m: matrix, v: generator);

                if (!list.Any(predicate: v => (Dot3(a: Sub3(a: v, b: candidate), b: Sub3(a: v, b: candidate)) < 1e-12))) {
                    list.Add(item: candidate);
                }
            }

            return list;
        }

        static (List<((double X, double Y, double Z) Normal, double Offset)> Faces, List<((double X, double Y, double Z) A, (double X, double Y, double Z) B, (double X, double Y, double Z) C)> Triangles) BuildUnfoldedPolyhedron(
            double[][] chamber,
            (double X, double Y, double Z) generator,
            List<double[]> group,
            List<(double X, double Y, double Z)> vertices
        ) {
            var faces = new List<((double X, double Y, double Z) Normal, double Offset)>();
            var triangles = new List<((double X, double Y, double Z) A, (double X, double Y, double Z) B, (double X, double Y, double Z) C)>();

            for (var faceIdx = 3; (faceIdx < 6); faceIdx++) {
                var baseNormal = ToDouble3(v: chamber[faceIdx]);
                var baseOffset = Dot3(a: baseNormal, b: generator);

                foreach (var matrix in group) {
                    var normal = Normalize3(v: Transform3(m: matrix, v: baseNormal));

                    if (faces.Any(predicate: f => (Dot3(a: f.Normal, b: normal) > (1.0 - 1e-9)))) { continue; }

                    var faceVertices = vertices.Where(predicate: w => (Math.Abs(value: (Dot3(a: normal, b: w) - baseOffset)) <= 1e-5)).ToList();

                    if (faceVertices.Count < 3) { continue; }

                    faces.Add(item: (normal, baseOffset));

                    var centroid = (0.0, 0.0, 0.0);

                    foreach (var w in faceVertices) { centroid = Add3(a: centroid, b: w); }
                    centroid = Scale3(v: centroid, s: (1.0 / faceVertices.Count));

                    var refVec = (Math.Abs(value: normal.X) < 0.9) ? (1.0, 0.0, 0.0) : (0.0, 1.0, 0.0);
                    var tangentU = Normalize3(v: Cross3(a: normal, b: refVec));
                    var tangentV = Cross3(a: normal, b: tangentU);

                    faceVertices.Sort(comparison: (lhs, rhs) => {
                        var dl = Sub3(a: lhs, b: centroid);
                        var dr = Sub3(a: rhs, b: centroid);
                        var al = Math.Atan2(y: Dot3(a: dl, b: tangentV), x: Dot3(a: dl, b: tangentU));
                        var ar = Math.Atan2(y: Dot3(a: dr, b: tangentV), x: Dot3(a: dr, b: tangentU));

                        return al.CompareTo(value: ar);
                    });

                    for (var k = 1; (k < (faceVertices.Count - 1)); k++) {
                        triangles.Add(item: (faceVertices[0], faceVertices[k], faceVertices[k + 1]));
                    }
                }
            }

            return (faces, triangles);
        }

        static double UnfoldedPolyhedronDistance(
            List<((double X, double Y, double Z) Normal, double Offset)> faces,
            List<((double X, double Y, double Z) A, (double X, double Y, double Z) B, (double X, double Y, double Z) C)> triangles,
            (double X, double Y, double Z) p,
            double rounding
        ) {
            var planeMax = double.NegativeInfinity;

            foreach (var (normal, offset) in faces) {
                planeMax = Math.Max(val1: planeMax, val2: (Dot3(a: normal, b: p) - offset));
            }

            if (planeMax <= 0.0) {
                return (planeMax - rounding);
            }

            var minSq = double.PositiveInfinity;

            foreach (var (a, b, c) in triangles) {
                minSq = Math.Min(val1: minSq, val2: PointTriangleDistanceSquared(p: p, a: a, b: b, c: c));
            }

            return (Math.Sqrt(d: minSq) - rounding);
        }

        static double PointTriangleDistanceSquared(
            (double X, double Y, double Z) p,
            (double X, double Y, double Z) a,
            (double X, double Y, double Z) b,
            (double X, double Y, double Z) c
        ) {
            var ab = Sub3(a: b, b: a);
            var ac = Sub3(a: c, b: a);
            var ap = Sub3(a: p, b: a);
            var d1 = Dot3(a: ab, b: ap);
            var d2 = Dot3(a: ac, b: ap);

            if ((d1 <= 0.0) && (d2 <= 0.0)) { return Dot3(a: ap, b: ap); }

            var bp = Sub3(a: p, b: b);
            var d3 = Dot3(a: ab, b: bp);
            var d4 = Dot3(a: ac, b: bp);

            if ((d3 >= 0.0) && (d4 <= d3)) { return Dot3(a: bp, b: bp); }

            var vc = ((d1 * d4) - (d3 * d2));

            if ((vc <= 0.0) && (d1 >= 0.0) && (d3 <= 0.0)) {
                var v = (d1 / (d1 - d3));
                var diff = Sub3(a: p, b: Add3(a: a, b: Scale3(v: ab, s: v)));

                return Dot3(a: diff, b: diff);
            }

            var cp = Sub3(a: p, b: c);
            var d5 = Dot3(a: ab, b: cp);
            var d6 = Dot3(a: ac, b: cp);

            if ((d6 >= 0.0) && (d5 <= d6)) { return Dot3(a: cp, b: cp); }

            var vb = ((d5 * d2) - (d1 * d6));

            if ((vb <= 0.0) && (d2 >= 0.0) && (d6 <= 0.0)) {
                var w = (d2 / (d2 - d6));
                var diff = Sub3(a: p, b: Add3(a: a, b: Scale3(v: ac, s: w)));

                return Dot3(a: diff, b: diff);
            }

            var va = ((d3 * d6) - (d5 * d4));

            if ((va <= 0.0) && ((d4 - d3) >= 0.0) && ((d5 - d6) >= 0.0)) {
                var w = ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
                var diff = Sub3(a: p, b: Add3(a: b, b: Scale3(v: Sub3(a: c, b: b), s: w)));

                return Dot3(a: diff, b: diff);
            }

            var denom = (1.0 / ((va + vb) + vc));
            var vbScaled = (vb * denom);
            var vcScaled = (vc * denom);
            var closest = Add3(a: a, b: Add3(a: Scale3(v: ab, s: vbScaled), b: Scale3(v: ac, s: vcScaled)));
            var delta = Sub3(a: p, b: closest);

            return Dot3(a: delta, b: delta);
        }
    }
    [MemberData(memberName: nameof(Cases))]
    [Theory]
    public void EveryPointAnswerInsideABoxLiesInsideItsBounds(string name) {
        // The render reading reads every case, and answers a contact case as the contact reading does.
        var evaluator = new SdfFieldEvaluator(program: Programs[name](), reading: SdfFieldReading.Render);
        var random = new Random(Seed: StableSeed(name: name));

        for (var box = 0; (box < BoxesPerCase); box++) {
            var center = new Vector3(
                x: NextSigned(random: random, scale: 3f),
                y: NextSigned(random: random, scale: 3f),
                z: NextSigned(random: random, scale: 3f)
            );
            // Half sizes from zero (a point box) through a few units, log-spread so both tiny and wide boxes appear.
            var half = (((box % 8) == 0)
                ? Vector3.Zero
                : new Vector3(
                    x: MathF.Pow(x: 2f, y: (NextSigned(random: random, scale: 6f) - 4f)),
                    y: MathF.Pow(x: 2f, y: (NextSigned(random: random, scale: 6f) - 4f)),
                    z: MathF.Pow(x: 2f, y: (NextSigned(random: random, scale: 6f) - 4f))
                ));
            var lower = Fixed(value: (center - half));
            var upper = Fixed(value: (center + half));

            Assert.True(condition: evaluator.TryDistanceBounds(
                distance: out var bounds,
                lower: FixedPosition.FromLocal(local: lower),
                upper: FixedPosition.FromLocal(local: upper)
            ));

            foreach (var point in PointsInside(interior: InteriorPointsPerBox, lower: lower, random: random, upper: upper)) {
                Assert.True(condition: evaluator.TryDistance(
                    distance: out var distance,
                    material: out _,
                    position: FixedPosition.FromLocal(local: point)
                ));
                Assert.True(
                    condition: bounds.Contains(value: distance),
                    userMessage: $"{name}: the point answer {distance} at {point} lies outside {bounds}, the bounds of the box [{lower}, {upper}]"
                );

                if ((lower == upper) && !EnclosingCases.Contains(item: name)) {
                    var allowed = (name.StartsWith(value: "chain ", comparisonType: StringComparison.Ordinal) ? ChainPointBoxWidthRaw : PointBoxWidthRaw);

                    Assert.True(
                        condition: ((((Int128)bounds.Upper.Value) - bounds.Lower.Value) <= allowed),
                        userMessage: $"{name}: the point box at {point} answers {distance} but bounds it by {bounds}, wider than {allowed} raws"
                    );
                }
            }
        }
    }
    /// <summary>The affine reading is certified as the interval reading is, and never looser: over the same boxes its
    /// interval holds every point answer and lies inside the interval reading's, since every step meets the two.</summary>
    /// <param name="name">The case.</param>
    [MemberData(memberName: nameof(Cases))]
    [Theory]
    public void TheAffineReadingHoldsEveryPointAnswerInsideTheIntervalReading(string name) {
        var evaluator = new SdfFieldEvaluator(program: Programs[name](), reading: SdfFieldReading.Render);
        var random = new Random(Seed: StableSeed(name: name));

        for (var box = 0; (box < BoxesPerCase); box++) {
            var center = new Vector3(
                x: NextSigned(random: random, scale: 3f),
                y: NextSigned(random: random, scale: 3f),
                z: NextSigned(random: random, scale: 3f)
            );
            var half = (((box % 8) == 0)
                ? Vector3.Zero
                : new Vector3(
                    x: MathF.Pow(x: 2f, y: (NextSigned(random: random, scale: 6f) - 4f)),
                    y: MathF.Pow(x: 2f, y: (NextSigned(random: random, scale: 6f) - 4f)),
                    z: MathF.Pow(x: 2f, y: (NextSigned(random: random, scale: 6f) - 4f))
                ));
            var lower = FixedPosition.FromLocal(local: Fixed(value: (center - half)));
            var upper = FixedPosition.FromLocal(local: Fixed(value: (center + half)));

            Assert.True(condition: evaluator.TryDistanceBounds(distance: out var interval, instructionsWalked: out _, lower: lower, reading: SdfBoundsReading.Interval, upper: upper));
            Assert.True(condition: evaluator.TryDistanceBounds(distance: out var affine, instructionsWalked: out _, lower: lower, reading: SdfBoundsReading.Affine, upper: upper));
            Assert.True(
                condition: interval.Contains(other: affine),
                userMessage: $"{name}: the affine reading {affine} of the box [{lower}, {upper}] leaves the interval reading {interval}"
            );

            foreach (var point in PointsInside(interior: InteriorPointsPerBox, lower: Fixed(value: (center - half)), random: random, upper: Fixed(value: (center + half)))) {
                Assert.True(condition: evaluator.TryDistance(distance: out var distance, material: out _, position: FixedPosition.FromLocal(local: point)));
                Assert.True(
                    condition: affine.Contains(value: distance),
                    userMessage: $"{name}: the point answer {distance} at {point} lies outside the affine reading {affine} of the box [{lower}, {upper}] (interval {interval})"
                );
            }
        }
    }
    [Fact]
    public void EveryInterpretedOpHasAnInclusionRule() {
        var exercised = Programs.Values.SelectMany(selector: build => build().Instructions).Select(selector: instruction => instruction.Op).ToHashSet();

        foreach (var op in Enum.GetValues<SdfOp>()) {
            var supported = SdfFieldEvaluator.IsSupportedOp(op: op, reading: SdfFieldReading.Render);

            Assert.True(
                condition: (supported == SdfFieldEvaluator.BoundedOps.Contains(value: op)),
                userMessage: $"op {op}: the point interpreter {(supported ? "accepts" : "refuses")} it but the bounds interpreter {(SdfFieldEvaluator.BoundedOps.Contains(value: op) ? "has" : "has no")} inclusion rule for it"
            );

            if (supported) {
                Assert.Contains(collection: exercised, expected: op);
            }
        }
    }
    [Fact]
    public void EveryInterpretedShapeHasAnInclusionRule() {
        var exercised = Programs.Values.SelectMany(selector: build => build().Instructions)
            .Where(predicate: instruction => ((instruction.Op == SdfOp.ShapeBlend) && !instruction.Detail))
            .Select(selector: instruction => ((SdfShapeType)instruction.Shape)).ToHashSet();

        foreach (var shape in Enum.GetValues<SdfShapeType>()) {
            var bounded = SdfFieldEvaluator.BoundedShapes.Contains(value: shape);

            Assert.True(
                condition: (SdfFieldEvaluator.IsSupportedShape(shape: shape, reading: SdfFieldReading.Render) == bounded),
                userMessage: $"shape {shape}: the render point interpreter {(SdfFieldEvaluator.IsSupportedShape(shape: shape, reading: SdfFieldReading.Render) ? "accepts" : "refuses")} it, and the bounds interpreter {(bounded ? "has" : "has no")} inclusion rule for it"
            );

            if (SdfFieldEvaluator.IsSupportedShape(shape: shape)) {
                Assert.Contains(collection: exercised, expected: shape);
            }
        }

        foreach (var blend in Enum.GetValues<SdfBlendOp>()) {
            Assert.True(condition: Programs.ContainsKey(key: $"blend {blend}"), userMessage: $"blend {blend} has no case in the sweep");
        }
    }
    /// <summary>The frame rests on the box walk staying bounded over a cube, so a smooth union's bound must not compound
    /// along a run of them: sixty-four on one accumulator, spread over a few trees' worth of space, still answer a
    /// kilometre out.</summary>
    [Fact]
    public void ALongSmoothUnionRunKeepsTheFrame() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        for (var tree = 0; (tree < 4); tree++) {
            _ = SmoothChain(builder: builder, carve: false, material: material, origin: new Vector3(x: (12f * tree), y: 0f, z: (-7f * tree)));
        }

        var evaluator = new SdfFieldEvaluator(program: builder.Build());

        Assert.True(condition: (evaluator.Frame >= FixedQ4816.FromInteger(value: 1L << 20)), userMessage: $"the frame is {evaluator.Frame}");
        Assert.True(condition: evaluator.TryDistance(distance: out var distance, material: out _, position: FixedPosition.FromLocal(local: Fixed(value: new Vector3(x: 0f, y: 1f, z: 1000f)))));
        Assert.True(condition: (distance > FixedQ4816.FromInteger(value: 100L)), userMessage: $"the far answer is {distance}");
    }
    [Fact]
    public void MorphBoundsEncloseTheExactWeightAtSurfaceContact() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.Plane(material: material, normal: Vector3.UnitY, offset: 1f)
            .PushFieldMorph(from: -1f, laneIndex: 0, to: 2f)
            .Plane(material: material, normal: Vector3.UnitY, offset: -2f).PopField();

        var evaluator = new SdfFieldEvaluator(program: builder.Build());

        Assert.True(condition: evaluator.TryDistanceBounds(distance: out var bounds, lower: FixedPosition.Zero, upper: FixedPosition.Zero));
        // The exact weight is 1/3, so (1 - 1/3) * 1 + (1/3) * -2 is zero.
        Assert.True(condition: bounds.Contains(value: FixedQ4816.Zero));
        Assert.True(condition: evaluator.TryCertifiedLineOfSight(boundsQueryBudget: 64, from: FixedPosition.Zero, sight: out var sight, to: FixedPosition.Zero));
        Assert.NotEqual(expected: SdfCertifiedVisibility.Clear, actual: sight.Visibility);
    }
    [Fact]
    public void StairsBoundsEncloseTheExactThird() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.Plane(material: material, normal: Vector3.UnitY, offset: 0f)
            .PushFieldStairs(radius: 1f, steps: 3)
            .Plane(material: material, normal: Vector3.UnitY, offset: 0f).PopField();

        var evaluator = new SdfFieldEvaluator(program: builder.Build());

        Assert.True(condition: evaluator.TryDistanceBounds(distance: out var bounds, lower: FixedPosition.Zero, upper: FixedPosition.Zero));
        // With both input fields zero, radius one and three steps, the exact field is -1/3.
        Assert.True(condition: ((((Int128)bounds.Lower.Value) * 3) <= -FixedQ4816.One.Value));
        Assert.True(condition: ((((Int128)bounds.Upper.Value) * 3) >= -FixedQ4816.One.Value));
    }
    [Fact]
    public void CellBoundsEncloseTheUnroundedFeaturePosition() {
        var builder = new SdfProgramBuilder();

        _ = builder.Plane(material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)), normal: Vector3.UnitY, offset: 0f)
            .CellDisplace(amplitude: 1f, frequency: 1f, mode: SdfCellMode.F1, randomness: 0.25f, seed: 7u);

        var evaluator = new SdfFieldEvaluator(program: builder.Build());
        var position = FixedPosition.FromLocal(local: new FixedVector3(
            X: FixedQ4816.FromRawBits(value: 28222L),
            Y: FixedQ4816.FromRawBits(value: 35997L),
            Z: FixedQ4816.FromRawBits(value: 35425L)
        ));
        var hash = Pcg3dLatticeNoise.Pcg3d(x: 7u, y: 7u ^ 0x9E3779B9u, z: 7u ^ 0x85EBCA77u);

        Assert.Equal(actual: ((hash.X >> 16), (hash.Y >> 16), (hash.Z >> 16)), expected: (14585u, 45685u, 43396u));
        Assert.True(condition: evaluator.TryDistanceBounds(distance: out var bounds, lower: position, upper: position));
        // The nearest feature is (28222.25, 35997.25, 35425) raws: the field is 3229 + sqrt(2)/4 raws.
        Assert.True(condition: (bounds.Lower.Value <= 3229L));
        Assert.True(condition: (bounds.Upper.Value >= 3230L));
    }
    [Fact]
    public void ScaleBoundsEncloseTheUnroundedProduct() {
        var builder = new SdfProgramBuilder();
        var scale = (1f + (1f / 65536f));

        _ = builder.Scale(scale: new Vector3(value: scale)).Scale(scale: new Vector3(value: scale))
            .Sphere(material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)), radius: 1f);

        var evaluator = new SdfFieldEvaluator(program: builder.Build());

        Assert.True(condition: evaluator.TryDistanceBounds(distance: out var bounds, lower: FixedPosition.Zero, upper: FixedPosition.Zero));
        var numerator = -(((Int128)65537) * 65537);

        Assert.True(condition: ((((Int128)bounds.Lower.Value) * 65536) <= numerator));
        Assert.True(condition: ((((Int128)bounds.Upper.Value) * 65536) >= numerator));
    }
    /// <summary>The render reading's bounds hold the field the kernels evaluate, whose parameters are the packed floats,
    /// not only the raws the point walk rounds them to. A scale at the floor rounds to seven raws where its float is about
    /// 6.55, which moves the raws' sphere tenths of a unit from the floats' sphere here, so over a block the floats'
    /// surface crosses, each reading must hold the floats' field on both sides of it.</summary>
    [Fact]
    public void RenderBoundsHoldTheFieldOverThePackedFloats() {
        var builder = new SdfProgramBuilder();
        var turn = Quaternion.CreateFromAxisAngle(axis: Vector3.UnitZ, angle: (MathF.PI / 4f));

        _ = builder.Scale(scale: new Vector3(value: SdfSolidGeometry.MinimumScale)).Rotate(rotation: turn).Rotate(rotation: Quaternion.Conjugate(value: turn))
            .Translate(offset: new Vector3(x: 20000f, y: 0f, z: 0f))
            .Sphere(material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)), radius: 1000f);

        var program = builder.Build();
        var evaluator = new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Render);
        var lower = FixedPosition.FromLocal(local: Fixed(value: new Vector3(x: 1.8625f, y: -0.0375f, z: -0.0375f)));
        var upper = FixedPosition.FromLocal(local: Fixed(value: new Vector3(x: 1.9375f, y: 0.0375f, z: 0.0375f)));

        foreach (var reading in (ReadOnlySpan<SdfBoundsReading>)[SdfBoundsReading.Interval, SdfBoundsReading.Affine]) {
            Assert.True(condition: evaluator.TryDistanceBounds(distance: out var bounds, instructionsWalked: out _, lower: lower, reading: reading, upper: upper));

            foreach (var x in (ReadOnlySpan<double>)[1.8925, 1.9075, 1.875, 1.925]) {
                var value = FloatField(point: (x, 0.0075, 0.0075), program: program);

                Assert.True(condition: ((((double)bounds.Lower) <= value) && (value <= ((double)bounds.Upper))), userMessage: $"the {reading} bounds {bounds} miss the floats' field {value} at x = {x}");
            }
        }
    }
    /// <summary>The affine reading keeps its symbols through instructions whose floats lie off the raw grid, and stays
    /// sound there. Every float of these programs misses the grid (a tilted, rounded box smoothly unioned with a row of
    /// spheres a non-dyadic spacing apart, so the repeat's reciprocal misses it too, and a tilted capsule), so every step
    /// reads its formula's enclosed overload. Over a lattice of blocks both readings hold the floats' field at each block's
    /// corners and interior points, and the affine reading proves the field's sign over blocks the interval reading
    /// cannot.</summary>
    [Fact]
    public void TheAffineReadingSettlesBlocksOverOffGridParameters() {
        var tilt = Quaternion.Normalize(value: new Quaternion(w: 0.9f, x: 0.2f, y: -0.35f, z: 0.1f));
        var (settledByAffine, settledByInterval, narrower) = (0, 0, 0);
        // Cubes of half sides 0.05 to 0.4 centred on a 30 × 20 × 16 lattice 0.15 apart.
        const int Blocks = (4 * ((30 * 20) * 16));

        foreach (var emit in (ReadOnlySpan<Action<SdfProgramBuilder, int>>)[
            (b, m) => b.Translate(offset: new Vector3(x: 0.3f, y: -0.2f, z: 0.4f)).Rotate(rotation: tilt)
                .Box(halfExtents: new Vector3(x: 0.9f, y: 0.35f, z: 0.15f), material: m, round: 0.05f)
                .ResetPoint().Translate(offset: new Vector3(x: -1.1f, y: 0.15f, z: 0.05f)).Repeat(spacing: new Vector3(x: 0.7f, y: 1000f, z: 1000f))
                .Sphere(blend: SdfBlendOp.SmoothUnion, material: m, radius: 0.21f, smooth: 0.13f),
            (b, m) => b.Translate(offset: new Vector3(x: 0.3f, y: -0.2f, z: 0.4f)).Rotate(rotation: tilt).Capsule(endpoint: new Vector3(x: 1.3f, y: 0.2f, z: 0.1f), material: m, radius: 0.2f),
        ]) {
            var builder = new SdfProgramBuilder();

            emit(arg1: builder, arg2: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)));

            var program = builder.Build();
            var evaluator = new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Render);

            for (var block = 0; (block < Blocks); block++) {
                var (size, cell) = ((0.05f * (1 << (block % 4))), (block / 4));
                var centre = new Vector3(x: (-2.4f + (0.15f * (cell % 30))), y: (-1.5f + (0.15f * ((cell / 30) % 20))), z: (-1f + (0.15f * (cell / (30 * 20)))));
                var (low, high) = (Fixed(value: (centre - new Vector3(value: size))), Fixed(value: (centre + new Vector3(value: size))));
                var (lower, upper) = (FixedPosition.FromLocal(local: low), FixedPosition.FromLocal(local: high));

                Assert.True(condition: evaluator.TryDistanceBounds(distance: out var interval, instructionsWalked: out _, lower: lower, reading: SdfBoundsReading.Interval, upper: upper));
                Assert.True(condition: evaluator.TryDistanceBounds(distance: out var affine, instructionsWalked: out _, lower: lower, reading: SdfBoundsReading.Affine, upper: upper));

                foreach (var point in PointsInside(interior: 6, lower: low, random: new Random(Seed: block), upper: high)) {
                    var value = FloatField(point: (((double)point.X), ((double)point.Y), ((double)point.Z)), program: program);

                    foreach (var (reading, bounds) in ((ReadOnlySpan<(SdfBoundsReading, FixedInterval)>)[(SdfBoundsReading.Interval, interval), (SdfBoundsReading.Affine, affine)])) {
                        Assert.True(condition: ((((double)bounds.Lower) <= value) && (value <= ((double)bounds.Upper))), userMessage: $"the {reading} bounds {bounds} of the block [{low}, {high}] miss the floats' field {value} at {point}");
                    }
                }

                settledByInterval += (Settles(bounds: interval) ? 1 : 0);
                narrower += ((affine != interval) ? 1 : 0);
                settledByAffine += ((Settles(bounds: affine) && !Settles(bounds: interval)) ? 1 : 0);
            }
        }

        Assert.True(condition: (settledByAffine > 0), userMessage: $"the affine reading settles {settledByAffine} blocks the interval reading leaves open, beside {settledByInterval} both settle, of {2 * Blocks}, {narrower} narrower");

        // A reading settles a block when it proves the field's sign over it, so no surface crosses it.
        static bool Settles(FixedInterval bounds) => ((bounds.Lower > FixedQ4816.Zero) || (bounds.Upper < FixedQ4816.Zero));
    }
    /// <summary>A LaneErode's skip is a branch on a rounded fraction: from −4 to 2⁻¹⁶, both on the grid, the fraction
    /// 4 / (4 + 2⁻¹⁶) rounds to one raw-wise, so the point walk skips the sphere, while the kernels' float fraction stays
    /// below one and erode it by nearly its reach. Over a block about that sphere both readings hold both fields.</summary>
    [Fact]
    public void ALaneErodeWithinARawOfItsSkipBoundsBothOutcomes() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        const float Reach = 0.25f;

        _ = builder.Sphere(material: material, radius: 1f).ResetPoint().Translate(offset: new Vector3(x: 2.5f, y: 0f, z: 0f))
            .LaneErode(from: -4f, lane: 0, noiseScale: 3f, reach: Reach, to: (1f / 65536f)).Sphere(material: material, radius: 0.5f);

        var program = builder.Build();
        var evaluator = new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Render);
        var (low, high) = (Fixed(value: new Vector3(x: 2.4f, y: -0.1f, z: -0.1f)), Fixed(value: new Vector3(x: 2.6f, y: 0.1f, z: 0.1f)));
        var fraction = (4.0 / (4.0 + (1.0 / 65536.0)));
        // The erosion's chain reads its candidate through the shape's step scale, as the kernels do.
        var stepScale = ((double)program.ShapeStepScaleAt(instructionIndex: (program.Instructions.Count - 1)));

        foreach (var reading in (ReadOnlySpan<SdfBoundsReading>)[SdfBoundsReading.Interval, SdfBoundsReading.Affine]) {
            Assert.True(condition: evaluator.TryDistanceBounds(distance: out var bounds, instructionsWalked: out _, lower: FixedPosition.FromLocal(local: low), reading: reading, upper: FixedPosition.FromLocal(local: high)));

            foreach (var point in PointsInside(interior: 6, lower: low, random: new Random(Seed: 3), upper: high)) {
                var (x, y, z) = (((double)point.X), ((double)point.Y), ((double)point.Z));
                var skipped = (Math.Sqrt(d: (((x * x) + (y * y)) + (z * z))) - 1.0);
                var eroded = Math.Min(val1: skipped, val2: (((Math.Sqrt(d: ((((x - 2.5) * (x - 2.5)) + (y * y)) + (z * z))) - 0.5) + (fraction * Reach)) * stepScale));

                foreach (var value in (ReadOnlySpan<double>)[skipped, eroded]) {
                    Assert.True(condition: ((((double)bounds.Lower) <= value) && (value <= ((double)bounds.Upper))), userMessage: $"the {reading} bounds {bounds} miss {value} at {point}, skipped {skipped}, eroded {eroded}");
                }
            }
        }
    }
    // The field the kernels evaluate for resets, translations, turns, scales, repeats and unioned or smoothly unioned
    // spheres and boxes, in double over the packed floats: a turn takes the point back through its quaternion's
    // conjugate, v + 2u×(u×v + w·v) for u = −q.xyz, and a smooth union is sdfBlendSmoothMinimum over the floored radius.
    private static double FloatField(SdfProgram program, (double X, double Y, double Z) point) {
        var (x, y, z) = point;
        var scale = 1.0;
        var result = 1.0e9;

        foreach (var instruction in program.Instructions) {
            var data = instruction.Data0;

            switch (instruction.Op) {
                case SdfOp.ResetPoint:
                    (x, y, z, scale) = (point.X, point.Y, point.Z, 1.0);
                    break;
                case SdfOp.Translate:
                    (x, y, z) = ((x - data.X), (y - data.Y), (z - data.Z));
                    break;
                case SdfOp.Scale:
                    (x, y, z) = ((x / data.X), (y / data.Y), (z / data.Z));
                    scale *= data.W;
                    break;
                case SdfOp.Rotate: {
                        var (ux, uy, uz, w) = (-((double)data.X), -((double)data.Y), -((double)data.Z), ((double)data.W));
                        var (tx, ty, tz) = ((((uy * z) - (uz * y)) + (w * x)), (((uz * x) - (ux * z)) + (w * y)), (((ux * y) - (uy * x)) + (w * z)));

                        (x, y, z) = ((x + (2.0 * ((uy * tz) - (uz * ty)))), (y + (2.0 * ((uz * tx) - (ux * tz)))), (z + (2.0 * ((ux * ty) - (uy * tx)))));
                        break;
                    }
                case SdfOp.Repeat: {
                        var (spacing, inverse) = (instruction.Data0, instruction.Data1);

                        (x, y, z) = ((x - (spacing.X * Math.Round(a: (x * inverse.X)))), (y - (spacing.Y * Math.Round(a: (y * inverse.Y)))), (z - (spacing.Z * Math.Round(a: (z * inverse.Z)))));
                        break;
                    }
                case SdfOp.ShapeBlend: {
                        var candidate = (((SdfShapeType)instruction.Shape) switch {
                            SdfShapeType.Sphere => (Math.Sqrt(d: (((x * x) + (y * y)) + (z * z))) - data.X),
                            SdfShapeType.Box => BoxField(halfExtents: (data.X, data.Y, data.Z), point: (x, y, z), round: data.W),
                            SdfShapeType.Capsule => CapsuleField(endpoint: (data.X, data.Y, data.Z), point: (x, y, z), radius: data.W),
                            _ => throw new InvalidOperationException(message: $"FloatField reads no {(SdfShapeType)instruction.Shape}."),
                        } * scale);

                        result = (((SdfBlendOp)instruction.Blend) switch {
                            SdfBlendOp.Union => Math.Min(val1: result, val2: candidate),
                            SdfBlendOp.SmoothUnion => SmoothMinimum(a: result, b: candidate, k: Math.Max(val1: instruction.Data1.X, val2: SdfProgram.SmoothRadiusMin)),
                            _ => throw new InvalidOperationException(message: $"FloatField reads no {(SdfBlendOp)instruction.Blend}."),
                        });
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: $"FloatField reads no {instruction.Op}.");
            }
        }

        return result;

        static double BoxField((double X, double Y, double Z) point, (double X, double Y, double Z) halfExtents, double round) {
            var (qx, qy, qz) = ((Math.Abs(value: point.X) - (halfExtents.X - round)), (Math.Abs(value: point.Y) - (halfExtents.Y - round)), (Math.Abs(value: point.Z) - (halfExtents.Z - round)));
            var (ox, oy, oz) = (Math.Max(val1: qx, val2: 0.0), Math.Max(val1: qy, val2: 0.0), Math.Max(val1: qz, val2: 0.0));

            return ((Math.Sqrt(d: (((ox * ox) + (oy * oy)) + (oz * oz))) + Math.Min(val1: Math.Max(val1: qx, val2: Math.Max(val1: qy, val2: qz)), val2: 0.0)) - round);
        }
        static double CapsuleField((double X, double Y, double Z) point, (double X, double Y, double Z) endpoint, double radius) {
            var squares = (((endpoint.X * endpoint.X) + (endpoint.Y * endpoint.Y)) + (endpoint.Z * endpoint.Z));
            var h = ((squares > 0.0) ? Math.Clamp(value: ((((point.X * endpoint.X) + (point.Y * endpoint.Y)) + (point.Z * endpoint.Z)) / squares), min: 0.0, max: 1.0) : 0.0);
            var (dx, dy, dz) = ((point.X - (endpoint.X * h)), (point.Y - (endpoint.Y * h)), (point.Z - (endpoint.Z * h)));

            return (Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz))) - radius);
        }
        static double SmoothMinimum(double a, double b, double k) {
            var h = Math.Clamp(value: (0.5 + ((0.5 * (b - a)) / k)), min: 0.0, max: 1.0);

            return ((h <= 0.0) ? b : ((h >= 1.0) ? a : ((a + ((b - a) * (1.0 - h))) - ((k * h) * (1.0 - h)))));
        }
    }

    // One program per op, shape and blend, each placed off the origin, rotated and composed so every rule meets a
    // transformed point.
    private static readonly IReadOnlyDictionary<string, Func<SdfProgram>> Programs = BuildPrograms();

    private static Dictionary<string, Func<SdfProgram>> BuildPrograms() {
        var programs = new Dictionary<string, Func<SdfProgram>>();
        var tilt = Quaternion.Normalize(value: new Quaternion(w: 0.9f, x: 0.2f, y: -0.35f, z: 0.1f));
        Vector2[] hexagon = [new(x: 1f, y: 0f), new(x: 0.5f, y: -0.8f), new(x: -0.5f, y: -0.8f), new(x: -1f, y: 0f), new(x: -0.5f, y: 0.8f), new(x: 0.5f, y: 0.8f)];

        void Shape(string name, Action<SdfProgramBuilder, int> emit) =>
            programs[name] = () => {
                var builder = new SdfProgramBuilder();
                var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

                _ = builder.Translate(offset: new Vector3(x: 0.3f, y: -0.2f, z: 0.4f)).Rotate(rotation: tilt);
                emit(arg1: builder, arg2: material);

                return builder.Build();
            };

        Shape(name: "shape Sphere", emit: (b, m) => b.Sphere(material: m, radius: 1.1f));
        Shape(name: "shape Box", emit: (b, m) => b.Box(halfExtents: new Vector3(x: 1f, y: 0.6f, z: 0.4f), material: m, round: 0.1f));
        Shape(name: "shape ScreenSlab", emit: (b, _) => b.ScreenSlab(halfExtents: new Vector3(x: 1f, y: 0.6f, z: 0.05f), round: 0.02f));
        Shape(name: "shape Capsule", emit: (b, m) => b.Capsule(endpoint: new Vector3(x: 0.5f, y: 1.5f, z: -0.2f), material: m, radius: 0.4f));
        Shape(name: "shape Torus", emit: (b, m) => b.Torus(majorRadius: 1.2f, material: m, minorRadius: 0.3f));
        Shape(name: "shape Cylinder", emit: (b, m) => b.Cylinder(halfHeight: 0.8f, material: m, radius: 0.6f, rounding: 0.05f));
        Shape(name: "shape Plane", emit: (b, m) => b.Plane(material: m, normal: Vector3.Normalize(value: new Vector3(x: 0.2f, y: 1f, z: -0.3f)), offset: 0.25f));
        Shape(name: "shape Vesica", emit: (b, m) => b.Vesica(halfSeparation: 0.5f, material: m, radius: 1f));
        Shape(name: "shape RoundCone", emit: (b, m) => b.RoundCone(height: 1.4f, lowerRadius: 0.6f, material: m, upperRadius: 0.25f));
        Shape(name: "shape Superellipsoid", emit: (b, m) => b.Superellipsoid(exponent: 2f, material: m, radii: new Vector3(x: 1.2f, y: 0.7f, z: 0.9f)));

        // The shipped worlds' exponents (2.05 banks and rocks, 2.1 avatar parts, 2.4 and 3 figures) and the range's ends.
        foreach (var exponent in ((float[])[2.05f, 2.1f, 2.4f, 3f, 4f, 8f])) {
            Shape(name: $"shape Superellipsoid {exponent}", emit: (b, m) => b.Superellipsoid(exponent: exponent, material: m, radii: new Vector3(x: 1.2f, y: 0.7f, z: 0.9f)));
        }

        Shape(name: "shape Sweep", emit: (b, m) => b.Sweep(a: Vector3.Zero, b: Vector3.UnitY, bulge: 0f, c: (2f * Vector3.UnitY), material: m, radiusEnd: 0.2f, radiusStart: 0.3f, strandOffset: 0f, strands: 1, twist: 0f));
        Shape(name: "shape Sweep bulged and twisted", emit: (b, m) => b.Sweep(a: new Vector3(x: -1f, y: 0f, z: 0.2f), b: new Vector3(x: 0.4f, y: 1.6f, z: -0.5f), bulge: 0.15f, c: new Vector3(x: 1.2f, y: 0.3f, z: 0.6f), material: m, radiusEnd: 0.12f, radiusStart: 0.25f, strandOffset: 0.2f, strands: 1, twist: 1.5f));

        // A concave outline with a hole, filled and stroked, at an uneven scale.
        var outline = new SdfPathContour(new Vector2(x: -0.8f, y: -0.8f), [new(new Vector2(x: 0.8f, y: -0.8f)), new(new Vector2(x: 0.8f, y: 0.8f)), new(new Vector2(x: 0f, y: 0.1f)), new(new Vector2(x: -0.8f, y: 0.8f))]);
        var hole = new SdfPathContour(new Vector2(x: -0.3f, y: -0.5f), [new(new Vector2(x: 0.3f, y: -0.5f)), new(new Vector2(x: 0.3f, y: -0.2f)), new(new Vector2(x: -0.3f, y: -0.2f))]);

        Shape(name: "shape Path fill", emit: (b, m) => b.Path(halfDepth: 0.4f, material: m, profile: new SdfPathProfile([outline, hole]), scale: new Vector2(x: 1f, y: 0.7f)));
        Shape(name: "shape Path stroke", emit: (b, m) => b.Path(halfDepth: 0.3f, material: m, profile: new SdfPathProfile([outline], Stroke: new SdfPathStroke(RadiusStart: 0.15f, RadiusEnd: 0.05f)), scale: new Vector2(x: 1f, y: 0.7f)));

        foreach (var lift in Enum.GetValues<SdfLift>()) {
            Shape(name: $"shape RoundedRectangle {lift}", emit: (b, m) => b.RoundedRectangle(cornerRadius: 0.2f, halfHeight: 0.6f, halfWidth: 0.9f, lift: lift, liftAmount: 0.3f, material: m, capChamfer: 0.05f));
            Shape(name: $"shape Ellipse {lift}", emit: (b, m) => b.Ellipse(capChamfer: 0.05f, lift: lift, liftAmount: 0.3f, material: m, semiX: 0.9f, semiY: 0.4f));
            Shape(name: $"shape Trapezoid {lift}", emit: (b, m) => b.Trapezoid(bottomHalfWidth: 0.9f, halfHeight: 0.6f, lift: lift, liftAmount: 0.3f, material: m, topHalfWidth: 0.4f));
            Shape(name: $"shape ChamferedRectangle {lift}", emit: (b, m) => b.ChamferedRectangle(chamfer: 0.15f, halfHeight: 0.6f, halfWidth: 0.9f, lift: lift, liftAmount: 0.3f, material: m));
            Shape(name: $"shape ConvexPolygon {lift}", emit: (b, m) => b.ConvexPolygon(cornerRadius: 0f, lift: lift, liftAmount: 0.3f, material: m, vertices: hexagon));
            Shape(name: $"shape RegularPolygon {lift}", emit: (b, m) => b.RegularPolygon(lift: lift, liftAmount: 0.3f, material: m, radius: 0.8f, rounding: 0.05f, sides: 7));
            Shape(name: $"shape Star {lift}", emit: (b, m) => b.Star(lift: lift, liftAmount: 0.3f, material: m, points: 5, radius: 0.9f, sharpness: 3f));
        }

        foreach (var solid in Enum.GetValues<SdfPolyhedron>()) {
            Shape(name: $"shape Polyhedron {solid}", emit: (b, m) => b.Polyhedron(material: m, radius: 0.8f, rounding: 0.05f, solid: solid));
        }

        Shape(name: "op Scale", emit: (b, m) => b.Scale(scale: new Vector3(x: 1.5f, y: 1.5f, z: 1.5f)).Box(halfExtents: new Vector3(x: 0.5f, y: 0.4f, z: 0.3f), material: m, round: 0f));
        Shape(name: "op Repeat", emit: (b, m) => b.Repeat(spacing: new Vector3(x: 2f, y: 0f, z: 1.5f)).Sphere(material: m, radius: 0.4f));
        Shape(name: "op RepeatLimited", emit: (b, m) => b.RepeatLimited(start: -new Vector3(x: 2f, y: 1f, z: 0f), stop: new Vector3(x: 2f, y: 1f, z: 0f), spacing: new Vector3(x: 1.25f, y: 1f, z: 1f)).Sphere(material: m, radius: 0.3f));
        Shape(name: "op SymmetryPlane", emit: (b, m) => b.SymmetryPlane(normal: Vector3.Normalize(value: new Vector3(x: 1f, y: 0.5f, z: 0f)), offset: 0.2f).Translate(offset: Vector3.UnitX).Sphere(material: m, radius: 0.5f));
        Shape(name: "op Elongate", emit: (b, m) => b.Elongate(extents: new Vector3(x: 0.5f, y: 0f, z: 0.25f)).Sphere(material: m, radius: 0.5f));
        Shape(name: "op Onion", emit: (b, m) => b.Sphere(material: m, radius: 1f).Onion(thickness: 0.1f));
        Shape(name: "op Dilate", emit: (b, m) => b.Box(halfExtents: new Vector3(x: 0.6f, y: 0.6f, z: 0.6f), material: m, round: 0f).Dilate(radius: 0.15f));

        foreach (var mode in Enum.GetValues<SdfCellMode>()) {
            Shape(name: $"op CellDisplace {mode}", emit: (b, m) => b.Sphere(material: m, radius: 1f).CellDisplace(amplitude: 0.1f, frequency: 1.5f, mode: mode, randomness: (0.5f * SdfCellDisplacement.MaxRandomness(mode: mode)), seed: 7u));
        }

        Shape(name: "op PushField PopField", emit: (b, m) => b.Sphere(material: m, radius: 0.7f).PushField(compose: SdfBlendOp.SmoothUnion, smooth: 0.3f).ResetPoint().Translate(offset: Vector3.UnitX).Box(halfExtents: new Vector3(x: 0.4f, y: 0.4f, z: 0.4f), material: m, round: 0f).PopField());

        // The render reading's ops, each over a box the op moves, folds or reliefs.
        Shape(name: "shape Sweep three strands", emit: (b, m) => b.Sweep(a: new Vector3(x: -1f, y: 0f, z: 0.2f), b: new Vector3(x: 0.4f, y: 1.6f, z: -0.5f), bulge: 0.1f, c: new Vector3(x: 1.2f, y: 0.3f, z: 0.6f), material: m, radiusEnd: 0.12f, radiusStart: 0.25f, strandOffset: 0.2f, strands: 3, twist: 1.5f));
        Shape(name: "op AxialProfile", emit: (b, m) => b.AxialProfile(amount: 0.4f, bulge: 0.2f, span: 1.2f, startScale: 0.9f, top: 0.5f).Box(halfExtents: new Vector3(x: 0.4f, y: 0.6f, z: 0.3f), material: m, round: 0f));
        Shape(name: "op RotatePlane", emit: (b, m) => b.TwistY(rate: 1.3f).Box(halfExtents: new Vector3(x: 0.4f, y: 0.8f, z: 0.3f), material: m, round: 0f));
        Shape(name: "op Shear", emit: (b, m) => b.Shear(cubic: -0.2f, driver: SdfAxis.Y, linear: 0.3f, quadratic: 0.5f, target: SdfAxis.X).Box(halfExtents: new Vector3(x: 0.4f, y: 0.8f, z: 0.3f), material: m, round: 0f));
        Shape(name: "op GaussianPush", emit: (b, m) => b.GaussianPush(center: new Vector3(x: 0.2f, y: 0.3f, z: -0.1f), push: new Vector3(x: 0.2f, y: -0.1f, z: 0.15f), radii: new Vector3(x: 0.4f, y: 0.5f, z: 0.3f)).Sphere(material: m, radius: 0.8f));
        Shape(name: "op DomainWarp", emit: (b, m) => b.DomainWarp(amplitude: 0.1f, frequency: new Vector3(x: 2f, y: 3f, z: 4f)).Sphere(material: m, radius: 0.8f));
        Shape(name: "op RepeatPolar", emit: (b, m) => b.RepeatPolar(axis: SdfAxis.Y, count: 6).Translate(offset: new Vector3(x: 0.8f, y: 0f, z: 0f)).Sphere(material: m, radius: 0.3f));
        Shape(name: "op RepeatPolar mirrored", emit: (b, m) => b.RepeatPolar(axis: SdfAxis.Z, count: 5, mirror: true).Translate(offset: new Vector3(x: 0.8f, y: 0.2f, z: 0f)).Sphere(material: m, radius: 0.3f));

        foreach (var group in ((SdfWallpaperGroup[])[SdfWallpaperGroup.Pmm, SdfWallpaperGroup.P4M, SdfWallpaperGroup.P3M1, SdfWallpaperGroup.P6M])) {
            var limit = ((group >= SdfWallpaperGroup.P3) ? new Vector2(value: SdfWallpaperFold.UnboundedLimit) : new Vector2(x: 2f, y: 2f));

            Shape(name: $"op WallpaperFold {group}", emit: (b, m) => b.WallpaperFold(cell: new Vector2(x: 1.2f, y: 1.2f), group: group, limit: limit).Translate(offset: new Vector3(x: 0.2f, y: 0f, z: 0.15f)).Sphere(material: m, radius: 0.25f));
        }

        Shape(name: "op LogSphere", emit: (b, m) => b.LogSphere(shellRatio: 2.5f, twist: 0.3f).Translate(offset: new Vector3(x: 1.2f, y: 0f, z: 0f)).Sphere(material: m, radius: 0.3f));

        foreach (var flavor in Enum.GetValues<SdfNoiseFlavor>()) {
            Shape(name: $"op CellJitter {flavor}", emit: (b, m) => b.CellJitter(flavor: flavor, jitter: 0.3f, seed: 5u, spacing: new Vector3(x: 1.5f, y: 1.5f, z: 1.5f)).Sphere(material: m, radius: 0.4f));
        }

        Shape(name: "op CellJitter tumbled", emit: (b, m) => b.CellJitter(jitter: 0.3f, seed: 9u, spacing: new Vector3(x: 1.5f, y: 1.5f, z: 1.5f), tumble: 0.7f).Box(halfExtents: new Vector3(x: 0.4f, y: 0.3f, z: 0.2f), material: m, round: 0f));
        Shape(name: "op LaneErode", emit: (b, m) => b.LaneErode(from: -1f, lane: 0, noiseScale: 3f, reach: 0.4f, to: 1f).Sphere(material: m, radius: 0.8f));
        Shape(name: "op LaneErode skipped", emit: (b, m) => b.LaneErode(from: -2f, lane: 1, noiseScale: 3f, reach: 0.4f, to: -1f).Sphere(material: m, radius: 0.8f).ResetPoint().Box(halfExtents: new Vector3(x: 0.4f, y: 0.4f, z: 0.4f), material: m, round: 0f));
        Shape(name: "op Displace", emit: (b, m) => b.Sphere(material: m, radius: 0.8f).Displace(amplitude: 0.1f, frequency: new Vector3(x: 5f, y: 6f, z: 7f)));
        Shape(name: "op NoiseDisplace", emit: (b, m) => b.Sphere(material: m, radius: 0.8f).NoiseDisplace(amplitude: 0.1f, frequency: 2f, octaves: 3, seed: 4u));
        Shape(name: "op NoiseDisplace terrain", emit: (b, m) => b.Translate(offset: new Vector3(x: 0f, y: -1f, z: 0f)).Scale(scale: new Vector3(value: 0.8f)).Rotate(rotation: Quaternion.CreateFromYawPitchRoll(yaw: 0.7f, pitch: 0f, roll: 0f))
            .Sphere(material: m, radius: 2f).NoiseDisplace(amplitude: 1.5f, frequency: 0.9f, octaves: 6, seed: 11u));
        // A relief under a mask whose band crosses the sphere's surface, so boxes meet every weight from inside to outside.
        Shape(name: "op ReliefRow", emit: (b, m) => b.PushField().Sphere(material: m, radius: 1.1f)
            .ResetPoint().NoiseDisplace(amplitude: 0.2f, frequency: 2f, octaves: 3, seed: 5u, masks: [new SdfReliefMask(band: SdfReliefBand.Of(inside: 0.2f, start: -0.1f, width: 0.4f), regions: [
                SdfReliefRegion.Lower(position: new Vector3(x: 0.3f, y: 0.5f, z: 0f), rotation: Quaternion.Identity, scale: new Vector3(value: 0.5f), type: SdfSolidPrimitive.Sphere),
                SdfReliefRegion.Lower(position: new Vector3(x: -0.4f, y: 0.2f, z: 0.1f), rotation: Quaternion.CreateFromYawPitchRoll(yaw: 0.4f, pitch: 0.3f, roll: 0.2f), scale: new Vector3(x: 0.3f, y: 0.2f, z: 0.25f), type: SdfSolidPrimitive.Box),
                SdfReliefRegion.Lower(position: new Vector3(x: 0f, y: -0.6f, z: 0.2f), rotation: Quaternion.CreateFromYawPitchRoll(yaw: 0.1f, pitch: 0.9f, roll: 0f), scale: new Vector3(x: 0.2f, y: 0.6f, z: 0.2f), type: SdfSolidPrimitive.Capsule),
            ])]).PopField());
        // A plane region ("no relief below this height"), whose box rule must agree with its point rule.
        Shape(name: "op ReliefRow plane", emit: (b, m) => b.PushField().Sphere(material: m, radius: 1.1f)
            .ResetPoint().NoiseDisplace(amplitude: 0.2f, frequency: 2f, octaves: 3, seed: 5u, masks: [new SdfReliefMask(band: SdfReliefBand.Of(start: 0f, width: 0.3f), regions: [
                SdfReliefRegion.Lower(position: new Vector3(x: 0f, y: -0.2f, z: 0f), rotation: Quaternion.CreateFromYawPitchRoll(yaw: 0f, pitch: 0.2f, roll: 0f), scale: Vector3.One, type: SdfSolidPrimitive.Plane),
            ])]).PopField());
        Shape(name: "op NoiseDisplace rough", emit: (b, m) => b.Plane(material: m, normal: Vector3.UnitY, offset: 0f).NoiseDisplace(amplitude: 0.6f, frequency: 3.3f, gain: 0.9f, lacunarity: 2.7f, octaves: 8, seed: 0xFFFFFFF0u));

        // Runs of smooth unions on one accumulator, whose operands crowd within a radius of each other so each blend
        // sinks the answer: alone, broken by carves and intersections, and inside a scope.
        Shape(name: "chain SmoothUnion", emit: (b, m) => SmoothChain(builder: b, carve: false, material: m));
        Shape(name: "chain SmoothUnion carved", emit: (b, m) => SmoothChain(builder: b, carve: true, material: m));
        Shape(name: "chain SmoothUnion scoped", emit: (b, m) => SmoothChain(builder: b.PushField(compose: SdfBlendOp.SmoothUnion, smooth: 0.2f), carve: true, material: m).PopField());
        Shape(name: "chain CubicSmoothUnion carved", emit: (b, m) => SmoothChain(builder: b, carve: true, material: m, kind: SdfSmoothKind.Cubic));
        Shape(name: "chain CubicSmoothUnion scoped", emit: (b, m) => SmoothChain(builder: b.PushField(compose: SdfBlendOp.CubicSmoothUnion, smooth: 0.2f), carve: true, material: m, kind: SdfSmoothKind.Cubic).PopField());

        Shape(name: "chain CircularSmoothUnion carved", emit: (b, m) => SmoothChain(builder: b, carve: true, material: m, kind: SdfSmoothKind.Circular));

        // Every blend, each joining a torus to a sphere it overlaps, at a shape or, for one that reads a pop's operand,
        // at its scope's pop.
        foreach (var blend in Enum.GetValues<SdfBlendOp>()) {
            Shape(name: $"blend {blend}", emit: (b, m) => {
                _ = b.Sphere(material: m, radius: 0.9f);

                switch (SdfFieldBlends.OperandOf(value: blend)) {
                    case SdfBlendOperand.Weight:
                        _ = b.PushFieldMorph(from: -1f, laneIndex: 0, to: 1f).ResetPoint().Translate(offset: new Vector3(x: 0.7f, y: 0f, z: 0f)).Torus(majorRadius: 0.8f, material: m, minorRadius: 0.2f).PopField();
                        break;
                    case SdfBlendOperand.Steps:
                        _ = b.PushFieldStairs(radius: 0.4f, steps: 3, role: SdfFieldBlends.RoleOf(value: blend)).ResetPoint().Translate(offset: new Vector3(x: 0.7f, y: 0f, z: 0f)).Torus(majorRadius: 0.8f, material: m, minorRadius: 0.2f).PopField();
                        break;
                    default:
                        _ = b.ResetPoint().Translate(offset: new Vector3(x: 0.7f, y: 0f, z: 0f)).Torus(blend: blend, majorRadius: 0.8f, material: m, minorRadius: 0.2f, smooth: 0.3f);
                        break;
                }
            });
        }

        return programs;
    }
    private static IEnumerable<FixedVector3> PointsInside(FixedVector3 lower, FixedVector3 upper, Random random, int interior) {
        for (var corner = 0; (corner < 8); corner++) {
            yield return new FixedVector3(
                X: (((corner & 1) == 0) ? lower.X : upper.X),
                Y: (((corner & 2) == 0) ? lower.Y : upper.Y),
                Z: (((corner & 4) == 0) ? lower.Z : upper.Z)
            );
        }

        for (var index = 0; (index < interior); index++) {
            yield return new FixedVector3(
                X: Between(lower: lower.X, random: random, upper: upper.X),
                Y: Between(lower: lower.Y, random: random, upper: upper.Y),
                Z: Between(lower: lower.Z, random: random, upper: upper.Z)
            );
        }
    }
    private static FixedQ4816 Between(FixedQ4816 lower, FixedQ4816 upper, Random random) =>
        FixedQ4816.FromRawBits(value: (lower.Value + random.NextInt64(minValue: 0L, maxValue: ((upper.Value - lower.Value) + 1L))));
    // Sixteen flat superellipsoids a few centimetres apart, each smooth-unioned onto the one accumulator; carved, a small
    // sphere is subtracted after the fifth and a wide one smoothly intersected after the tenth.
    private static SdfProgramBuilder SmoothChain(SdfProgramBuilder builder, int material, bool carve, Vector3 origin = default, SdfSmoothKind kind = SdfSmoothKind.Quadratic) {
        for (var index = 0; (index < 16); index++) {
            var angle = (index * 0.4f);

            _ = builder.ResetPoint()
                .Translate(offset: (origin + new Vector3(x: (0.12f * MathF.Cos(x: angle)), y: (0.02f * index), z: (0.12f * MathF.Sin(x: angle)))))
                .Superellipsoid(blend: SdfFieldBlends.WithSmoothKind(value: SdfBlendOp.SmoothUnion, kind: kind), exponent: 2.05f, material: material, radii: new Vector3(x: 1.2f, y: 0.3f, z: 1f), smooth: (0.2f + (0.02f * index)));

            if (carve && (index == 5)) {
                _ = builder.ResetPoint().Translate(offset: new Vector3(x: 0.9f, y: 0f, z: 0f)).Sphere(blend: SdfBlendOp.Subtraction, material: material, radius: 0.3f);
            }

            if (carve && (index == 10)) {
                _ = builder.ResetPoint().Sphere(blend: SdfFieldBlends.WithSmoothKind(value: SdfBlendOp.SmoothIntersection, kind: kind), material: material, radius: 2.5f, smooth: 0.3f);
            }
        }

        return builder;
    }
    private static FixedVector3 Fixed(Vector3 value) =>
        new(
            X: FixedQ4816.FromDouble(value: value.X),
            Y: FixedQ4816.FromDouble(value: value.Y),
            Z: FixedQ4816.FromDouble(value: value.Z)
        );
    private static float NextSigned(Random random, float scale) =>
        (((((float)random.NextDouble()) * 2f) - 1f) * scale);
    // A seed fixed by the case's name, so a case's boxes never depend on which other cases ran.
    private static int StableSeed(string name) {
        var hash = 17;

        foreach (var character in name) {
            hash = unchecked(((hash * 31) + character));
        }

        return hash;
    }
}
