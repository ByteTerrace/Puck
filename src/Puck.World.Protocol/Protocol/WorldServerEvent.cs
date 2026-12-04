using Puck.Commands;
using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>One peer identity affected by an ordered admission/disconnect event.</summary>
/// <param name="BodyIndex">The population body index.</param>
/// <param name="Source">The peer's gap-filling intent source. It cannot tell a remote human from a census body that
/// reads <see cref="IntentSource.Live"/>, so <see cref="WorldAdmissionFacts.RemoteHuman"/> says which.</param>
/// <param name="Admission">How the occupant was admitted, at the point of effect.</param>
[WireRecord]
public readonly partial record struct WorldPeerEventEntry(
    [WireSent] int BodyIndex,
    [WireSent] IntentSource Source,
    [WireSent] WorldAdmissionFacts Admission
) {
    /// <summary>The generated peer principal the entry names: the body index at the admission's generation. It is
    /// derived, never carried, so an entry cannot name a principal its body and generation disagree with.</summary>
    public Principal Identity => Principal.Peer(index: BodyIndex, generation: Admission.Generation);
}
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
