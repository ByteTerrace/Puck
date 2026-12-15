using Puck.Abstractions.Presentation;

namespace Puck.SdfVm;

public sealed partial class SdfWorldPasses {
    private readonly record struct Approach(string Producer, SdfViewSnapshot View, float Metres, float Seconds, DeliveryLabel Route, bool Home);
    private readonly Dictionary<string, Approach> m_approaches = new(StringComparer.Ordinal);

    /// <summary>Offers a mapped arrival during camera placement. The closest crossing in time wins for
    /// each seat. Resolving a residency waits until the host is out of its own capture.</summary>
    /// <param name="producer">The window the seat approaches.</param>
    /// <param name="consumer">The seat's view instance.</param>
    /// <param name="arrival">The predicted eye in the destination world.</param>
    /// <param name="metres">The straight travel remaining.</param>
    /// <param name="seconds">The time to crossing.</param>
    /// <param name="route">The delivery spans of the mapped window.</param>
    /// <param name="shared">An already-known shared environment, if the portal leads home.</param>
    public void Forecast(string producer, string consumer, in SdfViewSnapshot arrival, float metres, float seconds, DeliveryLabel route, SdfWorldResidency? shared = null) {
        if (!m_approaches.TryGetValue(consumer, out var prior) || seconds < prior.Seconds) {
            m_approaches[consumer] = new(producer, arrival, metres, seconds, route, shared is not null && ReferenceEquals(shared, m_host));
        }
    }

    /// <summary>After sight placement, a return to the host can wake it before its
    /// own capture decides whether to publish. An unseen home window may not have
    /// a filmed view index yet. This looks up no view and prepares no residency.</summary>
    public void ForecastHome() {
        if (m_approaches.Count == 0 || m_host is not { IsReleased: false, PressureFallback: false } home) { return; }
        var latch = DeliveryLatch.Capture();
        foreach (var (consumer, approach) in m_approaches) {
            if (approach.Home && approach.Route.Allows(latch)) {
                home.Anticipate(consumer, approach.View, approach.Metres);
            }
        }
    }

    private void ResolveArrivals() {
        if (m_approaches.Count == 0) { return; }
        var latch = DeliveryLatch.Capture();
        foreach (var (consumer, approach) in m_approaches) {
            if (approach.Home || !approach.Route.Allows(latch) || Refresh(approach.Producer).View is not { } view ||
                ReferenceEquals(view.Residency, m_host) || view.Residency.PressureFallback) { continue; }
            view.Residency.Anticipate(consumer, approach.View, approach.Metres);
        }
    }
}
