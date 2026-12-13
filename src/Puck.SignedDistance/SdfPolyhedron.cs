using System.Numerics;
using Puck.Maths;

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
    Tetrahedral = FixedPolyhedra.GroupTetrahedral,
    /// <summary>The cube's and the octahedron's full symmetry (order 48): every permutation and sign change of the
    /// axes. Its chamber is x ≥ y ≥ z ≥ 0.</summary>
    Octahedral = FixedPolyhedra.GroupOctahedral,
    /// <summary>The dodecahedron's and the icosahedron's full symmetry (order 120), with the coordinate planes among
    /// its mirrors.</summary>
    Icosahedral = FixedPolyhedra.GroupIcosahedral,
}

/// <summary>The polyhedra's data: delegates directly to the single-source tables in
/// <see cref="FixedPolyhedra"/>.</summary>
public static class SdfPolyhedra {
    /// <summary>Returns the reflection group a solid's fold reads.</summary>
    /// <param name="solid">The solid.</param>
    /// <returns>Its group.</returns>
    public static SdfReflectionGroup GroupOf(SdfPolyhedron solid) => (SdfReflectionGroup)FixedPolyhedra.GroupOf(solid: ((int)solid));

    /// <summary>Returns the unit direction from a solid's centre to its vertex in its group's chamber: the point whose
    /// images under the group are the solid's vertices (a uniform solid's, every edge one length).</summary>
    /// <param name="solid">The solid.</param>
    /// <returns>The unit direction.</returns>
    public static Vector3 VertexDirection(SdfPolyhedron solid) => ToVector(value: FixedPolyhedra.GeneratorDirection(solid: ((int)solid)));

    /// <summary>Returns the distance from the centre of a solid of unit circumradius to its nearest face.</summary>
    /// <param name="solid">The solid.</param>
    /// <returns>The inradius.</returns>
    public static float Inradius(SdfPolyhedron solid) => (float)FixedPolyhedra.Inradius(solid: ((int)solid));

    /// <summary>Returns whether a point lies in a group's chamber, within a tolerance of each wall.</summary>
    /// <param name="group">The group.</param>
    /// <param name="point">The point.</param>
    /// <param name="tolerance">How far past a wall the point may lie.</param>
    /// <returns><see langword="true"/> when the point lies on every wall's inner side.</returns>
    public static bool InChamber(SdfReflectionGroup group, Vector3 point, float tolerance) =>
        FixedPolyhedra.InChamber(group: ((int)group), x: point.X, y: point.Y, z: point.Z, tolerance: tolerance);

    /// <summary>Returns the vertex in the chamber of the solid of circumradius <paramref name="radius"/> eroded by
    /// <paramref name="rounding"/>: the solid each of whose faces lies <paramref name="rounding"/> inside the original's,
    /// so that rounding it back out by <paramref name="rounding"/> fillets every edge and keeps every face in place.</summary>
    /// <param name="solid">The solid.</param>
    /// <param name="radius">The circumradius, at least zero.</param>
    /// <param name="rounding">The erosion, at least zero and under the solid's inradius at that radius.</param>
    /// <returns>The eroded vertex.</returns>
    public static Vector3 ErodedVertex(SdfPolyhedron solid, float radius, float rounding) =>
        ToVector(value: FixedPolyhedra.ErodedChamberVertex(solid: ((int)solid), radius: radius, rounding: rounding));

    /// <summary>Returns every vertex of the solid of circumradius <paramref name="radius"/> eroded by
    /// <paramref name="rounding"/>: the images of its chamber vertex (<see cref="ErodedVertex"/>) under its reflection
    /// group, in double precision and in an order fixed by the group's walls.</summary>
    /// <param name="solid">The solid.</param>
    /// <param name="radius">The circumradius, at least zero.</param>
    /// <param name="rounding">The erosion, at least zero and under the solid's inradius at that radius.</param>
    /// <returns>The vertices, each an x, y, z triple.</returns>
    public static double[][] Vertices(SdfPolyhedron solid, double radius, double rounding) =>
        FixedPolyhedra.Vertices(solid: ((int)solid), radius: radius, rounding: rounding);

    private static Vector3 ToVector(double[] value) => new(x: (float)value[0], y: (float)value[1], z: (float)value[2]);
}
