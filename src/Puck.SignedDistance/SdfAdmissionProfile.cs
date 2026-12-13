using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>What one static instance's field lets a mesh bake read about a lattice cell: how far the field can change
/// between two points within a radius of each other inside the cell, its local modulus, from the shapes and reliefs the
/// instance composes (<see cref="SdfProgram.AdmissionOf"/>). Where the surface enters a cell, a corner within
/// <c>R</c> of the surface reads no more than the modulus at <c>R</c>, so the bake admits a cell only where a corner
/// reads within it: <c>(L_0·R + min(L_g·R, 2·A)) / L_scope</c> for a scope whose shapes' composed bound is <c>L_0</c>,
/// whose relief has slope <c>L_g</c> and amplitude <c>A</c>, clamped at its pop by its own bound <c>L_scope</c>.</summary>
/// <remarks>The modulus composes as <see cref="SdfProgram"/>'s Lipschitz pass composes bounds, in field units at the
/// radius asked: a shape's candidate changes by at most its chain's factor times <c>R</c>, or <c>R</c> where the shape is
/// clamped before a hard composition; a blend by its rule over its operands' changes (the greater, their sum over √2 for a
/// chamfer, their hypotenuse for a round seam), each a bound on the blend function's change in its operands; a relief adds
/// at most <c>min(L_g·R, 2·A)</c>, since its gradient is at most <c>L_g</c> and its value lies in <c>[−A, A]</c>; a scope's
/// pop scales its field by its baked factor (<c>1 / L_scope</c>). A relief whose masks are zero across a cell
/// (<see cref="SdfAdmissionRelief"/>) changes nothing there, and an instance's closing box (a source tile's clip) changes
/// nothing in a cell it holds strictly inside: an intersection with a field negative across the cell leaves every zero
/// in it and every corner's magnitude within the other operand's change. The modulus at the widest active set and with
/// the closing box counted is the one the Lipschitz pass bounds; each one less is a tighter bound of the same field over
/// the cells it describes.</remarks>
public sealed class SdfAdmissionProfile {
    private readonly SdfAdmissionStep[] m_steps;
    private readonly SdfAdmissionRelief[] m_reliefs;

    internal SdfAdmissionProfile(SdfAdmissionStep[] steps, SdfAdmissionRelief[] reliefs, (Vector3 Low, Vector3 High) bound, (Vector3 Low, Vector3 High)? closingBox) {
        m_steps = steps;
        m_reliefs = reliefs;
        Bound = bound;
        ClosingBox = closingBox;
    }

    /// <summary>Gets the most reliefs a mask names one by one (<see cref="Reach"/>); a relief past them counts in every
    /// cell.</summary>
    public const int MaskedReliefs = 64;

    /// <summary>Gets the instance's bound in world axes: its sphere's cube, held to its closing box where it has one. No
    /// surface of the instance lies outside it.</summary>
    public (Vector3 Low, Vector3 High) Bound { get; }
    /// <summary>Gets the box the instance's field is intersected with inside its outer scope, in world axes, or
    /// <see langword="null"/> for an instance with none.</summary>
    public (Vector3 Low, Vector3 High)? ClosingBox { get; }
    /// <summary>Gets the reliefs the instance's field adds, in stream order, each with the ball, in world axes, outside
    /// which its masks hold it at zero.</summary>
    public ReadOnlySpan<SdfAdmissionRelief> Reliefs => m_reliefs;

    /// <summary>Returns the field's modulus at a radius over a cell: the most the instance's field changes between two
    /// points of the cell at most <paramref name="radius"/> apart, counting only the reliefs that reach the cell and the
    /// closing box only where the cell meets its boundary.</summary>
    /// <param name="radius">The distance, in world units.</param>
    /// <param name="reliefs">The reliefs that reach the cell, bit <c>i</c> for relief <c>i</c>; a relief past
    /// <see cref="MaskedReliefs"/> always counts.</param>
    /// <param name="closingBoundary">Whether the cell meets the closing box's boundary, where its intersection
    /// counts.</param>
    /// <returns>The modulus, in field units: non-negative, and infinite where an operand's bound is.</returns>
    public float Reach(float radius, ulong reliefs, bool closingBoundary) =>
        SdfProgram.AdmissionReach(closingBoundary: closingBoundary, radius: radius, reliefs: m_reliefs, steps: m_steps, active: reliefs);
}

/// <summary>A relief an instance adds to its field, as a bake admits cells by it (<see cref="SdfAdmissionProfile"/>).</summary>
/// <param name="Slope">The relief's charge to its accumulator: its slope in the frame it samples times its chain's point
/// factor, so a bound on its gradient in field units per world unit (<c>L_g</c>).</param>
/// <param name="Swing">The most its value changes anywhere: twice its amplitude ceiling (<c>2·A</c>).</param>
/// <param name="Center">The centre of the ball outside which its masks hold it at zero, in world axes.</param>
/// <param name="Radius">The ball's radius; infinite for a relief that may be nonzero anywhere.</param>
public readonly record struct SdfAdmissionRelief(float Slope, float Swing, Vector3 Center, float Radius) {
    /// <summary>Returns whether the relief may be nonzero anywhere in a box.</summary>
    /// <param name="low">The box's least corner.</param>
    /// <param name="high">The box's greatest corner.</param>
    /// <returns><see langword="false"/> only where every point of the box lies outside the ball.</returns>
    public bool Reaches(Vector3 low, Vector3 high) {
        if (!float.IsFinite(f: Radius)) { return true; }

        var nearest = Vector3.Clamp(value1: Center, min: low, max: high);

        return (Vector3.DistanceSquared(value1: nearest, value2: Center) <= (Radius * Radius));
    }
}

// One step of an instance's composition as the admission walk reads it (SdfProgram.AdmissionReach).
internal enum SdfAdmissionStepKind : byte {
    // A shape's candidate, composed by its blend; Value is its Lipschitz factor.
    Shape,
    // The instance's closing box, composed only where a cell meets its boundary; Value is its factor.
    ClosingBox,
    // A scope opens with the far seed.
    Push,
    // A scope closes, its field scaled by Value and composed by its blend.
    Pop,
    // A relief adds its change; Value names it, an index into the profile's reliefs.
    Relief,
}

internal readonly record struct SdfAdmissionStep(SdfAdmissionStepKind Kind, uint Blend, float Value);
