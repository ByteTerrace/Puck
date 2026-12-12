namespace Puck.SignedDistance;

/// <summary>How often a temporal view that shades in bins shades the parts of its image whose inputs hold still. The view
/// decides each 8 by 8 tile of its render extent together. A tile shades on every frame while anything its shading reads
/// has changed since its pixels' history was gathered: the view or a draw it shows moved, its light changed past
/// <see cref="LightChange"/>, it shows a picture that changes by itself, glass looks through it, or its history is still
/// gathering. Any other tile holds: it shades whole on one frame in <see cref="Interval"/>, and between those frames its
/// pixels show the history they gathered, which is the picture shading every frame converges to.</summary>
/// <param name="Interval">The frames from one shading of a held tile to the next: 1, which shades every tile on every
/// frame, or 4.</param>
/// <param name="LightChange">The relative change of a pixel's light between two samples of one jitter phase past which
/// its history restarts, so its tile shades on every frame until the history is whole again; from 0 to 1. A view whose
/// interval is 1 restarts at the reciprocal of the jitter period instead.</param>
public sealed record SdfViewsRate(int Interval = 1, float LightChange = 0f) {
    /// <summary>Gets the engine default, which shades every tile on every frame.</summary>
    public static SdfViewsRate Full { get; } = new();

    /// <summary>Checks the interval and the light bound.</summary>
    /// <param name="path">The authored row's path, which the refusal names.</param>
    /// <returns>The refusal of the first invalid setting, or <see langword="null"/> when every setting is valid.</returns>
    public string? Refusal(string path) =>
        Interval is not (1 or 4) ? $"{path}.interval must be 1 or 4."
        : LightChange is not (>= 0f and <= 1f) ? $"{path}.lightChange must be between 0 and 1."
        : null;
}
