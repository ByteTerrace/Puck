namespace Puck.World.Protocol;

/// <summary>The opaque identity of the one World wire contract this build speaks. <c>WireProtocolKey</c> is written by
/// <c>WireIdentityGenerator</c> from the token text of every source file of this assembly, so it moves whenever the
/// contract's code does and equal commits agree on every platform; there is no compatibility reader for other builds.</summary>
[WireIdentity(member: "WireProtocolKey", domain: "world", WholeAssembly = true)]
public static partial class WorldProtocol;
/// <summary>A Hello-door refusal. The name is the stable protocol diagnostic; detail is narration only. This is the
/// version-compatibility door only — checked first, over the wire-protocol key alone, before any identity is asked
/// for. <see cref="WorldAdmissionRefusal"/> (<c>WorldAdmission.cs</c>) is the separate identity door that runs after
/// this one passes; the two refusal spellings are never allowed to collide (a peer offering a stale build must never
/// read the same reason as a peer offering no or a wrong identity).</summary>
public enum WorldHelloRefusal : byte {
    /// <summary>The offered opaque wire identity is not the one this build accepts.</summary>
    WireProtocolKeyMismatch,
}
/// <summary>The Hello door every connection checks before admission — <c>Server.WorldPeerHost</c>'s raw handshake for a
/// remote peer, and the loopback <c>Session.Join</c> path for a local one — both before any frame is admitted. This
/// door is protocol-version compatibility only, and stays that way: the loopback path (the owner's own process,
/// never a socket) calls only this check, by construction, and stops there — see <c>WorldServer.ApplySession</c>'s
/// own remarks on why loopback is and stays credential-free. A remote connection additionally passes through
/// <see cref="WorldAdmissionDoor"/> once this check succeeds; loopback never does, because there is no wire for an
/// identity to travel over and no boundary for a claim to cross — the process boundary is the trust boundary here.</summary>
public static class WorldHelloDoor {
    /// <summary>Checks one offered wire identity.</summary>
    /// <param name="offeredKey">The peer's opaque wire identity.</param>
    /// <param name="refusal">The named refusal on mismatch; default on success.</param>
    /// <returns><see langword="true"/> only for this build's exact key.</returns>
    public static bool TryAccept(ulong offeredKey, out WorldHelloRefusal refusal) {
        if (offeredKey != WorldProtocol.WireProtocolKey) {
            refusal = WorldHelloRefusal.WireProtocolKeyMismatch;

            return false;
        }

        refusal = default;

        return true;
    }
    /// <summary>Names a refusal for the peer, with both identities so the two builds can be told apart.</summary>
    /// <param name="refusal">The refusal <see cref="TryAccept"/> returned.</param>
    /// <param name="offeredKey">The identity the peer offered.</param>
    /// <returns>The refusal's name, the offered identity and this build's.</returns>
    public static string Describe(WorldHelloRefusal refusal, ulong offeredKey) =>
        $"{refusal}: peer wire identity 0x{offeredKey:x16} != this build's 0x{WorldProtocol.WireProtocolKey:x16}; the two builds were made from different wire contract sources";
}
