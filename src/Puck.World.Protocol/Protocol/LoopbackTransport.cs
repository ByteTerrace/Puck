using System.Collections.Concurrent;
using Puck.Abstractions;
using Puck.Commands;

namespace Puck.World.Protocol;

/// <summary>The in-process transport binding one client to one <see cref="IWorldServerHost"/> (a
/// <c>Puck.World.Server.WorldServer</c>, always, but this project names it only through the interface).</summary>
/// <remarks>
/// Every non-intent submission (command/grant/revoke/session/rebuild/mutation/undo/composition/lever/query/screen-
/// op/designation) travels as one <see cref="SubmissionEnvelope"/> through <see cref="IWorldServerHost.Submit"/> — the
/// server's single ordered domain. At the pump's boundary, the transport submits inline. Outside it, the link queues
/// fire-and-forget submissions before minting their envelopes and refuses calls that require an inline reply.
/// Per-tick intents buffer separately in the authority. The produced <see cref="WorldSnapshot"/> is pushed to every
/// attached <see cref="IClientSink"/>. Every envelope crosses <see cref="WorldFrameCodec"/>'s
/// canonical encode-then-decode path even when no replay is armed; loopback is a transport optimization, never a
/// second object-only protocol.
/// <para>
/// The replay tape records envelopes on the server (<c>WorldServer.SubmissionTap</c>), never here: a socket peer and a
/// federation forwarder submit every payload kind too, and this transport sees only the local connection. Only the
/// local intent stream is tapped here (<see cref="IntentTap"/>), since intents from elsewhere reach the authority as
/// federated images the server tapes itself.
/// </para>
/// </remarks>
public sealed class LoopbackTransport : IServerLink {
    private readonly IWorldServerHost m_server;
    private readonly WorldLinkBoundary? m_boundary;
    private readonly ConcurrentQueue<IntentSubmission> m_pendingIntents = new();
    private readonly Action m_drainIntent;

    private long m_correlationId;
    // The local connection's per-connection monotonic Sequence and the CorrelationId every envelope mints — both
    // simple auto-incrementing counters today (nothing consults Sequence for backpressure over loopback, and nothing
    // correlates a remote reply against CorrelationId yet); the wire transport will need real ones, this one just has
    // to be MONOTONIC so the envelope shape is honest.
    private long m_sequence;

    /// <summary>Initializes a new instance of the <see cref="LoopbackTransport"/> class over the server it fronts.</summary>
    /// <param name="server">The authoritative server.</param>
    /// <param name="boundary">The local pump's shared window, or null for an independently stepped authority.</param>
    /// <exception cref="ArgumentNullException"><paramref name="server"/> is <see langword="null"/>.</exception>
    public LoopbackTransport(IWorldServerHost server, WorldLinkBoundary? boundary = null) {
        ArgumentNullException.ThrowIfNull(argument: server);

        m_server = server;
        m_boundary = boundary;
        m_drainIntent = DrainQueuedIntent;
    }

    /// <summary>Gets or sets a value indicating whether the local connection's driving input — every
    /// <see cref="SubmitIntent"/> and every <see cref="WorldSubmissionPayload.Command"/> — is dropped before it
    /// reaches a tap or the server. A replay drive holds this while it feeds a tape's recorded intents and commands
    /// through the server's own doors, so a device stick or a <c>body.*</c> verb cannot fold into the re-driven
    /// tick; every other payload kind (grant, session, mutation, …) still crosses.</summary>
    public bool InputMasked { get; set; }
    /// <summary>Gets or sets where this connection mints the operation id of a mutation whose caller named none:
    /// <see cref="WorldOperationIds.Random"/> unless a harness seeds it so paired runs submit identical envelopes.</summary>
    public WorldOperationIds OperationIds { get; set; } = WorldOperationIds.Random;
    /// <summary>Gets an optional record tap invoked with every submitted intent before it reaches the server — the seam the
    /// replay tape captures the live per-tick intent stream through. <see langword="null"/> (the default) is a free
    /// pass-through; set only while a recording is armed.</summary>
    public Action<IntentSubmission>? IntentTap { get; set; }

    // Only canonical payloads reach the ordered submission domain.
    private long Mint(WorldSubmissionPayload payload, Principal principal, Guid operationId, Action<WorldSubmissionResult>? completion, WorldDeferredVerbRow? console) {
        if ((payload is WorldSubmissionPayload.Command) && InputMasked) { return 0; }
        if ((payload is WorldSubmissionPayload.Mutation) && (operationId == Guid.Empty)) {
            completion?.Invoke(new WorldSubmissionResult.Refusal(
                Code: "world.mutation.operation-id-missing",
                Detail: "mutation operation id is required"
            ));
            return 0;
        }
        if (!WorldFrameCodec.TryEncode(payload, operationId, out var frame, out var failure) ||
            !WorldFrameCodec.TryDecode(frame, out var canonical, out var decodedId, out failure) ||
            (canonical is null)) {
            if (completion is null) {
                EngineDiagnostics.For(source: "Puck.World.Protocol")?.WriteLine($"[world.codec refused: {failure}]");
                console?.RefusedCodec();
            } else {
                completion(new WorldSubmissionResult.Refusal(
                    Code: "world.transport.codec-refused",
                    Detail: $"the submission could not be encoded or decoded: {failure}"
                ));
            }
            return 0;
        }

        var envelope = new SubmissionEnvelope(
            ConnectionId: SubmissionEnvelope.LocalConnectionId,
            SessionGeneration: 0,
            Sequence: ++m_sequence,
            CorrelationId: ++m_correlationId,
            Principal: principal,
            Payload: canonical,
            OperationId: decodedId
        );

        // A synchronous submission whose caller supplied a completion owns its own verdict (and CommandRegistry counts
        // any error it returns once); only buffered payloads and fire-and-forget synchronous submissions count through
        // the deferred echo table.
        var trackConsole = ((console is not null) && (WorldDeferredVerbRow.IsBuffered(payload: canonical) || (completion is null)));

        if (trackConsole) {
            console!.Minted(correlationId: envelope.CorrelationId, payload: canonical);
        }
        try {
            m_server.Submit(completion: completion, envelope: envelope);
        } finally {
            if (trackConsole) {
                console!.Submitted(correlationId: envelope.CorrelationId, payload: canonical);
            }
        }

        return envelope.CorrelationId;
    }

    /// <inheritdoc/>
    public Guid NextOperationId(Principal principal) => OperationIds.Next(principal: principal);
    /// <summary>Binds the client sink the server delivers each tick's snapshot to.</summary>
    /// <param name="sink">The client sink.</param>
    /// <returns>A lease that detaches <paramref name="sink"/> when disposed — see
    /// <see cref="IWorldServerHost.AttachSink"/>'s own remarks for the threading and disposal contract.</returns>
    public IDisposable Bind(IClientSink sink) {
        return m_server.AttachSink(sink: sink);
    }
    /// <inheritdoc/>
    public void Query(WorldQuery query, Principal principal, Action<QueryAnswer> completion) {
        ArgumentNullException.ThrowIfNull(argument: completion);

        // The envelope stamps the identity used for Observe and session admission.
        _ = SubmitEnvelope(new WorldSubmissionPayload.Query(query), principal, Guid.Empty, result => completion(result switch {
            WorldSubmissionResult.Query queryResult => queryResult.Answer,
            WorldSubmissionResult.Refusal refusal => new QueryAnswer(Text: refusal.Detail, Refused: true),
            _ => throw new InvalidOperationException("unexpected loopback query completion"),
        }), console: null);
    }
    /// <inheritdoc/>
    public long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal) => SubmitEnvelope(
        completion: null,
        operationId: Guid.Empty,
        payload: payload,
        principal: principal
    );
    /// <inheritdoc/>
    public long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal, Guid operationId) => SubmitEnvelope(
        completion: null,
        operationId: operationId,
        payload: payload,
        principal: principal
    );
    /// <inheritdoc/>
    public long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal, Guid operationId, Action<WorldSubmissionResult>? completion) => SubmitEnvelope(
        completion: completion,
        console: null,
        operationId: operationId,
        payload: payload,
        principal: principal
    );
    /// <summary>Returns the link a console submits this row's lines through: each submission it mints registers in
    /// <paramref name="row"/>'s table, so its verdict answers and counts; this bare transport registers nothing.</summary>
    /// <param name="row">The row's handle on the console's table.</param>
    /// <returns>The console link, created once per row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public WorldConsoleServerLink ForConsole(WorldDeferredVerbRow row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        return new WorldConsoleServerLink(
            row: row,
            transport: this
        );
    }

    internal long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal, Guid operationId, Action<WorldSubmissionResult>? completion, WorldDeferredVerbRow? console) {
        var requiresInline = payload is WorldSubmissionPayload.Query or WorldSubmissionPayload.Session;

        if (m_boundary is { IsOpen: false } boundary) {
            if (requiresInline || completion is not null || console is not null) {
                throw new InvalidOperationException("This loopback submission requires an open tick boundary window.");
            }
            boundary.Enqueue(() => Mint(payload, principal, operationId, completion: null, console: null));
            return 0L;
        }

        if (requiresInline) { m_server.RequireInlineSubmission(); }
        return Mint(payload, principal, operationId, completion, console);
    }

    /// <inheritdoc/>
    public void SubmitIntent(in IntentSubmission submission) {
        if (m_boundary is { IsOpen: false } boundary) {
            m_pendingIntents.Enqueue(item: submission);
            boundary.Enqueue(submission: m_drainIntent);
            return;
        }
        DeliverIntent(in submission);
    }

    private void DrainQueuedIntent() {
        if (m_pendingIntents.TryDequeue(result: out var queued)) {
            DeliverIntent(submission: in queued);
        }
    }

    private void DeliverIntent(in IntentSubmission submission) {
        if (InputMasked) {
            return;
        }

        IntentTap?.Invoke(obj: submission);
        m_server.EnqueueIntent(submission: in submission);
    }
    /// <inheritdoc/>
    public void SubmitSession(SessionRequest request, Action<SessionReply> completion) {
        ArgumentNullException.ThrowIfNull(argument: completion);

        _ = SubmitEnvelope(new WorldSubmissionPayload.Session(request), request.Principal, Guid.Empty, result => completion(result switch {
            WorldSubmissionResult.Session session => session.Reply,
            WorldSubmissionResult.Refusal refusal => new SessionReply(Accepted: false, AssignedIndex: -1, Reason: refusal.Detail, RosterEcho: string.Empty),
            _ => throw new InvalidOperationException("unexpected loopback session completion"),
        }), console: null);
    }
}
