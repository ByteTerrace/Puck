namespace Puck.SignedDistance;

/// <summary>The limits of a frame's generated particles, which the authored emitters, the frame's sampled table and the
/// sky interface's pass block (<c>SdfWorldPackage.ParticleEmitterCount</c>) share.</summary>
public static class SdfParticles {
    /// <summary>The most particle emitters one frame draws.</summary>
    public const int MaxEmitters = 8;
}
