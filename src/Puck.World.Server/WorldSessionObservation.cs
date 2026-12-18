using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One unembodied session observing a world, as <see cref="WorldServer.TryObserveAsSession"/> admitted it.
/// Disposing it ends the session, which revokes its rows and detaches its sink.</summary>
public sealed class WorldSessionObservation : IDisposable {
    internal const string QueryRefusal = "[query refused: session disclosure does not carry this readback]";

    private readonly WorldServer m_server;

    private WorldSessionSink? m_sink;
    private volatile bool m_ended;
    private bool m_disposed;

    internal WorldSessionObservation(WorldServer server, Principal session, WorldDisclosureTier tier, string sourceAuthority) {
        m_server = server;
        Session = session;
        Tier = tier;
        SourceAuthority = sourceAuthority;
        View = server.DeliveryView(session, tier, () => CanObserve);
    }

    /// <summary>Gets a value indicating whether the observation ended: disposed, ended by its world or a rebuild, or
    /// detached for faulting. An ended observation is delivered nothing further.</summary>
    public bool Ended => m_ended;
    /// <summary>Gets the session principal the observation acts as.</summary>
    public Principal Session { get; }
    /// <summary>Gets what the admission verdict discloses of the world to this observation.</summary>
    public WorldDisclosureTier Tier { get; }
    /// <summary>Gets the authority the viewer observes from, which the world's admission rows are asked about.</summary>
    public string SourceAuthority { get; }

    /// <summary>Gets whether this observation may receive scene data now: it has not ended, its tier carries a
    /// document, and its current live session still holds observe all. Withholding data does not end the observation;
    /// the same recorded session can resume it when its grant returns.</summary>
    public bool CanObserve => (!m_ended && (Tier != WorldDisclosureTier.Frames) && m_server.ObservesAsSession(session: Session));

    internal WorldRecipientView View { get; }

    /// <summary>Returns whether this observation observes a world: the one server it was admitted by.</summary>
    /// <param name="server">The server.</param>
    /// <returns><see langword="true"/> when the observation was admitted by <paramref name="server"/>.</returns>
    public bool Observes(WorldServer server) => ReferenceEquals(
        objA: m_server,
        objB: server
    );

    /// <summary>Gets the authority's current proof about the scene inputs this observation's stream is handed, or
    /// <see langword="null"/> while it is handed none a viewer may share: it has ended or stopped observing, its
    /// admission discloses less than a <see cref="WorldDisclosureTier.Replica"/>, or the stream has cut since the proof
    /// was issued and no delivery of the new generation has issued another. Issued at each delivery
    /// (<see cref="WorldSceneProof"/>). Read on the thread that steps the observed world.</summary>
    /// <remarks>A proof stands only in the span of the stream it was issued in (<see cref="WorldSceneShare.Stream"/>,
    /// <see cref="WorldSceneShare.Generation"/>) and on the timeline of the world's own fan-out it was issued on
    /// (<see cref="WorldSceneShare.Timeline"/>): whatever the stream lost at a cut or a restored checkpoint, a proof from
    /// before it says nothing about what it is handed after.</remarks>
    public WorldSceneProof? SceneProof => ((CanObserve && (m_sceneProof is { } proof) && (m_sink is { } sink) && ((proof.Share.Stream, proof.Share.Generation) == sink.Span) &&
        (proof.Share.Timeline == m_server.Output.Timeline)) ? proof : null);

    private WorldSceneProof? m_sceneProof;

    // Issues the stream's proof for the delivery it has just been handed at an authority tick, in the record of the
    // world's own fan-out that carried it (own): the current proof stands while its identity, its standing beside a whole
    // reader and the stream's span hold, and is closed for a new one otherwise. A new proof holds from the last record
    // the stream was handed and from the fan-out record in hand, both of which their readers apply, so a paused world
    // covers the next frame they capture without another step. A row no scene reads never moves the identity, so it never
    // refuses sharing.
    internal void SettleSceneProof(ulong tick, in WorldStreamStamp own) {
        var scene = (CanObserve ? View.SceneIdentity : null);
        if ((scene is not { } identity) || (m_sink is not { } sink)) {
            CloseSceneProof(end: tick);
            return;
        }
        var from = sink.Position;
        var whole = RedactsNoBody(server: m_server);
        var shares = (whole && (identity == m_server.WholeSceneIdentity()));
        var content = (shares || (whole && View.ReadsSceneInputsWhole));
        var previous = m_sceneProof?.Share;
        if ((previous is { } held) && (held.Stream == from.Stream) && (held.Generation == from.Generation) && (held.Timeline == own.Generation) &&
            (held.Scene == identity) && (held.SharesAuthority == shares) && (held.SharesContent == content)) { return; }
        m_sceneProof?.Close(end: tick);
        m_sceneProof = new WorldSceneProof(server: m_server, share: WorldSceneShare.Issue(
            from: in from,
            own: own,
            run: previous,
            scene: identity,
            sharesAuthority: shares,
            sharesContent: content,
            tick: tick
        ));
        if (((previous?.SharesAuthority ?? !shares) != shares) || ((previous?.SharesContent ?? !content) != content)) {
            // Every session of a world settles alike (each of a card room's stations), so the first of each standing
            // prints in full and the rest are counted.
            var standing = (shares ? "whole" : (content ? "placements" : "less"));

            m_server.Output.NarrateFolded(
                alike: (shares
                    ? "sessions are handed their world's whole scene"
                    : (content ? "sessions are handed their world's whole scene but the placements their disclosure varies" : "sessions are handed less than their world's whole scene")),
                channel: "world.session",
                kind: $"world.session:{standing}",
                subject: Session.Describe(),
                text: (shares
                    ? $"[world.session: {Session.Describe()} is handed its world's whole scene; a window may draw it from that world's residency]"
                    : (content
                        ? $"[world.session: {Session.Describe()} is handed its world's whole scene but the placements its disclosure varies ({WhyNotWhole()}); a window draws it from that world's residency with those placements as its session is dealt them]"
                        : $"[world.session: {Session.Describe()} is handed less than its world's whole scene ({WhyNotWhole()}); a window draws it from the residency of the sessions handed scene {identity.Hex[..12]}]"))
            );
        }
    }
    // Ends the stream's proof: it stops observing, so nothing it was handed may be shared from now.
    internal void CloseSceneProof(ulong end) {
        m_sceneProof?.Close(end: end);
        m_sceneProof = null;
    }
    // Why the stream's scene differs from a whole reader's, for the operator: a body redacted, a scene row withheld, or
    // the placements as it is dealt them.
    private string WhyNotWhole() => (!RedactsNoBody(server: m_server)
        ? "its world's observer disclosure redacts bodies"
        : ((View.FirstSceneRowWithheld is { } row)
            ? $"row '{row}', which its scene reads, withholds from it"
            : "its placements are dealt from rows it does not read whole"));
    // Whether the world's live observer disclosure hands a session every body as the authority holds it.
    internal static bool RedactsNoBody(WorldServer server) => new WorldSinkDisclosure(
        ObserverBodyIndex: -1,
        Policy: server.Definition.Population.ObserverDisclosure
    ).IsFull;

    internal void Attach(WorldSessionSink sink) => m_sink = sink;
    internal bool AllowsQuery(WorldQuery query) => (!m_ended && (m_sink?.AllowsQuery(query: query) == true));
    // An ended observation is delivered nothing further, so its sink's feed lets go of what it held for it and its
    // observer is told the stream ended. The first end names the cause its observer is told.
    internal void MarkEnded(string reason) {
        var first = !m_ended;

        m_ended = true;
        m_sink?.End();
        if (first) { EndedBecause?.Invoke(obj: reason); }
    }

    /// <summary>Raised once, on the thread that ends the observation, when it ends for any cause, with that cause:
    /// the stream-lifetime event its observer receives at the tick it occurs.</summary>
    public event Action<string>? EndedBecause;

    /// <summary>Discloses a candidate definition as it would reach this observation's renderer, for a consumer that
    /// measures a world document for that renderer on the observed world's side (a render envelope sizing the
    /// observer's view, say). The tier is the one the candidate's own admission rows give this viewer, so a candidate
    /// that re-tiers the viewer (a rebuild) is measured as the session a screen admits next would see it, and a
    /// candidate admitted while observation is withheld still fits once delivered. Nothing measured reaches the
    /// observer. Called on the thread that steps the observed world.</summary>
    /// <param name="candidate">The candidate definition.</param>
    /// <returns>The disclosed definition, or <see langword="null"/> when nothing of it could reach the observer: a
    /// candidate that refuses the viewer or discloses it frames alone.</returns>
    /// <exception cref="WorldRenderMeasureRefusedException">The candidate's store cannot be laid out, or its projection
    /// cannot be composed: a measurer refuses it rather than measuring nothing.</exception>
    public WorldDefinition? Disclose(WorldDefinition candidate) {
        ArgumentNullException.ThrowIfNull(argument: candidate);

        if (
            (m_sink is not { } sink) ||
            (WorldAdmissionDoor.TryAdmitArrival(
            entries: candidate.Admission,
            sourceAuthority: SourceAuthority,
            verdict: out var verdict,
            kind: WorldAdmissionArrival.Session
        ) is not null)
        ) {
            return null;
        }

        if (verdict!.Tier == WorldDisclosureTier.Frames) {
            return null;
        }

        // The candidate's own store, laid out with the lanes validation lays it out with, at this world's clock: a
        // projection reads the audiences and values the candidate declares, not the ones the live document still holds.
        // Which session a screen admits next, and which reader lists name it, is not known, so the projection is the
        // upper bound: every reader restriction admitted, and every dealt child showing the costliest prototype its
        // deal can deal to some reader. Any failure to lay out or compose it is the candidate's
        // refusal, never a throw through the envelope or the step.
        var time = m_server.DeliveryTime;

        try {
            if (!StateArena.TryCreate(
                arena: out var arena,
                catalog: candidate.StateCatalog,
                options: WorldSlotLanes.Options(definition: candidate),
                reason: out var reason,
                section: candidate.StateRaw,
                time: in time
            )) {
                throw new WorldRenderMeasureRefusedException(message: $"the candidate's state does not load into a store to disclose it to {Session.Describe()}: {reason}");
            }

            return ((sink.Disclose(
                arena: arena,
                definition: candidate,
                recipient: null,
                tier: verdict.Tier,
                unrestricted: true
            ) is { } disclosed)
                ? WorldPlacementDeal.WithCostliestChildren(definition: disclosed)
                : null);
        } catch (Exception exception) when ((exception is not WorldRenderMeasureRefusedException)) {
            throw new WorldRenderMeasureRefusedException(
                innerException: exception,
                message: $"the candidate cannot be disclosed to {Session.Describe()}: {exception.Message}"
            );
        }
    }
    /// <summary>Ends the session, whether or not its observation already ended. A world already retiring takes its
    /// sessions with it.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;

        try {
            m_server.ExecuteAuthorityOperation(operation: () => {
                _ = m_server.EndSession(
                    refusal: out _,
                    session: Session
                );
                m_server.DetachSessionSink(reason: "world.session.disposed", session: Session);
            });
        } catch (InvalidOperationException) {
            // The activation froze for retirement; its sessions and sinks end with it.
        }

        m_ended = true;
    }
}
