using System.Buffers.Binary;
using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm.Tests;

// What a device-free rig's environment producer reduces a candidate to: the CPU reference's coefficients of the frame's
// sky (SdfSkyEnvironment.Render and Project), packed as the tables pack it, which the device's candidate reduction
// matches (SdfSkyEnvironmentDeviceLawTests). A rig whose device runs no kernel hands these to the host's decision in the
// device's place, so the decision it makes is the World's own. The last sky's coefficients are kept, since a rig asks for
// them every frame and the sky changes rarely.
internal sealed class SdfSkyCandidateModel {
    private readonly SdfSkyLayer[] m_layers = new SdfSkyLayer[SdfSky.MaxLayers];
    private readonly SdfSkyLayer[] m_keptLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    private readonly Vector3[] m_map = new Vector3[SdfSkyEnvironment.Texels];
    private readonly Vector3[] m_coefficients = new Vector3[SdfSkyEnvironment.CoefficientCount];
    private readonly byte[] m_bytes = new byte[SdfSkyEnvironment.CoefficientBytes];
    private SdfSkyBlock m_keptBlock;
    private bool m_kept;

    // The candidate's coefficients as the device writes them: nine records of four little-endian floats, the three
    // channels and a zero (sdf-sky-environment-reduce.hlsli); zeros for a sky with a lit panorama, which the CPU reference
    // does not sample.
    public ReadOnlySpan<byte> Of(SdfFrame frame) {
        frame.Sky.Pack(lights: frame.Lights, farDistance: frame.FarDistance, details: new SdfSkyDetails(), block: out var block, layers: m_layers);
        if (m_kept && SdfSkyEnvironment.SameMap(block: block, layers: m_layers, otherBlock: m_keptBlock, otherLayers: m_keptLayers)) { return m_bytes; }
        m_keptBlock = block;
        m_layers.CopyTo(array: m_keptLayers, index: 0);
        m_kept = true;
        Array.Clear(array: m_bytes);
        if (SdfSkyEnvironmentRefresh.HasImages(block: in block, layers: m_layers)) { return m_bytes; }
        SdfSkyEnvironment.Render(block: in block, layers: m_layers, map: m_map);
        SdfSkyEnvironment.Project(coefficients: m_coefficients, map: m_map);
        for (var index = 0; (index < m_coefficients.Length); index++) {
            var record = m_bytes.AsSpan(start: (index * 16));

            BinaryPrimitives.WriteSingleLittleEndian(destination: record, value: m_coefficients[index].X);
            BinaryPrimitives.WriteSingleLittleEndian(destination: record[4..], value: m_coefficients[index].Y);
            BinaryPrimitives.WriteSingleLittleEndian(destination: record[8..], value: m_coefficients[index].Z);
        }
        return m_bytes;
    }
}
