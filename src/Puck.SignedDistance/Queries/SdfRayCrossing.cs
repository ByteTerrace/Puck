using Puck.Maths;

namespace Puck.SignedDistance.Queries;

/// <summary>One solid stretch a ray passes through, as <see cref="SdfFieldEvaluator.Crossings"/> walks it: the distance
/// along the ray at which it enters the solid and the distance at which it leaves, each within the march's accept band
/// (<c>HitEpsilon</c>, a millimetre) of the true surface.</summary>
/// <param name="Enter">The distance, in world units from the ray's origin, at which the ray enters the solid; zero for a
/// ray that starts inside one.</param>
/// <param name="Exit">The distance, in world units from the ray's origin, at which the ray leaves the solid, or where the
/// walk ended while still inside it (<paramref name="Open"/>).</param>
/// <param name="Material">The material id of the surface the ray entered by.</param>
/// <param name="Open">Whether the walk ended inside the solid (the ray's reach, the walk's budget or an unanswered sample
/// came first), so <paramref name="Exit"/> is where the walk stopped rather than the solid's far side.</param>
public readonly record struct SdfRayCrossing(FixedQ4816 Enter, FixedQ4816 Exit, int Material, bool Open);
