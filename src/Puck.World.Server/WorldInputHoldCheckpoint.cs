using Puck.Networking;

namespace Puck.World.Server;

/// <summary>The runtime's own checkpointed state — see <see cref="WorldInputHoldRuntime.Capture"/>.</summary>
[WireRecord]
public sealed partial record WorldInputHoldCheckpoint(
    [WireSent] int MaximumSetter,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldInputHoldParticipantCheckpoint> Participants
);
