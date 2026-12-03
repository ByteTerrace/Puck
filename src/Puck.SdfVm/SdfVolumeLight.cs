using System.Numerics;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>The scene's light about each bounded medium of a residency's frame, gathered once per world: the irradiance
/// volume's camera sample at each medium's posed centre (<see cref="SdfMeshIrradiance.TryReadSample"/>), which
/// <see cref="SdfWorldTables"/> packs into the medium's rows for <c>shade/shade-volumes.hlsli</c> to scatter. A medium
/// whose centre has not been sampled yet holds the light it last read at the same index, or none.</summary>
public sealed class SdfVolumeLight {
    // Per medium: +Y, -Y and the mean of the four sides, RGB in nits, then the sky its centre sees open.
    private Vector4[] m_rows = [];
    private int m_count;

    /// <summary>Gets how many media the latest <see cref="Stage"/> lit.</summary>
    public int Count => m_count;

    /// <summary>Reads each medium's light from the irradiance volume's latest sample.</summary>
    /// <param name="frame">The frame whose media are lit.</param>
    /// <param name="irradiance">The residency's irradiance volume.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="irradiance"/> is
    /// <see langword="null"/>.</exception>
    public void Stage(SdfFrame frame, SdfMeshIrradiance irradiance) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: irradiance);

        var volumes = frame.Volumes;
        var held = m_count;

        ArrayCapacity.EnsureLength(ref m_rows, (volumes.Count * 3));
        Span<Vector3> axes = stackalloc Vector3[6];

        for (var index = 0; (index < volumes.Count); index++) {
            var at = (index * 3);

            if ((volumes[index].PosedBy(transforms: frame.DynamicTransforms) is { } posed) &&
                irradiance.TryReadSample(light: axes, position: posed.Center, skyVisibility: out var open)) {
                m_rows[at] = new Vector4(axes[2], open);
                m_rows[(at + 1)] = new Vector4(axes[3], 0f);
                m_rows[(at + 2)] = new Vector4(((axes[0] + axes[1] + axes[4] + axes[5]) * 0.25f), 0f);
            } else if (index >= held) {
                m_rows.AsSpan(start: at, length: 3).Clear();
            }
        }
        m_count = volumes.Count;
    }
    /// <summary>Returns a medium's three packed rows: the light along +Y with the open sky share in W, along -Y, and the
    /// four sides' mean, RGB in nits.</summary>
    /// <param name="index">The medium's index in the staged frame's volumes.</param>
    /// <returns>The rows, or zero rows for an index the latest stage did not light.</returns>
    public ReadOnlySpan<Vector4> RowsOf(int index) => ((((uint)index) < ((uint)m_count)) ? m_rows.AsSpan(start: (index * 3), length: 3) : default);
}
