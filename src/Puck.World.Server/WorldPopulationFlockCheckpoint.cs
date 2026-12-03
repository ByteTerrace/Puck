using Puck.Maths;

namespace Puck.World.Server;

/// <summary>Cached local perception, timing residue, and observer-local attention stream.</summary>
/// <param name="Seeded">Whether the neighbor contribution has been sampled for this producer.</param>
/// <param name="Generation">The occupant generation that owns the attention stream.</param>
/// <param name="Desired">The unclamped, weighted neighbor contribution; goal and heading are not cached.</param>
/// <param name="RemainingTicks">Engine ticks until the next perception update.</param>
/// <param name="SampleOrdinal">Observer-local rotating sample position.</param>
/// <param name="Target">Last bounded sensed-target observation; never a live target-pose reference.</param>
[Puck.Networking.WireRecord]
public readonly partial record struct WorldPopulationFlockCheckpoint([Puck.Networking.WireSent] bool Seeded, [Puck.Networking.WireSent] int Generation,
    [Puck.Networking.WireSent] FixedVector3 Desired, [Puck.Networking.WireSent] ulong RemainingTicks, [Puck.Networking.WireSent] ulong SampleOrdinal,
    [Puck.Networking.WireSent] WorldFlockObservation? Target = null);
