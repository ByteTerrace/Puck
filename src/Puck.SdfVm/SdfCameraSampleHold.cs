namespace Puck.SdfVm;

/// <summary>A value a reader derived from the irradiance volume's camera samples and holds across frames (a view's camera
/// light, a bounded medium's light), stamped with the samples' reach it was read under: the reach the read itself returned
/// (<see cref="SdfMeshIrradiance.TrySampleCamera"/>, <see cref="SdfMeshIrradiance.TryReadSample"/>), from the same hold of
/// the volume's gate as the sample. Its one read (<see cref="TryRead"/>) refuses a value of a reach the volume has since
/// left (<see cref="SdfMeshIrradiance.CameraSampleReach"/>), so nothing held outlives the volume dropping its camera
/// samples, at an epoch era's start or a withdrawal of its light.</summary>
/// <typeparam name="T">The held value.</typeparam>
public struct SdfCameraSampleHold<T> {
    private T m_value;
    // The reach the value was read under, zero while nothing is held: a volume's reach starts at one.
    private long m_reach;

    /// <summary>Holds a value derived from a camera sample.</summary>
    /// <param name="reach">The reach the sample's read returned.</param>
    /// <param name="value">The value.</param>
    public void Hold(long reach, T value) {
        m_value = value;
        m_reach = reach;
    }
    /// <summary>Replaces the held value, keeping the reach it was read under, while the volume still reaches it.</summary>
    /// <param name="irradiance">The irradiance volume the samples were read from.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether a value stood and was replaced; <see langword="false"/> leaves nothing held.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="irradiance"/> is <see langword="null"/>.</exception>
    public bool TryReplace(SdfMeshIrradiance irradiance, T value) {
        if (!TryRead(irradiance: irradiance, value: out _)) { return false; }
        m_value = value;
        return true;
    }
    /// <summary>Reads the held value while the volume still reaches the samples it was derived from.</summary>
    /// <param name="irradiance">The irradiance volume the samples were read from.</param>
    /// <param name="value">The held value, or the default when this returns <see langword="false"/>.</param>
    /// <returns>Whether a value is held under the volume's current reach; <see langword="false"/> for none, or for one
    /// held from samples the volume has since dropped, which is forgotten.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="irradiance"/> is <see langword="null"/>.</exception>
    public bool TryRead(SdfMeshIrradiance irradiance, out T value) {
        ArgumentNullException.ThrowIfNull(argument: irradiance);
        if ((m_reach != 0L) && (m_reach == irradiance.CameraSampleReach)) {
            value = m_value;
            return true;
        }
        m_value = default!;
        m_reach = 0L;
        value = default!;
        return false;
    }
}
