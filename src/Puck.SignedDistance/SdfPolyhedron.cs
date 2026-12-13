using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>A convex polyhedron the <see cref="SdfShapeType.Polyhedron"/> primitive draws exactly: a Platonic solid, or a
/// truncated or rectified solid of the same three symmetry groups. Each is the convex hull of one vertex's images under
/// its group (Wythoff's construction), so the group's reflection fold and one chamber's faces give its exact distance.
/// Values are the wire order: append only, never reorder.</summary>
public enum SdfPolyhedron {
    /// <summary>The regular tetrahedron: four triangles, a vertex toward (1, 1, 1).</summary>
    Tetrahedron,
    /// <summary>The cube: six squares, axis-aligned, a vertex toward (1, 1, 1).</summary>
    Cube,
    /// <summary>The regular octahedron: eight triangles, its vertices on the axes.</summary>
    Octahedron,
    /// <summary>The regular dodecahedron: twelve pentagons, eight of its vertices toward the cube's (±1, ±1, ±1).</summary>
    Dodecahedron,
    /// <summary>The regular icosahedron: twenty triangles, its vertices toward the cyclic turns of (±1, 0, ±φ).</summary>
    Icosahedron,
    /// <summary>The truncated tetrahedron: four hexagons and four triangles.</summary>
    TruncatedTetrahedron,
    /// <summary>The truncated cube: six octagons and eight triangles.</summary>
    TruncatedCube,
    /// <summary>The truncated octahedron: eight hexagons and six squares.</summary>
    TruncatedOctahedron,
    /// <summary>The truncated dodecahedron: twelve decagons and twenty triangles.</summary>
    TruncatedDodecahedron,
    /// <summary>The truncated icosahedron: twelve pentagons and twenty hexagons.</summary>
    TruncatedIcosahedron,
    /// <summary>The cuboctahedron: six squares and eight triangles, the cube and the octahedron rectified.</summary>
    Cuboctahedron,
    /// <summary>The icosidodecahedron: twelve pentagons and twenty triangles, the dodecahedron and the icosahedron
    /// rectified.</summary>
    Icosidodecahedron,
}

/// <summary>The reflection group whose fold a <see cref="SdfShapeType.Polyhedron"/> reads, named by the first label of
/// its Coxeter diagram ([3,3], [4,3], [5,3]); a polyhedron instruction carries the label in Data1.y.</summary>
public enum SdfReflectionGroup {
    /// <summary>The tetrahedron's full symmetry (order 24): the permutations of the axes with an even count of sign
    /// changes. Its chamber is x ≥ y ≥ |z|.</summary>
    Tetrahedral = 3,
    /// <summary>The cube's and the octahedron's full symmetry (order 48): every permutation and sign change of the
    /// axes. Its chamber is x ≥ y ≥ z ≥ 0.</summary>
    Octahedral = 4,
    /// <summary>The dodecahedron's and the icosahedron's full symmetry (order 120), with the coordinate planes among
    /// its mirrors.</summary>
    Icosahedral = 5,
}

/// <summary>The polyhedra's data: each solid's group and the direction of its vertex in the group's chamber, and each
/// group's chamber as the unit normals of its three walls and of the three faces a polyhedron's vertex there can meet
/// (the tables the shared formulas fold and measure by, <c>SdfFieldFormulas.TetrahedralChamber</c> and the rest).</summary>
public static class SdfPolyhedra {
    private const double Golden = 1.6180339887498949;

    /// <summary>Returns the reflection group a solid's fold reads.</summary>
    /// <param name="solid">The solid.</param>
    /// <returns>Its group.</returns>
    public static SdfReflectionGroup GroupOf(SdfPolyhedron solid) => solid switch {
        SdfPolyhedron.Tetrahedron or SdfPolyhedron.TruncatedTetrahedron => SdfReflectionGroup.Tetrahedral,
        SdfPolyhedron.Cube or SdfPolyhedron.Octahedron or SdfPolyhedron.TruncatedCube or SdfPolyhedron.TruncatedOctahedron
            or SdfPolyhedron.Cuboctahedron => SdfReflectionGroup.Octahedral,
        SdfPolyhedron.Dodecahedron or SdfPolyhedron.Icosahedron or SdfPolyhedron.TruncatedDodecahedron or SdfPolyhedron.TruncatedIcosahedron
            or SdfPolyhedron.Icosidodecahedron => SdfReflectionGroup.Icosahedral,
        _ => throw new ArgumentOutOfRangeException(actualValue: solid, message: "The polyhedron is not defined.", paramName: nameof(solid)),
    };

    /// <summary>Returns the unit direction from a solid's centre to its vertex in its group's chamber: the point whose
    /// images under the group are the solid's vertices (a uniform solid's, every edge one length).</summary>
    /// <param name="solid">The solid.</param>
    /// <returns>The unit direction.</returns>
    public static Vector3 VertexDirection(SdfPolyhedron solid) => ToVector(value: Normalize(value: Generator(solid: solid)));

    /// <summary>Returns the distance from the centre of a solid of unit circumradius to its nearest face.</summary>
    /// <param name="solid">The solid.</param>
    /// <returns>The inradius.</returns>
    public static float Inradius(SdfPolyhedron solid) {
        var chamber = Chamber(group: GroupOf(solid: solid));
        var vertex = Normalize(value: Generator(solid: solid));

        // Every face plane in the chamber has one of the three face normals, and the nearest is a face's.
        return (float)Math.Min(val1: Dot(left: chamber[3], right: vertex), val2: Math.Min(val1: Dot(left: chamber[4], right: vertex), val2: Dot(left: chamber[5], right: vertex)));
    }

    /// <summary>Returns whether a point lies in a group's chamber, within a tolerance of each wall.</summary>
    /// <param name="group">The group.</param>
    /// <param name="point">The point.</param>
    /// <param name="tolerance">How far past a wall the point may lie.</param>
    /// <returns><see langword="true"/> when the point lies on every wall's inner side.</returns>
    public static bool InChamber(SdfReflectionGroup group, Vector3 point, float tolerance) {
        var chamber = Chamber(group: group);
        var p = new[] { (double)point.X, point.Y, point.Z };

        return ((Dot(left: chamber[0], right: p) >= -tolerance) && (Dot(left: chamber[1], right: p) >= -tolerance) && (Dot(left: chamber[2], right: p) >= -tolerance));
    }

    /// <summary>Returns the vertex in the chamber of the solid of circumradius <paramref name="radius"/> eroded by
    /// <paramref name="rounding"/>: the solid each of whose faces lies <paramref name="rounding"/> inside the original's,
    /// so that rounding it back out by <paramref name="rounding"/> fillets every edge and keeps every face in place. The
    /// eroded solid is again the hull of one vertex's images: in the chamber it is the chamber cut by the three face
    /// planes moved in (a plane that only touched the solid at an edge or a vertex still holds the eroded solid), and its
    /// vertex is that piece's corner farthest along every face normal at once.</summary>
    /// <param name="solid">The solid.</param>
    /// <param name="radius">The circumradius, at least zero.</param>
    /// <param name="rounding">The erosion, at least zero and under the solid's inradius at that radius.</param>
    /// <returns>The eroded vertex.</returns>
    public static Vector3 ErodedVertex(SdfPolyhedron solid, float radius, float rounding) {
        var chamber = Chamber(group: GroupOf(solid: solid));
        var direction = Normalize(value: Generator(solid: solid));
        var vertex = new[] { (direction[0] * radius), (direction[1] * radius), (direction[2] * radius) };

        if (rounding <= 0f) { return ToVector(value: vertex); }

        // The six planes: the walls (n·x ≥ 0) and the faces moved in (n·x ≤ n·vertex − rounding).
        var limits = new double[6];
        for (var face = 3; (face < 6); face++) { limits[face] = (Dot(left: chamber[face], right: vertex) - rounding); }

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
        return ToVector(value: best);
    }

    // The generator, unnormalized: a Platonic solid's on one chamber edge, a truncated or rectified solid's on a chamber
    // face at the ratio that makes every edge one length.
    private static double[] Generator(SdfPolyhedron solid) => solid switch {
        SdfPolyhedron.Tetrahedron or SdfPolyhedron.Cube => [1.0, 1.0, 1.0],
        SdfPolyhedron.Octahedron => [1.0, 0.0, 0.0],
        SdfPolyhedron.Dodecahedron => [0.0, 1.0, (Golden * Golden)],
        SdfPolyhedron.Icosahedron => [1.0, 0.0, Golden],
        SdfPolyhedron.TruncatedTetrahedron => [3.0, 1.0, 1.0],
        SdfPolyhedron.TruncatedCube => [1.0, 1.0, (Math.Sqrt(d: 2.0) - 1.0)],
        SdfPolyhedron.TruncatedOctahedron => [2.0, 1.0, 0.0],
        SdfPolyhedron.TruncatedDodecahedron => [0.0, (Golden / (2.0 + Golden)), (Golden * Golden)],
        SdfPolyhedron.TruncatedIcosahedron => [1.0, 0.0, (3.0 * Golden)],
        SdfPolyhedron.Cuboctahedron => [1.0, 1.0, 0.0],
        SdfPolyhedron.Icosidodecahedron => [0.0, 0.0, 1.0],
        _ => throw new ArgumentOutOfRangeException(actualValue: solid, message: "The polyhedron is not defined.", paramName: nameof(solid)),
    };
    private static double[][] Chamber(SdfReflectionGroup group) => group switch {
        SdfReflectionGroup.Tetrahedral => SdfFieldFormulas.TetrahedralChamber,
        SdfReflectionGroup.Octahedral => SdfFieldFormulas.OctahedralChamber,
        SdfReflectionGroup.Icosahedral => SdfFieldFormulas.IcosahedralChamber,
        _ => throw new ArgumentOutOfRangeException(actualValue: group, message: "The reflection group is not defined.", paramName: nameof(group)),
    };
    private static double Dot(double[] left, double[] right) => (((left[0] * right[0]) + (left[1] * right[1])) + (left[2] * right[2]));
    private static double[] Normalize(double[] value) {
        var length = Math.Sqrt(d: Dot(left: value, right: value));

        return [(value[0] / length), (value[1] / length), (value[2] / length)];
    }
    private static Vector3 ToVector(double[] value) => new(x: (float)value[0], y: (float)value[1], z: (float)value[2]);
    // The point on three planes n·x = limit, by Cramer's rule; null where two of them are parallel.
    private static double[]? Solve(double[] first, double firstLimit, double[] second, double secondLimit, double[] third, double thirdLimit) {
        static double Determinant(double[] a, double[] b, double[] c) =>
            (((a[0] * ((b[1] * c[2]) - (b[2] * c[1]))) - (a[1] * ((b[0] * c[2]) - (b[2] * c[0])))) + (a[2] * ((b[0] * c[1]) - (b[1] * c[0]))));

        var determinant = Determinant(a: first, b: second, c: third);

        if (Math.Abs(value: determinant) < 1e-12) { return null; }

        // The determinant with the axis's column replaced by the limits.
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
