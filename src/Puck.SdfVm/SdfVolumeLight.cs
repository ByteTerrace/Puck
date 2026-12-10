using System.Numerics;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>The scene's light about each bounded medium a residency's volume table holds, gathered once per world: the
/// irradiance volume's camera sample at each medium's posed centre (<see cref="SdfMeshIrradiance.TryReadSample"/>), which
/// <see cref="SdfWorldTables"/> packs into the medium's rows for <c>shade/shade-volumes.hlsli</c> to scatter. A medium
/// whose centre has not been sampled yet holds the light it last read at the same entry while the volume still reaches
/// that sample (<see cref="SdfCameraSampleHold{T}"/>), or none.</summary>
public sealed class SdfVolumeLight {
    [System.Runtime.CompilerServices.InlineArray(3)]
    private struct MediumRows { private Vector4 m_first; }

    // Per medium: +Y, -Y and the mean of the four sides, RGB in nits, then the sky its centre sees open; each held under
    // the reach of the sample it was read from.
    private SdfCameraSampleHold<MediumRows>[] m_media = [];
    // The rows RowsOf hands out, copied from a hold that stands.
    private Vector4[] m_read = [];
    private SdfMeshIrradiance? m_irradiance;
    private int m_count;

    /// <summary>Gets how many media the latest <see cref="Stage"/> lit.</summary>
    public int Count => m_count;

    /// <summary>Reads the light of each medium the volume table holds from the irradiance volume's latest sample.</summary>
    /// <param name="frame">The frame whose media are lit.</param>
    /// <param name="held">The indices into <paramref name="frame"/>'s <see cref="SdfFrame.Volumes"/> the volume table
    /// holds, entry for entry (<see cref="SdfWorldTables.HeldVolumesOf"/>).</param>
    /// <param name="irradiance">The residency's irradiance volume.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="irradiance"/> is
    /// <see langword="null"/>.</exception>
    public void Stage(SdfFrame frame, ReadOnlySpan<int> held, SdfMeshIrradiance irradiance) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: irradiance);

        var volumes = frame.Volumes;

        ArrayCapacity.EnsureLength(ref m_media, held.Length);
        ArrayCapacity.EnsureLength(ref m_read, (held.Length * 3));
        Span<Vector3> axes = stackalloc Vector3[6];

        for (var index = 0; (index < held.Length); index++) {
            if ((volumes[held[index]].PosedBy(transforms: frame.DynamicTransforms) is { } posed) &&
                irradiance.TryReadSample(light: axes, position: posed.Center, skyVisibility: out var open, reach: out var reach)) {
                var rows = new MediumRows();

                rows[0] = new Vector4(axes[2], open);
                rows[1] = new Vector4(axes[3], 0f);
                rows[2] = new Vector4(((axes[0] + axes[1] + axes[4] + axes[5]) * 0.25f), 0f);
                m_media[index].Hold(reach: reach, value: rows);
            } else if (index >= m_count) {
                m_media[index] = default;
            }
        }
        m_irradiance = irradiance;
        m_count = held.Length;
    }
    /// <summary>Returns a medium's three packed rows: the light along +Y with the open sky share in W, along -Y, and the
    /// four sides' mean, RGB in nits.</summary>
    /// <param name="index">The medium's entry in the volume table the latest stage lit.</param>
    /// <returns>The rows, or none for an index the latest stage did not light or whose sample the irradiance volume has
    /// since dropped (<see cref="SdfMeshIrradiance.CameraSampleReach"/>).</returns>
    public ReadOnlySpan<Vector4> RowsOf(int index) {
        if ((((uint)index) >= ((uint)m_count)) || (m_irradiance is not { } irradiance) || !m_media[index].TryRead(irradiance: irradiance, value: out var rows)) { return default; }

        var read = m_read.AsSpan(start: (index * 3), length: 3);

        ((ReadOnlySpan<Vector4>)rows).CopyTo(destination: read);
        return read;
    }
}
