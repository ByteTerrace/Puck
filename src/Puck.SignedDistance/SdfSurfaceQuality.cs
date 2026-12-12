namespace Puck.SignedDistance;

/// <summary>The surface and glass shading sample rates and tap budgets: the square of render pixels one ambient-occlusion or
/// shadow-penumbra evaluation serves, the taps each evaluation reads, the tightest filter radius a contact shadow hardens to,
/// and the background samples a frosted glass interface blends across its blur circle.</summary>
/// <param name="AoRate">The edge, in render pixels, of the square cell one ambient-occlusion evaluation serves (1, 2 or 4).</param>
/// <param name="AoSamples">The depth-pyramid rays each ambient-occlusion evaluation marches, from <see cref="MinAoSamples"/>
/// through <see cref="MaxAoSamples"/>.</param>
/// <param name="ShadowSearchRate">The edge, in render pixels, of the square cell one shadow blocker search serves (1, 2 or 4).</param>
/// <param name="ShadowSearchTaps">The shadow-map samples each blocker search reads, from <see cref="MinShadowTaps"/> through
/// <see cref="MaxShadowTaps"/>.</param>
/// <param name="ShadowFilterTaps">The most percentage-closer filter taps a wide penumbra pixel reads, from
/// <see cref="MinShadowTaps"/> through <see cref="MaxShadowTaps"/>; narrower penumbrae take fewer.</param>
/// <param name="ShadowContactTexels">The tightest filter radius, in shadow texels, a contact shadow edge hardens to, within
/// [<see cref="MinContactTexels"/>, <see cref="MaxContactTexels"/>].</param>
/// <param name="GlassFrostTaps">The most background samples a frosted glass interface blends across its blur circle, from 1
/// through <see cref="MaxGlassFrostTaps"/>.</param>
public sealed record SdfSurfaceQuality(
    int AoRate = 2,
    int AoSamples = 6,
    int ShadowSearchRate = 2,
    int ShadowSearchTaps = 8,
    int ShadowFilterTaps = 12,
    float ShadowContactTexels = 1f,
    int GlassFrostTaps = 6
) {
    /// <summary>The fewest depth-pyramid rays an ambient-occlusion evaluation marches.</summary>
    public const int MinAoSamples = 2;
    /// <summary>The most depth-pyramid rays an ambient-occlusion evaluation marches.</summary>
    public const int MaxAoSamples = 32;
    /// <summary>The fewest shadow-map samples a blocker search or penumbra filter takes.</summary>
    public const int MinShadowTaps = 4;
    /// <summary>The most shadow-map samples a blocker search or penumbra filter takes.</summary>
    public const int MaxShadowTaps = 32;
    /// <summary>The smallest contact-hardening filter floor, in shadow texels.</summary>
    public const float MinContactTexels = 0.25f;
    /// <summary>The largest contact-hardening filter floor, in shadow texels.</summary>
    public const float MaxContactTexels = 2f;
    /// <summary>The most background samples a frosted glass interface blends.</summary>
    public const int MaxGlassFrostTaps = 16;

    /// <summary>Gets the neutral engine default when a world or quality row omits <c>surface</c>.</summary>
    public static SdfSurfaceQuality Default { get; } = new();

    /// <summary>Returns the row a reference render takes in place of this one (<see cref="SdfTolerance.Reference"/>):
    /// every evaluation serves its own pixel and reads the most taps a kernel takes, and the contact floor, which is a
    /// look and not a budget, stays as authored.</summary>
    /// <returns>The reference row.</returns>
    public SdfSurfaceQuality AtReference() => (this with {
        AoRate = 1,
        AoSamples = MaxAoSamples,
        ShadowSearchRate = 1,
        ShadowSearchTaps = MaxShadowTaps,
        ShadowFilterTaps = MaxShadowTaps,
        GlassFrostTaps = MaxGlassFrostTaps,
    });

    /// <summary>Returns why the setting cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal(string path) {
        if (AoRate is not (1 or 2 or 4)) {
            return $"{path}.aoRate must be 1, 2 or 4.";
        }
        if ((AoSamples < MinAoSamples) || (AoSamples > MaxAoSamples)) {
            return $"{path}.aoSamples must be from {MinAoSamples} through {MaxAoSamples}.";
        }
        if (ShadowSearchRate is not (1 or 2 or 4)) {
            return $"{path}.shadowSearchRate must be 1, 2 or 4.";
        }
        if ((ShadowSearchTaps < MinShadowTaps) || (ShadowSearchTaps > MaxShadowTaps)) {
            return $"{path}.shadowSearchTaps must be from {MinShadowTaps} through {MaxShadowTaps}.";
        }
        if ((ShadowFilterTaps < MinShadowTaps) || (ShadowFilterTaps > MaxShadowTaps)) {
            return $"{path}.shadowFilterTaps must be from {MinShadowTaps} through {MaxShadowTaps}.";
        }
        if (!float.IsFinite(f: ShadowContactTexels) || (ShadowContactTexels < MinContactTexels) || (ShadowContactTexels > MaxContactTexels)) {
            return $"{path}.shadowContactTexels must lie within [{MinContactTexels}, {MaxContactTexels}].";
        }
        if ((GlassFrostTaps < 1) || (GlassFrostTaps > MaxGlassFrostTaps)) {
            return $"{path}.glassFrostTaps must be from 1 through {MaxGlassFrostTaps}.";
        }

        return null;
    }
}
