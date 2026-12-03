using Puck.Maths;
using Puck.Networking;

namespace Puck.World.Server;

/// <summary>The population's own checkpointed state — see <see cref="WorldPopulation.Capture"/>.</summary>
[WireRecord]
public sealed partial record WorldPopulationCheckpoint(
    [WireSent] int SimulatedCount,
    [WireSent] int Revision,
    [WireSent] byte SeatKit,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] IReadOnlyList<WorldPopulationEntryCheckpoint> Entries,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] int[] Generations,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] int[] EventBodies,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<(int Body, FixedVector3? Acceleration)> SleepingGravity,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] WorldAttachedSolidCheckpoint[]? AttachedSolids = null,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] WorldNetCheckpoint[]? Nets = null);
/// <summary>The last sampled pose and size of a moving solid, before the next tick samples its carrier and state again.</summary>
[Puck.Networking.WireRecord]
public sealed partial record WorldAttachedSolidCheckpoint([Puck.Networking.WireSent] bool Resolved, [Puck.Networking.WireSent] FixedVector3 Origin,
    [Puck.Networking.WireSent] FixedQuaternion Rotation, [Puck.Networking.WireSent] FixedQ4816 Scale);
