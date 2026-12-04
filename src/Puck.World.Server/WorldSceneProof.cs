using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The authority's proof about the scene inputs one session's stream is handed, over a range of the authority's
/// deliveries in one generation of the stream (<see cref="Share"/>). The authority issues it as it composes the session's
/// delivery, from the filtered result and the whole input it holds there, and closes it at the first delivery whose
/// identity or standing beside a whole reader differs, at a cut, or when the stream stops observing. Only the authority
/// constructs one, and it never leaves the authority's process: a viewer in another process holds none, so it keeps a
/// residency of its own.</summary>
/// <remarks>A viewer may draw a session's picture from a scene another stream feeds only on a frame whose stamp the
/// proof covers (<see cref="WorldSceneShare.Covers"/>, <see cref="WorldSceneShare.CoversWhole"/>), checked for the frame
/// bound.</remarks>
public sealed class WorldSceneProof {
    private readonly WorldServer m_server;
    private WorldSceneShare m_share;

    internal WorldSceneProof(WorldServer server, in WorldSceneShare share) {
        m_server = server;
        m_share = share;
    }

    /// <summary>Gets the proof as the value a viewer carries: the scene identity, its standing beside a whole reader, the
    /// stream and generation it was issued in, and the range it covers, whose end is <see langword="null"/> while it is
    /// the stream's current proof. Read on the thread that steps the world.</summary>
    public WorldSceneShare Share => m_share;

    /// <summary>Returns whether the proof was issued by a world.</summary>
    /// <param name="server">The world's authority.</param>
    /// <returns><see langword="true"/> when <paramref name="server"/> issued the proof.</returns>
    public bool IssuedBy(WorldServer server) => ReferenceEquals(objA: m_server, objB: server);

    // Ends the range before the delivery whose proof differs, or at the moment the stream stops observing.
    internal void Close(ulong end) {
        if (m_share.End is null) { m_share = (m_share with { End = Math.Max(val1: end, val2: m_share.First) }); }
    }
}
