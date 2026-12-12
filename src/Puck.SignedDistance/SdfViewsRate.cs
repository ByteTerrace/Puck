namespace Puck.SignedDistance;

/// <summary>The largest spacing a view's shading samples may take, in render pixels. A temporal view that shades in bins
/// decides each 8 by 8 tile together: a tile whose image holds still shades one sample a 2 by 2 cell, the jitter's phase
/// rotating it through the cell.</summary>
/// <param name="MaxRate">Shading samples are at most this many pixels apart along each axis: 1, every pixel, or 2.</param>
/// <param name="LightChange">The relative light change a sample may show before its history restarts.</param>
/// <param name="Detail">The local contrast a tile may retain while the view resamples its history.</param>
/// <param name="Lobe">The least roughness of a specular material eligible for reuse.</param>
/// <param name="ReuseHistory">Whether an unshaded pixel keeps its own history between fresh samples.
/// When false the cell shares its current sample.</param>
public sealed record SdfViewsRate(int MaxRate = 1, float LightChange = 0f, float Detail = 0f, float Lobe = 1f, bool ReuseHistory = false) {
    /// <summary>The engine default shades each render pixel.</summary>
    public static SdfViewsRate Full { get; } = new();

    /// <summary>Checks the sample spacing and the bounds on reuse.</summary>
    /// <param name="path">The authored row.</param>
    /// <returns>The invalid setting or null.</returns>
    public string? Refusal(string path) =>
        MaxRate is not (1 or 2) ? $"{path}.maxRate must be 1 or 2."
        : LightChange is not (>= 0f and <= 1f) ? $"{path}.lightChange must be between 0 and 1."
        : Detail is not (>= 0f and <= 1f) ? $"{path}.detail must be between 0 and 1."
        : Lobe is not (>= 0f and <= 1f) ? $"{path}.lobe must be between 0 and 1."
        : null;
}
