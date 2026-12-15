using Puck.World.Protocol;

namespace Puck.World;

/// <summary>
/// What a frame reads of the machines of every world this process runs, captured at a host step's collect and published
/// whole (<see cref="WorldPresentationFeed.Machines"/>): each world instance's <see cref="WorldMachinePresentation"/>, by
/// instance name. A screen resolves its output and its clock here, never through a machine host.
/// </summary>
public sealed class WorldMachineTable {
    private readonly Lock m_gate = new();
    private readonly List<KeyValuePair<string, WorldMachinePresentation>> m_worlds = [];

    // Publish the entire collect under the same gate as a lookup. No reader holds a reference into this
    // storage. Even a running machine's clock can advance every tick without allocating a table or a record.
    internal void Publish(ReadOnlySpan<KeyValuePair<string, WorldMachinePresentation>> worlds) {
        lock (m_gate) {
            m_worlds.Clear();
            m_worlds.AddRange(worlds);
        }
    }

    /// <summary>Gets the number of worlds at the last collect.</summary>
    public int Count { get { lock (m_gate) { return m_worlds.Count; } } }

    /// <summary>Copies one world's presentation, including its clock, from a single collect.</summary>
    /// <param name="world">The world instance's name.</param>
    /// <returns>The presentation, or <see langword="null"/> for a world with no local presentation.</returns>
    public WorldMachinePresentation? Of(string world) {
        lock (m_gate) {
            foreach (var (name, presentation) in m_worlds) {
                if (string.Equals(a: name, b: world, comparisonType: StringComparison.Ordinal)) { return presentation; }
            }
            return null;
        }
    }
}
