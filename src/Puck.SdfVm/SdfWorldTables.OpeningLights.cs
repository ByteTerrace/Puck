using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Presentation;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The light an opening (<see cref="SdfScreenFace.Opening"/>, a window or portal onto another place) sends a
/// room: its face as one emitting patch the irradiance volume samples, and the mean of what its picture shows, in nits,
/// as the screens' emission reduction last measured it.</summary>
/// <param name="Patch">The opening's face: its centre, its facing times its area, and its area. Its material is unused.</param>
/// <param name="Radiance">The picture's mean linear radiance, in nits.</param>
public readonly record struct SdfOpeningLight(SdfMeshEmitter Patch, Vector3 Radiance);

// An opening shows light that came from elsewhere, so it lights the room as indirect light: the irradiance volume samples
// it as an emitting patch (SdfMeshIrradiance.Lighting.Capture), softly and at the volume's relight rate, and no view's
// light walk visits it (PackFaceLights gives its slot no face light). The volume reads the picture's mean on the CPU, so
// the screens' reduction is read back as it completes (ReadScreenMeans), a few frames behind the picture, which the
// volume's own lag far exceeds.
public sealed partial class SdfWorldTables {
    private readonly Vector3[] m_screenMeans = new Vector3[MaxScreenSurfaces];
    private readonly Vector4[] m_openingWindows = new Vector4[MaxScreenSurfaces];
    // The label of what the means were reduced from in the openings' slots: the copy read back last carries it
    // (ReadScreenMeans), and the settle clears the means with it when the latch refuses it (SettleLightingPublications).
    private DeliveryLabel m_screenMeansLabel = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);
    private readonly SdfOpeningLight[] m_openingLights = new SdfOpeningLight[MaxScreenSurfaces];
    // The resident slots whose face is an opening, as the latest pack found them (PackScreenReaches).
    private UInt128 m_screenOpenings;
    private int m_openingLightCount;

    /// <summary>Gets the openings that light the room this frame: each resident opening that shows a bound source and that
    /// no transform provider carries (a moving face is not sampled, as a light riding a dynamic transform is not traced),
    /// with its picture's latest measured mean. Valid until the next pack.</summary>
    public ReadOnlySpan<SdfOpeningLight> OpeningLights => m_openingLights.AsSpan(start: 0, length: m_openingLightCount);
    /// <summary>Gets the label of what <see cref="OpeningLights"/> were measured from: the spans of the sources the
    /// openings showed when the reduction their means were read back from was recorded, public when no opening lights the
    /// room. The irradiance volume carries it into the light it relights under them. Valid until the next pack.</summary>
    public DeliveryLabel OpeningLightsLabel { get; private set; } = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);

    // Whether a bound opening reads the screens' reduction back (ReadScreenMeans).
    internal bool ReadsScreenMeans => ((m_screenOpenings & m_screenBound) != UInt128.Zero);

    // What a copy of the screens' means is read against: the tables it lands in and the label of the reduction it copied.
    internal readonly record struct ScreenMeansReading(SdfWorldTables Tables, DeliveryLabel Label, Vector4[] Windows);

    // Reads a completed copy of the screens' emission reduction (SdfScreenEmission: one float4 a slot, its mean in nits),
    // which replaces every slot's mean, so the means carry that reduction's label alone.
    internal void ReadScreenMeans(ReadOnlySpan<byte> bytes, DeliveryLabel label, ReadOnlySpan<Vector4> windows) {
        const int Stride = (4 * sizeof(float));

        if (!label.Allows(DeliveryLatch.Capture())) { return; }
        windows.CopyTo(m_openingWindows);
        m_screenMeansLabel = label;
        for (var slot = 0; (slot < m_screenMeans.Length) && (((slot + 1) * Stride) <= bytes.Length); slot++) {
            var record = bytes.Slice(start: (slot * Stride), length: Stride);

            m_screenMeans[slot] = new Vector3(
                x: BinaryPrimitives.ReadSingleLittleEndian(source: record),
                y: BinaryPrimitives.ReadSingleLittleEndian(source: record[sizeof(float)..]),
                z: BinaryPrimitives.ReadSingleLittleEndian(source: record[(2 * sizeof(float))..]));
        }
    }
    // Collects the openings that light the room from the settled slots, their faces and the latest measured means.
    private void PackOpeningLights() {
        var count = 0;

        foreach (var slot in BitWords.Members(mask: ((m_screenOpenings & m_screenBound) & ~m_screenCarried))) {
            var mean = m_screenMeans[slot];

            if (!(SdfPhotometry.LuminanceOf(color: mean) > 0f) || !float.IsFinite(f: (mean.X + mean.Y + mean.Z))) { continue; }

            var (origin, right, up, extent) = ScreenFrameOf(screen: slot);
            var facing = Vector3.Cross(vector1: right, vector2: up);
            var length = facing.Length();
            // Each mean describes the rendered part of this opening. Mirroring
            // changes its sampling direction, never the emitter's facing.
            var window = m_openingWindows[slot];
            origin += right * (extent.X * (window.X + window.Z - 1f))
                - up * (extent.Y * (window.Y + window.W - 1f));
            var area = 4f * extent.X * extent.Y * MathF.Abs(window.Z - window.X) * (window.W - window.Y);

            if (!(length > 0f) || !(area > 0f)) { continue; }
            m_openingLights[count++] = new SdfOpeningLight(Patch: new SdfMeshEmitter(Area: area, Centroid: origin, Material: -1, Normal: ((facing / length) * area)), Radiance: mean);
        }
        m_openingLightCount = count;
        OpeningLightsLabel = ((count > 0) ? m_screenMeansLabel : DeliveryLabel.ForSource(source: DeliveryPublicSource.Host));
    }
    // Forgets the means and their label, so no opening lights the room until a reduction is read back again.
    private void ForgetScreenMeans() {
        Array.Clear(array: m_screenMeans);
        m_screenMeansLabel = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);
    }
}
