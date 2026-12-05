using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>The contact-sampled size endpoints a presentation interpolates beside its body poses.</summary>
public sealed class WorldSolidScaleMirror {
    private readonly Dictionary<string, (float Previous, float Current)> m_sizes = new(comparer: StringComparer.Ordinal);
    private readonly HashSet<string> m_seen = new(comparer: StringComparer.Ordinal);
    private readonly List<string> m_removed = [];
    private bool m_restarting;

    /// <summary>Copies a complete tick's sampled sizes, retaining the preceding endpoint for surviving roots.</summary>
    /// <param name="sizes">The delivered sizes; a root named twice takes its first.</param>
    /// <param name="startsInterval">Whether the delivery starts a new interpolation interval
    /// (<see cref="WorldSessionMirror.StartsInterval"/>): a surviving root's current size becomes its previous one. An
    /// image at the tick already held starts none, so each root keeps its previous size and takes the fresh one as its
    /// current.</param>
    public void Deliver(ReadOnlySpan<WorldSolidScale> sizes, bool startsInterval) {
        if (m_restarting) {
            m_restarting = false;
            m_sizes.Clear();
        }
        m_seen.Clear();
        foreach (var sample in sizes) {
            if (!m_seen.Add(item: sample.Placement)) { continue; }
            var value = ((float)sample.Scale);

            m_sizes[sample.Placement] = ((m_sizes.TryGetValue(key: sample.Placement, value: out var prior)
                ? (startsInterval ? prior.Current : prior.Previous)
                : value), value);
        }
        m_removed.Clear();
        foreach (var id in m_sizes.Keys) { if (!m_seen.Contains(item: id)) { m_removed.Add(item: id); } }
        foreach (var id in m_removed) { m_sizes.Remove(key: id); }
    }
    /// <summary>Starts every root over: the next delivery forgets the endpoints held before it, so each size it carries
    /// is both endpoints of its root, as a root's first delivery is. Until then reads keep the endpoints held.</summary>
    public void Restart() => m_restarting = true;
    /// <summary>Reads the sampled root at the same interpolation fraction as its supporting bodies.</summary>
    public float? Read(string placementId, float alpha) => (m_sizes.TryGetValue(key: placementId, value: out var size)
        ? ((size.Previous == size.Current) ? size.Current : float.Lerp(amount: alpha, value1: size.Previous, value2: size.Current)) : null);
}
