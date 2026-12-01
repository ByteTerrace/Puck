namespace Puck.World.Protocol;

/// <summary>Names the interactive World dialect. Whether two builds can talk at all is decided once, beneath every
/// dialect, by the peer handshake's wire identity (<c>Server.WorldWire.Identity</c>, derived from every wire source the
/// World carries); this key only says which dialect a connection speaks once that identity agreed.</summary>
public static class WorldProtocol {
    /// <summary>The interactive dialect's name, the ASCII spelling <c>PUCKWRLD</c> read big-endian, distinct from the
    /// federation dialect's so one listener can route both off the first eight bytes.</summary>
    public const ulong WireProtocolKey = 0x5055434B57524C44UL;
}
/// <summary>A Hello-door refusal. The name is the stable protocol diagnostic; detail is narration only. This is the
/// dialect door only — checked first, over the dialect key alone, before any identity is asked for.
/// <see cref="WorldAdmissionRefusal"/> (<c>WorldAdmission.cs</c>) is the separate identity door that runs after this one
/// passes; the two refusal spellings are never allowed to collide.</summary>
public enum WorldHelloRefusal : byte {
    /// <summary>The offered dialect key is not the interactive World dialect's.</summary>
    WireProtocolKeyMismatch,
}
/// <summary>The Hello door every interactive connection checks before admission — <c>Server.WorldPeerHost</c>'s raw
/// handshake for a remote peer, and the loopback <c>Session.Join</c> path for a local one — both before any frame is
/// admitted. It checks the dialect only: a remote peer's build was already checked by the peer handshake beneath it.
/// The loopback path (the owner's own process, never a socket) calls only this check, by construction, and stops there
/// — see <c>WorldServer.ApplySession</c>'s own remarks on why loopback is and stays credential-free. A remote connection
/// additionally passes through <see cref="WorldAdmissionDoor"/> once this check succeeds.</summary>
public static class WorldHelloDoor {
    /// <summary>Checks one offered dialect key.</summary>
    /// <param name="offeredKey">The dialect key the peer offered.</param>
    /// <param name="refusal">The named refusal on mismatch; default on success.</param>
    /// <returns><see langword="true"/> only for <see cref="WorldProtocol.WireProtocolKey"/>.</returns>
    public static bool TryAccept(ulong offeredKey, out WorldHelloRefusal refusal) {
        if (offeredKey != WorldProtocol.WireProtocolKey) {
            refusal = WorldHelloRefusal.WireProtocolKeyMismatch;

            return false;
        }

        refusal = default;

        return true;
    }
    /// <summary>Names a refusal for the peer, with both keys.</summary>
    /// <param name="refusal">The refusal <see cref="TryAccept"/> returned.</param>
    /// <param name="offeredKey">The key the peer offered.</param>
    /// <returns>The refusal's name, the offered key and the dialect this door serves.</returns>
    public static string Describe(WorldHelloRefusal refusal, ulong offeredKey) =>
        $"{refusal}: the peer opened dialect 0x{offeredKey:x16}, which this listener does not serve (World 0x{WorldProtocol.WireProtocolKey:x16})";
}
