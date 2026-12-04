using System.Numerics;

namespace Puck.Maths;

/// <summary>Samples a scalar gradient at four corners of a cube forming a tetrahedron.</summary>
public static class TetrahedralStencil {
    private static readonly Vector3[] Directions = [new(1, -1, -1), new(-1, -1, 1), new(-1, 1, -1), new(1, 1, 1)];
    private static readonly FixedVector3[] FixedDirections = Array.ConvertAll(Directions, FixedVector3.FromVector3);

    /// <summary>Gets the offsets for a unit tap spacing, in sample order.</summary>
    public static ReadOnlySpan<Vector3> Offsets => Directions;

    /// <summary>Gets the fixed-point offsets for a unit tap spacing, in sample order.</summary>
    public static ReadOnlySpan<FixedVector3> FixedOffsets => FixedDirections;
}
