namespace Puck.SignedDistance;

/// <summary>What a temporal view's screen-space reflections take from its tolerance. A view that traces them sends a
/// mirror ray from its glossy surfaces through its own picture; one that does not reflects the irradiance volume alone.
/// Whether a view traces is a device's setting. Which pixels trace, and the square of render pixels one ray serves, are
/// the tolerance's: a pixel traces where its reflection could move it by the tolerance's value
/// (<see cref="SdfTolerance.ReflectionLeast"/>), and one ray serves the tolerance's light cell
/// (<see cref="CellOf"/>). A ray that traces marches to the end of <see cref="Reads"/>, since one that gives up sooner
/// answers with the irradiance volume, an error no tolerance bounds.</summary>
public static class SdfScreenReflections {
    /// <summary>The most reads of the reflection's depth pyramid one ray's march takes: a ray past them answers with the
    /// irradiance volume.</summary>
    public const int Reads = 256;
    /// <summary>The widest square one mirror ray serves, in render pixels: 2, one pixel of each 2 by 2 block tracing a
    /// frame, the block's pixels taking turns and each pixel blending the rays of the blocks about it that stand on its
    /// surface.</summary>
    public const int MaxCell = 2;

    /// <summary>Returns the edge, in render pixels, of the square one mirror ray serves under a tolerance: its light
    /// cell, at most <see cref="MaxCell"/>, so 1 traces every glossy pixel.</summary>
    /// <param name="tolerance">The view's tolerance.</param>
    /// <returns>The cell edge, 1 or 2.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tolerance"/> is <see langword="null"/>.</exception>
    public static int CellOf(SdfTolerance tolerance) {
        ArgumentNullException.ThrowIfNull(argument: tolerance);

        return Math.Min(val1: MaxCell, val2: tolerance.LightCell);
    }
}
