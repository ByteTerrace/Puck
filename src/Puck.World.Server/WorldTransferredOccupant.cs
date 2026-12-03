using Puck.Maths;

namespace Puck.World.Server;

/// <summary>What a transferred occupant brings to its destination's admission: its accumulated arrival turn
/// (<see cref="WorldFrameIsometry.AccumulateTurn"/>) and whether its transfer places it. Admission writes both onto the
/// occupant before it takes the <see cref="Puck.World.Protocol.WorldServerEvent.PeerAdmitted"/> event, so the event a tape records carries
/// what the live destination holds.</summary>
/// <param name="TravelTurn">The occupant's accumulated arrival turn.</param>
/// <param name="Placed">Whether the transfer places the occupant itself (a <see cref="WorldTransferArrival.Mapped"/> or
/// <see cref="WorldTransferArrival.Posed"/> arrival, which the landing poses after admission), so the destination's
/// <c>bodies.arrivals</c> policy does not choose its spawn. A <see cref="WorldTransferArrival.Spawn"/> arrival, which is
/// how a network join reaches its authority, is not placed and takes that policy, refusal included.</param>
public readonly record struct WorldTransferredOccupant(FixedQ4816 TravelTurn, bool Placed);
