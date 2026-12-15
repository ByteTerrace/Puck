using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldDocument {
    // Installs a reload whose candidate changes nothing, only state values, or only what presentation reads, keeping the
    // arena, every compiled product, the solid field, the population and the authority as they stand. The source revision
    // moves to the next one and the accepted patch enters the undo journal. The candidate
    // was validated off the tick as its kind needs when its preparation still stands; otherwise it is validated here.
    private bool ApplyReloadEdit(WorldRebuildRequest request, Principal principal, int connectionId, long correlationId, string verb, WorldInstallKind kind, string changed,
        WorldDefinition candidate, WorldDefinition next, string contentHash, IReadOnlyList<string> conflicts, WorldReloadPreparation? prepared, byte[]? journalPatch, int requestBytes,
        WorldDefinitionAdmission? admission = null) {
        var current = ((prepared is not null) && ReferenceEquals(objA: prepared.Candidate, objB: candidate));
        var rows = (current ? prepared!.Rows : null);
        WorldDocumentInputs? machineInputs = null;
        IWorldMachinePreparedPlan? machinePlan = null;

        if (rows is null) { _ = ReloadInstallKindOf(candidate: candidate, live: m_definition, rows: out rows); }
        // The candidate is validated once, as the change it is, before anything is prepared from it: off the tick when
        // its preparation still stands, otherwise here. Every step below reads that verdict instead of judging the
        // candidate again.
        if (!(current && prepared!.Validated) && !TryValidateEdit(candidate: candidate, kind: kind, previous: m_definition, reason: out var invalid, rows: rows)) {
            RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: invalid, verb: verb);
            return false;
        }

        try {
            if (candidate.Machines.Any(predicate: static machine => machine.PreferFolderDefault)) {
                var machineAdmitted = (((admission is not null) && admission.AppliesTo(definition: candidate, machines: Host.Machines.ValidationCatalog))
                    ? admission
                    : null);
                var hosted = (machineAdmitted?.Definition ?? candidate);

                if (!TryPrepareMachines(
                    admission: machineAdmitted,
                    candidate: hosted,
                    current: m_definition,
                    inputs: out var preparedMachineInputs,
                    plan: out machinePlan,
                    reason: out var machineReason,
                    reload: true,
                    validated: true
                )) {
                    RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: $"screen machine {(machineReason ?? "preparation refused")}", verb: verb);
                    return false;
                }
                machineInputs = preparedMachineInputs;
            }

            if (!TryInstallEdit(candidate: candidate, detail: out var detail, kind: kind, principal: principal, reason: out var reason,
                rows: rows, validated: true)) {
                RejectRebuild(connectionId: connectionId, correlationId: correlationId, reason: reason, verb: verb);
                return false;
            }

            if (machinePlan is not null) {
                if (CommitPreparedMachines(inputs: machineInputs, plan: machinePlan)) {
                    Host.MachineTape.EndEpoch();
                }
            }

            var history = AcceptReload(request, principal, next, contentHash, journalPatch);
            var message = $"{verb} applied — {history}{detail}{changed}{DescribeConflicts(conflicts: conflicts)}{DescribeDelta(request: request, requestBytes: requestBytes)}";

            if (Host.Output.HasNarrationSink) {
                Host.Output.Narrate(channel: "world.definition", text: $"[world.definition: {message}]");
            }
            Host.EchoTap?.Invoke(obj: new WorldEditEcho(
                Message: message,
                Rejected: false,
                Kind: WorldEditEchoKind.Rebuild,
                ConnectionId: connectionId,
                CorrelationId: correlationId,
                RebuildOrigin: request.Origin
            ));
            return true;
        } finally {
            if (machinePlan is not null) {
                Host.Machines.Finish(plan: machinePlan);
            }
        }
    }
    private bool CommitPreparedMachines(IWorldMachinePreparedPlan plan, WorldDocumentInputs? inputs) {
        var beforeNames = Host.Machines.InstanceNames.ToArray();
        var before = new (string Name, ulong Generation, bool Running, string Content)[beforeNames.Length];

        for (var i = 0; (i < beforeNames.Length); i++) {
            var name = beforeNames[i];
            var state = Host.Machines.InstanceState(name: name);

            before[i] = (
                Name: name,
                Generation: (state?.Generation ?? 0UL),
                Running: (state?.Running ?? false),
                Content: (state?.Content ?? string.Empty)
            );
        }

        Host.Machines.Commit(plan: plan);
        AdoptProductInputs(addons: null, envelope: null, machines: inputs);

        var afterNames = Host.Machines.InstanceNames.ToArray();

        if (afterNames.Length != before.Length) {
            return true;
        }

        for (var i = 0; (i < before.Length); i++) {
            var after = Host.Machines.InstanceState(name: before[i].Name);

            if (
                (after is not { } current) ||
                (current.Generation != before[i].Generation) ||
                (current.Running != before[i].Running) ||
                !string.Equals(a: current.Content, b: before[i].Content, comparisonType: StringComparison.Ordinal)
            ) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Installs a candidate that changes nothing, only state values, or only what presentation reads
    /// (<see cref="ReloadInstallKindOf"/>) over the live document, keeping the arena, every compiled product but the
    /// render envelope's fit, the solid field, the population and the authority as they stand: the one narrow install a
    /// reload and an undo share.</summary>
    /// <param name="kind">The candidate's install kind against the live document; never
    /// <see cref="WorldInstallKind.Full"/>.</param>
    /// <param name="candidate">The candidate, holding the live document's own instance of every member and row it leaves
    /// equal.</param>
    /// <param name="rows">The state rows a value install loads, or <see langword="null"/> to name them from the
    /// candidate.</param>
    /// <param name="validated">Whether the candidate was already validated as its kind needs.</param>
    /// <param name="principal">The principal the install's authority is prepared for.</param>
    /// <param name="detail">What the install did, for its verdict.</param>
    /// <param name="reason">The refusal, or empty.</param>
    /// <returns>Whether the candidate installed; nothing changes on a refusal.</returns>
    internal bool TryInstallEdit(WorldInstallKind kind, WorldDefinition candidate, IReadOnlyList<string>? rows, bool validated, Principal principal, out string detail, out string reason) {
        var previous = m_definition;

        detail = string.Empty;
        reason = string.Empty;
        if (kind == WorldInstallKind.Nothing) {
            if (!ReferenceEquals(objA: candidate.MachinesRaw, objB: previous.MachinesRaw)) {
                AdoptDefinition(definition: previous with { MachinesRaw = candidate.MachinesRaw });
            }
            detail = ", nothing the session holds changed";
            return true;
        }
        if (rows is null) { _ = ReloadInstallKindOf(candidate: candidate, live: previous, rows: out rows); }
        if (!validated && !TryValidateEdit(candidate: candidate, kind: kind, previous: previous, reason: out reason, rows: rows)) {
            return false;
        }

        WorldDocumentInputs? envelopeInputs = null;
        var plan = ((kind == WorldInstallKind.Presentation) ? PlanProducts(previous: previous, candidate: candidate).ForPresentation() : (WorldProductPlan?)null);

        if (plan is { Envelope.IsEmpty: false }) {
            if (!TryFitEnvelope(candidate: candidate, inputs: out var fitted, reason: out reason)) { return false; }
            envelopeInputs = fitted;
        }
        if ((kind == WorldInstallKind.Value) && !Host.Arena.TryValidateLoad(rows: Host.ReplacedRows(definition: candidate, previous: previous), reason: out var loadReason)) {
            reason = $"the state section does not load into the arena: {loadReason}";
            return false;
        }
        if (!Host.GrantTable.TryPrepareDocument(actor: principal, candidate: candidate, current: previous, grantsWrite: false, prepared: out var authority, reason: out reason)) {
            return false;
        }

        authority!.Install();
        if (kind == WorldInstallKind.Value) {
            InstallRuntimeStateValue(definition: candidate, rows: rows);
            detail = $", state rows re-seeded {rows.Count}, state kept";
        } else if (kind == WorldInstallKind.ReconnectGrace) {
            Host.Population.AdoptReconnectGrace(candidate);
            InstallRows(candidate);
            detail = ", reconnect grace updated, state kept";
        } else {
            InstallPresentation(definition: candidate);
            AdoptProductInputs(addons: null, envelope: envelopeInputs, machines: null);
            NarrateProducts(plan: plan!.Value, population: false);
            detail = ", presentation install, state kept";
        }
        authority.Reauthorize();
        return true;
    }

    // Validates a narrow install's candidate as the change it makes to `previous`: the touched state rows of a value
    // install, otherwise the partition units the change reaches, against the machine catalog the machine host prepares
    // against. While `previous` is the admitted live document the verdict is the whole document's
    // (WorldDefinitionValidator.TryValidateChange), so nothing prepared from the candidate validates it again.
    private bool TryValidateEdit(WorldInstallKind kind, WorldDefinition candidate, WorldDefinition previous, IReadOnlyList<string> rows, out string reason) =>
        kind switch {
            WorldInstallKind.Value => WorldDefinitionValidator.TryValidateTouchedStateRows(definition: candidate, reason: out reason, rowNames: rows),
            WorldInstallKind.ReconnectGrace => WorldDefinitionValidator.TryValidateReconnectGrace(candidate.Population.ReconnectGraceSeconds, out reason),
            _ => WorldDefinitionValidator.TryValidateChange(after: candidate, before: previous, compilation: out _, machines: Host.Machines.ValidationCatalog, reason: out reason),
        };
    private string AcceptReload(WorldRebuildRequest request, Principal principal, WorldDefinition next, string contentHash, byte[]? patch, WorldDrawPositions? drawPositions = null) {
        m_revision = new WorldSourceRevision(ContentHash: contentHash, Definition: next);
        if (request.Origin is WorldRebuildOrigin.Store) {
            // A deployment changes the hosted release's base. A save by the local author changes the session.
            AdoptBase(definition: m_definition, origin: new WorldBaseOrigin(Kind: WorldBaseOriginKind.Reload, Source: request.Origin));
            m_journal = [];
            return $"base is {m_baseOrigin}, journal cleared";
        }
        if (patch is { Length: > 2 }) {
            var time = Host.DeliveryTime;

            AppendJournal(entry: new WorldJournalEntry(time.Tick, time.EngineTick, patch, drawPositions, author: principal));
        }
        return $"journal entries={m_journal.Count}";
    }

    // The parts of the document a reload changed, for its verdict.
    internal static string DescribeChanged(WorldDocumentInputs changed) => (changed.IsEmpty ? string.Empty : (", changed " + changed));

    // The delta a reload carried and, when its preparation measured it, the request's wire size, for its verdict.
    private static string DescribeDelta(WorldRebuildRequest request, int requestBytes) => ((request.Delta is not { } delta)
        ? string.Empty
        : ((requestBytes == 0)
            ? $", delta={delta.Patch.Length} bytes"
            : $", delta={delta.Patch.Length} bytes payload={requestBytes} bytes"));
    // The rows and values a reload's source won from the session's own edits, for its verdict.
    private static string DescribeConflicts(IReadOnlyList<string> conflicts) => DescribeList(items: conflicts, lead: ", the source won over the session's edits at ");
    private static string DescribeList(IReadOnlyList<string> items, string lead) => ((items.Count == 0) ? string.Empty : (lead + string.Join(separator: ", ", values: items)));
}
