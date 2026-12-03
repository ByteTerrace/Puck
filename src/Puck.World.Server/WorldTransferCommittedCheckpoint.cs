using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One committed transfer's checkpointed member/principal/incarnation rows, and the request-local ids of the
/// members it landed (a companion the commit left out is absent). Every list is one cohort's, so none holds more rows
/// than a world has body indices.</summary>
/// <param name="Key">The transfer's key.</param>
/// <param name="Members">The committed members, in cohort order.</param>
/// <param name="Principals">The principal each member landed as, in cohort order.</param>
/// <param name="Incarnations">The traveler incarnations the commit landed.</param>
/// <param name="Landed">The request-local ids of the members the commit landed.</param>
[WireRecord]
public sealed partial record WorldTransferCommittedCheckpoint(
    [WireSent] WorldTransferKey Key,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] WorldTransferCommitMember[] Members,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] Principal[] Principals,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldEntityAddress> Incarnations,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int>? Landed = null
) {
    /// <summary>Gets the request-local ids of the members the commit landed.</summary>
    public IReadOnlyList<int> Landed { get; init; } = (Landed ?? []);
}
