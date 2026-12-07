using System.Numerics;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Presentation;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The sky the irradiance volume's open rays see, read from one projection of a sky environment map: the map's
/// mean radiance over each hit texel (<see cref="SdfMeshProbeDepth.SkyRadiance"/>), its brightest texel, the label of the
/// sources the projection read and the projection's publication. A residency's tables make one from each completed
/// copy of their environment producer's map (<see cref="SdfWorldTables.SkyReading"/>); a reading is immutable, and a
/// new projection is a new reading, so the volume compares readings by reference.</summary>
public sealed class SdfSkyReading {
    private readonly Vector3[] m_radiance;

    private SdfSkyReading(Vector3[] radiance, float peakLuminance, DeliveryLabel label, ReferenceRevision publication) {
        m_radiance = radiance;
        PeakLuminance = peakLuminance;
        Label = label;
        Publication = publication;
    }

    /// <summary>Gets the sky's mean radiance over each hit texel's solid angle, in nits, before any gain:
    /// <see cref="SdfMeshProbeDepth.HitCount"/> colours.</summary>
    public ReadOnlySpan<Vector3> Radiance => m_radiance;
    /// <summary>Gets the brightest luminance, in nits, of any texel of the map the reading was made from.</summary>
    public float PeakLuminance { get; }
    /// <summary>Gets the label of the sources the projection read: the spans of the panoramas' images, public for a sky
    /// that reads none.</summary>
    public DeliveryLabel Label { get; }
    /// <summary>Gets the projection the reading was copied from: its owner and its submission sequence.</summary>
    public ReferenceRevision Publication { get; }

    /// <summary>Makes a reading from a map.</summary>
    /// <param name="map">The map, <see cref="SdfSkyEnvironment.Texels"/> colours in nits, row after row, as
    /// <see cref="SdfSkyEnvironment.Render"/> writes it and the device's map's first plane holds it.</param>
    /// <param name="label">The label of the sources the map was projected from.</param>
    /// <param name="publication">The projection the map belongs to.</param>
    /// <returns>The reading, which copies what it keeps.</returns>
    /// <exception cref="ArgumentException"><paramref name="map"/> holds other than <see cref="SdfSkyEnvironment.Texels"/>
    /// colours.</exception>
    public static SdfSkyReading FromMap(ReadOnlySpan<Vector3> map, DeliveryLabel label, ReferenceRevision publication) {
        if (map.Length != SdfSkyEnvironment.Texels) {
            throw new ArgumentException(message: $"A map holds {SdfSkyEnvironment.Texels} texels; {map.Length} were given.", paramName: nameof(map));
        }

        var radiance = new Vector3[SdfMeshProbeDepth.HitCount];
        var peak = 0f;

        SdfMeshProbeDepth.SkyRadiance(map: map, texels: radiance);
        foreach (var texel in map) { peak = MathF.Max(x: peak, y: SdfPhotometry.LuminanceOf(color: texel)); }
        return new SdfSkyReading(label: label, peakLuminance: peak, publication: publication, radiance: radiance);
    }
}
