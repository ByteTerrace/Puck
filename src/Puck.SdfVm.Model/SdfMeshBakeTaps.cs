using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

/// <summary>
/// The bake's gradient stencil: the gradient kernel's answer for a sample whose forward-mode walk met an op that keeps no
/// derivatives (<c>sdf-mesh-bake-gradient.comp.hlsl</c>), the CPU's for a sample whose fixed-point walk met one
/// (<c>SdfMeshCpuField</c>), and the laws' kernel stand-ins': four tetrahedral taps about a sample, a sixty-fourth of the
/// lattice's finest cell out, whose values combine into the gradient in field units per world unit. The kernel reads the same four offsets from the
/// generated <c>isa/sdf-bake-taps.hlsli</c> (<see cref="SdfMeshBakeTapsHlsl"/>); the spacing is not shared, since the
/// kernel reads each lattice's (<c>SdfMeshBakeRequest.TapSpacing</c>) from its record.
/// </summary>
public static class SdfMeshBakeTaps {
    /// <summary>The share of a lattice's finest cell a tap lies out from its sample, along each axis: a crossing a tap's
    /// spacing from a sharp edge reads both faces' blend, and its tangent plane cuts the edge by about that much.</summary>
    public const float SpacingShare = 0.015625f;

    /// <summary>Gets the taps' directions, each a corner of the unit cube, one per tetrahedron vertex.</summary>
    public static ReadOnlySpan<Vector3> Offsets => TapOffsets;

    private static readonly Vector3[] TapOffsets = [new(x: 1f, y: -1f, z: -1f), new(x: -1f, y: -1f, z: 1f), new(x: -1f, y: 1f, z: -1f), new(x: 1f, y: 1f, z: 1f)];

    /// <summary>Returns the spacing of a lattice's taps from their sample.</summary>
    /// <param name="cell">The lattice's spacing along each axis, in metres.</param>
    /// <returns>The tap spacing, in metres.</returns>
    public static float Spacing(Vector3 cell) => (SpacingShare * VectorFunctions.MinComponent(value: cell));

    /// <summary>Returns a field's gradient at a point from its values at the four taps a spacing out.</summary>
    /// <param name="field">The field, read once per tap.</param>
    /// <param name="point">The sample, in the field's frame, in metres.</param>
    /// <param name="spacing">The taps' spacing from the sample along each axis, in metres; positive.</param>
    /// <returns>The gradient, in field units per metre.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    public static Vector3 Gradient(Func<Vector3, float> field, Vector3 point, float spacing) {
        ArgumentNullException.ThrowIfNull(argument: field);

        var gradient = Vector3.Zero;

        foreach (var tap in Offsets) {
            gradient += (tap * field(arg: (point + (tap * spacing))));
        }

        // The four taps sum to four times the spacing times the gradient.
        return (gradient * (0.25f / spacing));
    }

    /// <summary>Returns a field's reader for a CPU search of surface rows (<see cref="SdfEdgeRoot.Search"/>) that reads
    /// every probe's gradient from the four taps (<see cref="Gradient"/>) and marks every probe tapped.</summary>
    /// <param name="field">The field, read once at each probe and once per tap.</param>
    /// <param name="spacing">The taps' spacing from each probe along each axis, in metres; positive.</param>
    /// <returns>The reader.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    public static SdfEdgeRootProbe Probe(Func<Vector3, float> field, float spacing) {
        ArgumentNullException.ThrowIfNull(argument: field);

        return (points, values, gradients, tapped) => {
            for (var index = 0; (index < points.Length); index++) {
                values[index] = field(arg: points[index]);
                gradients[index] = Gradient(field: field, point: points[index], spacing: spacing);
                tapped[index] = 1;
            }
        };
    }
}
