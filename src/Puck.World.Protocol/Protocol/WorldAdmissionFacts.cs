using Puck.Maths;
using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>How a slot's occupant was admitted: the one record the population's entry holds, the replay tape's peer
/// event carries (<see cref="WorldPeerEventEntry"/>) and the checkpoint's admission section embeds, so each passes the
/// one value instead of copying field by field.</summary>
/// <param name="Generation">The slot's occupant generation, bumped every time the slot turns active and never reset.</param>
/// <param name="IdentityDomain">The cryptographically verified admission domain for a remote human, or empty for a
/// document-authored or simulated occupant. Replay needs it beside the generated runtime <c>peer:index:generation</c>
/// principal, which is not the identity admission verified.</param>
/// <param name="IdentitySubject">The verified admission subject, or empty when no remote identity was admitted.</param>
/// <param name="AuthorityTransferred">Whether the occupant arrived from another authority, and so is excluded from the
/// destination's census reconciliation.</param>
/// <param name="ArrivalPlaced">Whether the occupant's transfer placed it (a mapped or posed arrival), so admission took no
/// spawn from the destination's <c>bodies.arrivals</c> policy. Replay reads it to choose the arrival the live admission
/// chose; a network join arrives as a transfer that is not placed.</param>
/// <param name="RemoteHuman">Whether a remote human occupies the body, as opposed to a census or inhabitant body that
/// merely reads <see cref="IntentSource.Live"/> (the default peer source). Every occupancy rule keys on it.</param>
/// <param name="PlacementId">The placement row the occupant inhabits, or <see langword="null"/>. A peer event carries it
/// so an aborted detach restores the exact admission row; a committed destination admission starts without it.</param>
/// <param name="TravelTurn">The occupant's accumulated arrival turn (<see cref="WorldFrameIsometry.AccumulateTurn"/>),
/// which every crossing advances, so an observer that follows the occupant onward turns its view by the change.</param>
/// <param name="Trust">The exact trust policy identity that authenticated the occupant, or <see langword="null"/>.</param>
/// <param name="Tier">The disclosure entitlement admitted with the connection.</param>
/// <remarks>Its wire form refuses a travel turn outside the reduced interval.</remarks>
[WireRecord(Deltas = true)]
public readonly partial record struct WorldAdmissionFacts(
    [WireSent] int Generation,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string IdentityDomain,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string IdentitySubject,
    [WireSent] bool AuthorityTransferred,
    [WireSent] bool ArrivalPlaced,
    [WireSent] bool RemoteHuman,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? PlacementId,
    [WireSent, WireCheck(typeof(WorldFrameIsometry), nameof(WorldFrameIsometry.IsTurn))] FixedQ4816 TravelTurn,
    [WireSent] WorldAdmissionTrustIdentity? Trust = null,
    [WireSent] WorldDisclosureTier Tier = WorldDisclosureTier.Frames
) {
    /// <summary>An empty slot's facts: generation zero, no identity, no transfer, no placement and no turn.</summary>
    public static WorldAdmissionFacts Empty => new(
        Generation: 0,
        IdentityDomain: string.Empty,
        IdentitySubject: string.Empty,
        AuthorityTransferred: false,
        ArrivalPlaced: false,
        RemoteHuman: false,
        PlacementId: null,
        TravelTurn: FixedQ4816.Zero
    );
}
