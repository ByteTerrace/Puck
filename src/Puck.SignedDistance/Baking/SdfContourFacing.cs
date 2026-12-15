using System.Numerics;

namespace Puck.SignedDistance.Baking;

/// <summary>
/// The orientation a contour carries from the lattice it was contoured on. A dual contour's connectivity is fixed by
/// the lattice's signs alone: one quad per sign-changing lattice edge, joining the vertices of the four cells around
/// it. That edge runs from a sample inside the solid to one outside it, so its direction is the one fact about a
/// quad's facing no estimate enters: a triangle of the quad faces out of the surface when its area normal has a
/// positive component along it. A triangle that lies edge-on to its own lattice edge (a quad squashed into a face that
/// passes through the edge, as where a flat face falls on a lattice plane) is judged instead by its corners' patches:
/// each vertex stands for a surface patch of its cell, whose own sign-changing edges say which way that patch faces
/// (<see cref="Patch"/>). Every stage that decides or moves a contour's geometry (the vertex placement and its settle,
/// the diagonal a quad splits along, the field check's moves) holds its triangles to these directions through this
/// type. On a surface with direct crossing normals, a triangle can face along a grazing lattice edge and still
/// fold back against the surface. The sampled normals resolve that case when its three corners agree.
/// </summary>
public static class SdfContourFacing {
    /// <summary>The triangle height as a share of its longest edge below which a triangle is a sliver.</summary>
    public const float SliverRatio = 0.05f;

    // The cosine between a triangle's facing and its lattice edge within which the triangle lies edge-on to the edge and
    // its corners' patches judge it: fifteen degrees. A quad squashed into a neighbouring face lies in that face to
    // within its vertices' rounding, which over a strip a few hundredths of a cell wide tilts a triangle several
    // degrees out of it, to either side of its edge.
    private const double EdgeOn = 0.26;

    /// <summary>Returns a lattice edge as a signed axis: one, two or three for x, y or z, positive when the field rises
    /// along the positive axis, which is when the edge's lower sample is the one inside.</summary>
    /// <param name="axis">The axis the edge runs along: zero, one or two.</param>
    /// <param name="rising">Whether the edge's lower sample lies inside the solid.</param>
    /// <returns>The signed axis.</returns>
    public static sbyte Axis(int axis, bool rising) => ((sbyte)(rising ? (axis + 1) : -(axis + 1)));
    /// <summary>Returns the way the lattice says a cell's surface patch faces: the sum of the directions of the patch's
    /// sign-changing cube edges, each from its inside corner to its outside one. A plane crossing the cell crosses each
    /// such edge from inside to outside, so the sum lies within a right angle of the plane's normal.</summary>
    /// <param name="mask">The cell's corner signs, one bit a corner numbered x | y &lt;&lt; 1 | z &lt;&lt; 2, set for a
    /// corner inside the solid.</param>
    /// <param name="edges">The patch's cube edges as corner pairs, lower corner first.</param>
    /// <param name="patch">Which of <paramref name="edges"/> the patch holds, one bit an edge.</param>
    /// <returns>The sum, in whole edges along each axis.</returns>
    public static (double X, double Y, double Z) Patch(int mask, ReadOnlySpan<(int A, int B)> edges, int patch) {
        Span<double> sum = [0.0, 0.0, 0.0];

        for (var edge = 0; (edge < edges.Length); edge++) {
            if ((patch & (1 << edge)) == 0) { continue; }

            var (a, b) = edges[edge];

            sum[int.TrailingZeroCount(value: (a ^ b))] += ((((mask >> a) & 1) != 0) ? 1.0 : -1.0);
        }

        return (sum[0], sum[1], sum[2]);
    }
    /// <summary>Returns the component along a signed axis of the area normal of triangle (a, b, c), wound
    /// counter-clockwise: twice the triangle's area as seen along its lattice edge, positive when it faces out. It is
    /// affine in each corner, so a move of one corner changes it linearly.</summary>
    /// <param name="axis">The signed axis (<see cref="Axis"/>).</param>
    /// <param name="a">The first corner.</param>
    /// <param name="b">The second corner.</param>
    /// <param name="c">The third corner.</param>
    /// <returns>The component.</returns>
    public static double Along(sbyte axis, (double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c) {
        var (ux, uy, uz) = ((b.X - a.X), (b.Y - a.Y), (b.Z - a.Z));
        var (vx, vy, vz) = ((c.X - a.X), (c.Y - a.Y), (c.Z - a.Z));
        var along = (Math.Abs(value: axis) switch {
            1 => ((uy * vz) - (uz * vy)),
            2 => ((uz * vx) - (ux * vz)),
            _ => ((ux * vy) - (uy * vx)),
        });

        return ((axis < 0) ? -along : along);
    }
    /// <summary>Returns whether triangle (a, b, c), wound counter-clockwise, faces out: along its quad's lattice edge,
    /// or, lying edge-on to that edge, along its corners' patches. A triangle without area faces no way and
    /// passes.</summary>
    /// <param name="axis">The quad's signed axis (<see cref="Axis"/>).</param>
    /// <param name="a">The first corner.</param>
    /// <param name="b">The second corner.</param>
    /// <param name="c">The third corner.</param>
    /// <param name="patches">The sum of the three corners' patch facings (<see cref="Patch"/>), or zero where none is
    /// known, which passes every edge-on triangle.</param>
    /// <returns><see langword="true"/> unless the triangle faces in.</returns>
    public static bool FacesOut(sbyte axis, (double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c, (double X, double Y, double Z) patches) =>
        FacesOutUsingLattice(axis, a, b, c, patches, out _);

    private static bool FacesOutUsingLattice(sbyte axis, (double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c, (double X, double Y, double Z) patches, out (double X, double Y, double Z) normal) {
        var (ux, uy, uz) = ((b.X - a.X), (b.Y - a.Y), (b.Z - a.Z));
        var (vx, vy, vz) = ((c.X - a.X), (c.Y - a.Y), (c.Z - a.Z));
        var (nx, ny, nz) = (((uy * vz) - (uz * vy)), ((uz * vx) - (ux * vz)), ((ux * vy) - (uy * vx)));
        normal = (nx, ny, nz);
        var length = Math.Sqrt(d: (((nx * nx) + (ny * ny)) + (nz * nz)));

        if (!(length > 0.0)) { return true; }

        var along = (Math.Abs(value: axis) switch {
            1 => nx,
            2 => ny,
            _ => nz,
        });
        var cosine = (((axis < 0) ? -along : along) / length);

        return ((Math.Abs(value: cosine) > EdgeOn) ? (cosine > 0.0) : ((((nx * patches.X) + (ny * patches.Y)) + (nz * patches.Z)) >= 0.0));
    }
    /// <summary>Returns whether a quad faces out when split along its first diagonal, its first corner to its third,
    /// and when split along its second: a quad whose last two corners are one vertex is a triangle and answers for
    /// itself twice.</summary>
    /// <typeparam name="T">The contour's coordinate type: a finished contour's floats, or the doubles of one still
    /// being extracted.</typeparam>
    /// <param name="axis">The quad's signed axis (<see cref="Axis"/>).</param>
    /// <param name="quad">The quad's four vertex indices in order.</param>
    /// <param name="positions">Three coordinates per vertex.</param>
    /// <param name="patches">Three components per vertex, its patch's facing (<see cref="Patch"/>); empty where none is
    /// known.</param>
    /// <param name="normals">The vertices' sampled normals, when available.</param>
    /// <returns>Whether each split's triangles all face out (<see cref="FacesOut"/>).</returns>
    public static (bool First, bool Second) Splits<T>(sbyte axis, ReadOnlySpan<int> quad, ReadOnlySpan<T> positions, ReadOnlySpan<T> patches, ReadOnlySpan<T> normals = default) where T : IBinaryFloatingPointIeee754<T> =>
        TestSplits(axis, quad, positions, patches, normals, both: true);

    // The settle only needs proof that one split faces out. Diagonal selection needs both verdicts.
    internal static bool HasSplit<T>(sbyte axis, ReadOnlySpan<int> quad, ReadOnlySpan<T> positions, ReadOnlySpan<T> patches, ReadOnlySpan<T> normals) where T : IBinaryFloatingPointIeee754<T> =>
        TestSplits(axis, quad, positions, patches, normals, both: false) is not (false, false);

    private static (bool First, bool Second) TestSplits<T>(sbyte axis, ReadOnlySpan<int> quad, ReadOnlySpan<T> positions, ReadOnlySpan<T> patches, ReadOnlySpan<T> normals, bool both) where T : IBinaryFloatingPointIeee754<T> {
        Span<(double X, double Y, double Z)> corners = stackalloc (double X, double Y, double Z)[4];
        Span<(double X, double Y, double Z)> facings = stackalloc (double X, double Y, double Z)[4];

        for (var corner = 0; (corner < 4); corner++) {
            var at = (3 * quad[corner]);

            corners[corner] = (double.CreateChecked(value: positions[at]), double.CreateChecked(value: positions[(at + 1)]), double.CreateChecked(value: positions[(at + 2)]));
            facings[corner] = (((at + 2) < patches.Length) ? (double.CreateChecked(value: patches[at]), double.CreateChecked(value: patches[(at + 1)]), double.CreateChecked(value: patches[(at + 2)])) : (0.0, 0.0, 0.0));
        }
        if (quad[2] == quad[3]) {
            var faces = Faces(a: 0, axis: axis, b: 1, c: 2, corners: corners, facings: facings, normals: normals, quad: quad);

            return (faces, faces);
        }

        var first = Faces(axis, corners, facings, 0, 1, 2, normals, quad) && Faces(axis, corners, facings, 0, 2, 3, normals, quad);
        var second = (both || !first) && Faces(axis, corners, facings, 0, 1, 3, normals, quad) && Faces(axis, corners, facings, 1, 2, 3, normals, quad);
        return (first, second);
    }
    private static bool Faces<T>(sbyte axis, ReadOnlySpan<(double X, double Y, double Z)> corners, ReadOnlySpan<(double X, double Y, double Z)> facings,
        int a, int b, int c, ReadOnlySpan<T> normals, ReadOnlySpan<int> quad) where T : IBinaryFloatingPointIeee754<T> {
        if (!FacesOutUsingLattice(a: corners[a], axis: axis, b: corners[b], c: corners[c],
            patches: (((facings[a].X + facings[b].X) + facings[c].X), ((facings[a].Y + facings[b].Y) + facings[c].Y), ((facings[a].Z + facings[b].Z) + facings[c].Z)),
            normal: out var face)) { return false; }
        if (normals.IsEmpty) { return true; }

        static (double X, double Y, double Z) At(ReadOnlySpan<T> normals, int corner) {
            var at = (3 * corner);
            return (double.CreateChecked(normals[at]), double.CreateChecked(normals[at + 1]), double.CreateChecked(normals[at + 2]));
        }
        static double Dot((double X, double Y, double Z) left, (double X, double Y, double Z) right) =>
            ((left.X * right.X) + (left.Y * right.Y) + (left.Z * right.Z));

        // A crossing's axis can point nearly along a curved surface. If three corner normals agree within sixty
        // degrees, a triangle that faces against every one has folded within that surface patch.
        var na = At(normals, quad[a]);
        if (Dot(face, na) >= 0.0) { return true; }
        var nb = At(normals, quad[b]);
        if (Dot(face, nb) >= 0.0 || Dot(na, nb) < 0.5) { return true; }
        var nc = At(normals, quad[c]);
        return Dot(face, nc) >= 0.0 || Dot(na, nc) < 0.5 || Dot(nb, nc) < 0.5;
    }
}
