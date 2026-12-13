using Puck.Commands;
using System.Collections.Immutable;

using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldDocument {
    // A load proves each adjacency's overlap from this document's overlap terms alone (WorldOverlapTerms: body and
    // interaction reach, the speed ceiling, the rate and the deadbands), so a candidate whose terms equal the live
    // document's leaves every standing proof true, and one whose terms differ needs a fresh proof at the load boundary.
    // Deriving the candidate's terms is skipped when it changed no part deriving them reads; a batch is compared whole.
    private static bool AdjacencyProofInputsChanged(WorldDefinition current, WorldDefinition candidate) {
        var standing = WorldDocumentReads.Record(
            build: () => (WorldOverlapTerms.TryDerive(definition: current, reason: out _, terms: out var terms) ? terms : null),
            inputs: out var proofInputs
        );

        if (!WorldDocumentInputs.Changed(after: candidate, before: current).Overlaps(other: proofInputs)) {
            return false;
        }
        return !(WorldOverlapTerms.TryDerive(definition: candidate, reason: out _, terms: out var next) && Equals(objA: standing, objB: next));
    }
    // A batch is classified by its members: it is whatever any member is.
    private static bool AnyMember(WorldMutation mutation, Func<WorldMutation, bool> affects) {
        if (mutation is not WorldMutation.Batch batch) {
            return false;
        }
        foreach (var member in batch.Mutations) {
            if (affects(member)) {
                return true;
            }
        }
        return false;
    }

    // The boot-frozen derived-face reservation gate, shared by the mutation and rebuild apply paths so the two can
    // never disagree about what the binder can actually show.
    private bool ExceedsBootDerivedFaceReservation(WorldDefinition candidate, out string reason) {
        if (candidate.DerivedFaceScreens <= Host.BootDerivedFaceScreens) {
            reason = string.Empty;

            return false;
        }

        reason = $"{candidate.DerivedFaceScreens} derived face screen(s) exceeds the boot-reserved {Host.BootDerivedFaceScreens} derived-face screen slot(s); the binder registers that band once at boot and the render provider key set is frozen there, so restart the host to load a wider one";

        return true;
    }
    private static WorldGroupKind? FindGroupKind(IReadOnlyList<WorldGroupKind> kinds, string name) =>
        Puck.Abstractions.NamedRows.Find(
            name: name,
            selector: static kind => kind.Name,
            rows: kinds
        );
    private static WorldGroup? FindGroupRow(IReadOnlyList<WorldGroup> groups, string id) =>
        Puck.Abstractions.NamedRows.Find(
            name: id,
            selector: static row => row.Id,
            rows: groups
        );
    // The HUD element mutations' panel lookup — a single-element read-modify-write needs its OWNING panel by id
    // before it can rewrite that panel's Elements list; null when no panel declares that id.
    private static WorldHudPanel? FindHudPanel(IReadOnlyList<WorldHudPanel> panels, string id) =>
        Puck.Abstractions.NamedRows.Find(
            name: id,
            selector: static panel => panel.Id,
            rows: panels
        );
    // The Ownership section's own find — keyed by the Subject value (a readonly record struct, so structural
    // equality is exact) rather than a name string, since a subject is (kind, id) rather than one bare identifier.
    private static WorldOwnership? FindOwnershipRow(IReadOnlyList<WorldOwnership> ownership, OwnershipSubject subject) {
        foreach (var row in ownership) {
            if (row.Subject == subject) {
                return row;
            }
        }

        return null;
    }
    // Whether a mutation updates document defaults without overwriting live session levers. This echo classification
    // does not delay fields read from the delivered definition, such as authored lighting.
    private static bool IsDocumentDefaults(WorldMutation mutation) => (AnyMember(
        affects: IsDocumentDefaults,
        mutation: mutation
    ) || (mutation is
        WorldMutation.SetRenderDefaults or WorldMutation.SetPopulationDefaults or WorldMutation.SetPopulationDistribution or WorldMutation.SetPopulationCensus or WorldMutation.SetHostDefaults));
    // Drop the first row whose key matches — reports whether a row was actually removed. The key is the section's
    // WorldRowKeys entry, which the write door reads to find the same row.
    private static bool Remove<T, TKey>(IReadOnlyList<T> list, TKey key, WorldRowKey<T, TKey> keys, out IReadOnlyList<T> result) where TKey : notnull {
        var kept = new List<T>(capacity: list.Count);
        var removed = false;

        foreach (var existing in list) {
            if (!removed && WorldRowKey<T, TKey>.Same(keys.Of(row: existing), key)) {
                removed = true;

                continue;
            }

            kept.Add(item: existing);
        }

        result = kept;

        return removed;
    }
    // The shared LeaveGroup/KickMember(Remove) tail: drop the one member's row, then dissolve the WHOLE group when
    // that empties it and the kind's Lifetime is Ephemeral — checked ONLY when the group HAD at least one member
    // before (forming an empty group never auto-dissolves it). A null kind (defensive — the validator refuses a
    // dangling kindName before this could be reached live) leaves the group Persistent by default.
    private static IReadOnlyList<WorldGroup> RemoveMemberAndMaybeDissolve(IReadOnlyList<WorldGroup> groups, WorldGroup group, WorldGroupKind? kind, Principal member) {
        var remaining = new List<WorldGroupMember>(capacity: group.Members.Count);

        foreach (var existing in group.Members) {
            if (
                (existing.Ref.Kind != MemberRefKind.Local) ||
                (existing.Ref.Principal != member)
            ) {
                remaining.Add(item: existing);
            }
        }

        if (
            (remaining.Count == 0) &&
            (group.Members.Count > 0) &&
            (kind?.Lifetime == WorldGroupLifetime.Ephemeral)
        ) {
            _ = Remove(
                key: group.Id,
                keys: WorldRowKeys.Groups,
                list: groups,
                result: out var dissolved
            );

            return dissolved;
        }

        return Upsert(
            list: groups,
            item: (group with { Members = remaining, Revision = checked((group.Revision + 1)) }),
            keys: WorldRowKeys.Groups
        );
    }
    // Replaces the row naming the SAME subject as `row` — the coarse whole-row upsert every other section rides,
    // specialized because OwnershipSubject (not a bare name) is the key.
    private static IReadOnlyList<WorldOwnership> ReplaceOwnership(IReadOnlyList<WorldOwnership> ownership, WorldOwnership row) =>
        Upsert(
            item: row,
            keys: WorldRowKeys.Ownership,
            list: ownership
        );
    // The row-scoped Edit subject a state-row or state-cell mutation names, for the second authority check — null
    // for every other mutation kind (the check above is a no-op then). Both the whole-row upsert/remove AND the
    // per-cell upsert/remove check the SAME Edit/state:<name> subject now — a slot is a table with one key, so there
    // is one row, one subject, never a separate table:<name> narrowing independent of the whole row's own hold.
    private static GrantSubject? RowScopedEditSubjectOf(WorldMutation mutation) => mutation switch {
        WorldMutation.UpsertStateRow m => GrantSubject.State(name: m.Row.Name),
        WorldMutation.RemoveStateRow m => GrantSubject.State(name: m.Name),
        WorldMutation.UpsertStateCell m => GrantSubject.State(name: m.Row),
        WorldMutation.RemoveStateCell m => GrantSubject.State(name: m.Row),
        // The row this mutation WRITES — the identical subject an UpsertStateCell into the same row is checked
        // against, which is what makes `verbs:Generate` on an Edit/state:<row> hold the fire-without-redefine
        // separation. Advancing the GENERATOR row's own cursor is engine bookkeeping intrinsic to firing; the
        // interesting authority over a generator is re-authoring it, which is an UpsertStateRow against ITS row.
        WorldMutation.Generate m => GrantSubject.State(name: m.Row),
        _ => null,
    };

    // The row-scoped Mutate subject a creations/placements mutation names, for gate 1's disjunction — null for every
    // other mutation kind (the section hold is then the only way through). The id is the mutation's own target key,
    // the same key the compose arm upserts/removes by, so a row grant admits exactly the row it names.
    /// <summary>Returns the row-scoped Mutate subject a creations/placements mutation names, or
    /// <see langword="null"/> for every other kind.</summary>
    /// <param name="mutation">The mutation.</param>
    /// <returns>The row-scoped subject, or <see langword="null"/>.</returns>
    internal static GrantSubject? RowScopedMutateSubjectOf(WorldMutation mutation) => mutation switch {
        WorldMutation.UpsertCreation m => GrantSubject.Creation(id: m.Creation.Id.Value),
        WorldMutation.RemoveCreation m => GrantSubject.Creation(id: m.Id),
        WorldMutation.Stroke m => GrantSubject.Creation(id: m.Creation),
        WorldMutation.UpsertPlacement m => GrantSubject.Placement(id: m.Placement.Id),
        WorldMutation.RemovePlacement m => GrantSubject.Placement(id: m.Id),
        _ => null,
    };

    // A submitted row whose document carries `state.` references, resolved against the current definition's state
    // before anything in its compose arm reads a bound value. A submitter's row can share value holders with the
    // installed document (a sculpt carries unchanged shapes forward by reference); the resolution puts resolved copies
    // on copied paths and leaves those holders as they are, so a candidate that is then rejected leaks nothing into
    // the live world. A row carrying no reference is handed back as it is.
    private static bool TryResolveSubmittedRow<TRow>(WorldDefinition current, TRow row, string kind, string id, out TRow resolved, out string reason) where TRow : class {
        if (!WorldStateDocumentValues.TryResolveGraph(
            graph: row,
            reason: out var resolveReason,
            resolved: out resolved,
            source: current
        )) {
            reason = $"{kind} '{id}': {resolveReason}";

            return false;
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Owns canonical document validation and authored-hash matching at the mutation composition boundary.</summary>
    // `hash` is the row's AUTHORED hash lane (a creation's HashRaw, a tune/patch's stored Hash) — never a computed
    // property, whose canonicalize-on-read would throw on a hostile document in the caller's own argument list,
    // before this boundary's refusal could run. Null means the submitter carried none: the canonical hash is adopted
    // (an absent hash is trivially self-consistent — WorldPrototype.Hash's own rule), while a CARRIED hash must equal
    // the one this pipeline computes.
    // `canonical` answers the canonicalization whole, whose hash names the document a row carries
    // (WorldPrototype.WithCanonicalDocument), so the row never canonicalizes it again to name it.
    private static bool TryCanonicalizeDocument<TDocument>(
        TDocument document,
        string id,
        string? hash,
        string kind,
        Func<TDocument, string, Puck.Assets.Documents.CanonicalDocument<TDocument>> canonicalize,
        out TDocument canonicalDocument,
        out Puck.Assets.Documents.CanonicalDocument<TDocument>? canonical,
        out string reason) {
        canonical = null;

        try {
            canonical = canonicalize(
                arg1: document,
                arg2: id
            );
        } catch (Exception exception) when ((exception is Puck.Assets.Documents.DocumentValidationException or InvalidOperationException)) {
            // The canonicalizer refuses a malformed document with DocumentValidationException; an unresolved
            // `state.` reference inside the document surfaces as InvalidOperationException from the value's own
            // read. Both are the submitter's document being inadmissible at this boundary — a loud refusal, never a
            // tick-killing throw (this arm decides submissions from remote travelers and peers).
            canonicalDocument = document;
            reason = exception.Message.ReplaceLineEndings(replacementText: " ");

            return false;
        }

        if (
            (hash is not null) &&
            !string.Equals(
            a: hash,
            b: canonical.Hash,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            canonicalDocument = document;
            reason = $"{kind} '{id}' hash '{hash}' does not match the canonical sha256 '{canonical.Hash}' — a hash must come from the canonicalize pipeline";

            return false;
        }

        canonicalDocument = canonical.Document;
        reason = string.Empty;

        return true;
    }

    // Compose a candidate definition from the current one and a mutation — a with-expression over the coarse section,
    // whole-row upsert addressed by stable id. A remove of a missing id fails here (before validation) with a reason.
    // `tick` is the tick this mutation APPLIES at — the live tick boundary, or a journal entry's own tick during
    // world.undo's replay. The state-cell arm reads it (an Add against an advancing row resolves its target LIVE);
    // OfferOwnership/SettleOwnership read it too (a deadline is checked against the SAME tick the offer/reclaim
    // applies at, never a wall clock — see their own remarks); it is threaded rather than defaulted so a caller can
    // never silently compose against tick zero. `evictedKey` is non-null only when an UpsertStateCell write against an
    // Evicts row dropped its oldest cell to make room — the same pure function every re-composition (live apply,
    // world.undo's journal replay) runs, so the reported victim and the actually-dropped cell can never disagree.
    internal static bool TryCompose(WorldDefinition current, WorldMutation mutation, ulong tick, ulong engineTick, string instanceIdentity, out WorldDefinition candidate, out string reason, out CellName? evictedKey, out string? refusalCode, WorldGrants authority, bool prepareAuthority = true, WorldPrivateDrawKeys? sampler = null) {
        refusalCode = null;
        if (!authority.IsOperator(principal: mutation.Principal)) {
            var view = WorldRecipientView.ForComposition(current, mutation.Principal, time: ComposeTime(definition: current, engineTick: engineTick, tick: tick),
                machines: authority.MachineCatalog);

            if (!view.Admits(mutation: mutation, row: out var withheld)) {
                candidate = current; evictedKey = null; reason = view.Refusal("mutation", withheld); refusalCode = WorldRecipientMutations.NotDisclosedCode; return false;
            }
        }

        if (!TryComposeCore(
            sampler: sampler ?? authority.DrawKeys,
            authority: authority,
            candidate: out candidate,
            current: current,
            engineTick: engineTick,
            evictedKey: out evictedKey,
            instanceIdentity: instanceIdentity,
            mutation: mutation,
            reason: out reason,
            refusalCode: out refusalCode,
            tick: tick
        )) {
            return false;
        }

        var stateRow = StateRowOf(mutation: mutation);

        if (stateRow is not null) {
            if (!WorldStateDocumentValues.TryRefresh(
                definition: candidate,
                reason: out reason,
                refreshed: out candidate,
                rowName: stateRow
            )) {
                return false;
            }
        } else if (
            // The mirror of the state-write refresh above: a row write that introduces a bound value (a creation
            // whose shapes read `state.` cells, a placement whose position names one) resolves the candidate's values
            // against its own state, so validation and every derived rebuild read a resolved holder. A mutation
            // carrying no reference pays one cached-shape walk over its own payload and nothing more.
            WorldStateDocumentValues.HasReference(graph: mutation) &&
            !WorldStateDocumentValues.TryRefresh(
            definition: candidate,
            reason: out reason,
            refreshed: out candidate
        )
        ) {
            return false;
        }

        return (!prepareAuthority || authority.TryPrepareDocument(mutation.Principal, current, candidate,
            (WorldMutationKindCatalog.SectionOf(mutation: mutation) == WorldSection.Grants), out _, out reason));
    }

    // The state row a state mutation writes, or null for every other kind — the row whose bound document values
    // TryRefresh re-resolves.
    private static string? StateRowOf(WorldMutation mutation) => mutation switch {
        WorldMutation.UpsertStateRow value => value.Row.Name.Value,
        WorldMutation.RemoveStateRow value => value.Name,
        WorldMutation.UpsertStateCell value => value.Row,
        WorldMutation.RemoveStateCell value => value.Row,
        _ => null,
    };
    // A state write re-resolves every document value bound to its row; when one of those values is a
    // look-assignment row name, the population's look indices are derived from it, so the write takes the full
    // install, whose plan rebuilds the population because the refreshed assignment is another instance. Other bound
    // values (a creation's shape) refresh in a value install, which keeps the population: the read table names
    // members, not the fields of a row a build reads, so it cannot yet tell the two apart.
    private bool RefreshesLookAssignment(WorldMutation mutation, WorldDefinition candidate) {
        if (StateRowOf(mutation: mutation) is { } row) {
            return WorldStateDocumentValues.ReferencesRow(
                definition: candidate,
                graph: candidate.LookAssignment,
                rowName: row
            );
        }

        // A transform, a draw, or a batch touches the rows it names; any one of them bound into the look graph
        // refreshes it. One walk collects what the look graph binds; the touched rows are then set lookups.
        m_touchedRows.Clear();

        if (
            !TryCollectStateMutationRowNames(
            definition: candidate,
            mutation: mutation,
            names: m_touchedRows,
            reason: out _
        ) ||
            (m_touchedRows.Count == 0)
        ) {
            return false;
        }

        m_lookReferencedRows.Clear();
        WorldStateDocumentValues.CollectReferencedRows(
            graph: candidate.LookAssignment,
            rows: m_lookReferencedRows
        );

        if (m_lookReferencedRows.Count == 0) {
            return false;
        }

        foreach (var name in m_touchedRows) {
            if (m_lookReferencedRows.Contains(item: name)) {
                return true;
            }
        }

        return false;
    }

    // Scratch for the rows the look graph binds; the step is single-threaded, so one set serves every door.
    private readonly HashSet<string> m_lookReferencedRows = new(comparer: StringComparer.Ordinal);

    private static bool TryComposeCore(WorldDefinition current, WorldMutation mutation, ulong tick, ulong engineTick, string instanceIdentity, out WorldDefinition candidate, out string reason, out CellName? evictedKey, out string? refusalCode, WorldGrants authority, WorldPrivateDrawKeys sampler) {
        refusalCode = null;
        reason = string.Empty;
        evictedKey = null;

        switch (mutation) {
            case WorldMutation.UpsertKit m:
                candidate = (current with {
                    KitRowsRaw = Upsert(
                    list: current.Kits,
                    item: m.Kit,
                    keys: WorldRowKeys.Kits
                ),
                });

                return true;
            case WorldMutation.RemoveKit m:
                if (!Remove(
                    list: current.Kits,
                    key: m.Name,
                    keys: WorldRowKeys.Kits,
                    result: out var kits
                )) {
                    candidate = current;
                    reason = $"no kit row named '{m.Name}'";

                    return false;
                }

                candidate = (current with { KitRowsRaw = kits });

                return true;
            case WorldMutation.SetDefaultSeatKit m:
                candidate = (current with { DefaultSeatKitRaw = m.Name });

                return true;
            // The one door an avatar module's rows enter through, composed against the document as it stands here, so
            // a module this world decided before adds nothing.
            case WorldMutation.InstallAvatar m:
                candidate = WorldAvatarInstall.Install(current: current, module: m.Module).Definition;

                return true;
            // world.assign authors the sequence and its rows; an authored per-body selector stays unless the
            // mutation carries its own.
            case WorldMutation.SetKitAssignment m:
                candidate = (current with { AssignmentRaw = (m.Assignment with { Select = (m.Assignment.Select ?? current.Assignment.Select) }) });

                return true;
            case WorldMutation.UpsertScreen m:
                candidate = (current with {
                    ScreensRaw = Upsert(
                    list: current.Screens,
                    item: m.Screen,
                    keys: WorldRowKeys.Screens
                ),
                });

                return true;
            case WorldMutation.UpsertMachine m:
                candidate = current with {
                    MachinesRaw = Upsert(
                    current.Machines,
                    m.Machine,
                    WorldRowKeys.Machines
                ),
                };
                return true;
            case WorldMutation.RemoveMachine m:
                if (!Remove(
                    current.Machines,
                    m.Name,
                    WorldRowKeys.Machines,
                    out var machines
                )) {
                    candidate = current;
                    reason = $"no machine '{m.Name}'";
                    return false;
                }
                candidate = current with { MachinesRaw = machines };
                return true;
            case WorldMutation.RemoveScreen m:
                if (!Remove(
                    list: current.Screens,
                    key: m.Index,
                    keys: WorldRowKeys.Screens,
                    result: out var screens
                )) {
                    candidate = current;
                    reason = $"no screen at index {m.Index}";

                    return false;
                }

                candidate = (current with { ScreensRaw = screens });

                return true;
            case WorldMutation.UpsertCamera m:
                candidate = (current with {
                    CamerasRaw = Upsert(
                    list: current.Cameras,
                    item: m.Camera,
                    keys: WorldRowKeys.Cameras
                ),
                });

                return true;
            case WorldMutation.RemoveCamera m:
                if (!Remove(
                    list: current.Cameras,
                    key: m.Name,
                    keys: WorldRowKeys.Cameras,
                    result: out var cameras
                )) {
                    candidate = current;
                    reason = $"no camera named '{m.Name}'";

                    return false;
                }

                candidate = (current with { CamerasRaw = cameras });

                return true;
            case WorldMutation.SetSpawns m:
                candidate = (current with { SpawnPointsRaw = m.Spawns });

                return true;
            case WorldMutation.SetMotion m:
                candidate = (current with { MotionRaw = m.Motion });

                return true;
            case WorldMutation.SetPopulationDefaults m:
                candidate = (current with { PopulationRaw = m.Population });

                return true;
            case WorldMutation.Batch batch:
                return TryComposeBatch(
                    sampler: sampler,
                    authority: authority,
                    batch: batch,
                    candidate: out candidate,
                    current: current,
                    engineTick: engineTick,
                    evictedKey: out evictedKey,
                            instanceIdentity: instanceIdentity,
                    reason: out reason,
                    refusalCode: out refusalCode,
            tick: tick
                );
            // The field-scoped population and views edits compose against the row AS IT STANDS HERE — the pending
            // candidate — so two console verbs queued in one tick each keep the other's field.
            case WorldMutation.SetPopulationDistribution m:
                candidate = (current with { PopulationRaw = (current.Population with { DistributionRaw = m.Distribution }) });

                return true;
            case WorldMutation.SetPopulationCensus m:
                candidate = (current with { PopulationRaw = (current.Population with { SeatActivationRaw = m.SeatActivation, NetworkPlayers = m.NetworkPlayers }) });

                return true;
            case WorldMutation.SetRenderDefaults m:
                candidate = (current with { RenderRaw = m.Render });

                return true;
            case WorldMutation.UpsertAddon m:
                candidate = (current with {
                    AddonsRaw = Upsert(
                    list: current.Addons,
                    item: m.Addon,
                    keys: WorldRowKeys.Addons
                ),
                });

                return true;
            case WorldMutation.RemoveAddon m:
                if (!Remove(
                    list: current.Addons,
                    key: m.Name,
                    keys: WorldRowKeys.Addons,
                    result: out var addons
                )) {
                    candidate = current;
                    reason = $"no addon named '{m.Name}'";

                    return false;
                }

                candidate = (current with { AddonsRaw = addons });

                return true;
            case WorldMutation.UpsertCreation m: {
                    // The canonicalizer reads bound values (a shape's pose, a driver's cadence) ahead of the
                    // whole-candidate resolution TryCompose runs after this arm, so a submitted document carrying
                    // `state.` references resolves against the current definition's state here.
                    if (!TryResolveSubmittedRow(
                        current: current,
                        id: m.Creation.Id,
                        kind: "creation",
                        reason: out reason,
                        resolved: out var creation,
                        row: m.Creation
                    )) {
                        candidate = current;

                        return false;
                    }

                    // An attachment is canonicalized composed onto its base, which must already stand in the document.
                    var onto = ((creation.AttachesTo is { } basis) ? WorldDefinitionRows.FindCreation(creations: current.Creations, id: basis)?.Document : null);

                    if ((creation.AttachesTo is not null) && (onto is null)) {
                        candidate = current;
                        reason = $"creation '{creation.Id}' attaches to '{creation.AttachesTo}', which the world does not declare";

                        return false;
                    }
                    if (!TryCanonicalizeDocument<Puck.World.Authoring.CreationDocument>(
                        document: creation.Document,
                        id: creation.Id,
                        hash: creation.HashRaw,
                        kind: "creation",
                        canonicalize: (document, source) => Puck.World.Authoring.CreationCanonicalizer.Canonicalize(
                            document: document,
                            source: source,
                            onto: onto
                        ),
                        canonical: out var canonical,
                        canonicalDocument: out _,
                        reason: out reason
                    )) {
                        candidate = current;

                        return false;
                    }

                    // The row carries the hash the canonicalization named, which every later read of its identity (its
                    // rig, its engine document, the validator's hash check) takes rather than canonicalizing it again.
                    candidate = (current with {
                        CreationsRaw = Upsert(
                        list: current.Creations,
                        item: creation.WithCanonicalDocument(canonical: canonical!),
                        keys: WorldRowKeys.Creations
                    ),
                    });

                    return true;
                }
            case WorldMutation.RemoveCreation m: {
                    // The conservative no-cascade ruling: a creation any row still names rejects loudly rather than
                    // silently unstamping the world (remove the referent first; undo replay stays order-honest).
                    if (WorldDefinitionRows.FindCreationReference(
                        creationId: m.Id,
                        definition: current
                    ) is { } referent) {
                        candidate = current;
                        reason = $"creation '{m.Id}' is still named by {referent} — remove that reference first";

                        return false;
                    }

                    if (!Remove(
                        list: current.Creations,
                        key: m.Id,
                        keys: WorldRowKeys.Creations,
                        result: out var creations
                    )) {
                        candidate = current;
                        reason = $"no creation with id '{m.Id}'";

                        return false;
                    }

                    candidate = (current with { CreationsRaw = creations });

                    return true;
                }
            case WorldMutation.UpsertPlacement m:
                return TryComposeUpsertPlacement(
                    candidate: out candidate,
                    current: current,
                    mutation: m,
                    reason: out reason
                );
            case WorldMutation.Attach m:
                // An attachment adds a module and never replaces a row: a taken id is refused, so two seats choosing
                // one id cannot overwrite each other's module, and the pose is the mount's whatever the row carried.
                if (WorldDefinitionRows.FindPlacement(id: m.Placement.Id, placements: current.Placements) is not null) {
                    candidate = current;
                    reason = $"placement '{m.Placement.Id}' already exists; an attachment adds a new module";

                    return false;
                }
                if ((m.Placement.Mount is null) || (m.Placement.Parent is null)) {
                    candidate = current;
                    reason = $"placement '{m.Placement.Id}' names no parent and mount to attach by";

                    return false;
                }
                return TryComposeUpsertPlacement(
                    candidate: out candidate,
                    current: current,
                    mutation: new WorldMutation.UpsertPlacement(Placement: m.Placement, Principal: m.Principal),
                    reason: out reason
                );
            case WorldMutation.Stroke m: {
                    if (WorldDefinitionRows.FindCreation(creations: current.Creations, id: m.Creation) is not { } creation) {
                        candidate = current;
                        reason = $"no creation with id '{m.Creation}'";

                        return false;
                    }
                    if (
                        !WorldDig.TryStroke(creation: creation, document: out var stroked, reason: out reason, stroke: m.Edit) ||
                        !TryCanonicalizeDocument<Puck.World.Authoring.CreationDocument>(
                            document: stroked,
                            id: creation.Id.Value,
                            hash: null,
                            kind: "creation",
                            canonicalize: static (document, source) => Puck.World.Authoring.CreationCanonicalizer.Canonicalize(
                                document: document,
                                source: source
                            ),
                            canonical: out var canonicalStroked,
                            canonicalDocument: out _,
                            reason: out reason
                        )
                    ) {
                        candidate = current;

                        return false;
                    }

                    candidate = (current with {
                        CreationsRaw = Upsert(
                            list: current.Creations,
                            // An attachment row names its bytes judged alone (CanonicalizeAttachment), which this
                            // canonicalization of the stroked document is not, so only a base row carries the hash.
                            item: ((creation.AttachesTo is null)
                                ? (creation with { HashRaw = null }).WithCanonicalDocument(canonical: canonicalStroked!)
                                : (creation with { Document = canonicalStroked!.Document, HashRaw = null })),
                            keys: WorldRowKeys.Creations
                        ),
                    });

                    return true;
                }
            case WorldMutation.RemovePlacement m: {
                    // The no-cascade guard: a placement a speaker anchors to rejects loudly naming the dependents, never
                    // silently unanchoring the speaker (full-document revalidation would also catch the dangling anchor,
                    // but the guard names WHO depends rather than echoing a validator path).
                    if (WorldServer.DescribeSpeakersAnchoredTo(
                        speakers: current.Speakers,
                        placementId: m.Id
                    ) is { } anchored) {
                        candidate = current;
                        reason = $"placement '{m.Id}' anchors speaker(s) {anchored} — remove or re-anchor them first";

                        return false;
                    }

                    if (!Remove(
                        list: current.Placements,
                        key: m.Id,
                        keys: WorldRowKeys.Placements,
                        result: out var placements
                    )) {
                        candidate = current;
                        reason = $"no placement with id '{m.Id}'";

                        return false;
                    }

                    candidate = (current with { PlacementRowsRaw = placements });

                    return true;
                }
            case WorldMutation.UpsertSpeaker m:
                candidate = (current with {
                    SpeakersRaw = Upsert(
                    list: current.Speakers,
                    item: m.Speaker,
                    keys: WorldRowKeys.Speakers
                ),
                });

                return true;
            case WorldMutation.RemoveSpeaker m:
                if (!Remove(
                    list: current.Speakers,
                    key: m.Name,
                    keys: WorldRowKeys.Speakers,
                    result: out var speakers
                )) {
                    candidate = current;
                    reason = $"no speaker named '{m.Name}'";

                    return false;
                }

                candidate = (current with { SpeakersRaw = speakers });

                return true;
            case WorldMutation.UpsertTune m: {
                    if (!TryVerifyReferencedAsset(documentDirectory: current.DocumentDirectory, family: Puck.Assets.Documents.AssetRowFamilies.Tune,
                        hash: m.Tune.Hash, name: m.Tune.Name, reason: out reason, source: m.Tune.Source)) {
                        candidate = current;

                        return false;
                    }

                    candidate = (current with {
                        TunesRaw = Upsert(
                        list: current.Tunes,
                        item: m.Tune,
                        keys: WorldRowKeys.Tunes
                    ),
                    });

                    return true;
                }
            case WorldMutation.RemoveTune m: {
                    if (WorldServer.DescribeSpeakersSourcing(
                        speakers: current.Speakers,
                        matches: source => ((source is WorldSpeakerSource.Tune tune) && string.Equals(
                            a: tune.TuneId,
                            b: m.Name,
                            comparisonType: StringComparison.Ordinal
                        ))
                    ) is { } dependents) {
                        candidate = current;
                        reason = $"tune '{m.Name}' feeds speaker(s) {dependents} — remove or re-source them first";

                        return false;
                    }

                    if (!Remove(
                        list: current.Tunes,
                        key: m.Name,
                        keys: WorldRowKeys.Tunes,
                        result: out var tunes
                    )) {
                        candidate = current;
                        reason = $"no tune named '{m.Name}'";

                        return false;
                    }

                    candidate = (current with { TunesRaw = tunes });

                    return true;
                }
            case WorldMutation.UpsertPatch m: {
                    if (!TryVerifyReferencedAsset(documentDirectory: current.DocumentDirectory, family: Puck.Assets.Documents.AssetRowFamilies.Patch,
                        hash: m.Patch.Hash, name: m.Patch.Name, reason: out reason, source: m.Patch.Source)) {
                        candidate = current;

                        return false;
                    }

                    candidate = (current with {
                        PatchesRaw = Upsert(
                        list: current.Patches,
                        item: m.Patch,
                        keys: WorldRowKeys.Patches
                    ),
                    });

                    return true;
                }
            case WorldMutation.RemovePatch m: {
                    if (WorldServer.DescribePatchDependents(
                        current: current,
                        patchId: m.Name
                    ) is { } dependents) {
                        candidate = current;
                        reason = $"patch '{m.Name}' is referenced by {dependents} — remove or re-source them first";

                        return false;
                    }

                    if (!Remove(
                        list: current.Patches,
                        key: m.Name,
                        keys: WorldRowKeys.Patches,
                        result: out var patches
                    )) {
                        candidate = current;
                        reason = $"no patch named '{m.Name}'";

                        return false;
                    }

                    candidate = (current with { PatchesRaw = patches });

                    return true;
                }
            case WorldMutation.SetAudioDefaults m:
                candidate = (current with { AudioRaw = m.Audio });

                return true;
            case WorldMutation.UpsertBindingOverlay m:
                candidate = (current with {
                    BindingOverlaysRaw = Upsert(
                    list: current.BindingOverlays,
                    item: m.Overlay,
                    keys: WorldRowKeys.BindingOverlays
                ),
                });

                return true;
            case WorldMutation.SetAuthoringDefaults m:
                candidate = (current with { AuthoringRaw = m.Authoring });

                return true;
            case WorldMutation.SetCollision m:
                candidate = (current with { CollisionRaw = m.Collision });

                return true;
            case WorldMutation.SetHostDefaults m:
                candidate = (current with { HostRaw = m.Host });

                return true;
            case WorldMutation.SetViewDefaults m:
                candidate = (current with { ViewsRaw = WorldDefinitionMembers.ShareUnchangedMember("views", current.ViewsRaw, m.Views) });

                return true;
            case WorldMutation.SetViewSeatRig or WorldMutation.SetViewSeatControl or WorldMutation.SetViewPost:
                candidate = (current with { ViewsRaw = ComposeViewField(mutation: mutation, views: current.Views) });

                return true;
            case WorldMutation.SetPlayerDefaults m:
                candidate = (current with { PlayerDefaultsRaw = m.Defaults });

                return true;
            case WorldMutation.SetPlayerSeatLook m:
                candidate = (current with { PlayerDefaultsRaw = (current.PlayerDefaults with { SeatLookRaw = m.SeatLook }) });

                return true;
            case WorldMutation.UpsertViewLayout m:
                return TryComposeViewLayoutUpsert(candidate: out candidate, current: current, mutation: m, reason: out reason);
            case WorldMutation.RemoveViewLayout m:
                return TryComposeViewLayoutRemove(candidate: out candidate, current: current, mutation: m, reason: out reason);
            case WorldMutation.UpsertViewGraph m:
                return TryComposeViewGraphUpsert(candidate: out candidate, current: current, mutation: m, reason: out reason);
            case WorldMutation.CommitViewGraph m:
                return TryComposeGraphCommit(
                    candidate: out candidate,
                    commit: m,
                    current: current,
                    reason: out reason
                );
            case WorldMutation.RemoveViewGraph m:
                return TryComposeViewGraphRemove(candidate: out candidate, current: current, mutation: m, reason: out reason);
            case WorldMutation.RemoveBindingOverlay m:
                if (!Remove(
                    list: current.BindingOverlays,
                    key: m.Id,
                    keys: WorldRowKeys.BindingOverlays,
                    result: out var overlays
                )) {
                    candidate = current;
                    reason = $"no binding overlay with id '{m.Id}'";

                    return false;
                }

                candidate = (current with { BindingOverlaysRaw = overlays });

                return true;
            case WorldMutation.UpsertLook m:
                candidate = (current with {
                    LookRowsRaw = Upsert(
                    list: current.Looks,
                    item: m.Look,
                    keys: WorldRowKeys.Looks
                ),
                });

                return true;
            case WorldMutation.RemoveLook m:
                if (!Remove(
                    list: current.Looks,
                    key: m.Name,
                    keys: WorldRowKeys.Looks,
                    result: out var looks
                )) {
                    candidate = current;
                    reason = $"no look row named '{m.Name}'";

                    return false;
                }

                candidate = (current with { LookRowsRaw = looks });

                return true;
            case WorldMutation.SetLookAssignment m:
                candidate = (current with { LookAssignmentRaw = (m.Assignment with { Select = (m.Assignment.Select ?? current.LookAssignment.Select) }) });

                return true;
            case WorldMutation.UpsertDynamics m:
                candidate = (current with {
                    DynamicsRaw = Upsert(
                    list: current.Dynamics,
                    item: m.Row,
                    keys: WorldRowKeys.Dynamics
                ),
                });

                return true;
            case WorldMutation.RemoveDynamics m:
                if (!Remove(
                    list: current.Dynamics,
                    key: m.Name,
                    keys: WorldRowKeys.Dynamics,
                    result: out var dynamics
                )) {
                    candidate = current;
                    reason = $"no dynamics row named '{m.Name}'";

                    return false;
                }

                candidate = (current with { DynamicsRaw = dynamics });

                return true;
            case WorldMutation.UpsertCurve m:
                candidate = (current with {
                    CurvesRaw = Upsert(
                    list: current.Curves,
                    item: m.Row,
                    keys: WorldRowKeys.Curves
                ),
                });

                return true;
            case WorldMutation.RemoveCurve m:
                if (!Remove(
                    list: current.Curves,
                    key: m.Name,
                    keys: WorldRowKeys.Curves,
                    result: out var curves
                )) {
                    candidate = current;
                    reason = $"no curves row named '{m.Name}'";

                    return false;
                }

                candidate = (current with { CurvesRaw = curves });

                return true;
            case WorldMutation.UpsertGrant m:
                candidate = (current with {
                    GrantsRaw = Upsert(
                    list: current.Grants,
                    item: m.Row,
                    keys: WorldRowKeys.Grants
                ),
                });

                return true;
            case WorldMutation.RemoveGrant m:
                if (!Remove(
                    list: current.Grants,
                    key: (m.Target.Grantee, m.Target.Capability, m.Target.Subject),
                    keys: WorldRowKeys.Grants,
                    result: out var grants
                )) {
                    candidate = current;
                    reason = $"no grant row for {m.Target.Grantee.Describe()} {m.Target.Capability.ToString().ToLowerInvariant()} {m.Target.Subject.Describe()}";

                    return false;
                }

                candidate = (current with { GrantsRaw = grants });

                return true;
            case WorldMutation.UpsertAdmission m:
                candidate = (current with { Admission = Upsert(list: (current.Admission ?? []), item: m.Entry, keys: WorldRowKeys.Admission) });

                return true;
            case WorldMutation.RemoveAdmission m: {
                    // Every arrival half of the identity goes: the key's third part splits one namespace, never two trusts.
                    var admission = (current.Admission ?? []);
                    var kept = admission.Where(predicate: row => !((WorldRowKeys.Admission.Of(row: row) is var key) &&
                        string.Equals(a: key.Domain, b: m.Domain, comparisonType: StringComparison.Ordinal) &&
                        string.Equals(a: key.Subject, b: m.Subject, comparisonType: StringComparison.Ordinal))).ToArray();

                    if (kept.Length == admission.Count) {
                        candidate = current;
                        reason = $"no admission row for '{m.Domain}'{((m.Subject is { } subject) ? $" subject '{subject}'" : " without a subject")}";

                        return false;
                    }
                    candidate = (current with { Admission = ((kept.Length == 0) ? null : kept) });

                    return true;
                }
            case WorldMutation.UpsertHudPanel m:
                candidate = (current with {
                    HudRaw = (current.Hud with {
                        Panels = Upsert(
                    list: current.Hud.Panels,
                    item: m.Panel,
                    keys: WorldRowKeys.HudPanels
                ),
                    }),
                });

                return true;
            case WorldMutation.RemoveHudPanel m:
                if (!Remove(
                    list: current.Hud.Panels,
                    key: m.Id,
                    keys: WorldRowKeys.HudPanels,
                    result: out var hudPanels
                )) {
                    candidate = current;
                    reason = $"no hud panel with id '{m.Id}'";

                    return false;
                }

                candidate = (current with { HudRaw = (current.Hud with { Panels = hudPanels }) });

                return true;
            case WorldMutation.UpsertHudElement m: {
                    if (FindHudPanel(
                        panels: current.Hud.Panels,
                        id: m.PanelId
                    ) is not { } panel) {
                        candidate = current;
                        reason = $"no hud panel with id '{m.PanelId}'";

                        return false;
                    }

                    var updatedPanel = (panel with {
                        Elements = Upsert(
                        list: panel.Elements,
                        item: m.Element,
                        keys: WorldRowKeys.HudElements
                    ),
                    });

                    candidate = (current with {
                        HudRaw = (current.Hud with {
                            Panels = Upsert(
                        list: current.Hud.Panels,
                        item: updatedPanel,
                        keys: WorldRowKeys.HudPanels
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.RemoveHudElement m: {
                    if (FindHudPanel(
                        panels: current.Hud.Panels,
                        id: m.PanelId
                    ) is not { } panel) {
                        candidate = current;
                        reason = $"no hud panel with id '{m.PanelId}'";

                        return false;
                    }

                    if (!Remove(
                        list: panel.Elements,
                        key: m.ElementId,
                        keys: WorldRowKeys.HudElements,
                        result: out var elements
                    )) {
                        candidate = current;
                        reason = $"no hud element with id '{m.ElementId}' in panel '{m.PanelId}'";

                        return false;
                    }

                    var updatedPanel = (panel with { Elements = elements });

                    candidate = (current with {
                        HudRaw = (current.Hud with {
                            Panels = Upsert(
                        list: current.Hud.Panels,
                        item: updatedPanel,
                        keys: WorldRowKeys.HudPanels
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.SetHudDefaults m:
                candidate = (current with { HudRaw = (current.Hud with { Defaults = m.Defaults }) });

                return true;
            case WorldMutation.TransformState m:
                return WorldArenaTransforms.TryApply(
                    sampler: sampler,
                    actor: m.Principal,
                    candidate: out candidate,
                    definition: current,
                    guard: m.Guard,
                    instance: instanceIdentity,
                    reason: out reason,
                    tick: tick,
                    transform: m.Transform
                );
            // A whole-row declaration composes through an arena over the document it declares, which settles every
            // cell of the row across whatever the declaration changed about its value-over-time traits.
            case WorldMutation.UpsertStateRow m: {
                    var previousRow = WorldDefinitionRows.FindStateRow(
                      rows: current.State,
                      name: m.Row.Name.Value
                  );

                    if (previousRow is { RuleOwned: true }) {
                        candidate = current;
                        reason = WorldVerdict.RefuseWrite(row: previousRow);
                        return false;
                    }

                    if (StateRows.IsGeneratedRowName(name: m.Row.Name.Value, rows: current.State)) {
                        candidate = current;
                        reason = $"state row '{m.Row.Name}' is generated storage; mutate its owning declaration or use a typed instance effect";
                        return false;
                    }
                    if (previousRow is { Inverse: { } existingInverse }) {
                        candidate = current;
                        reason = $"state row '{m.Row.Name}' is a derived board (inverse names '{existingInverse.Tokens}'/'{existingInverse.Codes}') — write those rows instead; the engine recomputes '{m.Row.Name}' on install";

                        return false;
                    }

                    var last = current.StateRaw?.DrawInstallCount ?? 0;
                    WorldStateRow installed;
                    try { installed = sampler.InstallRow(m.Row, previousRow, ref last); }
                    catch (InvalidDataException error) { candidate = current; reason = error.Message; return false; }
                    var declared = current.WithWorldState(rows: Upsert(
                        list: current.AuthoredState,
                        item: installed,
                        keys: WorldRowKeys.StateRows
                    ));
                    declared = WorldPrivateDrawKeys.WithLast(declared, last);
                    var time = ComposeTime(
                        definition: declared,
                        engineTick: engineTick,
                        tick: tick
                    );

                    // A redeclaration that keeps the catalog moves this row alone; any other one seeds every row.
                    if (!TryOpenComposeArena(
                        arena: out var arena,
                        mark: out var mark,
                        definition: declared,
                        reason: out reason,
                        row: (ReferenceEquals(objA: declared.StateCatalog, objB: current.StateCatalog)
                            ? m.Row.Name.Value
                            : null),
                        time: in time
                    )) {
                        candidate = current;

                        return false;
                    }

                    try {
                        var declaredOrdinal = -1;

                        if (arena.Catalog.TryResolve(
                            handle: out var handle,
                            lane: StateLane.Document,
                            name: m.Row.Name.Value
                        )) {
                            declaredOrdinal = handle.Ordinal;
                            _ = arena.TrySettleRedeclared(
                                previous: previousRow,
                                rowOrdinal: handle.Ordinal,
                                time: in time
                            );
                        }

                        candidate = ExportComposeArena(
                            arena: arena,
                            declaredOrdinal: declaredOrdinal,
                            definition: declared
                        );

                        return true;
                    } finally {
                        CloseComposeArena(arena: arena, mark: mark);
                    }
                }
            case WorldMutation.RemoveStateRow m:
                if (WorldDefinitionRows.FindStateRow(rows: current.State, name: m.Name) is { RuleOwned: true } owned) {
                    candidate = current;
                    reason = WorldVerdict.RefuseWrite(row: owned);
                    return false;
                }
                if (!Remove(
                    list: current.AuthoredState,
                    key: m.Name,
                    keys: WorldRowKeys.StateRows,
                    result: out var stateRows
                )) {
                    candidate = current;
                    reason = $"no state row named '{m.Name}'";

                    return false;
                }

                candidate = current.WithWorldState(rows: stateRows);

                return true;
            // A lone cell write composes through an arena of its own, on exactly the terms a batch's members do:
            // one load, the arena's kernels, one export, and a rewind, so the two doors can never disagree about
            // an envelope, a victim, or a settled clock.
            case WorldMutation.UpsertStateCell m: {
                    var time = ComposeTime(
                        definition: current,
                        engineTick: engineTick,
                        tick: tick
                    );

                    if (!TryOpenComposeArena(
                        arena: out var arena,
                        mark: out var mark,
                        definition: current,
                        reason: out reason,
                        row: m.Row,
                        time: in time
                    )) {
                        candidate = current;

                        return false;
                    }

                    try {
                        if (!TryApplyCellUpsert(
                            arena: arena,
                            evictedKey: out evictedKey,
                            mutation: m,
                            reason: out reason,
                            time: in time,
                            working: current
                        )) {
                            candidate = current;

                            return false;
                        }

                        candidate = ExportComposeArena(
                            arena: arena,
                            definition: current
                        );

                        return true;
                    } finally {
                        CloseComposeArena(arena: arena, mark: mark);
                    }
                }
            case WorldMutation.RemoveStateCell m: {
                    var time = ComposeTime(
                        definition: current,
                        engineTick: engineTick,
                        tick: tick
                    );

                    if (!TryOpenComposeArena(
                        arena: out var arena,
                        mark: out var mark,
                        definition: current,
                        reason: out reason,
                        row: m.Row,
                        time: in time
                    )) {
                        candidate = current;

                        return false;
                    }

                    try {
                        if (!TryApplyCellRemove(
                            arena: arena,
                            mutation: m,
                            reason: out reason,
                            working: current
                        )) {
                            candidate = current;

                            return false;
                        }

                        candidate = ExportComposeArena(
                            arena: arena,
                            definition: current
                        );

                        return true;
                    } finally {
                        CloseComposeArena(arena: arena, mark: mark);
                    }
                }
            case WorldMutation.SetInputModes m:
                candidate = current with { InputModes = m.Modes };
                return true;
            case WorldMutation.SetInputHold m:
                // The mutation's own wire shape is the COMPILED (ticks) form — the addon-mutation ABI's raw-ticks
                // contract, unchanged — but InputHold itself stores the AUTHORED (seconds) shape (see its remarks), so
                // decompile through the candidate's OWN rate before storing. Exact for a row-set verb's compiled
                // seconds (round-trips through the SAME rate it compiled from); the addon ABI's raw ticks are the one
                // narrow exception WorldInputHoldSettings.ToAuthoring's remarks already accept.
                //
                // THE UNIT-GAP REFUSAL (rate-0 self-lock follow-on): a tick-denominated write has no meaning in a
                // world whose simulation.rateHz is the durable stop — there is no tick↔seconds mapping to decompile
                // through, and dividing by the rate would produce Infinity/NaN that later throws unguarded out of
                // Serialize on save/sync/record. Now that the administrative drain applies buffered mutations even
                // while an instance never steps, this path is reachable, not hypothetical, so it is refused HERE, by
                // name, at the apply door — the legible verdict in front of the structural backstop
                // WorldInputHoldSettings.ToAuthoring's own division-by-rate is separately being hardened to refuse
                // rather than divide; this refusal does not rely on catching that exception.
                if (current.SimulationRateHz <= 0) {
                    candidate = current;
                    reason = $"'{nameof(WorldMutation.SetInputHold)}' carries raw engine ticks, which have no seconds mapping in a world whose simulation.rateHz is 0 (the document's own durable stop) — author input-hold seconds directly, or write this while the world's rate is nonzero";

                    return false;
                }

                candidate = (current with { InputHoldRaw = m.Settings.ToAuthoring(ratePerSecond: ((uint)current.SimulationRateHz)) });

                return true;
            case WorldMutation.Generate m:
                return TryComposeGenerate(
                    sampler: sampler,
                    candidate: out candidate,
                    current: current,
                    instanceIdentity: instanceIdentity,
                    mutation: m,
                    reason: out reason
                );
            case WorldMutation.UpsertWorldRule m:
                candidate = (current with {
                    Rules = Upsert(
                    list: (current.Rules ?? []),
                    item: m.Rule,
                    keys: WorldRowKeys.Rules
                ),
                });

                return true;
            case WorldMutation.RemoveWorldRule m:
                if (!Remove(
                    list: (current.Rules ?? []),
                    key: m.Name,
                    keys: WorldRowKeys.Rules,
                    result: out var rules
                )) {
                    candidate = current;
                    reason = $"no rule named '{m.Name}'";

                    return false;
                }

                candidate = (current with { Rules = rules });

                return true;
            case WorldMutation.UpsertGroupKind m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Kinds = Upsert(
                        list: groupsSection.Kinds,
                        item: m.Kind,
                        keys: WorldRowKeys.GroupKinds
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.RemoveGroupKind m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);
                    var referencing = 0;

                    foreach (var row in groupsSection.Groups) {
                        if (string.Equals(
                            a: row.KindName,
                            b: m.Name,
                            comparisonType: StringComparison.Ordinal
                        )) {
                            referencing++;
                        }
                    }

                    if (referencing > 0) {
                        candidate = current;
                        reason = $"group kind '{m.Name}' has {referencing} live group row(s) — remove or re-kind them first";

                        return false;
                    }

                    if (!Remove(
                        list: groupsSection.Kinds,
                        key: m.Name,
                        keys: WorldRowKeys.GroupKinds,
                        result: out var kinds
                    )) {
                        candidate = current;
                        reason = $"no group kind named '{m.Name}'";

                        return false;
                    }

                    candidate = (current with { Groups = (groupsSection with { Kinds = kinds }) });

                    return true;
                }
            case WorldMutation.FormGroup m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    // The earliest door a LIVE-minted group id crosses (SafeName's own doctrine — see
                    // WorldGroup.Id's remarks): a document-authored id already crossed this door at JSON parse, but
                    // FormGroup mints one at RUNTIME, so this mutation's own apply site IS that door for it. Refused by
                    // name rather than let an unsafe id reach WorldGroup.Id, which the id-to-instance-name composition
                    // (WorldSessionResolver.MintInstanceName) depends on staying safe for every group id, live-formed or
                    // authored alike.
                    if (!SafeName.TryParse(
                        candidate: m.Id,
                        name: out var safeId,
                        reason: out var idReason
                    )) {
                        candidate = current;
                        reason = $"group id '{m.Id}' is not a safe name — {idReason}";

                        return false;
                    }

                    if (FindGroupRow(
                        groups: groupsSection.Groups,
                        id: m.Id
                    ) is not null) {
                        candidate = current;
                        reason = $"group '{m.Id}' already exists";

                        return false;
                    }

                    if (FindGroupKind(
                        kinds: groupsSection.Kinds,
                        name: m.KindName
                    ) is null) {
                        candidate = current;
                        reason = $"no declared group kind named '{m.KindName}'";

                        return false;
                    }

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Groups = Upsert(
                        list: groupsSection.Groups,
                        item: new WorldGroup(
                            Id: safeId,
                            KindName: m.KindName,
                            Members: []
                        ),
                        keys: WorldRowKeys.Groups
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.JoinGroup m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    if (FindGroupRow(
                        groups: groupsSection.Groups,
                        id: m.GroupId
                    ) is not { } group) {
                        candidate = current;
                        reason = $"no group named '{m.GroupId}'";

                        return false;
                    }

                    if (WorldGroup.HoldsLocal(
                        members: group.Members,
                        principal: m.Member
                    )) {
                        candidate = current;
                        reason = $"{m.Member.Describe()} already belongs to group '{m.GroupId}'";

                        return false;
                    }

                    if (
                        (group.NextJoinOrdinal < 0) ||
                        (group.NextJoinOrdinal == int.MaxValue)
                    ) {
                        candidate = current;
                        reason = $"group '{m.GroupId}' has exhausted its join ordinal range";

                        return false;
                    }

                    var joined = new List<WorldGroupMember>(collection: group.Members) {
                        new(
                        Ref: WorldMemberRef.Local(principal: m.Member),
                        Role: null,
                        JoinOrdinal: group.NextJoinOrdinal
                    ),
                    };

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Groups = Upsert(
                        list: groupsSection.Groups,
                        item: (group with {
                            Members = joined,
                            Revision = checked((group.Revision + 1)),
                            NextJoinOrdinal = checked((group.NextJoinOrdinal + 1)),
                        }),
                        keys: WorldRowKeys.Groups
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.LeaveGroup m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    if (FindGroupRow(
                        groups: groupsSection.Groups,
                        id: m.GroupId
                    ) is not { } group) {
                        candidate = current;
                        reason = $"no group named '{m.GroupId}'";

                        return false;
                    }

                    if (!WorldGroup.HoldsLocal(
                        members: group.Members,
                        principal: m.Member
                    )) {
                        candidate = current;
                        reason = $"{m.Member.Describe()} does not belong to group '{m.GroupId}'";

                        return false;
                    }

                    var kind = FindGroupKind(
                        kinds: groupsSection.Kinds,
                        name: group.KindName
                    );

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Groups = RemoveMemberAndMaybeDissolve(
                        groups: groupsSection.Groups,
                        group: group,
                        kind: kind,
                        member: m.Member
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.KickMember m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    if (FindGroupRow(
                        groups: groupsSection.Groups,
                        id: m.GroupId
                    ) is not { } group) {
                        candidate = current;
                        reason = $"no group named '{m.GroupId}'";

                        return false;
                    }

                    if (!WorldGroup.HoldsLocal(
                        members: group.Members,
                        principal: m.Member
                    )) {
                        candidate = current;
                        reason = $"{m.Member.Describe()} does not belong to group '{m.GroupId}'";

                        return false;
                    }

                    var kind = FindGroupKind(
                        kinds: groupsSection.Kinds,
                        name: group.KindName
                    );

                    if (kind?.EvictionPolicy == WorldGroupEvictionPolicy.Disband) {
                        _ = Remove(
                            list: groupsSection.Groups,
                            key: m.GroupId,
                            keys: WorldRowKeys.Groups,
                            result: out var disbanded
                        );

                        candidate = (current with { Groups = (groupsSection with { Groups = disbanded }) });

                        return true;
                    }

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Groups = RemoveMemberAndMaybeDissolve(
                        groups: groupsSection.Groups,
                        group: group,
                        kind: kind,
                        member: m.Member
                    ),
                        }),
                    });

                    return true;
                }
            // ESCROW/TRANSFER — the refusal obligation this pair upholds, stated verbatim: no sequence of
            // accepted/refused submissions may leave the same item owned by two principals or by none (escrow counts
            // as one). Every arm below only ever REPLACES one WorldOwnership row's whole Owner with a single,
            // fully-populated OwnershipOwner value — never a partial write — and the ordinary compose->validate->swap
            // pipeline revalidates the WHOLE candidate after EVERY one of these mutations, not just at the end of a
            // trade, so the structural half of the invariant (exactly one owner variant populated) holds at every
            // intermediate state, not only the final one.
            case WorldMutation.OfferOwnership m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    if (FindOwnershipRow(
                        ownership: groupsSection.Ownership,
                        subject: m.Subject
                    ) is not { } row) {
                        candidate = current;
                        reason = $"no ownership row for subject '{m.Subject.Describe()}'";

                        return false;
                    }

                    if (
                        (row.Owner.Kind != OwnershipOwnerKind.Principal) ||
                        (row.Owner.Principal != m.Principal)
                    ) {
                        candidate = current;
                        reason = $"'{m.Subject.Describe()}' is not owned by {m.Principal.Describe()} (owner.kind={row.Owner.Kind}) — only the current owner may offer it, and only a Principal-owned subject may be offered directly";

                        return false;
                    }

                    if (m.Recipient == m.Principal) {
                        candidate = current;
                        reason = "cannot offer a subject to oneself — that is not a trade";

                        return false;
                    }

                    if (m.DeadlineTick <= unchecked((long)tick)) {
                        candidate = current;
                        reason = $"deadlineTick {m.DeadlineTick} does not lie strictly after tick {tick} — an offer needs a real acceptance window";

                        return false;
                    }

                    var escrowed = (row with {
                        Owner = new OwnershipOwner(
                        Kind: OwnershipOwnerKind.Escrow,
                        Escrow: new OwnershipEscrow(
                            Offerer: m.Principal,
                            Recipient: m.Recipient,
                            DeadlineTick: m.DeadlineTick
                        )
                    ),
                    });

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Ownership = ReplaceOwnership(
                        ownership: groupsSection.Ownership,
                        row: escrowed
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.SettleOwnership m: {
                    var groupsSection = (current.Groups ?? WorldGroupsSection.Empty);

                    if (FindOwnershipRow(
                        ownership: groupsSection.Ownership,
                        subject: m.Subject
                    ) is not { } row) {
                        candidate = current;
                        reason = $"no ownership row for subject '{m.Subject.Describe()}'";

                        return false;
                    }

                    if (
                        (row.Owner.Kind != OwnershipOwnerKind.Escrow) ||
                        (row.Owner.Escrow is not { } escrow)
                    ) {
                        // The structural guard against the naive "flip the owner field directly" two-submission race: a
                        // settle can ONLY resolve a subject that is ALREADY in escrow — there is no arm anywhere in this
                        // catalog that moves a subject straight from one principal to another, so at most one of a racing
                        // accept/reclaim pair (drained in submission order at the same tick boundary) can ever find the
                        // row still escrowed; the other finds it already resolved and refuses here, never double-applies.
                        candidate = current;
                        reason = $"'{m.Subject.Describe()}' is not currently in escrow (owner.kind={row.Owner.Kind}) — settle only resolves an OfferOwnership, it never transfers directly";

                        return false;
                    }

                    WorldOwnership settled;

                    if (m.Reclaim) {
                        // Manual reclaim is the offerer's own remedy; Principal.World is the engine's automatic sweep
                        // (ReclaimExpiredEscrows) firing the identical mutation once the deadline passes with no accept.
                        // Both paths are gated on the SAME deadline check below.
                        if (
                            (m.Principal != escrow.Offerer) &&
                            (m.Principal != Principal.World)
                        ) {
                            candidate = current;
                            reason = $"only the offerer {escrow.Offerer.Describe()} (or the engine's own timeout sweep) may reclaim '{m.Subject.Describe()}'";

                            return false;
                        }

                        if (unchecked((long)tick) < escrow.DeadlineTick) {
                            candidate = current;
                            reason = $"'{m.Subject.Describe()}' is not yet reclaimable — tick {tick} has not reached its deadline {escrow.DeadlineTick}";

                            return false;
                        }

                        settled = (row with {
                            Owner = new OwnershipOwner(
                            Kind: OwnershipOwnerKind.Principal,
                            Principal: escrow.Offerer
                        ),
                        });
                    } else {
                        if (m.Principal != escrow.Recipient) {
                            candidate = current;
                            reason = $"'{m.Subject.Describe()}' names recipient {escrow.Recipient.Describe()}, not the acting principal {m.Principal.Describe()}";

                            return false;
                        }

                        settled = (row with {
                            Owner = new OwnershipOwner(
                            Kind: OwnershipOwnerKind.Principal,
                            Principal: escrow.Recipient
                        ),
                        });
                    }

                    candidate = (current with {
                        Groups = (groupsSection with {
                            Ownership = ReplaceOwnership(
                        ownership: groupsSection.Ownership,
                        row: settled
                    ),
                        }),
                    });

                    return true;
                }
            // ONE kind, two shapes (Remove) — see SetProperty's own remarks for why the pair is consolidated onto a
            // single ordinal.
            case WorldMutation.SetProperty m: {
                    var propertiesSection = (current.Properties ?? WorldPropertyRegistrySection.Empty);

                    if (!m.Remove) {
                        candidate = (current with {
                            Properties = (propertiesSection with {
                                Names = Upsert(
                            list: propertiesSection.Names,
                            item: m.Name,
                            keys: WorldRowKeys.PropertyNames
                        ),
                            }),
                        });

                        return true;
                    }

                    if (!propertiesSection.Names.Contains(value: m.Name)) {
                        candidate = current;
                        reason = $"no property named '{m.Name}'";

                        return false;
                    }

                    var referencing = 0;

                    foreach (var interaction in (current.Interactions?.Interactions ?? [])) {
                        if (
                            string.Equals(
                            a: interaction.Left,
                            b: m.Name,
                            comparisonType: StringComparison.Ordinal
                        ) ||
                            ((interaction.CoOccurrence == WorldInteractionCoOccurrence.Distance) && string.Equals(
                            a: interaction.Right,
                            b: m.Name,
                            comparisonType: StringComparison.Ordinal
                        ))
                        ) {
                            referencing++;
                        }
                    }

                    if (referencing > 0) {
                        candidate = current;
                        reason = $"property '{m.Name}' has {referencing} live interaction row(s) referencing it — remove or re-target them first";

                        return false;
                    }

                    _ = Remove(
                        list: propertiesSection.Names,
                        key: m.Name,
                        keys: WorldRowKeys.PropertyNames,
                        result: out var names
                    );

                    candidate = (current with { Properties = (propertiesSection with { Names = names }) });

                    return true;
                }
            case WorldMutation.UpsertInteraction m: {
                    var interactionsSection = (current.Interactions ?? WorldInteractionsSection.Empty);

                    candidate = (current with {
                        Interactions = (interactionsSection with {
                            Interactions = Upsert(
                        list: interactionsSection.Interactions,
                        item: m.Interaction,
                        keys: WorldRowKeys.Interactions
                    ),
                        }),
                    });

                    return true;
                }
            case WorldMutation.RemoveInteraction m: {
                    var interactionsSection = (current.Interactions ?? WorldInteractionsSection.Empty);

                    if (!Remove(
                        list: interactionsSection.Interactions,
                        key: m.Name,
                        keys: WorldRowKeys.Interactions,
                        result: out var interactions
                    )) {
                        candidate = current;
                        reason = $"no interaction named '{m.Name}'";

                        return false;
                    }

                    candidate = (current with { Interactions = (interactionsSection with { Interactions = interactions }) });

                    return true;
                }
            default:
                candidate = current;
                reason = "unknown mutation kind";

                return false;
        }
    }
    // Replace the row whose key matches the item's, or append it — the coarse whole-row upsert, keyed by the section's
    // WorldRowKeys entry.
    private static IReadOnlyList<T> Upsert<T, TKey>(IReadOnlyList<T> list, T item, WorldRowKey<T, TKey> keys) where TKey : notnull {
        var key = keys.Of(row: item);
        var result = list.ToImmutableList();

        for (var index = 0; (index < list.Count); index++) {
            if (WorldRowKey<T, TKey>.Same(keys.Of(row: list[index]), key)) {
                return result.SetItem(index: index, value: item);
            }
        }
        return result.Add(value: item);
    }
    // The token after the one <paramref name="matches"/> accepts, wrapping; the first when none matches.
    private static string NextInCycle(IReadOnlyList<string> tokens, Func<string, bool> matches) {
        for (var index = 0; (index < tokens.Count); index++) {
            if (matches(arg: tokens[index])) {
                return tokens[((index + 1) % tokens.Count)];
            }
        }

        return tokens[0];
    }
    // The placement upsert arm. Everything here is about the contribution facet's server-stamped half; a row carrying
    // no facet composes exactly as it always did.
    //
    // Principal.World takes the submitted row verbatim: the per-tick sweep and a world rule's own effects are the
    // engine composing its own bookkeeping, and re-deriving it here would overwrite the arm/disarm/retract the sweep
    // just computed. Every other principal has the stamped half DERIVED, never read from the payload — filling the
    // slot stamps the acting principal the ingress door already put on the envelope, so there is no spelling of this
    // mutation that lets a submitter name who contributed.
    private static bool TryComposeUpsertPlacement(WorldDefinition current, WorldMutation.UpsertPlacement mutation, out WorldDefinition candidate, out string reason) {
        candidate = current;
        reason = string.Empty;

        var incoming = mutation.Placement;

        if (mutation.Principal.Kind != PrincipalKind.World) {
            var existing = WorldDefinitionRows.FindPlacement(
                id: incoming.Id,
                placements: current.Placements
            );

            if (incoming.Contribution is { } submitted) {
                if (submitted.Contributor is { } named) {
                    reason = $"contribution.contributor {named.Describe()} is server-stamped — the compose boundary reads it off the submitting principal; drop it from the payload";

                    return false;
                }

                if (submitted.RetractDeadlineTick is { } namedDeadline) {
                    reason = $"contribution.retractDeadlineTick {namedDeadline} is server-stamped — only the presence sweep arms it; drop it from the payload";

                    return false;
                }

                var carried = (existing?.Contribution?.Contributor);
                var carriedDeadline = (existing?.Contribution?.RetractDeadlineTick);
                var fills = !string.Equals(
                    a: incoming.PrototypeId,
                    b: submitted.SlotCreationId,
                    comparisonType: StringComparison.Ordinal
                );

                if (
                    fills &&
                    (carried is null)
                ) {
                    carried = mutation.Principal;
                    carriedDeadline = null;
                } else if (!fills) {
                    carried = null;
                    carriedDeadline = null;
                }

                incoming = (incoming with { Contribution = (submitted with { Contributor = carried, RetractDeadlineTick = carriedDeadline }) });
            } else if (existing?.Contribution is { Contributor: { } occupant }) {
                reason = $"placement '{incoming.Id}' is a contribution slot filled by {occupant.Describe()} — retract it (re-point prototypeId at its slotCreationId) before dropping the facet";

                return false;
            }
        }

        // A mounted row stands where its mount puts it: the pose is derived here, the one place a row enters the
        // document through a mutation, so no submission can name a pose for it.
        if ((incoming.Mount is not null) && !WorldSocketMount.TryMount(definition: current, mounted: out incoming, reason: out var mountReason, row: incoming)) {
            reason = $"placement '{incoming.Id}' mount {mountReason}";

            return false;
        }

        candidate = (current with {
            PlacementRowsRaw = Upsert(
            list: current.Placements,
            item: incoming,
            keys: WorldRowKeys.Placements
        ),
        });

        return true;
    }
}
