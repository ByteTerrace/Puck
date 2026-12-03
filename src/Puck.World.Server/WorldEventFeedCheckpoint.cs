using Puck.Networking;

namespace Puck.World.Server;

/// <summary>One <see cref="WorldEventFeed"/>'s checkpointed state — the edge-detection tables
/// (<see cref="WorldEventFeed.m_overlapping"/>/<see cref="WorldEventFeed.m_regionOccupancy"/>/<see cref="WorldEventFeed.m_seatOccupied"/>/
/// <see cref="WorldEventFeed.m_links"/>) a later tick's enter/exit comparison reads, plus the two buffers that must reproduce
/// exactly for a checkpoint taken mid-episode to resume the same edges. Discovery policy, pending work and the
/// listened bodies also survive: they decide which candidates the next collection senses and which consume its bounded
/// budget.</summary>
[WireRecord]
public sealed partial record WorldEventFeedCheckpoint(
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] IReadOnlyList<WorldEventEdge> Edges,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] IReadOnlyList<WorldEventEdge> PendingRoutes,
    [WireSent(Cap = WorldBodiesLimits.LocalSeatCount)] bool[] SeatOccupied,
    [WireSent(Cap = WorldEventFeed.MaximumTrackedPairs)] IReadOnlyList<(int A, int B)> Overlapping,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount, StringCap = WireLimits.MaxStringBytes, ElementCap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<(string Region, bool[] Occupancy)> RegionOccupancy,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] IReadOnlyList<WorldEventLinkState> Links,
    [WireSent] WorldCollisionEvents? CollisionPolicy,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] int[] CollisionPending,
    [WireSent] bool CollisionListenAll,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] int[] CollisionListened
);
