namespace Puck.Maths;

/// <summary>One face plane of a canonical convex polyhedron at unit circumradius, plus the slice in its solid's eroded
/// vertex orbit giving the counter-clockwise vertices around that face.</summary>
/// <param name="Normal">The unit outward face normal in fixed point.</param>
/// <param name="Offset">The face plane offset from the origin at unit circumradius, in fixed point.</param>
/// <param name="NormalX">The outward normal's X component in double precision.</param>
/// <param name="NormalY">The outward normal's Y component in double precision.</param>
/// <param name="NormalZ">The outward normal's Z component in double precision.</param>
/// <param name="OffsetDouble">The face plane offset at unit circumradius in double precision.</param>
/// <param name="VertexStart">Start index into the solid's flat face-vertex index array.</param>
/// <param name="VertexCount">Number of eroded vertices lying on this face.</param>
public readonly record struct FixedPolyhedronFace(
    FixedVector3 Normal,
    FixedQ4816 Offset,
    double NormalX,
    double NormalY,
    double NormalZ,
    double OffsetDouble,
    int VertexStart,
    int VertexCount
);

/// <summary>One vertex of a convex polyhedron's eroded orbit at unit circumradius: at circumradius <c>R</c> and corner
/// rounding <c>r</c> (positive and below the solid's inradius), the eroded vertex lies at
/// <c>UnitVertex * R - ErosionDirection * r</c>.</summary>
/// <param name="UnitVertex">The unit-circumradius sharp vertex position.</param>
/// <param name="ErosionDirection">The per-unit-rounding inward shift along the eroded chamber solution.</param>
public readonly record struct FixedPolyhedronErodedVertex(FixedVector3 UnitVertex, FixedVector3 ErosionDirection);

/// <summary>Single-source geometry, reflection-chamber tables, face planes, eroded vertex orbits, inradius, volume
/// coefficients and isotropic inertia coefficients for all twelve <c>SdfPolyhedron</c> convex solids (ordinals
/// <c>0..11</c>), precomputed once in double precision at unit circumradius.</summary>
public static class FixedPolyhedra {
    /// <summary>Number of defined convex polyhedra (wire ordinals <c>0..11</c>).</summary>
    public const int Count = 12;

    /// <summary>The Coxeter [3, 3] tetrahedral reflection group constant.</summary>
    public const int GroupTetrahedral = 3;
    /// <summary>The Coxeter [4, 3] octahedral reflection group constant.</summary>
    public const int GroupOctahedral = 4;
    /// <summary>The Coxeter [5, 3] icosahedral reflection group constant.</summary>
    public const int GroupIcosahedral = 5;

    private const double Golden = 1.6180339887498949;
    private const double RootHalf = 0.7071067811865476;
    private const double RootThird = 0.57735026918962576;
    private const double GoldenHalf = 0.80901699437494742;

    private static readonly double[][] TetrahedralChamber = [
        [RootHalf, -RootHalf, 0.0], [0.0, RootHalf, -RootHalf], [0.0, RootHalf, RootHalf],
        [1.0, 0.0, 0.0], [RootThird, RootThird, -RootThird], [RootThird, RootThird, RootThird],
    ];
    private static readonly double[][] OctahedralChamber = [
        [RootHalf, -RootHalf, 0.0], [0.0, RootHalf, -RootHalf], [0.0, 0.0, 1.0],
        [1.0, 0.0, 0.0], [RootHalf, RootHalf, 0.0], [RootThird, RootThird, RootThird],
    ];
    private static readonly double[][] IcosahedralChamber = [
        [1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [-0.5, -GoldenHalf, 0.30901699437494742],
        [0.52573111211913361, 0.0, 0.85065080835203993], [0.0, 0.35682208977308993, 0.93417235896271570], [0.0, 0.0, 1.0],
    ];

    private sealed class ErodedPiece {
        public required double MinRoundingRatio;
        public required double MaxRoundingRatio;
        public required FixedQ4816 MaxRoundingRatioFixed;
        public required FixedPolyhedronErodedVertex[] ErodedOrbit;
        public required FixedPolyhedronFace[] Faces;
        public required int[] FaceErodedVertices;
    }

    private sealed class SolidTable {
        public required int Group;
        public required double[][] Chamber;
        public required double[] Generator;
        public required double[][] UnitVerticesDouble;
        public required FixedVector3[] UnitVertices;
        public required FixedPolyhedronFace[] Faces;
        public required ErodedPiece[] Pieces;
        public required double Inradius;
        public required FixedQ4816 InradiusFixed;
        public required double VolumeCoefficient;
        public required double InertiaCoefficient;
    }

    private static readonly SolidTable[] Tables = BuildTables();

    /// <summary>Returns the Coxeter reflection group (<see cref="GroupTetrahedral"/>, <see cref="GroupOctahedral"/>, or
    /// <see cref="GroupIcosahedral"/>) for <paramref name="solid"/>.</summary>
    public static int GroupOf(int solid) => Table(solid: solid).Group;
    private static double[][] Chamber(int group) => group switch {
        GroupTetrahedral => TetrahedralChamber,
        GroupOctahedral => OctahedralChamber,
        GroupIcosahedral => IcosahedralChamber,
        _ => throw new ArgumentOutOfRangeException(actualValue: group, message: "The reflection group is not defined.", paramName: nameof(group)),
    };
    /// <summary>Returns the unit generator direction in the chamber for <paramref name="solid"/>.</summary>
    public static double[] GeneratorDirection(int solid) => Table(solid: solid).Generator;
    /// <summary>Returns the distance from the centre of a solid of unit circumradius to its nearest face.</summary>
    public static double Inradius(int solid) => Table(solid: solid).Inradius;
    /// <summary>Returns <see cref="Inradius(int)"/> quantized once to <see cref="FixedQ4816"/>.</summary>
    public static FixedQ4816 InradiusFixed(int solid) => Table(solid: solid).InradiusFixed;
    /// <summary>Returns the dimensionless volume coefficient <c>c</c> where <c>V = c · R³</c> for a sharp solid of
    /// circumradius <c>R</c>.</summary>
    public static double VolumeCoefficient(int solid) => Table(solid: solid).VolumeCoefficient;
    /// <summary>Returns the dimensionless isotropic inertia coefficient <c>k</c> where <c>I = k · m · R²</c> about any
    /// axis through the centre for a uniform sharp solid of circumradius <c>R</c>.</summary>
    public static double InertiaCoefficient(int solid) => Table(solid: solid).InertiaCoefficient;
    /// <summary>Returns the unit-circumradius vertices in double precision.</summary>
    public static double[][] UnitVerticesDouble(int solid) => Table(solid: solid).UnitVerticesDouble;
    /// <summary>Returns the unit-circumradius vertices in fixed point.</summary>
    public static ReadOnlySpan<FixedVector3> UnitVertices(int solid) => Table(solid: solid).UnitVertices;
    /// <summary>Returns the precomputed eroded vertex orbit table for <paramref name="solid"/> and
    /// <paramref name="piece"/>.</summary>
    public static ReadOnlySpan<FixedPolyhedronErodedVertex> ErodedOrbit(int solid, int piece = 0) =>
        Table(solid: solid).Pieces[piece].ErodedOrbit;
    /// <summary>Returns the number of piecewise-linear eroded regimes over <c>[0, Inradius]</c> for
    /// <paramref name="solid"/>.</summary>
    public static int PieceCount(int solid) => Table(solid: solid).Pieces.Length;
    /// <summary>Selects the active piecewise-linear eroded regime for <paramref name="solid"/> at
    /// <paramref name="radius"/> and <paramref name="rounding"/>.</summary>
    public static int SelectPiece(int solid, FixedQ4816 radius, FixedQ4816 rounding) {
        var pieces = Table(solid: solid).Pieces;

        if ((pieces.Length == 1) || (radius <= FixedQ4816.Zero) || (rounding <= FixedQ4816.Zero)) {
            return 0;
        }

        for (var i = 0; (i < (pieces.Length - 1)); i++) {
            if ((((Int128)rounding.Value) << FixedQ4816.FractionBitCount) <=
                (((Int128)pieces[i].MaxRoundingRatioFixed.Value) * radius.Value)) {
                return i;
            }
        }
        return (pieces.Length - 1);
    }
    /// <summary>Returns the precomputed sharp unit-circumradius faces for <paramref name="solid"/>.</summary>
    public static ReadOnlySpan<FixedPolyhedronFace> Faces(int solid) => Table(solid: solid).Faces;
    /// <summary>Returns the active faces for <paramref name="solid"/> in eroded regime <paramref name="piece"/>.</summary>
    public static ReadOnlySpan<FixedPolyhedronFace> PieceFaces(int solid, int piece) =>
        Table(solid: solid).Pieces[piece].Faces;

    /// <summary>Returns whether a point lies inside the chamber of <paramref name="group"/> within
    /// <paramref name="tolerance"/>.</summary>
    public static bool InChamber(int group, double x, double y, double z, double tolerance) {
        var chamber = Chamber(group: group);
        var p = new[] { x, y, z };

        return ((Dot(left: chamber[0], right: p) >= -tolerance)
            && (Dot(left: chamber[1], right: p) >= -tolerance)
            && (Dot(left: chamber[2], right: p) >= -tolerance));
    }

    /// <summary>Computes the chamber vertex of <paramref name="solid"/> at circumradius <paramref name="radius"/> eroded
    /// by <paramref name="rounding"/> in double precision.</summary>
    public static double[] ErodedChamberVertex(int solid, double radius, double rounding) {
        var table = Table(solid: solid);
        var chamber = table.Chamber;
        var direction = table.Generator;
        var vertex = new[] { (direction[0] * radius), (direction[1] * radius), (direction[2] * radius) };

        if (rounding <= 0.0) { return vertex; }

        // The six planes: the walls (n·x ≥ 0) and the faces moved in (n·x ≤ n·vertex − rounding).
        var limits = new double[6];

        for (var face = 3; (face < 6); face++) {
            limits[face] = (Dot(left: chamber[face], right: vertex) - rounding);
        }

        var tolerance = (1e-9 * Math.Max(val1: 1.0, val2: radius));
        var best = vertex;
        var bestScore = double.NegativeInfinity;

        for (var a = 0; (a < 6); a++) {
            for (var b = (a + 1); (b < 6); b++) {
                for (var c = (b + 1); (c < 6); c++) {
                    if (Solve(first: chamber[a], firstLimit: limits[a], second: chamber[b], secondLimit: limits[b], third: chamber[c], thirdLimit: limits[c]) is not { } corner) { continue; }

                    var feasible = true;
                    var score = 0.0;

                    for (var plane = 0; (plane < 6); plane++) {
                        var along = Dot(left: chamber[plane], right: corner);

                        feasible &= ((plane < 3) ? (along >= -tolerance) : (along <= (limits[plane] + tolerance)));
                        score += ((plane < 3) ? 0.0 : along);
                    }
                    if (feasible && (score > bestScore)) { (best, bestScore) = (corner, score); }
                }
            }
        }
        return best;
    }

    /// <summary>Returns every vertex of <paramref name="solid"/> at circumradius <paramref name="radius"/> eroded by
    /// <paramref name="rounding"/> as the reflection-group orbit of <see cref="ErodedChamberVertex"/>.</summary>
    public static double[][] Vertices(int solid, double radius, double rounding) {
        var chamber = Table(solid: solid).Chamber;
        var vertices = new List<double[]> { ErodedChamberVertex(solid: solid, radius: radius, rounding: rounding) };
        var seen = new HashSet<(long X, long Y, long Z)> { Key(point: vertices[0], radius: radius) };

        // The group is generated by the reflections in its chamber's three walls: reflect every vertex found in each
        // until no new one appears.
        for (var next = 0; (next < vertices.Count); next++) {
            for (var wall = 0; (wall < 3); wall++) {
                var image = Reflect(point: vertices[next], wallNormal: chamber[wall]);

                if (seen.Add(item: Key(point: image, radius: radius))) { vertices.Add(item: image); }
            }
        }
        return [.. vertices];

        // A point's identity to a millionth of the radius, far under any two vertices' spacing.
        static (long X, long Y, long Z) Key(double[] point, double radius) {
            var unit = (Math.Max(val1: radius, val2: double.Epsilon) * 1e-6);

            return ((long)Math.Round(a: (point[0] / unit)), (long)Math.Round(a: (point[1] / unit)), (long)Math.Round(a: (point[2] / unit)));
        }
    }

    /// <summary>Returns the fixed-point position of eroded orbit vertex <paramref name="erodedIndex"/> in regime
    /// <paramref name="piece"/> at <paramref name="radius"/> and <paramref name="rounding"/>.</summary>
    public static FixedVector3 ErodedVertex(int solid, int piece, int erodedIndex, FixedQ4816 radius, FixedQ4816 rounding) {
        var table = Table(solid: solid);
        var effectiveRounding = ClampRounding(inradiusFixed: table.InradiusFixed, radius: radius, rounding: rounding);
        var entry = table.Pieces[piece].ErodedOrbit[erodedIndex];

        return ((entry.UnitVertex * radius) - (entry.ErosionDirection * effectiveRounding));
    }

    /// <summary>Returns the eroded orbit vertex of <paramref name="solid"/> maximizing its exact dot product with
    /// <paramref name="direction"/> at <paramref name="radius"/> and <paramref name="rounding"/>.</summary>
    public static FixedVector3 SupportErodedVertex(int solid, FixedVector3 direction, FixedQ4816 radius, FixedQ4816 rounding) {
        var table = Table(solid: solid);
        var effectiveRounding = ClampRounding(inradiusFixed: table.InradiusFixed, radius: radius, rounding: rounding);
        var piece = SelectPiece(solid: solid, radius: radius, rounding: effectiveRounding);
        var orbit = table.Pieces[piece].ErodedOrbit;
        var best = FixedVector3.Zero;
        var bestDot = Int128.MinValue;
        var hasBest = false;

        for (var index = 0; (index < orbit.Length); index++) {
            var candidate = ((orbit[index].UnitVertex * radius) - (orbit[index].ErosionDirection * effectiveRounding));
            var dot = (((((Int128)candidate.X.Value) * direction.X.Value) +
                        (((Int128)candidate.Y.Value) * direction.Y.Value)) +
                       (((Int128)candidate.Z.Value) * direction.Z.Value));

            if (!hasBest || (dot > bestDot)) {
                best = candidate;
                bestDot = dot;
                hasBest = true;
            }
        }
        return best;
    }

    /// <summary>Returns the face of <paramref name="solid"/> in eroded regime <paramref name="piece"/> whose outward
    /// normal has the greatest exact dot product with <paramref name="direction"/>.</summary>
    public static FixedPolyhedronFace BestFace(int solid, int piece, FixedVector3 direction) {
        var faces = Table(solid: solid).Pieces[piece].Faces;
        var bestIndex = 0;
        var bestDot = Int128.MinValue;

        for (var index = 0; (index < faces.Length); index++) {
            var n = faces[index].Normal;
            var dot = (((((Int128)n.X.Value) * direction.X.Value) +
                        (((Int128)n.Y.Value) * direction.Y.Value)) +
                       (((Int128)n.Z.Value) * direction.Z.Value));

            if ((index == 0) || (dot > bestDot)) {
                bestIndex = index;
                bestDot = dot;
            }
        }
        return faces[bestIndex];
    }

    /// <summary>Returns the eroded-orbit vertex indices around <paramref name="face"/> in regime
    /// <paramref name="piece"/> in counter-clockwise order as viewed from outside the solid.</summary>
    public static ReadOnlySpan<int> FaceVertexIndices(int solid, int piece, in FixedPolyhedronFace face) =>
        Table(solid: solid).Pieces[piece].FaceErodedVertices.AsSpan(start: face.VertexStart, length: face.VertexCount);

    private static FixedQ4816 ClampRounding(FixedQ4816 inradiusFixed, FixedQ4816 radius, FixedQ4816 rounding) =>
        FixedQ4816.Min(x: FixedQ4816.Max(x: rounding, y: FixedQ4816.Zero), y: (radius * inradiusFixed));

    private static SolidTable Table(int solid) => ((((uint)solid) < Count)
        ? Tables[solid]
        : throw new ArgumentOutOfRangeException(actualValue: solid, message: "The polyhedron is not defined.", paramName: nameof(solid)));

    private static SolidTable[] BuildTables() {
        var tables = new SolidTable[Count];

        for (var solid = 0; (solid < Count); solid++) {
            tables[solid] = BuildTable(solid: solid);
        }
        return tables;
    }

    private static SolidTable BuildTable(int solid) {
        var group = RawGroupOf(solid: solid);
        var chamber = Chamber(group: group);
        var generator = Normalize(value: RawGenerator(solid: solid));
        var inradius = Math.Min(
            val1: Dot(left: chamber[3], right: generator),
            val2: Math.Min(val1: Dot(left: chamber[4], right: generator), val2: Dot(left: chamber[5], right: generator))
        );

        var unitVertsDouble = GenerateOrbit(chamber: chamber, seed: generator);
        var unitVertsFixed = new FixedVector3[unitVertsDouble.Length];

        for (var i = 0; (i < unitVertsDouble.Length); i++) {
            unitVertsFixed[i] = ToFixed(value: unitVertsDouble[i]);
        }

        // Sharp faces: keep every chamber face normal that carries a 2D facet (>= 3 sharp vertices) for mass/inertia.
        var sharpFaceNormals = new List<(double[] Normal, double Offset)>();
        var seenSharpFaces = new HashSet<(long, long, long)>();

        for (var slot = 3; (slot < 6); slot++) {
            var seedNormal = chamber[slot];
            var offset = Dot(left: seedNormal, right: generator);
            var onFace = 0;

            for (var v = 0; (v < unitVertsDouble.Length); v++) {
                if (Dot(left: seedNormal, right: unitVertsDouble[v]) >= (offset - 1e-6)) {
                    onFace++;
                }
            }

            if (onFace < 3) {
                continue;
            }

            foreach (var normal in GenerateOrbit(chamber: chamber, seed: seedNormal)) {
                if (seenSharpFaces.Add(item: OrbitKey(point: normal))) {
                    sharpFaceNormals.Add(item: (normal, offset));
                }
            }
        }

        var sharpFaces = new FixedPolyhedronFace[sharpFaceNormals.Count];
        var volume = 0.0;
        var inertiaTraceThird = 0.0;

        for (var f = 0; (f < sharpFaceNormals.Count); f++) {
            var (normal, offset) = sharpFaceNormals[f];
            BuildFaceBasis(normal: normal, tangent1: out var t1, tangent2: out var t2);

            var sharpIndices = CollectAndSortFaceVertices(
                normal: normal,
                offset: offset,
                pointOf: index => unitVertsDouble[index],
                tangent1: t1,
                tangent2: t2,
                tolerance: 1e-6,
                vertexCount: unitVertsDouble.Length
            );

            var p0 = unitVertsDouble[sharpIndices[0]];

            for (var j = 1; (j < (sharpIndices.Count - 1)); j++) {
                var p1 = unitVertsDouble[sharpIndices[j]];
                var p2 = unitVertsDouble[sharpIndices[j + 1]];
                var tetVolume = (Dot(left: p0, right: Cross(left: p1, right: p2)) / 6.0);

                volume += tetVolume;
                inertiaTraceThird += ((tetVolume / 15.0) * (
                    Dot(left: p0, right: p0) + Dot(left: p1, right: p1) + Dot(left: p2, right: p2) +
                    Dot(left: p0, right: p1) + Dot(left: p0, right: p2) + Dot(left: p1, right: p2)
                ));
            }

            sharpFaces[f] = new FixedPolyhedronFace(
                Normal: ToFixed(value: normal),
                NormalX: normal[0],
                NormalY: normal[1],
                NormalZ: normal[2],
                Offset: FixedQ4816.FromDouble(value: offset),
                OffsetDouble: offset,
                VertexCount: sharpIndices.Count,
                VertexStart: 0
            );
        }

        // Exact piecewise-linear decomposition of ErodedChamberVertex(solid, 1.0, t) over t in [0, inradius].
        var d = new double[6];
        var e = new double[] { 0.0, 0.0, 0.0, 1.0, 1.0, 1.0 };

        for (var face = 3; (face < 6); face++) {
            d[face] = Dot(left: chamber[face], right: generator);
        }

        var candidates = new List<(double Lo, double Hi, int A, int B, int C, double[] P, double[] Q, double S0, double S1)>();

        for (var a = 0; (a < 6); a++) {
            for (var b = (a + 1); (b < 6); b++) {
                for (var c = (b + 1); (c < 6); c++) {
                    if (Solve(first: chamber[a], firstLimit: d[a], second: chamber[b], secondLimit: d[b], third: chamber[c], thirdLimit: d[c]) is not { } p ||
                        Solve(first: chamber[a], firstLimit: e[a], second: chamber[b], secondLimit: e[b], third: chamber[c], thirdLimit: e[c]) is not { } q) {
                        continue;
                    }

                    var lo = 0.0;
                    var hi = inradius;
                    var feasible = true;

                    for (var k = 0; (k < 6); k++) {
                        double coefA;
                        double coefB;

                        if (k < 3) {
                            coefA = Dot(left: chamber[k], right: p);
                            coefB = -Dot(left: chamber[k], right: q);
                        }
                        else {
                            coefA = (d[k] - Dot(left: chamber[k], right: p));
                            coefB = (Dot(left: chamber[k], right: q) - 1.0);
                        }

                        if (Math.Abs(value: coefB) < 1e-12) {
                            if (coefA < -1e-9) {
                                feasible = false;
                                break;
                            }
                        }
                        else if (coefB > 0.0) {
                            lo = Math.Max(val1: lo, val2: (-coefA / coefB));
                        }
                        else {
                            hi = Math.Min(val1: hi, val2: (-coefA / coefB));
                        }
                    }

                    if (!feasible || (hi <= (lo + 1e-9))) {
                        continue;
                    }

                    var s0 = (Dot(left: chamber[3], right: p) + Dot(left: chamber[4], right: p) + Dot(left: chamber[5], right: p));
                    var s1 = (Dot(left: chamber[3], right: q) + Dot(left: chamber[4], right: q) + Dot(left: chamber[5], right: q));

                    candidates.Add(item: (lo, hi, a, b, c, p, q, s0, s1));
                }
            }
        }

        var breaks = new List<double> { 0.0, inradius };

        foreach (var cand in candidates) {
            breaks.Add(item: Math.Clamp(value: cand.Lo, min: 0.0, max: inradius));
            breaks.Add(item: Math.Clamp(value: cand.Hi, min: 0.0, max: inradius));
        }

        for (var i = 0; (i < candidates.Count); i++) {
            for (var j = (i + 1); (j < candidates.Count); j++) {
                var ds1 = (candidates[i].S1 - candidates[j].S1);

                if (Math.Abs(value: ds1) > 1e-12) {
                    var t = ((candidates[i].S0 - candidates[j].S0) / ds1);

                    if ((t > 0.0) && (t < inradius)) {
                        breaks.Add(item: t);
                    }
                }
            }
        }

        breaks.Sort();

        var merged = new List<(double Lo, double Hi, int A, int B, int C, double[] P, double[] Q)>();

        for (var idx = 0; (idx < (breaks.Count - 1)); idx++) {
            var u = breaks[idx];
            var v = breaks[idx + 1];

            if ((v - u) < 1e-9) {
                continue;
            }

            var mid = (0.5 * (u + v));
            var bestIndex = -1;
            var bestScore = double.NegativeInfinity;

            for (var cIdx = 0; (cIdx < candidates.Count); cIdx++) {
                var cand = candidates[cIdx];

                if ((cand.Lo <= (mid + 1e-9)) && (cand.Hi >= (mid - 1e-9))) {
                    var score = (cand.S0 - (mid * cand.S1));

                    if ((bestIndex < 0) || (score > bestScore)) {
                        bestIndex = cIdx;
                        bestScore = score;
                    }
                }
            }

            var chosen = candidates[bestIndex];

            if ((merged.Count > 0) &&
                (merged[^1].A == chosen.A) && (merged[^1].B == chosen.B) && (merged[^1].C == chosen.C)) {
                var prev = merged[^1];
                merged[^1] = (prev.Lo, v, prev.A, prev.B, prev.C, prev.P, prev.Q);
            }
            else {
                merged.Add(item: (u, v, chosen.A, chosen.B, chosen.C, chosen.P, chosen.Q));
            }
        }

        var pieces = new ErodedPiece[merged.Count];

        for (var pIdx = 0; (pIdx < merged.Count); pIdx++) {
            var pieceDef = merged[pIdx];
            var tMid = (0.5 * (pieceDef.Lo + pieceDef.Hi));
            var sampleMid = new[] {
                (pieceDef.P[0] - (tMid * pieceDef.Q[0])),
                (pieceDef.P[1] - (tMid * pieceDef.Q[1])),
                (pieceDef.P[2] - (tMid * pieceDef.Q[2])),
            };

            var erodedOrbitList = new List<(double[] Vertex, double[] Erosion, double[] Sample)> {
                (pieceDef.P, pieceDef.Q, sampleMid),
            };
            var seenEroded = new HashSet<(long, long, long)> { OrbitKey(point: sampleMid) };

            for (var next = 0; (next < erodedOrbitList.Count); next++) {
                var current = erodedOrbitList[next];

                for (var wall = 0; (wall < 3); wall++) {
                    var w = chamber[wall];
                    var nextV = Reflect(point: current.Vertex, wallNormal: w);
                    var nextU = Reflect(point: current.Erosion, wallNormal: w);
                    var nextSample = Reflect(point: current.Sample, wallNormal: w);

                    if (seenEroded.Add(item: OrbitKey(point: nextSample))) {
                        erodedOrbitList.Add(item: (nextV, nextU, nextSample));
                    }
                }
            }

            var erodedOrbit = new FixedPolyhedronErodedVertex[erodedOrbitList.Count];

            for (var i = 0; (i < erodedOrbitList.Count); i++) {
                erodedOrbit[i] = new FixedPolyhedronErodedVertex(
                    ErosionDirection: ToFixed(value: erodedOrbitList[i].Erosion),
                    UnitVertex: ToFixed(value: erodedOrbitList[i].Vertex)
                );
            }

            var pieceFaceNormals = new List<(double[] Normal, double SharpOffset)>();
            var seenPieceFaces = new HashSet<(long, long, long)>();

            for (var slot = 3; (slot < 6); slot++) {
                var seedNormal = chamber[slot];
                var offset = d[slot];
                var erodedOffset = (offset - tMid);

                if (Dot(left: seedNormal, right: sampleMid) < (erodedOffset - 1e-6)) {
                    continue;
                }

                var onFace = 0;

                for (var v = 0; (v < erodedOrbitList.Count); v++) {
                    if (Dot(left: seedNormal, right: erodedOrbitList[v].Sample) >= (erodedOffset - 1e-6)) {
                        onFace++;
                    }
                }

                if (onFace < 3) {
                    continue;
                }

                foreach (var normal in GenerateOrbit(chamber: chamber, seed: seedNormal)) {
                    if (seenPieceFaces.Add(item: OrbitKey(point: normal))) {
                        pieceFaceNormals.Add(item: (normal, offset));
                    }
                }
            }

            var pieceFaces = new FixedPolyhedronFace[pieceFaceNormals.Count];
            var pieceFaceVertices = new List<int>();

            for (var f = 0; (f < pieceFaceNormals.Count); f++) {
                var (normal, offset) = pieceFaceNormals[f];
                var erodedOffset = (offset - tMid);
                BuildFaceBasis(normal: normal, tangent1: out var t1, tangent2: out var t2);

                var erodedIndices = CollectAndSortFaceVertices(
                    normal: normal,
                    offset: erodedOffset,
                    pointOf: index => erodedOrbitList[index].Sample,
                    tangent1: t1,
                    tangent2: t2,
                    tolerance: 1e-6,
                    vertexCount: erodedOrbitList.Count
                );

                var start = pieceFaceVertices.Count;

                for (var i = 0; (i < erodedIndices.Count); i++) {
                    pieceFaceVertices.Add(item: erodedIndices[i]);
                }

                pieceFaces[f] = new FixedPolyhedronFace(
                    Normal: ToFixed(value: normal),
                    NormalX: normal[0],
                    NormalY: normal[1],
                    NormalZ: normal[2],
                    Offset: FixedQ4816.FromDouble(value: offset),
                    OffsetDouble: offset,
                    VertexCount: erodedIndices.Count,
                    VertexStart: start
                );
            }

            pieces[pIdx] = new ErodedPiece {
                ErodedOrbit = erodedOrbit,
                FaceErodedVertices = [.. pieceFaceVertices],
                Faces = pieceFaces,
                MaxRoundingRatio = pieceDef.Hi,
                MaxRoundingRatioFixed = FixedQ4816.FromDouble(value: pieceDef.Hi),
                MinRoundingRatio = pieceDef.Lo,
            };
        }

        return new SolidTable {
            Chamber = chamber,
            Faces = sharpFaces,
            Generator = generator,
            Group = group,
            InertiaCoefficient = (inertiaTraceThird / volume),
            Inradius = inradius,
            InradiusFixed = FixedQ4816.FromDouble(value: inradius),
            Pieces = pieces,
            UnitVertices = unitVertsFixed,
            UnitVerticesDouble = unitVertsDouble,
            VolumeCoefficient = volume,
        };
    }

    private static int RawGroupOf(int solid) => solid switch {
        0 or 5 => GroupTetrahedral,
        1 or 2 or 6 or 7 or 10 => GroupOctahedral,
        3 or 4 or 8 or 9 or 11 => GroupIcosahedral,
        _ => throw new ArgumentOutOfRangeException(actualValue: solid, message: "The polyhedron is not defined.", paramName: nameof(solid)),
    };

    private static double[] RawGenerator(int solid) => solid switch {
        0 or 1 => [1.0, 1.0, 1.0],
        2 => [1.0, 0.0, 0.0],
        3 => [0.0, 1.0, (Golden * Golden)],
        4 => [1.0, 0.0, Golden],
        5 => [3.0, 1.0, 1.0],
        6 => [1.0, 1.0, (Math.Sqrt(d: 2.0) - 1.0)],
        7 => [2.0, 1.0, 0.0],
        8 => [0.0, (Golden / (2.0 + Golden)), (Golden * Golden)],
        9 => [1.0, 0.0, (3.0 * Golden)],
        10 => [1.0, 1.0, 0.0],
        11 => [0.0, 0.0, 1.0],
        _ => throw new ArgumentOutOfRangeException(actualValue: solid, message: "The polyhedron is not defined.", paramName: nameof(solid)),
    };

    private static double[][] GenerateOrbit(double[][] chamber, double[] seed) {
        var list = new List<double[]> { new[] { seed[0], seed[1], seed[2] } };
        var seen = new HashSet<(long, long, long)> { OrbitKey(point: list[0]) };

        for (var next = 0; (next < list.Count); next++) {
            for (var wall = 0; (wall < 3); wall++) {
                var image = Reflect(point: list[next], wallNormal: chamber[wall]);

                if (seen.Add(item: OrbitKey(point: image))) { list.Add(item: image); }
            }
        }
        return [.. list];
    }

    private static List<int> CollectAndSortFaceVertices(
        double[] normal,
        double offset,
        Func<int, double[]> pointOf,
        double[] tangent1,
        double[] tangent2,
        double tolerance,
        int vertexCount
    ) {
        var vertices = new List<(int Index, double Angle)>();

        for (var index = 0; (index < vertexCount); index++) {
            var p = pointOf(arg: index);

            if (Dot(left: normal, right: p) >= (offset - tolerance)) {
                vertices.Add(item: (index, Math.Atan2(y: Dot(left: p, right: tangent2), x: Dot(left: p, right: tangent1))));
            }
        }

        vertices.Sort(comparison: static (a, b) => a.Angle.CompareTo(value: b.Angle));

        var result = new List<int>(capacity: vertices.Count);

        foreach (var entry in vertices) {
            result.Add(item: entry.Index);
        }
        return result;
    }

    private static void BuildFaceBasis(double[] normal, out double[] tangent1, out double[] tangent2) {
        double[] seed = (Math.Abs(value: normal[0]) < 0.9) ? [1.0, 0.0, 0.0] : [0.0, 1.0, 0.0];

        tangent1 = Normalize(value: Cross(left: normal, right: seed));
        tangent2 = Normalize(value: Cross(left: normal, right: tangent1));
    }

    private static (long X, long Y, long Z) OrbitKey(double[] point) =>
        ((long)Math.Round(a: (point[0] * 1e6)), (long)Math.Round(a: (point[1] * 1e6)), (long)Math.Round(a: (point[2] * 1e6)));

    private static double[] Reflect(double[] point, double[] wallNormal) {
        var along = (2.0 * Dot(left: wallNormal, right: point));

        return [(point[0] - (along * wallNormal[0])), (point[1] - (along * wallNormal[1])), (point[2] - (along * wallNormal[2]))];
    }

    private static double Dot(double[] left, double[] right) =>
        (((left[0] * right[0]) + (left[1] * right[1])) + (left[2] * right[2]));

    private static double[] Cross(double[] left, double[] right) => [
        ((left[1] * right[2]) - (left[2] * right[1])),
        ((left[2] * right[0]) - (left[0] * right[2])),
        ((left[0] * right[1]) - (left[1] * right[0])),
    ];

    private static double[] Normalize(double[] value) {
        var length = Math.Sqrt(d: Dot(left: value, right: value));

        return [(value[0] / length), (value[1] / length), (value[2] / length)];
    }

    private static FixedVector3 ToFixed(double[] value) => new(
        X: FixedQ4816.FromDouble(value: value[0]),
        Y: FixedQ4816.FromDouble(value: value[1]),
        Z: FixedQ4816.FromDouble(value: value[2])
    );

    private static double[]? Solve(double[] first, double firstLimit, double[] second, double secondLimit, double[] third, double thirdLimit) {
        static double Determinant(double[] a, double[] b, double[] c) =>
            (((a[0] * ((b[1] * c[2]) - (b[2] * c[1]))) - (a[1] * ((b[0] * c[2]) - (b[2] * c[0])))) + (a[2] * ((b[0] * c[1]) - (b[1] * c[0]))));

        var determinant = Determinant(a: first, b: second, c: third);

        if (Math.Abs(value: determinant) < 1e-12) { return null; }

        double Replaced(int axis) {
            var a = (double[])first.Clone();
            var b = (double[])second.Clone();
            var c = (double[])third.Clone();

            (a[axis], b[axis], c[axis]) = (firstLimit, secondLimit, thirdLimit);
            return Determinant(a: a, b: b, c: c);
        }

        return [(Replaced(axis: 0) / determinant), (Replaced(axis: 1) / determinant), (Replaced(axis: 2) / determinant)];
    }
}
