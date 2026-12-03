using Puck.Commands;

namespace Puck.World.Protocol;

/// <summary>One peer identity affected by an ordered admission/disconnect event.</summary>
/// <param name="BodyIndex">The population body index.</param>
/// <param name="Generation">The admission generation at the point of effect.</param>
/// <param name="Source">The peer's gap-filling intent source.</param>
/// <param name="Identity">The exact generated peer principal. Carried explicitly so replay never re-invents identity
/// from an index.</param>
/// <param name="IdentityDomain">The cryptographically verified admission domain for a remote human, or empty for a
/// document-authored/simulated peer. Replay needs this independently of <paramref name="Identity"/>, which is the
/// generated runtime <c>peer:index:generation</c> principal rather than the identity that admission verified.</param>
/// <param name="IdentitySubject">The verified admission subject, or empty when no remote identity was admitted.</param>
/// <param name="AuthorityTransferred">Whether this occupant arrived from another authority and must therefore be
/// excluded from destination-authored census reconciliation.</param>
/// <param name="ArrivalPlaced">Whether the occupant's transfer placed it (a mapped or posed arrival), so admission
/// took no spawn from the destination's <c>bodies.arrivals</c> policy. Replay reads it to choose the arrival the live
/// admission chose; a network join arrives as a transfer that is not placed.</param>
/// <param name="PlacementId">The source-local inhabited placement claim, carried only so an aborted detach can restore
/// the exact admission row; a committed destination admission starts without it.</param>
/// <param name="TravelTurn">The occupant's accumulated arrival turn (<see cref="WorldFrameIsometry.AccumulateTurn"/>),
/// recorded so a replayed transferred occupant describes the same turn to an observer that follows it onward.</param>
/// <param name="RemoteHuman">Whether a remote human occupies the body, as opposed to a census or inhabitant body that
/// merely reads <see cref="IntentSource.Live"/> (the default peer source). Carried explicitly because
/// <paramref name="Source"/> cannot tell the two apart, and every occupancy rule keys on it.</param>
/// <param name="AdmissionTrust">The exact trust policy identity that authenticated the peer.</param>
/// <param name="Tier">The disclosure entitlement admitted with this connection.</param>
public readonly record struct WorldPeerEventEntry(int BodyIndex, int Generation, IntentSource Source, Principal Identity, string IdentityDomain, string IdentitySubject, bool AuthorityTransferred, bool ArrivalPlaced, string? PlacementId, Puck.Maths.FixedQ4816 TravelTurn, bool RemoteHuman, WorldAdmissionTrustIdentity? AdmissionTrust = null, WorldDisclosureTier Tier = WorldDisclosureTier.Frames);
/// <summary>Server-authored entries in the same ordered domain as submissions. They are not submission payloads and
/// can never arrive from a client.</summary>
public abstract record WorldServerEvent {
    private WorldServerEvent() {
    }

    /// <summary>Peer bodies became active and their new-generation grants were minted.</summary>
    /// <param name="Entries">The admitted peer identities, in point-of-effect order.</param>
    /// <param name="MintedGrants">The grants minted through the ordinary grant door.</param>
    public sealed record PeerAdmitted(IReadOnlyList<WorldPeerEventEntry> Entries, IReadOnlyList<WorldGrant> MintedGrants) : WorldServerEvent;
    /// <summary>Peer bodies disconnected and every grant/route held by those generations was revoked.</summary>
    /// <param name="Entries">The disconnected peer identities, in point-of-effect order.</param>
    /// <param name="RevokedGrants">The rows revoked through the ordinary revoke door.</param>
    public sealed record PeerDisconnected(IReadOnlyList<WorldPeerEventEntry> Entries, IReadOnlyList<WorldGrant> RevokedGrants) : WorldServerEvent;
    /// <summary>An unembodied session was admitted and the grants its verdict authorizes without a body were minted.</summary>
    /// <param name="Session">The session principal admission minted.</param>
    /// <param name="Templates">The verdict's whole template list: the rows with a subject are
    /// <paramref name="MintedGrants"/>, the body-relative rows wait for an embodiment.</param>
    /// <param name="MintedGrants">The grants minted through the ordinary grant door.</param>
    /// <param name="Tier">The independently admitted disclosure entitlement.</param>
    public sealed record SessionAdmitted(Principal Session, IReadOnlyList<WorldAdmissionGrant> Templates, IReadOnlyList<WorldGrant> MintedGrants, WorldDisclosureTier Tier = WorldDisclosureTier.Frames) : WorldServerEvent;
    /// <summary>A session was embodied: its verdict's body-relative grants were minted over the body, beside the rows it
    /// already holds.</summary>
    /// <param name="Session">The session principal.</param>
    /// <param name="BodyIndex">The population body the session now drives.</param>
    /// <param name="BodyGeneration">The body's generation at embodiment: when a later generation takes the body, the
    /// session's rows over it are revoked, so it never drives the next occupant.</param>
    /// <param name="MintedGrants">The grants minted through the ordinary grant door.</param>
    public sealed record SessionEmbodied(Principal Session, int BodyIndex, int BodyGeneration, IReadOnlyList<WorldGrant> MintedGrants) : WorldServerEvent;
    /// <summary>A session ended and every grant it held was revoked; its epoch never names a live session again.</summary>
    /// <param name="Session">The session principal.</param>
    /// <param name="RevokedGrants">The rows revoked through the ordinary revoke door.</param>
    public sealed record SessionEnded(Principal Session, IReadOnlyList<WorldGrant> RevokedGrants) : WorldServerEvent;
}
