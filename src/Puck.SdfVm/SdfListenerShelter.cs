namespace Puck.SdfVm;

/// <summary>
/// The listener's shelter as the world's shadow solution reads it: the share of the cover entry's texels about the
/// listener (<see cref="SdfFrameContent.Listener"/>) that hold a caster between the listener and the way a landing field
/// falls (<see cref="SdfMeshShadowCascades.CoverEntry"/>). A producer hands its frames one instance
/// (<see cref="SdfFrameContent.Shelter"/>) and reads it back; the residency that renders the frame publishes each reading
/// once the upload that copied it is known complete, a frame or two behind the frame that asked. Presentation only: a
/// speaker's gain follows it (<c>listener.sheltered</c>).
/// </summary>
public sealed class SdfListenerShelter {
    /// <summary>The radius, in metres, of the disc about the listener whose texels the reading weighs: about a person's
    /// reach, so a listener a step under an eave hears the roof and one in the open yard hears the sky.</summary>
    public const float Radius = 1.5f;

    private float m_sheltered;
    private long m_readings;

    /// <summary>Gets the latest reading, from zero (open to the falling field, or no reading yet) to one (wholly
    /// covered); zero again while the frame carries no cover or no listener.</summary>
    public float Sheltered => Volatile.Read(location: ref m_sheltered);
    /// <summary>Gets the readings published so far.</summary>
    public long Readings => Interlocked.Read(location: ref m_readings);

    /// <summary>Publishes a reading.</summary>
    /// <param name="sheltered">The share of the texels about the listener that are covered; clamped to <c>[0, 1]</c>, and
    /// a value that is not finite reads as open.</param>
    internal void Publish(float sheltered) {
        Volatile.Write(location: ref m_sheltered, value: (float.IsFinite(f: sheltered) ? Math.Clamp(value: sheltered, min: 0f, max: 1f) : 0f));
        _ = Interlocked.Increment(location: ref m_readings);
    }
}
