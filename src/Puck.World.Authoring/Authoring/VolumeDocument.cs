using Puck.Abstractions.Documents;
using System.Numerics;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.Maths;

namespace Puck.World.Authoring;

/// <summary>One local-density emission ramp stop.</summary>
public sealed record VolumeDensityStopDocument(float Density, string Color);
/// <summary>A bounded participating medium carried beside a creation's shapes. Its parent names a shape frame,
/// or null for the creation root; Position and Rotation are in that frame, about the parent shape's rest position and
/// turned by its rest rotation, so a parented volume is authored relative to its shape. Ramp is evaluated against local density before ray integration.
/// Disabled volumes are omitted by static and animated emission. Cloud volumes use Width as noise-cell size;
/// Coverage and Softness control their density threshold and transition width. The scene lights the medium: Scatter, in
/// [0, 1], is its albedo, the share of its extinction that scatters the light about it toward the eye (absent,
/// <see cref="SdfVolume.DefaultScatter"/>; zero shows only its emission), and Phase, in (-1, 1), the anisotropy it scatters
/// the light-casting bodies' light by (absent, zero: alike every way). Axis, Spread,
/// Fade, NoiseScale and NoiseDepth are flow-only controls: a flow's Width is its radius at the mouth, Spread its radius at
/// the far end as a share of Width (absent, zero: the column tapers to a point), Fade the power of the remaining axial
/// share its density falls by (absent, one: linearly to nothing), NoiseScale its noise-cell size in creation units
/// (absent, Width), and NoiseDepth, in [0, 1], the share of its density the noise modulates (absent, one: all of
/// it). Intensity is the luminance, in nits per unit of path, the ramp's colour emits at full density: a ray crossing a
/// unit of a fully dense, unabsorbing medium of white colour gains that luminance.</summary>
public sealed record VolumeDocument([property: JsonRequired] string Kind, [property: JsonRequired] DocumentVector3 Position,
    [property: JsonRequired] DocumentQuaternion Rotation, [property: JsonRequired] DocumentVector3 HalfExtent,
    [property: JsonRequired] IReadOnlyList<VolumeDensityStopDocument> Ramp, string? Parent = null,
    float? Axis = null, float? Width = null, float? Speed = null, uint? Seed = null, int? Steps = null,
    float? Intensity = null, float? Extinction = null, float? PulseAmplitude = null, float? PulseFrequency = null,
    [property: DocumentRenderLane] int? IntensityLane = null, bool Enabled = true, float? Coverage = null, float? Softness = null, float? Scatter = null,
    float? Spread = null, float? Fade = null, float? NoiseScale = null, float? NoiseDepth = null, float? Phase = null) {
    /// <summary>The bounded three-dimensional cloud density family.</summary>
    public const string CloudKind = "cloud";
    /// <summary>The default absorption coefficient.</summary>
    public const float DefaultExtinction = 1f;
    /// <summary>The default emission, in nits per unit of path.</summary>
    public const float DefaultIntensity = 1f;
    /// <summary>The default advection speed in creation units per second.</summary>
    public const float DefaultSpeed = 1f;
    /// <summary>The default integration step count.</summary>
    public const int DefaultSteps = 32;
    /// <summary>The default width relative to the X half extent.</summary>
    public const float DefaultWidthShare = 1f;
    /// <summary>The admitted density family.</summary>
    public const string FlowKind = "flow";

    /// <summary>Gets the softness a cloud volume admits: at least <see cref="SdfSky.MinCloudSoftness"/>, whose
    /// argument covers the volume kernel's band, and at most one.</summary>
    public static WorldValueDomain SoftnessDomain { get; } = new(
        Maximum: 1f,
        Minimum: SdfSky.MinCloudSoftness
    );
    /// <summary>Whether the family is supported.</summary>
    public bool IsKnownKind => (Kind is FlowKind or CloudKind);

    // Each document's resolved ramp, made once: an animated volume resolves every frame, and the ramp depends on the
    // document alone. Keyed by reference, so a record equal by value does not share another's.
    private static readonly Puck.Abstractions.CodeDerivedTable<VolumeDocument, SdfDensityStop[]> Ramps = new();

    /// <summary>Resolves the volume in the supplied parent frame and uniform scale.</summary>
    public SdfVolume ToVolume(int dynamicSlot, Vector3 origin, Quaternion rotation, float scale) => new(
        ((Kind == CloudKind)
        ? SdfVolumeKind.Cloud
        : SdfVolumeKind.Flow),
        (origin + Vector3.Transform(
            (Position.Value * scale),
            rotation
        )),
        Quaternion.Normalize(value: (rotation * Rotation.Value)),
        (HalfExtent.Value * scale),
        dynamicSlot,
        ((Axis ?? (2f * HalfExtent.Y)) * scale),
        ((Width ?? (DefaultWidthShare * HalfExtent.X)) * scale),
        ((Speed ?? DefaultSpeed) * scale),
        (Seed ?? 0u),
        (Steps ?? DefaultSteps),
        Ramps.GetValue(key: this, derive: static volume => [.. volume.Ramp.Select(selector: s => new SdfDensityStop(
            s.Density,
            (HexColor.TryParse(color: out var color, value: s.Color) ? color.ToScene().Linear : Vector3.One)
        ))]),
        (Intensity ?? DefaultIntensity),
        (Extinction ?? DefaultExtinction),
        (PulseAmplitude ?? 0f),
        (PulseFrequency ?? 0f),
        IntensityLane,
        (Coverage ?? 0.55f),
        (Softness ?? 0.18f),
        (Scatter ?? SdfVolume.DefaultScatter),
        (Spread ?? 0f),
        (Fade ?? 1f),
        (NoiseScale * scale),
        (NoiseDepth ?? 1f),
        (Phase ?? 0f)
    );
}
