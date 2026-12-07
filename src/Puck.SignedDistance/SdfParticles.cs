namespace Puck.SignedDistance;

/// <summary>The limits of a frame's generated particles, which the authored emitters, the frame's sampled table and the
/// sky interface's pass block (<c>SdfWorldPackage.ParticleEmitterCount</c>) share.</summary>
public static class SdfParticles {
    /// <summary>The most particle emitters one frame draws.</summary>
    public const int MaxEmitters = 8;
    /// <summary>The most particles one particle throws where it lands.</summary>
    public const int MaxBurst = 8;
    /// <summary>The most particles one frame's emitters generate together in a view: the particle pass's ceiling, which a
    /// quality row's budget (<see cref="SdfParticleQuality.Budget"/>) may lower and never raise.</summary>
    public const int MaxParticles = (1 << 18);
}

/// <summary>The particles one view draws on a device: how many its emitters may generate together, and how fine the light
/// they add is.</summary>
/// <param name="Budget">The most particles the view's emitters generate together, shared out by need, from
/// <see cref="MinBudget"/> through <see cref="SdfParticles.MaxParticles"/>.</param>
/// <param name="LightTexel">The output pixels a texel of the particles' light spans along each side: 1 draws a particle as
/// thin as a pixel at four times the buffer and its atomics, 2 draws it at least two pixels wide.</param>
public sealed record SdfParticleQuality(int Budget = SdfParticles.MaxParticles, int LightTexel = 2) {
    /// <summary>The fewest particles a budget allows.</summary>
    public const int MinBudget = 1024;

    /// <summary>Gets the neutral engine default when a world or quality row omits <c>particles</c>: the whole ceiling, at
    /// two pixels a texel.</summary>
    public static SdfParticleQuality Default { get; } = new();

    /// <summary>Returns why the setting cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal(string path) {
        if ((Budget < MinBudget) || (Budget > SdfParticles.MaxParticles)) {
            return $"{path}.budget must be from {MinBudget} through {SdfParticles.MaxParticles}.";
        }
        if (LightTexel is not (1 or 2)) {
            return $"{path}.lightTexel must be 1 or 2.";
        }
        return null;
    }
}
