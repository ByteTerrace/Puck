namespace Puck.SignedDistance;

/// <summary>The surface shading's authored look: the tightest filter radius a contact shadow hardens to. How many taps an
/// ambient-occlusion or shadow-penumbra evaluation reads, and how many background samples a frosted glass interface
/// blends, are no settings: each is what the view's tolerance asks of its term (<see cref="SdfTolerance.Taps"/>), from
/// the term's least count through the count that holds one display level. The square of render pixels one evaluation
/// serves is the tolerance's too (<see cref="SdfTolerance.LightCell"/>).</summary>
/// <param name="ShadowContactTexels">The tightest filter radius, in shadow texels, a contact shadow edge hardens to, within
/// [<see cref="MinContactTexels"/>, <see cref="MaxContactTexels"/>].</param>
public sealed record SdfSurfaceQuality(float ShadowContactTexels = 1f) {
    /// <summary>The fewest depth-pyramid rays an ambient-occlusion evaluation marches.</summary>
    public const int MinAoSamples = 2;
    /// <summary>The depth-pyramid rays an ambient-occlusion evaluation marches to hold one display level.</summary>
    public const int MaxAoSamples = 32;
    /// <summary>The fewest shadow-map samples a blocker search or penumbra filter takes.</summary>
    public const int MinShadowTaps = 4;
    /// <summary>The shadow-map samples a blocker search, or the filter of a wide penumbra, takes to hold one display
    /// level.</summary>
    public const int MaxShadowTaps = 32;
    /// <summary>The smallest contact-hardening filter floor, in shadow texels.</summary>
    public const float MinContactTexels = 0.25f;
    /// <summary>The largest contact-hardening filter floor, in shadow texels.</summary>
    public const float MaxContactTexels = 2f;
    /// <summary>The background samples a frosted glass interface's widest blur circle blends to hold one display
    /// level.</summary>
    public const int MaxGlassFrostTaps = 16;

    /// <summary>Gets the neutral engine default when a world or quality row omits <c>surface</c>.</summary>
    public static SdfSurfaceQuality Default { get; } = new();

    /// <summary>Returns the depth-pyramid rays each ambient-occlusion evaluation marches under a tolerance.</summary>
    /// <param name="tolerance">The view's tolerance.</param>
    /// <returns>The rays, from <see cref="MinAoSamples"/> through <see cref="MaxAoSamples"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tolerance"/> is <see langword="null"/>.</exception>
    public static int AoSamples(SdfTolerance tolerance) {
        ArgumentNullException.ThrowIfNull(argument: tolerance);

        return tolerance.Taps(bound: MaxAoSamples, least: MinAoSamples);
    }
    /// <summary>Returns the shadow-map samples a blocker search reads, and the most a wide penumbra's filter reads, under
    /// a tolerance; a narrower penumbra's filter takes fewer.</summary>
    /// <param name="tolerance">The view's tolerance.</param>
    /// <returns>The taps, from <see cref="MinShadowTaps"/> through <see cref="MaxShadowTaps"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tolerance"/> is <see langword="null"/>.</exception>
    public static int ShadowTaps(SdfTolerance tolerance) {
        ArgumentNullException.ThrowIfNull(argument: tolerance);

        return tolerance.Taps(bound: MaxShadowTaps, least: MinShadowTaps);
    }
    /// <summary>Returns the most background samples a frosted glass interface blends across its blur circle under a
    /// tolerance; a smaller circle takes fewer.</summary>
    /// <param name="tolerance">The view's tolerance.</param>
    /// <returns>The taps, from 1 through <see cref="MaxGlassFrostTaps"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tolerance"/> is <see langword="null"/>.</exception>
    public static int GlassFrostTaps(SdfTolerance tolerance) {
        ArgumentNullException.ThrowIfNull(argument: tolerance);

        return tolerance.Taps(bound: MaxGlassFrostTaps, least: 1);
    }

    /// <summary>Returns why the setting cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal(string path) =>
        ((!float.IsFinite(f: ShadowContactTexels) || (ShadowContactTexels < MinContactTexels) || (ShadowContactTexels > MaxContactTexels))
            ? $"{path}.shadowContactTexels must lie within [{MinContactTexels}, {MaxContactTexels}]."
            : null);
}
