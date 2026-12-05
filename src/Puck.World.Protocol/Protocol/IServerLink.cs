using Puck.Commands;

namespace Puck.World.Protocol;

/// <summary>The client→server channel: a client submits per-tick intents, authority commands, session requests, and
/// live world edits, and reads back query answers. Every non-intent submission travels as one
/// <see cref="SubmissionEnvelope"/> through the server's single ordered domain (<c>Server.WorldServer.Submit</c>) —
/// never split by kind, so a grant and the command that follows it in the same script are guaranteed to apply in
/// submission order regardless of transport. Loopback submits inline in the host's boundary window and queues
/// fire-and-forget work from outside the window. Every envelope
/// resolves to a typed <see cref="WorldSubmissionResult"/>, delivered to a local caller as an inline completion
/// callback (see <see cref="SubmitSession"/>/<see cref="Query"/>) and, once a wire exists, to a remote caller as a
/// Completion frame. Definition swaps and world mutations still buffer on the server and drain at the tick boundary
/// before intents (they are tick-aligned edits, not synchronous commands) — the envelope model does not change that
/// timing, only how the submission reaches it. Every fire-and-forget non-completion submission
/// (<c>Submit*</c> beside <see cref="SubmitSession"/>) is a <see cref="ServerLinkSubmissions"/> extension method over
/// <see cref="IServerLink.SubmitEnvelope(WorldSubmissionPayload, Principal)"/> — the ONE member an implementation actually writes for all of them — rather than a
/// member of this interface: a default interface method resolves only through an <see cref="IServerLink"/>-typed
/// reference, never through a variable declared as the concrete implementing type, and callers throughout this
/// codebase hold the concrete type. An extension method resolves either way.</summary>
public interface IServerLink {
    /// <summary>Submits one entity's intent for a tick (a connection carries up to four per tick, one per local seat).</summary>
    /// <param name="submission">The tick, entity index, and merged intent.</param>
    void SubmitIntent(in IntentSubmission submission);
    /// <summary>Submits one non-completion-bearing payload behind its acting principal — the shared body every
    /// fire-and-forget <c>Submit*</c> extension method in <see cref="ServerLinkSubmissions"/> forwards to, so the two
    /// ways a submission reaches the server (loopback's local envelope/tap/apply, a federated link's remote
    /// credential/RPC) each implement this ONE member rather than ten near-identical wrappers around their own
    /// submission machinery.</summary>
    /// <param name="payload">The submission payload, already wrapped in its <see cref="WorldSubmissionPayload"/> leaf.</param>
    /// <param name="principal">The acting identity.</param>
    /// <returns>The correlation id the submission's envelope minted — the coordinate a deferred verdict's
    /// <c>WorldEditEcho</c> carries back — or <c>0</c> when none exists (a codec refusal, a link whose envelope is
    /// minted remotely or at a later boundary).</returns>
    long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal);
    /// <summary>Submits one payload while carrying a caller-preserved operation id for a mutation. Implementations
    /// that predate operation metadata retain the two-argument path for non-mutations; a mutation with an empty id is
    /// refused by the canonical frame codec.</summary>
    /// <param name="payload">The submission payload.</param>
    /// <param name="principal">The stamped acting identity.</param>
    /// <param name="operationId">The caller's retry identity.</param>
    long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal, Guid operationId) =>
        ((payload is WorldSubmissionPayload.Mutation)
            ? 0L
            : SubmitEnvelope(
                payload: payload,
                principal: principal
            )
        );
    /// <summary>Submits a payload with an operation id and receives its eventual typed result. Cancellation of the
    /// caller's wait does not withdraw a mutation already admitted to the ordered domain.</summary>
    long SubmitEnvelope(WorldSubmissionPayload payload, Principal principal, Guid operationId, Action<WorldSubmissionResult>? completion) {
        if (payload is WorldSubmissionPayload.Mutation) {
            completion?.Invoke(new WorldSubmissionResult.Refusal(
                Code: "world.transport.operation-metadata-unsupported",
                Detail: "the server link does not implement caller-preserved mutation operation IDs"
            ));
            return 0L;
        }
        var correlation = SubmitEnvelope(
            operationId: operationId,
            payload: payload,
            principal: principal
        );

        completion?.Invoke(WorldSubmissionResult.Ack.Instance);
        return correlation;
    }
    /// <summary>Submits a session/identity request. <paramref name="completion"/> receives the server's reply (assigned
    /// index / rejection / roster echo) — in the local boundary window it fires inline, before this call returns, so a
    /// caller may format its console echo entirely inside the callback with no observable difference from a
    /// synchronous return. Format every console result line from the reply the callback
    /// receives — never from a live read taken after this call returns. Loopback refuses the call outside the window.</summary>
    /// <param name="request">The session request.</param>
    /// <param name="completion">Invoked once with the server's reply.</param>
    void SubmitSession(SessionRequest request, Action<SessionReply> completion);
    /// <summary>Asks the server a read-back query as <paramref name="principal"/>, through the same envelope and query
    /// door (<c>Server.WorldRuleHost.AnswerSubmittedQuery</c>) a wire peer's query crosses: the principal's
    /// <see cref="WorldCapability.Observe"/> grant and, for a session, its live observation decide the answer.
    /// <paramref name="completion"/> receives the composed answer string (printed verbatim by the client) — fires inline
    /// in the local boundary window, before this call returns. Loopback refuses the call outside the window.</summary>
    /// <remarks>Every query names whom it answers: a console verb passes its invocation's stamped principal
    /// (<see cref="CommandContext.Principal"/>), and only the operator's own presentation names
    /// <see cref="Principal.Console"/>. A link whose remote authority identifies its submitter by credential (a
    /// federated door) does not carry <paramref name="principal"/>, as it does not for
    /// <see cref="SubmitEnvelope(WorldSubmissionPayload, Principal)"/>.</remarks>
    /// <param name="query">The read-back query.</param>
    /// <param name="principal">The acting identity the answer is decided for.</param>
    /// <param name="completion">Invoked once with the composed answer.</param>
    void Query(WorldQuery query, Principal principal, Action<QueryAnswer> completion);
    /// <summary>Mints the operation id of a mutation whose caller named none, at the ingress that submits it.</summary>
    /// <param name="principal">The acting principal.</param>
    /// <returns>The id; never <see cref="Guid.Empty"/>.</returns>
    Guid NextOperationId(Principal principal) => WorldOperationIds.Random.Next(principal: principal);
}
/// <summary>The ten fire-and-forget <see cref="IServerLink"/> submission members — every one a thin
/// <see cref="IServerLink.SubmitEnvelope(WorldSubmissionPayload, Principal)"/> wrapper that differs from the next only in which
/// <see cref="WorldSubmissionPayload"/> leaf it wraps its argument in and which of its parameters is the acting
/// principal.</summary>
public static class ServerLinkSubmissions {
    /// <summary>Submits a synchronous authority payload and settles its verdict: a refusal returns
    /// <see cref="CommandResult.Error"/> naming why, and <see cref="WorldSubmissionResult.Ack"/> returns
    /// <paramref name="onAccepted"/>. Over loopback the completion fires inline before this call returns, so the
    /// settled result returns directly; over a remote link it settles when the authority answers.</summary>
    /// <param name="link">The link.</param>
    /// <param name="payload">The synchronous payload to submit.</param>
    /// <param name="principal">The acting identity.</param>
    /// <param name="verb">The submitting verb, as its response line spells it.</param>
    /// <param name="onAccepted">Formats the confirmation when the authority accepts the payload.</param>
    /// <param name="echoes">Optional table that prints a late verdict when the link settles asynchronously.</param>
    /// <returns>The settled verdict when completed inline, or a settling result for an asynchronous link.</returns>
    public static CommandResult SubmitSynchronous(
        this IServerLink link,
        WorldSubmissionPayload payload,
        Principal principal,
        string verb,
        Func<CommandResult> onAccepted,
        WorldDeferredVerbEchoes? echoes = null
    ) {
        var settlement = new CommandSettlement();

        _ = link.SubmitEnvelope(
            completion: result => settlement.Settle(result: result switch {
                WorldSubmissionResult.Ack => onAccepted(),
                WorldSubmissionResult.Refusal refusal => CommandResult.Error(output: $"[{verb}: {refusal.Detail}]"),
                _ => CommandResult.Error(output: $"[{verb}: no authoritative verdict ({result.GetType().Name}); inspect state before any retry]"),
            }),
            operationId: Guid.Empty,
            payload: payload,
            principal: principal
        );

        return CommandResult.Settling(
            late: ((echoes is not null)
                ? echoes.Publish
                : null),
            settlement: settlement
        );
    }
    /// <summary>Submits a mutation and settles from its typed completion, including inline ingress refusals.
    /// Publishes the per-verb result without correlating console echoes across worlds.</summary>
    /// <param name="link">The link.</param>
    /// <param name="mutation">The world mutation to apply.</param>
    /// <param name="echoes">The pending-verb table the echo subscriber consumes.</param>
    /// <param name="verb">The submitting verb, exactly as its response line spells it.</param>
    /// <returns>The verdict itself when the link refused the submission before returning; otherwise a result with no
    /// output of its own that settles with the tick-boundary verdict, which <paramref name="echoes"/> publishes.</returns>
    public static CommandResult Submit(this IServerLink link, WorldMutation mutation, WorldDeferredVerbEchoes echoes, string verb) => link.Submit(
        echoes: echoes,
        mutation: mutation,
        observe: null,
        verb: verb
    );
    /// <summary>Submits a mutation as <see cref="Submit(IServerLink, WorldMutation, WorldDeferredVerbEchoes, string)"/>
    /// does, and hands its typed result to <paramref name="observe"/> after the verdict settles, on whatever thread the
    /// link completes on.</summary>
    /// <param name="link">The link.</param>
    /// <param name="mutation">The world mutation to apply.</param>
    /// <param name="echoes">The pending-verb table the echo subscriber consumes.</param>
    /// <param name="verb">The submitting verb, exactly as its response line spells it.</param>
    /// <param name="observe">Receives the typed result, or <see langword="null"/> for none.</param>
    /// <param name="expectedActivation">The activation of the world whose document the mutation was composed on, which
    /// the server refuses the mutation against when it is not its own, or <see langword="null"/> for none.</param>
    /// <returns>The verdict itself when the link refused the submission before returning; otherwise a result with no
    /// output of its own that settles with the tick-boundary verdict, which <paramref name="echoes"/> publishes.</returns>
    public static CommandResult Submit(this IServerLink link, WorldMutation mutation, WorldDeferredVerbEchoes echoes, string verb, Action<WorldSubmissionResult>? observe, Guid? expectedActivation = null) {
        var settlement = new CommandSettlement();

        _ = link.SubmitWorldMutation(expectedActivation: expectedActivation, mutation: mutation, completion: result => {
            settlement.Settle(result: Verdict(result: result, verb: verb));
            observe?.Invoke(obj: result);
        });
        return CommandResult.Settling(late: echoes.Publish, settlement: settlement);
    }
    /// <summary>Returns a mutation's typed result as the verb's verdict line: the outcome's code and detail, an error
    /// unless the mutation applied.</summary>
    /// <param name="result">The typed result.</param>
    /// <param name="verb">The submitting verb, exactly as its response line spells it.</param>
    /// <returns>The verdict.</returns>
    public static CommandResult Verdict(WorldSubmissionResult result, string verb) => result switch {
        WorldSubmissionResult.Mutation reply when reply.Outcome.Applied => new CommandResult(Output: $"[{verb}: {reply.Outcome.Code} {reply.Outcome.Detail}]"),
        WorldSubmissionResult.Mutation reply => CommandResult.Error(output: $"[{verb}: {reply.Outcome.Code} {reply.Outcome.Detail}]"),
        WorldSubmissionResult.Refusal refusal => CommandResult.Error(output: $"[{verb}: {refusal.Code} {refusal.Detail}]"),
        _ => CommandResult.Error(output: $"[{verb}: no authoritative mutation verdict; inspect state before any retry]"),
    };
    /// <summary>Submits a validated authority command for one entity. Applies synchronously at submit (like a grant or
    /// a session request), so a query following it in the same script observes its effect.</summary>
    /// <param name="link">The link.</param>
    /// <param name="command">The command to apply.</param>
    public static void SubmitCommand(this IServerLink link, WorldCommand command) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Command(Value: command),
        principal: command.Principal
    );
    /// <summary>Submits a live window-composition override (<c>view.override layout</c>/<c>view.override camera</c>). Applies synchronously
    /// at submit (like a command): the server checks <paramref name="principal"/> holds <see cref="WorldCapability.Control"/>
    /// over <see cref="GrantSubject.Composition"/>, and on accept pushes it to the client's composer through
    /// <see cref="IClientSink.DeliverComposition"/>. Not durable — it never enters the document or the journal.</summary>
    /// <param name="link">The link.</param>
    /// <param name="composition">The composition override.</param>
    /// <param name="principal">The acting identity the override is checked against.</param>
    public static void SubmitComposition(this IServerLink link, WorldComposition composition, Principal principal) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Composition(Value: composition),
        principal: principal
    );
    /// <summary>Submits a subject-bearing write into one of a body's authored target registers. The server re-resolves
    /// the subject and applies the authored envelope before changing the register.</summary>
    /// <param name="link">The link.</param>
    /// <param name="designation">The proposed target-register write.</param>
    /// <param name="principal">The acting identity.</param>
    public static void SubmitDesignation(this IServerLink link, WorldDesignation designation, Principal principal) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Designation(Value: designation),
        principal: principal
    );
    /// <summary>Grants a capability to a principal — the <c>world.grant</c> half. Applies synchronously at submit (like a
    /// command), so the next tick's checks observe it. <paramref name="actor"/> is the principal asking, distinct from
    /// <see cref="WorldGrant.Grantee"/> (the principal receiving it); the server refuses an actor that does not itself
    /// hold <see cref="WorldGrant.Capability"/> over <see cref="WorldGrant.Subject"/> — no privilege escalation through
    /// the grant path. An exclusive grant a different principal already holds exclusively is rejected with a loud line.</summary>
    /// <param name="link">The link.</param>
    /// <param name="grant">The grant to add.</param>
    /// <param name="actor">The acting identity the grant is checked against.</param>
    public static void SubmitGrant(this IServerLink link, WorldGrant grant, Principal actor) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Grant(Value: grant),
        principal: actor
    );
    /// <summary>Submits one generic machine operation through the ordered authority domain.</summary>
    /// <param name="link">The server link.</param>
    /// <param name="operation">The named instance, expected generation, operation id, and detached payload.</param>
    /// <param name="principal">The acting identity checked for Control over the named machine.</param>
    /// <returns>The ordered submission correlation id.</returns>
    public static long SubmitMachineOperation(this IServerLink link, WorldMachineOperation operation, Principal principal) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Operation(Value: operation),
        principal: principal
    );
    /// <summary>Submits a whole-document rebuild-and-swap — <c>world.reset</c> (rebuild from the server's own base),
    /// <c>world.load</c> (rebuild from a different document), or <c>world.reload</c> (re-read the current origin from
    /// disk and rebuild from it). Buffers on the server and applies at the next step boundary: check
    /// <see cref="WorldCapability.Mutate"/> over every section (a rebuild can touch any) → (for
    /// <see cref="WorldRebuildKind.Load"/> without <see cref="WorldRebuildRequest.Force"/>) refuse while the journal
    /// is dirty → validate → swap → full derived rebuild → journal reset → re-mint every admitted peer connection's
    /// admission grant → deliver.</summary>
    /// <param name="link">The link.</param>
    /// <param name="request">The rebuild request.</param>
    /// <param name="principal">The acting identity the rebuild is checked against.</param>
    public static void SubmitRebuild(this IServerLink link, WorldRebuildRequest request, Principal principal) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Rebuild(Value: request),
        principal: principal
    );
    /// <summary>Submits a rebuild like <see cref="SubmitRebuild(IServerLink, WorldRebuildRequest, Principal)"/>
    /// and registers the submitting verb against the minted correlation id for the local authority's echo.</summary>
    /// <param name="link">The link.</param>
    /// <param name="request">The rebuild request.</param>
    /// <param name="principal">The acting identity.</param>
    /// <param name="echoes">The pending-verb table the echo subscriber consumes.</param>
    /// <param name="verb">The submitting verb, exactly as its response line spells it.</param>
    /// <returns>The transport refusal itself when the link refused the submission before returning; otherwise a result
    /// with no output of its own that settles with the tick-boundary verdict.</returns>
    public static CommandResult SubmitRebuild(this IServerLink link, WorldRebuildRequest request, Principal principal, WorldDeferredVerbEchoes echoes, string verb) =>
        SubmitDeferred(link, new WorldSubmissionPayload.Rebuild(Value: request), principal, echoes, verb);
    /// <summary>Submits an undo or a redo of the acting principal's own entries and waits for its local tick-boundary
    /// verdict.</summary>
    /// <param name="link">The server link.</param>
    /// <param name="count">The number of entries to undo or redo.</param>
    /// <param name="principal">The acting identity, whose entries it acts on.</param>
    /// <param name="echoes">The local authority's pending verdict table.</param>
    /// <param name="verb">The submitting verb.</param>
    /// <param name="redo">Whether it redoes what the principal's undos removed.</param>
    /// <returns>A result settling with the verdict or a transport refusal.</returns>
    public static CommandResult SubmitUndo(this IServerLink link, int count, Principal principal, WorldDeferredVerbEchoes echoes, string verb, bool redo = false) =>
        SubmitDeferred(link, new WorldSubmissionPayload.Undo(Count: count, Redo: redo), principal, echoes, verb);

    private static CommandResult SubmitDeferred(IServerLink link, WorldSubmissionPayload payload, Principal principal, WorldDeferredVerbEchoes echoes, string verb) {
        var settlement = new CommandSettlement();
        var correlation = link.SubmitEnvelope(
            completion: result => {
                if (result is WorldSubmissionResult.Refusal refusal) {
                    settlement.Settle(result: CommandResult.Error(output: $"[{verb}: {refusal.Code} {refusal.Detail}]"));
                }
            },
            operationId: Guid.Empty,
            payload: payload,
            principal: principal
        );

        return echoes.Register(
            correlationId: correlation,
            row: ((link as IConsoleServerLink)?.Row?.Row ?? WorldDeferredVerbEchoes.DefaultRow),
            settlement: settlement,
            verb: verb
        );
    }

    /// <summary>Revokes a capability from a principal — the <c>world.revoke</c> half. Applies synchronously at submit;
    /// <see cref="WorldGrant.Exclusive"/> is ignored (the subject is revoked whether or not it was exclusive).
    /// <paramref name="actor"/> is checked against the same administration rule as <see cref="SubmitGrant"/> — it must
    /// itself hold <see cref="WorldGrant.Capability"/> over <see cref="WorldGrant.Subject"/>.</summary>
    /// <param name="link">The link.</param>
    /// <param name="grant">The grant (capability + subject) to revoke.</param>
    /// <param name="actor">The acting identity the revoke is checked against.</param>
    public static void SubmitRevoke(this IServerLink link, WorldGrant grant, Principal actor) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Revoke(Value: grant),
        principal: actor
    );
    /// <summary>Submits a live screen-machine lifecycle change (<c>screen.insert</c>/<c>.eject</c>/<c>.select</c>/
    /// <c>.options</c>/<c>.link</c>/<c>.unlink</c>). Applies synchronously on the server (like
    /// <see cref="SubmitCommand"/>/<see cref="SubmitGrant"/>, never buffered to the tick boundary) — the acting
    /// identity is checked for <see cref="WorldCapability.Control"/> over the named screen (or every named screen,
    /// for a link) before <c>WorldServer.Machines</c> is touched, and the outcome is reported loudly on stderr and
    /// through <c>WorldServer.EchoTap</c>. A following <c>screen.state</c> read observes the settled state
    /// immediately, so <c>body.engage</c>'s auto-insert precheck can submit a <see cref="WorldScreenOp.Select"/>
    /// immediately ahead of the <see cref="WorldCommand.ComposeControl"/> that follows it in the same batch.</summary>
    /// <param name="link">The link.</param>
    /// <param name="op">The screen op.</param>
    /// <param name="principal">The acting identity the op is checked against.</param>
    public static void SubmitScreenOp(this IServerLink link, WorldScreenOp op, Principal principal) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.ScreenOp(Value: op),
        principal: principal
    );
    /// <summary>Submits a live session lever (<c>world.volume</c>, <c>world.shadows</c>, <c>world.target</c>, …) — the
    /// same synchronous submit-and-check shape as <see cref="SubmitComposition"/>: the server checks
    /// <paramref name="principal"/> holds <see cref="WorldCapability.Mutate"/> over the section the lever folds into
    /// (<see cref="WorldSessionLever.Section"/>) and on accept pushes it to the client through
    /// <see cref="IClientSink.DeliverSessionLever"/>. Not durable — live state only, never the document or the
    /// journal.</summary>
    /// <param name="link">The link.</param>
    /// <param name="lever">The lever write.</param>
    /// <param name="principal">The acting identity the lever is checked against.</param>
    public static void SubmitSessionLever(this IServerLink link, WorldSessionLever lever, Principal principal) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Lever(Value: lever),
        principal: principal
    );
    /// <summary>Requests a journal undo of the acting principal's last <paramref name="count"/> edits, or with
    /// <paramref name="redo"/> a redo of what its undos removed (the undo engine is replay: restore the loaded base and
    /// deterministically replay the journal without the undone entries through the same apply path). Buffers on the
    /// server and drains at the next step boundary, in FIFO order with mutations and swaps. Journal control is
    /// Mutate-capability territory: the server checks <paramref name="principal"/> holds
    /// <see cref="WorldCapability.Mutate"/> over every section before it replays.</summary>
    /// <param name="link">The link.</param>
    /// <param name="count">How many of the principal's edits to undo or redo (at least 1).</param>
    /// <param name="principal">The acting identity, whose edits it acts on and which the request is checked against.</param>
    /// <param name="redo">Whether it redoes the principal's undone edits.</param>
    public static void SubmitUndo(this IServerLink link, int count, Principal principal, bool redo = false) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Undo(Count: count, Redo: redo),
        principal: principal
    );
    /// <summary>Submits a live world edit. Buffers on the server and drains at the next step boundary before intents:
    /// compose a candidate definition → revalidate the whole document → on failure reject loudly (definition unchanged) →
    /// on success swap the live definition, append to the journal, rebuild the changed section's derived state, and
    /// deliver the new definition to the client.</summary>
    /// <param name="link">The link.</param>
    /// <param name="mutation">The world mutation to apply.</param>
    /// <param name="operationId">The caller-preserved retry identity, or empty to mint one for this submission.</param>
    /// <param name="completion">The eventual typed result, including a named ingress refusal.</param>
    /// <param name="expectedActivation">The activation of the world whose document the mutation was composed on, which
    /// the server refuses the mutation against when it is not its own, or <see langword="null"/> for none.</param>
    /// <returns>The minted correlation id (see <see cref="IServerLink.SubmitEnvelope(WorldSubmissionPayload, Principal, System.Guid)"/>).</returns>
    public static long SubmitWorldMutation(this IServerLink link, WorldMutation mutation, Guid operationId = default, Action<WorldSubmissionResult>? completion = null, Guid? expectedActivation = null) => link.SubmitEnvelope(
        payload: new WorldSubmissionPayload.Mutation(ExpectedActivation: expectedActivation, Value: mutation),
        principal: mutation.Principal,
        operationId: ((operationId == Guid.Empty)
        ? link.NextOperationId(principal: mutation.Principal)
        : operationId),
        completion: completion
    );
}
