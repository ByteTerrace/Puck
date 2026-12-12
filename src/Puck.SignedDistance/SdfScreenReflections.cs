namespace Puck.SignedDistance;

/// <summary>A device's screen-space reflections: that a temporal view traces its glossy surfaces' mirror rays through its
/// own picture, and how far each may march. A view without them reflects the irradiance volume alone. The square of
/// render pixels one ray serves is what the view's tolerance shares a smooth light term across
/// (<see cref="CellOf"/>).</summary>
/// <param name="Steps">The most reads of the reflection's depth pyramid one ray's march takes, from 1 through
/// <see cref="MaxSteps"/>: a ray past its budget answers with the irradiance volume.</param>
public sealed record SdfScreenReflections(int Steps = 32) {
    /// <summary>The most steps a ray may take.</summary>
    public const int MaxSteps = 256;
    /// <summary>The widest square one mirror ray serves, in render pixels: 2, one pixel of each 2 by 2 block tracing a
    /// frame, the block's pixels taking turns and each pixel blending the rays of the blocks about it that stand on its
    /// surface.</summary>
    public const int MaxCell = 2;

    /// <summary>Gets the reflections a reference render traces (<see cref="SdfTolerance.Reference"/>): each ray marched
    /// its whole budget.</summary>
    public static SdfScreenReflections Reference { get; } = new(Steps: MaxSteps);

    /// <summary>Returns the edge, in render pixels, of the square one mirror ray serves under a tolerance: its light
    /// cell, at most <see cref="MaxCell"/>, so 1 traces every glossy pixel.</summary>
    /// <param name="tolerance">The view's tolerance.</param>
    /// <returns>The cell edge, 1 or 2.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tolerance"/> is <see langword="null"/>.</exception>
    public static int CellOf(SdfTolerance tolerance) {
        ArgumentNullException.ThrowIfNull(argument: tolerance);

        return Math.Min(val1: MaxCell, val2: tolerance.LightCell);
    }

    /// <summary>Returns why the setting cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal(string path) => (((Steps < 1) || (Steps > MaxSteps)) ? $"{path}.steps must be from 1 through {MaxSteps}." : null);
}
