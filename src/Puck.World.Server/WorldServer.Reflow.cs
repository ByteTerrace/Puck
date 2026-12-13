using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldServer {
    /// <summary>Previews a bounded local rearrangement of one deal template. Pinned children and external
    /// occupation and clearance volumes remain fixed. Existing positions are tried first, then nearby distribution offsets.
    /// The first feasible arrangement is returned; this does not claim a globally optimal packing.</summary>
    /// <param name="templateId">The template declaring a reflow policy.</param>
    /// <param name="principal">The actor who will submit the proposal.</param>
    /// <param name="proposal">Detached edits and price, on success.</param>
    /// <param name="reason">Named failure, without any mutation or payment.</param>
    /// <returns>Whether a layout and exact payment candidate was found within the authored work budget.
    /// Installation still validates current document and capacity constraints.</returns>
    public bool TryPreviewReflow(string templateId, Principal principal, out WorldPlacementProposal? proposal, out string reason) {
        return TryPreviewReflow(
            new WorldPlacementReflowRequest(TemplateId: templateId),
            principal,
            out proposal,
            out reason
        );
    }
    /// <summary>Previews a bounded placement edit and neighbor rearrangement as one guarded batch.</summary>
    public bool TryPreviewReflow(WorldPlacementReflowRequest request, Principal principal, out WorldPlacementProposal? proposal, out string reason) {
        if (request is null) { proposal = null; reason = "a reflow request is required"; return false; }
        if (!TryCaptureReflow(
            definition: out var definition,
            principal: principal,
            reason: out reason,
            request: request,
            tick: out var tick
        )) { proposal = null; return false; }
        var result = BuildReflowPreview(
            definition: definition!,
            principal: principal,
            request: request,
            tick: tick
        );

        proposal = result.Proposal;
        reason = result.Reason;
        return (proposal is not null);
    }

    private int m_reflowBusy;

    /// <summary>Starts one bounded background preview per server, a <see cref="Puck.Abstractions.Jobs.JobClass.Lighting"/> job
    /// on the server's pool (<see cref="Jobs"/>). The immutable document is captured under a short authority lock; search
    /// and composition run in the job, outside it. Busy requests do not enqueue more work.</summary>
    /// <param name="templateId">The template declaring reflow.</param>
    /// <param name="principal">The requesting actor, metered through normal mutation admission.</param>
    /// <param name="pending">The detached proposal or named refusal, when work completes; canceled when the pool
    /// settles before the job runs.</param>
    /// <param name="reason">An immediate admission or busy refusal.</param>
    /// <returns>Whether the job was submitted.</returns>
    public bool TryStartReflowPreview(string templateId, Principal principal,
        out Task<(WorldPlacementProposal? Proposal, string Reason)>? pending, out string reason) {
        pending = null;
        return TryStartReflowPreview(
            new WorldPlacementReflowRequest(TemplateId: templateId),
            principal,
            out pending,
            out reason
        );
    }
    /// <summary>Starts a background preview for a bounded placement request.</summary>
    public bool TryStartReflowPreview(WorldPlacementReflowRequest request, Principal principal,
        out Task<(WorldPlacementProposal? Proposal, string Reason)>? pending, out string reason) {
        pending = null;
        if (request is null) { reason = "a reflow request is required"; return false; }
        if (!TryCaptureReflow(
            definition: out var definition,
            principal: principal,
            reason: out reason,
            request: request,
            tick: out var tick
        )) { return false; }
        try {
            // A Lighting job on the server's pool (the process's offline pool for a server given none): the preview is
            // behind every bake, and its search is bounded by the authored work budget, so it runs as one unit.
            var job = (Jobs ?? Puck.Hosting.Jobs.JobPool.Offline).Run(jobClass: Puck.Abstractions.Jobs.JobClass.Lighting, work: _ => BuildReflowPreview(
                definition: definition!,
                principal: principal,
                request: request,
                tick: tick
            ));

            // A preview the pool cancels before it runs (its settlement at shutdown) never reaches the release in
            // BuildReflowPreview, so its cancellation releases the gate.
            _ = job.Outcome.ContinueWith(
                cancellationToken: CancellationToken.None,
                continuationAction: static (_, state) => Volatile.Write(location: ref ((WorldServer)state!).m_reflowBusy, value: 0),
                continuationOptions: TaskContinuationOptions.OnlyOnCanceled,
                scheduler: TaskScheduler.Default,
                state: this
            );
            pending = job.Outcome;
            return true;
        } catch {
            // The submission can fail before the job owns the release. The capture acquired the gate, so release it
            // here and preserve the exception for the caller instead of leaving every future preview permanently busy.
            Volatile.Write(
                location: ref m_reflowBusy,
                value: 0
            );
            throw;
        }
    }

    private bool TryCaptureReflow(WorldPlacementReflowRequest request, Principal principal, out WorldDefinition? definition, out ulong tick, out string reason) {
        definition = null;
        tick = 0;
        reason = "another reflow preview is running";
        if (Interlocked.CompareExchange(
            comparand: 0,
            location1: ref m_reflowBusy,
            value: 1
        ) != 0) { return false; }
        try {
            var captured = ExecuteAuthorityOperation(operation: () => {
                if (
                    (principal.Kind == PrincipalKind.Session) &&
                    !AllowsSessionQuery(session: principal, query: new WorldQuery.ReflowPreview(Request: request))
                ) {
                    return (Definition: ((WorldDefinition?)null), Tick: 0UL, Reason: WorldSessionObservation.QueryRefusal);
                }
                var disclosed = ReadView(principal).Definition;
                var template = ReflowTemplate(
                    definition: disclosed,
                    request: request
                );

                if (template?.Deal?.Reflow is null) { return (Definition: ((WorldDefinition?)null), Tick: 0UL, Reason: "the template declares no reflow policy"); }
                if (!m_document.TryAdmitCompleteMutation(
                    new WorldMutation.UpsertPlacement(
                        Placement: template,
                        Principal: principal
                    ),
                    preMetered: false,
                    out var admission
                )) {
                    return (Definition: ((WorldDefinition?)null), Tick: 0UL, Reason: admission.Describe());
                }
                return (Definition: ((WorldDefinition?)disclosed), Tick: m_tick.CompletedTick, Reason: string.Empty);
            });

            definition = captured.Definition;
            tick = captured.Tick;
            reason = captured.Reason;
            if (definition is not null) { return true; }
            Volatile.Write(
                location: ref m_reflowBusy,
                value: 0
            );
            return false;
        } catch {
            // Capture runs before a worker exists, so its exception path owns the gate. Do not turn an
            // authority or admission failure into a successful-looking preview or strand the gate.
            Volatile.Write(
                location: ref m_reflowBusy,
                value: 0
            );
            throw;
        }
    }
    private (WorldPlacementProposal? Proposal, string Reason) BuildReflowPreview(WorldDefinition definition, ulong tick, WorldPlacementReflowRequest request, Principal principal) {
        try {
            TryBuildReflowPreview(
                definition: definition,
                principal: principal,
                proposal: out var proposal,
                reason: out var reason,
                request: request,
                tick: tick
            );
            return (proposal, reason);
        } catch (OverflowException) {
            return (null, "reflow geometry exceeds the fixed-point range");
        } finally {
            Volatile.Write(
                location: ref m_reflowBusy,
                value: 0
            );
        }
    }
    private bool TryBuildReflowPreview(WorldDefinition definition, ulong tick, WorldPlacementReflowRequest request, Principal principal, out WorldPlacementProposal? proposal, out string reason) {
        proposal = null;
        reason = string.Empty;
        var defaultSelection = (request.PlacementIds is null);

        if (request.PlacementIds is { } requestedIds) {
            if (
                (requestedIds.Count == 0) ||
                requestedIds.Any(predicate: id => string.IsNullOrWhiteSpace(value: id)) ||
                (requestedIds.Distinct(comparer: StringComparer.Ordinal).Count() != requestedIds.Count)
            ) {
                reason = "explicit reflow placement groups must contain distinct named members";
                return false;
            }
            var knownIds = definition.Placements.Select(selector: placement => placement.Id).ToHashSet(comparer: StringComparer.Ordinal);

            if (requestedIds.Any(predicate: id => !knownIds.Contains(item: id))) {
                reason = "explicit reflow placement groups must name existing placements";
                return false;
            }
        }
        var template = ReflowTemplate(
            definition: definition,
            request: request
        );

        if (template?.Deal is not { Reflow: { } policy }) {
            reason = "a reflow request requires a template declaring a reflow policy";
            return false;
        }
        if (
            defaultSelection &&
            (template.Deal.Preserve?.Transform != true)
        ) {
            reason = "dealt-child reflow requires instance-owned transforms";
            return false;
        }
        var children = (defaultSelection
            ? definition.Placements.Where(predicate: p => WorldPlacementDeal.IsChild(
                parent: template,
                placement: p
            ))
            : definition.Placements.Where(predicate: p => request.PlacementIds!.Contains(
                p.Id,
                StringComparer.Ordinal
            )))
            .OrderBy(
            p => p.Id,
            StringComparer.Ordinal
        ).ToArray();

        if (
            (children.Length == 0) ||
            (children.Length > 64) ||
            children.Any(predicate: p => (!HasReflowBounds(placement: p) || (p.Attach is not null) || (p.Inhabit is not null) || (p.Distribution is not null) || (p.Mirror is not null)))
        ) {
            reason = "reflow requires 1..64 static members with occupation or clearance volumes";
            return false;
        }
        if (children.Any(predicate: p => !string.Equals(
            a: p.Parent,
            b: template.Id,
            comparisonType: StringComparison.Ordinal
        ))) {
            reason = "explicit reflow groups must share the template parent frame";
            return false;
        }
        var selectedIds = children.Select(selector: p => p.Id).ToHashSet(comparer: StringComparer.Ordinal);

        if (definition.Placements.Any(predicate: placement => ((placement.Parent is { } parent) && selectedIds.Contains(item: parent)))) {
            reason = "reflow members with child placements require a subtree-aware plan";
            return false;
        }
        var edits = (request.Edits ?? []);

        if (
            edits.Any(predicate: edit => ((edit is null) || !selectedIds.Contains(item: edit.PlacementId))) ||
            (edits.Select(selector: edit => edit.PlacementId).Distinct(comparer: StringComparer.Ordinal).Count() != edits.Count)
        ) {
            reason = "seed edits must name distinct members of the bounded placement group";
            return false;
        }
        var editById = edits.ToDictionary(
            edit => edit.PlacementId,
            StringComparer.Ordinal
        );
        var offsetCount = WorldPlacementDeal.InstanceCount(
            template: template,
            worldSeed: (definition.Generation?.WorldSeed ?? 0UL)
        );
        // Charge the bounded upper estimate before enumerating offsets, sorting, or compiling options.
        var setupWork = (((((long)children.Length) * (offsetCount + 1L)) * (1 + System.Numerics.BitOperations.Log2(value: ((uint)Math.Max(
            val1: offsetCount,
            val2: 1
        ))))) +
            ((children.Sum(selector: child => ((long)(child.Spatial?.Count ?? 0))) + edits.Sum(selector: edit => ((long)(edit.Spatial?.Count ?? 0)))) * (offsetCount + 1L)));

        if (setupWork >= policy.CandidateBudget) { reason = "reflow exhausted its candidate budget preparing the search; no changes were made"; return false; }
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var offsets = WorldPlacementDeal.Offsets(
            template: template,
            worldSeed: worldSeed
        );
        var placementsById = WorldPlacementIndex.ById(placements: definition.Placements);
        var options = new WorldPlacement[children.Length][];

        for (var index = 0; (index < children.Length); index++) {
            var child = children[index];

            if (editById.TryGetValue(
                key: child.Id,
                value: out var edit
            )) {
                if (
                    IsPinned(placement: child) &&
                    ((edit.Position is not null) || (edit.YawDegrees is not null) || (edit.Scale is not null))
                ) {
                    reason = $"pinned spatial member '{child.Id}' cannot receive a transform edit";
                    return false;
                }
                child = child with {
                    Position = (edit.Position ?? child.Position),
                    YawDegrees = (edit.YawDegrees ?? child.YawDegrees),
                    Scale = (edit.Scale ?? child.Scale),
                    Spatial = (edit.Spatial ?? child.Spatial),
                };
            }
            if (!WorldDefinitionValidator.TryValidatePlacementGeometry(
                placement: child,
                reason: out reason
            )) { return false; }
            if (!HasReflowBounds(placement: child)) {
                reason = $"spatial member '{child.Id}' must retain occupation or clearance volumes after edits";
                return false;
            }
            // Candidates are compared and placed in the template's frame; a dealt member stores each as its
            // displacement from its own slot, which reflow never changes.
            var origin = WorldPlacementFrameCompilation.LocalFrame(inheritScale: out _, parent: template, row: child, worldSeed: worldSeed).FixedPosition;
            var member = child;

            options[index] = ((editById.ContainsKey(key: children[index].Id) || IsPinned(placement: child))
                ? [child]
                : [child, .. offsets
                .Where(predicate: offset => (offset != origin))
                .OrderBy(keySelector: offset => (offset - origin).LengthSquared)
                .Select(selector: offset => member with { Position = WorldPlacementFrameCompilation.StoredPosition(localPosition: offset, parent: template, row: member, worldSeed: worldSeed) })]
            );
        }
        var optionVolumes = options
            .Select(selector: optionSet => optionSet.Select(selector: option => WorldSpatialQueryCompilation.CompilePlacement(
            byId: placementsById,
            candidate: option,
            worldSeed: worldSeed
        )).ToArray())
            .ToArray();

        if (optionVolumes.Any(predicate: optionSet => optionSet.Any(predicate: volumes =>
            !volumes.Any(predicate: volume => (volume.Role is WorldPlacementSpatialRole.Occupation or WorldPlacementSpatialRole.Clearance))))) {
            reason = "reflow candidates require resolvable occupation or clearance volumes";
            return false;
        }
        // Query scope is known before blocker discovery. It encloses every original child and every candidate,
        // including an edited seed that moved or shrank, so discovery and the negative dependency share one region.
        var spatialRegion = FixedAabb.Empty;

        foreach (var volumes in optionVolumes.SelectMany(selector: optionsForChild => optionsForChild)
            .Concat(second: children.Select(selector: child => WorldSpatialQueryCompilation.CompilePlacement(
            byId: placementsById,
            candidate: child,
            worldSeed: worldSeed
        )))) {
            foreach (var volume in volumes) {
                spatialRegion = spatialRegion.Enclose(other: volume.Bounds);
            }
        }
        var localRows = WorldDefinitionFingerprint.SpatialRows(
            definition: definition,
            region: spatialRegion
        );
        var localVolumeCount = localRows.Sum(selector: row => ((long)(row.Spatial?.Count ?? 0)));

        setupWork += IndexWork(count: localVolumeCount);
        if (setupWork >= policy.CandidateBudget) { reason = "reflow exhausted its candidate budget preparing local spatial reads; no changes were made"; return false; }
        var before = WorldSpatialQueryCompilation.Compile(placements: localRows, worldSeed: worldSeed);

        if (before.Unsupported.Count > 0) {
            var unsupported = before.Unsupported[0];

            reason = $"spatial participant '{unsupported.PlacementId}' is unsupported for bounded reflow: {unsupported.Reason}";
            return false;
        }
        // Reuse compiled frames and shapes. Only the selected members are replaced by each candidate.
        var fixedVolumes = before.Volumes.Where(predicate: volume => !selectedIds.Contains(item: volume.PlacementId)).ToArray();

        setupWork += IndexWork(count: fixedVolumes.Length);
        if (setupWork >= policy.CandidateBudget) { reason = "reflow exhausted its candidate budget preparing the search; no changes were made"; return false; }
        var spatialIndex = new WorldSpatialQueryIndex(fixedVolumes);
        var selected = new WorldPlacement[children.Length];
        var selectedVolumes = new IReadOnlyList<CompiledSpatialVolume>[children.Length];
        var work = ((int)setupWork);
        CoverageRead[] coverageInputs = [];

        if (
            request.PreserveInfluenceCoverage &&
            !TryPrepareCoverage(
            before,
            optionVolumes.SelectMany(selector: set => set).SelectMany(selector: volumes => volumes),
            spatialRegion,
            ref work,
            policy.CandidateBudget,
            out coverageInputs
        )
        ) {
            reason = "reflow exhausted its candidate budget preparing coverage reads";
            return false;
        }
        var exhausted = false;
        var coverageRejected = false;
        var coverageReason = string.Empty;

        bool Search(int index) {
            if (index == children.Length) {
                // Coverage is part of the leaf acceptance predicate. A collision-free arrangement that moves a
                // provider out of a selected target's authored coverage must backtrack to the next candidate.
                if (!request.PreserveInfluenceCoverage) { return true; }
                if (PreservesInfluenceCoverage(
                    fixedVolumes,
                    selectedVolumes,
                    coverageInputs,
                    ref work,
                    policy.CandidateBudget,
                    out var coverageFailure,
                    out var coverageBudgetExceeded
                )) { return true; }
                if (coverageBudgetExceeded) { exhausted = true; }
                coverageRejected = true;
                coverageReason = coverageFailure;
                return false;
            }
            for (var optionIndex = 0; (optionIndex < options[index].Length); optionIndex++) {
                var option = options[index][optionIndex];

                if (++work > policy.CandidateBudget) { exhausted = true; return false; }
                var volumes = optionVolumes[index][optionIndex];
                var clear = true;

                foreach (var volume in volumes) {
                    var overlaps = spatialIndex.HasBlockingOverlap(
                        candidate: volume,
                        workUnits: out var queryWork
                    );

                    if (queryWork > (policy.CandidateBudget - work)) { exhausted = true; return false; }
                    work += queryWork;
                    if (overlaps) { clear = false; break; }
                }
                for (var previous = 0; (clear && (previous < index)); previous++) {
                    foreach (var left in volumes) {
                        foreach (var right in selectedVolumes[previous]) {
                            if (++work > policy.CandidateBudget) { exhausted = true; return false; }
                            if (WorldSpatialQueryIndex.Conflicts(
                                left: left,
                                right: right
                            )) { clear = false; break; }
                        }
                        if (!clear) { break; }
                    }
                }
                if (!clear) { continue; }
                selected[index] = option;
                selectedVolumes[index] = volumes;
                if (Search(index: (index + 1))) { return true; }
                if (exhausted) { return false; }
            }
            return false;
        }
        if (!Search(index: 0)) {
            reason = (exhausted
                ? "reflow exhausted its candidate budget; no changes were made"
                : (coverageRejected
                    ? coverageReason
                    : "no arrangement satisfies the declared occupation and clearance volumes at the available offsets"
            ));
            return false;
        }
        var mutations = new List<WorldMutation>();

        for (var index = 0; (index < children.Length); index++) {
            if (children[index] != selected[index]) {
                mutations.Add(item: new WorldMutation.UpsertPlacement(
                principal,
                selected[index]
            ));
            }
        }
        var moved = mutations.Count;

        if (moved == 0) { reason = "the current layout already satisfies its occupation and clearance contracts"; return false; }
        long cost;
        WorldStateExpectation[]? expectedCells = null;

        try { cost = checked((policy.CostPerMove * moved)); } catch (OverflowException) { reason = "reflow price exceeds the Int range"; return false; }
        if (cost > 0) {
            if (
                (policy.CostRow is { } payerRow) &&
                (principal != Principal.World) &&
                !ExecuteAuthorityOperation(operation: () => ((bool)m_grants.Allows(
                principal,
                WorldCapability.Observe,
                GrantSubject.State(name: payerRow)
            )))
            ) {
                reason = "the payer state row is not observable by this principal";
                return false;
            }
            if (
                (policy.CostRow is not { } row) ||
                !WorldStateReader.TryRead(
                definition,
                row,
                policy.CostKey,
                tick,
                CompletedEngineTicks,
                out var payer,
                out var value,
                out _,
                arena: m_arena
            ) ||
                (payer.Kind != CellKind.Int) ||
                (value is not { } available) ||
                (available < cost)
            ) {
                reason = "the authored payer cannot cover the reflow price";
                return false;
            }
            mutations.Add(item: new WorldMutation.UpsertStateCell(
                principal,
                row,
                (policy.CostKey ?? WorldStateRow.SlotKey.Value),
                -cost,
                WorldDocumentWriteKind.Add
            ));
            expectedCells = [new WorldStateExpectation(
                    row,
                    policy.CostKey,
                    cost,
                    ExpressionOp.GreaterOrEqual,
                    -cost,
                    CellKind.Int
                )];
        }
        // The guard region remains local: distant placements do not tax this proposal, while the census' negative
        // space catches a new, moved, or enlarged obstacle entering it at commit.
        var spatialRead = new WorldSpatialReadDependency(
            spatialRegion.Minimum.X.Value,
            spatialRegion.Minimum.Z.Value,
            spatialRegion.Maximum.X.Value,
            spatialRegion.Maximum.Z.Value,
            WorldDefinitionFingerprint.ComputeSpatial(
                definition: definition,
                region: spatialRegion
            ),
            spatialRegion.Minimum.Y.Value,
            spatialRegion.Maximum.Y.Value
        );
        var dependencies = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var placement in localRows.Append(element: template)) {
            WorldDefinitionFingerprint.CollectPlacementStateInputs(placement: placement, rows: dependencies);
        }
        var stateRows = dependencies.Order(comparer: StringComparer.Ordinal).ToArray();
        var placementIds = localRows.Append(element: template)
            .Select(selector: placement => placement.Id)
            .Distinct(comparer: StringComparer.Ordinal)
            .Order(comparer: StringComparer.Ordinal)
            .ToArray();
        var expectedInputs = new WorldDefinitionReadDependency(
            placementIds,
            stateRows,
            WorldDefinitionFingerprint.ComputeInputs(
                definition: definition,
                placementIds: placementIds,
                stateRows: stateRows
            )
        );
        // Explicit input rows protect source membership, policy, bound participants, and referenced state. The
        // bounded spatial read separately catches a new, moved, or enlarged obstacle entering this local region.
        var batch = new WorldMutation.Batch(
            principal,
            mutations.ToArray(),
            ExpectedInputs: expectedInputs,
            ExpectedCells: expectedCells,
            ExpectedSpatialReads: [spatialRead]
        );
        var admission = ExecuteAuthorityOperation(operation: () => (m_document.TryAdmitCompleteMutation(
            batch,
            preMetered: true,
            out var verdict
        )
            ? string.Empty
            : verdict.Describe()));

        if (admission.Length != 0) { reason = admission; return false; }
        // Pure preflight checks exact payment, including trait clamps. Installation owns full document, render
        // envelope and authority validation against the then-current world; none runs on this worker's snapshot.
        if (!WorldDocument.TryCompose(
            definition,
            batch,
            tick,
            CompletedEngineTicks,
            InstanceIdentity,
            out _,
            out reason,
            out _,
            refusalCode: out _, authority: GrantTable
        )) { return false; }
        proposal = new WorldPlacementProposal(
            Candidates: work,
            Cost: cost,
            Moved: moved,
            Mutation: batch
        ) {
            AffectedIds = [.. children.Select(selector: child => child.Id)],
            Constraints = [$"members<=64", $"candidates<={policy.CandidateBudget}", (request.PreserveInfluenceCoverage
            ? "coverage cannot lose providers"
            : "coverage may change")],
        };
        return true;
    }
    private static bool HasReflowBounds(WorldPlacement placement) =>
        (placement.Spatial?.Any(predicate: volume => (volume?.Role is WorldPlacementSpatialRole.Occupation or WorldPlacementSpatialRole.Clearance)) == true);
    private static bool IsPinned(WorldPlacement placement) =>
        (placement.Spatial?.Any(predicate: volume => (volume?.Pinned == true)) == true);
    private static WorldPlacement? ReflowTemplate(WorldDefinition definition, WorldPlacementReflowRequest request) {
        var templateId = (request.TemplateId ?? ((request.PlacementIds is { Count: > 0 })
            ? definition.Placements.FirstOrDefault(predicate: placement => request.PlacementIds.Contains(
                placement.Id,
                StringComparer.Ordinal
            ))?.Parent
            : null));

        return ((templateId is null)
            ? null
            : WorldDefinitionRows.FindPlacement(
                id: templateId,
                placements: definition.Placements
            )
        );
    }
    // The BVH's recursive sort has n log²(n) construction work. Charge its conservative estimate up front.
    private static long IndexWork(long count) {
        var levels = (1 + System.Numerics.BitOperations.Log2(value: ((ulong)Math.Max(
            val1: count,
            val2: 1
        ))));

        return ((count * levels) * levels);
    }

    private readonly record struct CoverageRead(string PlacementId, string Channel, int Minimum);

    private static bool TryPrepareCoverage(WorldSpatialQueryIndex before, IEnumerable<CompiledSpatialVolume> candidates,
        FixedAabb region, ref int work, int budget, out CoverageRead[] reads) {
        reads = [];
        var channels = before.Volumes.Concat(second: candidates)
            .Where(predicate: volume => (volume.Role == WorldPlacementSpatialRole.Influence))
            .Select(selector: volume => volume.Channel!).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal).ToArray();
        var targets = before.Volumes.Where(predicate: volume => (volume.Role == WorldPlacementSpatialRole.Occupation))
            .DistinctBy(
            volume => volume.PlacementId,
            StringComparer.Ordinal
        )
            .Where(predicate: volume => region.Contains(point: volume.Shape.Center))
            .Select(selector: volume => volume.PlacementId).Order(comparer: StringComparer.Ordinal).ToArray();
        var cost = ((((long)targets.Length) * channels.Length) * Math.Max(
            val1: before.Volumes.Count,
            val2: 1
        ));

        if (cost > (budget - work)) { return false; }
        work += ((int)cost);
        reads = [.. targets.SelectMany(selector: target => channels.Select(selector: channel =>
            new CoverageRead(
                target,
                channel,
                before.CountInfluences(
                    channel: channel,
                    placementId: target
                )
            )))];
        return true;
    }
    private static bool PreservesInfluenceCoverage(IReadOnlyList<CompiledSpatialVolume> fixedVolumes,
        IReadOnlyList<IReadOnlyList<CompiledSpatialVolume>> selectedVolumes,
        IReadOnlyList<CoverageRead> reads,
        ref int work, int budget, out string reason, out bool budgetExceeded) {
        reason = string.Empty;
        budgetExceeded = false;
        if (reads.Count == 0) { return true; }
        var volumeCount = (fixedVolumes.Count + selectedVolumes.Sum(selector: volumes => ((long)volumes.Count)));
        var cost = (IndexWork(count: volumeCount) + (reads.Count * volumeCount));

        if (cost > (budget - work)) {
            budgetExceeded = true;
            reason = "reflow exhausted its candidate budget while proving influence coverage";
            return false;
        }
        work += ((int)cost);
        var after = new WorldSpatialQueryIndex([.. fixedVolumes, .. selectedVolumes.SelectMany(selector: volumes => volumes)]);

        foreach (var read in reads) {
            if (after.CountInfluences(
                channel: read.Channel,
                placementId: read.PlacementId
            ) < read.Minimum) {
                reason = $"reflow would reduce influence coverage for '{read.PlacementId}' on channel '{read.Channel}'";
                return false;
            }
        }
        return true;
    }
}
