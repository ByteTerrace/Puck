namespace Puck.SignedDistance;

/// <summary>The largest spacing a view's shading samples may take, in render pixels. A temporal view that shades in bins
/// decides each 8 by 8 tile together: a tile whose image holds still shades one sample a 2 by 2 cell, the jitter's phase
/// rotating it through the cell.</summary>
/// <param name="MaxRate">Shading samples are at most this many pixels apart along each axis: 1, every pixel, or 2.</param>
public sealed record SdfViewsRate(int MaxRate = 1) {
    /// <summary>The engine default shades each render pixel.</summary>
    public static SdfViewsRate Full { get; } = new();

    /// <summary>Checks the spacing against those the views kernels support.</summary>
    /// <param name="path">The authored row.</param>
    /// <returns>The invalid setting or null.</returns>
    public string? Refusal(string path) => MaxRate is not (1 or 2) ? $"{path}.maxRate must be 1 or 2." : null;
}
