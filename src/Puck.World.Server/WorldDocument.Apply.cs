using Puck.Abstractions.Memory;
using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldDocument {
    // Set only while the single-threaded mutation apply call is running. It lets the deferred typed completion carry
    // the exact refusal detail already emitted by the legacy echo path without changing the composition/staging code.
    private string? m_lastMutationFailureDetail;

    private string m_lastMutationFailureCode = "world.mutation.refused";

    internal string LastMutationFailureCode => m_lastMutationFailureCode;

    internal bool ApplyDesignationCore(WorldDesignation designation, Principal principal, bool knownSubject, int connectionId, long correlationId) =>
        (ApplyDesignationResult(
            connectionId: connectionId,
            correlationId: correlationId,
            designation: designation,
            knownSubject: knownSubject,
            principal: principal
        ) is WorldSubmissionResult.Ack);

    private WorldSubmissionResult ApplyDesignationResult(WorldDesignation designation, Principal principal, bool knownSubject, int connectionId, long correlationId) {
        var sourceIndex = designation.EntityIndex;

        if (
            (((uint)sourceIndex) >= ((uint)Host.Population.Capacity)) ||
            (Host.Body(index: sourceIndex) is not { } source)
        ) {
            return Refuse($"body:{sourceIndex} is not active");
        }
        if (!Host.Population.TryResolveTargetRegister(
            name: designation.Register,
            index: out var registerIndex
        )) {
            return Refuse($"register '{designation.Register}' is not declared");
        }

        var sourceSubject = GrantSubject.Body(index: sourceIndex);

        if (!knownSubject) {
            var drive = Host.GrantTable.Allows(
                capability: WorldCapability.Drive,
                principal: principal,
                subject: sourceSubject
            );

            if (!drive.IsAllowed) {
                return Refuse(
                    drive.DescribeRefusal(
                        actor: principal,
                        subject: sourceSubject.Describe(),
                        verb: "drive"
                    ),
                    denied: true
                );
            }

            var ownsBody = ((principal.Kind is PrincipalKind.Seat or PrincipalKind.Peer) && (principal.Index == sourceIndex));

            if (
                !ownsBody &&
                !Host.Grants.IsOperator(principal: principal) &&
                (!Host.GrantTable.TryGetChannelReach(
                channels: source.Channels,
                mask: out var reach,
                principal: principal,
                subject: sourceSubject
            )
                    || !reach.ContainsRegister(index: registerIndex))
            ) {
                return Refuse(
                    $"{principal.Describe()} Drive reach does not include target register '{designation.Register}'",
                    denied: true
                );
            }
        }
        if (designation.Point is { } point) {
            if (!knownSubject) {
                var pointRegister = m_definition.TargetRegisters[registerIndex];
                var pointRange = WorldPopulation.EffectiveTargetValue(
                    body: source,
                    stateName: pointRegister.RangeState,
                    authoredMaximum: pointRegister.MaximumRange
                );
                var pointHalfAngle = WorldPopulation.EffectiveTargetValue(
                    body: source,
                    stateName: pointRegister.HalfAngleState,
                    authoredMaximum: pointRegister.MaximumHalfAngleDegrees
                );

                if (!Host.Population.DesignationWithinEnvelope(
                    halfAngleDegrees: pointHalfAngle,
                    point: in point,
                    rangeValue: pointRange,
                    reason: out var pointReason,
                    register: pointRegister,
                    sourceIndex: sourceIndex
                )) {
                    return Refuse(pointReason);
                }
            }

            Host.Population.SetDesignation(
                bodyIndex: sourceIndex,
                registerIndex: registerIndex,
                target: WorldTargetDesignation.AtPoint(point: point)
            );
            var pointMessage = string.Create(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"body:{sourceIndex} {designation.Register}=at:{VectorText.Compact(decimals: 3, value: point)}"
            );

            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.designation", text: $"[world.designation: {pointMessage}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: pointMessage,
                Rejected: false,
                Kind: WorldEditEchoKind.Designation,
                Actor: principal,
                ConnectionId: connectionId,
                CorrelationId: correlationId
            ));
            return WorldSubmissionResult.Ack.Instance;
        }
        if (designation.Subject.Kind != GrantSubjectKind.Body) {
            return Refuse($"subject '{designation.Subject.Describe()}' is not a body");
        }

        var targetIndex = designation.Subject.Value;

        if (
            (targetIndex == sourceIndex) ||
            (((uint)targetIndex) >= ((uint)Host.Population.Capacity)) ||
            (Host.Body(index: targetIndex) is null)
        ) {
            return Refuse(((targetIndex == sourceIndex)
                ? "a body cannot designate itself"
                : $"body:{targetIndex} is not active"));
        }

        var targetSubject = GrantSubject.Body(index: targetIndex);

        if (!knownSubject) {
            var observe = Host.GrantTable.Allows(
                capability: WorldCapability.Observe,
                principal: principal,
                subject: targetSubject
            );

            if (!observe.IsAllowed) {
                return Refuse(
                    observe.DescribeRefusal(
                        actor: principal,
                        subject: targetSubject.Describe(),
                        verb: "observe"
                    ),
                    denied: true
                );
            }
        }

        if (!knownSubject) {
            var register = m_definition.TargetRegisters[registerIndex];
            var range = WorldPopulation.EffectiveTargetValue(
                body: source,
                stateName: register.RangeState,
                authoredMaximum: register.MaximumRange
            );
            var halfAngle = WorldPopulation.EffectiveTargetValue(
                body: source,
                stateName: register.HalfAngleState,
                authoredMaximum: register.MaximumHalfAngleDegrees
            );

            if (!Host.Population.DesignationWithinEnvelope(
                halfAngleDegrees: halfAngle,
                rangeValue: range,
                reason: out var reason,
                register: register,
                sourceIndex: sourceIndex,
                targetIndex: targetIndex
            )) {
                return Refuse(reason);
            }
        }

        Host.Population.SetDesignation(
            bodyIndex: sourceIndex,
            registerIndex: registerIndex,
            target: WorldTargetDesignation.Body(index: targetIndex)
        );
        var message = $"body:{sourceIndex} {designation.Register}={targetSubject.Describe()}";

        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: "world.designation", text: $"[world.designation: {message}]");
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: message,
            Rejected: false,
            Kind: WorldEditEchoKind.Designation,
            Actor: principal,
            ConnectionId: connectionId,
            CorrelationId: correlationId
        ));
        return WorldSubmissionResult.Ack.Instance;

        WorldSubmissionResult Refuse(string reason, bool denied = false) {
            Host.Population.NoteDesignationRefusal(
                bodyIndex: sourceIndex,
                reason: reason
            );
            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.designation refused", text: $"[world.designation refused: {reason}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: reason,
                Rejected: true,
                Kind: WorldEditEchoKind.Designation,
                Denied: denied,
                Actor: principal,
                ConnectionId: connectionId,
                CorrelationId: correlationId
            ));
            return new WorldSubmissionResult.Refusal(
                Code: (denied ? "world.grant.denied" : "world.designation.refused"),
                Detail: reason
            );
        }
    }
    // Dispatches one envelope to the apply method its payload kind names, stamping the envelope's connection/
    // correlation identity onto the WorldEditEcho those methods emit. Grant/Revoke's actor and Session/Mutation/
    // Definition/Undo/Composition/Lever's acting principal are ALWAYS the envelope's own Principal — the one field
    // every submission kind funnels its acting identity through now, never a second copy.
    internal WorldSubmissionResult? ApplyEnvelope(SubmissionEnvelope envelope, Action<WorldSubmissionResult>? completion = null) {
        if (TryRefuseStaleSession(envelope: in envelope, refusal: out var stale)) {
            return stale;
        }

        Host.SubmissionTap?.Invoke(arg1: envelope.Payload, arg2: envelope.Principal);
        switch (envelope.Payload) {
            case WorldSubmissionPayload.Command command:
                ApplyCommand(
                    command: command.Value,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );

                return WorldSubmissionResult.Ack.Instance;
            case WorldSubmissionPayload.Grant grant:
                return Host.GrantTable.ApplyGrant(
                    grant: grant.Value,
                    actor: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );
            case WorldSubmissionPayload.Revoke revoke:
                return Host.GrantTable.ApplyRevoke(
                    grant: revoke.Value,
                    actor: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );
            case WorldSubmissionPayload.Session session:
                return new WorldSubmissionResult.Session(Reply: Host.ApplySession(request: session.Value));
            case WorldSubmissionPayload.Rebuild rebuild:
                SubmitRebuild(
                    request: rebuild.Value,
                    principal: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );

                return WorldSubmissionResult.Ack.Instance;
            case WorldSubmissionPayload.Mutation mutation:
                if (!WorldMutationBindingFactory.TryCreate(binding: out var binding, detail: out var bindingDetail, envelope: in envelope)) {
                    return new WorldSubmissionResult.Refusal(
                        Code: "world.mutation.ingress-refused",
                        Detail: bindingDetail
                    );
                }
                if (RefuseActivationMismatch(binding: binding, envelope: in envelope, expected: mutation.ExpectedActivation) is { } mismatch) {
                    return mismatch;
                }
                EnqueueTapedMutation(
                    mutation: mutation.Value,
                    actor: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId,
                    binding: binding,
                    completion: completion
                );

                // The typed mutation result is delivered from DrainPendingOps after actual apply. Returning null
                // transfers the ordered entry's completion ownership to that pending operation.
                return null;
            case WorldSubmissionPayload.Undo undo:
                Host.EnqueueUndo(
                    count: undo.Count,
                    principal: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId,
                    redo: undo.Redo
                );

                return WorldSubmissionResult.Ack.Instance;
            case WorldSubmissionPayload.Composition composition:
                return ApplyComposition(
                    composition: composition.Value,
                    principal: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );
            case WorldSubmissionPayload.Lever lever:
                return Host.GrantTable.ApplySessionLever(
                    lever: lever.Value,
                    principal: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );
            case WorldSubmissionPayload.Query query:
                return new WorldSubmissionResult.Query(Answer: Host.RuleHost.AnswerSubmittedQuery(
                    query: query.Value,
                    principal: envelope.Principal
                ));
            case WorldSubmissionPayload.ScreenOp screenOp:
                // Synchronous, like Command/Grant/Revoke — never buffered to the tick boundary — so a following
                // WorldCommand.ComposeControl submitted in the same batch (body.engage's auto-insert precheck) observes
                // this op's effect immediately. See WorldScreenOp's own remarks for why.
                return TryApplyScreenOp(
                    op: screenOp.Value,
                    principal: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                );
            case WorldSubmissionPayload.Designation designation:
                return ApplyDesignationResult(
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId,
                    designation: designation.Value,
                    knownSubject: false,
                    principal: envelope.Principal
                );
            case WorldSubmissionPayload.Operation operation:
                return new WorldSubmissionResult.MachineOperation(Result: Host.ApplyMachineOperation(
                    operation: operation.Value,
                    principal: envelope.Principal,
                    connectionId: envelope.ConnectionId,
                    correlationId: envelope.CorrelationId
                ));
            default:
                // No silent fallback: a new payload kind added without its own arm here would otherwise vanish
                // silently — a build-time authoring gap, surfaced loudly rather than dropped.
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(envelope),
                    actualValue: envelope.Payload,
                    message: $"no ApplyEnvelope arm for submission payload kind '{envelope.Payload.GetType().Name}' — every kind must map to its apply method."
                );
        }
    }
    // The whole-document rebuild-and-swap (SubmitRebuild / world.reset, world.load, world.reload): resolve the
    // candidate (the server's own base for Reset, the console-resolved document for Load, a reload's next source revision
    // merged over the live document — or, on a REPLAY drive, a fresh re-read of the tape's path hint) → compute/check its
    // CAS content hash → validate → capacity-check → install as the change it is → journal RESET → re-mint every
    // admitted peer connection's admission grant when the authority moved (the document swap re-syncs group/ownership
    // grant state but never re-mints the admitted peers' admission grants on its own). A prepared admission replaces the
    // apply-time local validation only for the exact candidate and machine catalog it validated
    // (WorldDefinitionAdmission.AppliesTo); a reload's preparation is taken only while the revision and the live document
    // it was merged against are still the authority's, and is merged again here otherwise.
    internal bool ApplyRebuild(WorldRebuildRequest request, Principal principal, int connectionId, long correlationId, string? expectedContentHash = null, string? preparationFailure = null, WorldDefinitionAdmission? admission = null, WorldReloadPreparation? reload = null,
        double reconstructMilliseconds = 0, double admitMilliseconds = 0, int requestBytes = 0) {
        var reads = Host.DrawKeys.Reads;
        var accepted = false;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        try {
            accepted = ApplyRebuildCore(admission: admission, connectionId: connectionId, correlationId: correlationId, expectedContentHash: expectedContentHash, preparationFailure: preparationFailure, principal: principal, reload: reload, request: request, requestBytes: requestBytes);
            // Where an installed rebuild's time went off the tick (the delta's reconstruction, the candidate's
            // admission) and on it (the install), beside the console's own line for the source's compile.
            if (accepted && Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.rebuild", text: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                    handler: $"[world.rebuild] {RebuildVerb(kind: request.Kind)} reconstruct={reconstructMilliseconds:0} ms admit={admitMilliseconds:0} ms install={System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: started).TotalMilliseconds:0} ms"));
            }
            return accepted;
        } finally {
            if (!accepted && (reads != Host.DrawKeys.Reads)) { Host.DrawKeys.AdvanceGeneration(); }
        }
    }

    private bool ApplyRebuildCore(WorldRebuildRequest request, Principal principal, int connectionId, long correlationId, string? expectedContentHash, string? preparationFailure, WorldDefinitionAdmission? admission, WorldReloadPreparation? reload, int requestBytes) {
        var verb = RebuildVerb(kind: request.Kind);

        if (!Host.Grants.IsOperator(principal: principal)) {
            DenyGrantTable(connectionId: connectionId, correlationId: correlationId,
                denial: $"{verb} requires the operator", echoKind: WorldEditEchoKind.Rebuild);
            return false;
        }
        var priorDefinition = m_definition;

        if ((request.Delta is not null) && (preparationFailure is { } deltaFailure)) {
            RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: deltaFailure, verb: verb);
            return false;
        }

        // THE CAS RESOLUTION, FIRST — before any refusal gate, so a rebuild the door goes on to refuse below is
        // still taped and reproduces as the identical refusal on replay (RebuildTap's own remarks).
        //   Reset: the candidate is THIS DRIVE'S OWN current base (m_base) — live or replay, always freshly read
        //   here, never the request's (Reset carries none). Its hash is the base's canonical bytes AT THIS MOMENT,
        //   which is why it must be computed here rather than at submission (m_base can move between submission and
        //   drain — see EnqueueRebuild's remarks).
        //   Load: request.Definition is non-null on the LIVE path (the console already read + validated the file and
        //   computed request.ContentHash from those exact bytes) and null on a REPLAY drive (the tape never embeds the
        //   document — WorldReplaySnapshot.Drive passes only Kind/Origin/Force/ContentHash, so a re-drive proves the file
        //   on disk still matches what was recorded rather than trusting a stored copy).
        //   Reload: the next source revision, reconstructed from the delta over the revision this authority holds (or the
        //   whole document a holder supplied, or a replay drive's re-read), merged over the live document below.
        WorldDefinition candidate;
        WorldDefinition? next = null;
        string contentHash;
        IReadOnlyList<string> conflicts = [];
        byte[]? journalPatch = null;
        var prepared = (((reload is not null) && ReferenceEquals(objA: reload.Revision, objB: m_revision.Definition) && ReferenceEquals(objA: reload.Live, objB: priorDefinition))
            ? reload
            : null);

        if (request.Kind == WorldRebuildKind.Reset) {
            candidate = m_base;
            contentHash = WorldDefinitionFileSource.ComputeContentHash(content: WorldDefinitionSerialization.Serialize(definition: candidate));
        } else if (prepared is not null) {
            candidate = prepared.Candidate;
            next = prepared.Next;
            conflicts = prepared.Conflicts;
            journalPatch = prepared.JournalPatch;
            contentHash = (request.ContentHash ?? throw new InvalidOperationException(message: $"{verb}: a reload request carrying a delta must also carry its content hash."));
        } else if ((request.Kind == WorldRebuildKind.Reload) && (request.Delta is { } delta)) {
            if (!delta.TryReconstruct(m_revision.Definition, out next, out var reconstructReason)) {
                RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: reconstructReason, verb: verb);
                return false;
            }
            candidate = next;
            contentHash = (request.ContentHash ?? throw new InvalidOperationException(message: $"{verb}: a reload request carrying a delta must also carry its content hash."));
        } else if (request.Definition is { } supplied) {
            candidate = supplied;
            contentHash = (request.ContentHash ?? throw new InvalidOperationException(message: $"{verb}: a Load/Reload request carrying a document must also carry its content hash."));
        } else if (request.Origin is not WorldRebuildOrigin.File { Path: var path }) {
            throw ReplayRefusal.RebuildSourceUnavailable.Raise(message: ((request.Origin is WorldRebuildOrigin.Store store)
                ? $"{verb}: a hosted world's rebuild is replayed from its store ('{store}'), which this drive cannot read."
                : $"{verb}: a Load/Reload request with no embedded document must carry a file origin to re-read for replay."));
        } else {
            candidate = RereadForReplay(
                contentHash: out contentHash,
                edit: (request.Kind == WorldRebuildKind.Reload),
                path: path,
                verb: verb
            );
        }

        if (
            (expectedContentHash is { } expected) &&
            !string.Equals(
            a: contentHash,
            b: expected,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            var pinned = ((request.Kind == WorldRebuildKind.Reset)
                ? "the re-driven run's own base"
                : $"'{request.Origin}'"
            );

            throw ReplayRefusal.RebuildContentMismatch.Raise(message: $"{verb}: content hash mismatch on {pinned} — found {contentHash}, expected {expected} (recorded). The pinned content has changed since this recording was made; re-record it.");
        }

        // A reload installs the change it is: the next source revision's change from the revision this authority holds,
        // merged over the live document, which keeps every edit the session made that the source did not also change
        // and holds the live document's own instance of every member and row the change leaves equal. A merge prepared
        // off the tick is taken while its revision and live document still stand; any other holder of the next revision
        // (a replay drive's re-read, a supplied document, a delta whose preparation an install overtook) merges here by
        // the same computation, so a live run and its replay install the same candidate.
        if ((request.Kind == WorldRebuildKind.Reload) && (prepared is null)) {
            next = candidate;
            try {
                var change = (request.Delta ?? WorldReloadDelta.Between(previous: m_revision.Definition, next: next));

                if (!change.TryMergeOver(m_revision.Definition, next, priorDefinition, out var merged, out conflicts, out journalPatch, out var mergeReason)) {
                    RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: mergeReason, verb: verb);
                    return false;
                }
                candidate = RestorePreferFolderDefaultMachines(candidate: merged, next: next);
            } catch (InvalidDataException exception) {
                RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: exception.Message, verb: verb);
                return false;
            }
        }
        // A loaded document is the source revision it installs from.
        next ??= candidate;

        var keepAuthority = ((request.Kind == WorldRebuildKind.Reload) && priorDefinition.Grants.SequenceEqual(second: candidate.Grants) &&
            WorldJsonContext.Default.SameForm(left: priorDefinition.Admission, right: candidate.Admission));

        Host.RebuildTap?.Invoke(
            arg1: request,
            arg2: principal,
            arg3: contentHash
        );

        // A rebuild can touch any section: the principal must hold Mutate over EVERY section — the same door
        // world.load/world.undo have always used.
        if (!Host.GrantTable.AllowsAllSections(
            capability: WorldCapability.Mutate,
            denial: out var deniedVerdict,
            deniedSection: out var deniedSection,
            principal: principal
        )) {
            DenyGrantTable(
                denial: $"{principal.Describe()} cannot mutate every section (section:{deniedSection.ToString().ToLowerInvariant()} — {deniedVerdict.DescribeDenial()}) — {verb} dropped",
                connectionId: connectionId,
                correlationId: correlationId,
                echoKind: WorldEditEchoKind.Rebuild
            );

            return false;
        }

        // The live-authoring guard: world.load without `force` refuses outright while the journal holds edits a session
        // made and no source holds (WorldJournalEntry.Unsaved), rather than silently discarding them. The World's own
        // entries and source edits are no one's unsaved work. Reset discards that work explicitly, and reload adds to it.
        if (
            (request.Kind == WorldRebuildKind.Load) &&
            !request.Force &&
            (m_journal.Count(predicate: static entry => entry.Unsaved) is var unsaved and > 0)
        ) {
            var denial = $"{unsaved} unsaved mutation(s) would be discarded — world.save first, world.reset to discard them without loading a new document, or world.load {request.Origin} force to discard them and load anyway";

            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.load rejected", text: $"[world.load rejected: {denial}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: $"{verb} rejected: {denial}",
                Rejected: true,
                Kind: WorldEditEchoKind.Rebuild,
                ConnectionId: connectionId,
                CorrelationId: correlationId
            ));

            return false;
        }

        if (preparationFailure is not null) {
            RejectRebuild(
                connectionId: connectionId,
                correlationId: correlationId,
                reason: preparationFailure,
                verb: verb
            );

            return false;
        }

        // A reload that changes nothing the simulation reads, or only state values, installs as the edit it is and keeps
        // every compiled product; anything else takes the full install below.
        var changedMembers = ((request.Kind == WorldRebuildKind.Reload) ? DescribeChanged(changed: WorldDocumentInputs.Changed(after: candidate, before: priorDefinition)) : string.Empty);

        if ((request.Kind == WorldRebuildKind.Reload) && keepAuthority) {
            var kind = ((prepared is not null) ? prepared.Kind : ReloadInstallKindOf(candidate: candidate, live: priorDefinition, rows: out _));

            if (kind != WorldInstallKind.Full) {
                return ApplyReloadEdit(
                    admission: admission,
                    candidate: candidate,
                    changed: changedMembers,
                    conflicts: conflicts,
                    connectionId: connectionId,
                    contentHash: contentHash,
                    correlationId: correlationId,
                    journalPatch: journalPatch,
                    kind: kind,
                    next: next!,
                    prepared: prepared,
                    principal: principal,
                    request: request,
                    requestBytes: requestBytes,
                    verb: verb
                );
            }
        }

        // Cross-document claims were proved before enqueue. Apply-time validation runs from Step, so it repeats only
        // document-local checks and never reaches transport from the tick path, and a prepared admission of this exact
        // candidate already holds them.
        if (candidate.AuthoredState.Any(predicate: r => (r.Draw?.PrivateStream == true)) || (priorDefinition.StateRaw?.DrawInstallCount > 0)) {
            var previous = Host.MaterializeArena();
            var fileLoad = ((request.Origin is WorldRebuildOrigin.File) && ((request.Kind == WorldRebuildKind.Reload) || WorldDefinitionLoader.IsFileAdmission(definition: candidate)));

            if (fileLoad) {
                Host.DrawKeys.AdvanceGeneration();
                previous = null;
            } else if (request.Kind == WorldRebuildKind.Reset) {
                Host.DrawKeys.AdvanceGeneration();
                previous = WorldPrivateDrawKeys.WithLast(definition: new WorldDefinition(), last: (previous.StateRaw?.DrawInstallCount ?? 0));
            }
            if (!WorldDrawBootResolver.TryResolve(candidate, Host.InstanceIdentity, out candidate, out var drawReason, Host.DrawKeys, previous) ||
                !WorldStateDocumentValues.TryResolve(candidate, out candidate, out drawReason)) {
                RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: drawReason, verb: verb);
                return false;
            }
        }
        var admitted = (((admission is not null) && admission.AppliesTo(definition: candidate, machines: Host.Machines.ValidationCatalog))
            ? admission
            : null);
        var compilation = admitted?.Compilation;
        var validationReason = string.Empty;

        // Validated against the machine catalog the machine host prepares against, so the host reads this verdict
        // instead of validating the candidate again (InstallRequest.Validated).
        if ((compilation is null) && !WorldDefinitionValidator.TryValidateLocally(
            compilation: out compilation,
            definition: candidate,
            machines: Host.Machines.ValidationCatalog,
            reason: out validationReason
        )) {
            RejectRebuild(
                connectionId: connectionId,
                correlationId: correlationId,
                reason: validationReason,
                verb: verb
            );

            return false;
        }

        // A loaded document's overrides bind against the CANDIDATE's own directory, not Host.PipelineSources (still
        // the currently installed document's), since the candidate is not installed until this whole gate passes.
        // A reset reinstalls the base already bound to its own directory.
        WorldPipelineSources? rebuildPipelineSources = null;

        if (request.Kind != WorldRebuildKind.Reset) {
            rebuildPipelineSources = new WorldPipelineSources(documentDirectory: candidate.DocumentDirectory);

            if (!TryBindPipelineRows(
                candidate: candidate,
                reason: out var pipelineReason,
                sourcesOverride: rebuildPipelineSources
            )) {
                RejectRebuild(
                    connectionId: connectionId,
                    correlationId: correlationId,
                    reason: pipelineReason,
                    verb: verb
                );

                return false;
            }
        }

        if (candidate.Population.Capacity != Host.Population.Capacity) {
            RejectRebuild(
                verb: verb,
                reason: $"population capacity {candidate.Population.Capacity} differs from the boot-allocated capacity {Host.Population.Capacity}; restart the host to load it",
                connectionId: connectionId,
                correlationId: correlationId
            );

            return false;
        }

        // A reload rebuilds the products whose inputs its candidate changed, by the rule a mutation's install follows;
        // a load or a reset replaces the document whole, which changes every part. A reload also re-prepares any
        // machine with preferFolderDefault so changes to folder settings take effect even when non-machine rows drove
        // the reload.
        var products = PlanProducts(candidate: candidate, previous: priorDefinition, whole: (request.Kind != WorldRebuildKind.Reload));

        if ((request.Kind == WorldRebuildKind.Reload) && products.Machines.IsEmpty && candidate.Machines.Any(predicate: static machine => machine.PreferFolderDefault)) {
            products = products with { Machines = WorldDocumentInputs.Of(WorldDocumentInput.Machines) };
        }
        // A reload re-seeds the state rows its source changed and keeps every other row's live values, as a
        // mutation's install does: the live arena itself when no row changed, otherwise a replacement born with
        // the changed rows that loads the rest. A load or a reset, and a reload that changes the section beside
        // its rows, installs the document's state whole. Nothing crosses from a replaced layout but its key ledger
        // and the boot-sized session lanes.
        var reloadEdit = ((request.Kind == WorldRebuildKind.Reload) ? NameReloadEdit(candidate: candidate) : null);
        var installed = candidate;
        var stateKept = string.Empty;
        string arenaReason;
        StateArena? rebuildArena;

        if (reloadEdit is not { } stateEdit) {
            _ = TryPrepareWholeArena(arena: out rebuildArena, candidate: candidate, reason: out arenaReason, settled: out installed);
        } else if (Host.KeepsArena(candidate: stateEdit.Candidate)) {
            installed = stateEdit.Candidate;
            rebuildArena = Host.Arena;
            arenaReason = string.Empty;
            stateKept = ", state kept";
        } else if (Host.TryPrepareArenaReplacement(definition: stateEdit.Candidate, edit: stateEdit, prepared: out rebuildArena, reason: out arenaReason, settled: out installed)) {
            stateKept = $", state rows re-seeded {stateEdit.Named!.Count} kept {stateEdit.Carried!.Count}";
        } else {
            arenaReason = $"the state section does not load into an arena: {arenaReason}";
        }
        if (arenaReason.Length != 0) {
            RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: arenaReason, verb: verb);
            return false;
        }
        if (!TryStageInstall(
            request: new InstallRequest(Candidate: installed, Current: priorDefinition, Kind: WorldInstallKind.Full, Principal: principal, Products: products) {
                Admission = admitted,
                Arena = rebuildArena,
                Compilation = compilation,
                // Without an admission, TryValidateLocally passed `candidate` above; `installed` differs from it in the
                // state rows its arena settled alone.
                Validated = ((admitted is null) ? candidate : null),
                Continuity = ((reloadEdit is null) ? WorldArenaContinuity.Load : WorldArenaContinuity.Edit),
                Rebuild = request.Kind,
                ResetAuthority = !keepAuthority,
            },
            reason: out var stageReason,
            stage: out var stage
        )) {
            RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: stageReason, verb: verb);
            return false;
        }
        CommitInstall(stage: stage);

        // A new base starts a fresh deal lifecycle, even when its source rows equal the previous session's.
        // Keeping a completed memo would skip materialization after reset or a live replay drive. A reload merges over
        // the live document, whose dealt placements it keeps, so its deals stand.
        if (request.Kind != WorldRebuildKind.Reload) {
            Host.ResetPlacementDeals();
            m_journal = [];
        }

        // Load moves the undo base. Reload moves the independent source revision and appends to the undo history.
        string history;

        if (request.Kind == WorldRebuildKind.Reset) {
            history = $"base is {m_baseOrigin}, journal cleared";
        } else if (request.Kind == WorldRebuildKind.Load) {
            m_base = candidate;
            m_revision = new WorldSourceRevision(ContentHash: contentHash, Definition: next);
            m_baseOrigin = new WorldBaseOrigin(Kind: WorldBaseOriginKind.Load, Source: request.Origin);
            history = $"base is {m_baseOrigin}, journal cleared";
            // Installed as of this point: a later live commit resolves against the candidate's own directory too.
            Host.PipelineSources = rebuildPipelineSources;
        } else {
            history = AcceptReload(request, principal, next, contentHash, journalPatch, WorldPrivateDrawKeys.Positions(definition: m_definition));
            Host.PipelineSources = rebuildPipelineSources;
        }
        // After the candidate's own grants installed and the peers' were re-minted: an addon's capability disclosure
        // reads the live grant table as each line prints, so a rebuild that moves grants reports what the addon holds
        // under the candidate.
        FinishInstall(stage: stage);

        var message = $"{verb} applied — {history}{stateKept}{changedMembers}{DescribeConflicts(conflicts: conflicts)}{DescribeDelta(request: request, requestBytes: requestBytes)}";

        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: "world.definition", text: $"[world.definition: {message}]");
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: message,
            Rejected: false,
            Kind: WorldEditEchoKind.Rebuild,
            ConnectionId: connectionId,
            CorrelationId: correlationId,
            RebuildOrigin: ((request.Kind == WorldRebuildKind.Reset)
            ? null
            : request.Origin)
        ));

        return true;
    }

    // The non-consuming primer for one sink. It PEEKS every body's continuity hint instead of consuming it, so a
    // primer never steals the hint an attached sink is still due in the next EmitSnapshot broadcast (see
    // docs/architecture/worlds.md's "Observation and display" section). It is built into the primer carrier, never the
    // tick's, because a delivery can prime a sink (a session observer whose stream the tick's state delivery cut) after
    // the tick's snapshot is built and before it is fanned out. Without cells it carries the body table alone, for a
    // sink whose observer holds every cell but owes rows the sink adds itself. Stamped with
    // Host.CompletedTick/Host.LastStepTicks, which are 0/0 before the first Step has run.
    internal WorldSnapshot BuildPrimerSnapshot(bool cells = true) {
        using (Host.EnterAtTickBoundary()) {
            Host.ThrowIfTickPending();
            return BuildSnapshotCore(Host.CompletedTick, Host.LastStepTicks, m_primerCarrier, cells);
        }
    }
    // Every live body's authoritative sim pose, color, archetype, and this tick's continuity hint, written into the
    // tick carrier: a typed subscriber must fully consume (or copy) the returned WorldSnapshot before returning from
    // DeliverSnapshot, because the next tick's snapshot overwrites it. Consumes (TakeContinuity) every body's one-shot
    // continuity hint — the ORDINARY per-tick broadcast path (EmitSnapshot). A late AttachSink must NOT call this
    // overload: see BuildPrimerSnapshot.
    internal WorldSnapshot BuildSnapshot(ulong tick, ulong stepTicks) => BuildSnapshotCore(
        carrier: m_tickCarrier,
        stepTicks: stepTicks,
        tick: tick
    );

    private WorldSnapshot BuildSnapshotCore(ulong tick, ulong stepTicks, SnapshotCarrier carrier, bool cells = true) {
        var capacity = Host.Population.Capacity;

        carrier.Reserve(capacity: capacity, stateSlots: Host.Population.ActionStateLane.Definitions.Count);
        return FinishSnapshot(tick, stepTicks, carrier, WriteSnapshotRows(Host.Population, carrier, end: capacity, first: 0, offset: 0), cells);
    }

    internal struct SnapshotOperation {
        internal JobPool.ForkOperation Fork;
        internal int Partitions;
        internal int Count;
    }

    internal WaitOutcome TryBuildTickSnapshot(ulong tick, ulong stepTicks, ref SnapshotOperation operation, WaitDeadline deadline, out WorldSnapshot snapshot) {
        var capacity = Host.Population.Capacity;

        if (operation.Partitions == 0) {
            m_tickCarrier.Reserve(capacity: capacity, stateSlots: Host.Population.ActionStateLane.Definitions.Count);
            var partitions = Puck.Hosting.Jobs.PartitionRuns.Count(count: capacity, run: SnapshotPartitionRows);

            if ((partitions > 1) && (Host.Jobs is { Serial: false }) &&
                ((operation.Count = CountSnapshotPartitions(capacity: capacity, partitions: partitions)) >= SnapshotForkRows)) {
                m_snapshotRows ??= new SnapshotRows(document: this);
                m_snapshotRows.Population = Host.Population;
                operation.Partitions = partitions;
            } else {
                operation.Count = WriteSnapshotRows(Host.Population, m_tickCarrier, end: capacity, first: 0, offset: 0);
            }
        }
        if ((operation.Partitions > 0) &&
            (Host.Jobs!.Fork(body: m_snapshotRows!, deadline: deadline, fork: ref operation.Fork, jobClass: Puck.Abstractions.Jobs.JobClass.Tick, partitions: operation.Partitions) == WaitOutcome.DeadlinePassed)) {
            snapshot = default;
            return WaitOutcome.DeadlinePassed;
        }
        if (operation.Partitions > 0) { m_snapshotRows!.Population = null!; }
        snapshot = FinishSnapshot(tick, stepTicks, m_tickCarrier, operation.Count);
        return WaitOutcome.Completed;
    }

    private WorldSnapshot FinishSnapshot(ulong tick, ulong stepTicks, SnapshotCarrier carrier, int count, bool cells = true) {
        var consumeContinuity = carrier.ConsumesContinuity;
        var fields = (cells ? TakeFieldRuns(buffer: carrier.Fields, consumes: consumeContinuity) : default);
        var wholeCells = (cells && Host.TakeWholeCells(primer: !consumeContinuity));
        var documentCells = carrier.ReserveCells(count: (cells ? Host.PublishedCellCount(full: wholeCells) : 0));

        if (cells) { Host.CopyPublishedCells(documentCells.Span, full: wholeCells); }

        return new WorldSnapshot(
            Tick: tick,
            Revision: Host.Population.Revision,
            StepTicks: stepTicks,
            Entries: carrier.Entries.AsMemory(
                length: count,
                start: 0
            ),
            Authority: Host.AuthorityIdentity,
            Fields: fields,
            DocumentCells: documentCells,
            EngineTick: Host.CompletedEngineTicks,
            Inputs: Host.Input.Publish(),
            InputAnswers: Host.Input.Answers(),
            OwnBodies: Host.Population.CaptureOwnBodies(engineTick: Host.CompletedEngineTicks, tick: tick),
            SolidScales: Host.Population.SolidScales(),
            // The nets' nodes ride with the cells: a snapshot that carries none leaves them owed to the next.
            Nets: (cells ? Host.Population.TakeNetNodes(full: !consumeContinuity) : default)
        );
    }

    // The entity rows one snapshot partition holds. The row index space is the population's, so the partition count
    // follows the document and never the worker count.
    private const int SnapshotPartitionRows = 256;
    // The delivered rows below which the snapshot writes serially even with partitions and workers to spare: under
    // two full partitions, waking a worker and joining it cost as much as the rows the fork would take off this
    // thread.
    private const int SnapshotForkRows = (2 * SnapshotPartitionRows);

    // Counts each partition's delivered rows and assigns each partition the first position after every lower
    // partition's (an exclusive prefix sum), so partitions write their rows in index order at their own offsets and
    // the delivered sequence is the serial one at any worker count. Returns the delivered row count.
    private int CountSnapshotPartitions(int capacity, int partitions) {
        if (m_snapshotOffsets.Length < partitions) {
            m_snapshotOffsets = new int[partitions];
        }

        var count = 0;
        var population = Host.Population;

        for (var partition = 0; (partition < partitions); partition++) {
            m_snapshotOffsets[partition] = count;
            var (start, end) = Puck.Hosting.Jobs.PartitionRuns.Of(count: capacity, partition: partition, run: SnapshotPartitionRows);

            for (var index = start; (index < end); index++) {
                if (SnapshotBody(index: index, population: population) is not null) {
                    count++;
                }
            }
        }
        return count;
    }
    // The body a snapshot delivers a row for at an entity index, or null for an inactive or bodiless slot.
    private static WorldBody? SnapshotBody(WorldPopulation population, int index) => (population.IsActive(index: index)
        ? population.EntryBody(index: index)
        : null);
    // Writes the delivered rows of entity indices [first, end) into the carrier's entries from position offset, in
    // index order, and returns the position after the last. Partitions call it concurrently over disjoint ranges: it
    // writes only those rows' entries, their bodies' continuity and their ranges of the carrier's register file, and
    // reads the arena only through participant lane slots (StateArena.TryReadSlot), which build no lazy read cache. A
    // read added here that can build one (a linked row's positions) needs the arena prepared before the fork.
    private int WriteSnapshotRows(WorldPopulation population, SnapshotCarrier carrier, int first, int end, int offset) {
        var count = offset;
        var stateLane = population.ActionStateLane;
        var stateSlots = stateLane.Definitions;
        var consumeContinuity = carrier.ConsumesContinuity;
        var entries = carrier.Entries;
        var state = carrier.State;
        for (var index = first; (index < end); index++) {
            if (SnapshotBody(index: index, population: population) is not { } body) {
                continue;
            }

            var stateStart = (index * stateSlots.Count);

            for (var slot = 0; (slot < stateSlots.Count); slot++) {
                state[(stateStart + slot)] = WorldBodyStateReads.Presented(
                    kind: stateSlots[slot].Kind,
                    raw: stateLane.Read(
                    ordinal: index,
                    slot: slot
                )
                );
            }

            entries[count++] = new EntitySnapshot(
                Index: index,
                Position: body.PresentedPosition,
                Orientation: body.Orientation,
                BodyColor: population.BodyColor(index: index),
                Active: true,
                Kit: population.KitIndex(index: index),
                Look: population.LookIndex(index: index),
                Continuity: (consumeContinuity
                ? body.TakeContinuity()
                : body.PeekContinuity()),
                Generation: population.Generation(index: index),
                PlacementId: population.InhabitantPlacementId(index: index),
                Heading: body.Yaw,
                Facts: body.Facts,
                State: state.Memory.Slice(
                    length: stateSlots.Count,
                    start: stateStart
                ),
                Mount: (body.MountedOn ?? -1),
                // The cases the body's look composes it with, as its selections resolved them: an array the
                // population replaces whenever a case moves and never writes in place, so the entry lends it.
                Wears: population.Wears(index: index)
            );
        }

        return count;
    }

    private readonly SnapshotCarrier m_tickCarrier = new(consumesContinuity: true);
    private readonly SnapshotCarrier m_primerCarrier = new(consumesContinuity: false);
    private int[] m_snapshotOffsets = [];
    // The authority tick-stream serial of the last tick take (WorldFieldChanges.Serial), moved once a tick take, and how
    // many primers were taken since it (WorldFieldChanges.Sequence).
    private long m_fieldSerial = 1L;
    private long m_fieldPrimers;

    // Takes the lattice runs a snapshot carries into its carrier's columns (WorldFieldTakes.Take). A tick take moves the
    // serial by one, so the takes a stream hands on run without a gap, and starts the primer count over; a primer carries
    // the serial of the last tick take and its place among the primers since. Only tick takes schedule a renewal: before
    // the serial could wrap, the population renews its catalog's identity (readers share nothing they shared before, and
    // a stream crosses it as any catalog change) and the serial starts over.
    private WorldFieldChanges TakeFieldRuns(WorldFieldChangeBuffer buffer, bool consumes) {
        var population = Host.Population;

        if (consumes) {
            if (m_fieldSerial >= (long.MaxValue - 1L)) {
                population.RenewFieldCatalog();
                m_fieldSerial = 1L;
            }
            m_fieldSerial++;
            m_fieldPrimers = 0L;
        } else {
            m_fieldPrimers++;
        }
        return WorldFieldTakes.Take(buffer: buffer, catalog: population.FieldCatalog, consumes: consumes, lattices: population.FieldLattices,
            sequence: (consumes ? 0L : m_fieldPrimers), serial: m_fieldSerial);
    }

    private SnapshotRows? m_snapshotRows;

    // The snapshot's partitioned phase: partition p writes entity indices [256p, 256(p+1)) at the offset the serial
    // count assigned it. Retained across ticks, so a fork allocates nothing.
    private sealed class SnapshotRows(WorldDocument document) : Puck.Abstractions.Jobs.IJobPartitions {
        public WorldPopulation Population { get; set; } = null!;

        public void Run(int partition) {
            var (first, end) = Puck.Hosting.Jobs.PartitionRuns.Of(count: Population.Capacity, partition: partition, run: SnapshotPartitionRows);

            _ = document.WriteSnapshotRows(population: Population, carrier: document.m_tickCarrier, end: end, first: first,
                offset: document.m_snapshotOffsets[partition]);
        }
    }
    // The storage a built snapshot lends its subscribers until the next snapshot built into the same carrier: its
    // entries, the action-state register file their State slices, and its cell writes. The tick broadcast and the
    // per-sink primer each own one, so building a primer, which a delivery may do between the tick's snapshot being
    // built and being fanned out, never rewrites what that snapshot lends.
    // The tick carrier lends its storage to the outbox (IWorldSnapshotLender): a recorded delivery takes the storage over
    // instead of copying it, and the carrier builds its next snapshot into storage the outbox returned or into new arrays.
    // Each carrier's register files are native, from one storage the carrier holds for every storage it pools, which is
    // freed once the carrier and every storage it lent are unreachable.
    private sealed class SnapshotCarrier : IWorldSnapshotLender {
        private readonly NativeStorage m_native = WorldDeliveryMemory.Storage();
        // Storage the outbox returned, reused before any new storage is made.
        private readonly Puck.Abstractions.Collections.SharedPool<WorldSnapshotStorage> m_returned;
        private WorldSnapshotStorage m_storage;

        public SnapshotCarrier(bool consumesContinuity) {
            ConsumesContinuity = consumesContinuity;
            m_returned = new(create: () => new WorldSnapshotStorage(native: m_native));
            m_storage = new WorldSnapshotStorage(native: m_native);
        }

        // Whether this carrier's snapshots take each body's one-shot continuity hint (the tick broadcast) or only peek
        // at it (a primer), and so whether they carry only the cells written since the last tick or every cell.
        public bool ConsumesContinuity { get; }

        public EntitySnapshot[] Entries => m_storage.Entries;
        public OwnedBuffer<long> State => m_storage.State;

        // Sizes the entries and register file for a population, keeping storage already large enough. A register file
        // too small is replaced whole, its contents dropped and its new registers zero, as a new array's would be.
        public void Reserve(int capacity, int stateSlots) {
            var storage = m_storage;

            if (storage.Entries.Length < capacity) { storage.Entries = new EntitySnapshot[capacity]; }
            if (storage.State.Length < (capacity * stateSlots)) { storage.State.Resize(length: (capacity * stateSlots), preserve: false); }
        }
        // The columns this carrier's lattice runs are taken into.
        public WorldFieldChangeBuffer Fields => m_storage.Fields;

        // Returns the first count document cells of this carrier's storage, sizing large LOH requests directly without
        // power-of-two overshoots.
        public Memory<DocumentCellDelta> ReserveCells(int count) {
            var cells = m_storage.Cells;

            if (cells.Length < count) {
                if (count >= 4096) {
                    cells = new DocumentCellDelta[count];
                } else {
                    _ = ArrayCapacity.EnsureScratch(ref cells, count);
                }
                m_storage.Cells = cells;
            }

            return cells.AsMemory(length: count, start: 0);
        }
        public bool Lends(ReadOnlyMemory<EntitySnapshot> entries) =>
            (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory: entries, segment: out var segment) &&
            ReferenceEquals(objA: segment.Array, objB: m_storage.Entries));
        public bool LendsCells(in WorldSnapshot snapshot) => m_storage.HoldsCells(snapshot: in snapshot);

        public WorldSnapshotStorage Surrender() {
            var surrendered = m_storage;

            m_storage = m_returned.Rent();

            return surrendered;
        }
        public void Return(WorldSnapshotStorage storage) => m_returned.Return(item: storage);
    }

    // The owner of the storage the tick's snapshot lends, which the output hub takes the storage over from when it
    // records the snapshot for a later delivery.
    internal IWorldSnapshotLender TickSnapshotLender => m_tickCarrier;

    // The ONE grant-table DENIAL emission — the loud stderr line plus the submitter-routed denied echo (Rejected,
    // Denied). Grant's administration and co-drive-consent refusals, Revoke's administration refusal, a lever write
    // lacking its section's Mutate hold, world.undo lacking every section's Mutate hold, and a rebuild lacking every
    // section's Mutate hold all differ only in what they say and which verb's echo kind names the denied operation —
    // never in how the denial is reported. echoKind defaults to GrantTable (a direct grant/revoke denial); a caller
    // reporting a DIFFERENT verb's authority denial (Mutation, Rebuild) names that verb's own kind instead, so the
    // echo still routes to the operation the caller actually attempted.
    /// <summary>Narrates and echoes one grant-table denial without changing the table.</summary>
    /// <param name="denial">The refusal text.</param>
    /// <param name="connectionId">The submitting envelope's connection id.</param>
    /// <param name="correlationId">The submitting envelope's correlation id.</param>
    /// <param name="echoKind">The edit-boundary class the echo is tagged with.</param>
    internal void DenyGrantTable(string denial, int connectionId, long correlationId, WorldEditEchoKind echoKind = WorldEditEchoKind.GrantTable) {
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: "world.grant denied", text: $"[world.grant denied: {denial}]");
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: denial,
            Rejected: true,
            Kind: echoKind,
            Denied: true,
            ConnectionId: connectionId,
            CorrelationId: correlationId
        ));
    }

    // Swap the live definition and rebuild the derived state that compiled from it. Sim-affecting sections (kits,
    // assignment, motion, producer, seat kit, spawns) recompile the population's fixed tables and live bodies; the
    // scene/screens rebuild on the client through the delivered definition, and cameras/render/population defaults are
    // document-only.
    private void Install(WorldDefinition definition, WorldProductPlan products, WorldGrants.PreparedAuthorityTransition authority, WorldRuleCompilation? compilation, StateArena? arena,
        WorldRebuildKind? rebuildKind, WorldArenaContinuity continuity) {
        var rebuildPopulation = products.RebuildsPopulation;

        // The nesting limit has no authority-side consumer beyond delivery. The mutation composed over the
        // installed, already-bound definition and kept the same arena and executable programs.
        if ((rebuildKind is null) && (continuity == WorldArenaContinuity.Edit) && ReferenceEquals(objA: arena, objB: Host.Arena) &&
            (products.Changed == WorldDocumentInputs.Of(WorldDocumentInput.ViewNesting)) && Host.TryKeepRuleReceipt(definition: definition)) {
            authority.Install();
            WorldBootWork.Count(kind: WorldBootWork.FullInstalls);
            AdoptDefinition(definition: definition);
            MarkDefinitionDeliveryPending();
            return;
        }

        Host.Input.PreparePossessionReconfigure(definition: definition);
        authority.Install();
        var previousActionState = (rebuildKind.HasValue ? Host.Population.ActionStateLane.Definitions : null);

        WorldBootWork.Count(kind: WorldBootWork.FullInstalls);
        MarkDefinitionDeliveryPending();
        AdoptDefinition(definition: definition);
        Host.InputHold.Reconfigure(settings: definition.CompiledInputHold);
        definition = Host.RecompileRules(arena: arena, compilation: compilation, continuity: continuity, definition: definition);
        // Unconditional, like RecompileRules above: a group/member count is capacity-bounded, so a full resync costs
        // nothing on the ticks that never touch the groups section, and unconditional is what keeps membership
        // expansion CHECK-TIME correct without a bespoke "did this mutation touch Groups" classification to maintain.
        // Unconditional here (no touchedRow) — the mutation kinds that reach Install (a whole-document rebuild)
        // are too varied to cheaply name the one row they touched, unlike the single-cell write InstallRuntimeStateValue
        // below narrows. This is what makes a live world.state.cell.set that flips a gate settle before the SAME
        // tick's later intent drain reads it (Install always runs before the intents loop within one Step).
        Host.GrantTable.SyncState(definition: definition, arena: Host.Arena);

        // Field reactions are a compiled runtime product of their own, installed on every full install before the
        // population's build reads the lattices. A compatible replacement swaps the typed plan in place and retains
        // every lattice cell.
        Host.Population.InstallFields(definition: definition);

        // Reconcile the machine host to the (possibly changed) screens section on EVERY install — cheap (a
        // dictionary diff over a handful of declared screens), and the one choke point every screen-affecting
        // mutation AND every whole-document rebuild both pass through. The host reports which indices it removed;
        // this project (not the host — see WorldMachineHost's own remarks on why) owns the engagement-side admin
        // cleanup for them: Host.Engagement.DissolveScreen runs before the removed slot's machine is disposed.
        foreach (var removed in Host.Machines.ReconcileScreens(screens: definition.Screens)) {
            Host.Engagement.DissolveScreen(screenIndex: removed);
        }

        // Cable groups reconcile AFTER screens (a group resolves against the live slot set) — the SAME choke
        // point, so a live UpsertScreen carrying a cable port AND a whole-document rebuild (world.reset/.load/
        // .reload) both establish/tear down live links, not merely the boot constructor.
        Host.Machines.ReconcileLinks(links: definition.MachineCableGroups());
        Host.MachineTape.EndEpoch();

        if (rebuildPopulation) {
            RebuildPopulation(definition: definition);
        }

        if (previousActionState is not null) {
            Host.Population.RebirthActionState(previousActionState, keepsParticipant: (rebuildKind == WorldRebuildKind.Reload));
        }

        // AFTER the population branch above: a rebuild replaces every WorldBody, so resyncing scale before it would
        // read the registers into instances Rebuild is about to discard, leaving the fresh ones at their constructed
        // default until the next Install happens to touch state again.
        Host.Population.SyncBodyCells(definition: definition);
        if (products.ReconfiguresInput) { Host.Input.Reconfigure(definition: definition); }
    }
    // Rebuilds the population's compiled tables and live bodies against a definition, then reconciles the inhabited
    // placements and their cell-driven counts the rebuild re-seeded.
    private void RebuildPopulation(WorldDefinition definition) {
        Host.Population.Rebuild(
            definition: definition,
            solids: m_solids
        );
        Host.InputHold.Reset();
        // Reconcile inhabited placements AFTER the census rebuild (a placement/creation/kit edit can add, retire, or
        // re-kit a driven body). Idempotent — a no-op when the inhabited set is unchanged.
        var admitted = new List<WorldPeerEventEntry>();
        var disconnected = new List<WorldPeerEventEntry>();

        Host.Population.ReconcileInstall(
            admitted: admitted,
            arena: Host.Arena,
            definition: definition,
            disconnected: disconnected,
            tick: Host.NextInputTick
        );
        Host.GrantTable.ApplyLifecycleEvents(
            admitted: admitted,
            disconnected: disconnected,
            ordered: true,
            input: false
        );
    }

    // A state mutation changes runtime values, not declaration shape. Keep the authoritative document as the
    // journal/save source while retaining the compiled rule/catalog/group/machine products that depend only on
    // declarations; only state-sensitive grants and field reactions observe the new values immediately. The
    // drive-gate rescan runs only when a touched row gates drive.
    // Reused across every InstallRuntimeStateValue call so a state mutation unrelated to any cell-driven inhabit
    // facet — the overwhelming majority — costs zero list allocation: Clear() keeps the backing array.
    private readonly List<WorldPeerEventEntry> m_inhabitCountAdmitted = [];
    private readonly List<WorldPeerEventEntry> m_inhabitCountDisconnected = [];

    private void InstallRuntimeStateValue(WorldDefinition definition, WorldMutation mutation, StateArena? arena = null) =>
        InstallRuntimeStateValue(arena: arena, definition: definition, driveGate: TouchesDriveGate(definition: definition, mutation: mutation));
    // A value install of named rows (a reload whose source moved only state values).
    private void InstallRuntimeStateValue(WorldDefinition definition, IReadOnlyCollection<string> rows) =>
        InstallRuntimeStateValue(arena: null, definition: definition, driveGate: GatesDrive(definition: definition, rows: rows));
    private void InstallRuntimeStateValue(WorldDefinition definition, StateArena? arena, bool driveGate) {
        var previous = m_definition;

        WorldBootWork.Count(kind: WorldBootWork.ValueInstalls);
        AdoptDefinition(definition: definition);
        // Ordinary rows the write replaced enter through the import door, while a pool candidate arrives as the
        // already-validated typed replacement prepared before commit.
        if (arena is null) {
            Host.SyncArenaValues(definition: definition, previous: previous);
        } else {
            Host.AdoptPreparedArena(arena: arena, continuity: WorldArenaContinuity.Edit, definition: definition);
        }
        Host.ContinueValueDisclosure(after: m_definition, before: previous);
        m_pendingStateDelivery = true;

        // The consumers read the definition the arena sync bound to the live arena (m_definition), never the parameter,
        // whose document values hold the values it was resolved with: an inhabit's kit or look a cell names is read
        // live as a body is admitted.
        ReconcileStateConsumers(
            definition: m_definition,
            driveGate: driveGate,
            fields: true,
            inhabit: true
        );
    }

    // Everything outside the arena that reads a state value and keeps its own copy: the drive gates the grant table
    // resolved, the field lattice's input and the cell-driven inhabit counts. A state value
    // reaches the installed document through two doors, a value mutation and the arena's end-of-tick export of what
    // the rules wrote, and both end here, so a gate a rule closed is as closed as one a command closed. Nothing here
    // writes the arena or opens a scope. Each flag says whether a row that consumer reads moved.
    internal void ReconcileStateConsumers(WorldDefinition definition, bool driveGate, bool fields, bool inhabit) {
        if (driveGate) {
            Host.GrantTable.SyncState(definition: definition, arena: Host.Arena);
        }
        if (fields) {
            Host.Population.InstallFields(definition: definition);
        }
        if (!inhabit) {
            return;
        }
        Host.Population.ReconcileInhabitCounts(arena: Host.Arena,
            admitted: m_inhabitCountAdmitted,
            definition: definition,
            disconnected: m_inhabitCountDisconnected,
            tick: Host.NextInputTick
        );

        if ((m_inhabitCountAdmitted.Count > 0) || (m_inhabitCountDisconnected.Count > 0)) {
            Host.GrantTable.ApplyLifecycleEvents(
                admitted: m_inhabitCountAdmitted,
                disconnected: m_inhabitCountDisconnected,
                ordered: true,
                input: false
            );
        }

        m_inhabitCountAdmitted.Clear();
        m_inhabitCountDisconnected.Clear();
    }

    private bool TouchesDriveGate(WorldDefinition definition, WorldMutation mutation) {
        m_touchedRows.Clear();

        return (!TryCollectStateMutationRowNames(definition: definition, mutation: mutation, names: m_touchedRows, reason: out _) ||
            GatesDrive(definition: definition, rows: m_touchedRows));
    }
    // Whether any of the named rows gates drive.
    private bool GatesDrive(WorldDefinition definition, IReadOnlyCollection<string> rows) {
        var catalog = definition.StateCatalog;

        foreach (var name in rows) {
            if (
                catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: name) &&
                StateReader.TryResolveRowHandle(arena: Host.Arena, catalog: catalog, handle: handle, rowOrdinal: out var ordinal, row: out _) &&
                definition.State[ordinal].GatesDrive
            ) {
                return true;
            }
        }

        return false;
    }
    // The mutation kinds that change state values and nothing else: a cell write or removal, a transform, a draw
    // site fire, or a batch made only of those.
    private static bool IsStateMutation(WorldMutation mutation) {
        switch (mutation) {
            case WorldMutation.UpsertStateCell or WorldMutation.RemoveStateCell or WorldMutation.TransformState or WorldMutation.Generate:
                return true;
            case WorldMutation.Batch batch:
                foreach (var member in batch.Mutations) {
                    if (!IsStateMutation(mutation: member)) {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }
    // A whole-row write that keeps the state catalog identity (the same rows, shapes and kinds) and redeclares the row
    // exactly as it stood but for its cells' values moves values alone, as a cell write does, so it takes the same
    // validation and install. A write that also changes a value-over-time trait (a cell's dynamics, clock or advance, the
    // row's cycle) keeps the catalog but must settle through the full install.
    private static bool IsValueMutation(WorldMutation mutation, WorldDefinition candidate, WorldDefinition previous) => (
        IsStateMutation(mutation: mutation) ||
        ((mutation is WorldMutation.UpsertStateRow upsert) &&
        ReferenceEquals(objA: candidate.StateCatalog, objB: previous.StateCatalog) &&
        (WorldDefinitionRows.FindStateRow(rows: previous.State, name: upsert.Row.Name.Value) is { } before) &&
        DiffersInValuesAlone(before: before, row: upsert.Row))
    );
    private static bool DiffersInValuesAlone(WorldStateRow row, WorldStateRow before) {
        var cells = (row.Cells ?? []);
        var previous = (before.Cells ?? []);

        if (!SameComposeDeclaration(previous: before, row: row) || (row.DrawCursor != before.DrawCursor) ||
            (row.HistoryCursor != before.HistoryCursor) || !ReferenceEquals(objA: row.DrawnMasks, objB: before.DrawnMasks) ||
            (cells.Count != previous.Count)) {
            return false;
        }

        for (var index = 0; (index < cells.Count); index++) {
            var cell = cells[index];
            var old = previous[index];

            if ((cell.Key != old.Key) || (cell.Advance != old.Advance) ||
                (cell.Dynamics != old.Dynamics) || (cell.Cycle != old.Cycle) || (cell.Behavior != old.Behavior) ||
                (cell.Clock != old.Clock) || (cell.Visibility != old.Visibility) || (cell.Observation != old.Observation)) {
                return false;
            }
        }

        return true;
    }
    private bool TryValidateMutationCandidate(WorldDefinition candidate, WorldDefinition current, WorldMutation mutation, out string reason, out WorldDefinitionAdmission? admission, bool retainCompilation = true) {
        admission = null;

        if (IsValueMutation(candidate: candidate, mutation: mutation, previous: current)) {
            return TryValidateStateMutation(candidate: candidate, mutation: mutation, reason: out reason);
        }

        // Only the units the change reaches are judged (WorldDefinitionValidator.Partitions), so a unit the mutation
        // does not name, hidden or not, cannot refuse it.
        return (retainCompilation
            ? WorldDefinitionValidator.TryAdmitChange(before: current, after: candidate, machines: Host.Machines.ValidationCatalog, admission: out admission, reason: out reason)
            : WorldDefinitionValidator.TryValidateChange(before: current, after: candidate, compilation: out _, reason: out reason));
    }
    // A state mutation can only have changed the rows it names, so validation covers those rows and the rows keyed
    // over them, with nothing compiled.
    private bool TryValidateStateMutation(WorldDefinition candidate, WorldMutation mutation, out string reason) {
        m_touchedRows.Clear();

        return (TryCollectStateMutationRowNames(definition: candidate, mutation: mutation, names: m_touchedRows, reason: out reason)
            ? WorldDefinitionValidator.TryValidateTouchedStateRows(definition: candidate, reason: out reason, rowNames: m_touchedRows)
            : WorldDefinitionValidator.TryValidateLocally(definition: candidate, reason: out reason));
    }

    // Scratch for the rows one mutation touches; the step is single-threaded, so one set serves every door.
    private readonly HashSet<string> m_touchedRows = new(comparer: StringComparer.Ordinal);

    // Collects the row names a state mutation touches; false (with an empty reason) when the mutation — or, for a
    // Batch, any one of its members — is not one of the state kinds TryValidateStateMutation covers, which the
    // caller reads as "fall back to whole-document validation" rather than a refusal.
    private static bool TryCollectStateMutationRowNames(WorldDefinition definition, WorldMutation mutation, ISet<string> names, out string reason) {
        reason = string.Empty;

        switch (mutation) {
            case WorldMutation.UpsertStateCell upsertCell:
                names.Add(item: upsertCell.Row);

                return true;
            case WorldMutation.UpsertStateRow upsertRow:
                names.Add(item: upsertRow.Row.Name.Value);

                return true;
            case WorldMutation.RemoveStateCell removeCell:
                names.Add(item: removeCell.Row);

                return true;
            case WorldMutation.Generate generate:
                names.Add(item: generate.Row);

                return true;
            case WorldMutation.TransformState transform:
                return WorldDefinitionValidator.TryCollectTransformRowNames(definition: definition, transform: transform.Transform, names: names, reason: out reason);
            case WorldMutation.Batch batch:
                foreach (var member in batch.Mutations) {
                    if (!TryCollectStateMutationRowNames(definition: definition, mutation: member, names: names, reason: out reason)) {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }
    private void Reject(WorldMutation mutation, string reason, int connectionId, long correlationId) {
        m_lastMutationFailureDetail = reason;
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: "world.mutation rejected", text: $"[world.mutation rejected: {WorldServer.Describe(mutation: mutation)} — {reason}]");
        }
        if (!HasSubmitter(mutation: mutation)) {
            return;
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: ((m_lastMutationFailureCode == WorldRecipientMutations.NotDisclosedCode) ? reason : $"{WorldServer.Describe(mutation: mutation)} rejected: {reason}"),
            Rejected: true,
            Kind: WorldEditEchoKind.Mutation,
            Mutation: mutation,
            ConnectionId: connectionId,
            CorrelationId: correlationId
        ));
    }
    // A refused whole-document rebuild: loud, and echoed so the same tap that counts a refused mutation counts this
    // too.
    private void RejectRebuild(string verb, string reason, int connectionId, long correlationId) {
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: "world.definition rejected", text: $"[world.definition rejected: {verb} — {reason}]");
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: $"{verb} rejected: {reason}",
            Rejected: true,
            Kind: WorldEditEchoKind.Rebuild,
            ConnectionId: connectionId,
            CorrelationId: correlationId
        ));
    }
    // ApplyRebuild's own null-host gate: with no addon host attached, a candidate whose addon rows are all absent or
    // disabled is vacuous (nothing to mount either way), but an ENABLED row names a guest that would install into
    // the document with no runtime ever able to run it — the same shape TryApplyMutation's own no-host gate refuses.
    private static bool TryFindEnabledAddonRow(WorldDefinition candidate, out string name) {
        foreach (var row in candidate.Addons) {
            if (row.Enabled) {
                name = row.Name;

                return true;
            }
        }

        name = string.Empty;

        return false;
    }
    // The screen index(es) an op's Control check runs over — see TryCheckScreenOpControl's own remarks for Link/
    // Unlink's multi-member shape.
    private IReadOnlyList<int> ScreenOpTargets(WorldScreenOp op) {
        switch (op) {
            case WorldScreenOp.Select select: return new[] { select.Index };
            case WorldScreenOp.Link link: return link.Members;
            case WorldScreenOp.Unlink unlink:
                return (Host.Machines.TryReadLinkMembers(
                    name: unlink.Name,
                    members: out var members
                )
                    ? members
                    : []
                );
            default:
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(op),
                    actualValue: op,
                    message: $"no {nameof(ScreenOpTargets)} arm for screen op kind '{op.GetType().Name}'."
                );
        }
    }
    // Adopts the field an install staged, bumping the revision when the field moved so the status read-back tracks it.
    // A swap into an analytic world clears the field.
    private void SwapSolids(WorldSolidField? solids) {
        if (!ReferenceEquals(
            objA: solids,
            objB: m_solids
        )) {
            SetSolids(solids: solids);
            m_solidRevision++;
        }
    }
    // Applies one screen op SYNCHRONOUSLY (see WorldScreenOp's own remarks for why: never buffered, so a following
    // Command.Engage in the same batch observes the effect). Authority FIRST — Control over the targeted screen(s),
    // the SAME grant subject ScreenCommandModule's pre-inversion client-side precheck used, now checked
    // AUTHORITATIVELY server-side — then the mechanical apply through Host.Machines. ScreenOpTap fires exactly once,
    // after the outcome (success or refusal) is known, so a refused op still reproduces on replay.
    private WorldSubmissionResult TryApplyScreenOp(WorldScreenOp op, Principal principal, int connectionId, long correlationId) {
        var verb = op switch {
            WorldScreenOp.Select => "screen.select",
            WorldScreenOp.Link => "screen.link",
            WorldScreenOp.Unlink => "screen.unlink",
            _ => throw new ArgumentOutOfRangeException(
            paramName: nameof(op),
            actualValue: op,
            message: $"no {nameof(TryApplyScreenOp)} verb name for screen op kind '{op.GetType().Name}'."
        ),
        };

        if (!TryCheckScreenOpControl(
            denial: out var deniedIndex,
            op: op,
            principal: principal
        )) {
            var denial = $"{principal.Describe()} lacks Control over screen {deniedIndex} — {verb} dropped";

            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.grant denied", text: $"[world.grant denied: {denial}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: denial,
                Rejected: true,
                Kind: WorldEditEchoKind.ScreenOp,
                Denied: true,
                ConnectionId: connectionId,
                CorrelationId: correlationId
            ));
            Host.ScreenOpTap?.Invoke(
                arg1: op,
                arg2: principal
            );

            return new WorldSubmissionResult.Refusal(
                Code: "world.grant.denied",
                Detail: denial
            );
        }

        var (ok, message) = op switch {
            WorldScreenOp.Select select => Host.Machines.TrySelect(
            index: select.Index,
            entry: select.Entry
        ),
            WorldScreenOp.Link link => Host.Machines.TryLink(
            name: link.Name,
            members: link.Members
        ),
            WorldScreenOp.Unlink unlink => Host.Machines.TryUnlink(name: unlink.Name),
            _ => throw new ArgumentOutOfRangeException(
            paramName: nameof(op),
            actualValue: op,
            message: $"no {nameof(TryApplyScreenOp)} apply arm for screen op kind '{op.GetType().Name}'."
        ),
        };
        // A cable or a magazine selection changes what the machines are, not a step of them.
        Host.MachineTape.EndEpoch();

        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: verb, text: $"[{verb}: {message}]");
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: message,
            Rejected: !ok,
            Kind: WorldEditEchoKind.ScreenOp,
            ConnectionId: connectionId,
            CorrelationId: correlationId
        ));
        // Taped whether or not the op succeeded, so a refused op refuses the identical way on replay.
        Host.ScreenOpTap?.Invoke(
            arg1: op,
            arg2: principal
        );

        // Latch AnyScreenOpEverApplied for EVERY op that reaches dispatch — not just `ok` ones. A host-level
        // refusal is not uniformly mutation-free: TrySelect moves slot.SelectedEntry BEFORE booting and retains
        // the new selector when the boot fails, so a pre-record failed select still diverges the live host from
        // the definition a recording would capture. Grant denials return before this point and mutate nothing;
        // past the authority gate, over-blocking a recording is safe and under-blocking is a silent divergence.
        Host.NoteScreenOpApplied();

        return (ok
            ? WorldSubmissionResult.Ack.Instance
            : new WorldSubmissionResult.Refusal(
                Code: "world.screen-op.refused",
                Detail: message
            ));
    }

    // Build the SDF contact field for a candidate — null when the requirements permit analytic contact (the set is
    // derived inside the population's compile, not here), the built field under the FIELD provider, or a
    // named failure when a solid names an op the warp-free evaluator cannot interpret.
    internal static bool TryBuildSolids(WorldDefinition definition, out WorldSolidField? solids, out string reason, WorldSolidField? previous = null) {
        reason = string.Empty;

        if (!RequiresSolidField(definition: definition)) {
            solids = null;

            return true;
        }

        return WorldSolidField.TryBuild(
            previous: previous,
            built: out solids,
            definition: definition,
            reason: out reason
        );
    }

    // The Control check over a screen op's targeted screen(s): every op names exactly one index except Link (every
    // named member) and Unlink (every member of the ALREADY-LIVE link by that name, when one exists — mirroring the
    // pre-inversion console module's own "control over every member is required to sever" rule; a missing link
    // passes this check trivially and falls through to TryUnlink's own honest "no link" refusal).
    private bool TryCheckScreenOpControl(WorldScreenOp op, Principal principal, out int denial) {
        denial = -1;

        var indices = ScreenOpTargets(op: op);

        foreach (var index in indices) {
            if (Host.GrantTable.Allows(
                principal: principal,
                capability: WorldCapability.Control,
                subject: GrantSubject.Screen(index: index)
            ) is { IsAllowed: false }) {
                denial = index;

                return false;
            }
        }

        return true;
    }

    /// <summary>Applies an authority command to its target body. Synchronous at submit (see the class summary), so a
    /// policy read following the command in the same batch observes its effect. A command whose entity is not live
    /// no-ops (validation happened at submit; the miss is benign).</summary>
    /// <param name="command">The command to apply.</param>
    /// <param name="connectionId">The submitting envelope's connection id (see <see cref="WorldEditEcho.ConnectionId"/>);
    /// defaults to the local connection for a direct caller (replay, the addon runtime) with no originating envelope.</param>
    /// <param name="correlationId">The submitting envelope's correlation id; defaults to none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> is <see langword="null"/>.</exception>
    internal void ApplyCommand(WorldCommand command, int connectionId = SubmissionEnvelope.LocalConnectionId, long correlationId = 0) {
        ArgumentNullException.ThrowIfNull(argument: command);

        // The control-application commands are Control-over-TARGET commands, never Drive-over-BODY ones — the
        // generic gate below does not apply to them at all, so they branch out first. Both apply through
        // Server.WorldEngagement, which runs its own check-then-mutate (see its own remarks); nothing here
        // duplicates that check.
        switch (command) {
            case WorldCommand.CalibrateInput calibration:
                var calibrationReason = "input.calibration: owner route is not admitted";
                if (!Host.Input.TryGetBody(calibration.Principal, out var calibrationBody) || (calibrationBody != calibration.EntityIndex) ||
                    ((calibration.Principal.Kind == PrincipalKind.Session) && !Host.GrantTable.IsLiveSession(principal: calibration.Principal)) ||
                    !Host.Input.TryCalibrate(calibration.Principal, calibration.Offset, out calibrationReason)) {
                    Host.Output.Narrate(channel: "input.refused", text: calibrationReason);
                }
                return;
            case WorldCommand.SelectInputState selection:
                var ownsSelection = ((selection.Principal == selection.Owner) || (selection.Principal == Principal.Console));
                var hasSelectionOwner = Host.Input.TryGetBody(selection.Owner, out var selectionBody);
                if (!ownsSelection && hasSelectionOwner && (selectionBody >= 0)) {
                    ownsSelection = Host.GrantTable.Allows(selection.Principal, WorldCapability.Drive,
                        GrantSubject.Body(index: selectionBody)).IsAllowed;
                }
                ownsSelection &= (hasSelectionOwner && (selection.EntityIndex == selectionBody));
                if ((selection.Owner.Kind == PrincipalKind.Session) && !Host.GrantTable.IsLiveSession(principal: selection.Owner)) { ownsSelection = false; }
                var selectionReason = "input.mode: actor cannot select this owner's state";
                if (!ownsSelection || !Host.Input.TrySetSeatState(selection.Owner, selection.Family, selection.State, selection.Activation, out selectionReason, selection.Principal, selection.Toggle)) {
                    Host.Output.Narrate(channel: "input.refused", text: selectionReason);
                }
                return;
            case WorldCommand.AdmitInput admission when (admission.EntityIndex == -1):
                if (Host.GrantTable.IsLiveSession(principal: admission.Principal)) {
                    if (!Host.Input.TryAdmitProfile(admission.Principal, -1, admission.Sources, out var inputReason, admission.FreshAttachment)) {
                        Host.Output.Narrate(channel: "input.refused", text: inputReason);
                    }
                } else { Host.Output.Narrate(channel: "input.refused", text: "input.owner: bodyless input requires a live admitted session"); }
                return;
            case WorldCommand.ComposeControl compose:
                if (!Host.CheckEngagePolicy(
                    entityIndex: compose.EntityIndex,
                    target: compose.Target,
                    reason: out var reason
                )) {
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "world.engage denied", text: $"[world.engage denied: {reason}]");
                    }

                    return;
                }

                _ = Host.Engagement.Compose(
                    entityIndex: compose.EntityIndex,
                    target: compose.Target,
                    exclusive: compose.Exclusive,
                    actingPrincipal: compose.Principal,
                    targetPrincipal: compose.TargetPrincipal
                );

                return;
            case WorldCommand.DissolveControl dissolve:
                _ = Host.Engagement.Dissolve(
                    entityIndex: dissolve.EntityIndex,
                    actingPrincipal: dissolve.Principal,
                    targetPrincipal: dissolve.TargetPrincipal
                );

                return;
        }

        // CC/death gating (Seam A) — see TryDriveGateVerdict's own remarks: the SAME rule ApplyIntentSubmission
        // consults, checked here BEFORE the ordinary grant-table lookup so a scripted tape segment
        // (body.fly/EnqueueSegment) or any other authority command is refused by the identical state fact a raw
        // per-tick submission is, never a lesser door a script could walk around.
        var gated = Host.TryDriveGateVerdict(
            bodyIndex: command.EntityIndex,
            verdict: out var gatedVerdict
        );
        var verdict = (gated
            ? gatedVerdict
            : Host.GrantTable.Allows(
                principal: command.Principal,
                capability: WorldCapability.Drive,
                subject: GrantSubject.Body(index: command.EntityIndex)
            )
        );

        if (!verdict.IsAllowed) {
            var denial = verdict.DescribeRefusal(
                actor: command.Principal,
                dropped: $"{command.GetType().Name} dropped",
                subject: $"body:{command.EntityIndex}",
                verb: "drive"
            );

            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.grant denied", text: $"[world.grant denied: {denial}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: denial,
                Rejected: true,
                Kind: WorldEditEchoKind.GrantTable,
                Denied: true,
                ConnectionId: connectionId,
                CorrelationId: correlationId
            ));
            Host.Tick.NoteDriveRefusalIfTracked(
                command: command,
                reason: denial
            );

            return;
        }

        if (Host.Body(index: command.EntityIndex) is not { } body) {
            Host.Tick.NoteDriveRefusalIfTracked(
                command: command,
                reason: $"body:{command.EntityIndex} is inactive"
            );

            return;
        }

        foreach (var scope in Host.ScopedReplaySpan) { scope.Observe(command: command); }
        switch (command) {
            case WorldCommand.AdmitInput admission:
                if (!Host.Input.TryAdmitProfile(command.Principal, command.EntityIndex, admission.Sources, out var profileReason, admission.FreshAttachment)) {
                    Host.Output.Narrate(channel: "input.refused", text: profileReason);
                }
                break;
            case WorldCommand.SnapPose snap:
                switch (snap.Mode) {
                    case SnapPoseMode.Pose:
                        _ = Host.Population.PoseArrival(index: command.EntityIndex,
                            pitchRadians: FixedQ4816.FromDouble(value: snap.PitchRadians),
                            position: FixedVector3.FromVector3(value: snap.Position),
                            rollRadians: FixedQ4816.FromDouble(value: snap.RollRadians),
                            yawRadians: FixedQ4816.FromDouble(value: snap.YawRadians));
                        break;
                    case SnapPoseMode.AuthoredSize:
                        Host.Population.RestoreAuthoredScale(definition: Host.Definition, index: command.EntityIndex);
                        break;
                    default:
                        throw new InvalidOperationException(message: $"SnapPose mode value {((int)snap.Mode)} reached the server without codec validation.");
                }

                break;
            case WorldCommand.PoseSpawn spawnPose:
                if (WorldDefinitionRows.FindSpawnPoint(
                    spawnPoints: Host.Definition.SpawnPoints,
                    id: spawnPose.SpawnId
                ) is not { } resolvedSpawn) {
                    var spawnDenial = $"spawnPoint '{spawnPose.SpawnId}' is not declared by '{Host.AuthorityIdentity}'";

                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.pose denied", text: $"[body.pose denied: {spawnDenial}]");
                    }
                    Host.Tick.NoteDriveRefusalIfTracked(
                        command: command,
                        reason: spawnDenial
                    );

                    break;
                }

                _ = Host.Population.PoseArrival(index: command.EntityIndex,
                    pitchRadians: FixedQ4816.Zero,
                    position: FixedVector3.FromVector3(value: resolvedSpawn.Position),
                    rollRadians: FixedQ4816.Zero,
                    yawRadians: FixedQ4816.FromDouble(value: float.DegreesToRadians(degrees: resolvedSpawn.YawDegrees)));

                break;
            case WorldCommand.RigidImpulse impulse:
                if (!body.IsRigid) {
                    var notRigidDenial = $"body:{command.EntityIndex} carries no rigid kit facet";

                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.impulse denied", text: $"[body.impulse denied: {notRigidDenial}]");
                    }
                    Host.Tick.NoteDriveRefusalIfTracked(
                        command: command,
                        reason: notRigidDenial
                    );

                    break;
                }

                if (
                    !float.IsFinite(f: impulse.Impulse.X) ||
                    !float.IsFinite(f: impulse.Impulse.Y) ||
                    !float.IsFinite(f: impulse.Impulse.Z) ||
                    // A commanded impulse has no thrower: a flight it starts strikes as the body itself.
                    !body.TryApplyRigidImpulse(
                        impulse: FixedVector3.FromVector3(value: impulse.Impulse),
                        thrower: default,
                        velocityCeiling: Host.Population.RigidVelocityCeiling
                    )
                ) {
                    var overflowDenial = $"body:{command.EntityIndex} impulse is not representable or would exceed the world's declared speed ceiling ({((double)Host.Population.RigidVelocityCeiling):0.###})";

                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.impulse denied", text: $"[body.impulse denied: {overflowDenial}]");
                    }
                    Host.Tick.NoteDriveRefusalIfTracked(
                        command: command,
                        reason: overflowDenial
                    );
                }

                break;
            case WorldCommand.CarryBody carry:
                if (!Host.Population.TryBeginCarry(
                    carrierIndex: command.EntityIndex,
                    targetIndex: carry.TargetIndex,
                    reason: out var carryDenial
                )) {
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.carry denied", text: $"[body.carry denied: body:{command.EntityIndex} {carryDenial}]");
                    }
                    Host.Tick.NoteDriveRefusalIfTracked(
                        command: command,
                        reason: carryDenial
                    );
                }

                break;
            case WorldCommand.ReleaseCarry:
                if (!Host.Population.TryEndCarry(
                    carrierIndex: command.EntityIndex,
                    reason: out var releaseDenial
                )) {
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.release denied", text: $"[body.release denied: body:{command.EntityIndex} {releaseDenial}]");
                    }
                    Host.Tick.NoteDriveRefusalIfTracked(
                        command: command,
                        reason: releaseDenial
                    );
                }

                break;
            case WorldCommand.EnqueueSegment segment:
                if (!body.EnqueueRun(
                    actor: segment.Principal,
                    intent: segment.Intent,
                    seconds: segment.Seconds
                )) {
                    var tapeFull = $"body:{command.EntityIndex}'s scripted tape already holds {WorldBody.MaxTapeSegments} segments, its limit; the segment {segment.Principal} queued is refused";

                    Host.Output.Narrate(channel: "body.run denied", text: $"[body.run denied: {tapeFull}]");
                    Host.Tick.NoteDriveRefusalIfTracked(
                        command: command,
                        reason: tapeFull
                    );
                }

                break;
            case WorldCommand.PressChannel press:
                if (!body.Channels.TryGetOrdinal(name: press.Channel, ordinal: out var pressOrdinal)) {
                    var reason = $"input.channel: '{press.Channel}' is not active for body:{press.EntityIndex}";

                    Host.Population.NotePressRefusal(bodyIndex: press.EntityIndex, reason: reason);
                    Host.Output.Narrate(channel: "body.press denied", text: reason);
                    break;
                }
                // A live press whose actor is the body's own input owner is that owner's input, held and admitted by the
                // owner itself (WorldInputRuntime.TryPress); every other press, a scoped replay's recorded one included,
                // is the body's to hold for its actor.
                var live = (connectionId != SubmissionEnvelope.ScopedReplayConnectionId);

                if (press.HoldSeconds is { } holdSeconds) {
                    var holdCeiling = FixedQ4816.FromRawBits(value: Host.GrantTable.HoldCeiling(
                        grantee: press.Principal,
                        subject: GrantSubject.Body(index: press.EntityIndex)
                    ));
                    var outcome = WorldBody.PressHold(authoredMaximum: holdCeiling, holdSeconds: holdSeconds, holdTicks: out var holdTicks);

                    if (!live || (outcome.CapKind == PressHoldCapKind.Ignored) || (holdTicks == 0) ||
                        !Host.Input.TryPress(actor: press.Principal, body: press.EntityIndex, holdTicks: holdTicks, ordinal: pressOrdinal, value: press.Value)) {
                        outcome = body.PressChannel(
                            actor: press.Principal,
                            ordinal: pressOrdinal,
                            value: press.Value,
                            holdSeconds: holdSeconds,
                            authoredMaximum: holdCeiling
                        );
                    } else {
                        body.WakeIfResting();
                    }

                    // The submit drains synchronously, so body.press's handler can read this back immediately —
                    // the same MotionRefusal/StopOutcome read-back shape — and name a silent grant-budget truncation
                    // instead of echoing the requested duration as if it were honored. Clears any prior refusal note
                    // this body's press slot carried, so a stale denial can never bleed into a fresh success.
                    Host.Population.NotePressOutcome(
                        bodyIndex: press.EntityIndex,
                        outcome: outcome
                    );
                } else {
                    if (live && Host.Input.TryPress(actor: press.Principal, body: press.EntityIndex, holdTicks: 0, ordinal: pressOrdinal, value: press.Value)) {
                        body.WakeIfResting();
                    } else {
                        body.PressChannel(
                            actor: press.Principal,
                            ordinal: pressOrdinal,
                            value: press.Value
                        );
                    }
                    Host.Population.NotePressSuccess(bodyIndex: press.EntityIndex);
                }

                break;
            case WorldCommand.SetBodyMotion motion:
                // The runtime door: a program that exists is not automatically one this body's kit can run. Coherence
                // is the SAME check WorldDefinitionValidator runs at boot (WorldDefinitionValidator.TryValidateProgramCoherence)
                // — reusing it here is what keeps a document-legal kit from runtime-switching into an incoherent program.
                // Refusal narrates through the SAME echo path world.designation/world.grant use (stderr line + EchoTap),
                // and records on the population so the SYNCHRONOUS submitter (body.motion's handler) can read back the
                // true outcome instead of assuming success.
                if (
                    !Host.Population.TryGetBodyMotionProgram(
                    name: motion.BodyMotionProgram,
                    out var targetMotionProgram
                ) ||
                    (targetMotionProgram is not { } resolvedMotionProgram)
                ) {
                    var reason = $"body motion program '{motion.BodyMotionProgram}' is not declared";

                    Host.Population.NoteMotionRefusal(
                        bodyIndex: motion.EntityIndex,
                        reason: reason
                    );
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.motion refused", text: $"[body.motion refused: {reason}]");
                    }
                    Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                        Message: reason,
                        Rejected: true,
                        Kind: WorldEditEchoKind.BodyMotion,
                        ConnectionId: connectionId,
                        CorrelationId: correlationId
                    ));
                } else if (!WorldDefinitionValidator.TryValidateProgramCoherence(
                    motion: Host.Population.KitMotion(index: motion.EntityIndex),
                    program: resolvedMotionProgram,
                    reason: out var coherenceReason
                )) {
                    Host.Population.NoteMotionRefusal(
                        bodyIndex: motion.EntityIndex,
                        reason: coherenceReason
                    );
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.motion refused", text: $"[body.motion refused: {coherenceReason}]");
                    }
                    Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                        Message: coherenceReason,
                        Rejected: true,
                        Kind: WorldEditEchoKind.BodyMotion,
                        ConnectionId: connectionId,
                        CorrelationId: correlationId
                    ));
                } else {
                    body.SetBodyMotionProgram(programName: motion.BodyMotionProgram);
                    Host.Population.NoteMotionRefusal(
                        bodyIndex: motion.EntityIndex,
                        reason: string.Empty
                    );
                    Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                        Message: $"body:{motion.EntityIndex} motion={motion.BodyMotionProgram}",
                        Rejected: false,
                        Kind: WorldEditEchoKind.BodyMotion,
                        ConnectionId: connectionId,
                        CorrelationId: correlationId
                    ));
                }

                break;
            case WorldCommand.ClaimAvatar claim:
                ApplyAvatarClaim(claim: claim, connectionId: connectionId, correlationId: correlationId);

                break;
            case WorldCommand.SetControl control:
                if (Host.Population.SupportsSource(
                    index: control.EntityIndex,
                    source: control.Source,
                    refusal: out var sourceRefusal
                )) {
                    body.SetIntentSource(source: control.Source);
                } else {
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(channel: "body.control refused", text: $"[body.control refused: {sourceRefusal}]");
                    }
                }

                break;
            case WorldCommand.Reconcile reconcile:
                var continuity = body.Reconcile(
                    x: reconcile.X,
                    z: reconcile.Z,
                    yawRadians: reconcile.YawRadians,
                    seconds: reconcile.Seconds
                );
                if (Host.Output.HasNarrationSink) {
                    Host.Output.Narrate(channel: "body.reconcile", text: $"[body.reconcile: body:{reconcile.EntityIndex} continuity={continuity.ToString().ToLowerInvariant()} maxSmoothError={m_definition.Motion.MaxSmoothError:0.###}]");
                }

                break;
            case WorldCommand.Stop:
                // The submit drains synchronously (WorldServer.Submit), so body.stop's handler can read this back
                // through WorldPopulation.LastStopOutcome the instant control returns to it — the same pattern
                // body.motion's MotionRefusal read-back uses.
                // The body's own held input, and, when the actor is the body's own input owner, that owner's presses: an
                // owner's input is ended by the owner alone.
                var stopped = body.Stop();

                Host.Population.NoteStopOutcome(
                    bodyIndex: command.EntityIndex,
                    outcome: (stopped with { ClearedTimedPresses = (stopped.ClearedTimedPresses + Host.Input.StopPresses(actor: command.Principal, body: command.EntityIndex)) })
                );

                break;
            case WorldCommand.StageRegisters stage: {
                    // The operator form is decided here from the stamped principal, never from the sender's flag alone.
                    var refusal = ((stage.Operator && !Host.GrantTable.IsOperator(principal: stage.Principal))
                        ? $"{stage.Principal.Describe()} is not an operator"
                        : ((stage.Tick != Host.NextInputTick)
                            ? $"tick {stage.Tick} is not next tick {Host.NextInputTick}"
                            : null));

                    if ((refusal is null) && !body.TryStageRegisters(
                        tick: stage.Tick,
                        values: stage.Values,
                        operatorWrite: stage.Operator,
                        requirePlayerWritable: !stage.Operator,
                        writer: (stage.Operator ? WorldBody.OperatorWriter : stage.Principal.Describe()),
                        reason: out var stageRefusal
                    )) {
                        refusal = stageRefusal;
                    }
                    if ((refusal is not null) && Host.Output.HasNarrationSink) {
                        var verb = (stage.Operator ? "body.register" : "body.state-load");

                        Host.Output.Narrate(channel: $"{verb} refused", text: $"[{verb} refused: {refusal}]");
                    }

                    break;
                }
        }
    }
    /// <summary>Applies a live window-composition override synchronously (the <c>view.override layout</c>/<c>view.override camera</c>
    /// path). Checks <see cref="WorldCapability.Control"/> over
    /// <see cref="GrantSubject.Composition"/>; on accept pushes it to the client composer, on denial prints a loud line
    /// and changes nothing. Never durable — no document, no journal.</summary>
    /// <param name="composition">The composition override.</param>
    /// <param name="principal">The acting identity the override is checked against.</param>
    /// <param name="connectionId">The submitting envelope's connection id (see <see cref="WorldEditEcho.ConnectionId"/>);
    /// defaults to the local connection for a direct caller with no originating envelope.</param>
    /// <param name="correlationId">The submitting envelope's correlation id; defaults to none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="composition"/> is <see langword="null"/>.</exception>
    internal WorldSubmissionResult ApplyComposition(WorldComposition composition, Principal principal, int connectionId = SubmissionEnvelope.LocalConnectionId, long correlationId = 0) {
        ArgumentNullException.ThrowIfNull(argument: composition);

        if (Host.GrantTable.Allows(
            principal: principal,
            capability: WorldCapability.Control,
            subject: GrantSubject.Composition
        ) is { IsAllowed: false } verdict) {
            var denial = verdict.DescribeRefusal(
                actor: principal,
                dropped: $"{composition.GetType().Name} dropped",
                subject: "composition",
                verb: "control"
            );

            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.grant denied", text: $"[world.grant denied: {denial}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: denial,
                Rejected: true,
                Kind: WorldEditEchoKind.GrantTable,
                Denied: true,
                ConnectionId: connectionId,
                CorrelationId: correlationId
            ));

            return new WorldSubmissionResult.Refusal(
                Code: "world.grant.denied",
                Detail: denial
            );
        }

        Host.Output.DeliverComposition(composition: composition);

        return WorldSubmissionResult.Ack.Instance;
    }
    /// <summary>Validates and applies one subject-bearing target-register write.</summary>
    internal bool ApplyDesignation(WorldDesignation designation, Principal principal, int connectionId = SubmissionEnvelope.LocalConnectionId, long correlationId = 0) {
        return ApplyDesignationCore(
            connectionId: connectionId,
            correlationId: correlationId,
            designation: designation,
            knownSubject: false,
            principal: principal
        );
    }
    /// <summary>Applies one screen op synchronously, under the ordinary Control-authority gate — the public entry
    /// point <see cref="WorldReplaySnapshot.Drive"/> re-applies a recorded <see cref="WorldReplayEntry.ScreenOp"/>
    /// through (mirroring <see cref="ApplyCommand"/>/<see cref="WorldGrants.ApplyGrant"/>/<see cref="WorldGrants.ApplyRevoke"/>'s own re-drive shape:
    /// a live screen op never buffers, so a replayed one does not either).</summary>
    /// <param name="op">The screen op.</param>
    /// <param name="principal">The acting identity the op is checked against.</param>
    internal void ApplyScreenOp(WorldScreenOp op, Principal principal) =>
        _ = TryApplyScreenOp(
            connectionId: SubmissionEnvelope.LocalConnectionId,
            correlationId: 0,
            op: op,
            principal: principal
        );
    /// <summary>Attaches the mounted addon host this server pumps at the three pinned points of <see cref="WorldServer.Step"/>,
    /// mirroring <c>LoopbackTransport.Bind</c>'s one-shot wiring. Called once the host's guests have mounted, so the
    /// server never observes a half-built host. Also re-sizes the per-tick contention tracking to cover the addon
    /// writers that now exist beside the seat lanes.</summary>
    /// <param name="runtime">The mounted host.</param>
    /// <param name="preparedFrom">What the preparation that mounted the host read of the live document
    /// (<see cref="WorldDocumentReads"/>), which the next install judges the host by; <see langword="null"/> when the
    /// caller did not record it. A host that takes the place of one already attached (a decorator over the mounted
    /// host, or the same host attached again after its factory attached it) is the same mount, so the inputs recorded
    /// for the attached one stand; a first attach with none recorded prepares the host at the next install. A pending
    /// checkpoint the attach restores the host from records its own.</param>
    /// <exception cref="ArgumentNullException"><paramref name="runtime"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A tick-pumped host does not implement recomputed contributions.</exception>
    internal void AttachAddons(IWorldAddonHost runtime, WorldDocumentInputs? preparedFrom = null) {
        ArgumentNullException.ThrowIfNull(argument: runtime);
        if (runtime.ReplayPolicy != WorldExtensionReplayPolicy.Recomputed) {
            throw new InvalidOperationException(message: "Tick-pumped addon hosts must implement Recomputed contributions; use WorldRecordedExtension for recorded providers.");
        }

        var restoresCheckpoint = Host.Persistence.HasPendingAddonCheckpoint;
        var restoring = WorldDocumentReads.Begin();
        WorldDocumentInputs restored;

        try {
            Host.Persistence.RestoreAttachedAddons(host: runtime);
        } finally {
            restored = restoring.End();
        }
        m_addonInputs = (restoresCheckpoint ? restored : (preparedFrom ?? ((Host.Addons is not null) ? m_addonInputs : null)));
        Host.AdoptAddonHost(runtime: runtime);

        StageAddonContentionArrays(
            mountedCount: runtime.MountedCount,
            entity: out var entity,
            principal: out var principal,
            collided: out var collided
        );

        if (entity is not null) {
            Host.AdoptContentionArrays(
                collided: collided!,
                entity: entity,
                principal: principal!
            );
        }
    }

    // Pre-sizes the per-tick addon contention tracking against a plan's own MountedCount (or, at boot/AttachAddons,
    // the runtime's already-committed count) — called BEFORE the addon plan's own Commit, so the caller can adopt
    // the new arrays by reference in the same breath as the plan itself publishes, with no allocation at that
    // instant. Two lanes per mounted guest beside the seats: an addon holds Drive over as many bodies as it was
    // granted, so this is a sized BOUND on how many distinct entities one tick's contention tracking follows, never
    // a limit on how many a guest may drive. Past it, ReportContention's defensive length check stops recording new
    // entities and contention reporting saturates. Every array stays null when the capacity did not move, so an
    // addon-affecting mutation that leaves MountedCount unchanged allocates nothing here either.
    private void StageAddonContentionArrays(int mountedCount, out int[]? entity, out Principal[]? principal, out bool[]? collided) {
        var capacity = (Host.Population.LocalSeatCount + (mountedCount * 2));

        if (capacity == Host.TickWrittenEntity.Length) {
            entity = null;
            principal = null;
            collided = null;

            return;
        }

        entity = new int[capacity];
        principal = new Principal[capacity];
        collided = new bool[capacity];
    }

    // The tape's one mutation ingress: a submission (local, a forwarded traveller's, an admitted peer's) and a federated
    // import's adoption, each captured with the actor that stamped it (WorldServer.MutationTap). The outcome is threaded
    // through the buffered op itself, so only a taped mutation reports one: a guest's decoded act and a rule's generate
    // effect call EnqueueMutation directly and re-derive in a drive.
    internal void EnqueueTapedMutation(WorldMutation mutation, Principal actor, int connectionId = SubmissionEnvelope.LocalConnectionId, long correlationId = 0, WorldMutationBinding? binding = null, Action<WorldSubmissionResult>? completion = null) {
        Host.MutationTap?.Invoke(
            arg1: mutation,
            arg2: actor
        );
        EnqueueMutation(
            mutation: mutation,
            connectionId: connectionId,
            correlationId: correlationId,
            binding: binding,
            completion: completion,
            outcomeObserved: ((Host.MutationOutcomeTap is { } outcomeTap)
            ? (applied => outcomeTap(
                arg1: mutation,
                arg2: applied
            ))
            : null)
        );
    }
    /// <summary>Buffers one live world mutation for the next <see cref="WorldServer.Step"/> (drained before intents). Retains the
    /// submitting envelope's connection/correlation identity so the eventual accept/reject <see cref="WorldEditEcho"/>
    /// routes back to the submitter (see <see cref="WorldEditEcho.ConnectionId"/>) — a deferred op's echo fires later
    /// than its submission, so that identity must travel with the buffered entry rather than being read live.</summary>
    /// <param name="mutation">The mutation to apply.</param>
    /// <param name="connectionId">The submitting envelope's connection id.</param>
    /// <param name="correlationId">The submitting envelope's correlation id.</param>
    /// <param name="sourceAddonInstanceId">The mounted addon instance token this mutation was decoded from, or
    /// <c>-1</c> for a console/client submission (the addon mutation seam's completion field — see
    /// <see cref="WorldPendingOp.Mutate"/>).</param>
    /// <param name="actOrdinal">The addon's own output-batch ordinal this mutation answers, when
    /// <paramref name="sourceAddonInstanceId"/> is not <c>-1</c>.</param>
    /// <param name="outcomeObserved">Invoked once, with whether this exact mutation applied, the moment
    /// <see cref="WorldServer.Step"/> drains and applies it — <see langword="null"/> for every caller but
    /// <see cref="ApplyEnvelope"/>'s own dispatch (see <see cref="WorldServer.MutationOutcomeTap"/>).</param>
    /// <param name="binding">The canonical operation binding for a wire mutation, or <see langword="null"/> for
    /// internal mutation producers.</param>
    /// <param name="completion">The deferred typed completion for a wire mutation, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mutation"/> is <see langword="null"/>.</exception>
    internal void EnqueueMutation(WorldMutation mutation, int connectionId = SubmissionEnvelope.LocalConnectionId, long correlationId = 0, long sourceAddonInstanceId = -1L, ushort actOrdinal = 0, Action<bool>? outcomeObserved = null, WorldMutationBinding? binding = null, Action<WorldSubmissionResult>? completion = null) {
        ArgumentNullException.ThrowIfNull(argument: mutation);

        m_pending.Enqueue(item: new WorldPendingOp.Mutate(
            ActOrdinal: actOrdinal,
            Binding: binding,
            Completion: completion,
            ConnectionId: connectionId,
            CorrelationId: correlationId,
            Mutation: mutation,
            OutcomeObserved: outcomeObserved,
            SourceAddonInstanceId: sourceAddonInstanceId
        ));
    }
    internal static WorldDefinition RestorePreferFolderDefaultMachines(WorldDefinition candidate, WorldDefinition next) {
        if ((next.Machines.Count == 0) || !next.Machines.Any(predicate: static machine => machine.PreferFolderDefault)) {
            return candidate;
        }

        List<WorldMachine>? updated = null;
        var machines = candidate.Machines;

        for (var i = 0; (i < machines.Count); i++) {
            var current = machines[i];
            var authored = next.Machines.FirstOrDefault(predicate: row => (row.PreferFolderDefault && string.Equals(a: row.Name, b: current.Name, comparisonType: StringComparison.Ordinal)));

            if ((authored is null) || MachineRowsEqual(left: current, right: authored)) {
                continue;
            }

            updated ??= [.. machines];
            updated[i] = authored;
        }

        return ((updated is null) ? candidate : (candidate with { MachinesRaw = updated }));
    }

    private static bool MachineRowsEqual(WorldMachine left, WorldMachine right) =>
        (ReferenceEquals(objA: left, objB: right) || (
            string.Equals(a: left.Name, b: right.Name, comparisonType: StringComparison.Ordinal) &&
            string.Equals(a: left.Engine, b: right.Engine, comparisonType: StringComparison.Ordinal) &&
            System.Text.Json.JsonElement.DeepEquals(element1: left.Configuration, element2: right.Configuration) &&
            (left.Running == right.Running) &&
            NullableSequenceEqual(left: left.Memory, right: right.Memory) &&
            Equals(objA: left.Cable, objB: right.Cable) &&
            NullableSequenceEqual(left: left.ContentFolders, right: right.ContentFolders) &&
            (left.PreferFolderDefault == right.PreferFolderDefault) &&
            Equals(objA: left.RunsWhen, objB: right.RunsWhen) &&
            Equals(objA: left.ContentBy, objB: right.ContentBy) &&
            Equals(objA: left.Attention, objB: right.Attention) &&
            (left.Remote == right.Remote)
        ));
    private static bool NullableSequenceEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        (ReferenceEquals(objA: left, objB: right) || (
            (left is not null) &&
            (right is not null) &&
            left.SequenceEqual(second: right)
        ));
}
