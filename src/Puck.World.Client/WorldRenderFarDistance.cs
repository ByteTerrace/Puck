using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>Resolves a definition's <c>render.farDistance</c> to the value a frame uploads: the authored depth, or
/// <see cref="SdfFrame.DefaultFarDistance"/> when the world authors none. Read from the LIVE definition every
/// frame by <see cref="WorldFramePresenter"/> (and by a mirrored session's panel frame), so a <c>world.row.set
/// render</c> lands on the next frame with no rebuild, the same way <c>render.lighting</c>/<c>render.sky</c> do.</summary>
public static class WorldRenderFarDistance {
    /// <summary>Resolves the far distance a frame uploads for <paramref name="defaults"/>.</summary>
    /// <param name="defaults">The definition's render section.</param>
    /// <returns>The authored far distance, or <see cref="SdfFrame.DefaultFarDistance"/> when none is authored.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="defaults"/> is <see langword="null"/>.</exception>
    public static float Resolve(WorldRenderDefaults defaults) {
        ArgumentNullException.ThrowIfNull(argument: defaults);

        return (defaults.FarDistance ?? SdfFrame.DefaultFarDistance);
    }
    /// <summary>Resolves the shadow cascades' reach a frame uploads for <paramref name="defaults"/>: the authored
    /// <c>render.shadowCoverage</c>, or <see cref="SdfShadowCoverage.Default"/> (inactive) when absent.</summary>
    /// <param name="defaults">The definition's render section.</param>
    /// <returns>The coverage.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="defaults"/> is <see langword="null"/>.</exception>
    public static SdfShadowCoverage ResolveShadowCoverage(WorldRenderDefaults defaults) {
        ArgumentNullException.ThrowIfNull(argument: defaults);

        if (defaults.ShadowCoverage is not { } authored) {
            return SdfShadowCoverage.Default;
        }

        return new SdfShadowCoverage(
            Casters: authored.Casters,
            Far: authored.Far,
            Near: authored.Near
        );
    }
    /// <summary>Resolves an authored distant shadow map (<c>render.distantShadows</c> or a quality preset's row) to the one
    /// a frame draws: its reach, texels and light tolerance, the tolerance converted from degrees to radians; off when none
    /// is authored.</summary>
    /// <param name="authored">The authored map, or <see langword="null"/> for none.</param>
    /// <returns>The map.</returns>
    public static SdfDistantShadows ResolveDistantShadows(WorldDistantShadows? authored) => ((authored is { } map)
        ? new SdfDistantShadows(Reach: map.Reach, Texels: map.Texels, TurnRadians: float.DegreesToRadians(degrees: map.TurnDegrees), Frames: map.Frames)
        : default);
    /// <summary>Resolves an authored far cascade rate (<c>render.farShadows</c> or a quality preset's row) to the one a
    /// frame holds the cascade by, the tolerance converted from degrees to radians; every frame when none is
    /// authored.</summary>
    /// <param name="authored">The authored rate, or <see langword="null"/> for none.</param>
    /// <returns>The rate.</returns>
    public static SdfFarShadows ResolveFarShadows(WorldFarShadows? authored) => ((authored is { } rate)
        ? new SdfFarShadows(Hertz: rate.Hertz, TurnRadians: float.DegreesToRadians(degrees: rate.TurnDegrees))
        : SdfFarShadows.EveryFrame);
}
