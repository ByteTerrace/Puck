using System.Collections.Immutable;
using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Hosting;
using Puck.Maths;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public sealed partial class WorldTick {
    /// <summary>Dispatches one server-authored event, either inline or through the ordered domain.</summary>
    /// <param name="serverEvent">The event.</param>
    /// <param name="ordered">Whether to enqueue it on the ordered domain rather than apply it inline.</param>
    /// <param name="input">Whether the event is an authority input: a connection, disconnection or session that no
    /// other recorded entry causes, which the tape records and a replay re-applies. An event that a document install,
    /// a census change, a boot or a landing produces is <see langword="false"/>: its cause is what the tape records,
    /// and re-executing that cause dispatches the event again at the same point of the tick, so taping it too would
    /// apply it twice and the second time ahead of its cause.</param>
    internal void DispatchServerEvent(WorldServerEvent serverEvent, bool ordered, bool input) {
        lock (Host.AuthorityGate) {
            if (Host.AuthorityRetiring) {
                return;
            }
            if (ordered || (BlockedReason is not null)) {
                EnqueueOrdered(entry: new WorldOrderedEntry.ServerEvent(
                    Input: input,
                    Value: serverEvent
                ));
            } else {
                ApplyServerEvent(
                    input: input,
                    serverEvent: serverEvent
                );
            }
        }
    }
    // Drains the ordered domain FIFO until empty, applying each envelope through the same per-kind apply methods the
    // per-kind IServerLink surface called directly, and invoking that entry's completion with the typed result.
    // Callers hold the authority gate. The reentrancy guard therefore only ever sees this thread's own drain: a
    // re-entrant Submit-from-inside-an-apply re-enqueues and returns to the outer drain's loop instead of recursing.
    internal void DrainOrdered() {
        if (m_drainingOrdered) {
            return;
        }

        m_drainingOrdered = true;

        try {
            while (m_ordered.TryDequeue(result: out var entry)) {
                switch (entry) {
                    case WorldOrderedEntry.Submission submission:
                        var result = Host.Document.ApplyEnvelope(
                            envelope: submission.Envelope,
                            completion: submission.Completion
                        );

                        if (result is not null) {
                            submission.Completion?.Invoke(obj: result);
                        }
                        break;
                    case WorldOrderedEntry.ServerEvent serverEvent:
                        ApplyServerEvent(
                            input: serverEvent.Input,
                            serverEvent: serverEvent.Value
                        );
                        break;
                }
            }
        } finally {
            m_drainingOrdered = false;
        }
    }
    // Drain every buffered live edit in FIFO order, applying it at this tick boundary. Delivers the new definition to
    // the client sink ONCE if at least one edit applied (once per step with >=1 applied edit, not once per edit).
    internal bool DrainPendingOps(ulong tick, bool deliver = true) {
        var applied = false;

        Host.Document.TakePreparedRebuilds();
        while (Host.Document.Pending.TryDequeue(result: out var op)) {
            if (op is WorldPendingOp.Mutate { SourceAddonInstanceId: >= 0, Mutation: WorldMutation.UpsertStateCell } first) {
                m_cellBurst.Clear();
                m_cellBurst.Add(item: first);
                while (Host.Document.Pending.TryPeek(result: out var next) &&
                    (next is WorldPendingOp.Mutate { Mutation: WorldMutation.UpsertStateCell } member) &&
                    (member.SourceAddonInstanceId == first.SourceAddonInstanceId) &&
                    (member.Mutation.Principal == first.Mutation.Principal)) {
                    Host.Document.Pending.Dequeue();
                    m_cellBurst.Add(item: member);
                }
                foreach (var member in m_cellBurst) { applied |= ApplyPendingOp(op: member, tick: tick); }
                m_cellBurst.Clear();
                continue;
            }
            applied |= ApplyPendingOp(op: op, tick: tick);

        }

        if (applied && deliver) {
            Host.Document.DeliverPending();
        }

        return applied;
    }

    private readonly List<WorldPendingOp.Mutate> m_cellBurst = [];

    /// <summary>Gets whether this authority froze mid-tick (a guest timed out, a held tick passed its stall, or a
    /// synchronous step, whose caller cannot resume a held tick, ended with its tick held) and steps no further; it
    /// recovers only from its last durable checkpoint.</summary>
    public bool ExecutionInterrupted { get; private set; }

    private bool ApplyPendingOp(WorldPendingOp op, ulong tick) {
        var ok = op switch {
            // An addon-sourced op was already metered at the seam's pre-flight (before decode, deliberately), so
            // re-entering the budget gate here would charge one guest dispatch twice against the same tick's
            // allowance. Every other source — console, loopback, a peer's submission — is metered right here.
            WorldPendingOp.Mutate mutate => Host.TryApplyMutation(
            mutation: mutate.Mutation,
            tick: tick,
            engineTick: CompletedEngineTicks,
            connectionId: mutate.ConnectionId,
            correlationId: mutate.CorrelationId,
            preMetered: (mutate.SourceAddonInstanceId >= 0L),
            derived: (mutate.SourceAddonInstanceId >= 0L)
        ),
            WorldPendingOp.Rebuild rebuild => Host.Document.ApplyRebuild(
            admitMilliseconds: rebuild.AdmitMilliseconds,
            reconstructMilliseconds: rebuild.ReconstructMilliseconds,
            requestBytes: rebuild.RequestBytes,
            request: rebuild.Request,
            principal: rebuild.Principal,
            connectionId: rebuild.ConnectionId,
            correlationId: rebuild.CorrelationId,
            expectedContentHash: rebuild.ExpectedContentHash,
            preparationFailure: rebuild.PreparationFailure,
            admission: rebuild.Admission,
            reload: rebuild.Reload
        ),
            WorldPendingOp.Undo undo => Host.Persistence.ApplyUndo(
            count: undo.Count,
            principal: undo.Principal,
            connectionId: undo.ConnectionId,
            correlationId: undo.CorrelationId,
            redo: undo.Redo
        ),
            _ => false,
        };

        CompletePendingOp(ok: ok, op: op);
        return ok;
    }
    private void CompletePendingOp(WorldPendingOp op, bool ok) {
        // The tape's own completion field: fires exactly once, for exactly the ops ApplyEnvelope's own dispatch
        // threaded one onto — see EnqueueMutation's own remarks.
        if (op is WorldPendingOp.Mutate { OutcomeObserved: { } outcomeObserved }) {
            outcomeObserved(obj: ok);
        }

        if (op is WorldPendingOp.Mutate { Binding: { } binding, Completion: { } completion }) {
            // The live document's version right after this op: the install it produced, or the document it was
            // refused against. A later op of this drain installs past it, never below it.
            var outcome = (ok
                ? WorldMutationOutcome.AppliedOutcome(
                    binding: binding,
                    code: "world.mutation.applied",
                    version: Host.RecipientVersion(recipient: binding.Actor)
                )
                : WorldMutationOutcome.RefusedOutcome(
                    binding: binding,
                    code: Host.Document.LastMutationFailureCode,
                    detail: (Host.Document.LastMutationFailureDetail ?? "mutation was refused"),
                    version: Host.RecipientVersion(recipient: binding.Actor)
                )
            );

            completion(new WorldSubmissionResult.Mutation(Outcome: outcome));
        }

        // The addon mutation seam's I2: an addon-sourced Mutate op's OUTCOME — never its application, which
        // just ran above through the identical machinery a console mutation runs through — routes back to the
        // originating guest's RESERVED answer cell here, at drain time (same Step, before intents). The cell
        // itself is not delivered until ResolveReads(T) stages it into the guest's batch T+1; this only records
        // which verdict that staging will use. A well-formed mutation the document-apply pipeline itself
        // refused (a validation/capacity/cross-row failure — TryApplyMutation already printed the loud reason)
        // answers Rejected, distinct from every dispatch-door refusal the seam's earlier stages produce.
        if ((op is WorldPendingOp.Mutate { SourceAddonInstanceId: >= 0L } addonMutate)) {
            Host.Addons?.CompleteMutation(
                addonInstanceId: addonMutate.SourceAddonInstanceId,
                actOrdinal: addonMutate.ActOrdinal,
                applied: ok,
                refusalCode: (ok ? null : Host.Document.LastMutationFailureCode)
            );
        }

    }

    /// <summary>Delivers a timeline a history seek moved: the whole definition, then the completed tick's snapshot, so
    /// a paused world shows the state it was moved to. The seek withholds every delivery of its span
    /// (<see cref="WorldOutputHub.WithholdsTimeline"/>), so this is the one delivery a viewer observes per seek.</summary>
    internal void PresentRestoredTimeline() {
        using (Host.EnterAtTickBoundary()) {
            Host.ThrowIfTickPending();
            Host.Document.MarkDefinitionDeliveryPending();
            Host.Document.DeliverPending();
            EmitSnapshot(
                stepTicks: m_lastStepTicks,
                tick: m_lastCompletedTick
            );
        }
    }

    // Build and deliver the tick's snapshot to every typed-lane subscriber. Skipped with no subscriber attached, and
    // while a history seek withholds its span.
    private void EmitSnapshot(ulong tick, ulong stepTicks) {
        if (
            !Host.Output.HasTypedSubscribers ||
            Host.Output.WithholdsTimeline
        ) {
            return;
        }

        Host.Output.DeliverSnapshot(snapshot: Host.Document.BuildSnapshot(
            stepTicks: stepTicks,
            tick: tick
        ), lender: Host.Document.TickSnapshotLender);
    }
    // The one door into the ordered domain. The authority gate is held across both the enqueue and the drain, which
    // is what makes m_ordered and m_drainingOrdered single-threaded state rather than shared state: a tick-thread
    // Submit and a socket worker's gated authority operation both reach this queue, and a drain skipped because a
    // different thread held the guard would leave an already-applied population change (an admitted arrival)
    // standing without the grant rows its own event carries. lock is reentrant, so an authority operation that
    // dispatches from inside the gate re-enters here without deadlocking. An entry that arrives while a tick is held
    // across wait slices and could not wait for it (WorldServer.EnterAtTickBoundary) stays queued: the next RunTick, or
    // a paused world's DrainAdministrative, applies it at the boundary.
    private void EnqueueOrdered(WorldOrderedEntry entry) {
        using (Host.EnterAtTickBoundary()) {
            if (
                (entry is WorldOrderedEntry.Submission retiringSubmission) &&
                Host.AuthorityRetiring
            ) {
                retiringSubmission.Completion?.Invoke(Host.RetiredRefusal());
                return;
            }
            m_ordered.Enqueue(item: entry);
            if (BlockedReason is null) { DrainOrdered(); }
        }
    }
    // The live half of link liveness: each DIRECT projection in the tick's frozen graph whose delivered snapshot tick
    // advanced is one refresh. An authored row the source could not resolve contributes no projection at all, which
    // is exactly "nothing was delivered" — the staleness count rises and the grace comparison decides. Replay drives
    // this from taped LinkDelivery entries instead; a shadow server holds no adjacency source, so the two never
    // double-count.
    private void ObserveAdjacencyDeliveries(ImmutableArray<WorldAdjacencyProjection> projections) {
        for (var index = 0; index < projections.Length; index++) {
            var projection = projections[index];

            if (
                !projection.Direct ||
                !Host.Events.ObserveLinkDelivery(
                adjacencyName: projection.Name,
                deliveredTick: projection.Neighbour.SnapshotTick
            )
            ) {
                continue;
            }

            Host.LinkDeliveryTap?.Invoke(obj: projection.Name);
        }
    }
    private void StepCore(in FixedStepContext context, ImmutableArray<WorldAdjacencyProjection> adjacency) {
        m_cues.Clear();
        m_cueMusicBoundary = 0;
        using var work = HostFrameWork.Measure(HostFrameWorkPart.TickIngress);
        Host.Input.BeginInterval(interval: new WorldInputInterval((context.Tick + 1), (context.ElapsedTicks - context.StepTicks), context.StepTicks,
            ((m_musicClock is { } capturedClock) ? new(capturedClock.ElapsedTicks, capturedClock.TicksPerBeat, capturedClock.BeatsPerBar) : null)));
        TapFederatedIntents();
        // Settled here, before anything below can compose or rebase a mutation: context.ElapsedTicks is this whole
        // step's own engine-time coordinate (the exact engine tick the step completes at), so every write and read
        // this tick performs — an administrative mutation drained below, a rule's own writes, a response sweep —
        // rebase an Advance epoch, or reads one, against the SAME value. Reassigned identically at the step's own
        // end (m_lastCompletedEngineTicks = context.ElapsedTicks); setting it again there is a no-op.
        m_lastCompletedEngineTicks = context.ElapsedTicks;
        m_deliveryTick = (context.Tick + 1UL);
        Host.Population.BeginAdjacencyContacts(tick: m_deliveryTick, adjacency: adjacency);
        // Read the same pinned image that arrivals, contact and rendering use for this tick.
        ObserveAdjacencyDeliveries(adjacency);
        // The per-tick mutation-dispatch allowance opens HERE, before either half of the tick that spends it: the
        // addon seam's pre-flight (TickAddons, immediately below) and the drain that applies what it — and every peer
        // submission buffered since the last step — enqueued.
        Host.MutationBudget.BeginTick();
        Host.BeginCellWriteTick();
        foreach (var scope in Host.ScopedReplaySpan) { scope.BeforeTick(); }
        Host.EndObserverEndedSessions();
        Host.Extensions.Drain();
        try { Host.Addons?.TickAddons(tick: (context.Tick + 1UL)); } catch (TimeoutException) {
            // Wall time is a host failure, never a simulation result. Keep the last durable boundary intact.
            ExecutionInterrupted = true;
            Host.FreezeForRetirement();
            throw;
        }
        _ = DrainPendingOps(tick: context.Tick, deliver: false);
        WorldAdjacencyOwnership.ResolveContinuations(server: Host);
        Host.InputHold.PrepareParticipants(population: Host.Population);

        m_tickWrittenCount = 0;
        Host.Input.RefreshPermissions();

        while (m_intents.TryDequeue(result: out var submission)) {
            // A session's screen input names no body: it latches on the session itself, for the rules to read. A
            // session's submission naming a body drives that body like any other principal's, under its grants.
            if (
                (submission.Principal.Kind == PrincipalKind.Session) &&
                (submission.EntityIndex < 0)
            ) {
                _ = Host.GrantTable.TryLatchSessionInput(submission: in submission);

                continue;
            }

            if (Host.Body(index: submission.EntityIndex) is not { } body) {
                continue;
            }

            _ = ApplyIntentSubmission(
                body: body,
                submission: in submission
            );
        }

        ApplyRoutedInputs();
        ApplyFederatedIntents();

        Host.Addons?.ApplyContributions(tick: (context.Tick + 1UL));
        Host.Input.RefreshPermissions();
        // Each owner's own presses, after its producer's input and before any body steps: the one pass that writes a
        // script stream (WorldInputRuntime.AdmitScripts).
        Host.Input.AdmitScripts();
        FoldChannelContributions();
        Host.InputHold.Apply(population: Host.Population);

        // Settle m_contended for real now that the WHOLE tick's writers have run — the seat drain AND the addon
        // contributions: a queue's dequeue order says nothing about whether a body was genuinely contended for the tick
        // as a whole, only ReportContention's own observation of the FULL set could (see its remarks) — this is that
        // observation, applied once per tracked entity rather than mid-drain.
        for (var index = 0; (index < m_tickWrittenCount); index++) {
            m_contended[m_tickWrittenEntity[index]] = m_tickCollided[index];
        }

        var tick = (context.Tick + 1UL);

        // Route input is resolved against the pre-move pose and consumed by the body step.
        ResolveEngageProbes(tick: tick);

        var stepStartEngineTick = (context.ElapsedTicks - context.StepTicks);
        work.Next(HostFrameWorkPart.TickMotion);

        // Release every carry relationship this tick's drain invalidated (a partner gone inactive, a kit retune away
        // from the facet either side needs) BEFORE the advance passes, so an orphaned target re-enters rigid
        // integration and contact in the same tick its carrier disappeared rather than skipping one.
        Host.Engagement.ResolveMounts();
        // The strike stage keeps where every body stands as the tick begins, and takes the tick's meetings once the bodies
        // have stepped, before any rule writes (WorldPopulation.Strikes.cs).
        Host.Population.BeginStrikes();
        // The bodies sample what they read of the field regions before either half of the tick advances them, so a
        // medium hold's phase-4 law reads this tick's surface, never last tick's.
        Host.Population.StepBodies(
            definition: Host.Document.Definition,
            tick: tick,
            stepTicks: context.StepTicks,
            stepStartEngineTick: stepStartEngineTick,
            regionResistance: RegionResistance(tick: tick),
            jobs: Host.Jobs
        );
        Host.Population.ResolveStrikes(stepTicks: context.StepTicks, tick: tick);
        // The nets step on the authority alone, after the bodies that hold and lean on them have moved, so the next tick's
        // contact colliders and rides read where this tick's bodies left them (WorldPopulation.StepNets).
        Host.Population.StepNets(definition: Host.Document.Definition, engineTick: stepStartEngineTick, stepTicks: context.StepTicks, tick: tick);
        // Kit effects have settled their authoritative cells. Install their input barrier before world rules
        // can observe a released action and accidentally use it to enter the old mode again.
        if (!Host.Input.TrySynchronize(activation: 0, reason: out var inputModeReason)) { throw new InvalidOperationException(message: inputModeReason); }
        var designations = Host.Population.DesignationOutputs;

        for (var ordinal = 0; (ordinal < designations.Count); ordinal++) {
            var designation = designations[ordinal];

            _ = Host.Document.ApplyDesignationCore(
                designation: designation,
                principal: Principal.Console,
                knownSubject: true,
                connectionId: SubmissionEnvelope.LocalConnectionId,
                correlationId: 0
            );
        }
        Host.Population.ClearDesignationOutputs();

        // Kit-fired `generate` effects, staged during THIS tick's advance and enqueued through the ORDINARY mutation
        // pipeline for the NEXT tick's drain — the same door a console world.generate and a world rule both use, so
        // one mechanism covers all three rather than three. The one-tick latency is real and reported: this is the
        // first ActionEffect to write the DOCUMENT rather than per-body state, so it is the first to pay the
        // pipeline's own round trip. The acting principal is Principal.World whichever body fired it — the
        // effect is the world's authored program acting, not the seat (see that principal's remarks).
        var invocations = Host.Population.GeneratorInvocationOutputs;

        for (var ordinal = 0; (ordinal < invocations.Count); ordinal++) {
            var invocation = invocations[ordinal];

            Host.EnqueueMutation(mutation: new WorldMutation.Generate(
                Principal: Principal.World,
                Row: invocation.Row
            ));
        }

        Host.Population.ClearGeneratorInvocationOutputs();

        if (Host.Population.DurableStateOutputs is { Count: > 0 } durableOutputs) {
            Host.DurableStateOutputTap?.Invoke(obj: durableOutputs);
            for (var ordinal = 0; (ordinal < durableOutputs.Count); ordinal++) {
                var output = durableOutputs[ordinal];
                var submission = new WorldDocumentSubmission(
                    SourceDocumentId: (Host.Document.Definition.DocumentId ?? string.Empty),
                    OwnerDocumentId: output.PlayerId,
                    Tick: output.Tick,
                    Slot: output.Value.Name,
                    Kind: output.Kind,
                    StorageKind: output.StorageKind,
                    Value: ((output.StorageKind == ActionStateKind.Counter)
                    ? output.Value.Value.Value
                    : checked((long)output.Value.TimerTicks))
                );

                Host.Document.LastDocumentReceipt = Host.Profiles.Submit(submission: submission);
                Host.DocumentSubmissionTap?.Invoke(obj: Host.Document.LastDocumentReceipt.Value);
            }
        }

        // Route edges use the same composition and release operations as explicit commands.
        foreach (var probe in m_engageProbes) {
            if (Host.Body(index: probe.Body) is not { } prober || !prober.EngagedOn(tick: tick)) {
                continue;
            }

            var principal = probe.Principal;

            if (Host.Input.TryGet(input: out var probeOwner, principal: principal) && (probeOwner!.Epoch != probe.Epoch)) { continue; }
            var target = probe.Target;

            Host.Input.BeginActivationScope();
            try {
                if (probe.Channel >= 0) { Host.Input.ObserveHeld(principal, ((ushort)probe.Channel)); }
                if (probe.Leaving) {
                    if (
                        (Host.Engagement.ReleaseTarget(
                            actor: principal,
                            entityIndex: probe.Body,
                            principal: principal,
                            target: target
                        ) == ControlOutcome.Dissolved) &&
                        Host.Output.HasNarrationSink
                    ) {
                        Host.Output.Narrate(
                            channel: "world.engage",
                            text: $"[world.engage: {principal.Describe()} left {target.Describe()} — context button]"
                        );
                    }

                    continue;
                }

                if (target.Kind == GrantSubjectKind.Screen && !Host.Engagement.TryFreeSeat(target.Value, principal, out _)) { continue; }
                if (target.Kind == GrantSubjectKind.Body && Host.Engagement.HasMountDriver(target)) { continue; }
                if (Host.Engagement.Compose(
                    actingPrincipal: principal,
                    entityIndex: probe.Body,
                    exclusive: probe.Exclusive,
                    target: target,
                    targetPrincipal: principal
                )) {
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(
                            channel: "world.engage",
                            text: $"[world.engage: {principal.Describe()} auto-engaged {target.Describe()} — context button]"
                        );
                    }
                }
            } finally {
                Host.Input.EndActivationScope();
            }
        }

        // Collect this tick's world-scoped events AFTER the population settles (so positions/occupancy are this
        // tick's) and BEFORE the addon read pump, so ResolveReads can stage them into the SAME batch as this tick's
        // disclosures/answers.
        work.Next(HostFrameWorkPart.TickEvents);
        Host.Events.Collect(
            definition: Host.Document.Definition,
            listeners: WorldEventListeners.Granted(grants: Host.GrantTable),
            population: Host.Population
        );
        work.Next(HostFrameWorkPart.TickRules);

        // The music clock advances before the rules, so a clock(...) read sees this tick's position. The boundary it
        // crossed, with any engaged diegetic instrument's beat folded in (InstrumentClockBoundary's remarks say why
        // holding the screen application is the whole gate and why only Beat is contributed), is delivered with the
        // tick's cues: each listener's score steps on it.
        if (m_musicClock is { } musicClock) {
            var previousElapsedTicks = musicClock.ElapsedTicks;
            var boundary = musicClock.Advance(stepTicks: context.StepTicks) | Host.InstrumentClockBoundary(
                previousElapsedTicks: previousElapsedTicks,
                currentElapsedTicks: musicClock.ElapsedTicks
            );

            m_cueMusicBoundary = (byte)boundary;
        }

        // World rules evaluate HERE — after the event feed (so a $region gate reads this tick's settled occupancy)
        // and before the addon read pump and the snapshot (so a rule's write is visible to the same tick's guest
        // reads and delivery).
        Host.RuleHost.EvaluateWorldRules(
            tick: tick,
            stepTicks: context.StepTicks
        );
        // A kit action this tick's advance fired and a rule's setBodyState have both written by now, so a body whose
        // size or selecting register moved takes its scale, kit and look before the snapshot and its next advance.
        work.Next(HostFrameWorkPart.TickFields);
        Host.Population.SyncBodyCells(definition: Host.Document.Definition);
        Host.GrantTable.SettleSessionPresses();
        StepBoardEnforcement(tick: tick);
        work.Next(HostFrameWorkPart.TickSearch);
        Host.StepSearch(tick: tick);
        work.Next(HostFrameWorkPart.TickFields);
        StepFields(tick: tick);
        // Every tick-driven deadline recovery evaluates on the same terms, right beside rules — see SweepDeadlines'
        // own remarks.
        SweepDeadlines(tick: tick);
        // Placement response sweep — AFTER StepFields, so a response condition reads this tick's own lattice writes;
        // a state-driven prototype swap for a placement carrying a Respond trait (see WorldPlacementResponse).
        work.Next(HostFrameWorkPart.TickResponses);
        SweepPlacementResponses(tick: tick);
        // After the sweep, so the holdings it installed decide who holds each carried device this tick.
        ReleaseCarriedScreens();
        GateMachines(tick: tick);
        // Placement deal sweep — after the rule frame has folded, so a cell a rule wrote this tick deals on this
        // tick; each dealt template's children follow its row (see WorldPlacementDeal).
        SweepPlacementDeals(tick: tick);
        // A response or deal install is delivered on the tick that made it. Left pending, it would ride the next
        // delivery some later change happens to trigger, a hidden-only one included, so its delivery tick would tell
        // a recipient that something it cannot read moved.
        Host.Addons?.ResolveReads(tick: (context.Tick + 1UL));
        // Fold this tick's routed intents into their targets BEFORE the snapshot is built.
        Host.Engagement.FoldTick(
            input: Host.Input,
            replaysInput: Host.ReplaysInput
        );
        Host.ReplaysInput = false;

        // machines[].memory bindings poke a moved cell into its machine and mirror a machine's moved byte into its
        // cell — see WorldServer.NamedMachineMemory.cs. Runs right before the machine steps so a Write binding's poke
        // reaches it before this tick's advance.
        work.Next(HostFrameWorkPart.TickMachines);
        Host.SyncNamedMachineMemory(tick: tick);

    }

    private void FinishMachineRouting() {
        // A body-target route's contribution lands on the TARGET's NEXT tick — FoldTick runs after this tick's
        // population has already advanced, so there is no earlier point this tick where the target could still fold
        // it in. This is derived output, not a second admission of the owner's events. Replay re-derives it;
        // checkpoints retain the pending fold and the exact source lifetime/mapping it belongs to.
        foreach (var contribution in Host.Engagement.BodyContributions) {
            QueueRoutedInput(contribution: contribution);
        }
        Host.Engagement.CompleteBodyRouting();

    }

    private WaitReason? FinishTick(in FixedStepContext context, ref WorldDocument.SnapshotOperation snapshot, WaitDeadline deadline) {
        using var work = HostFrameWork.Measure(HostFrameWorkPart.TickDelivery);
        var tick = context.Tick + 1UL;
        var deliver = Host.Output.HasTypedSubscribers && !Host.Output.WithholdsTimeline;
        WorldSnapshot frame = default;
        if (((snapshot.Partitions > 0) || deliver) &&
            (Host.Document.TryBuildTickSnapshot(tick, context.StepTicks, ref snapshot, deadline, out frame) == WaitOutcome.DeadlinePassed)) {
            return Puck.Hosting.Jobs.JobPool.JoinWait;
        }
        Host.Document.DeliverPending();
        if (deliver) {
            m_deliveringCues = true;
            try { Host.Output.DeliverSnapshot(in frame, lender: Host.Document.TickSnapshotLender); } finally { m_deliveringCues = false; }
        }
        m_pendingTick.Delivered = true;
        m_cues.Clear();
        m_lastCompletedTick = tick;
        m_lastStepTicks = context.StepTicks;
        m_lastCompletedEngineTicks = context.ElapsedTicks;
        return null;
    }

    /// <summary>Applies one submission to a live body under the per-tick Drive check, and returns the verdict that
    /// decided it. The one write path every intent producer shares — the seat drain and every mounted addon's staged
    /// contributions — so authority, the fold routing below, and the denial latch can never diverge between them.
    /// <para>A submission whose principal does not hold <see cref="WorldCapability.Drive"/> over the target body
    /// applies nothing and is reported once per denial episode (a revoked driver keeps submitting; the first
    /// refused tick logs, then the body idles until re-granted). Allocation-free, O(1). The line prints the
    /// verdict's reason, so distinct denial causes such as "exclusively reserved by seat1" and "no grant names it"
    /// surface as distinct messages. The <c>m_driveDenied</c> reporting latch stays deliberately outside the
    /// verdict.</para>
    /// <para>An allowed submission then routes one of two ways, because one body has exactly one base: the
    /// participant that owns it. The body's owning seat or peer (its principal index equals the entity index) — or
    /// any principal when the body is not human-occupied (<see cref="WorldPopulation.IsHumanOccupied"/>: an
    /// unoccupied body is a bot at full authority by construction) — writes through
    /// <see cref="WorldBody.SubmitIntent"/>, which overwrites, and this tick's write is tracked for contention
    /// reporting. Everything else — an addon's contribution, or a different seat co-driving a body it does not own
    /// — is staged into the per-tick contribution set instead (<see cref="StageContribution"/>, which carries both
    /// the submission's intent and its held-channel composition image) and folded later by
    /// <see cref="FoldChannelContributions"/>; it is never tracked as contention, because a consented (or
    /// default-denied) contribution is a deliberate composition path, not a race.</para></summary>
    /// <param name="body">The live body the submission targets — the caller resolves it, because a submission
    /// naming an entity that holds no body is not an authority outcome and must not be answered as one.</param>
    /// <param name="submission">The tick, entity index, principal, intent, and held-lane image.</param>
    /// <returns>The permission decision and semantic ingress result; a permitted malformed or stale batch is still refused.</returns>
    /// <remarks>A body carrying a nonzero cell on a <see cref="WorldStateRow.GatesDrive"/> row
    /// (<see cref="TryDriveGateVerdict"/>, resynced from live document state — see
    /// <see cref="WorldGrants.SyncState"/>) has its intent refused before the grant table is checked, regardless of
    /// any Drive hold, including an exclusive reservation: a status effect is a fact about the body, not about who
    /// is allowed to drive it, so it outranks a principal that genuinely holds Drive. No rule or effect touches the
    /// grant table to express this; the check reads the state fact directly, the same "deciding fact beyond the
    /// static grant table" shape <see cref="GrantRule.OwnershipHold"/> reads a different fact through. The gate is
    /// released, never latched: once the gate row's cell reads zero, this check passes straight through to the
    /// ordinary <see cref="WorldGrants.Allows"/> call below. <see cref="WorldDocument.ApplyCommand"/>'s generic Drive gate checks
    /// the same <see cref="TryDriveGateVerdict"/> before its own <see cref="WorldGrants.Allows"/> call, so a
    /// scripted tape segment (<c>body.fly</c>/<c>EnqueueSegment</c>) is refused by the same fact a raw per-tick
    /// channel submission is.</remarks>
    /// <param name="remote">Whether the batch came from another process, whose claimed capture times this authority
    /// decides (<see cref="WorldInputOwner.TryAdmit"/>'s <c>retime</c>) and whose refusal its caller narrates.</param>
    /// <param name="wait">The ticks the batch waited at this authority before this tick, which its answer carries.</param>
    internal WorldIntentAdmission ApplyIntentSubmission(WorldBody body, in IntentSubmission submission, bool remote = false, ulong wait = 0) {
        var inputOwner = (submission.InputOwner ?? submission.Principal);
        var ownsInput = ((inputOwner == submission.Principal) || Host.Input.IsController(inputOwner, submission.Principal, submission.EntityIndex));

        // Taken or refused, a batch its owner sent is answered in this tick, before any check below can refuse it.
        if (ownsInput) { Host.Input.Answer(batch: submission.Input, bodyIndex: submission.EntityIndex, principal: inputOwner, wait: wait); }
        var gated = TryDriveGateVerdict(
            bodyIndex: submission.EntityIndex,
            verdict: out var gatedVerdict
        );
        var verdict = (gated
            ? gatedVerdict
            : Host.GrantTable.Allows(
                principal: submission.Principal,
                capability: WorldCapability.Drive,
                subject: GrantSubject.Body(index: submission.EntityIndex)
            )
        );

        if (!verdict.IsAllowed) {
            // One line for a denial's whole span: the text is built only when the body is not already denied, since a
            // denied seat submits every tick.
            if (!m_driveDenied.Has(key: submission.EntityIndex)) {
                var denial = verdict.DescribeRefusal(
                    actor: submission.Principal,
                    dropped: "intent dropped, body idle",
                    subject: $"body:{submission.EntityIndex}",
                    verb: "drive"
                );

                if (m_driveDenied.Set(key: submission.EntityIndex, reason: denial) && Host.Output.HasNarrationSink) {
                    Host.Output.Narrate(
                        channel: "world.grant denied",
                        text: $"[world.grant denied: {denial}]"
                    );
                }
            }

            return new(verdict);
        }

        _ = m_driveDenied.Clear(key: submission.EntityIndex);

        if (!ownsInput) {
            return new(InputRefusal: "input.owner: this actor does not own the submitted controller session and route", Permission: verdict);
        }
        var sourceTable = (Host.Input.TryGet(input: out var admittedOwner, principal: inputOwner)
            ? admittedOwner!.Mapping.Channels : body.Channels);

        if (Host.GrantTable.TryGetChannelReach(submission.Principal, GrantSubject.Body(index: submission.EntityIndex), sourceTable, out var reach)) {
            for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
                if (sourceTable.IsDeclared(ordinal: ordinal) &&
                    ((submission.Intent[ordinal] != FixedQ4816.Zero) || (submission.Input.Image[ordinal] != FixedQ4816.Zero)) &&
                    !reach.Contains(ordinal: ordinal)) {
                    return new(verdict, $"input.permission: Drive reach excludes '{sourceTable.Name(ordinal: ordinal)}'");
                }
            }
        }
        var input = submission.Input;

        if (!Host.Input.TryAdmit(batch: in input, bodyIndex: submission.EntityIndex, presses: out var presses, principal: inputOwner, reason: out var reason, retime: remote)) {
            Host.Input.RejectControllerBatch(principal: inputOwner);
            if (!remote && m_inputRefused.Set(key: submission.EntityIndex, reason: reason) && Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "input.refused", text: $"[input.refused: {inputOwner.Describe()} body:{submission.EntityIndex}: {reason}]");
            }
            return new(InputRefusal: reason, Permission: verdict);
        }
        if (!remote) { _ = m_inputRefused.Clear(key: submission.EntityIndex); }
        var applied = WorldAcceptedInput.Fold(mapping: Host.Population.InputCatalog.Mappings[input.Mapping], presses: in presses, submission: in submission, target: body.Channels);

        foreach (var scope in Host.ScopedReplaySpan) { scope.Observe(intent: in submission); }
        ApplyAcceptedBodyInput(applied: in applied, body: body);
        return new(verdict);
    }

    private void ApplyAcceptedBodyInput(WorldBody body, in WorldAcceptedInput applied) {
        Host.InputHold.ObserveMeasurement(submission: in applied);

        var bodyIndex = applied.EntityIndex;
        var isOwningParticipant = (((applied.Principal.Kind == PrincipalKind.Seat) || (applied.Principal.Kind == PrincipalKind.Peer)) && (applied.Principal.Index == bodyIndex));
        var occupied = Host.Population.IsHumanOccupied(bodyIndex: bodyIndex);

        if (
            isOwningParticipant ||
            !occupied
        ) {
            ReportContention(
                entityIndex: bodyIndex,
                principal: applied.Principal
            );
            var submitted = body.TakeOwnerInput(applied: in applied);

            if (isOwningParticipant) {
                // This tick's `h` and its held-device image — never the ladder's winner (a tape still outranks the
                // former; see WorldBody.NextIntent). Recorded even when nothing ends up contributing this tick, so
                // FoldChannelContributions's common-case check (m_hasContribution) stays the only extra cost an
                // uncontended body pays. The held image is recorded because the fold may have to REPLACE the direct
                // write above with the max of it and a contributor's own composition act.
                m_ownerBase[bodyIndex] = submitted;
                m_ownerHeld[bodyIndex] = applied.HeldChannels;
                m_hasOwnerBase[bodyIndex] = true;
                // The read-back's baseline for THIS write: no pool, no contributors — true unless
                // FoldChannelContributions (below, later this same tick) overwrites it with a real fold, because a
                // contribution actually landed. Reset rather than left stale, so a body contended two ticks ago and
                // quiet since does not keep reporting a pool that no longer exists.
                RecordDirectChannelRead(
                    intent: submitted,
                    seat: bodyIndex
                );
            }
        } else {
            StageContribution(
                bodyIndex: bodyIndex,
                principal: applied.Principal,
                submission: in applied
            );
        }

    }

    /// <summary>Re-applies a server-authored event through the population and grant doors. Replay calls this same
    /// method; there is no state-install bypass.</summary>
    /// <param name="serverEvent">The ordered event.</param>
    /// <param name="input">Whether the event is an authority input the tape records (see
    /// <see cref="DispatchServerEvent"/>).</param>
    /// <param name="replayed">Whether the event comes from a tape rather than from the door that dispatched it.</param>
    /// <remarks>A principal's rows live exactly as long as the principal. An end revokes what the principal holds as the
    /// end applies, and an admission mints only for a principal that still stands as it applies: a live admission whose
    /// principal ended between its dispatch and its apply (a body rolled back, departed or retired while its event
    /// waited behind a held tick, a session ended, reset or restored away) applies nothing and is not taped. A replayed
    /// admission is the one that applied, so it applies as recorded.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="serverEvent"/> is <see langword="null"/>.</exception>
    internal void ApplyServerEvent(WorldServerEvent serverEvent, bool input, bool replayed = false) {
        ArgumentNullException.ThrowIfNull(argument: serverEvent);

        switch (serverEvent) {
            case WorldServerEvent.PeerAdmitted admitted:
                if (!replayed) {
                    if (Standing(admitted: admitted) is not { } standing) { return; }
                    serverEvent = admitted = standing;
                }
                foreach (var peer in admitted.Entries) {
                    Host.Population.ApplyPeerAdmitted(
                        grantTemplates: [],
                        peer: in peer
                    );

                    foreach (var stale in Host.GrantTable.StalePeerGenerations(
                        index: peer.BodyIndex,
                        currentGeneration: peer.Admission.Generation
                    )) {
                        Host.Input.Reset(stale);
                        foreach (var row in Host.GrantTable.Rows(principal: stale)) {
                            Host.Revoke(
                                grant: row,
                                actor: Principal.Console
                            );
                        }
                    }

                    Host.GrantTable.RevokeStaleEmbodiments(index: peer.BodyIndex);
                }

                var installedGrants = new List<WorldGrant>();
                foreach (var grant in admitted.MintedGrants.OrderByDescending(keySelector: row => (row.Capability == WorldCapability.Operate))) {
                    if (Host.GrantTable.TryGrant(grant, Principal.World, out var grantReason)) { installedGrants.Add(item: grant); } else { Host.Document.DenyGrantTable(("admission grant refused: " + grantReason), SubmissionEnvelope.LocalConnectionId, 0); }
                }

                foreach (var peer in admitted.Entries) {
                    var installedTemplates = WorldGrants.AdmissionTemplatesFor(
                        mintedGrants: installedGrants,
                        peer: peer
                    );

                    Host.Population.SetPeerAdmissionInstalledGrantTemplates(
                        bodyIndex: peer.BodyIndex,
                        grantTemplates: installedTemplates
                    );
                }

                break;
            case WorldServerEvent.PeerDisconnected disconnected:
                // The body parks with grace; the authority does not. Park serves body continuity (pose, durable
                // state, collidability, targetability) and ApplyPeerDisconnected still defers that half to
                // ReclaimExpiredParks. Authority follows the CONNECTION: while disconnected, nothing can exercise
                // the generation's rows, yet an Exclusive subject it reserved would refuse every live acquirer —
                // for the whole grace window, and forever at rate 0, where the compiled grace is Never and no sweep
                // ever runs. Release is therefore unconditional here, the same path a non-parking disconnect (an
                // authored-zero grace, or no live match) takes; a verified-identity reconnect that resumes the
                // parked BODY re-mints its admission templates through the ordinary PeerAdmitted event
                // (WorldServer.TryAdmitVerifiedParticipant's resume arm), so only live acquisitions beyond the
                // templates fail to survive the gap. The rows are read here, as the event applies, never when it was
                // dispatched: a connection that drops before its admission drained has its PeerAdmitted queued ahead of
                // this event, and the rows that admission mints are this generation's like any other. This apply is the
                // one place a peer generation's rows end, so they live exactly as long as its connection; replay
                // re-derives the identical revocations at the identical tick.
                var revoked = new List<WorldGrant>();

                foreach (var peer in disconnected.Entries) { revoked.AddRange(collection: Host.GrantTable.Rows(principal: peer.Identity)); }
                foreach (var peer in disconnected.Entries) {
                    Host.Input.Reset(peer.Identity);
                    Host.Population.ApplyPeerDisconnected(
                        peer: in peer,
                        tick: Host.NextInputTick,
                        revokedGrants: revoked
                    );
                    // Asked of the generation, not the index: a reconnect under bodies.reconnect's Fresh retires its
                    // parked body live and may already have admitted the new arrival at the same index by the time
                    // this event drains, where a replay finds the index empty.
                    if (!(Host.Population.IsActive(index: peer.BodyIndex) && (Host.Population.OccupantPrincipal(index: peer.BodyIndex) == peer.Identity))) {
                        Host.TransferEscrow.RetireDepartedPeer(peer: peer.Identity);
                    }
                    if (!Host.ReplaysInput) { Host.ClosePeerTransport(principal: peer.Identity); }
                }

                foreach (var grant in revoked) {
                    Host.Revoke(
                        grant: grant,
                        actor: Principal.Console
                    );
                }

                break;
            case WorldServerEvent.SessionAdmitted admitted:
                if (!replayed) {
                    if (Host.GrantTable.DecidePendingSession(admitted: admitted) is not { } decided) { return; }
                    serverEvent = admitted = decided;
                }
                Host.GrantTable.ApplySessionAdmitted(admitted: admitted);

                break;
            case WorldServerEvent.SessionEmbodied embodied:
                if (!Host.GrantTable.ApplySessionEmbodied(embodied: embodied)) { return; }

                break;
            case WorldServerEvent.SessionEnded ended:
                Host.GrantTable.ApplySessionEnded(ended: ended);

                break;
            default:
                if (Host.Output.HasNarrationSink) {
                    Host.Output.Narrate(
                        channel: "world.server-event refused",
                        text: $"[world.server-event refused: {serverEvent.GetType().Name} is not declared]"
                    );
                }
                return;
        }

        if (input) {
            Host.ServerEventTap?.Invoke(obj: serverEvent);
        }
    }
    // A live admission narrowed to the occupants that still stand, with only their minted rows; null when none does.
    private WorldServerEvent.PeerAdmitted? Standing(WorldServerEvent.PeerAdmitted admitted) {
        var population = Host.Population;
        var standing = 0;

        foreach (var peer in admitted.Entries) {
            if (population.Stands(peer: in peer)) { standing++; }
        }
        if (standing == admitted.Entries.Count) { return admitted; }
        if (standing == 0) { return null; }

        var entries = admitted.Entries.Where(predicate: peer => population.Stands(peer: in peer)).ToArray();
        var grantees = entries.Select(selector: static peer => peer.Identity).ToHashSet();

        return new WorldServerEvent.PeerAdmitted(
            Entries: entries,
            MintedGrants: [.. admitted.MintedGrants.Where(predicate: grant => ((grant.Grantee.Kind != GranteeKind.Principal) || grantees.Contains(item: grant.Grantee.Principal)))]
        );
    }
    /// <summary>The administrative drain — applies every buffered document-level operation (mutations, rebuilds,
    /// undo, addon lifecycle changes) without advancing simulation time: no addon tick, no intent drain, no body
    /// integration, no rules, no event collection, and no snapshot delivery. <see cref="DrainPendingOps"/> is
    /// normally reached only from inside <see cref="Step"/>, so an instance that never steps (an authored
    /// <c>simulation.rateHz</c> of 0, or a live <c>world.rate pause</c>) could otherwise never apply the very
    /// mutation that would change that — a permanent self-lock. Called on the host's own master timeline in place
    /// of <see cref="Step"/> for a tick a stopped/paused instance does not take (see <c>Puck.World.WorldInstanceHost</c>'s
    /// per-instance scheduling remarks for the host-side half of this contract — that type lives a layer above this
    /// assembly, hence prose rather than a cref here).</summary>
    /// <remarks>Opens a fresh per-tick mutation-dispatch allowance exactly as <see cref="Step"/>'s own top does
    /// (<see cref="WorldMutationBudgetMeter.BeginTick"/> is a plain clear — safe to call once per administrative
    /// drain, same as once per real tick), so an untrusted principal keeps a steady dispatch rate while stopped
    /// rather than being starved by a budget that never resets. Every applied entry journals against
    /// <see cref="m_lastCompletedTick"/> — the tick that does not move while stopped — so <c>world.undo</c> stays
    /// coherent: an administrative entry undoes exactly like an ordinary one, it is simply attributed to a tick
    /// number that repeats until the instance actually steps again. Document mutations are outside the replay
    /// tape's own recorded scope already (<see cref="Puck.World.WorldReplayTape"/>'s honest-scope remarks — the
    /// tape records the human/authority command stream, never a raw <see cref="Protocol.WorldMutation"/>), so this
    /// method introduces no new tape interaction.</remarks>
    /// <returns><see langword="true"/> when anything applied. The paused tick's snapshot then delivers arena cells
    /// immediately, before a future simulation tick can clear their publication flags.</returns>
    internal bool DrainAdministrative() {
        lock (Host.AuthorityGate) {
            if (Host.AuthorityRetiring || (BlockedReason is not null)) { return false; }
            Host.MutationBudget.BeginTick();
            SettleUnstepped();
            bool applied;

            // No tick of play runs here, so what the edits grow is the host's (StateArena.Administer): play's next tick
            // keeps its whole allowance, as it does on an arena restored from a checkpoint taken after this drain.
            using (Host.Arena.Administer()) { applied = DrainPendingOps(tick: m_lastCompletedTick); }
            Host.FlushMutationJournal?.Invoke();

            if (applied) { EmitSnapshot(stepTicks: m_lastStepTicks, tick: m_lastCompletedTick); }
            return applied;
        }
    }
    /// <summary>THE LAPSE DOOR. Moves the authority's clocks over <paramref name="ticks"/> ticks nothing stepped: the
    /// tick ordinal by that count and the engine tick by the same count of the world's step width, with the music clock
    /// beside them. Nothing else runs: no rule, body, machine, field, deadline sweep or delivery. This is the one
    /// place an authority's time moves without a step, and it moves both clocks in the ratio a step does, so every
    /// value that is a law of time (a <see cref="Puck.State.StateAdvance"/> over engine ticks or nested on other clocks,
    /// read in closed form however long the lapse, a cycle or an eased
    /// follower over ticks, the music clock, a tick-stamped deadline's comparison) reads after a lapse exactly what it
    /// would have read had the world stepped that long. Everything else stands where the last step left it, which is
    /// what a world's document accepts when it authors <see cref="WorldSimulationDefaults.StepsAt"/>.</summary>
    /// <remarks>A lapse is authority input: the host that reads the world's attention decides it, from authority facts
    /// alone, and the same facts lapse the same ticks on every run.</remarks>
    /// <param name="ticks">The ticks to pass over; zero moves nothing.</param>
    /// <returns>The engine ticks the clocks moved by.</returns>
    /// <exception cref="InvalidOperationException">A tick is prepared, executing or held, or the world's authored rate
    /// is zero: a world that never steps has no step width to lapse by.</exception>
    internal ulong Lapse(ulong ticks) {
        using (Host.EnterAtTickBoundary()) {
            Host.ThrowIfTickPending();
            if ((ticks == 0UL) || Host.AuthorityRetiring) {
                return 0UL;
            }

            var rate = Host.Definition.SimulationRateHz;

            if (rate <= 0) {
                throw new InvalidOperationException(message: "A world that never steps has no step width to lapse by.");
            }

            var engineTicks = checked(ticks * FixedTickConversion.PerRate(ratePerSecond: ((uint)rate)));

            m_lastCompletedTick = checked(m_lastCompletedTick + ticks);
            m_lastCompletedEngineTicks = checked(m_lastCompletedEngineTicks + engineTicks);
            m_deliveryTick = m_lastCompletedTick;
            // The boundary a lapse crosses reaches no listener: nobody attends the world it lapses.
            _ = m_musicClock?.Advance(stepTicks: engineTicks);
            WorldTickWork.Process.Add(kind: WorldTickWork.Lapses, amount: 1L);
            WorldTickWork.Process.Add(kind: WorldTickWork.LapsedTicks, amount: checked((long)ticks));

            return engineTicks;
        }
    }
    /// <summary>Settles the authority on a host step it lapses: ends the sessions whose observers ended, applies the
    /// ordered entries that apply at once, and drains the extensions, as a step's opening does. It applies no buffered
    /// document operation: a mutation, a rebuild or an undo applies only inside a step, where a re-drive of the tape
    /// applies it too, so a lapsing authority and its recording never part on when one landed.</summary>
    /// <returns><see langword="true"/> when a buffered document operation or a queued intent waits for a step, which
    /// the host then owes the authority whatever its attention.</returns>
    internal bool SettleLapsed() {
        lock (Host.AuthorityGate) {
            if (Host.AuthorityRetiring || (BlockedReason is not null)) { return false; }
            SettleUnstepped();
            Host.Document.TakePreparedRebuilds();

            return ((Host.Document.Pending.Count != 0) || (m_intents.Count != 0));
        }
    }
    // What a world that takes no step this host step still settles, paused, stopped or lapsing alike: a session whose
    // observer faulted or detached itself ends, the ordered entries that apply at once apply, and the extensions drain.
    // The caller holds the authority gate.
    private void SettleUnstepped() {
        Host.EndObserverEndedSessions();
        DrainOrdered();
        Host.Extensions.Drain();
    }
    /// <summary>Buffers one entity's submitted intent for the next <see cref="Step"/>.</summary>
    /// <param name="submission">The tick, entity index, and merged intent.</param>
    internal void EnqueueIntent(in IntentSubmission submission) {
        lock (Host.AuthorityGate) {
            if (!Host.AuthorityRetiring) { m_intents.Enqueue(item: submission); }
        }
    }
    private PendingTick m_pendingTick;
    private bool m_resumingTick;
    private volatile TickBlock? m_tickBlock;
    // Owner is the thread that handed over the slice the tick went pending on (SliceOwner): the one thread that brings
    // the tick's boundary by handing over its next slice, and so the one thread that must never wait for it. Prepared
    // marks a tick whose input is closed and whose execution has not begun (HoldPrepared): it is held the same way, but
    // it is not a tick pending mid-step.
    private sealed record TickBlock(WaitReason Reason, ulong PreviousEngineTicks, string Detail, int Owner, bool Prepared = false);
    private static readonly WaitReason PreparedWait = new(Subsystem: "authority", WaitsFor: "the prepared tick's execution");
    // The prepared hold last minted, reused while the same thread prepares: a tick allocates none.
    private TickBlock? m_preparedHold;

    /// <summary>Holds the tick whose input <see cref="PrepareAdvance(ulong)"/> just closed until <see cref="TryAdvance"/>
    /// takes it, for the calling thread, which holds the authority gate. Between the two the gate is free when another
    /// thread executes the tick, and nothing may reach the authority there: its ordered submissions are applied and its
    /// neighbour projections sampled, so an entry applied in between would land where no replay can put it. The hold
    /// makes that span a held tick: another thread entering the gate waits for the boundary
    /// (<see cref="AwaitsBoundary"/>), and a submission from a thread that cannot wait queues for it
    /// (<see cref="BlockedReason"/>).</summary>
    internal void HoldPrepared() {
        if ((m_tickBlock is not null) || ExecutionInterrupted) {
            return;
        }

        var owner = SliceOwner;

        if (m_preparedHold?.Owner != owner) {
            m_preparedHold = new TickBlock(Detail: PreparedWait.ToString(), Owner: owner, Prepared: true, PreviousEngineTicks: 0UL, Reason: PreparedWait);
        }
        m_tickBlock = m_preparedHold;
    }
    /// <summary>Releases a prepared hold whose tick will not execute, because its hand-off failed.</summary>
    internal void AbandonPrepared() {
        lock (Host.AuthorityGate) { ReleasePrepared(); }
    }
    // The caller holds the authority gate, which from here on is what keeps other threads out.
    private void ReleasePrepared() {
        if (m_tickBlock is { Prepared: true }) {
            m_tickBlock = null;
            SignalBoundary();
        }
    }

    // The thread the calling thread runs a tick slice for when that is not itself; zero otherwise. Only ExecuteFor
    // writes it, for the duration of one slice.
    [ThreadStatic] private static int ExecutesFor;

    /// <summary>Gets the thread a tick slice run now belongs to: the thread that handed the slice over
    /// (<see cref="ExecuteFor"/>), or the calling thread when it runs its own. A held tick names this thread as its
    /// owner, and a thread entering the authority gate is compared with the owner under the same reading, so a step
    /// thread that runs a slice neither becomes the tick's owner nor waits for a boundary its own owner must
    /// bring.</summary>
    internal static int SliceOwner => ((ExecutesFor != 0) ? ExecutesFor : Environment.CurrentManagedThreadId);

    /// <summary>Marks the calling thread as running a tick slice for <paramref name="owner"/> until the scope is
    /// disposed. <see cref="WorldServerStepShell.Execute"/> is its one caller.</summary>
    /// <param name="owner">The managed id of the thread that handed the slice over.</param>
    /// <returns>The scope that restores the calling thread's previous reading.</returns>
    internal static SliceOwnerScope ExecuteFor(int owner) {
        var previous = ExecutesFor;

        ExecutesFor = ((owner == Environment.CurrentManagedThreadId) ? 0 : owner);

        return new SliceOwnerScope(previous: previous);
    }

    /// <summary>The span in which the calling thread runs a tick slice for another thread.</summary>
    internal readonly ref struct SliceOwnerScope(int previous) {
        /// <summary>Restores the calling thread's previous reading.</summary>
        public void Dispose() => ExecutesFor = previous;
    }
    private static readonly WaitReason BoundaryWait = new(Subsystem: "authority", WaitsFor: "the pending tick's boundary");
    // Pulsed whenever a held tick settles or freezes; waited on by AwaitBoundary without the authority gate.
    private readonly object m_boundary = new();

    private struct PendingTick {
        public FixedStepContext Context;
        public WaitDeadline Stall;
        public ulong PreviousEngineTicks;
        public ReadOnlyMemory<ScreenPadSnapshot> Pads;
        public bool RoutedMachines;
        // Whether the tick's machine step is on the machine tape: it is recorded once, however many slices it resumes in.
        public bool RecordedMachines;
        public bool Delivered;
        public WorldDocument.SnapshotOperation Snapshot;
    }

    /// <summary>Gets whether a delivery made now is followed by this tick's snapshot, fanned out to every typed sink
    /// before the tick ends and before any delivery the tick boundary admits: the tick is running and has not yet
    /// delivered its snapshot. A held tick resumes on its owner's thread with no delivery in between, and a stalled one
    /// freezes the authority, whose recovery delivers a whole document and primer.</summary>
    internal bool SnapshotFollows => (m_resumingTick && !m_pendingTick.Delivered && Host.Output.HasTypedSubscribers && !Host.Output.WithholdsTimeline);

    /// <summary>Gets what a tick held mid-step waits for across wait slices, or <see langword="null"/> when none is: a
    /// tick that is only prepared has not begun and is not pending.</summary>
    internal WaitReason? PendingReason => m_tickBlock is { Prepared: false } block ? block.Reason : null;
    private bool ResumingOnOwner => Host.AuthorityGate.IsHeldByCurrentThread && m_resumingTick;
    internal WaitReason? BlockedReason => m_tickBlock is { } block && !ResumingOnOwner ? block.Reason : null;
    internal string? BlockedDetail => m_tickBlock is { } block && !ResumingOnOwner ? block.Detail : null;
    /// <summary>Gets whether the calling thread, entering the authority gate, waits for the held tick's boundary: a tick
    /// is held across wait slices, it can still settle, and the calling thread is neither the one that hands over its
    /// next slice nor a thread running a slice for that one (<see cref="SliceOwner"/>).</summary>
    public bool AwaitsBoundary => m_tickBlock is { } block && !ExecutionInterrupted && (block.Owner != SliceOwner);

    /// <summary>Blocks the calling thread, which must not hold the authority gate, until the held tick settles or
    /// freezes, for at most <see cref="WaitDeadline.SynchronousBudget"/>.</summary>
    /// <returns><see langword="false"/> when the stall passed with the tick still held.</returns>
    internal bool AwaitBoundary() {
        var deadline = WaitDeadline.Synchronous();
        lock (m_boundary) {
            while ((m_tickBlock is not null) && !ExecutionInterrupted) {
                if (HostWaits.OnCondition(deadline: deadline, monitor: m_boundary, reason: in BoundaryWait) != WaitOutcome.Completed) { return false; }
            }
        }
        return true;
    }

    private void SignalBoundary() {
        lock (m_boundary) { Monitor.PulseAll(obj: m_boundary); }
    }

    /// <summary>Advances the authoritative world by one exact host tick: run every mounted addon's guest code first (see
    /// <see cref="IWorldAddonHost.TickAddons"/>, which applies nothing) → drain the buffered live edits (mutations,
    /// swaps, undo), applying each at the tick boundary and delivering the new definition once if any applied → drain
    /// the tick's submitted intents → apply the addons' staged contributions
    /// (<see cref="IWorldAddonHost.ApplyContributions"/>) → fold every human-occupied body's tick (see
    /// <see cref="FoldChannelContributions"/>) → settle per-body contention over the tick as a whole → advance every
    /// body (peers, then seats) → resolve the addons' reads against the stepped state
    /// (<see cref="IWorldAddonHost.ResolveReads"/>) → deliver the tick's <see cref="WorldSnapshot"/>.</summary>
    /// <remarks>The three addon points are pinned, and each is pinned for a reason: guests run before anything is
    /// applied so a guest's own effect never depends on where in the tick it happened to be pumped; reads resolve
    /// after the step of the tick they were written in, so a verdict, a minted handle, and a pose all describe the
    /// same settled instant. <b>An addon's contribution to a human-occupied body is never a plain overwrite of the
    /// seat's own submission (<see cref="FixedContributionFold"/>).</b> <see cref="ApplyIntentSubmission"/> routes a
    /// non-owning contributor into a per-tick contribution set instead of calling <see cref="WorldBody.SubmitIntent"/>
    /// directly, and <see cref="FoldChannelContributions"/> — the fourth point, run once contributions have finished
    /// landing and before the population advances — folds each occupied body's owning-seat base with its tick's
    /// pooled/unpooled contributions into the single value <see cref="WorldBody.SubmitIntent"/> receives. An
    /// unoccupied body (no seat, or an inactive one) is untouched by any of this and keeps plain overwrite
    /// semantics, because occupancy is what makes a pool exist at all (a bot at full authority is not an oversight
    /// there). <see cref="WorldBody.NextIntent"/>'s tape-outranks-submitted ladder is itself untouched; only how the
    /// submitted tier is produced differs by occupancy.</remarks>
    /// <param name="context">Explicit simulation coordinates for this tick. Hosts and ordinary replay drivers
    /// use <see cref="Advance"/> to derive these from the authority's own checkpointed clock.</param>
    internal void Step(in FixedStepContext context) => Advance(context.StepTicks, context);

    private WaitReason? RunTick(in FixedStepContext context, ImmutableArray<WorldAdjacencyProjection> adjacency, WaitDeadline slice) {
        Host.Persistence.RequireAddonsRestored();
        if (ExecutionInterrupted) { return PendingReason; }
        if (PendingReason is { } waiting && m_pendingTick.Stall.HasPassed) {
            FreezeStalledTick(waiting);
            return waiting;
        }
        if (Host.AuthorityRetiring) { return null; }
        if (PendingReason is null) {
            m_pendingTick.Context = context;
            m_pendingTick.PreviousEngineTicks = m_lastCompletedEngineTicks;
        } else if (context != m_pendingTick.Context) {
            throw new InvalidOperationException("A pending tick must resume with its original coordinates.");
        }

        m_resumingTick = true;
        var held = false;
        var scopes = Host.ScopedReplaySpan;
        Host.Output.BeginExecute();
        try {
            if (PendingReason is null) {
                StepCore(in context, adjacency);
                m_pendingTick.Pads = Host.Engagement.BuildPadSnapshot();
                m_pendingTick.Stall = WaitDeadline.Synchronous();
            }
            var deadline = slice.Earliest(m_pendingTick.Stall);
            var pending = ResumeTick(deadline);
            if (pending is { } reason) {
                held = true;
                if (PendingReason != reason) {
                    var partitions = (reason == Puck.Hosting.Jobs.JobPool.JoinWait) ? Host.Jobs?.DescribeHeldPartitions(Puck.Abstractions.Jobs.JobClass.Tick) : null;
                    var detail = string.IsNullOrEmpty(partitions) ? reason.ToString() : $"{reason} (held partitions {partitions})";
                    m_tickBlock = new TickBlock(reason, m_pendingTick.PreviousEngineTicks, detail, SliceOwner);
                }
                // A tick held past its stall freezes the authority, and so does one a synchronous door held: its caller
                // cannot resume it (WaitDeadline.IsSynchronous), so no later slice would ever settle it, and a tick left
                // pending with no one to resume it would hold every other caller of the authority at its boundary. Wall
                // time is a host failure, never a simulation result: the half-stepped tick is neither finished nor
                // rolled back, and the authority recovers only from its last durable checkpoint, which keeps the last
                // boundary it reached intact (a checkpoint of a frozen authority is refused).
                if (m_pendingTick.Stall.HasPassed || slice.IsSynchronous) { FreezeStalledTick(reason, door: slice.IsSynchronous); }
                return pending;
            }
            using (HostFrameWork.Measure(HostFrameWorkPart.TickReplay)) {
                foreach (var scope in Host.ScopedReplaySpan) { scope.AfterTick(); }
            }
            return null;
        } finally {
            Host.Output.EndExecute();
            m_resumingTick = false;
            if (!held) {
                var settled = m_tickBlock is not null;
                m_pendingTick = default;
                m_tickBlock = null;
                foreach (var scope in scopes) { scope.CloseDrawInput(); }
                Host.LeaveArenaTick();
                if (settled) { SignalBoundary(); }
            }
        }
    }

    // Freezes the authority at a held tick no slice will settle: one past its stall, or one a synchronous door held.
    private void FreezeStalledTick(WaitReason reason, bool door = false) {
        ExecutionInterrupted = true;
        Host.Output.Narrate("world.tick", $"[world.tick {m_pendingTick.Context.Tick + 1}: authority stalled waiting for {m_tickBlock?.Detail ?? reason.ToString()}{(door ? " past a synchronous step's deadline" : string.Empty)}]");
        SignalBoundary();
    }

    private WaitReason? ResumeTick(WaitDeadline deadline) {
        if (!m_pendingTick.RoutedMachines) {
            using var work = HostFrameWork.Measure(HostFrameWorkPart.TickMachines);
            if (!m_pendingTick.RecordedMachines) {
                Host.MachineTape.Advance(pads: m_pendingTick.Pads.Span, stepTicks: m_pendingTick.Context.StepTicks);
                m_pendingTick.RecordedMachines = true;
            }
            if (Host.Machines.TryAdvance(m_pendingTick.Context.StepTicks, m_pendingTick.Pads, deadline) is { } pending) { return pending; }
            FinishMachineRouting();
            m_pendingTick.RoutedMachines = true;
        }
        return FinishTick(in m_pendingTick.Context, ref m_pendingTick.Snapshot, deadline);
    }

    internal readonly record struct PreparedAdvance(FixedStepContext Context, ImmutableArray<WorldAdjacencyProjection> Adjacency);

    // The caller holds the authority gate. Preserve ordered deliveries before sampling the neighbour image.
    internal PreparedAdvance PrepareAdvance(ulong stepTicks) {
        var context = (PendingReason is not null) ? m_pendingTick.Context : new FixedStepContext(
            ElapsedTicks: checked(m_lastCompletedEngineTicks + stepTicks),
            StepTicks: stepTicks,
            Tick: m_lastCompletedTick
        );
        return PrepareAdvance(in context);
    }

    private PreparedAdvance PrepareAdvance(in FixedStepContext context) {
        var tick = checked(context.Tick + 1UL);
        if (PendingReason is not null) { return new(context, []); }
        Host.Persistence.RequireAddonsRestored();
        if (Host.AuthorityRetiring) { return new(context, []); }

        Host.EnterArenaTick();
        m_resumingTick = true;
        try {
            DrainOrdered();
            return new(context, Host.PrepareAdjacency(tick));
        } catch {
            Host.LeaveArenaTick();
            throw;
        } finally {
            m_resumingTick = false;
        }
    }

    // The caller holds the authority gate.
    internal WaitReason? TryAdvance(in PreparedAdvance prepared, WaitDeadline deadline) {
        var context = prepared.Context;

        ReleasePrepared();
        return RunTick(in context, prepared.Adjacency, deadline);
    }

    internal void Advance(ulong stepTicks, FixedStepContext? explicitContext = null) {
        Host.Output.Collect();
        lock (Host.AuthorityGate) {
            var prepared = explicitContext is { } context ? PrepareAdvance(in context) : PrepareAdvance(stepTicks);
            HostWaits.ThrowIfPending(TryAdvance(in prepared, WaitDeadline.Synchronous()));
        }
        Host.Output.Collect();
    }
    /// <summary>Submits one envelope into the ordered domain — the single front door every non-intent submission kind
    /// drains through (see <see cref="IWorldServerHost.Submit"/>'s own remarks). Enqueues, then immediately drains
    /// the whole queue inline, so a submission applies synchronously before this call returns — exactly matching the
    /// per-kind synchronous methods it replaces. The in-process <c>LoopbackTransport</c> submits on connection 0;
    /// <c>WorldPeerHost</c> submits each admitted socket peer under its own per-connection id.</summary>
    /// <param name="envelope">The envelope to submit.</param>
    /// <param name="completion">Invoked once with the envelope's typed result, or <see langword="null"/>.</param>
    internal void Submit(SubmissionEnvelope envelope, Action<WorldSubmissionResult>? completion = null) =>
        EnqueueOrdered(entry: new WorldOrderedEntry.Submission(
            Completion: completion,
            Envelope: envelope
        ));

    /// <summary>Runs every tick-driven deadline recovery through its own sorted <see cref="WorldDeadlineTable{T}"/>:
    /// ownership escrow reclaim, transfer-lease expiry, contribution-tenure retraction and reconnect-park
    /// teardown.</summary>
    /// <param name="tick">The simulation tick being swept.</param>
    /// <remarks>All four evaluate on the same replay-deterministic terms, so one call keeps that shared shape visible
    /// at the call site rather than four lines that could drift apart. A tick with nothing due pays four front
    /// comparisons and reads nothing else.</remarks>
    private void SweepDeadlines(ulong tick) {
        Host.GrantTable.ReclaimExpiredEscrows(tick: tick);
        Host.TransferEscrow.ReclaimExpired(tick: tick);
        SweepContributionTenure(tick: tick);
        // The body half of a park only: a peer generation's grant rows go at its PeerDisconnected event, and a
        // restored parked generation's go at RestoreCheckpoint, so an expiring park holds nothing to release here.
        Host.Population.ReclaimExpiredParks(tick: tick, onPeerRetired: Host.TransferEscrow.PeerRetired);
    }
}
