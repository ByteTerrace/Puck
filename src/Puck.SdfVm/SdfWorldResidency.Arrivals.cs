namespace Puck.SdfVm;

public sealed partial class SdfWorldResidency {
    private readonly List<SdfViewSnapshot> m_arrivals = [];
    private bool m_heldArrivals;
    private bool m_speculative;
    private long m_approaches;
    private long m_cancellations;

    /// <summary>The extra travel time allowed for restoring parked tables and light, in seconds.</summary>
    public float WakeLeadSeconds => IsParked ? MathF.Max(0.5f, (float)Parking.WakeHoldSeconds) : 0f;

    internal bool ArrivalDemand => m_arrivals.Count != 0 || m_heldArrivals;
    // Leave room for queued submissions to retire before a ten-second turn-away
    // interval ends. Active seats and other displayed consumers always keep the world.
    internal bool UnusedPrediction => m_speculative && !m_heldArrivals && !Occupied && !Observed && m_clock is { } clock &&
        clock.GetElapsedTime(Math.Max(m_wantedAt, m_observedAt)).TotalSeconds >= 3d;

    internal void Anticipate(string consumer, in SdfViewSnapshot arrival, float metres) {
        if (m_arrivals.Count == 0 && !m_heldArrivals) { m_approaches++; }
        m_arrivals.Add(arrival);
        m_speculative = true;
        Want(consumer, "velocity", metres);
    }

    private void BeginArrivals() {
        if (Occupied) { m_speculative = false; }
        m_arrivals.Clear();
    }

    private SdfDisplayDemand CaptureDemand(SdfFrame frame) {
        if (!ArrivalDemand) { return frame.CaptureDemandIfNeeded(m_height, m_lastDisplayDemand); }
        if (m_heldArrivals && m_arrivals.Count == 0 && !Occupied) { m_cancellations++; }
        m_heldArrivals = m_arrivals.Count != 0;
        // A forecast participates in the same immutable demand as the mesh bake
        // and the light volume. It creates neither a render slot nor a second tick.
        return frame.CaptureDisplayDemand(m_height, m_lastDisplayDemand, m_arrivals);
    }
}
