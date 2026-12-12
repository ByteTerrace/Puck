namespace Puck.SignedDistance;

/// <summary>How often a temporal view that shades in bins shades the parts of its image whose inputs hold still. The view
/// decides each 8 by 8 tile of its render extent together. A tile shades on every frame while anything its shading reads
/// has changed since its pixels' history was gathered: a draw it shows moved, its light changed past
/// <see cref="LightChange"/>, it shows a picture that changes by itself, glass looks through it, or its history is still
/// gathering. Any other tile holds: it shades whole on one frame in <see cref="Interval"/>, and between those frames its
/// pixels show the history they gathered, which is the picture shading every frame converges to. While the view moves, a
/// tile holds only where every pixel's history, reprojected, still shows the pixel's surface and stays within
/// <see cref="Detail"/> and <see cref="Lobe"/>; at their defaults a moving view shades every tile.</summary>
/// <param name="LightChange">The relative change of a pixel's light between two samples of one jitter phase past which
/// its history restarts, so its tile shades on every frame until the history is whole again; from 0 to 1. A view whose
/// interval is 1 restarts at the reciprocal of the jitter period instead.</param>
/// <param name="Detail">While the view moves, the most contrast a pixel's neighbourhood may show and the pixel still be
/// carried: the range of the brightness of the samples about it over their sum, from 0 to 1. A carried pixel shows its
/// reprojected history without a sample of its own, so what it can lose is the detail about it. Zero, the default,
/// carries no pixel: a moving view shades every tile.</param>
/// <param name="Lobe">While the view moves, the most of a material's narrowest specular lobe the eye may cross over the
/// interval and a pixel of it still be carried: the eye's travel across the pixel's ray, as an angle at the pixel's
/// surface in radians, over the lobe's roughness; zero or more. Zero, the default, carries a pixel only while the eye
/// stands where it stood, as it does when the view only turns.</param>
public sealed record SdfViewsRate(float LightChange = 0f, float Detail = 0f, float Lobe = 0f) {
    /// <summary>Gets the engine default, which shades every tile on every frame.</summary>
    public static SdfViewsRate Full { get; } = new();

    /// <summary>Gets the frames from one shading of a held tile to the next: 1, which shades every tile on every frame, or
    /// 4. No document authors it: a frame's settings take it from the view's tolerance
    /// (<see cref="SdfTolerance.HoldFrames"/>), the frames a standing pixel's shading may wait.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Interval { get; init; } = 1;

    /// <summary>Checks the interval and the bounds.</summary>
    /// <param name="path">The authored row's path, which the refusal names.</param>
    /// <returns>The refusal of the first invalid setting, or <see langword="null"/> when every setting is valid.</returns>
    public string? Refusal(string path) =>
        Interval is not (1 or 4) ? $"{path}.interval must be 1 or 4."
        : LightChange is not (>= 0f and <= 1f) ? $"{path}.lightChange must be between 0 and 1."
        : Detail is not (>= 0f and <= 1f) ? $"{path}.detail must be between 0 and 1."
        : !(float.IsFinite(Lobe) && (Lobe >= 0f)) ? $"{path}.lobe must be zero or more."
        : null;
}
