using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One grantee's checkpointed capability rows — the capability subject sets plus, for an actor, its composed control
/// applications. The handle tables projected from these rows ride beside them
/// (<see cref="WorldGrantsCheckpoint.HandleTables"/>).</summary>
/// <param name="Grantee">The grantee.</param>
/// <param name="Drive">The subjects it may drive.</param>
/// <param name="Observe">The subjects it may observe.</param>
/// <param name="Control">The subjects it may control.</param>
/// <param name="Mutate">The subjects it may mutate.</param>
/// <param name="Edit">The subjects it may edit.</param>
/// <param name="Operate">The subjects it may operate.</param>
/// <param name="Applications">Its composed control applications.</param>
[WireRecord]
public sealed partial record WorldGrantsGranteeCheckpoint(
    [WireSent] Grantee Grantee,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<GrantSubject> Drive,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<GrantSubject> Observe,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<GrantSubject> Control,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<GrantSubject> Mutate,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<GrantSubject> Edit,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<GrantSubject> Operate,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<ControlApplication> Applications
);
