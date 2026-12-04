using System.Numerics;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>The net node offsets a presentation draws a net by (<see cref="WorldNetNode"/>): for each net, every node's
/// offset at the latest delivered tick and at the tick before it, so a frame between two ticks reads them at the same
/// interpolation fraction as its body poses.</summary>
public sealed class WorldNetMirror {
    private readonly Dictionary<string, (Vector3[] Previous, Vector3[] Current)> m_nets = new(comparer: StringComparer.Ordinal);

    // The nets the delivery in progress named first.
    private readonly List<(Vector3[] Previous, Vector3[] Current)> m_firstSeen = [];
    private bool m_restarting;

    /// <summary>Copies one tick's delivered nodes: every net's current offsets become its previous ones, then each
    /// delivered node takes its new offset. A net first seen holds the most nodes a net takes, and its first offsets
    /// are both of its endpoints, so a frame never draws it moving in from zero.</summary>
    /// <param name="nodes">The tick's delivered nodes.</param>
    /// <param name="startsInterval">Whether the delivery starts a new interpolation interval
    /// (<see cref="WorldSessionMirror.StartsInterval"/>). An image at the tick already held starts none: every net keeps
    /// its previous offsets and only the delivered nodes' current offsets move.</param>
    public void Deliver(ReadOnlySpan<WorldNetNode> nodes, bool startsInterval) {
        if (m_restarting) {
            m_restarting = false;
            m_nets.Clear();
        }
        if (startsInterval) {
            foreach (var (previous, current) in m_nets.Values) { current.CopyTo(array: previous, index: 0); }
        }
        if (nodes.IsEmpty) { return; }
        foreach (var node in nodes) {
            if (((uint)node.Node) >= (uint)(WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge)) { continue; }
            if (!m_nets.TryGetValue(key: node.Placement, value: out var net)) {
                net = (new Vector3[(WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge)], new Vector3[(WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge)]);
                m_nets.Add(key: node.Placement, value: net);
                m_firstSeen.Add(item: net);
            }
            net.Current[node.Node] = node.Offset.ToVector3();
        }
        if (m_firstSeen.Count == 0) { return; }
        foreach (var (previous, current) in m_firstSeen) { current.CopyTo(array: previous, index: 0); }
        m_firstSeen.Clear();
    }
    /// <summary>Starts every net over: the next delivery forgets the nets held before it, so each net it names is first
    /// seen again. Until then reads keep the offsets held.</summary>
    public void Restart() => m_restarting = true;
    /// <summary>Reads a net's node offsets at an interpolation fraction between the previous delivered tick and the
    /// latest, or zero for a net no delivery has named.</summary>
    /// <param name="placementId">The placement carrying the net.</param>
    /// <param name="alpha">The fraction, from 0 at the previous tick to 1 at the latest.</param>
    /// <param name="destination">Receives one offset per node, row by row.</param>
    public void Read(string placementId, float alpha, Span<Vector3> destination) {
        if (!m_nets.TryGetValue(key: placementId, value: out var net)) {
            destination.Clear();
            return;
        }
        var count = Math.Min(val1: destination.Length, val2: net.Current.Length);

        for (var node = 0; (node < count); node++) { destination[node] = WorldPoseInterpolation.Position(previous: net.Previous[node], current: net.Current[node], alpha: alpha); }
    }
}
