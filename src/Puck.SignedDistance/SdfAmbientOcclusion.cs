using System.Text.Json.Serialization;

namespace Puck.SignedDistance;

/// <summary>The screen-space obscurance profile. Zero radius or strength disables it.</summary>
/// <param name="Radius">The maximum search radius in world units.</param>
/// <param name="Strength">The exponential visibility falloff per unit of measured obscurance.</param>
/// <param name="DistanceShare">The largest search radius as a fraction of the distance to the surface. Zero leaves the
/// world-space radius unchanged.</param>
public readonly record struct SdfAmbientOcclusion(float Radius, float Strength, float DistanceShare = 0f) {
    /// <summary>Whether the profile can change visibility.</summary>
    [JsonIgnore]
    public bool IsEnabled => ((Radius > 0f) && (Strength > 0f));
}
