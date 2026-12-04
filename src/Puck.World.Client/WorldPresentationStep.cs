namespace Puck.World.Client;

/// <summary>
/// Steps a presentation clock from one frame to the next: the seconds it moved since the frame before, which an easer
/// or an animation advances by. A clock that stands still (a paused world) or moves back (a restored or replaced world)
/// steps nothing, and the first frame read steps nothing.
/// </summary>
/// <remarks>A mutable value: hold it in a field and step it in place.</remarks>
public struct WorldPresentationStep {
    private double m_seconds;
    private bool m_started;

    /// <summary>Steps the clock to the seconds it reads this frame.</summary>
    /// <param name="seconds">The clock's reading this frame, in seconds.</param>
    /// <returns>The seconds the clock moved since the previous reading, never negative; zero for the first.</returns>
    public float Advance(double seconds) {
        var delta = (m_started ? Math.Max(val1: 0d, val2: (seconds - m_seconds)) : 0d);

        m_seconds = seconds;
        m_started = true;

        return ((float)delta);
    }
}
