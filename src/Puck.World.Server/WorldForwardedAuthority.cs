using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Mints the lease ids that own a federated held-input stream on a destination server.</summary>
/// <remarks>Process-wide, because a lease is identified to <see cref="WorldServer.PublishFederatedIntent"/> by that
/// id alone: two minters feeding one server must not be able to choose the same number, or one lane's release would
/// silence the other's held state.</remarks>
public static class WorldFederatedIntentLease {
    private static long NextLeaseId;

    /// <summary>Returns a lease id no other holder will be given.</summary>
    /// <returns>The lease id.</returns>
    public static long Next() => Interlocked.Increment(location: ref NextLeaseId);
}
/// <summary>One authority a departed traveler's acts are forwarded to, whether it is hosted in this process or
/// reached over a socket. A caller that resolves a traveler's onward route holds one of these and never branches on
/// where that authority lives.</summary>
public interface IWorldForwardedAuthority {
    /// <summary>Forwards one per-tick intent image to the traveler's current authority.</summary>
    /// <param name="submission">The intent image; its entity index is rebound by the implementation.</param>
    /// <param name="reason">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the intent was accepted.</returns>
    bool TryForwardIntent(in IntentSubmission submission, out string reason);
    /// <summary>Forwards one typed submission to the traveler's current authority, preserving its caller operation id.
    /// Once accepted, its typed result reaches <paramref name="completion"/> exactly once: when the authority the
    /// traveler stands at answers it (at once, or at that authority's tick boundary for a buffered mutation, whose verdict
    /// is the one the authority applied), or, when no verdict can come, as a
    /// <see cref="WorldFederatedServerLink.CompletionUnavailableCode"/> refusal naming why.</summary>
    /// <param name="payload">The submission payload, already rebound to the destination body index.</param>
    /// <param name="operationId">The caller's operation id.</param>
    /// <param name="completion">Receives the typed result, on whatever thread the authority answers on.</param>
    /// <param name="reason">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the arm took the submission on; <see langword="false"/> leaves
    /// <paramref name="completion"/> uncalled.</returns>
    bool TryForwardSubmission(WorldSubmissionPayload payload, Guid operationId, Action<WorldSubmissionResult> completion, out string reason);
    /// <summary>Resolves the traveler's current observable authority epoch.</summary>
    /// <returns>The resolved route or its refusal.</returns>
    ValueTask<(WorldAuthorityRouteDescription? Route, string Reason)> DescribeRouteAsync();
    /// <summary>Returns the destination hop and source-scoped credential without network I/O. Remote hops also
    /// carry their endpoint and a definition for reconnecting; no live stream or held-input lease is persisted.</summary>
    /// <returns>The destination descriptor, independent of connection availability.</returns>
    WorldForwardingDestination DescribeForCheckpoint();
    /// <summary>Fetches a prototype disclosed through this authenticated hop.</summary>
    ValueTask<byte[]?> FetchPrototypeAsync(Puck.Assets.ContentPin pin, WorldDisclosureTier ceiling, byte remainingHops);
    /// <summary>Serves one segment of the traveler's observation stream through this authenticated hop, from the
    /// authority the traveler stands at, without closing the connection.</summary>
    /// <param name="session">The stream: its connection, and the lineage the segment stamps from.</param>
    /// <param name="ceiling">The maximum document disclosure admitted upstream.</param>
    /// <param name="remainingHops">The remaining forwarding work bound.</param>
    /// <param name="ct">The observation lifetime cancellation.</param>
    /// <returns>How the segment came out.</returns>
    Task<WorldProjectionOutcome> StreamProjectionAsync(WorldProjectionSession session, WorldDisclosureTier ceiling, byte remainingHops, CancellationToken ct);
    /// <summary>Tells the traveler's next authority whether its source still attends to it: the body parks there when
    /// the source went away and resumes when it returned. Returns without waiting for the next authority.</summary>
    /// <param name="present">Whether the source attends to the traveler.</param>
    void SetPresence(bool present);
    /// <summary>Tells the traveler's next authority that the traveler is gone for good, as the host that owns this
    /// route retires it. An authority in another process drops its credential and every onward route it keeps for the
    /// traveler, and tells its own next hops. A colocated authority is told nothing: the host that retires this route
    /// retires every route its own authorities keep for the traveler in the same pass. Returns without waiting.</summary>
    void TellRetired();
}
/// <summary>The data needed to rebind one forwarding hop. Endpoint and Definition are both null for a local hop;
/// otherwise they seed a new remote connection whose handshake must prove DestinationAuthority.</summary>
/// <param name="DestinationAuthority">The exact destination authority identity, not its host registry name.</param>
/// <param name="SourceAuthority">The authenticated source namespace that minted the credential.</param>
/// <param name="Mobility">The traveler's incarnation and committed ownership epoch.</param>
/// <param name="Endpoint">The remote IP endpoint, or null for a local-only hop.</param>
/// <param name="Definition">The remote definition used to reconnect, or null for a local-only hop.</param>
public sealed record WorldForwardingDestination(string DestinationAuthority, string SourceAuthority,
    WorldMobilityIdentity Mobility, string? Endpoint = null, WorldDefinition? Definition = null);
/// <summary>
/// The forwarded-authority arm for a traveler whose current authority is a <see cref="WorldServer"/> in this
/// process. It is the same act a federated peer performs over a socket, minus the socket: the credential still
/// names the body, the acting principal still comes from the destination's own transfer table, and the destination's
/// grants still decide.
/// </summary>
/// <remarks>
/// <para>Callers arrive on a socket worker or on another authority's tick thread, never necessarily on this
/// server's. Every population read and the act it authorizes therefore run inside ONE
/// <see cref="WorldServer.ExecuteAuthorityOperation{T}"/>: split across two, a body that detaches in between would
/// let a submission apply to a slot its traveler no longer owns.</para>
/// <para>Nothing enters the destination from the caller's thread. An intent, a submission and a route question each
/// cross the destination's mailbox and are resolved at the destination's next tick boundary, as a remote arm's request is
/// when it reaches that authority, so a caller draining another row's mailbox mid-wave never reaches a row whose tick is
/// already prepared (<see cref="TryForwardIntent"/>, <see cref="TryForwardSubmission"/>,
/// <see cref="DescribeRouteAsync"/>). A submission's completion and a route question's task are answered there, or at
/// the boundary of the authority the destination's onward route leads to.</para>
/// <para>The instance owns a held-input lease for as long as it is a traveler's route. Replacing or dropping the
/// route MUST <see cref="Dispose"/> it, or the destination keeps republishing the last image it was handed.</para>
/// <para>A credential that still authenticates but no longer owns a live body follows the destination's committed
/// onward route. Forwarding never holds one authority gate while entering the next: each hop takes one boundary. A
/// traversal carries the hops it has taken across each mailbox and refuses past 64, so a broken route that forms a
/// cycle is refused (a submission's and a route question's answered so) rather than followed for good. An accepted leave
/// retires the credential on every visited hop.</para>
/// </remarks>
public sealed class WorldLocalForwardedAuthority : IWorldForwardedAuthority, IDisposable {
    private readonly string m_endpoint;
    private readonly long m_leaseId;
    private readonly WorldMobilityIdentity m_mobility;
    private readonly WorldServer m_server;
    private readonly string m_sourceAuthority;

    private int m_disposed;

    /// <summary>Initializes a forwarded arm over a colocated destination server.</summary>
    /// <param name="server">The destination authority.</param>
    /// <param name="endpoint">The endpoint text a route description reports for that authority.</param>
    /// <param name="sourceAuthority">The authenticated namespace that minted the traveler's credential.</param>
    /// <param name="mobility">The traveler's incarnation and committed ownership epoch.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldLocalForwardedAuthority(WorldServer server, string endpoint, string sourceAuthority, in WorldMobilityIdentity mobility) {
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: sourceAuthority);

        m_server = server;
        m_endpoint = endpoint;
        m_sourceAuthority = sourceAuthority;
        m_mobility = mobility;
        m_leaseId = WorldFederatedIntentLease.Next();
    }

    // What a routed request answers when the destination's mailbox no longer admits work, and when the destination froze
    // for retirement with the request posted.
    private string NoLongerAdmits => $"forwarding destination '{m_server.AuthorityIdentity}' no longer admits work";
    private string Retiring => $"forwarding destination '{m_server.AuthorityIdentity}' is retiring";

    // Runs at the destination's tick boundary, under its gate: answers the route question with the live body's
    // description, or follows the destination's committed onward route, whose next hop is asked the same way (a
    // colocated one through its own mailbox, a remote one over its lane) and whose answer this one relays.
    private void DescribeAtBoundary(TaskCompletionSource<(WorldAuthorityRouteDescription? Route, string Reason)> answer) {
        try {
            if (!TryResolvePrincipal(principal: out var principal, reason: out var reason)) {
                _ = answer.TrySetResult(result: (null, reason));
                return;
            }
            if (IsLiveTransferredPrincipal(principal: principal, server: m_server)) {
                _ = answer.TrySetResult(result: (DescribeRoute(endpoint: m_endpoint, principal: principal, server: m_server), string.Empty));
                return;
            }
            if (m_server.TransferForwarder is not { } forwarder) {
                _ = answer.TrySetResult(result: (null, "the traveler is no longer live at this authority"));
                return;
            }
            _ = RelayAsync(answer: answer, onward: forwarder.DescribeForwardingAsync(mobility: m_mobility, source: m_server));
        } catch (Exception error) {
            // The boundary drains other work after this: a failure answers this caller and stops nothing else.
            _ = answer.TrySetException(exception: error);
        }
    }
    private static async Task RelayAsync(TaskCompletionSource<(WorldAuthorityRouteDescription? Route, string Reason)> answer,
        ValueTask<(WorldAuthorityRouteDescription? Route, string Reason)> onward) {
        try {
            _ = answer.TrySetResult(result: await onward.ConfigureAwait(continueOnCapturedContext: false));
        } catch (Exception error) {
            _ = answer.TrySetException(exception: error);
        }
    }
    // A routed submission's completion, answered once: by the verdict of the authority the traveler stands at, or by the
    // refusal the destination's boundary gives when no verdict can come, as a remote arm's lane answers one
    // (WorldFederatedServerLink.CompletionUnavailableCode).
    private sealed class SubmissionAnswer(Action<WorldSubmissionResult> completion) {
        private int m_answered;

        public void Answer(WorldSubmissionResult result) {
            if (Interlocked.Exchange(location1: ref m_answered, value: 1) == 0) { completion(obj: result); }
        }
        public void Refuse(string reason) => Answer(result: new WorldSubmissionResult.Refusal(
            Code: WorldFederatedServerLink.CompletionUnavailableCode,
            Detail: reason
        ));
    }
    // Runs at the destination's tick boundary, under its gate: resolves the traveler's credential there, applies the
    // submission to its live body, or follows the destination's committed onward route, whose next hop is handed it the
    // same way, so no other authority's gate is entered from this one's boundary.
    private void ApplyAtBoundary(WorldSubmissionPayload payload, Guid operationId, SubmissionAnswer answer) {
        try {
            // A missing credential must not become permission to follow a known incarnation's route.
            if (!TryResolvePrincipal(principal: out _, reason: out var reason)) {
                answer.Refuse(reason: reason);
                return;
            }

            var server = m_server;
            var mobility = m_mobility;

            // An accepted leave retires the traveled credential once its answer arrives.
            void Answer(WorldSubmissionResult result) {
                if (
                    (payload is WorldSubmissionPayload.Session { Value: SessionRequest.Leave }) &&
                    (result is WorldSubmissionResult.Session { Reply.Accepted: true })
                ) {
                    if (server.AuthorityGate.IsHeldByCurrentThread) {
                        server.RetireTransferredMobility(in mobility);
                    } else {
                        _ = server.RunOnTickThreadAsync(() => { server.RetireTransferredMobility(in mobility); return true; });
                    }
                }

                answer.Answer(result: result);
            }

            if (TryApplySubmission(
                completion: Answer,
                mobility: in mobility,
                operationId: operationId,
                payload: payload,
                reason: out reason,
                server: server,
                sourceAuthority: m_sourceAuthority
            )) {
                return;
            }
            if ((server.TransferForwarder is { } forwarder) && forwarder.TryForwardSubmission(
                completion: Answer,
                mobility: in mobility,
                operationId: operationId,
                payload: payload,
                reason: out reason,
                source: server
            )) {
                return;
            }
            answer.Refuse(reason: reason);
        } catch (Exception error) {
            // The boundary drains other work after this: a failure answers this caller and stops nothing else.
            answer.Refuse(reason: error.Message);
        }
    }
    // The caller is another authority's tick thread draining that authority's mailbox, and the destination is a row the
    // same host steps: it may hold a tick prepared earlier in the same wave, or one held across wait slices, whose
    // closed input nothing may reach. So the intent never enters the destination's gate from here. It crosses the
    // destination's mailbox and is published at its next tick boundary, as a remote arm's batch is once it reaches that
    // authority's socket, and the destination admits it at the tick after the last one it completed. Like a remote
    // arm, the arm accepts once the intent is handed on; what the destination drops it notes there.
    private bool TryForwardIntentCore(in IntentSubmission submission, out string reason) {
        if (Volatile.Read(location: ref m_disposed) != 0) {
            reason = "the forwarding lease is closed";
            return false;
        }

        var intent = submission;
        var taken = WorldForwardingScope.Taken;

        if (!m_server.TryPostToTickThread(work: () => {
            using (WorldForwardingScope.Resume(taken: taken)) { PublishAtBoundary(intent: in intent); }
        })) {
            reason = $"forwarding destination '{m_server.AuthorityIdentity}' no longer admits input";
            return false;
        }

        reason = string.Empty;
        return true;
    }
    // Runs at the destination's tick boundary, under its gate: resolves, stamps and publishes there. A traveler that
    // walked on from the destination follows its committed onward route, whose next hop is handed the intent the same
    // way (a colocated one through its own mailbox, a remote one through its lane), so no other authority's gate is
    // entered from this one's boundary.
    private void PublishAtBoundary(in IntentSubmission intent) {
        // A lease released after the post publishes nothing: release and publication are serialized by this gate.
        if (Volatile.Read(location: ref m_disposed) != 0) {
            return;
        }

        var (stamped, applied) = TryApplyIntent(m_server, m_sourceAuthority, in m_mobility, m_leaseId, in intent);

        // An unresolved credential is noted as a drop where it is refused.
        if (applied || (stamped is not { } onward)) {
            return;
        }

        var reason = "the traveler is no longer live at this authority";

        if (m_server.TransferForwarder is { } forwarder) {
            if (forwarder.TryForwardIntent(source: m_server, mobility: in m_mobility, submission: in onward, reason: out var refusal)) {
                return;
            }
            reason = refusal;
        }
        m_server.NoteFederatedDrop(bodyIndex: onward.EntityIndex, reason: reason);
    }
    private bool TryResolvePrincipal(out Principal principal, out string reason) {
        if (!m_server.TryTransferredPrincipal(
            mobility: in m_mobility,
            principal: out principal,
            sourceAuthority: m_sourceAuthority
        )) {
            reason = $"traveler {m_mobility.Incarnation} has no committed credential at this authority";

            return false;
        }

        reason = string.Empty;

        return true;
    }

    /// <inheritdoc/>
    public WorldForwardingDestination DescribeForCheckpoint() => new(
        m_server.AuthorityIdentity,
        m_sourceAuthority,
        m_mobility
    );
    /// <inheritdoc/>
    /// <remarks>Parks or resumes the body at this colocated authority through the doors a direct connection uses, which
    /// pass the word on themselves when the traveler has walked on from here too.</remarks>
    public void SetPresence(bool present) {
        if (present) {
            _ = m_server.GrantTable.TryResumeTransferredPeer(mobility: in m_mobility, sourceAuthority: m_sourceAuthority);
        } else {
            m_server.GrantTable.ParkTransferredPeer(mobility: in m_mobility, sourceAuthority: m_sourceAuthority);
        }
    }
    /// <inheritdoc/>
    public void TellRetired() { }
    /// <summary>Describes one live body's complete observable authority epoch. MUST be called inside
    /// <see cref="WorldServer.ExecuteAuthorityOperation{T}"/>.</summary>
    /// <param name="server">The authority holding the body.</param>
    /// <param name="endpoint">The endpoint text to report.</param>
    /// <param name="principal">The body's owning principal.</param>
    /// <returns>The route description.</returns>
    /// <exception cref="InvalidOperationException">The principal names no body.</exception>
    public static WorldAuthorityRouteDescription DescribeRoute(WorldServer server, string endpoint, Principal principal) =>
        DescribeRoute(
            server: server,
            endpoint: endpoint,
            bodyIndex: principal.Index
        );
    /// <summary>Describes one live body's complete observable authority epoch by index.</summary>
    /// <remarks>Callers hold <see cref="WorldServer.ExecuteAuthorityOperation{T}"/>. A presentation route seeds from
    /// this before publishing the route, so no interval exists in which a consumer holds the route and no
    /// anchor.</remarks>
    /// <param name="server">The authority holding the body.</param>
    /// <param name="endpoint">The endpoint text to report.</param>
    /// <param name="bodyIndex">The body index.</param>
    /// <returns>The route description.</returns>
    /// <exception cref="InvalidOperationException">The index names no body.</exception>
    public static WorldAuthorityRouteDescription DescribeRoute(WorldServer server, string endpoint, int bodyIndex) {
        ArgumentNullException.ThrowIfNull(argument: server);

        var body = (server.Population.EntryBody(index: bodyIndex) ??
            throw new InvalidOperationException(message: $"body:{bodyIndex} at '{server.AuthorityIdentity}' has no body to describe"));

        return new WorldAuthorityRouteDescription(
            Endpoint: endpoint,
            Entity: new WorldEntityAddress(
                Authority: server.AuthorityIdentity,
                Index: bodyIndex,
                Generation: server.Population.Generation(index: bodyIndex)
            ),
            Tick: (server.NextInputTick - 1UL),
            Position: body.FixedPosition,
            Orientation: body.FixedOrientation,
            BodyColor: server.Population.BodyColor(index: bodyIndex),
            Kit: server.Population.KitIndex(index: bodyIndex),
            Look: server.Population.LookIndex(index: bodyIndex),
            TravelTurn: server.Population.TravelTurn(index: bodyIndex),
            PlacementId: server.Population.InhabitantPlacementId(index: bodyIndex),
            Definition: server.Definition,
            Version: server.DocumentVersion
        );
    }
    /// <summary>Releases the held-input lease this arm owns and refuses further intent publication. Release and
    /// publication are serialized by the destination's authority gate. Retired destinations remain frozen.</summary>
    public void Dispose() {
        if (Interlocked.Exchange(
            location1: ref m_disposed,
            value: 1
        ) == 0) { m_server.ReleaseFederatedIntents(leaseId: m_leaseId); }
    }
    /// <summary>Reports whether a transferred principal still owns its body as a remote human. An autonomous traveler
    /// is authored by this authority and has no outside driver, so nothing a sender forwards reaches it. MUST be
    /// called inside <see cref="WorldServer.ExecuteAuthorityOperation{T}"/>, paired with the act it authorizes.</summary>
    /// <param name="server">The authority holding the population.</param>
    /// <param name="principal">The principal to test.</param>
    /// <returns><see langword="true"/> when the principal is the live owner of its body index and that body is a
    /// remote human.</returns>
    public static bool IsLiveTransferredPrincipal(WorldServer server, Principal principal) {
        ArgumentNullException.ThrowIfNull(argument: server);

        return (
            (principal.Kind == PrincipalKind.Peer) &&
            (((uint)principal.Index) < ((uint)server.Population.Capacity)) &&
            server.Population.IsActive(index: principal.Index) &&
            server.Population.IsAdmittedPeer(bodyIndex: principal.Index) &&
            (server.Population.PeerPrincipal(index: principal.Index) == principal)
        );
    }
    /// <summary>Stamps a payload's embedded principal with the identity the door resolved.</summary>
    /// <param name="payload">The decoded payload.</param>
    /// <param name="principal">The acting principal.</param>
    /// <returns>The payload carrying <paramref name="principal"/>.</returns>
    public static WorldSubmissionPayload StampPrincipal(WorldSubmissionPayload payload, Principal principal) => payload switch {
        WorldSubmissionPayload.Command command => new WorldSubmissionPayload.Command(Value: (command.Value with { Principal = principal })),
        WorldSubmissionPayload.Session session => new WorldSubmissionPayload.Session(Value: (session.Value with { Principal = principal })),
        WorldSubmissionPayload.Mutation mutation => (mutation with { Value = StampMutationPrincipal(mutation: mutation.Value, principal: principal) }),
        _ => payload,
    };

    private static WorldMutation StampMutationPrincipal(WorldMutation mutation, Principal principal) => mutation switch {
        WorldMutation.Batch batch => batch with {
            Principal = principal,
            Mutations = batch.Mutations.Select(selector: member => StampMutationPrincipal(mutation: member, principal: principal)).ToArray(),
        },
        _ => mutation with { Principal = principal },
    };

    /// <inheritdoc/>
    public ValueTask<byte[]?> FetchPrototypeAsync(Puck.Assets.ContentPin pin, WorldDisclosureTier ceiling, byte remainingHops) =>
        WorldProjectionPrototypeFetch.FetchAsync(server: m_server, pin: pin, sourceAuthority: m_sourceAuthority, ceiling: ceiling,
            traveler: new WorldTravelerObservation(Ceiling: ceiling, Mobility: m_mobility, RemainingHops: remainingHops, SourceAuthority: m_sourceAuthority));
    /// <inheritdoc/>
    public Task<WorldProjectionOutcome> StreamProjectionAsync(WorldProjectionSession session, WorldDisclosureTier ceiling, byte remainingHops, CancellationToken ct) =>
        WorldTravelerProjection.RelayAsync(
            ct: ct,
            endpoint: m_endpoint,
            request: new(
                Ceiling: ceiling,
                Mobility: m_mobility,
                RemainingHops: remainingHops,
                SourceAuthority: m_sourceAuthority
            ),
            server: m_server,
            session: session
        );
    // Call under the destination authority gate. Resolve, stamp, and publish there so the resolved principal
    // cannot be detached or replaced between authentication and publishing. An onward hop gets the stamped intent.
    internal static (IntentSubmission? Stamped, bool Applied) TryApplyIntent(WorldServer server, string sourceAuthority, in WorldMobilityIdentity mobility, long leaseId, in IntentSubmission intent) {
        System.Diagnostics.Debug.Assert(server.AuthorityGate.IsHeldByCurrentThread);
        if (!server.TryTransferredPrincipal(sourceAuthority, in mobility, out var principal)) {
            server.NoteFederatedDrop(bodyIndex: -1, reason: $"traveler {mobility.Incarnation} from '{sourceAuthority}' has no committed credential here");
            return (null, false);
        }

        var stamped = intent with { EntityIndex = principal.Index, Principal = principal };
        if (!IsLiveTransferredPrincipal(server, principal)) {
            return (stamped, false);
        }

        server.PublishFederatedIntent(leaseId, in stamped);
        return (stamped, true);
    }

    /// <summary>Applies one already-decoded submission to a live transferred body, resolving the acting principal
    /// from the destination's own transfer table. Runs the liveness test and the act it authorizes as one gated
    /// operation. The typed result reaches <paramref name="completion"/> exactly once when the body was live: inline
    /// for a submission the server answers at once, and at the tick boundary for a buffered mutation, whose verdict is
    /// the one the server applied.</summary>
    /// <param name="server">The destination authority.</param>
    /// <param name="sourceAuthority">The authenticated source namespace.</param>
    /// <param name="mobility">The traveler credential.</param>
    /// <param name="payload">The submission payload.</param>
    /// <param name="operationId">The caller's operation id.</param>
    /// <param name="completion">Receives the typed result, on whatever thread the server answers on.</param>
    /// <param name="reason">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the body was live here; <see langword="false"/> leaves
    /// <paramref name="completion"/> uncalled and the caller to follow the traveler's onward route.</returns>
    public static bool TryApplySubmission(WorldServer server, string sourceAuthority, in WorldMobilityIdentity mobility, WorldSubmissionPayload payload, Guid operationId, Action<WorldSubmissionResult> completion, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentNullException.ThrowIfNull(argument: completion);

        if (!server.TryTransferredPrincipal(
            mobility: in mobility,
            principal: out var principal,
            sourceAuthority: sourceAuthority
        )) {
            reason = "the credential names no committed transfer body";

            return false;
        }

        var applied = server.ExecuteAuthorityOperation(operation: () => {
            if (!IsLiveTransferredPrincipal(
                principal: principal,
                server: server
            )) {
                return (Live: false, Immediate: ((WorldSubmissionResult?)null));
            }

            if (
                (payload is WorldSubmissionPayload.Mutation mutation) &&
                (mutation.Value.Principal != principal)
            ) {
                return (Live: true, Immediate: ((WorldSubmissionResult?)new WorldSubmissionResult.Refusal(
                    Code: "world.mutation.actor-mismatch",
                    Detail: "mutation actor does not match the authenticated transferred principal"
                )));
            }
            var stamped = StampPrincipal(
                payload: payload,
                principal: principal
            );

            if (
                (stamped is WorldSubmissionPayload.Session { Value: SessionRequest.Leave }) &&
                server.Population.TryCaptureTransferredPeer(
                index: principal.Index,
                peer: out var peer
            )
            ) {
                server.DisconnectPeerConnection(peer: peer);

                return (Live: true, Immediate: ((WorldSubmissionResult?)new WorldSubmissionResult.Session(Reply: new SessionReply(
                    Accepted: true,
                    AssignedIndex: (principal.Index + 1),
                    RosterEcho: string.Empty,
                    Reason: string.Empty
                ))));
            }

            // The server answers through the submission's own completion: at once, or, for a buffered mutation, at the
            // tick boundary that applies or refuses it.
            server.Submit(
                completion: completion,
                envelope: new SubmissionEnvelope(
                    ConnectionId: principal.Index,
                    SessionGeneration: principal.Generation,
                    Sequence: 0,
                    CorrelationId: 0,
                    Principal: principal,
                    Payload: stamped,
                    OperationId: operationId
                )
            );

            return (Live: true, Immediate: ((WorldSubmissionResult?)null));
        });

        if (!applied.Live) {
            reason = "the traveler is no longer live at this authority";

            return false;
        }

        if (applied.Immediate is { } immediate) {
            completion(obj: immediate);
        }

        reason = string.Empty;

        return true;
    }
    /// <inheritdoc/>
    /// <remarks>Never enters the destination from the caller's thread: the question crosses the destination's mailbox and
    /// is answered at its next tick boundary (with the live body's description, or the onward route's answer, relayed),
    /// which the returned task completes with. A destination that no longer admits work answers at once.</remarks>
    public ValueTask<(WorldAuthorityRouteDescription? Route, string Reason)> DescribeRouteAsync() {
        if (!WorldForwardingScope.TryEnter(scope: out var scope, reason: out var reason)) { return new((null, reason)); }
        using (scope) {
            var answer = new TaskCompletionSource<(WorldAuthorityRouteDescription? Route, string Reason)>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
            var taken = WorldForwardingScope.Taken;
            var retiring = Retiring;

            if (!m_server.TryPostToTickThread(
                retiring: () => { _ = answer.TrySetResult(result: (null, retiring)); },
                work: () => {
                    using (WorldForwardingScope.Resume(taken: taken)) { DescribeAtBoundary(answer: answer); }
                }
            )) {
                return new((null, NoLongerAdmits));
            }

            return new(task: answer.Task);
        }
    }
    /// <inheritdoc/>
    /// <remarks>Accepts once the intent is posted to the destination's mailbox, as a remote arm accepts once its lane
    /// takes it; refuses only a released lease or a destination that no longer admits work. The destination publishes
    /// the intent at its next tick boundary, or follows its onward route from there, and notes a drop itself.</remarks>
    public bool TryForwardIntent(in IntentSubmission submission, out string reason) {
        if (!WorldForwardingScope.TryEnter(
            reason: out reason,
            scope: out var scope
        )) { return false; }
        using (scope) {
            return TryForwardIntentCore(
            reason: out reason,
            submission: in submission
        );
        }
    }
    /// <inheritdoc/>
    /// <remarks>Never enters the destination from the caller's thread: the submission crosses the destination's mailbox
    /// and is resolved at its next tick boundary, where its credential is read, its body's liveness decided and the act
    /// applied, or the destination's onward route followed, in one hold of the destination's gate. Accepts once the
    /// submission is posted, as a remote arm accepts once its lane takes it, and refuses only a destination that no longer
    /// admits work. <paramref name="completion"/> is then answered exactly once: with the verdict of the authority the
    /// traveler stands at (at once there, or at that authority's tick boundary for a buffered mutation), or, when none can
    /// come (no credential, no live body and no onward route, a destination retiring with the submission posted), with a
    /// <see cref="WorldFederatedServerLink.CompletionUnavailableCode"/> refusal naming why, as a remote arm's lane
    /// answers.</remarks>
    public bool TryForwardSubmission(WorldSubmissionPayload payload, Guid operationId, Action<WorldSubmissionResult> completion, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: completion);

        if (!WorldForwardingScope.TryEnter(
            reason: out reason,
            scope: out var scope
        )) { return false; }
        using (scope) {
            var answer = new SubmissionAnswer(completion: completion);
            var taken = WorldForwardingScope.Taken;
            var retiring = Retiring;

            if (!m_server.TryPostToTickThread(
                retiring: () => answer.Refuse(reason: retiring),
                work: () => {
                    using (WorldForwardingScope.Resume(taken: taken)) {
                        ApplyAtBoundary(answer: answer, operationId: operationId, payload: payload);
                    }
                }
            )) {
                reason = NoLongerAdmits;
                return false;
            }

            reason = string.Empty;
            return true;
        }
    }
}
