using System.Numerics;

namespace Puck.World.Client;

/// <summary>The presentation's interpolation between two delivered ticks. Weighted endpoint sums can move identical
/// floats by an ulp as alpha changes, so a value that stood between the two ticks resolves to itself at every alpha: a
/// stopped body's attachments and shadow casters stay exactly still, and a net at rest publishes no new node offsets
/// (<see cref="WorldNetMirror"/>), through neighbour and session projections too.</summary>
public static class WorldPoseInterpolation {
    /// <summary>Returns a position between two ticks' at an interpolation fraction.</summary>
    /// <param name="previous">The position at the previous tick.</param>
    /// <param name="current">The position at the latest tick.</param>
    /// <param name="alpha">The fraction, from 0 at the previous tick to 1 at the latest.</param>
    /// <returns><paramref name="current"/> when the two are equal, else their weighted sum.</returns>
    public static Vector3 Position(Vector3 previous, Vector3 current, float alpha) => ((previous == current)
        ? current : Vector3.Lerp(value1: previous, value2: current, amount: alpha));

    /// <summary>Returns an orientation between two ticks' at an interpolation fraction.</summary>
    /// <param name="previous">The orientation at the previous tick.</param>
    /// <param name="current">The orientation at the latest tick.</param>
    /// <param name="alpha">The fraction, from 0 at the previous tick to 1 at the latest.</param>
    /// <returns><paramref name="current"/> normalized when the two are equal, else their weighted sum.</returns>
    public static Quaternion Orientation(Quaternion previous, Quaternion current, float alpha) => ((previous == current)
        ? Quaternion.Normalize(value: current) : Quaternion.Lerp(quaternion1: previous, quaternion2: current, amount: alpha));
}
